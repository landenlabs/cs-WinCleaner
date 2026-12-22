using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinCleaner.App;

/// <summary>Opens Windows File Explorer in front of the app, on the same monitor.</summary>
internal static class ExplorerWindow
{
    private const int AsfwAny = -1;
    private const int SwRestore = 9;
    private const int SwMaximize = 3;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const string ExplorerClass = "CabinetWClass";

    /// <summary>
    /// Opens the folder that holds <paramref name="path"/> with the item selected. When the item is gone,
    /// opens the nearest parent folder that still exists.
    /// </summary>
    public static void Show(IWin32Window owner, string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            OpenFolder(owner, Path.GetDirectoryName(path) ?? path);
            return;
        }
        AllowForeground();
        if (Select(path)) _ = MoveWhenOpenAsync(Screen.FromHandle(owner.Handle));
        else OpenFolder(owner, Path.GetDirectoryName(path) ?? path);
    }

    /// <summary>Opens a folder, or its nearest parent that still exists.</summary>
    public static void OpenFolder(IWin32Window owner, string path)
    {
        var folder = path;
        while (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
        if (string.IsNullOrEmpty(folder))
        {
            MessageBox.Show(owner, $"No folder in this path can be found:\n{path}", "WinCleaner", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            AllowForeground();
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true, Verb = "open" })?.Dispose();
            _ = MoveWhenOpenAsync(Screen.FromHandle(owner.Handle));
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(owner, $"Can't open {folder}:\n{ex.Message}", "WinCleaner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>The window belongs to the running Explorer process. Without this, Windows may leave it behind the app.</summary>
    private static void AllowForeground() => AllowSetForegroundWindow(AsfwAny);

    /// <summary>Explorer opens where its last window was and can't be told a monitor, so wait for its window and move it.</summary>
    private static async Task MoveWhenOpenAsync(Screen screen)
    {
        for (int i = 0; i < 100; i++) // up to 5 seconds
        {
            var window = GetForegroundWindow();
            var name = new StringBuilder(64);
            if (GetClassName(window, name, name.Capacity) > 0 && name.ToString() == ExplorerClass)
            {
                MoveTo(window, screen);
                return;
            }
            await Task.Delay(50);
        }
    }

    /// <summary>Centers a window on a monitor, made smaller if it doesn't fit. Does nothing when it is already there.</summary>
    internal static void MoveTo(IntPtr window, Screen screen)
    {
        if (Screen.FromHandle(window).DeviceName == screen.DeviceName) return;
        bool maximized = IsZoomed(window);
        if (maximized) ShowWindow(window, SwRestore);
        if (!GetWindowRect(window, out var r)) return;

        var area = screen.WorkingArea;
        int width = Math.Min(r.Right - r.Left, area.Width);
        int height = Math.Min(r.Bottom - r.Top, area.Height);
        SetWindowPos(window, IntPtr.Zero, area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2,
            width, height, SwpNoZOrder | SwpNoActivate);
        if (maximized) ShowWindow(window, SwMaximize);
    }

    private static bool Select(string path)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out var item, 0, IntPtr.Zero) != 0) return false;
        try
        {
            return SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0) == 0;
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr item, uint attributesIn, IntPtr attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
