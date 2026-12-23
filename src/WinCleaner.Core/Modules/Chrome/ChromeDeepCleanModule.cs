using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.Chrome;

/// <summary>
/// Removes the traces Chrome leaves behind: caches, history, cookies, sessions and site storage in every profile,
/// plus Chrome's temp files, jump list and Prefetch entries, and the Windows DNS / ARP / NetBIOS caches.
/// Bookmarks, saved passwords, extensions and settings are never listed. Based on py-browser-tool's --clean-deep.
/// </summary>
public sealed class ChromeDeepCleanModule : ICleanerModule
{
    private const int RecentDownloadHours = 6;

    /// <summary>Jump-list file name (a hash of the AppID) that Windows uses for Google Chrome.</summary>
    private const string JumpListId = "5d696d521de238c3";

    /// <summary>A SQLite database and the files that belong to it. The database itself must come first.</summary>
    private static readonly string[] DatabaseSuffixes = ["", "-journal", "-wal", "-shm"];

    /// <summary>A group of items removed from every profile. Each item is also looked for in the profile's Network folder.</summary>
    private sealed record ProfileRule(string Id, string Name, string Description, RiskLevel Risk, bool DefaultChecked, string[] Items);

    private sealed record Install(string Name, string Root);

    private sealed record Profile(string Label, string Folder);

    /// <summary>Files or folders that are cleaned together.</summary>
    private sealed record FileTarget(IReadOnlyList<string> Paths, DateTime CutoffUtc);

    private sealed record CommandTarget(string Exe, string Arguments);

    private static readonly ProfileRule[] ProfileRules =
    [
        new("chrome.cache", "Caches", "Cached pages, scripts and graphics. Chrome downloads or rebuilds them as needed.",
            RiskLevel.Safe, true,
            ["Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", "Shared Dictionary", "Download Service", "Affiliation Database"]),
        new("chrome.history", "Browsing and download history",
            "Visited pages, the download list, most-visited sites, site icons, address bar suggestions and media history. The downloaded files are kept.",
            RiskLevel.Medium, false,
            ["History", "Visited Links", "Top Sites", "Shortcuts", "Favicons", "Network Action Predictor", "HistoryEmbeddings", "Media History", "DownloadMetadata"]),
        new("chrome.cookies", "Cookies", "Signs you out of websites in every listed profile.",
            RiskLevel.High, false, ["Cookies"]),
        new("chrome.sessions", "Open tabs and sessions", "Chrome can't reopen the tabs and windows from your last session after this.",
            RiskLevel.Medium, false, ["Sessions", "Sessions_Encrypted"]),
        new("chrome.sitestorage", "Site storage",
            "Data that websites and web apps keep in Chrome, including offline data that was never uploaded. Signs you out of web apps.",
            RiskLevel.High, false,
            ["Local Storage", "Session Storage", "IndexedDB", "File System", "Service Worker", "blob_storage", "SharedStorage", "Platform Notifications"]),
        new("chrome.tracking", "Advertising and network records",
            "Ad topics and interest groups, bounce tracking (DIPS), trust tokens, network reports, and the list of sites that asked for HTTPS only.",
            RiskLevel.Low, false,
            [
                "Conversions", "InterestGroups", "BrowsingTopicsSiteData", "BrowsingTopicsState", "DIPS", "Trust Tokens",
                "heavy_ad_intervention_opt_out.db", "Reporting and NEL", "Network Persistent State", "TransportSecurity",
                "SCT Auditing Pending Reports",
            ]),
    ];

    /// <summary>Items in the User Data folder that all profiles share.</summary>
    private static readonly string[] SharedItems =
        ["Crashpad", "GrShaderCache", "ShaderCache", "GraphiteDawnCache", "GPUPersistentCache", "Local Traces", "BrowserMetrics"];

    public string Id => "chrome";

    public string Title => "Chrome Deep Clean";

    public string Description =>
        "Traces of browsing in every Chrome profile and in Windows. Bookmarks, passwords and extensions are kept. Close Chrome first.";

    public bool ReportsSize => true;

