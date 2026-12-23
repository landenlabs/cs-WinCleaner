using System.Diagnostics;
using System.Text;

namespace WinCleaner.Core.Util;

public enum GitStatus
{
    /// <summary>Not inside a git repository.</summary>
    NoRepository,

    /// <summary>In a repository, and no file in the folder is committed or staged.</summary>
    Untracked,

    /// <summary>At least one file in the folder is committed or staged.</summary>
    Tracked,

    /// <summary>In a repository, but git is missing or failed.</summary>
    Unknown,
}

/// <summary>Tells whether files are, or folders hold files that are under version control. Reads each repository once.</summary>
public sealed class GitFiles
{
    /// <summary>For each repository: every tracked file and every folder with one below it, or null when git failed.</summary>
    private readonly Dictionary<string, HashSet<string>?> _repositories = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="item">A file or a folder.</param>
    public GitStatus Check(FileSystemInfo item)
    {
        var repository = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent;
        while (repository is not null && !Path.Exists(Path.Combine(repository.FullName, ".git"))) repository = repository.Parent; // .git may be a file
        if (repository is null) return GitStatus.NoRepository;

        if (!_repositories.TryGetValue(repository.FullName, out var tracked))
        {
            tracked = ReadTrackedFolders(repository.FullName);
            _repositories.Add(repository.FullName, tracked);
        }
        if (tracked is null) return GitStatus.Unknown;
        var relative = Path.GetRelativePath(repository.FullName, item.FullName).Replace('\\', '/');
        return tracked.Contains(relative) ? GitStatus.Tracked : GitStatus.Untracked;
    }

    private static HashSet<string>? ReadTrackedFolders(string repository)
    {
        try
        {
            var psi = new ProcessStartInfo("git.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            // fsmonitor could start a program named in the repository's own settings.
            foreach (var arg in new[] { "-c", "core.fsmonitor=false", "-C", repository, "ls-files", "-z" }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                process.Kill(true);
                return null;
            }
            if (process.ExitCode != 0) return null;

            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in output.Result.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                // A submodule is listed by its folder name, so the path itself counts too.
                for (var path = file; path.Length > 0 && folders.Add(path);)
                    path = path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
            }
            return folders;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }
}
