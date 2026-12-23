using System.Text.Json;
using System.Text.Json.Serialization;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.State;

/// <summary>How often an entry (a folder, file, PATH segment, ...) was cleaned.</summary>
public sealed class EntryHistory
{
    public int TimesCleaned { get; set; }

    public DateTime LastCleanedUtc { get; set; }
}

/// <summary>What the app remembers about one cleanup group.</summary>
public sealed class GroupHistory
{
    public int TimesCleaned { get; set; }

    public DateTime? LastCleanedUtc { get; set; }

    public long TotalBytesCleaned { get; set; }

    /// <summary>The user's last checkbox choice; null means "use the group default".</summary>
    public bool? Checked { get; set; }

    public Dictionary<string, EntryHistory> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CleanupLogRecord
{
    public DateTime WhenUtc { get; set; }

    public string Module { get; set; } = "";

    public int Groups { get; set; }

    public long BytesFreed { get; set; }

    public int ItemsRemoved { get; set; }

    public int ItemsFailed { get; set; }
}

/// <summary>
/// Saved settings and cleanup history. Stored as JSON in %LocalAppData%\WinCleaner\state.json.
/// </summary>
public sealed class AppState
{
    private const int MaxEntriesPerGroup = 500;
    private const int MaxLog = 100;

    public int MinFileAgeHours { get; set; } = 24;

    /// <summary>A group goes into "Recent cleanups" once it has been cleaned at least this many times.</summary>
    public int RecentThreshold { get; set; } = 1;

    public bool DarkTheme { get; set; }

    /// <summary>Folders, besides the desktop, to check for broken shortcuts.</summary>
    public List<string> ShortcutFolders { get; set; } = [];

    public bool ShortcutSubfolders { get; set; } = true;

    /// <summary>Folders to search for build output.</summary>
    public List<string> ProjectFolders { get; set; } = [];

    /// <summary>Ids of the modules whose "Show All" box is checked.</summary>
    public HashSet<string> ShowAllModules { get; set; } = [];

    public Dictionary<string, GroupHistory> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> ExcludedEntries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CleanupLogRecord> Log { get; set; } = [];

    [JsonIgnore]
    public string FilePath { get; private set; } = "";

    public GroupHistory History(string groupId)
    {
        if (!Groups.TryGetValue(groupId, out var h))
        {
            h = new GroupHistory();
            Groups[groupId] = h;
        }
        return h;
    }

    public GroupHistory? FindHistory(string groupId) => Groups.GetValueOrDefault(groupId);

    public bool IsRecent(string groupId) =>
        Groups.TryGetValue(groupId, out var h) && h.TimesCleaned >= Math.Max(1, RecentThreshold);

    /// <summary>The checkbox state to show for a group: the remembered choice, else checked if it was cleaned before, else the default.</summary>
    public bool ResolveChecked(CleanupGroup group)
    {
        var h = FindHistory(group.Id);
        if (h?.Checked is bool remembered) return remembered;
        if (h is { TimesCleaned: > 0 }) return true;
        return group.DefaultChecked;
    }

    public bool IsExcluded(string entryKey) => ExcludedEntries.Contains(entryKey);

    public void SetExcluded(string entryKey, bool excluded)
    {
        if (excluded) ExcludedEntries.Add(entryKey);
        else ExcludedEntries.Remove(entryKey);
    }

    public void RecordClean(string moduleId, CleanupGroup group, CleanResult result)
    {
        var h = History(group.Id);
        h.TimesCleaned++;
        h.LastCleanedUtc = DateTime.UtcNow;
        h.TotalBytesCleaned += result.BytesFreed;
        foreach (var key in result.CleanedEntryKeys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!h.Entries.TryGetValue(key, out var eh))
            {
                eh = new EntryHistory();
                h.Entries[key] = eh;
            }
            eh.TimesCleaned++;
            eh.LastCleanedUtc = DateTime.UtcNow;
        }

        // Keep the file small: drop the least-used entries.
        if (h.Entries.Count > MaxEntriesPerGroup)
        {
            foreach (var stale in h.Entries.OrderBy(kv => kv.Value.TimesCleaned).ThenBy(kv => kv.Value.LastCleanedUtc)
                         .Take(h.Entries.Count - MaxEntriesPerGroup).Select(kv => kv.Key).ToList())
            {
                h.Entries.Remove(stale);
            }
        }
    }

    public void AddLog(CleanupLogRecord record)
    {
        Log.Add(record);
        if (Log.Count > MaxLog) Log.RemoveRange(0, Log.Count - MaxLog);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppState Load(string? path = null)
    {
        path ??= Path.Combine(SystemInfo.AppDataDirectory, "state.json");
        AppState state;
        try
        {
            state = File.Exists(path)
                ? JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), JsonOptions) ?? new AppState()
                : new AppState();
        }
        catch
        {
            // A broken state file should never stop the app. Keep a copy and start fresh.
            try { File.Copy(path, path + ".bad", overwrite: true); } catch { /* ignore */ }
            state = new AppState();
        }

        // Deserialization drops the case-insensitive comparers; put them back.
        state.Groups = new Dictionary<string, GroupHistory>(state.Groups ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var g in state.Groups.Values)
            g.Entries = new Dictionary<string, EntryHistory>(g.Entries ?? [], StringComparer.OrdinalIgnoreCase);
        state.ExcludedEntries = new HashSet<string>(state.ExcludedEntries ?? [], StringComparer.OrdinalIgnoreCase);
        state.Log ??= [];
        state.ShortcutFolders ??= [];
        state.ProjectFolders ??= [];
        state.ShowAllModules ??= [];
        state.FilePath = path;
        return state;
    }

    public void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
