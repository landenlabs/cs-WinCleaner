using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.Shortcuts;

/// <summary>
/// Finds .lnk shortcuts whose target file or folder no longer exists, on the desktop and in the folders
/// listed in Settings. Shortcuts are copied to the backup folder before they are removed.
/// </summary>
public sealed class ShortcutsModule : ICleanerModule
{
    /// <summary>IShellLink.GetPath cuts targets off at MAX_PATH, so longer ones can't be checked.</summary>
    private const int MaxCheckableTarget = 259;

    public string Id => "shortcuts";

    public string Title => "Shortcuts";

    public string Description => "Shortcuts on the desktop, and in folders you add in Settings, that point to files or folders that no longer exist.";

    public bool ReportsSize => false;

    public bool SupportsShowAll => true;

    public string? AdminNote => "shortcuts on the public desktop";

    private sealed record ShortcutFile(string Path);

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = new List<CleanupGroup>();
            var allGroups = new List<CleanupGroup>(); // "Show All": every shortcut, one list per folder
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // overlapping folders list a shortcut once

            void Scan(string id, string name, string category, string folder, bool admin)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"Checking shortcuts in {folder}...");
                bool exists = Directory.Exists(folder);
                bool blocked = admin && !context.IsElevated;
                var group = new CleanupGroup
                {
                    Id = id,
                    Name = name,
                    Category = category,
                    Description = $"Shortcuts in {folder} whose target is gone. Targets on network, removable or missing drives are not listed.",
                    Risk = RiskLevel.Low,
                    DefaultChecked = true,
                    RequiresAdmin = admin,
                    Available = !blocked,
                    Notice = !exists ? "Folder not found" : blocked ? "Requires administrator" : null,
                };
                var all = context.ShowAll
                    ? InfoGroup.Create(id, $"All shortcuts: {name}", category, $"Every shortcut in {folder} and its target.")
                    : null;
                if (exists) ScanFolder(new DirectoryInfo(folder), context.ShortcutSubfolders, group, all, seen, ct);
                groups.Add(group);
                if (all is not null) allGroups.Add(all);
            }

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            if (desktop.Length > 0) Scan("shortcuts.desktop", "Your desktop", "Desktop", desktop, admin: false);
            if (publicDesktop.Length > 0) Scan("shortcuts.publicdesktop", "Public desktop (all users)", "Desktop", publicDesktop, admin: true);

            foreach (var raw in context.ShortcutFolders)
            {
                var folder = Environment.ExpandEnvironmentVariables(raw);
                Scan("shortcuts.folder|" + PathCheck.Normalize(raw), folder, "Settings folder", folder, admin: false);
            }
            groups.AddRange(allGroups);
            return groups;
        }, ct);

    private static void ScanFolder(DirectoryInfo dir, bool recurse, CleanupGroup group, CleanupGroup? all, HashSet<string> seen, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var file in FileWalker.Files(dir, "*.lnk"))
        {
            if (!seen.Add(file.FullName)) continue;
            var target = Shortcut.GetTarget(file.FullName);
            bool broken = IsBroken(target);
            all?.AddInfo(file.FullName, StatusText(target, broken), file.FullName, target);
            if (!broken) continue;
            group.Entries.Add(new CleanupEntry
            {
                Key = "shortcut|" + file.FullName,
                Display = file.FullName,
                Detail = $"Target not found: {target}",
                FileCount = 1,
                Tag = new ShortcutFile(file.FullName),
                TargetPath = target,
            });
        }
        if (!recurse) return;
        foreach (var sub in FileWalker.Directories(dir)) ScanFolder(sub, recurse, group, all, seen, ct);
    }

    private static string StatusText(string? target, bool broken)
    {
        if (target is null) return "No file target (Store app, Control Panel item or similar)";
        if (broken) return "Not found: " + target;
        return (PathCheck.Check(target) == PathStatus.Exists ? "Found: " : "Can't be checked: ") + target;
    }

    /// <summary>true when the target is certainly gone; false when it exists or can't be checked.</summary>
    public static bool IsBroken(string? target)
    {
        if (target is null || target.Length >= MaxCheckableTarget || PathCheck.Check(target) != PathStatus.Missing) return false;
        try
        {
            // File.Exists is also false for "access denied"; only a real "not found" counts as broken.
            File.GetAttributes(Environment.ExpandEnvironmentVariables(target));
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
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
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    if (ct.IsCancellationRequested) return results; // keep the record of what was already removed
                    if (entry.Tag is not ShortcutFile { Path: var path } || !File.Exists(path)) continue;
                    try
                    {
                        progress?.Report($"Removing shortcut {Path.GetFileName(path)}...");
                        if (!IsBroken(Shortcut.GetTarget(path)))
                            throw new InvalidOperationException("Changed since the scan; skipped. Scan again.");
                        BackUp(path, context.BackupDirectory);
                        File.Delete(path);
                        result.ItemsRemoved++;
                        result.CleanedEntryKeys.Add(entry.Key);
                    }
                    catch (Exception ex)
                    {
                        result.ItemsFailed++;
                        result.Errors.Add($"{path}: {ex.Message}");
                    }
                }
            }
            return results;
        }, ct);

    private static void BackUp(string path, string backupDirectory)
    {
        var prefix = Path.Combine(backupDirectory, $"shortcut-{DateTime.Now:yyyyMMdd-HHmmss}-");
        var name = Path.GetFileName(path);
        var copy = prefix + name;
        // Shortcuts from different folders can share a name.
        for (int n = 2; File.Exists(copy); n++) copy = $"{prefix}{n}-{name}";
        File.Copy(path, copy);
    }
}
