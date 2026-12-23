using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.StoreApps;

/// <summary>
/// Finds folders in C:\Program Files\WindowsApps that no user account has installed:
/// old versions left after updates, and packages whose app was removed.
///
/// A folder is only offered when Windows' own package list (all users, all package types,
/// plus provisioned packages for new users) does not mention it. If that list can't be read,
/// nothing is offered. Needs administrator rights.
/// </summary>
public sealed class StoreAppsModule : ICleanerModule
{
    private static readonly string Root =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");

    public string Id => "storeapps";

    public string Title => "Store Apps";

    public string Description => @"Old or uninstalled Microsoft Store app packages left in C:\Program Files\WindowsApps.";

    public bool ReportsSize => true;

    public bool SupportsShowAll => true;

    public string? AdminNote => "all Store app leftovers";

    /// <summary>The parts of a package folder name: Name_Version_Architecture_ResourceId_PublisherId.</summary>
    public sealed record PackageFolder(string FullName, string Name, string Version, string Architecture, string ResourceId, string PublisherId)
    {
        public string Family => $"{Name}_{PublisherId}";

        public bool IsBundle => ResourceId == "~";
    }

    public static PackageFolder? ParseFolderName(string folder)
    {
        var parts = folder.Split('_');
        if (parts.Length != 5) return null;
        if (parts[0].Length == 0 || parts[4].Length != 13) return null; // publisher ids are 13 characters
        if (!System.Version.TryParse(parts[1], out _)) return null;
        return new PackageFolder(folder, parts[0], parts[1], parts[2], parts[3], parts[4]);
    }

    private sealed class KnownPackages
    {
        public HashSet<string> FullNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Families { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Folders that installed packages actually live in (covers custom install locations).</summary>
        public HashSet<string> Locations { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string fullName)
        {
            FullNames.Add(fullName);
            if (ParseFolderName(fullName) is { } p) Families.Add(p.Family);
        }
    }

    private static KnownPackages LoadKnownPackages(IProgress<string>? progress)
    {
        var known = new KnownPackages();
        var pm = new PackageManager();
        const PackageTypes allTypes = PackageTypes.Main | PackageTypes.Framework | PackageTypes.Resource |
                                      PackageTypes.Bundle | PackageTypes.Optional;

        progress?.Report("Reading installed packages for all users...");
        foreach (var p in pm.FindPackagesWithPackageTypes(allTypes))
        {
            known.Add(p.Id.FullName);
            try { known.Locations.Add(p.InstalledPath); } catch { /* some packages have no location */ }
        }

        progress?.Report("Reading provisioned packages...");
        foreach (var p in pm.FindProvisionedPackages())
        {
            known.Add(p.Id.FullName);
            try { known.Locations.Add(p.InstalledPath); } catch { /* ignore */ }
        }

        // Extra safety: anything the AppX store in the registry still mentions counts as in use.
        progress?.Report("Reading package registrations...");
        using var store = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore");
        if (store is not null) AddRegistryNames(store, known, depth: 0);
        return known;
    }

