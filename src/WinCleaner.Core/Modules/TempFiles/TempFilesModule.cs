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

    public string? AdminNote => "Windows temp files, Prefetch, Windows Update caches and logs";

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
