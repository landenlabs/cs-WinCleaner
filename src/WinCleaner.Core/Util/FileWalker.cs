namespace WinCleaner.Core.Util;

/// <summary>
/// Measures and deletes files in a folder tree. Never follows junctions or symbolic links,
/// so a link inside a temp folder can't send a delete into an unrelated part of the disk.
/// </summary>
public static class FileWalker
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    public static bool IsReparsePoint(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// A file is old enough when both its write time and creation time are before the cutoff.
    /// Checking creation time protects files that were just extracted with an old timestamp.
    /// </summary>
    public static bool IsOldEnough(FileSystemInfo info, DateTime cutoffUtc)
    {
        try
        {
            var newest = info.LastWriteTimeUtc > info.CreationTimeUtc ? info.LastWriteTimeUtc : info.CreationTimeUtc;
            return newest <= cutoffUtc;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Folders are judged by creation time only: deleting files inside a folder updates its
    /// write time, which would otherwise make every folder we just emptied look new.
    /// </summary>
    public static bool IsFolderOldEnough(DirectoryInfo dir, DateTime cutoffUtc)
    {
        try
        {
            return dir.CreationTimeUtc <= cutoffUtc;
        }
        catch
        {
            return false;
        }
    }

    public static IEnumerable<FileInfo> Files(DirectoryInfo dir, string pattern)
    {
        try
        {
            return dir.EnumerateFiles(pattern, Options).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static IEnumerable<DirectoryInfo> Directories(DirectoryInfo dir)
    {
        try
        {
            return dir.EnumerateDirectories("*", Options).Where(d => !IsReparsePoint(d)).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static IEnumerable<FileSystemInfo> Children(DirectoryInfo dir)
    {
        try
        {
            return dir.EnumerateFileSystemInfos("*", Options).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Adds up the files in a tree that match the pattern and are old enough.</summary>
    public static void Measure(DirectoryInfo dir, string pattern, bool recurse, DateTime cutoffUtc,
        ref long bytes, ref int files, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var f in Files(dir, pattern))
        {
            if (IsReparsePoint(f) || !IsOldEnough(f, cutoffUtc)) continue;
            try
            {
                bytes += f.Length;
                files++;
            }
            catch
            {
                // File vanished while scanning.
            }
        }
        if (!recurse) return;
        foreach (var sub in Directories(dir))
        {
            Measure(sub, pattern, recurse, cutoffUtc, ref bytes, ref files, ct);
        }
    }

    private static readonly EnumerationOptions StrictOptions = new()
    {
        IgnoreInaccessible = false, // a folder we can't read is not "empty"
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>True when a tree holds no files at all (only empty folders, if any) and every folder could be read.</summary>
    public static bool IsTreeEmpty(DirectoryInfo dir)
    {
        try
        {
            if (dir.EnumerateFiles("*", StrictOptions).Any()) return false;
            return dir.EnumerateDirectories("*", StrictOptions).All(d => !IsReparsePoint(d) && IsTreeEmpty(d));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// True when a program is running from a folder or has a file in it open. Loaded DLLs can't be opened for
    /// writing, so one is enough to tell. A file we have no access to counts as in use.
    /// </summary>
    public static bool HasFileInUse(DirectoryInfo dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var f in Files(dir, "*"))
        {
            if (IsReparsePoint(f) || f.IsReadOnly) continue; // read-only files can't be opened for writing at all
            try
            {
                using var stream = f.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (FileNotFoundException)
            {
                // Vanished while checking.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
        return Directories(dir).Any(d => HasFileInUse(d, ct));
    }

    public static bool TryDeleteFile(FileInfo f, CleanResult result)
    {
        try
        {
            long len = f.Length;
            if (f.IsReadOnly) f.IsReadOnly = false;
            f.Delete();
            result.BytesFreed += len;
            result.ItemsRemoved++;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.ItemsFailed++;
            if (result.Errors.Count < 200) result.Errors.Add($"{f.FullName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Deletes the matching, old-enough files in a tree, then removes folders that end up empty.
    /// The top folder itself is removed only when <paramref name="removeSelf"/> is true.
    /// </summary>
    public static void DeleteTree(DirectoryInfo dir, string pattern, bool recurse, DateTime cutoffUtc,
        bool removeSelf, CleanResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var f in Files(dir, pattern))
        {
            if (IsReparsePoint(f) || !IsOldEnough(f, cutoffUtc)) continue;
            TryDeleteFile(f, result);
        }

        if (recurse)
        {
            foreach (var sub in Directories(dir))
            {
                DeleteTree(sub, pattern, recurse, cutoffUtc, removeSelf: true, result, ct);
            }
        }

        if (!removeSelf) return;
        try
        {
            dir.Refresh();
            if (dir.Exists && !dir.EnumerateFileSystemInfos("*", Options).Any() && IsFolderOldEnough(dir, cutoffUtc))
            {
                dir.Attributes = FileAttributes.Directory;
                dir.Delete(false);
            }
        }
        catch
        {
            // A folder that is in use or not empty is left in place.
        }
    }

    /// <summary>Deletes a whole tree regardless of age. Used for verified leftovers (Store packages).</summary>
    public static void ForceDeleteTree(DirectoryInfo dir, CleanResult result, CancellationToken ct)
    {
        DeleteTree(dir, "*", recurse: true, DateTime.MaxValue, removeSelf: true, result, ct);
    }
}
