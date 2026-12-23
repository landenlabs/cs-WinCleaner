using Microsoft.Win32;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.Startup;

/// <summary>
/// Finds startup entries (Run keys, Startup folder shortcuts), scheduled tasks, and services or drivers
/// whose program file no longer exists. Registry entries are backed up to .reg files, tasks to .xml files,
/// and shortcuts are copied to the backup folder before they are removed.
/// </summary>
public sealed class StartupModule : ICleanerModule
{
    private const string RunPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOncePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Wow64RunPath = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Wow64RunOncePath = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private const string ServicesPath = @"SYSTEM\CurrentControlSet\Services";

    public string Id => "startup";

    public string Title => "Startup & Services";

    public string Description => "Startup programs, Startup folder shortcuts, scheduled tasks, services and drivers that point to files that no longer exist.";

    public bool ReportsSize => false;

    public bool SupportsShowAll => true;

    public string? AdminNote => "scheduled tasks, services, drivers and all-users startup entries";

    /// <summary>A value in a Run / RunOnce / StartupApproved key.</summary>
    public sealed record RegistryValueTarget(RegistryHive Hive, string KeyPath, string ValueName, string Value);

    public sealed record ShortcutTarget(string Path);

    public sealed record ServiceTarget(string Name, string ImagePath);

    private static RegistryKey Base(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    private static string HiveName(RegistryHive hive) => hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";

    private static string ShortHive(RegistryHive hive) => hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var userStartup = NewGroup("startup.user", "Your startup programs with missing files", "Startup",
                "Programs set to start when you sign in (HKCU Run keys and your Startup folder) whose file was deleted or uninstalled.",
                RiskLevel.Low, defaultChecked: true, admin: false, context);
            var machineStartup = NewGroup("startup.machine", "All-users startup programs with missing files", "Startup",
                "Programs set to start for every user (HKLM Run keys and the common Startup folder) whose file no longer exists.",
                RiskLevel.Low, defaultChecked: true, admin: true, context);
            var approved = NewGroup("startup.approved", "Leftover startup on/off settings", "Startup",
                "Task Manager's enabled/disabled settings for startup items that no longer exist anywhere.",
                RiskLevel.Safe, defaultChecked: true, admin: false, context);
            var services = NewGroup("services.missing", "Services with missing program files", "Services",
                "Services whose program or service DLL can't be found, usually left by uninstalled software. " +
                "Deleting removes the service registration (sc delete). Review each one first.",
                RiskLevel.High, defaultChecked: false, admin: true, context);
            var drivers = NewGroup("drivers.missing", "Drivers with missing files", "Services",
                "On-demand or disabled drivers whose .sys file is gone. Boot and system drivers are never listed. Review each one first.",
                RiskLevel.High, defaultChecked: false, admin: true, context);

            var tasks = NewGroup("tasks.missing", "Scheduled tasks with missing programs", "Scheduled tasks",
                "Tasks whose program no longer exists, usually left by uninstalled software. Windows' own tasks (\\Microsoft) are never listed. " +
                "Each task is saved to an .xml file first; import that file in Task Scheduler to restore it.",
                RiskLevel.Medium, defaultChecked: false, admin: true, context);

            progress?.Report("Checking startup programs...");
            var allRunNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                var group = hive == RegistryHive.CurrentUser ? userStartup : machineStartup;
                foreach (var path in new[] { RunPath, RunOncePath, Wow64RunPath, Wow64RunOncePath })
                {
                    ct.ThrowIfCancellationRequested();
                    ScanRunKey(hive, path, group, allRunNames);
                }
            }

