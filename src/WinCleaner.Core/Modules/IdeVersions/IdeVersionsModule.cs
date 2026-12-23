using System.Text.Json;
using System.Text.RegularExpressions;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.IdeVersions;

/// <summary>
/// Finds the data folders that Android Studio and JetBrains IDEs leave in %LocalAppData% after an upgrade.
/// Each version has its own folder. The newest one of each product, and any version that is still
/// installed, is never offered. Settings, plugins and scratch files (in %AppData%) are not touched.
/// </summary>
public sealed partial class IdeVersionsModule(IReadOnlyList<string>? roots = null) : ICleanerModule
{
    private const string LocalHistory = "LocalHistory";

    private readonly IReadOnlyList<string> _roots = roots ?? [@"%LocalAppData%\Google", @"%LocalAppData%\JetBrains"];

    private sealed record Target(string Root, string Path, bool History);

    private sealed record OldVersion(DirectoryInfo Folder, string Reason);

    public string Id => "ideversions";

    public string Title => "Old IDE Versions";

    public string Description => "Caches left behind by earlier versions of Android Studio and JetBrains IDEs.";

    public bool ReportsSize => true;

    /// <summary>A product name and a version that starts with a year, such as AndroidStudio2025.2.3.</summary>
    [GeneratedRegex(@"^(?<product>[A-Za-z][A-Za-z\-]*)(?<version>20\d\d\.\d+(\.\d+)?)$")]
    private static partial Regex FolderName();

    public string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups)
    {
        var running = RunningApps.Find(RunningApps.Ides);
        return running.Count == 0 ? null : $"{string.Join(", ", running)} is running. Close it first for the best result.";
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var caches = new CleanupGroup
            {
                Id = "ide.old.caches", Name = "Caches of old IDE versions", Category = "IDE", Risk = RiskLevel.Low,
                Description = "Indexes, caches and logs of versions you have upgraded from. The newest version and installed versions are kept, " +
                              "and so are settings and plugins. If you reinstall an old version, it builds these again.",
            };
            var history = new CleanupGroup
            {
                Id = "ide.old.history", Name = "Local History of old IDE versions", Category = "IDE", Risk = RiskLevel.Medium,
                Description = "Earlier copies of files you edited (Local History). This can't be rebuilt. " +
                              "Clean it only if you don't need to recover old edits.",
            };

            foreach (var root in _roots.SelectMany(PathPattern.Expand))
            {
                foreach (var old in FindOldVersions(root))
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report($"Measuring {old.Folder.Name}...");
                    foreach (bool isHistory in new[] { false, true })
                    {
                        long bytes = 0;
                        int files = 0;
                        foreach (var item in Contents(old.Folder, isHistory))
                        {
                            if (item is DirectoryInfo dir)
                            {
                                FileWalker.Measure(dir, "*", true, DateTime.MaxValue, ref bytes, ref files, ct);
                            }
                            else if (item is FileInfo file)
                            {
                                try { bytes += file.Length; files++; } catch (IOException) { /* vanished while scanning */ }
                            }
                        }
                        if (files == 0) continue;
                        var path = isHistory ? Path.Combine(old.Folder.FullName, LocalHistory) : old.Folder.FullName;
                        (isHistory ? history : caches).Entries.Add(new CleanupEntry
                        {
                            Key = path, Display = path, Detail = $"{old.Reason}   Last used: {old.Folder.LastWriteTime:d}",
                            Bytes = bytes, FileCount = files, Tag = new Target(root, old.Folder.FullName, isHistory),
                        });
                    }
                }
            }
            return [caches, history];
        }, ct);

    /// <summary>The items in a version's folder: only Local History, or everything else. Links are left out.</summary>
    private static IEnumerable<FileSystemInfo> Contents(DirectoryInfo folder, bool history) =>
        FileWalker.Children(folder).Where(i => !FileWalker.IsReparsePoint(i) &&
            i.Name.Equals(LocalHistory, StringComparison.OrdinalIgnoreCase) == history);

    private static List<OldVersion> FindOldVersions(string root)
    {
        var old = new List<OldVersion>();
        var products = FileWalker.Directories(new DirectoryInfo(root))
            .Select(d => (Folder: d, Match: FolderName().Match(d.Name)))
            .Where(x => x.Match.Success)
            .GroupBy(x => x.Match.Groups["product"].Value, StringComparer.OrdinalIgnoreCase);
        foreach (var product in products)
        {
            var versions = product.OrderByDescending(x => Version.Parse(x.Match.Groups["version"].Value)).ToList();
            foreach (var (folder, _) in versions.Skip(1))
            {
                if (SupersededReason(folder, versions[0].Folder.Name) is { } reason) old.Add(new OldVersion(folder, reason));
            }
        }
        return old;
    }

    /// <summary>
    /// Says why a version's data is no longer needed, or returns null when that version is, or may be, installed.
    /// The .home file holds the program folder, and product-info.json there names the data folder it uses now.
    /// </summary>
    private static string? SupersededReason(DirectoryInfo folder, string newest)
    {
        try
        {
            var homeFile = Path.Combine(folder.FullName, ".home");
            if (!File.Exists(homeFile)) return $"Newer version found: {newest}. Install folder not recorded.";
            var home = File.ReadAllText(homeFile).Trim();
            switch (PathCheck.Check(home))
            {
                case PathStatus.Missing: return $"No longer installed in {home}";
                case not PathStatus.Exists: return null;
            }
            var infoFile = Path.Combine(home, "product-info.json");
            if (!File.Exists(infoFile)) return null;
            using var info = JsonDocument.Parse(File.ReadAllText(infoFile));
            if (!info.RootElement.TryGetProperty("dataDirectoryName", out var name) || name.GetString() is not { Length: > 0 } current) return null;
            return current.Equals(folder.Name, StringComparison.OrdinalIgnoreCase) ? null : $"Upgraded to {current}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null; // can't tell, so keep it
        }
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            // Check again: an IDE may have been installed since the scan. Done once, before .home files are deleted.
            var stillOld = _roots.SelectMany(PathPattern.Expand).SelectMany(FindOldVersions)
                .Select(o => o.Folder.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups)
            {
                var result = results[group.Id] = new CleanResult();
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Tag is not Target target) continue;
                    if (!stillOld.Contains(target.Path))
                    {
                        result.ItemsFailed++;
                        result.Errors.Add($"{target.Path}: now in use or gone; skipped. Scan again.");
                        continue;
                    }

                    progress?.Report($"Cleaning {entry.Display}...");
                    int before = result.ItemsRemoved;
                    var folder = new DirectoryInfo(target.Path);
                    foreach (var item in Contents(folder, target.History))
                    {
                        if (item is DirectoryInfo dir) FileWalker.ForceDeleteTree(dir, result, ct);
                        else if (item is FileInfo file) FileWalker.TryDeleteFile(file, result);
                    }
                    try
                    {
                        if (!FileWalker.Children(folder).Any()) folder.Delete(recursive: false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // In use or not empty: leave it.
                    }
                    if (result.ItemsRemoved > before) result.CleanedEntryKeys.Add(entry.Key);
                }
            }
            return results;
        }, ct);
}
