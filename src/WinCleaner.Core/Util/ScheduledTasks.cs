using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WinCleaner.Core.Util;

/// <summary>A scheduled task. <paramref name="Commands"/> is empty when it runs no program (a COM handler).</summary>
/// <param name="Path">Full task path, such as <c>\Vendor\Update</c>.</param>
/// <param name="OnlyPrograms">true when every action starts a program.</param>
/// <param name="RunsAsCurrentUser">false for SYSTEM, groups and other users, whose %VARIABLES% differ from ours.</param>
public sealed record ScheduledTask(string Path, string Xml, bool Enabled, IReadOnlyList<string> Commands, bool OnlyPrograms, bool RunsAsCurrentUser)
{
    private static readonly HashSet<string> MachineVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemRoot", "windir", "SystemDrive", "ProgramData", "ALLUSERSPROFILE", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432",
        "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432", "PUBLIC",
    };

    /// <summary>
    /// The missing programs when nothing this task runs exists any more; otherwise empty.
    /// Anything that can't be proven, such as a name without a folder, counts as present.
    /// </summary>
    public IReadOnlyList<string> MissingPrograms()
    {
        if (!OnlyPrograms || Commands.Count == 0) return [];
        var missing = new List<string>();
        foreach (var command in Commands)
        {
            if (!RunsAsCurrentUser && Regex.Matches(command, "%([^%]+)%").Any(m => !MachineVariables.Contains(m.Groups[1].Value))) return [];
            var exe = PathCheck.ExtractExecutable(command);
            if (exe is null || !PathCheck.IsProvablyMissing(exe)) return [];
            if (!System.IO.Path.HasExtension(exe) && File.Exists(exe + ".exe")) return [];
            missing.Add(exe);
        }
        return missing;
    }
}

/// <summary>Lists and deletes scheduled tasks through the Task Scheduler COM service.</summary>
public static class ScheduledTasks
{
    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    /// <summary>Every task this user may read. Without administrator rights some tasks are not visible.</summary>
    public static IReadOnlyList<ScheduledTask> List(CancellationToken ct)
    {
        var tasks = new List<ScheduledTask>();
        using var identity = WindowsIdentity.GetCurrent();
        dynamic service = Connect();
        try
        {
            Collect(service.GetFolder("\\"), tasks, identity, ct);
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
        return tasks;
    }

    private static void Collect(dynamic folder, List<ScheduledTask> tasks, WindowsIdentity identity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            foreach (dynamic task in folder.GetTasks(1 /* TASK_ENUM_HIDDEN */))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    tasks.Add(Parse((string)task.Path, (string)task.Xml, (bool)task.Enabled, identity));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A task that can't be read is skipped.
                }
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            // Protected folder.
        }

        try
        {
            foreach (dynamic sub in folder.GetFolders(0)) Collect(sub, tasks, identity, ct);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            // Protected folder.
        }
    }

    private static ScheduledTask Parse(string path, string xml, bool enabled, WindowsIdentity identity)
    {
        var root = XDocument.Parse(xml).Root!;
        var ns = root.Name.Namespace;
        var actions = root.Element(ns + "Actions");
        var all = actions?.Elements().ToList() ?? [];
        var programs = all.Where(a => a.Name == ns + "Exec").ToList();

        // Actions name the principal they run as; a task normally has just one.
        var context = (string?)actions?.Attribute("Context");
        var principals = root.Element(ns + "Principals")?.Elements(ns + "Principal").ToList() ?? [];
        var principal = principals.FirstOrDefault(p => (string?)p.Attribute("id") == context) ?? principals.FirstOrDefault();
        var user = ((string?)principal?.Element(ns + "UserId"))?.Trim();
        bool isMe = user is not null && (user.Equals(identity.User?.Value, StringComparison.OrdinalIgnoreCase) ||
                                         user.Equals(identity.Name, StringComparison.OrdinalIgnoreCase));

        return new ScheduledTask(path, xml, enabled,
            [.. programs.Select(p => ((string?)p.Element(ns + "Command") ?? "").Trim())],
            OnlyPrograms: programs.Count == all.Count, isMe);
    }

    /// <summary>Saves the task to an .xml file, then deletes it. Throws when it changed since the scan.</summary>
    public static void BackupAndDelete(ScheduledTask task, string backupFile)
    {
        dynamic service = Connect();
        try
        {
            string xml = service.GetFolder("\\").GetTask(task.Path).Xml;
            if (xml != task.Xml) throw new InvalidOperationException("Changed since the scan; skipped. Scan again.");
            if (task.MissingPrograms().Count == 0) throw new InvalidOperationException("Its program exists again; skipped.");
            File.WriteAllText(backupFile, xml, Encoding.Unicode); // the XML declares UTF-16

            int slash = task.Path.LastIndexOf('\\');
            service.GetFolder(slash <= 0 ? "\\" : task.Path[..slash]).DeleteTask(task.Path[(slash + 1)..], 0);
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
    }
}
