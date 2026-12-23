using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.TempFiles;

/// <summary>
/// Removes package versions that nothing has read for a long time from NuGet's global packages folder.
/// Use is judged by the files' last access times, so nothing is offered when Windows doesn't record them.
/// Only packages that came from a web source are offered, because others may not be downloadable again.
/// </summary>
public sealed class NuGetPackagesRule : TempRule
{
    private const string MetadataFile = ".nupkg.metadata";

    public TimeSpan UnusedFor { get; init; } = TimeSpan.FromDays(90);

    /// <summary>The packages folder. When null, it is found the way NuGet finds it.</summary>
    public string? Folder { get; init; }

    private sealed record Target(string Path);

    public override CleanupGroup Scan(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx);
        var root = new DirectoryInfo(Folder ?? FindFolder());
        if (!root.Exists || FileWalker.IsReparsePoint(root)) return group;
        if (!RecordsLastAccess(root.FullName))
        {
            group.Available = false;
            group.Notice = "Windows doesn't record when files are used";
            return group;
        }

        var cutoff = DateTime.UtcNow - UnusedFor;
        foreach (var package in FileWalker.Directories(root))
        {
            foreach (var version in FileWalker.Directories(package))
            {
                ct.ThrowIfCancellationRequested();
                if (UnusedSince(version, cutoff, ct) is not { } lastUsed) continue;
                if (WebSource(version) is not { } host) continue;
                long bytes = 0;
                int files = 0;
                FileWalker.Measure(version, "*", true, DateTime.MaxValue, ref bytes, ref files, ct);
                group.Entries.Add(new CleanupEntry
                {
                    Key = version.FullName, Display = $"{package.Name} {version.Name}",
                    Detail = $"Last used: {lastUsed.ToLocalTime():d}   From: {host}",
                    Bytes = bytes, FileCount = files, Tag = new Target(version.FullName),
                });
            }
        }
        return group;
    }

    public override CleanResult Clean(CleanupGroup group, CleanerContext ctx, CancellationToken ct)
    {
        var result = new CleanResult();
        var cutoff = DateTime.UtcNow - UnusedFor;
        foreach (var entry in group.Entries.Where(e => e.Included))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Tag is not Target target) continue;
            var version = new DirectoryInfo(target.Path);
            if (!version.Exists || FileWalker.IsReparsePoint(version)) continue;
            if (UnusedSince(version, cutoff, ct) is null)
            {
                result.ItemsFailed++;
                result.Errors.Add($"{entry.Display}: used since the scan; skipped.");
                continue;
            }

            // NuGet treats a package as complete while this file exists, so it must go first. If it can't, keep the package.
            if (!FileWalker.TryDeleteFile(new FileInfo(Path.Combine(version.FullName, MetadataFile)), result)) continue;
            // Finish this package even if the user cancels.
            FileWalker.ForceDeleteTree(version, result, CancellationToken.None);
            result.CleanedEntryKeys.Add(entry.Key);
            try
            {
                if (version.Parent is { } package && !FileWalker.Children(package).Any()) package.Delete(recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or not empty: leave it.
            }
        }
        return result;
    }

    /// <summary>When a package version was last used, or null when that is after the cutoff or it isn't a complete package.</summary>
    private static DateTime? UnusedSince(DirectoryInfo version, DateTime cutoff, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path.Combine(version.FullName, MetadataFile))) return null;
            var newest = DateTime.MinValue;
            var folders = new Stack<DirectoryInfo>([version]);
            while (folders.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var file in folder.EnumerateFiles())
                {
                    file.Refresh(); // the times in a folder listing can be out of date
                    var used = file.LastAccessTimeUtc > file.CreationTimeUtc ? file.LastAccessTimeUtc : file.CreationTimeUtc;
                    if (used > cutoff) return null;
                    if (used > newest) newest = used;
                }
                foreach (var sub in folder.EnumerateDirectories())
                {
                    if (FileWalker.IsReparsePoint(sub)) return null; // not something NuGet creates
                    folders.Push(sub);
                }
            }
            return newest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // can't tell, so keep it
        }
    }

    /// <summary>The host a package was downloaded from, or null when it came from a folder or the source is unknown.</summary>
    private static string? WebSource(DirectoryInfo version)
    {
        try
        {
            var file = new FileInfo(Path.Combine(version.FullName, MetadataFile));
            var accessed = file.LastAccessTimeUtc;
            string json;
            try
            {
                json = File.ReadAllText(file.FullName);
            }
            finally
            {
                file.LastAccessTimeUtc = accessed; // our own read must not count as use
            }
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("source", out var source) &&
                   Uri.TryCreate(source.GetString(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
                ? uri.Host
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>NUGET_PACKAGES, then globalPackagesFolder in the user's NuGet.Config, then the default folder.</summary>
    private static string FindFolder()
    {
        if (Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } fromEnvironment) return fromEnvironment;
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet", "NuGet.Config");
        try
        {
            var value = !File.Exists(config) ? null : (string?)XDocument.Load(config).Root?.Element("config")?.Elements("add")
                .FirstOrDefault(a => "globalPackagesFolder".Equals((string?)a.Attribute("key"), StringComparison.OrdinalIgnoreCase))?.Attribute("value");
            if (!string.IsNullOrWhiteSpace(value))
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(value), Path.GetDirectoryName(config)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            // Unreadable settings: use the default folder.
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    }

    /// <summary>true when the drive is NTFS and last access updates are on (bit 0 of the setting means off).</summary>
    private static bool RecordsLastAccess(string path)
    {
        try
        {
            if (Path.GetPathRoot(Path.GetFullPath(path)) is not { Length: > 0 } drive || new DriveInfo(drive).DriveFormat != "NTFS") return false;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            return key?.GetValue("NtfsDisableLastAccessUpdate") is int flags && (flags & 1) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
