using System.Runtime.InteropServices;
using System.Text;

namespace WinCleaner.Core.Util;

public enum PathStatus
{
    /// <summary>The file or folder exists.</summary>
    Exists,

    /// <summary>The drive is present and the path does not exist on it.</summary>
    Missing,

    /// <summary>Network path, missing drive, or a drive that isn't ready. Can't tell right now.</summary>
    Unreachable,

    /// <summary>Not an absolute path, or it holds an unknown %VARIABLE%.</summary>
    Unknown,
}

public static class PathCheck
{
    /// <summary>Expands variables, removes quotes, and returns a form that can be compared case-insensitively.</summary>
    public static string Normalize(string raw)
    {
        var s = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"').Trim());
        s = s.Replace('/', '\\');
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        while (s.Length > 3 && s.EndsWith('\\')) s = s[..^1];
        try
        {
            if (Path.IsPathFullyQualified(s)) s = Path.GetFullPath(s);
            while (s.Length > 3 && s.EndsWith('\\')) s = s[..^1];
        }
        catch
        {
            // Keep as is; invalid characters and the like.
        }
        return s.ToUpperInvariant();
    }

    public static PathStatus Check(string rawPath)
    {
        var s = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"').Trim());
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        if (s.Length == 0 || s.Contains('%')) return PathStatus.Unknown;
        if (s.StartsWith(@"\\", StringComparison.Ordinal)) return PathStatus.Unreachable; // UNC: may be offline, don't wait
        if (!Path.IsPathFullyQualified(s)) return PathStatus.Unknown;

        try
        {
            var root = Path.GetPathRoot(s);
            if (string.IsNullOrEmpty(root)) return PathStatus.Unknown;
            var drive = new DriveInfo(root);
            switch (drive.DriveType)
            {
                case DriveType.NoRootDirectory:
                    return PathStatus.Unreachable;
                case DriveType.Network or DriveType.CDRom or DriveType.Removable:
                    // A missing path on a drive that comes and goes isn't proof the path is dead.
                    return Exists(s) ? PathStatus.Exists : PathStatus.Unreachable;
            }
            if (!drive.IsReady) return PathStatus.Unreachable;
        }
        catch
        {
            return PathStatus.Unknown;
        }

        return Exists(s) ? PathStatus.Exists : PathStatus.Missing;
    }

    /// <summary>
    /// true when the path is missing and its nearest existing folder can be read. A file in a folder we have
    /// no access to (another user's profile) looks missing too, but that proves nothing.
    /// </summary>
    public static bool IsProvablyMissing(string path)
    {
        if (Check(path) != PathStatus.Missing) return false;
        try
        {
            var parent = Path.GetDirectoryName(Normalize(path));
            while (parent is not null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
            if (parent is null) return false;
            using var items = Directory.EnumerateFileSystemEntries(parent).GetEnumerator();
            items.MoveNext(); // throws when access is denied
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Exists(string s)
    {
        try
        {
            return Directory.Exists(s) || File.Exists(s);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Finds the program in a command line such as <c>"C:\App\app.exe" /min</c> or
    /// <c>C:\Program Files\App\app.exe -tray</c> (unquoted paths with spaces).
    /// Returns null when no program path can be found.
    /// </summary>
    public static string? ExtractExecutable(string commandLine)
    {
        var cmd = Environment.ExpandEnvironmentVariables(commandLine.Trim());
        if (cmd.Length == 0) return null;

        if (cmd[0] == '"')
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : cmd.Trim('"');
        }

        // Unquoted: try longer and longer prefixes that end at a space, and pick the first that exists.
        var pieces = cmd.Split(' ');
        string? firstExe = null;
        for (int i = 1; i <= pieces.Length; i++)
        {
            var candidate = string.Join(' ', pieces, 0, i);
            if (File.Exists(candidate)) return candidate;
            if (firstExe is null && HasProgramExtension(candidate)) firstExe = candidate;
        }
        return firstExe ?? pieces[0];
    }

    private static bool HasProgramExtension(string path) =>
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".com", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks a program that may be given without a folder (e.g. <c>ctfmon.exe</c>), searching the
    /// Windows and PATH folders the same way Windows would.
    /// </summary>
    public static PathStatus CheckProgram(string exe)
    {
        if (Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\", StringComparison.Ordinal)) return Check(exe);
        if (exe.Contains('%')) return PathStatus.Unknown;
        if (exe.Contains('\\') || exe.Contains('/')) return PathStatus.Unknown; // relative folder: can't tell

        var sb = new StringBuilder(1024);
        string? ext = Path.HasExtension(exe) ? null : ".exe";
        return SearchPath(null, exe, ext, sb.Capacity, sb, IntPtr.Zero) > 0 ? PathStatus.Exists : PathStatus.Missing;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint SearchPath(string? lpPath, string lpFileName, string? lpExtension,
        int nBufferLength, StringBuilder lpBuffer, IntPtr lpFilePart);
}
