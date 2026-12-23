namespace WinCleaner.Core;

/// <summary>How risky it is to clean a group. Drives default selection and UI hints.</summary>
public enum RiskLevel
{
    Safe,
    Low,
    Medium,
    High,
}

/// <summary>
/// One removable item inside a group: a file, a top-level folder, a PATH segment,
/// a registry value, a service, and so on. Each module decides what an entry means.
/// </summary>
public sealed class CleanupEntry
{
    /// <summary>Stable identifier. Used to remember exclusions and how often this item was cleaned.</summary>
    public required string Key { get; init; }

    public required string Display { get; init; }

    /// <summary>Extra info, such as the reason an item is flagged.</summary>
    public string? Detail { get; init; }

    public long Bytes { get; set; }

    public int FileCount { get; set; }

    /// <summary>false when the user unchecked this item in the detail list.</summary>
    public bool Included { get; set; } = true;

    /// <summary>Module-private data needed to clean this entry.</summary>
    public object? Tag { get; init; }

    /// <summary>For a shortcut: the file or folder it points to. It may not exist.</summary>
    public string? TargetPath { get; init; }
}

/// <summary>A category of cleanable items that the user enables or disables with one checkbox.</summary>
public sealed class CleanupGroup
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Category { get; init; }

    public string Description { get; init; } = "";

    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    /// <summary>Selection used when the user has no remembered choice for this group.</summary>
    public bool DefaultChecked { get; init; }

    public bool RequiresAdmin { get; init; }

    /// <summary>true for "Show All" lists: they show everything, good or bad, and can't be cleaned.</summary>
    public bool InfoOnly { get; init; }

    /// <summary>false when the group can't be cleaned right now, for example because admin rights are needed.</summary>
    public bool Available { get; set; } = true;

    /// <summary>Short status shown next to the group, e.g. "Requires administrator".</summary>
    public string? Notice { get; set; }

    public List<CleanupEntry> Entries { get; } = [];

    public long TotalBytes => Entries.Sum(e => e.Bytes);

    public long IncludedBytes => Entries.Where(e => e.Included).Sum(e => e.Bytes);

    public int TotalFiles => Entries.Sum(e => e.FileCount);

    public int IncludedFiles => Entries.Where(e => e.Included).Sum(e => e.FileCount);

    public object? Tag { get; init; }
}

/// <summary>Helpers for "Show All" lists.</summary>
public static class InfoGroup
{
    public static CleanupGroup Create(string id, string name, string category, string description) => new()
    {
        Id = "all." + id, Name = name, Category = category, Description = description,
        InfoOnly = true, Available = false, Notice = "Information only",
    };

    public static void AddInfo(this CleanupGroup group, string display, string detail, string? path = null, string? target = null) =>
        group.Entries.Add(new CleanupEntry
        {
            Key = $"{group.Id}|{group.Entries.Count}", Display = display, Detail = detail, FileCount = 1, Tag = path, TargetPath = target,
        });
}

public sealed class CleanResult
{
    public long BytesFreed { get; set; }

    public int ItemsRemoved { get; set; }

    public int ItemsFailed { get; set; }

    /// <summary>Keys of the entries that were cleaned (fully or in part). Used for history.</summary>
    public List<string> CleanedEntryKeys { get; } = [];

    public List<string> Errors { get; } = [];

    public void Add(CleanResult other)
    {
        BytesFreed += other.BytesFreed;
        ItemsRemoved += other.ItemsRemoved;
        ItemsFailed += other.ItemsFailed;
        CleanedEntryKeys.AddRange(other.CleanedEntryKeys);
        Errors.AddRange(other.Errors.Take(Math.Max(0, 200 - Errors.Count)));
    }
}

public sealed class CleanerContext
{
    /// <summary>Temp files newer than this are kept because they may still be in use.</summary>
    public TimeSpan MinFileAge { get; init; } = TimeSpan.FromHours(24);

    public bool IsElevated { get; init; }

    /// <summary>Also return <see cref="CleanupGroup.InfoOnly"/> groups that list every item, not only problems.</summary>
    public bool ShowAll { get; init; }

    /// <summary>Extra folders to check for broken shortcuts, from Settings. May hold %VARIABLES%.</summary>
    public IReadOnlyList<string> ShortcutFolders { get; init; } = [];

    public bool ShortcutSubfolders { get; init; } = true;

    /// <summary>Folders to search for build output, from Settings. May hold %VARIABLES%.</summary>
    public IReadOnlyList<string> ProjectFolders { get; init; } = [];

    /// <summary>Folder for backups (environment values, registry exports, shortcuts).</summary>
    public required string BackupDirectory { get; init; }
}

/// <summary>A cleanup area: temp files, environment variables, Store leftovers, startup items, and so on.</summary>
public interface ICleanerModule
{
    string Id { get; }

    string Title { get; }

    string Description { get; }

    /// <summary>false for modules where size on disk means nothing (environment variables, services).</summary>
    bool ReportsSize { get; }

    /// <summary>true when the module can list every item, not only the ones to clean.</summary>
    bool SupportsShowAll => false;

    /// <summary>true when the module only lists things and never cleans. Its page goes under "Status".</summary>
    bool ReportOnly => false;

    /// <summary>What in this module needs administrator rights, or null when nothing does. Marks the page in the navigation panel.</summary>
    string? AdminNote => null;

    /// <summary>Something to warn about before cleaning these groups, such as a program that must be closed first.</summary>
    string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups) => null;

    Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct);

    /// <summary>Cleans the included entries of the given groups. Returns a result for each group id.</summary>
    Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct);
}
