using System.IO.Enumeration;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.BuildOutput;

/// <summary>
/// Finds build output in the project folders listed in Settings. A folder is offered only when the matching
/// project file is next to it (PyInstaller folders are known by their contents alone), it holds what that tool
/// generates, and git tracks nothing inside it.
/// </summary>
public sealed class BuildOutputModule : ICleanerModule
{
    /// <param name="Folders">Names the output folder may have.</param>
    /// <param name="Projects">One of these must be next to the folder. Empty when the contents are proof enough.</param>
    /// <param name="Contents">One of these must be directly inside it.</param>
    private sealed record Kind(string Id, string Name, string Description, string[] Folders, string[] Projects, string[] Contents)
    {
        /// <summary>When set, everything directly inside must match <see cref="Contents"/>.</summary>
        public bool Strict { get; init; }

        /// <summary>When set, one of these must be directly inside it as well.</summary>
        public string[] AlsoContents { get; init; } = [];

        /// <summary>When set, a compiler's own files must be somewhere inside it, and no source files.</summary>
        public bool MustLookCompiled { get; init; }

        /// <summary>Kinds with the same id share one group, so they must have the same risk.</summary>
        public RiskLevel Risk { get; init; } = RiskLevel.Medium;

        /// <summary>Also needs one of these next to it, unless it is in a git repository.</summary>
        public string[] ProofOfProject { get; init; } = [];
    }

    private static readonly string[] DotNetProjects = ["*.csproj", "*.vbproj", "*.fsproj", "*.vcxproj", "*.sqlproj", "*.wixproj"];
    private static readonly string[] CppProjects = ["*.vcxproj", "*.vcproj", "*.sln", "*.slnx"];
    private static readonly string[] CompilerFiles = ["*.obj", "*.tlog", "*.ilk", "*.idb", "*.pch", "*.ipch", "*.lastbuildstate", "*.recipe"];

    /// <summary>A folder with any of these was not made by the compiler alone, whatever its name.</summary>
    private static readonly string[] SourceFiles =
    [
        "*.c", "*.cc", "*.cpp", "*.cxx", "*.h", "*.hpp", "*.hxx", "*.asm", "*.rc", "*.idl", "*.def", "*.cs", "*.vb", "*.py", "*.ps1", "*.bat", "*.cmd",
        .. CppProjects, "*.csproj",
    ];

    /// <summary>IntelliSense databases, which old Visual Studio versions put next to the solution with the same name.</summary>
    private static readonly string[] CodeDatabases = [".ncb", ".sdf", ".opensdf", ".VC.db", ".VC.opendb"];

