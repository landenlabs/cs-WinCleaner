using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.Management.Deployment;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.PythonInstalls;

/// <summary>Where <see cref="PythonInstallsModule"/> looks. The defaults are the real places; tests use their own.</summary>
public sealed record PythonLocations
{
    /// <summary>Key under HKCU and HKLM where installers register Python (PEP 514).</summary>
    public string RegistryKey { get; init; } = @"Software\Python";

    /// <summary>Folders of python.org installs, which may be missing from the registry.</summary>
    public IReadOnlyList<string> Standard { get; init; } =
    [
        @"%LocalAppData%\Programs\Python\Python3*", @"%LocalAppData%\Python\pythoncore-*", @"%ProgramFiles%\Python3*",
        @"%ProgramFiles(x86)%\Python3*", @"%SystemDrive%\Python3*",
    ];

    /// <summary>Folders of installs that another tool manages.</summary>
    public IReadOnlyList<(string Tool, string Pattern)> Managed { get; init; } =
    [
        ("pyenv", @"%UserProfile%\.pyenv\pyenv-win\versions\*"), ("pyenv", @"%PYENV_ROOT%\versions\*"),
        ("uv", @"%AppData%\uv\python\*"), ("Scoop", @"%UserProfile%\scoop\apps\python*\*"),
        ("conda", @"%UserProfile%\*conda3"), ("conda", @"%UserProfile%\miniforge3"), ("conda", @"%UserProfile%\mambaforge"),
        ("conda", @"%LocalAppData%\*conda3"), ("conda", @"%LocalAppData%\miniforge3"), ("conda", @"%ProgramData%\*conda3"), ("conda", @"%ProgramData%\miniforge3"),
    ];

    /// <summary>Folders with packages installed by "pip install --user", one per Python version.</summary>
    public string UserPackages { get; init; } = @"%AppData%\Python\Python3*";

    public string StorePackages { get; init; } = @"%LocalAppData%\Packages\PythonSoftwareFoundation.Python.*\LocalCache\local-packages\Python3*\site-packages";

    public bool Store { get; init; } = true;

    public bool SearchPath { get; init; } = true;
}

/// <summary>
/// Lists the Python versions on this PC and problems with them: duplicate or unsupported installs, dead registry
/// entries, and packages left behind. It only reports. Python programs are never run; files and the registry are read.
/// </summary>
public sealed partial class PythonInstallsModule(PythonLocations? locations = null) : ICleanerModule
{
    private const string StorePrefix = "PythonSoftwareFoundation.Python.";

    /// <summary>The last month with security fixes, from https://devguide.python.org/versions/. Older versions have ended.</summary>
    private static readonly Dictionary<Version, DateOnly> EndOfLife = new()
    {
        [new(3, 9)] = new(2025, 10, 31), [new(3, 10)] = new(2026, 10, 31), [new(3, 11)] = new(2027, 10, 31),
        [new(3, 12)] = new(2028, 10, 31), [new(3, 13)] = new(2029, 10, 31), [new(3, 14)] = new(2030, 10, 31),
    };

    private readonly PythonLocations _locations = locations ?? new PythonLocations();

    /// <param name="Managed">Installed by a tool such as conda or uv, which may need several copies.</param>
    private sealed record Install(string Path, Version? Version, string? Architecture, string Source, bool Managed)
    {
        public bool IsStore => Source == "Microsoft Store";
    }

    private sealed class Findings
    {
        public List<Install> Installs { get; } = [];

        public List<(string Key, string Path)> DeadKeys { get; } = [];

        /// <summary>Places that couldn't be read, so an install may be missing from the list.</summary>
        public List<string> Unread { get; } = [];
    }

    public string Id => "pythoninstalls";

    public string Title => "Python Installs";

    public string Description => "Python versions on this PC, with duplicate, unsupported and leftover ones marked. For information only; nothing is removed here.";

    public bool ReportsSize => true;

    public bool ReportOnly => true;

    [GeneratedRegex(@"3\.?(?<minor>\d{1,2})(?!\d)")]
    private static partial Regex VersionInName();

