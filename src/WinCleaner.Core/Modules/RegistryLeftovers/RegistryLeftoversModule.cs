using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.RegistryLeftovers;

/// <summary>Where <see cref="RegistryLeftoversModule"/> looks. The defaults are the real places; tests use their own.</summary>
public sealed class RegistryLeftoverLocations
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";

    public string[] UserUninstall { get; init; } = [$@"{CurrentVersion}\Uninstall"];

    public string[] MachineUninstall { get; init; } =
        [$@"{CurrentVersion}\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"];

    // Windows shares the two keys below between 32-bit and 64-bit programs, so their WOW6432Node copies are the same keys.
    public string AppPaths { get; init; } = $@"{CurrentVersion}\App Paths";

    public string Applications { get; init; } = @"SOFTWARE\Classes\Applications";

    public string FirewallRules { get; init; } = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
}

/// <summary>
/// Finds registry entries left by programs that were deleted without their uninstaller: the Installed apps list,
/// App Paths, "Open with" programs and firewall rules. An entry is listed only when its program is provably gone and
/// doesn't belong to Windows. Everything is backed up to .reg files before it is removed.
/// </summary>
public sealed class RegistryLeftoversModule(RegistryLeftoverLocations? locations = null) : ICleanerModule
{
    private readonly RegistryLeftoverLocations _locations = locations ?? new RegistryLeftoverLocations();

    public string Id => "registryleftovers";

    public string Title => "Registry Leftovers";

    public string Description => "Registry entries left by programs that were deleted without uninstalling: installed apps, App Paths, \"Open with\" and firewall rules.";

    public bool ReportsSize => false;

    public string? AdminNote => "all-users entries and firewall rules";

    /// <summary>Why a registry key is a leftover, or null when it must be kept.</summary>
    private delegate string? KeyCheck(RegistryKey key);

    private sealed record KeyTarget(RegistryHive Hive, string KeyPath, KeyCheck Check);

    private sealed record FirewallTarget(string RuleId, string Value);

    private static RegistryKey Base(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    private static string ShortHive(RegistryHive hive) => hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = new List<CleanupGroup>();
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                bool machine = hive == RegistryHive.LocalMachine;
                string id = machine ? "machine" : "user", who = machine ? "All-users" : "Your";

                progress?.Report("Checking installed apps...");
                var apps = NewGroup("reg.uninstall." + id, $"{who} installed apps that are gone", "Installed apps",
                    "Entries in Windows' Installed apps list whose uninstaller and program files no longer exist. " +
                    "Programs installed with Windows Installer (msiexec) are not checked; uninstall those in Settings.",
                    RiskLevel.Medium, machine, context);
                foreach (var path in machine ? _locations.MachineUninstall : _locations.UserUninstall)
                    ScanKeys(hive, path, CheckUninstall, apps, ct);

                progress?.Report("Checking App Paths...");
                var appPaths = NewGroup("reg.apppaths." + id, $"{who} App Paths with missing programs", "Program registrations",
                    "Names you can type in the Run box (Win+R) that point to a program that no longer exists.",
                    RiskLevel.Low, machine, context);
                ScanKeys(hive, _locations.AppPaths, CheckAppPath, appPaths, ct);

                progress?.Report("Checking \"Open with\" programs...");
                var openWith = NewGroup("reg.openwith." + id, $"{who} \"Open with\" programs that are gone", "Program registrations",
                    "Programs registered for Explorer's \"Open with\" menu whose file no longer exists.",
                    RiskLevel.Low, machine, context);
                ScanKeys(hive, _locations.Applications, CheckApplication, openWith, ct);

                groups.AddRange([apps, appPaths, openWith]);
            }

