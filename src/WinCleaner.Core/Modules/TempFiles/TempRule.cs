using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.TempFiles;

/// <summary>A kind of temporary data, such as "Windows temp files" or "Chrome cache".</summary>
public abstract class TempRule
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Category { get; init; }

    public string Description { get; init; } = "";

    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    public bool DefaultChecked { get; init; }

    public bool RequiresAdmin { get; init; }

    public abstract CleanupGroup Scan(CleanerContext ctx, CancellationToken ct);

    public abstract CleanResult Clean(CleanupGroup group, CleanerContext ctx, CancellationToken ct);

    protected CleanupGroup NewGroup(CleanerContext ctx) => new()
    {
        Id = Id,
        Name = Name,
        Category = Category,
        Description = Description,
        Risk = Risk,
        DefaultChecked = DefaultChecked,
        RequiresAdmin = RequiresAdmin,
        Available = !RequiresAdmin || ctx.IsElevated,
        Notice = RequiresAdmin && !ctx.IsElevated ? "Requires administrator" : null,
    };
}

/// <summary>How a folder rule lists its items in the detail list.</summary>
public enum EntryMode
{
    /// <summary>Each file or folder directly under the root is one entry (good for %TEMP%).</summary>
    Children,

    /// <summary>Each root folder is one entry (good for browser caches with one folder per profile).</summary>
    WholeRoot,
}

/// <summary>Cleans files in one or more folders, matched by <see cref="PathPattern"/>.</summary>
public sealed class FolderRule : TempRule
{
    public required string[] Roots { get; init; }

    public string FilePattern { get; init; } = "*";

    public bool Recurse { get; init; } = true;

    public EntryMode Mode { get; init; } = EntryMode.Children;

    /// <summary>Overrides the minimum file age setting. Use <see cref="TimeSpan.Zero"/> for caches.</summary>
    public TimeSpan? MinAge { get; init; }

    /// <summary>
    /// Names of folders directly under a root that are kept whole while any file in them is in use. For programs that
    /// unpack themselves and read the files later: most of those files aren't locked, so their age alone would not save them.
    /// </summary>
    public string[] KeepWholeWhenInUse { get; init; } = [];

    private bool MustKeepWhole(DirectoryInfo dir, CancellationToken ct) =>
        KeepWholeWhenInUse.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, dir.Name)) && FileWalker.HasFileInUse(dir, ct);

    private sealed record Target(string Path, bool IsFile, bool IsRoot);

    private DateTime Cutoff(CleanerContext ctx) => DateTime.UtcNow - (MinAge ?? ctx.MinFileAge);

    public override CleanupGroup Scan(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx);
        var cutoff = Cutoff(ctx);

        foreach (var root in Roots.SelectMany(PathPattern.Expand).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var rootDir = new DirectoryInfo(root);

            if (Mode == EntryMode.WholeRoot)
            {
                long bytes = 0;
                int files = 0;
                FileWalker.Measure(rootDir, FilePattern, Recurse, cutoff, ref bytes, ref files, ct);
                if (files > 0)
                {
                    group.Entries.Add(new CleanupEntry
                    {
                        Key = rootDir.FullName,
                        Display = rootDir.FullName,
                        Bytes = bytes,
                        FileCount = files,
                        Tag = new Target(rootDir.FullName, IsFile: false, IsRoot: true),
                    });
                }
                continue;
            }

            foreach (var child in FileWalker.Children(rootDir))
            {
                ct.ThrowIfCancellationRequested();
                if (FileWalker.IsReparsePoint(child)) continue;

                if (child is FileInfo file)
                {
                    if (!System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(FilePattern, file.Name)) continue;
                    if (!FileWalker.IsOldEnough(file, cutoff)) continue;
                    long len;
                    try { len = file.Length; } catch { continue; }
                    group.Entries.Add(new CleanupEntry
                    {
                        Key = file.FullName,
                        Display = file.FullName,
                        Bytes = len,
                        FileCount = 1,
                        Tag = new Target(file.FullName, IsFile: true, IsRoot: false),
                    });
                }
                else if (child is DirectoryInfo dir && Recurse)
                {
                    long bytes = 0;
                    int files = 0;
                    FileWalker.Measure(dir, FilePattern, Recurse, cutoff, ref bytes, ref files, ct);
                    // Also offer old folders that contain nothing but empty folders.
                    bool emptyLeftover = files == 0 && FileWalker.IsFolderOldEnough(dir, cutoff) && FileWalker.IsTreeEmpty(dir);
                    if (files == 0 && !emptyLeftover) continue;
                    if (MustKeepWhole(dir, ct)) continue;
                    group.Entries.Add(new CleanupEntry
                    {
                        Key = dir.FullName,
                        Display = dir.FullName + "\\",
                        Detail = emptyLeftover ? "Empty folder" : null,
                        Bytes = bytes,
                        FileCount = files,
                        Tag = new Target(dir.FullName, IsFile: false, IsRoot: false),
                    });
                }
            }
        }

        return group;
    }

    public override CleanResult Clean(CleanupGroup group, CleanerContext ctx, CancellationToken ct)
    {
        var result = new CleanResult();
        var cutoff = Cutoff(ctx);

        foreach (var entry in group.Entries.Where(e => e.Included))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Tag is not Target t) continue;
            int removedBefore = result.ItemsRemoved;

            if (t.IsFile)
            {
                var f = new FileInfo(t.Path);
                if (f.Exists && !FileWalker.IsReparsePoint(f) && FileWalker.IsOldEnough(f, cutoff))
                    FileWalker.TryDeleteFile(f, result);
            }
            else
            {
                var d = new DirectoryInfo(t.Path);
                if (d.Exists && !FileWalker.IsReparsePoint(d) && !MustKeepWhole(d, ct))
                {
                    FileWalker.DeleteTree(d, FilePattern, Recurse, cutoff, removeSelf: !t.IsRoot, result, ct);
                    d.Refresh();
                    if (!t.IsRoot && !d.Exists && result.ItemsRemoved == removedBefore)
                        result.ItemsRemoved++; // an empty leftover folder was removed
                }
            }

            if (result.ItemsRemoved > removedBefore) result.CleanedEntryKeys.Add(entry.Key);
        }

        return result;
    }
}
