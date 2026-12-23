namespace WinCleaner.Core.Util;

/// <summary>Reads Python virtual environments without running Python.</summary>
public static class PythonEnvironment
{
    /// <summary>Marks a virtual environment, and names the Python it was made with.</summary>
    public const string ConfigFile = "pyvenv.cfg";

    public static bool IsVirtual(DirectoryInfo folder) => File.Exists(Path.Combine(folder.FullName, ConfigFile));

    /// <summary>The folder of the Python that a virtual environment uses, or null when that can't be read.</summary>
    public static string? ReadHome(DirectoryInfo folder)
    {
        try
        {
            var home = File.ReadLines(Path.Combine(folder.FullName, ConfigFile)).Select(l => l.Split('=', 2))
                .FirstOrDefault(p => p.Length == 2 && p[0].Trim() == "home")?[1].Trim();
            return string.IsNullOrEmpty(home) ? null : home;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