            progress?.Report("Checking firewall rules...");
            var firewall = NewGroup("reg.firewall", "Firewall rules for missing programs", "Firewall",
                "Windows Firewall rules for programs that no longer exist. Rules set by your organization are not listed.",
                RiskLevel.Medium, admin: true, context);
            ScanFirewall(firewall, ct);
            groups.Add(firewall);
            return groups;
        }, ct);

    private static CleanupGroup NewGroup(string id, string name, string category, string description, RiskLevel risk, bool admin, CleanerContext ctx) => new()
    {
        Id = id, Name = name, Category = category, Description = description, Risk = risk, DefaultChecked = false, RequiresAdmin = admin,
        Available = !admin || ctx.IsElevated,
        Notice = admin && !ctx.IsElevated ? "Requires administrator" : null,
    };

    private static void ScanKeys(RegistryHive hive, string path, KeyCheck check, CleanupGroup group, CancellationToken ct)
    {
        using var root = Base(hive);
        using var parent = root.OpenSubKey(path);
        if (parent is null) return;
        foreach (var name in parent.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var key = parent.OpenSubKey(name);
                if (key is null || check(key) is not { } reason) continue;
                group.Entries.Add(new CleanupEntry
                {
                    Key = $@"regkey|{ShortHive(hive)}\{path}\{name}",
                    Display = Text(key, "DisplayName") is { } display ? $"{display}  ({name})" : name,
                    Detail = $@"{reason}   Key: {ShortHive(hive)}\{path}\{name}",
                    FileCount = 1,
                    Tag = new KeyTarget(hive, $@"{path}\{name}", check),
                });
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Keys we can't read are skipped.
            }
        }
    }

    private static string? Text(RegistryKey? key, string name) =>
        key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s && s.Trim().Length > 0 ? s.Trim() : null;

    private static string? CheckUninstall(RegistryKey key)
    {
        // Windows Installer keeps more data about its products elsewhere, so only msiexec can remove those properly.
        if (key.GetValue("WindowsInstaller") is 1 || key.GetValue("SystemComponent") is 1) return null;
        if (Text(key, "UninstallString") is not { } command || PathCheck.ExtractExecutable(command) is not { } uninstaller) return null;
        if (!IsGone(uninstaller)) return null;

        // Bundles keep their uninstaller in this cache. When only the cache was cleared, the program may still be there.
        if (uninstaller.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)) return null;

        // A missing uninstaller alone doesn't prove that the program is gone. Look for any other trace of it.
        if (Text(key, "InstallLocation") is { } location && !IsGone(location.Trim('"')) && !IsEmptyFolder(location)) return null;
        if (Text(key, "DisplayIcon") is { } icon && !IsGone(IconFile(icon))) return null;
        if (HasPrograms(Path.GetDirectoryName(uninstaller))) return null;
        return $"Not found: {uninstaller}";
    }

    private static string? CheckAppPath(RegistryKey key) =>
        Text(key, "") is { } value && PathCheck.ExtractExecutable(value) is { } exe && IsGone(exe) ? $"Not found: {exe}" : null;

    /// <summary>A program is gone only when every command it registers (open, edit, print...) points to a missing file.</summary>
    private static string? CheckApplication(RegistryKey key)
    {
        using var shell = key.OpenSubKey("shell");
        if (shell is null) return null;
        string? missing = null;
        foreach (var verb in shell.GetSubKeyNames())
        {
            using var command = shell.OpenSubKey(verb + @"\command");
            if (command is null) continue;
            if (Text(command, "") is not { } line || PathCheck.ExtractExecutable(line) is not { } exe || !IsGone(exe)) return null;
            missing ??= exe;
        }
        return missing is null ? null : $"Not found: {missing}";
    }

    /// <summary>
    /// true when a program file is provably missing and isn't one of Windows' own. Also looks in the 32-bit or 64-bit
    /// twin of Program Files, because 32-bit programs register paths that mean a different folder to us.
    /// </summary>
    private static bool IsGone(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        if (!PathCheck.IsProvablyMissing(path)) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (PathCheck.Normalize(path).StartsWith(PathCheck.Normalize(windows) + "\\", StringComparison.Ordinal)) return false;

        var x64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\";
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + "\\";
        if (path.StartsWith(x64, StringComparison.OrdinalIgnoreCase)) return PathCheck.IsProvablyMissing(x86 + path[x64.Length..]);
        if (path.StartsWith(x86, StringComparison.OrdinalIgnoreCase)) return PathCheck.IsProvablyMissing(x64 + path[x86.Length..]);
        return true;
    }

    /// <summary>The file in a DisplayIcon value such as <c>"C:\App\app.exe",0</c>.</summary>
    private static string IconFile(string icon)
    {
        int comma = icon.LastIndexOf(',');
        if (comma > 0 && int.TryParse(icon[(comma + 1)..].Trim(), out _)) icon = icon[..comma];
        return icon.Trim().Trim('"');
    }

    private static bool IsEmptyFolder(string folder) =>
        FileWalker.IsTreeEmpty(new DirectoryInfo(Environment.ExpandEnvironmentVariables(folder.Trim('"'))));

    private static bool HasPrograms(string? folder) =>
        folder is not null && Directory.Exists(folder) && FileWalker.Files(new DirectoryInfo(folder), "*.exe").Any();

    private void ScanFirewall(CleanupGroup group, CancellationToken ct)
    {
        using var root = Base(RegistryHive.LocalMachine);
        using var key = root.OpenSubKey(_locations.FirewallRules);
        if (key is null) return;
        foreach (var id in key.GetValueNames())
        {
            ct.ThrowIfCancellationRequested();
            if (key.GetValue(id) is not string rule || id.AsSpan().ContainsAny('\r', '\n')) continue;
            // A rule is a list such as "v2.33|Action=Allow|Active=TRUE|Dir=In|App=C:\App\app.exe|Name=App|".
            var fields = rule.Split('|');
            string? Field(string name) => fields.FirstOrDefault(f => f.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..];
            if (Field("App") is not { Length: > 0 } app || !IsGone(app)) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = "firewall|" + id,
                Display = Field("Name") is { Length: > 0 } name && name[0] != '@' ? name : Path.GetFileName(app),
                Detail = $"{Field("Action")} {Field("Dir")?.ToLowerInvariant()}   Not found: {Environment.ExpandEnvironmentVariables(app)}",
                FileCount = 1,
                Tag = new FirewallTarget(id, rule),
            });
        }
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            foreach (var group in groups)
            {
                var result = results[group.Id] = new CleanResult();
                var rules = new List<(CleanupEntry Entry, FirewallTarget Target)>();
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Tag is FirewallTarget rule) rules.Add((entry, rule));
                    if (entry.Tag is not KeyTarget target) continue;
                    progress?.Report($"Removing {entry.Display}...");
                    try
                    {
                        DeleteKey(target, context);
                        Done(result, entry);
                    }
                    catch (Exception ex)
                    {
                        Fail(result, entry, ex.Message);
                    }
                }
                if (rules.Count == 0) continue;
                progress?.Report("Removing firewall rules...");
                try
                {
                    DeleteFirewallRules(rules, context, result);
                }
                catch (Exception ex)
                {
                    result.ItemsFailed++;
                    result.Errors.Add($"Firewall rules: {ex.Message}");
                }
            }
            return results;
        }, ct);

    private static void Done(CleanResult result, CleanupEntry entry)
    {
        result.ItemsRemoved++;
        result.CleanedEntryKeys.Add(entry.Key);
    }

    private static void Fail(CleanResult result, CleanupEntry entry, string message)
    {
        result.ItemsFailed++;
        result.Errors.Add($"{entry.Display}: {message}");
    }

    private static void DeleteKey(KeyTarget target, CleanerContext ctx)
    {
        using var root = Base(target.Hive);
        using (var key = root.OpenSubKey(target.KeyPath))
        {
            if (key is null || target.Check(key) is null)
                throw new InvalidOperationException("Changed since the scan; skipped. Scan again.");
        }

        var leaf = string.Concat(target.KeyPath[(target.KeyPath.LastIndexOf('\\') + 1)..].Split(Path.GetInvalidFileNameChars()));
        var backup = SystemInfo.NewBackupFile(ctx.BackupDirectory, "registry-" + leaf[..Math.Min(leaf.Length, 60)], ".reg");
        var export = SystemInfo.Run(SystemInfo.SystemTool("reg.exe"), $"export \"{ShortHive(target.Hive)}\\{target.KeyPath}\" \"{backup}\" /y /reg:64");
        if (export.ExitCode != 0 || !File.Exists(backup))
            throw new InvalidOperationException($"Could not back up the key, so it was not deleted. {export.Output}"); // no backup, no delete

        root.DeleteSubKeyTree(target.KeyPath, throwOnMissingSubKey: false);
    }

    /// <summary>
    /// Removes the rules whose ids are given on standard input, one per line. The ids are compared exactly: they can hold
    /// characters that Remove-NetFirewallRule -Name would take as wildcards.
    /// </summary>
    private const string RemoveRulesScript =
        "$ErrorActionPreference = 'Stop'; " +
        "$in = New-Object IO.StreamReader([Console]::OpenStandardInput(), [Text.Encoding]::UTF8); " +
        "$ids = @($in.ReadToEnd() -split '\\r?\\n' | Where-Object { $_ }); " +
        "Get-NetFirewallRule -PolicyStore PersistentStore | Where-Object { $ids -contains $_.InstanceID } | Remove-NetFirewallRule";

    private void DeleteFirewallRules(List<(CleanupEntry Entry, FirewallTarget Target)> rules, CleanerContext ctx, CleanResult result)
    {
        using var root = Base(RegistryHive.LocalMachine);
        string? Current(string id)
        {
            using var key = root.OpenSubKey(_locations.FirewallRules);
            return key?.GetValue(id) as string;
        }

        foreach (var (entry, _) in rules.Where(r => Current(r.Target.RuleId) != r.Target.Value))
            Fail(result, entry, "Changed since the scan; skipped. Scan again.");
        rules = rules.Where(r => Current(r.Target.RuleId) == r.Target.Value).ToList();
        if (rules.Count == 0) return;

        RegFile.Write(SystemInfo.NewBackupFile(ctx.BackupDirectory, "firewall", ".reg"),
            rules.Select(r => new RegBackupValue($@"HKEY_LOCAL_MACHINE\{_locations.FirewallRules}", r.Target.RuleId, r.Target.Value, RegistryValueKind.String)));

        var output = RunWithInput(SystemInfo.SystemTool(@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command", RemoveRulesScript], string.Join("\n", rules.Select(r => r.Target.RuleId)));

        // The registry shows what was really removed.
        foreach (var (entry, target) in rules)
        {
            if (Current(target.RuleId) is null) Done(result, entry);
            else Fail(result, entry, "Windows did not remove the rule. " + output);
        }
    }

    private static string RunWithInput(string fileName, string[] arguments, string input)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.StandardInput.Write(input);
        p.StandardInput.Close();
        if (!p.WaitForExit(120_000))
        {
            try { p.Kill(true); } catch { /* already gone */ }
            return $"{Path.GetFileName(fileName)} timed out";
        }
        return (stdout.Result + stderr.Result).Trim();
    }
}