            progress?.Report("Checking Startup folders...");
            ScanStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), userStartup, allRunNames);
            ScanStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), machineStartup, allRunNames);

            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (var sub in new[] { "Run", "Run32", "StartupFolder" })
                    ScanApproved(hive, $@"{ApprovedPath}\{sub}", hive == RegistryHive.CurrentUser ? approved : null, allRunNames);
            }

            progress?.Report("Checking scheduled tasks...");
            var allTasks = ScanTasks(tasks, ct);

            progress?.Report("Checking services and drivers...");
            ScanServices(services, drivers, ct);

            // HKLM startup-approved leftovers need admin; put them in the all-users group.
            var groups = new List<CleanupGroup> { userStartup, machineStartup, approved, tasks, services, drivers };
            if (context.ShowAll)
            {
                progress?.Report("Listing all startup programs and services...");
                groups.Add(ListStartup());
                groups.Add(ListTasks(allTasks));
                groups.AddRange(ListServices(ct));
            }
            return groups;
        }, ct);

    /// <summary>"Show All": every Run / RunOnce entry and Startup folder item.</summary>
    private static CleanupGroup ListStartup()
    {
        var group = InfoGroup.Create("startup", "All startup programs", "Startup",
            "Every program in the Run and RunOnce keys and the Startup folders, for you and for all users. Turn them on or off in Task Manager.");
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var path in new[] { RunPath, RunOncePath, Wow64RunPath, Wow64RunOncePath })
            {
                using var key = Base(hive).OpenSubKey(path);
                if (key is null) continue;
                var approvedSub = path == RunPath ? "Run" : path == Wow64RunPath ? "Run32" : null;
                foreach (var name in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
                {
                    if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string cmd) continue;
                    group.AddInfo($"{name}  ({ShortHive(hive)}\\{path.Replace(@"SOFTWARE\", "").Replace(@"Microsoft\Windows\CurrentVersion\", "")})",
                        $"{EnabledText(hive, approvedSub, name)}{cmd}", PathCheck.ExtractExecutable(cmd));
                }
            }

            var folder = Environment.GetFolderPath(hive == RegistryHive.CurrentUser
                ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
            foreach (var file in FileWalker.Files(new DirectoryInfo(folder), "*"))
            {
                if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcut.GetTarget(file.FullName) : null;
                group.AddInfo($"{file.Name}  ({(hive == RegistryHive.CurrentUser ? "Your" : "All-users")} Startup folder)",
                    $"{EnabledText(hive, "StartupFolder", file.Name)}{target ?? file.FullName}", file.FullName);
            }
        }
        return group;
    }

    private static IReadOnlyList<ScheduledTask> ScanTasks(CleanupGroup group, CancellationToken ct)
    {
        IReadOnlyList<ScheduledTask> all;
        try
        {
            all = ScheduledTasks.List(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            group.Available = false;
            group.Notice = "Scan failed: " + ex.Message;
            return [];
        }
        foreach (var task in all)
        {
            if (task.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            var missing = task.MissingPrograms();
            if (missing.Count == 0) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = "task|" + task.Path,
                Display = task.Path,
                Detail = $"{(task.Enabled ? "On" : "Off")}   Not found: {string.Join(", ", missing)}",
                FileCount = 1,
                Tag = task,
            });
        }
        return all;
    }

    /// <summary>"Show All": every scheduled task that can be read.</summary>
    private static CleanupGroup ListTasks(IReadOnlyList<ScheduledTask> tasks)
    {
        var group = InfoGroup.Create("tasks", "All scheduled tasks", "Scheduled tasks",
            "Every scheduled task you can read, with its program. More are listed when run as administrator. Turn them on or off in Task Scheduler.");
        foreach (var task in tasks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
        {
            group.AddInfo(task.Path,
                (task.Enabled ? "On: " : "Off: ") + (task.Commands.Count == 0 ? "(Windows component)" : string.Join(", ", task.Commands)),
                task.Commands.Count == 0 ? null : PathCheck.ExtractExecutable(task.Commands[0]));
        }
        return group;
    }

    /// <summary>Task Manager's setting: an odd first byte means the user turned the entry off.</summary>
    private static string EnabledText(RegistryHive hive, string? approvedSub, string name)
    {
        if (approvedSub is null) return "";
        using var key = Base(hive).OpenSubKey($@"{ApprovedPath}\{approvedSub}");
        return key?.GetValue(name) is byte[] { Length: > 0 } b && (b[0] & 1) != 0 ? "Off: " : "On: ";
    }

    /// <summary>"Show All": every service and every driver.</summary>
    private static CleanupGroup[] ListServices(CancellationToken ct)
    {
        var services = InfoGroup.Create("services", "All services", "Services", "Every Windows service, with its start type and program.");
        var drivers = InfoGroup.Create("drivers", "All drivers", "Services", "Every driver, with its start type and file.");
        using var root = Base(RegistryHive.LocalMachine).OpenSubKey(ServicesPath);
        if (root is null) return [services, drivers];
        foreach (var name in root.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var sk = root.OpenSubKey(name);
                if (sk?.GetValue("Type") is not int type) continue;
                bool isWin32 = (type & 0x30) != 0;
                if (!isWin32 && (type & 0x0F) == 0) continue;
                var imagePath = sk.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var display = sk.GetValue("DisplayName") as string;
                var label = string.IsNullOrEmpty(display) || display.StartsWith('@') || display == name ? name : $"{display} ({name})";
                var path = isWin32 ? (imagePath is null ? null : PathCheck.ExtractExecutable(imagePath)) : DriverPath(imagePath, name);
                (isWin32 ? services : drivers).AddInfo(label,
                    $"Start: {StartText(sk.GetValue("Start") as int? ?? 3)}   {(isWin32 ? imagePath : path)}", path);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Protected service keys are skipped.
            }
        }
        return [services, drivers];
    }

    private static string StartText(int start) =>
        start switch { 0 => "Boot", 1 => "System", 2 => "Automatic", 3 => "Manual", 4 => "Disabled", _ => start.ToString() };

    private static CleanupGroup NewGroup(string id, string name, string category, string description, RiskLevel risk,
        bool defaultChecked, bool admin, CleanerContext ctx) => new()
    {
        Id = id,
        Name = name,
        Category = category,
        Description = description,
        Risk = risk,
        DefaultChecked = defaultChecked,
        RequiresAdmin = admin,
        Available = !admin || ctx.IsElevated,
        Notice = admin && !ctx.IsElevated ? "Requires administrator" : null,
    };

    private static void ScanRunKey(RegistryHive hive, string path, CleanupGroup group, HashSet<string> allNames)
    {
        using var key = Base(hive).OpenSubKey(path);
        if (key is null) return;
        foreach (var name in key.GetValueNames())
        {
            allNames.Add(name);
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string cmd || cmd.Trim().Length == 0) continue;
            var (status, missing) = CheckCommand(cmd);
            if (status != PathStatus.Missing) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = $"run|{ShortHive(hive)}|{path}|{name}",
                Display = $"{name}  ({ShortHive(hive)}\\{path.Replace(@"SOFTWARE\", "").Replace(@"Microsoft\Windows\CurrentVersion\", "")})",
                Detail = $"Not found: {missing}   Command: {cmd}",
                FileCount = 1,
                Tag = new RegistryValueTarget(hive, path, name, cmd),
            });
        }
    }

    private static void ScanStartupFolder(string folder, CleanupGroup group, HashSet<string> allNames)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in FileWalker.Files(new DirectoryInfo(folder), "*"))
        {
            allNames.Add(file.Name);
            if (!file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Shortcut.GetTarget(file.FullName);
            if (target is null || PathCheck.Check(target) != PathStatus.Missing) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = "lnk|" + file.FullName,
                Display = file.Name,
                Detail = $"Shortcut target not found: {target}",
                FileCount = 1,
                Tag = new ShortcutTarget(file.FullName),
            });
        }
    }

    private static void ScanApproved(RegistryHive hive, string path, CleanupGroup? group, HashSet<string> allNames)
    {
        if (group is null) return; // HKLM leftovers are left alone; they are harmless and shared by all users.
        using var key = Base(hive).OpenSubKey(path);
        if (key is null) return;
        foreach (var name in key.GetValueNames())
        {
            if (allNames.Contains(name)) continue;
            var value = key.GetValue(name);
            if (value is null) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = $"approved|{ShortHive(hive)}|{path}|{name}",
                Display = name,
                Detail = $"No startup item named '{name}' exists ({ShortHive(hive)}\\...\\StartupApproved\\{Path.GetFileName(path)})",
                FileCount = 1,
                Tag = new RegistryValueTarget(hive, path, name, ""),
            });
        }
    }

    /// <summary>Checks the program in a command line. For rundll32 the DLL is checked too.</summary>
    public static (PathStatus Status, string? MissingPath) CheckCommand(string command)
    {
        var exe = PathCheck.ExtractExecutable(command);
        if (exe is null) return (PathStatus.Unknown, null);
        var status = PathCheck.CheckProgram(exe);
        if (status != PathStatus.Exists) return (status, exe);

        if (Path.GetFileName(exe).Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase))
        {
            var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
            int skip = expanded.StartsWith('"') ? exe.Length + 2 : exe.Length;
            if (skip < expanded.Length)
            {
                var rest = expanded[skip..].Trim();
                var dll = rest.StartsWith('"')
                    ? rest[1..Math.Max(1, rest.IndexOf('"', 1))]
                    : rest.Split(',', ' ')[0];
                if (dll.Length > 0)
                {
                    var dllStatus = PathCheck.CheckProgram(dll);
                    if (dllStatus == PathStatus.Missing) return (PathStatus.Missing, dll);
                }
            }
        }
        return (status, exe);
    }

    private static string DriverPath(string? imagePath, string serviceName)
    {
        var s = Environment.ExpandEnvironmentVariables(imagePath?.Trim() ?? $@"System32\drivers\{serviceName}.sys");
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return Path.Combine(windir, s[12..]);
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) return s[4..];
        if (!Path.IsPathFullyQualified(s)) return Path.Combine(windir, s.TrimStart('\\'));
        return s;
    }

    private static void ScanServices(CleanupGroup services, CleanupGroup drivers, CancellationToken ct)
    {
        using var root = Base(RegistryHive.LocalMachine).OpenSubKey(ServicesPath);
        if (root is null) return;
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        foreach (var name in root.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var sk = root.OpenSubKey(name);
                if (sk?.GetValue("Type") is not int type) continue;
                var start = sk.GetValue("Start") as int? ?? 3;
                var imagePath = sk.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var display = sk.GetValue("DisplayName") as string;
                if (display is null || display.StartsWith('@')) display = name;
                string startText = StartText(start);

                bool isDriver = (type & 0x0F) != 0;
                bool isWin32 = (type & 0x30) != 0;

                if (isDriver && !isWin32)
                {
                    if (start is 0 or 1) continue; // never offer boot/system drivers
                    var path = DriverPath(imagePath, name);
                    if (PathCheck.Check(path) != PathStatus.Missing) continue;
                    drivers.Entries.Add(new CleanupEntry
                    {
                        Key = "driver|" + name,
                        Display = display == name ? name : $"{display} ({name})",
                        Detail = $"Start: {startText}   File not found: {path}",
                        FileCount = 1,
                        Tag = new ServiceTarget(name, imagePath ?? ""),
                    });
                }
                else if (isWin32)
                {
                    if (string.IsNullOrWhiteSpace(imagePath)) continue;
                    var exe = PathCheck.ExtractExecutable(imagePath);
                    if (exe is null) continue;
                    if (!Path.IsPathFullyQualified(exe) && exe.Contains('\\')) exe = Path.Combine(windir, exe.TrimStart('\\'));

                    string? missing = null;
                    if (PathCheck.CheckProgram(exe) == PathStatus.Missing)
                    {
                        missing = exe;
                    }
                    else if (Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string? dll;
                        using (var p = sk.OpenSubKey("Parameters"))
                            dll = p?.GetValue("ServiceDll", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        dll ??= sk.GetValue("ServiceDll", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (dll is not null && PathCheck.Check(dll) == PathStatus.Missing) missing = dll;
                    }
                    if (missing is null) continue;

                    services.Entries.Add(new CleanupEntry
                    {
                        Key = "service|" + name,
                        Display = display == name ? name : $"{display} ({name})",
                        Detail = $"Start: {startText}   Not found: {Environment.ExpandEnvironmentVariables(missing)}",
                        FileCount = 1,
                        Tag = new ServiceTarget(name, imagePath),
                    });
                }
            }
            catch
            {
                // Protected service keys are skipped.
            }
        }
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            var regBackup = new List<RegBackupValue>();
            string regBackupFile = SystemInfo.NewBackupFile(context.BackupDirectory, "startup", ".reg");

            foreach (var group in groups)
            {
                var result = results[group.Id] = new CleanResult();
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        switch (entry.Tag)
                        {
                            case RegistryValueTarget r:
                                progress?.Report($"Removing startup entry {r.ValueName}...");
                                if (DeleteRegistryValue(r, regBackup, regBackupFile)) Done(result, entry);
                                // Also drop Task Manager's on/off setting for a removed Run entry.
                                if (r.KeyPath is RunPath or Wow64RunPath)
                                {
                                    var sub = r.KeyPath == RunPath ? "Run" : "Run32";
                                    DeleteRegistryValue(new RegistryValueTarget(r.Hive, $@"{ApprovedPath}\{sub}", r.ValueName, ""), regBackup, regBackupFile);
                                }
                                break;

                            case ShortcutTarget s:
                                progress?.Report($"Removing shortcut {Path.GetFileName(s.Path)}...");
                                if (File.Exists(s.Path))
                                {
                                    var copy = Path.Combine(context.BackupDirectory, $"startup-{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileName(s.Path)}");
                                    File.Copy(s.Path, copy, overwrite: true);
                                    File.Delete(s.Path);
                                    Done(result, entry);
                                }
                                break;

                            case ScheduledTask task:
                                progress?.Report($"Deleting task {task.Path}...");
                                ScheduledTasks.BackupAndDelete(task,
                                    SystemInfo.NewBackupFile(context.BackupDirectory, "task-" + Path.GetFileName(task.Path), ".xml"));
                                Done(result, entry);
                                break;

                            case ServiceTarget svc:
                                progress?.Report($"Deleting service {svc.Name}...");
                                DeleteService(svc, context, result, entry);
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        result.ItemsFailed++;
                        result.Errors.Add($"{entry.Display}: {ex.Message}");
                    }
                }
            }
            return results;
        }, ct);

    private static void Done(CleanResult result, CleanupEntry entry)
    {
        result.ItemsRemoved++;
        result.CleanedEntryKeys.Add(entry.Key);
    }

    private static bool DeleteRegistryValue(RegistryValueTarget r, List<RegBackupValue> backup, string backupFile)
    {
        using var key = Base(r.Hive).OpenSubKey(r.KeyPath, writable: true);
        if (key is null) return false;
        var value = key.GetValue(r.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return false;
        if (r.Value.Length > 0 && value is string s && s != r.Value)
            throw new InvalidOperationException("Changed since the scan; skipped. Scan again.");
        backup.Add(new RegBackupValue($@"{HiveName(r.Hive)}\{r.KeyPath}", r.ValueName, value, key.GetValueKind(r.ValueName)));
        RegFile.Write(backupFile, backup);
        key.DeleteValue(r.ValueName, throwOnMissingValue: false);
        return true;
    }

    private static void DeleteService(ServiceTarget svc, CleanerContext ctx, CleanResult result, CleanupEntry entry)
    {
        var backup = SystemInfo.NewBackupFile(ctx.BackupDirectory, "service-" + svc.Name, ".reg");
        var export = SystemInfo.Run(SystemInfo.SystemTool("reg.exe"), $"export \"HKLM\\{ServicesPath}\\{svc.Name}\" \"{backup}\" /y");
        if (export.ExitCode != 0)
        {
            // No backup, no delete.
            result.ItemsFailed++;
            result.Errors.Add($"{svc.Name}: could not back up the service key, so it was not deleted. {export.Output}");
            return;
        }

        var del = SystemInfo.Run(SystemInfo.SystemTool("sc.exe"), $"delete \"{svc.Name}\"");
        if (del.ExitCode == 0)
        {
            Done(result, entry);
        }
        else
        {
            result.ItemsFailed++;
            result.Errors.Add($"{svc.Name}: sc delete failed: {del.Output}");
        }
    }
}