    [GeneratedRegex(@"^(?<name>pathlib|enum34|typing)-\d[^-]*(-.*)?\.(dist|egg)-info$", RegexOptions.IgnoreCase)]
    private static partial Regex Backport();

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            progress?.Report("Looking for Python installs...");
            var found = FindInstalls(ct);
            progress?.Report("Looking for virtual environments in your project folders...");
            var environments = FindEnvironmentHomes(context.ProjectFolders, ct);
            return
            [
                ListInstalls(found, environments, progress, ct), ListDeadKeys(found), ListUserPackages(found, ct),
                ListLeftovers(found, context, ct), ListBackports(found),
            ];
        }, ct);

    /// <summary>Nothing on this page can be cleaned.</summary>
    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, CleanResult>>(new Dictionary<string, CleanResult>());

    private Findings FindInstalls(CancellationToken ct)
    {
        var found = new Findings();
        var seen = new HashSet<string>();

        // Store first, so its registry entry is recognized as the same install.
        if (_locations.Store) AddStoreInstalls(found, seen);
        AddRegistered(found, seen, RegistryHive.CurrentUser, RegistryView.Registry64);
        AddRegistered(found, seen, RegistryHive.LocalMachine, RegistryView.Registry64);
        AddRegistered(found, seen, RegistryHive.LocalMachine, RegistryView.Registry32);
        ct.ThrowIfCancellationRequested();

        foreach (var folder in _locations.Standard.SelectMany(PathPattern.Expand)) AddFolder(found, seen, folder, "Not registered", managed: false);
        foreach (var (tool, pattern) in _locations.Managed)
        {
            foreach (var folder in PathPattern.Expand(pattern)) AddFolder(found, seen, folder, tool, managed: true);
        }
        if (_locations.SearchPath)
        {
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                // The WindowsApps folder holds only aliases that start the Store version.
                if (folder.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase) || PathCheck.Check(folder) != PathStatus.Exists) continue;
                AddFolder(found, seen, Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"')), "Found in PATH", managed: true);
            }
        }
        return found;
    }

    private static void AddStoreInstalls(Findings found, HashSet<string> seen)
    {
        try
        {
            foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
            {
                if (!package.Id.Name.StartsWith(StorePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                var path = package.InstalledPath;
                if (!seen.Add(PathCheck.Normalize(path))) continue;
                _ = Version.TryParse(package.Id.Name[StorePrefix.Length..], out var version);
                found.Installs.Add(new Install(path, version, ArchitectureName(package.Id.Architecture.ToString()), "Microsoft Store", Managed: false));
            }
        }
        catch (Exception ex)
        {
            found.Unread.Add("Microsoft Store packages: " + ex.Message);
        }
    }

    private void AddRegistered(Findings found, HashSet<string> seen, RegistryHive hive, RegistryView view)
    {
        var hiveName = hive == RegistryHive.CurrentUser ? "HKCU" : view == RegistryView.Registry32 ? "HKLM (32-bit)" : "HKLM";
        try
        {
            using var hiveKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = hiveKey.OpenSubKey(_locations.RegistryKey);
            foreach (var company in root?.GetSubKeyNames() ?? [])
            {
                if (company.Equals("PyLauncher", StringComparison.OrdinalIgnoreCase)) continue; // reserved; not an install
                using var companyKey = root!.OpenSubKey(company);
                foreach (var tag in companyKey?.GetSubKeyNames() ?? [])
                {
                    using var tagKey = companyKey!.OpenSubKey(tag);
                    using var pathKey = tagKey?.OpenSubKey("InstallPath");
                    if (pathKey?.GetValue(null) is not string { Length: > 0 } path) continue;
                    // Windows manages this folder and its entries. Installed Store versions were added already.
                    if (path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (PathCheck.IsProvablyMissing(path))
                    {
                        found.DeadKeys.Add(($@"{hiveName}\{_locations.RegistryKey}\{company}\{tag}", path));
                        continue;
                    }
                    bool core = company.Equals("PythonCore", StringComparison.OrdinalIgnoreCase);
                    _ = Version.TryParse(tagKey!.GetValue("SysVersion") as string, out var version);
                    AddFolder(found, seen, path, core ? "Installer" : company, managed: !core,
                        version, ArchitectureName(tagKey.GetValue("SysArchitecture") as string));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            found.Unread.Add($"{hiveName} registry: {ex.Message}");
        }
    }

    private static void AddFolder(Findings found, HashSet<string> seen, string folder, string source, bool managed,
        Version? version = null, string? architecture = null)
    {
        var exe = Path.Combine(folder, "python.exe");
        if (!File.Exists(exe) || !seen.Add(PathCheck.Normalize(folder))) return;
        // The Scripts folder of an active virtual environment is not an install.
        if (Directory.GetParent(Path.TrimEndingDirectorySeparator(folder)) is { } parent && PythonEnvironment.IsVirtual(parent)) return;
        if (version is not null) version = new Version(version.Major, version.Minor); // some tools register 3.12.1
        found.Installs.Add(new Install(folder, version ?? ReadVersion(exe), architecture ?? ReadArchitecture(exe), source, managed));
    }

    private static Version? ReadVersion(string exe)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (info.FileMajorPart is 2 or 3) return new Version(info.FileMajorPart, info.FileMinorPart);
        }
        catch (IOException)
        {
            // Use the folder name.
        }
        var match = VersionInName().Match(Path.GetFileName(Path.GetDirectoryName(exe)) ?? "");
        return match.Success ? new Version(3, int.Parse(match.Groups["minor"].Value)) : null;
    }

    private static string? ReadArchitecture(string exe)
    {
        try
        {
            using var stream = File.OpenRead(exe);
            using var pe = new PEReader(stream);
            return pe.PEHeaders.CoffHeader.Machine switch
            {
                Machine.Amd64 => "64-bit", Machine.I386 => "32-bit", Machine.Arm64 => "ARM64", _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null;
        }
    }

    private static string? ArchitectureName(string? name) => name?.ToUpperInvariant() switch
    {
        "X64" or "64BIT" => "64-bit", "X86" or "32BIT" => "32-bit", "ARM64" => "ARM64", _ => null,
    };

    /// <summary>The Python folder that each virtual environment in the project folders uses.</summary>
    private static List<string> FindEnvironmentHomes(IReadOnlyList<string> projectFolders, CancellationToken ct)
    {
        var homes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders in Settings may overlap
        var pending = new Stack<DirectoryInfo>(projectFolders
            .Select(f => new DirectoryInfo(Environment.ExpandEnvironmentVariables(f))).Where(d => d.Exists));
        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(Path.TrimEndingDirectorySeparator(folder.FullName))) continue;
            if (PythonEnvironment.IsVirtual(folder))
            {
                if (PythonEnvironment.ReadHome(folder) is { } home) homes.Add(home);
                continue;
            }
            foreach (var sub in FileWalker.Directories(folder))
            {
                if (sub.Name is not (".git" or ".vs" or ".gradle" or "node_modules" or "AppData")) pending.Push(sub);
            }
        }
        return homes;
    }

    private static bool Uses(string home, Install install) =>
        PathCheck.Normalize(home) == PathCheck.Normalize(install.Path) ||
        // Store environments name a versioned folder or an alias folder; both hold the package name.
        (install.IsStore && home.Contains($"{StorePrefix}{install.Version}_", StringComparison.OrdinalIgnoreCase));

    private static CleanupGroup NewGroup(string id, string name, string description) => InfoGroup.Create("python." + id, name, "Python", description);

    private static void Add(CleanupGroup group, string path, string display, string detail, CancellationToken ct, bool measure = true)
    {
        long bytes = 0;
        int files = 0;
        if (measure) FileWalker.Measure(new DirectoryInfo(path), "*", true, DateTime.MaxValue, ref bytes, ref files, ct);
        group.Entries.Add(new CleanupEntry { Key = $"{group.Id}|{path}", Display = display, Detail = detail, Bytes = bytes, FileCount = files, Tag = path });
    }

    private static CleanupGroup ListInstalls(Findings found, List<string> environments, IProgress<string>? progress, CancellationToken ct)
    {
        var group = NewGroup("installs", "Python installs",
            "Every Python found, and how many virtual environments in your project folders use it. To remove one, uninstall it in Windows " +
            "Settings > Installed apps, or with the tool that installed it." +
            (found.Unread.Count == 0 ? "" : " Some places could not be read: " + string.Join("; ", found.Unread)));
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var install in found.Installs.OrderByDescending(i => i.Version))
        {
            progress?.Report($"Measuring {install.Path}...");
            var notes = new List<string>();
            // Different minor versions are not duplicates, and tools such as conda need their own copies.
            if (!install.Managed && install.Version is not null && install.Architecture is not null &&
                found.Installs.Count(i => !i.Managed && i.Version == install.Version && i.Architecture == install.Architecture) > 1)
                notes.Add("Duplicate: this version is installed more than once");
            if (install.Version is { } version)
            {
                if (EndOfLife.TryGetValue(version, out var end) ? today > end : version < new Version(3, 9))
                    notes.Add("Unsupported: no more security fixes" + (end == default ? "" : $" since {end:MMMM yyyy}"));
            }
            int users = environments.Count(home => Uses(home, install));
            notes.Add($"Used by {users} virtual environment{(users == 1 ? "" : "s")}");
            Add(group, install.Path, $"Python {install.Version?.ToString() ?? "(unknown version)"} {install.Architecture}  {install.Path}",
                $"{string.Join("   ", notes)}   Source: {install.Source}", ct);
        }
        return group;
    }

    private static CleanupGroup ListDeadKeys(Findings found)
    {
        var group = NewGroup("registry", "Registry entries of missing installs",
            "Entries under Software\\Python whose install folder is gone. They can make tools such as the py launcher offer a Python that doesn't start.");
        foreach (var (key, path) in found.DeadKeys)
            group.Entries.Add(new CleanupEntry { Key = $"{group.Id}|{key}", Display = key, Detail = $"Folder not found: {path}" });
        return group;
    }

    private CleanupGroup ListUserPackages(Findings found, CancellationToken ct)
    {
        var group = NewGroup("userpackages", "User packages with no matching Python",
            "Packages installed with \"pip install --user\" for a version that was not found on this PC. A portable Python may still use them, so check before you delete the folder.");
        if (found.Unread.Count > 0 || found.Installs.Any(i => i.Version is null))
        {
            group.Notice = "Can't tell: not every Python could be checked";
            return group;
        }
        foreach (var folder in PathPattern.Expand(_locations.UserPackages))
        {
            var match = VersionInName().Match(Path.GetFileName(folder));
            if (!match.Success) continue;
            var version = new Version(3, int.Parse(match.Groups["minor"].Value));
            if (found.Installs.Any(i => i.Version == version)) continue;
            Add(group, folder, folder, $"Python {version} was not found", ct);
        }
        return group;
    }

    /// <summary>Every folder that holds installed packages, with the install it belongs to when that is known.</summary>
    private IEnumerable<(string Folder, Install? Install)> SitePackages(Findings found)
    {
        foreach (var install in found.Installs) yield return (Path.Combine(install.Path, "Lib", "site-packages"), install);
        foreach (var folder in PathPattern.Expand(_locations.UserPackages + @"\site-packages").Concat(PathPattern.Expand(_locations.StorePackages)))
            yield return (folder, null);
    }

    private CleanupGroup ListLeftovers(Findings found, CleanerContext context, CancellationToken ct)
    {
        var group = NewGroup("pipleftovers", "Leftovers of failed pip runs",
            "pip renames a package folder to start with ~ while it replaces it. When that fails, the folder stays. It can be deleted when no Python program is running.");
        var cutoff = DateTime.UtcNow - context.MinFileAge;
        foreach (var (folder, _) in SitePackages(found))
        {
            foreach (var sub in FileWalker.Directories(new DirectoryInfo(folder)).Where(d => d.Name.StartsWith('~')))
            {
                if (FileWalker.IsFolderOldEnough(sub, cutoff)) Add(group, sub.FullName, sub.FullName, $"Created: {sub.CreationTime:d}", ct);
            }
        }
        return group;
    }

    private CleanupGroup ListBackports(Findings found)
    {
        var group = NewGroup("backports", "Obsolete packages that break tools",
            "Old copies of modules that Python now includes. PyInstaller, for one, refuses to run when they are installed. Remove them with the command shown.");
        foreach (var (folder, install) in SitePackages(found))
        {
            foreach (var item in FileWalker.Children(new DirectoryInfo(folder)))
            {
                var match = Backport().Match(item.Name);
                if (!match.Success) continue;
                var python = install is null || install.IsStore ? "python" : $"\"{Path.Combine(install.Path, "python.exe")}\"";
                group.Entries.Add(new CleanupEntry
                {
                    Key = $"{group.Id}|{item.FullName}", Display = item.FullName, Tag = item.FullName,
                    Detail = $"Run: {python} -m pip uninstall {match.Groups["name"].Value.ToLowerInvariant()}",
                });
            }
        }
        return group;
    }
}
