using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace WinCleaner.Core.Util;

public static class SystemInfo
{
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string AppDataDirectory
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinCleaner");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string BackupDirectory
    {
        get
        {
            var dir = Path.Combine(AppDataDirectory, "backups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string NewBackupFile(string backupDir, string prefix, string extension) =>
        Path.Combine(backupDir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss-fff}{extension}");

    /// <summary>Runs a console tool without a window and returns (exit code, combined output).</summary>
    public static (int ExitCode, string Output) Run(string fileName, string arguments, int timeoutMs = 120_000)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { /* already gone */ }
            return (-1, $"{fileName} timed out");
        }
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    public static string SystemTool(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    /// <summary>Tells running programs (Explorer and others) that environment variables changed.</summary>
    public static void BroadcastEnvironmentChange()
    {
        _ = SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "Environment",
            0x0002 /* SMTO_ABORTIFHUNG */, 5000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
        uint flags, uint timeout, out IntPtr result);
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} B" : $"{v:0.##} {units[u]}";
    }
}