    public string? AdminNote => "Chrome Prefetch entries and the ARP and NetBIOS caches";

    public string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups)
    {
        if (!groups.Any(g => g.Entries.Any(e => e.Included && e.Tag is FileTarget))) return null;
        var running = Process.GetProcessesByName("chrome");
        foreach (var p in running) p.Dispose();
        return running.Length == 0
            ? null
            : "Chrome is running. Close it first, including its notification area icon. Otherwise files in use are skipped and Chrome may write others again.";
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var installs = FindInstalls();
            var profiles = installs.SelectMany(FindProfiles).ToList();
            var groups = new List<CleanupGroup>();

            foreach (var rule in ProfileRules)
            {
                progress?.Report($"Scanning Chrome: {rule.Name}...");
                groups.Add(ScanProfiles(rule, profiles, ct));
            }

            progress?.Report("Scanning Chrome: shared files...");
            var shared = NewGroup(context, "chrome.shared", "Crash reports and shared caches", "Chrome",
                "Crash reports, traces, usage metrics and graphics caches shared by all profiles.", RiskLevel.Safe, defaultChecked: true);
            foreach (var install in installs)
                foreach (var item in SharedItems)
                    AddFiles(shared, $"{install.Name}: {item}", [Path.Combine(install.Root, item)], DateTime.MaxValue, ct);
            groups.Add(shared);

            groups.Add(ScanTemp(context, ct));
            groups.Add(ScanJumpList(context, ct));
            groups.Add(ScanPrefetch(context, ct));

            var dns = NewGroup(context, "chrome.dns", "DNS cache", "Windows",
                "The names of websites this PC looked up recently. Windows looks them up again as needed.", RiskLevel.Safe, defaultChecked: true);
            AddCommand(dns, "Flush the DNS cache", "ipconfig.exe", "/flushdns");
            groups.Add(dns);

            var network = NewGroup(context, "chrome.netcache", "ARP and NetBIOS caches", "Windows",
                "Addresses of devices on your local network. Windows finds them again as needed.", RiskLevel.Safe, defaultChecked: true, requiresAdmin: true);
            AddCommand(network, "Clear the ARP cache", "netsh.exe", "interface ip delete arpcache");
            AddCommand(network, "Reload the NetBIOS name cache", "nbtstat.exe", "-R");
            groups.Add(network);

            progress?.Report("Listing recent downloads...");
            groups.Add(ListRecentDownloads(profiles, ct));
            return groups;
        }, ct);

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
                    ct.ThrowIfCancellationRequested();
                    progress?.Report($"Cleaning {group.Name}: {entry.Display}...");
                    int removedBefore = result.ItemsRemoved;
                    if (entry.Tag is FileTarget files) DeleteFiles(files, result, ct);
                    else if (entry.Tag is CommandTarget command) RunCommand(entry.Display, command, result);
                    if (result.ItemsRemoved > removedBefore) result.CleanedEntryKeys.Add(entry.Key);
                }
            }
            return results;
        }, ct);

    // ---- Finding Chrome ----

    private static List<Install> FindInstalls()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Install[] candidates =
        [
            new("Chrome", Path.Combine(local, "Google", "Chrome", "User Data")),
            new("Chrome Beta", Path.Combine(local, "Google", "Chrome Beta", "User Data")),
            new("Chrome Canary", Path.Combine(local, "Google", "Chrome SxS", "User Data")),
            new("Chromium", Path.Combine(local, "Chromium", "User Data")),
        ];
        return candidates.Where(i => Directory.Exists(i.Root)).ToList();
    }

    private static IEnumerable<Profile> FindProfiles(Install install)
    {
        var info = ReadJson(Path.Combine(install.Root, "Local State"), "profile", "info_cache") as JsonObject;
        foreach (var dir in FileWalker.Directories(new DirectoryInfo(install.Root)).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (dir.Name != "Default" && !dir.Name.StartsWith("Profile", StringComparison.Ordinal)) continue;
            var name = AsText((info?[dir.Name] as JsonObject)?["name"]);
            yield return new Profile($"{install.Name}, {dir.Name}{(name is null ? "" : $" ({name})")}", dir.FullName);
        }
    }

    /// <summary>Reads one value from a JSON file. Returns null when the file or the value is missing or damaged.</summary>
    private static JsonNode? ReadJson(string file, params string[] path)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var node = JsonNode.Parse(stream);
            foreach (var name in path) node = (node as JsonObject)?[name];
            return node;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static string? AsText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    // ---- Scanning ----

    private static CleanupGroup NewGroup(CleanerContext ctx, string id, string name, string category, string description,
        RiskLevel risk, bool defaultChecked, bool requiresAdmin = false) => new()
    {
        Id = id, Name = name, Category = category, Description = description, Risk = risk, DefaultChecked = defaultChecked,
        RequiresAdmin = requiresAdmin,
        Available = !requiresAdmin || ctx.IsElevated,
        Notice = requiresAdmin && !ctx.IsElevated ? "Requires administrator" : null,
    };

    private static CleanupGroup ScanProfiles(ProfileRule rule, IEnumerable<Profile> profiles, CancellationToken ct)
    {
        var group = new CleanupGroup
        {
            Id = rule.Id, Name = rule.Name, Category = "Chrome", Description = rule.Description,
            Risk = rule.Risk, DefaultChecked = rule.DefaultChecked,
        };
        foreach (var profile in profiles)
        {
            // Chrome 96 and later keep cookies and network records in the Network folder.
            foreach (var folder in new[] { "", "Network" })
            {
                foreach (var item in rule.Items)
                {
                    var path = Path.Combine(profile.Folder, folder, item);
                    AddFiles(group, $"{profile.Label}: {Path.Combine(folder, item)}",
                        DatabaseSuffixes.Select(s => path + s).ToList(), DateTime.MaxValue, ct);
                }
            }
        }
        return group;
    }

    /// <summary>
    /// Other programs built on Chromium use the same temp names, so the minimum file age applies here.
    /// </summary>
    private static CleanupGroup ScanTemp(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx, "chrome.temp", "Chrome temporary files", "Chrome",
            "chrome_* and scoped_dir* items in your %TEMP% folder. Items newer than the minimum age are kept.", RiskLevel.Safe, defaultChecked: true);
        var cutoff = DateTime.UtcNow - ctx.MinFileAge;
        foreach (var item in FileWalker.Children(new DirectoryInfo(Path.GetTempPath())))
        {
            if (item.Name.StartsWith("chrome_", StringComparison.OrdinalIgnoreCase) || item.Name.StartsWith("scoped_dir", StringComparison.OrdinalIgnoreCase))
                AddFiles(group, item.Name, [item.FullName], cutoff, ct);
        }
        return group;
    }

    private static CleanupGroup ScanJumpList(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx, "chrome.jumplist", "Chrome taskbar jump list", "Windows",
            "Recent and most-visited pages in the menu you get by right-clicking Chrome on the taskbar. Pages pinned there are removed too.",
            RiskLevel.Low, defaultChecked: false);
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (recent.Length == 0) return group;
        foreach (var kind in new[] { "automatic", "custom" })
        {
            var file = Path.Combine(recent, kind + "Destinations", $"{JumpListId}.{kind}Destinations-ms");
            AddFiles(group, Path.GetFileName(file), [file], DateTime.MaxValue, ct);
        }
        return group;
    }

    private static CleanupGroup ScanPrefetch(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx, "chrome.prefetch", "Chrome Prefetch entries", "Windows",
            "Windows' records of when Chrome was started. Chrome may start slower the next time.",
            RiskLevel.Low, defaultChecked: false, requiresAdmin: true);
        var folder = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch"));
        foreach (var file in FileWalker.Files(folder, "CHROME.EXE-*.pf"))
            AddFiles(group, file.Name, [file.FullName], DateTime.MaxValue, ct);
        return group;
    }

    /// <summary>Adds one entry for the paths that exist and hold files that are old enough. Links are skipped.</summary>
    private static void AddFiles(CleanupGroup group, string display, IReadOnlyList<string> paths, DateTime cutoffUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long bytes = 0;
        int files = 0;
        foreach (var path in paths)
        {
            var dir = new DirectoryInfo(path);
            if (dir.Exists)
            {
                if (!FileWalker.IsReparsePoint(dir)) FileWalker.Measure(dir, "*", recurse: true, cutoffUtc, ref bytes, ref files, ct);
                continue;
            }
            var file = new FileInfo(path);
            if (!file.Exists || FileWalker.IsReparsePoint(file) || !FileWalker.IsOldEnough(file, cutoffUtc)) continue;
            try
            {
                bytes += file.Length;
                files++;
            }
            catch (IOException)
            {
                // File vanished while scanning.
            }
        }
        if (files == 0) return;
        group.Entries.Add(new CleanupEntry
        {
            Key = paths[0], Display = display, Detail = paths[0], Bytes = bytes, FileCount = files, Tag = new FileTarget(paths, cutoffUtc),
        });
    }

    private static void AddCommand(CleanupGroup group, string display, string tool, string arguments)
    {
        var exe = SystemInfo.SystemTool(tool);
        if (!File.Exists(exe)) return;
        group.Entries.Add(new CleanupEntry
        {
            Key = $"{group.Id}|{tool}", Display = display, Detail = $"{tool} {arguments}", Tag = new CommandTarget(exe, arguments),
        });
    }

    private static CleanupGroup ListRecentDownloads(IEnumerable<Profile> profiles, CancellationToken ct)
    {
        var group = InfoGroup.Create("chrome.downloads", $"Downloads from the last {RecentDownloadHours} hours", "Chrome",
            "New files in your Downloads folder and in the download folders set in Chrome. They are listed as a reminder and never removed.");

        var folders = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") };
        foreach (var profile in profiles)
        {
            var preferences = ReadJson(Path.Combine(profile.Folder, "Preferences")) as JsonObject;
            foreach (var section in new[] { "download", "savefile" })
            {
                if (AsText((preferences?[section] as JsonObject)?["default_directory"]) is { } folder && Path.IsPathFullyQualified(folder))
                    folders.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
            }
        }

        var now = DateTime.UtcNow;
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var file in FileWalker.Files(new DirectoryInfo(folder), "*"))
            {
                try
                {
                    var age = now - file.CreationTimeUtc;
                    if (age > TimeSpan.FromHours(RecentDownloadHours) || file.Name == "desktop.ini") continue;
                    group.Entries.Add(new CleanupEntry
                    {
                        Key = file.FullName, Display = file.Name, Bytes = file.Length, FileCount = 1,
                        Detail = $"{file.CreationTime:t}, {folder}",
                    });
                }
                catch (IOException)
                {
                    // File vanished while listing.
                }
            }
        }
        return group;
    }

    // ---- Cleaning ----

    private static void DeleteFiles(FileTarget target, CleanResult result, CancellationToken ct)
    {
        foreach (var path in target.Paths)
        {
            var dir = new DirectoryInfo(path);
            if (dir.Exists)
            {
                if (!FileWalker.IsReparsePoint(dir)) FileWalker.DeleteTree(dir, "*", recurse: true, target.CutoffUtc, removeSelf: true, result, ct);
                continue;
            }
            var file = new FileInfo(path);
            if (!file.Exists || FileWalker.IsReparsePoint(file) || !FileWalker.IsOldEnough(file, target.CutoffUtc)) continue;
            // A database that is in use must keep its journal, or it could be damaged.
            if (!FileWalker.TryDeleteFile(file, result)) return;
        }
    }

    private static void RunCommand(string name, CommandTarget command, CleanResult result)
    {
        string error;
        try
        {
            var (exitCode, output) = SystemInfo.Run(command.Exe, command.Arguments, timeoutMs: 30_000);
            if (exitCode == 0)
            {
                result.ItemsRemoved++;
                return;
            }
            error = output.Length > 0 ? output : $"exit code {exitCode}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
        }
        result.ItemsFailed++;
        result.Errors.Add($"{name}: {error}");
    }
}
