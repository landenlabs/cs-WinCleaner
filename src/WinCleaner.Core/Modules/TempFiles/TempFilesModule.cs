using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.TempFiles;

public sealed class TempFilesModule : ICleanerModule
{
    private readonly IReadOnlyList<TempRule> _rules;

    public TempFilesModule(IReadOnlyList<TempRule>? rules = null)
    {
        _rules = rules ?? TempRuleCatalog.CreateDefault();
    }

    public string Id => "tempfiles";

    public string Title => "Temporary Files";

    public string Description => "Temporary files, caches, logs and crash dumps from Windows, browsers and apps.";

    public bool ReportsSize => true;

    public string? AdminNote => "Windows temp files, blue screen and kernel dumps, Prefetch, Windows Update caches and logs";

    public string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups)
    {
        bool Selected(string id) => groups.Any(g => g.Id == id && g.Entries.Any(e => e.Included));

        var apps = new List<(string, string)>();
        if (Selected("dev.ide")) apps.AddRange(RunningApps.Ides);
        if (Selected("dev.visualstudio")) apps.Add(("devenv", "Visual Studio"));
        if (Selected("app.slack")) apps.Add(("slack", "Slack"));
        if (Selected("app.teams2")) apps.Add(("ms-teams", "Microsoft Teams"));
        var warnings = new List<string>();
        var running = RunningApps.Find(apps);
        if (running.Count > 0) warnings.Add($"Close these programs first, or files in use are skipped: {string.Join(", ", running)}.");
        if ((Selected("dev.gradle") || Selected("dev.gradledist")) && RunningApps.Find([("java", "Java")]).Count > 0)
            warnings.Add("Java is running and may be a Gradle daemon. Stop builds and run \"gradlew --stop\" first, or the Gradle cache may be left incomplete.");
        return warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = new List<CleanupGroup>();
            foreach (var rule in _rules)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"Scanning {rule.Name}...");
                try
                {
                    groups.Add(rule.Scan(context, ct));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    groups.Add(new CleanupGroup
                    {
                        Id = rule.Id, Name = rule.Name, Category = rule.Category, Description = rule.Description,
                        Available = false, Notice = "Scan failed: " + ex.Message,
                    });
                }
            }
            return groups;
        }, ct);

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            foreach (var group in groups)
            {
                ct.ThrowIfCancellationRequested();
                var rule = _rules.FirstOrDefault(r => r.Id == group.Id);
                if (rule is null) continue;
                progress?.Report($"Cleaning {group.Name}...");
                results[group.Id] = rule.Clean(group, context, ct);
            }
            return results;
        }, ct);
}
