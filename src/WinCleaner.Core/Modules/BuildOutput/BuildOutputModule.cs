using System.IO.Enumeration;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.BuildOutput;

/// <summary>
/// Finds build output in the project folders listed in Settings. A folder is offered only when the matching
/// project file is next to it, it holds what that tool generates, and git tracks nothing inside it.
/// </summary>
public sealed class BuildOutputModule : ICleanerModule
{
    /// <param name="Folders">Names the output folder may have.</param>
    /// <param name="Projects">One of these must be next to the folder.</param>
    /// <param name="Contents">One of these must be directly inside it.</param>
    private sealed record Kind(string Id, string Name, string Description, string[] Folders, string[] Projects, string[] Contents)
    {
        /// <summary>When set, everything directly inside must match <see cref="Contents"/>.</summary>
        public bool Strict { get; init; }

        /// <summary>Also needs one of these next to it, unless it is in a git repository.</summary>
        public string[] ProofOfProject { get; init; } = [];
    }

    private static readonly string[] DotNetProjects = ["*.csproj", "*.vbproj", "*.fsproj", "*.vcxproj", "*.sqlproj", "*.wixproj"];
    private static readonly string[] GradleProjects = ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];
    private static readonly string[] Configurations = ["Debug", "Release", "x64", "x86", "Win32", "ARM", "ARM64", "AnyCPU", "Any CPU", "publish"];

    private const string DotNetText = "Programs and temporary files built by Visual Studio and dotnet. The next build makes them again.";
    private const string GradleText = "Output and project caches of Gradle and Android builds, including built APK and AAB files. The next build makes them again.";

    private static readonly Kind[] Kinds =
    [
        // Strict: a bin folder with loose files may be a website's libraries or hand-made scripts.
        new("build.dotnet", ".NET build output (bin, obj)", DotNetText, ["bin"], DotNetProjects, Configurations) { Strict = true },
        new("build.dotnet", ".NET build output (bin, obj)", DotNetText, ["obj"], DotNetProjects, [.. Configurations, "project.assets.json", "*.nuget.*"]),
        new("build.node", "Node.js packages (node_modules)", "Packages installed by npm, yarn or pnpm. Run the install command again before you use the project.",
            ["node_modules"], ["package.json"], ["*"])
        {
            // Installed programs hold package.json and node_modules too, but no lock file.
            ProofOfProject = ["package-lock.json", "npm-shrinkwrap.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "bun.lockb"],
        },
        new("build.gradle", "Gradle and Android build output", GradleText, ["build"], GradleProjects,
            ["intermediates", "outputs", "generated", "classes", "libs", "tmp", "reports", "kotlin"]),
        new("build.gradle", "Gradle and Android build output", GradleText, [".gradle"], GradleProjects, ["*"]),
        new("build.maven", "Maven build output (target)", "Classes and packages built by Maven. The next build makes them again.",
            ["target"], ["pom.xml"], ["classes", "test-classes", "maven-status", "maven-archiver", "generated-sources", "surefire-reports"]),
        new("build.cargo", "Rust build output (target)", "Output of Cargo builds. The next build makes it again.",
            ["target"], ["Cargo.toml"], [".rustc_info.json", "CACHEDIR.TAG"]),
        new("build.cmake", "CMake build folders", "Folders CMake generated. Configure the project again before the next build; options you typed by hand are lost.",
            ["build", "out", "cmake-build-*"], ["CMakeLists.txt"], ["CMakeCache.txt"]),
        new("build.vs", "Visual Studio working folders (.vs)", "Code indexes and caches, plus your open windows and breakpoints for the solution. Visual Studio makes the folder again.",
            [".vs"], ["*.sln", "*.slnx", .. DotNetProjects, "CMakeLists.txt"], ["*"]),
    ];

    private static readonly HashSet<string> SystemFolders = new(
        new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
        }.Select(Environment.GetFolderPath).Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);

    private sealed record Target(string Path, Kind Kind);

    private sealed record Contents(long Bytes, int Files, DateTime NewestUtc);

    public string Id => "buildoutput";

    public string Title => "Build Output";

    public string Description => "Files that compilers and package managers made in your project folders, and can make again. Choose the folders in Settings.";

    public bool ReportsSize => true;

    public string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups)
    {
        var running = RunningApps.Find([("devenv", "Visual Studio"), ("Code", "Visual Studio Code"), .. RunningApps.Ides]);
        return running.Count == 0
            ? null
            : $"{string.Join(", ", running)} is running. Close projects you clean first, or files in use are skipped and others may be written again.";
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = Kinds.DistinctBy(k => k.Id).ToDictionary(k => k.Id, k => new CleanupGroup
            {
                Id = k.Id, Name = k.Name, Category = "Projects", Risk = RiskLevel.Medium,
                Description = k.Description + " Folders with files tracked by git, or changed more recently than the age set in the toolbar, are not listed.",
                Notice = context.ProjectFolders.Count == 0 ? "Add your project folders in Settings" : null,
            });

            var git = new GitFiles();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders in Settings may overlap
            var pending = new Stack<DirectoryInfo>(context.ProjectFolders
                .Select(f => new DirectoryInfo(Environment.ExpandEnvironmentVariables(f))).Where(d => d.Exists));
            while (pending.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(Path.TrimEndingDirectorySeparator(folder.FullName))) continue;
                progress?.Report($"Looking for build output in {folder.FullName}...");
                foreach (var sub in FileWalker.Directories(folder))
                {
                    if (FindKind(sub) is { } kind)
                    {
                        if (!seen.Add(sub.FullName)) continue;
                        if (Examine(sub, kind, git, context, ct) is not var (contents, status)) continue;
                        groups[kind.Id].Entries.Add(new CleanupEntry
                        {
                            Key = sub.FullName, Display = sub.FullName,
                            Detail = $"Last changed: {contents.NewestUtc.ToLocalTime():d}   {(status == GitStatus.NoRepository ? "Not in a git repository" : "Not tracked by git")}",
                            Bytes = contents.Bytes, FileCount = contents.Files, Tag = new Target(sub.FullName, kind),
                        });
                    }
                    else if (ShouldSearch(sub))
                    {
                        pending.Push(sub);
                    }
                }
            }
            return [.. groups.Values];
        }, ct);

    /// <summary>Hidden tool folders, packages and installed programs hold no projects of yours.</summary>
    private static bool ShouldSearch(DirectoryInfo folder) =>
        !folder.Name.StartsWith('.') && !folder.Name.StartsWith('$') &&
        !folder.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) &&
        !folder.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase) &&
        !SystemFolders.Contains(folder.FullName);

    private static bool Matches(string name, string[] patterns) => patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, name));

    /// <summary>The kind of build output a folder is, judged by its name, the files next to it and what it holds.</summary>
    private static Kind? FindKind(DirectoryInfo folder)
    {
        if (folder.Parent is not { } parent) return null;
        var candidates = Kinds.Where(k => Matches(folder.Name, k.Folders)).ToList();
        if (candidates.Count == 0) return null;
        var siblings = FileWalker.Files(parent, "*").Select(f => f.Name).ToList();
        var items = FileWalker.Children(folder).Select(i => i.Name).ToList();
        return candidates.FirstOrDefault(k => siblings.Any(s => Matches(s, k.Projects)) &&
            (k.Strict ? items.Count > 0 && items.All(i => Matches(i, k.Contents)) : items.Any(i => Matches(i, k.Contents))));
    }

    /// <summary>Returns null when the folder must be kept.</summary>
    private static (Contents Contents, GitStatus Status)? Examine(DirectoryInfo folder, Kind kind, GitFiles git, CleanerContext context, CancellationToken ct)
    {
        if (AppContext.BaseDirectory.StartsWith(folder.FullName + "\\", StringComparison.OrdinalIgnoreCase)) return null; // this program
        var status = git.Check(folder);
        if (status is GitStatus.Tracked or GitStatus.Unknown) return null;
        if (status == GitStatus.NoRepository && kind.ProofOfProject.Length > 0 &&
            !FileWalker.Files(folder.Parent!, "*").Any(f => Matches(f.Name, kind.ProofOfProject))) return null;
        if (Measure(folder, ct) is not { Files: > 0 } contents) return null;
        return contents.NewestUtc > DateTime.UtcNow - context.MinFileAge ? null : (contents, status);
    }

    /// <summary>Adds up a tree. Returns null when it holds a git repository, which may have work that exists nowhere else.</summary>
    private static Contents? Measure(DirectoryInfo root, CancellationToken ct)
    {
        long bytes = 0;
        int files = 0;
        var newest = DateTime.MinValue;
        var pending = new Stack<DirectoryInfo>([root]);
        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in FileWalker.Children(folder))
            {
                if (item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return null;
                if (FileWalker.IsReparsePoint(item)) continue;
                if (item is DirectoryInfo sub)
                {
                    pending.Push(sub);
                }
                else if (item is FileInfo file)
                {
                    bytes += file.Length;
                    files++;
                    // Packages keep the write times of their files, so the creation time tells when they were installed.
                    var changed = file.LastWriteTimeUtc > file.CreationTimeUtc ? file.LastWriteTimeUtc : file.CreationTimeUtc;
                    if (changed > newest) newest = changed;
                }
            }
        }
        return new Contents(bytes, files, newest);
    }

    public Task<IReadOnlyDictionary<string, CleanResult>> CleanAsync(
        IReadOnlyList<CleanupGroup> groups, CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, CleanResult>>(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            var git = new GitFiles();
            foreach (var group in groups)
            {
                var result = results[group.Id] = new CleanResult();
                foreach (var entry in group.Entries.Where(e => e.Included))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Tag is not Target target) continue;
                    progress?.Report($"Cleaning {target.Path}...");
                    var folder = new DirectoryInfo(target.Path);
                    if (!folder.Exists) continue;
                    // Check again: it may have been built or committed since the scan.
                    if (FileWalker.IsReparsePoint(folder) || FindKind(folder) != target.Kind || Examine(folder, target.Kind, git, context, ct) is null)
                    {
                        result.ItemsFailed++;
                        result.Errors.Add($"{target.Path}: changed since the scan; skipped. Scan again.");
                        continue;
                    }
                    int before = result.ItemsRemoved;
                    DeleteFolder(folder, result, ct);
                    if (result.ItemsRemoved > before) result.CleanedEntryKeys.Add(entry.Key);
                }
            }
            return results;
        }, ct);

    /// <summary>Deletes a tree. Links (pnpm fills node_modules with them) are removed, never followed.</summary>
    private static void DeleteFolder(DirectoryInfo folder, CleanResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var item in FileWalker.Children(folder))
        {
            if (item is FileInfo file) FileWalker.TryDeleteFile(file, result);
            else if (item is DirectoryInfo sub && !FileWalker.IsReparsePoint(sub)) DeleteFolder(sub, result, ct);
            else if (item is DirectoryInfo link) TryDeleteEmpty(link); // removes the link only
        }
        TryDeleteEmpty(folder);
    }

    private static void TryDeleteEmpty(DirectoryInfo folder)
    {
        try
        {
            if (!FileWalker.IsReparsePoint(folder)) folder.Attributes = FileAttributes.Directory;
            folder.Delete(recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use, or a file in it was skipped: leave it.
        }
    }
}