    private static void AddRegistryNames(RegistryKey key, KnownPackages known, int depth)
    {
        foreach (var name in key.GetSubKeyNames())
        {
            if (ParseFolderName(name) is not null) known.Add(name);
            if (depth < 2)
            {
                try
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub is not null) AddRegistryNames(sub, known, depth + 1);
                }
                catch
                {
                    // Some subkeys are protected.
                }
            }
        }
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = ScanLeftovers(context, progress, ct);
            if (context.ShowAll) groups.Add(ListInstalled(context, progress, ct));
            return groups;
        }, ct);

    /// <summary>"Show All": every installed package (only this user's when not elevated).</summary>
    private static CleanupGroup ListInstalled(CleanerContext context, IProgress<string>? progress, CancellationToken ct)
    {
        const PackageTypes types = PackageTypes.Main | PackageTypes.Framework | PackageTypes.Resource | PackageTypes.Optional;
        var group = InfoGroup.Create("store.installed",
            context.IsElevated ? "All installed packages (all users)" : "All installed packages (your account)", "Microsoft Store",
            "Every installed Store and system app package. These are in use and can't be cleaned here." +
            (context.IsElevated ? "" : " Restart as administrator to include other accounts."));
        try
        {
            var pm = new PackageManager();
            var packages = context.IsElevated ? pm.FindPackagesWithPackageTypes(types) : pm.FindPackagesForUserWithPackageTypes("", types);
            foreach (var p in packages)
            {
                ct.ThrowIfCancellationRequested();
                AddInstalled(group, p, progress, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            group.Notice = "Could not read installed packages: " + ex.Message;
        }
        return group;
    }

    private static void AddInstalled(CleanupGroup group, Package package, IProgress<string>? progress, CancellationToken ct)
    {
        var id = package.Id;
        progress?.Report($"Measuring {id.Name}...");
        var kind = package.IsFramework ? "framework" : package.IsResourcePackage ? "resource" : package.IsOptional ? "optional" : "app";
        string? path = null;
        long bytes = 0;
        int files = 0;
        try
        {
            path = package.InstalledPath;
            FileWalker.Measure(new DirectoryInfo(path), "*", recurse: true, DateTime.MaxValue, ref bytes, ref files, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Some packages have no folder.
        }
        group.Entries.Add(new CleanupEntry
        {
            Key = "all.store|" + id.FullName,
            Display = id.FullName,
            Detail = $"{kind}, version {id.Version.Major}.{id.Version.Minor}.{id.Version.Build}.{id.Version.Revision}, {path ?? "no folder"}",
            Bytes = bytes,
            FileCount = files,
            Tag = path,
        });
    }

    private static List<CleanupGroup> ScanLeftovers(CleanerContext context, IProgress<string>? progress, CancellationToken ct)
    {
        var oldVersions = NewGroup("store.oldversions", "Old versions of installed apps",
            "Earlier versions of Store apps that stay on disk after the app updates. No user account uses them.",
            RiskLevel.Low, defaultChecked: true, context);
        var orphans = NewGroup("store.orphans", "Packages of removed apps",
            "Packages that no user account has installed and that are not provisioned for new accounts.",
            RiskLevel.Medium, defaultChecked: false, context);
        var deleted = NewGroup("store.deleted", "Packages waiting to be deleted",
            @"Contents of WindowsApps\Deleted and DeletedAllUserPackages. Windows normally removes these itself; restart first and only clean what remains.",
            RiskLevel.Medium, defaultChecked: false, context);
        var groups = new List<CleanupGroup> { oldVersions, orphans, deleted };

        if (!context.IsElevated)
        {
            foreach (var g in groups) g.Notice = "Requires administrator";
            return groups;
        }
        if (!Directory.Exists(Root))
        {
            foreach (var g in groups) g.Notice = "WindowsApps folder not found";
            return groups;
        }

        KnownPackages known;
        try
        {
            known = LoadKnownPackages(progress);
        }
        catch (Exception ex)
        {
            // Without a reliable list of installed packages nothing can be called a leftover.
            foreach (var g in groups)
            {
                g.Available = false;
                g.Notice = "Could not read installed packages: " + ex.Message;
            }
            return groups;
        }
        if (known.FullNames.Count == 0)
        {
            foreach (var g in groups)
            {
                g.Available = false;
                g.Notice = "Windows returned no installed packages; skipping for safety";
            }
            return groups;
        }

        foreach (var dir in FileWalker.Directories(new DirectoryInfo(Root)))
        {
            ct.ThrowIfCancellationRequested();
            var name = dir.Name;

            if (name.Equals("Deleted", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("DeletedAllUserPackages", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var sub in FileWalker.Directories(dir))
                    AddFolder(deleted, sub, "Pending delete", ct);
                continue;
            }

            var pkg = ParseFolderName(name);
            if (pkg is null) continue; // not a package folder (e.g. MutableBackup, Projected)
            if (known.FullNames.Contains(name) || known.Locations.Contains(dir.FullName)) continue;

            progress?.Report($"Measuring {name}...");
            if (known.Families.Contains(pkg.Family))
            {
                // Bundle folders only hold metadata and their version can differ from the installed package; leave them.
                if (pkg.IsBundle) continue;
                AddFolder(oldVersions, dir, $"Version {pkg.Version}, {pkg.Architecture}", ct);
            }
            else
            {
                AddFolder(orphans, dir, $"{pkg.Name} {pkg.Version}, {pkg.Architecture}", ct);
            }
        }

        return groups;
    }

    private static CleanupGroup NewGroup(string id, string name, string description, RiskLevel risk, bool defaultChecked, CleanerContext ctx) => new()
    {
        Id = id,
        Name = name,
        Category = "Microsoft Store",
        Description = description,
        Risk = risk,
        DefaultChecked = defaultChecked,
        RequiresAdmin = true,
        Available = ctx.IsElevated,
    };

    private static void AddFolder(CleanupGroup group, DirectoryInfo dir, string detail, CancellationToken ct)
    {
        long bytes = 0;
        int files = 0;
        FileWalker.Measure(dir, "*", recurse: true, DateTime.MaxValue, ref bytes, ref files, ct);
        group.Entries.Add(new CleanupEntry
        {
            Key = dir.FullName,
            Display = dir.Name,
            Detail = detail,
            Bytes = bytes,
            FileCount = files,
            Tag = dir.FullName,
        });
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            var rootPrefix = Path.GetFullPath(Root).TrimEnd('\\') + "\\";
            var administrators = new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null).Value;

            foreach (var group in groups)
            {
                var result = results[group.Id] = new CleanResult();
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Tag is not string path) continue;
                    var full = Path.GetFullPath(path);

                    // Never touch anything outside WindowsApps, and never the root itself.
                    if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || full.Length <= rootPrefix.Length)
                    {
                        result.ItemsFailed++;
                        result.Errors.Add($"{full}: outside WindowsApps; skipped");
                        continue;
                    }
                    var dir = new DirectoryInfo(full);
                    if (!dir.Exists || FileWalker.IsReparsePoint(dir)) continue;

                    progress?.Report($"Taking ownership of {dir.Name}...");
                    // WindowsApps folders are owned by TrustedInstaller; administrators need ownership to delete them.
                    var own = SystemInfo.Run(SystemInfo.SystemTool("takeown.exe"), $"/F \"{full}\" /R /A /D Y", 600_000);
                    var acl = SystemInfo.Run(SystemInfo.SystemTool("icacls.exe"), $"\"{full}\" /grant *{administrators}:F /T /C /Q", 600_000);
                    if (own.ExitCode != 0 && acl.ExitCode != 0)
                        result.Errors.Add($"{dir.Name}: could not take ownership: {own.Output}");

                    progress?.Report($"Deleting {dir.Name}...");
                    var part = new CleanResult();
                    FileWalker.ForceDeleteTree(dir, part, ct);
                    dir.Refresh();
                    if (!dir.Exists || part.ItemsRemoved > 0) part.CleanedEntryKeys.Add(entry.Key);
                    if (dir.Exists) part.Errors.Insert(0, $"{dir.Name}: some files could not be deleted (in use?). A restart may help.");
                    result.Add(part);
                }
            }
            return results;
        }, ct);
}