    private const string OldFilesId = "build.vsfiles";
    private const string OldFilesName = "Old Visual Studio files";
    private const string OldFilesText = "Code databases (.ncb, .sdf, .VC.db) and resource caches (.aps) of C++ projects, and reports of project upgrades. " +
        "Visual Studio makes the databases again if it needs them.";
    private static readonly string[] GradleProjects = ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];
    private static readonly string[] Configurations = ["Debug", "Release", "x64", "x86", "Win32", "ARM", "ARM64", "AnyCPU", "Any CPU", "publish"];

    private static readonly string[] PythonProjects =
        ["pyproject.toml", "setup.py", "setup.cfg", "requirements*.txt", "Pipfile", "tox.ini", "noxfile.py"];

    private const string VenvText = "Python environments and the packages installed in them (.venv, .tox, .nox). Create the environment and install " +
        "the packages again before you use the project. Packages missing from its requirements file are lost.";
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
        new("build.cpp", "C++ build output (Debug, Release, x64)", "Programs and temporary files built by Visual C++. The next build makes them again. " +
            "Folders without compiler files, or with source files in them, are not listed.",
            ["Debug", "Release", "x64", "Win32", "ARM64", "ipch"], CppProjects, ["*"]) { MustLookCompiled = true },
        new(OldFilesId, OldFilesName, OldFilesText, ["_UpgradeReport_Files"], [.. CppProjects, .. DotNetProjects], ["*"]) { Risk = RiskLevel.Low },
        new("build.pycache", "Python bytecode (__pycache__)", "Compiled copies of Python files. Python makes them again when it runs the program.",
            ["__pycache__"], ["*.py"], ["*.pyc"]) { Strict = true, Risk = RiskLevel.Low },
        new("build.pytools", "Python tool caches", "Caches of pytest, mypy and Ruff. The tools make them again.",
            [".pytest_cache", ".mypy_cache", ".ruff_cache"], [.. PythonProjects, "*.py"], ["*"]) { Risk = RiskLevel.Low },
        new("build.venv", "Python virtual environments", VenvText, [".venv", "venv", "env"], PythonProjects, [PythonEnvironment.ConfigFile]),
        new("build.venv", "Python virtual environments", VenvText, [".tox", ".nox"], [.. PythonProjects, "*.py"], ["*"]),
        // Last, because it accepts any folder name. The program itself goes to dist, which is never offered.
        new("build.pyinstaller", "PyInstaller work folders", "Temporary files of PyInstaller builds. The finished programs in dist are kept. The next build makes these again.",
            ["*"], [], ["Analysis-*.toc"]) { AlsoContents = ["PYZ-*.toc", "PKG-*.toc", "EXE-*.toc"], Risk = RiskLevel.Low },
    ];

    private static readonly HashSet<string> SystemFolders = new(
        new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
        }.Select(Environment.GetFolderPath).Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);

    private sealed record Target(string Path, Kind Kind);

    private sealed record FileTarget(string Path);

    private sealed record Contents(long Bytes, int Files, DateTime NewestUtc);

    public string Id => "buildoutput";

    public string Title => "Build Output";

    public string Description => "Files that compilers and package managers made in your project folders, and can make again. Choose the folders in Settings.";

    public bool ReportsSize => true;

    public string? GetCleanWarning(IReadOnlyList<CleanupGroup> groups)
    {
        var apps = new List<(string, string)> { ("devenv", "Visual Studio"), ("Code", "Visual Studio Code") };
        apps.AddRange(RunningApps.Ides);
        if (groups.Any(g => g.Id is "build.pycache" or "build.pytools" or "build.venv" or "build.pyinstaller"))
            apps.AddRange([("python", "Python"), ("pythonw", "Python (no console)")]);
        var running = RunningApps.Find(apps);
        return running.Count == 0
            ? null
            : $"{string.Join(", ", running)} is running. Close projects you clean first, or files in use are skipped and others may be written again.";
    }

    public Task<IReadOnlyList<CleanupGroup>> ScanAsync(CleanerContext context, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<CleanupGroup>>(() =>
        {
            var groups = Kinds.DistinctBy(k => k.Id).ToDictionary(k => k.Id, k => new CleanupGroup
            {
                Id = k.Id, Name = k.Name, Category = "Projects", Risk = k.Risk,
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
                if (IsPythonEnvironment(folder)) continue; // its packages have folders that look like build output
                progress?.Report($"Looking for build output in {folder.FullName}...");
                foreach (var file in FindOldFiles(folder))
                {
                    if (!CanDelete(file, git, context)) continue;
                    groups[OldFilesId].Entries.Add(new CleanupEntry
                    {
                        Key = file.FullName, Display = file.FullName, Detail = $"Last changed: {file.LastWriteTime:d}",
                        Bytes = file.Length, FileCount = 1, Tag = new FileTarget(file.FullName),
                    });
                }
                foreach (var sub in FileWalker.Directories(folder))
                {
                    if (FindKind(sub) is { } kind)
                    {
                        if (!seen.Add(sub.FullName)) continue;
                        if (Examine(sub, kind, git, context, ct) is not var (contents, status)) continue;
                        groups[kind.Id].Entries.Add(new CleanupEntry
                        {
                            Key = sub.FullName, Display = sub.FullName,
                            Detail = $"Last changed: {contents.NewestUtc.ToLocalTime():d}   {(status == GitStatus.NoRepository ? "Not in a git repository" : "Not tracked by git")}" +
                                     (HasLostPython(sub) ? "   Broken: its Python is no longer installed" : ""),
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

    /// <summary>Hidden tool folders, packages, finished releases and installed programs hold no projects of yours.</summary>
    private static bool ShouldSearch(DirectoryInfo folder) =>
        !folder.Name.StartsWith('.') && !folder.Name.StartsWith('$') &&
        !Matches(folder.Name, ["node_modules", "site-packages", "dist", "AppData"]) &&
        !SystemFolders.Contains(folder.FullName);

    /// <summary>A virtual environment or a conda environment.</summary>
    private static bool IsPythonEnvironment(DirectoryInfo folder) =>
        PythonEnvironment.IsVirtual(folder) || Directory.Exists(Path.Combine(folder.FullName, "conda-meta"));

    /// <summary>true for a virtual environment whose Python is certainly gone, so it can't run any more.</summary>
    private static bool HasLostPython(DirectoryInfo folder) =>
        PythonEnvironment.IsVirtual(folder) && PythonEnvironment.ReadHome(folder) is { } home && PathCheck.IsProvablyMissing(home);

    private static bool Matches(string name, string[] patterns) => patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, name));

    /// <summary>The kind of build output a folder is, judged by its name, the files next to it and what it holds.</summary>
    private static Kind? FindKind(DirectoryInfo folder)
    {
        if (folder.Parent is not { } parent) return null;
        var candidates = Kinds.Where(k => Matches(folder.Name, k.Folders)).ToList();
        if (candidates.Count == 0) return null;
        var items = FileWalker.Children(folder).Select(i => i.Name).ToList();
        List<string>? siblings = null; // most folders need only the PyInstaller check, which doesn't use them
        return candidates.FirstOrDefault(k =>
            (k.Projects.Length == 0 || (siblings ??= [.. FileWalker.Files(parent, "*").Select(f => f.Name)]).Any(s => Matches(s, k.Projects))) &&
            (k.AlsoContents.Length == 0 || items.Any(i => Matches(i, k.AlsoContents))) &&
            (k.Strict ? items.Count > 0 && items.All(i => Matches(i, k.Contents)) : items.Any(i => Matches(i, k.Contents))) &&
            (!k.MustLookCompiled || LooksCompiled(folder)));
    }

    private static bool LooksCompiled(DirectoryInfo root)
    {
        bool compiled = false;
        var pending = new Stack<DirectoryInfo>([root]);
        while (pending.TryPop(out var folder))
        {
            foreach (var file in FileWalker.Files(folder, "*"))
            {
                if (Matches(file.Name, SourceFiles)) return false;
                compiled |= Matches(file.Name, CompilerFiles);
            }
            foreach (var sub in FileWalker.Directories(folder)) pending.Push(sub);
        }
        return compiled;
    }

    /// <summary>Files directly in a folder that old Visual Studio versions made and nothing needs.</summary>
    private static List<FileInfo> FindOldFiles(DirectoryInfo folder)
    {
        var files = FileWalker.Files(folder, "*").Where(f => !FileWalker.IsReparsePoint(f)).ToList();
        bool Exists(string name) => files.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var old = new List<FileInfo>();
        foreach (var file in files)
        {
            if (CodeDatabases.FirstOrDefault(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is { } extension)
            {
                // A .sdf can also be a program's own SQL Compact database, so the solution must be for C++.
                var solution = Path.Combine(folder.FullName, file.Name[..^extension.Length] + ".sln");
                if (Exists(Path.GetFileName(solution)) && IsCppSolution(solution)) old.Add(file);
            }
            else if (file.Extension.Equals(".aps", StringComparison.OrdinalIgnoreCase))
            {
                if (Exists(Path.ChangeExtension(file.Name, ".rc"))) old.Add(file);
            }
            else if (Matches(file.Name, ["UpgradeLog*.htm", "UpgradeLog*.xml"]))
            {
                if (files.Any(f => Matches(f.Name, [.. CppProjects, .. DotNetProjects]))) old.Add(file);
            }
        }
        return old;
    }

    private static bool IsCppSolution(string path)
    {
        try
        {
            return File.ReadLines(path).Any(l => l.Contains(".vcxproj\"", StringComparison.OrdinalIgnoreCase) || l.Contains(".vcproj\"", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CanDelete(FileInfo file, GitFiles git, CleanerContext context) =>
        git.Check(file) is GitStatus.NoRepository or GitStatus.Untracked && FileWalker.IsOldEnough(file, DateTime.UtcNow - context.MinFileAge);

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
                    if (entry.Tag is FileTarget fileTarget)
                    {
                        var file = new FileInfo(fileTarget.Path);
                        if (!file.Exists) continue;
                        if (!FindOldFiles(file.Directory!).Any(f => f.FullName == file.FullName) || !CanDelete(file, git, context))
                        {
                            result.ItemsFailed++;
                            result.Errors.Add($"{file.FullName}: changed since the scan; skipped. Scan again.");
                        }
                        else if (FileWalker.TryDeleteFile(file, result))
                        {
                            result.CleanedEntryKeys.Add(entry.Key);
                        }
                        continue;
                    }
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
                    var scripts = new DirectoryInfo(Path.Combine(folder.FullName, "Scripts"));
                    if (target.Kind.Id == "build.venv" && scripts.Exists && FileWalker.HasFileInUse(scripts, ct))
                    {
                        // Deleting around a running Python would leave half an environment.
                        result.ItemsFailed++;
                        result.Errors.Add($"{target.Path}: a program is running from it; skipped.");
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
