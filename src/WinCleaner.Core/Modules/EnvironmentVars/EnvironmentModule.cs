using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.EnvironmentVars;

public enum EnvScope
{
    User,
    System,
}

/// <summary>
/// Finds problems in the saved (registry) environment variables: duplicate PATH entries,
/// entries for folders that no longer exist, empty entries, user PATH entries already in the
/// system PATH, and variables that point to missing folders.
/// Every change is backed up to a .reg file first.
/// </summary>
public sealed partial class EnvironmentModule : ICleanerModule
{
    private const string UserKeyPath = "Environment";
    private const string SystemKeyPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    /// <summary>Variables that must never be deleted, even if their folder looks missing.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "Path", "PATHEXT", "PSModulePath", "TEMP", "TMP", "ComSpec", "windir", "SystemRoot", "SystemDrive",
        "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles",
        "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
        "DriverData", "OneDrive", "OneDriveConsumer", "OneDriveCommercial", "PUBLIC", "ALLUSERSPROFILE",
        "NUMBER_OF_PROCESSORS", "OS", "PROCESSOR_ARCHITECTURE",
    };

    public string Id => "environment";

    public string Title => "Env Variables";

    public string Description => "Duplicate and dead entries in PATH and other path variables, and variables that point to missing folders.";

    public bool ReportsSize => false;

    public bool SupportsShowAll => true;

    public string? AdminNote => "system variables";

    private sealed record Variable(EnvScope Scope, string Name, string Value, RegistryValueKind Kind);

    /// <summary>Remove one segment of a list variable such as PATH.</summary>
    public sealed record SegmentRemoval(EnvScope Scope, string Variable, int Index, string Raw);

    /// <summary>Delete a whole variable.</summary>
    public sealed record VariableDeletion(EnvScope Scope, string Variable, string Value);

    private static RegistryKey? OpenKey(EnvScope scope, bool writable) => scope == EnvScope.User
        ? Registry.CurrentUser.OpenSubKey(UserKeyPath, writable)
        : Registry.LocalMachine.OpenSubKey(SystemKeyPath, writable);

    private static string FullKeyPath(EnvScope scope) => scope == EnvScope.User
        ? @"HKEY_CURRENT_USER\" + UserKeyPath
        : @"HKEY_LOCAL_MACHINE\" + SystemKeyPath;

    private static List<Variable> ReadAll(EnvScope scope)
    {
        var list = new List<Variable>();
        using var key = OpenKey(scope, writable: false);
        if (key is null) return list;
        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value) continue;
            list.Add(new Variable(scope, name, value, key.GetValueKind(name)));
        }
        return list;
    }

    private static bool IsPathList(Variable v)
    {
        if (v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Equals("PSModulePath", StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Name.Equals("PATHEXT", StringComparison.OrdinalIgnoreCase)) return false;
        // PYTHONPATH, CLASSPATH, and similar.
        return v.Name.EndsWith("PATH", StringComparison.OrdinalIgnoreCase) && (v.Value.Contains(';') || v.Value.Contains('\\'));
    }

    [GeneratedRegex(@"^(%[^%]+%|[A-Za-z]:\\)")]
    private static partial Regex AbsolutePathLike();

    private static string ScopeLabel(EnvScope s) => s == EnvScope.User ? "User" : "System";

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            progress?.Report("Reading environment variables...");
            var groups = new List<CleanupGroup>();
            var user = ReadAll(EnvScope.User);
            var system = ReadAll(EnvScope.System);

            var systemPath = system.FirstOrDefault(v => v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
            var systemPathSet = systemPath is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : systemPath.Value.Split(';').Where(s => s.Trim().Length > 0).Select(PathCheck.Normalize)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var v in system.Concat(user))
            {
                ct.ThrowIfCancellationRequested();
                if (IsPathList(v)) ScanList(v, groups, context, v.Scope == EnvScope.User && v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase) ? systemPathSet : null);
            }

            foreach (var scope in new[] { EnvScope.System, EnvScope.User })
            {
                var dead = MakeGroup(context, scope, "deadvars",
                    $"{ScopeLabel(scope)} variables that point to missing folders", RiskLevel.Medium, defaultChecked: false,
                    "Variables whose value is a single folder or file that no longer exists, often left by uninstalled tools (for example JAVA_HOME). Deleting removes the whole variable.");
                foreach (var v in (scope == EnvScope.User ? user : system))
                {
                    if (Protected.Contains(v.Name) || IsPathList(v) || v.Value.Contains(';')) continue;
                    if (!AbsolutePathLike().IsMatch(v.Value.Trim().Trim('"'))) continue;
                    if (PathCheck.Check(v.Value) != PathStatus.Missing) continue;
                    // A command such as "C:\...\ssh.exe user@host" is not a dead path when its program exists.
                    var exe = PathCheck.ExtractExecutable(v.Value);
                    if (exe is not null && PathCheck.CheckProgram(exe) != PathStatus.Missing) continue;
                    dead.Entries.Add(new CleanupEntry
                    {
                        Key = $"env|{scope}|{v.Name}|deadvar",
                        Display = $"{v.Name} = {v.Value}",
                        Detail = "Folder or file not found",
                        FileCount = 1,
                        Tag = new VariableDeletion(scope, v.Name, v.Value),
                    });
                }
                groups.Add(dead);
            }

            if (context.ShowAll)
            {
                AddAll(groups, EnvScope.User, user);
                AddAll(groups, EnvScope.System, system);
            }
            return groups;
        }, ct);

    /// <summary>"Show All": every variable, and every Path entry in search order.</summary>
    private static void AddAll(List<CleanupGroup> groups, EnvScope scope, List<Variable> variables)
    {
        string label = ScopeLabel(scope), id = label.ToLowerInvariant();
        var all = InfoGroup.Create($"env.{id}", $"All {label} variables", $"{label} variables", $"Every saved {label} environment variable.");
        foreach (var v in variables.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
        {
            var expanded = Environment.ExpandEnvironmentVariables(v.Value);
            all.AddInfo($"{v.Name} = {v.Value}", IsPathList(v)
                ? $"{v.Value.Split(';').Count(s => s.Trim().Length > 0)} entries"
                : expanded != v.Value ? "Expands to: " + expanded : "", expanded.Trim('"'));
        }
        groups.Add(all);

        var path = variables.FirstOrDefault(v => v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
        if (path is null) return;
        var entries = InfoGroup.Create($"env.{id}.path", $"All {label} Path entries", $"{label} variables", $"Every entry in the {label} Path, in search order.");
        var segments = path.Value.Split(';');
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i].Trim().Length == 0) continue;
            var status = PathCheck.Check(segments[i]) switch
            {
                PathStatus.Exists => "Found",
                PathStatus.Missing => "Not found",
                PathStatus.Unreachable => "Drive or share not checked or not available",
                _ => "Can't be checked",
            };
            entries.AddInfo(segments[i], $"Position {i + 1}: {status}", Environment.ExpandEnvironmentVariables(segments[i].Trim().Trim('"')));
        }
        groups.Add(entries);
    }

    private static void ScanList(Variable v, List<CleanupGroup> groups, CleanerContext ctx, HashSet<string>? systemPathSet)
    {
        string label = $"{ScopeLabel(v.Scope)} {v.Name}";
        var empty = MakeGroup(ctx, v.Scope, v.Name + ".empty", $"{label}: empty entries", RiskLevel.Safe, true,
            $"Blank entries (\";;\") in {label}. They do nothing.");
        var dup = MakeGroup(ctx, v.Scope, v.Name + ".dup", $"{label}: duplicate entries", RiskLevel.Safe, true,
            $"Folders listed more than once in {label}. The first one is kept.");
        var inSystem = MakeGroup(ctx, v.Scope, v.Name + ".insystem", $"{label}: already in System Path", RiskLevel.Low, true,
            "User Path entries that are also in the System Path. Windows puts the System Path first, so these copies are never used.");
        var missing = MakeGroup(ctx, v.Scope, v.Name + ".missing", $"{label}: folders that don't exist", RiskLevel.Low, true,
            $"Entries in {label} for folders that are gone, usually left by uninstalled programs.");
        var unreachable = MakeGroup(ctx, v.Scope, v.Name + ".unreachable", $"{label}: network or removable drives not available", RiskLevel.Medium, false,
            "Entries on network shares or drives that aren't connected right now. They may work again when the drive is back.");

        var segments = v.Value.Split(';');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var occurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < segments.Length; i++)
        {
            var raw = segments[i];
            var removal = new SegmentRemoval(v.Scope, v.Name, i, raw);
            string keyBase = $"env|{v.Scope}|{v.Name}";

            if (raw.Trim().Length == 0)
            {
                // A single trailing ';' is common and harmless, but still a blank entry.
                if (segments.Length == 1) continue;
                empty.Entries.Add(new CleanupEntry
                {
                    Key = $"{keyBase}|empty|{i}", Display = $"(blank entry at position {i + 1})", FileCount = 1, Tag = removal,
                });
                continue;
            }

            var norm = PathCheck.Normalize(raw);
            if (!seen.Add(norm))
            {
                int n = occurrences[norm] = occurrences.GetValueOrDefault(norm) + 1;
                dup.Entries.Add(new CleanupEntry
                {
                    Key = $"{keyBase}|dup|{norm}|{n}", Display = raw, Detail = $"Duplicate (position {i + 1})", FileCount = 1, Tag = removal,
                });
                continue;
            }

            if (systemPathSet?.Contains(norm) == true)
            {
                inSystem.Entries.Add(new CleanupEntry
                {
                    Key = $"{keyBase}|insystem|{norm}", Display = raw, Detail = "Also in System Path", FileCount = 1, Tag = removal,
                });
                continue;
            }

            switch (PathCheck.Check(raw))
            {
                case PathStatus.Missing:
                    missing.Entries.Add(new CleanupEntry
                    {
                        Key = $"{keyBase}|missing|{norm}", Display = raw,
                        Detail = raw.Contains('%') ? "Not found: " + Environment.ExpandEnvironmentVariables(raw) : "Not found",
                        FileCount = 1, Tag = removal,
                    });
                    break;
                case PathStatus.Unreachable:
                    unreachable.Entries.Add(new CleanupEntry
                    {
                        Key = $"{keyBase}|unreachable|{norm}", Display = raw, Detail = "Drive or share not available", FileCount = 1, Tag = removal,
                    });
                    break;
            }
        }

        // Path groups are always listed so their history shows; for other list variables only show problems found.
        bool isPath = v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase);
        var all = systemPathSet is null ? new[] { empty, dup, missing, unreachable } : [empty, dup, inSystem, missing, unreachable];
        groups.AddRange(all.Where(g => isPath || g.Entries.Count > 0));
    }

    private static CleanupGroup MakeGroup(CleanerContext ctx, EnvScope scope, string idSuffix, string name, RiskLevel risk,
        bool defaultChecked, string description)
    {
        bool needsAdmin = scope == EnvScope.System;
        return new CleanupGroup
        {
            Id = $"env.{scope.ToString().ToLowerInvariant()}.{idSuffix.ToLowerInvariant()}",
            Name = name,
            Category = scope == EnvScope.User ? "User variables" : "System variables",
            Description = description,
            Risk = risk,
            DefaultChecked = defaultChecked,
            RequiresAdmin = needsAdmin,
            Available = !needsAdmin || ctx.IsElevated,
            Notice = needsAdmin && !ctx.IsElevated ? "Requires administrator to change" : null,
        };
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            _backupFile = null;
            var results = groups.ToDictionary(g => g.Id, _ => new CleanResult());
            var work = groups.SelectMany(g => g.Entries.Where(e => e.Included).Select(e => (Group: g, Entry: e))).ToList();
            var backup = new List<RegBackupValue>();
            bool changed = false;

            // Segment removals, one write per variable.
            foreach (var byVar in work.Where(w => w.Entry.Tag is SegmentRemoval)
                         .GroupBy(w => (((SegmentRemoval)w.Entry.Tag!).Scope, ((SegmentRemoval)w.Entry.Tag!).Variable.ToUpperInvariant())))
            {
                ct.ThrowIfCancellationRequested();
                var (scope, _) = byVar.Key;
                var varName = ((SegmentRemoval)byVar.First().Entry.Tag!).Variable;
                progress?.Report($"Updating {ScopeLabel(scope)} {varName}...");
                try
                {
                    using var key = OpenKey(scope, writable: true) ?? throw new InvalidOperationException("Environment key not found");
                    if (key.GetValue(varName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string current)
                        throw new InvalidOperationException($"{varName} no longer exists");
                    var kind = key.GetValueKind(varName);
                    var segments = current.Split(';');
                    var remove = new HashSet<int>();
                    var accepted = new List<(CleanupGroup Group, CleanupEntry Entry)>();

                    foreach (var (group, entry) in byVar)
                    {
                        var r = (SegmentRemoval)entry.Tag!;
                        if (r.Index < segments.Length && segments[r.Index] == r.Raw)
                        {
                            remove.Add(r.Index);
                            accepted.Add((group, entry));
                        }
                        else
                        {
                            results[group.Id].ItemsFailed++;
                            results[group.Id].Errors.Add($"{varName}: '{r.Raw}' changed since the scan; skipped. Scan again.");
                        }
                    }
                    if (remove.Count == 0) continue;

                    backup.Add(new RegBackupValue(FullKeyPath(scope), varName, current, kind));
                    WriteBackup(context, backup);
                    var newValue = string.Join(';', segments.Where((_, i) => !remove.Contains(i)));
                    key.SetValue(varName, newValue, kind == RegistryValueKind.ExpandString || newValue.Contains('%')
                        ? RegistryValueKind.ExpandString
                        : RegistryValueKind.String);
                    changed = true;

                    foreach (var (group, entry) in accepted)
                    {
                        results[group.Id].ItemsRemoved++;
                        results[group.Id].CleanedEntryKeys.Add(entry.Key);
                    }
                }
                catch (Exception ex)
                {
                    foreach (var (group, _) in byVar)
                    {
                        var res = results[group.Id];
                        res.ItemsFailed++;
                        if (res.Errors.Count < 50) res.Errors.Add($"{ScopeLabel(scope)} {varName}: {ex.Message}");
                    }
                }
            }

            // Whole-variable deletions.
            foreach (var (group, entry) in work.Where(w => w.Entry.Tag is VariableDeletion))
            {
                ct.ThrowIfCancellationRequested();
                var d = (VariableDeletion)entry.Tag!;
                var res = results[group.Id];
                try
                {
                    using var key = OpenKey(d.Scope, writable: true) ?? throw new InvalidOperationException("Environment key not found");
                    if (key.GetValue(d.Variable, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string current || current != d.Value)
                    {
                        res.ItemsFailed++;
                        res.Errors.Add($"{d.Variable} changed since the scan; skipped.");
                        continue;
                    }
                    backup.Add(new RegBackupValue(FullKeyPath(d.Scope), d.Variable, current, key.GetValueKind(d.Variable)));
                    WriteBackup(context, backup);
                    key.DeleteValue(d.Variable);
                    res.ItemsRemoved++;
                    res.CleanedEntryKeys.Add(entry.Key);
                    changed = true;
                }
                catch (Exception ex)
                {
                    res.ItemsFailed++;
                    res.Errors.Add($"{d.Variable}: {ex.Message}");
                }
            }

            if (changed) SystemInfo.BroadcastEnvironmentChange();
            return results;
        }, ct);

    private string? _backupFile;

    /// <summary>Writes (and rewrites) one backup .reg file per clean, always before the registry is changed.</summary>
    private void WriteBackup(CleanerContext ctx, List<RegBackupValue> values)
    {
        _backupFile ??= SystemInfo.NewBackupFile(ctx.BackupDirectory, "environment", ".reg");
        RegFile.Write(_backupFile, values);
    }
}
