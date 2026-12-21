using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using WinCleaner.Core.Util;

namespace WinCleaner.Core.Modules.Taskbar;

/// <summary>One item on the taskbar.</summary>
/// <param name="Position">Order in which it was found: pins in taskbar order, then windows, then tray icons.</param>
/// <param name="Date">See <paramref name="DateMeaning"/>; null when Windows doesn't record one.</param>
public sealed record TaskbarItem(
    int Position, string Name, string Type, DateTime? Date, string DateMeaning, string Path, string Details, bool Broken = false);

/// <summary>
/// Lists what is on the taskbar: pinned items, open windows, and notification area (tray) icons
/// of running programs. Read-only.
/// </summary>
public static class TaskbarScanner
{
    public const string PinnedShortcut = "Pinned shortcut";
    public const string PinnedApp = "Pinned Store app";
    public const string OpenWindow = "Open window";
    public const string TrayIcon = "Tray icon";

    private const string TaskbandPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    private const string NotifyIconPath = @"Control Panel\NotifyIconSettings";

    public static Task<IReadOnlyList<TaskbarItem>> ScanAsync(IProgress<string>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<TaskbarItem>>(() =>
        {
            var items = new List<TaskbarItem>();
            progress?.Report("Reading pinned taskbar items...");
            AddPinned(items, ct);
            progress?.Report("Reading open windows...");
            AddWindows(items, ct);
            progress?.Report("Reading notification area icons...");
            AddTrayIcons(items, ct);
            return items;
        }, ct);

    // ---- Pinned items ----

    /// <summary>
    /// Explorer keeps the pins, in order, in the Taskband "Favorites" value: for each pin a zero byte,
    /// a 32-bit length and a shell item ID list. 0xFF marks the end. The format is undocumented, so
    /// anything unexpected ends the list.
    /// </summary>
    private static void AddPinned(List<TaskbarItem> items, CancellationToken ct)
    {
        using var key = Registry.CurrentUser.OpenSubKey(TaskbandPath);
        if (key?.GetValue("Favorites") is not byte[] data) return;

        int pos = 0;
        while (pos + 5 <= data.Length && data[pos] == 0)
        {
            ct.ThrowIfCancellationRequested();
            int length = BitConverter.ToInt32(data, pos + 1);
            pos += 5;
            if (length <= 0 || length > data.Length - pos) break;
            var (name, parsingName) = ReadIdList(data, pos, length);
            pos += length;
            if (name is null && parsingName is null) continue;

            name ??= parsingName!;
            parsingName ??= "";
            items.Add(System.IO.Path.IsPathFullyQualified(parsingName)
                ? FromShortcut(items.Count + 1, name, parsingName)
                : FromAppId(items.Count + 1, name, parsingName));
        }
    }

    private static TaskbarItem FromShortcut(int position, string name, string file)
    {
        DateTime? date = File.Exists(file) ? File.GetCreationTime(file) : null;
        bool isLink = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        var target = isLink ? Shortcut.GetTarget(file) : null;
        bool broken = date is null || (isLink && Shortcuts.ShortcutsModule.BrokenTarget(file) is not null);
        var details = date is null ? "Shortcut file is missing: " + file
            : broken ? "Target not found. Shortcut: " + file
            : "Shortcut: " + file;
        return new TaskbarItem(position, name, PinnedShortcut, date, "Shortcut created",
            target is null ? file : Environment.ExpandEnvironmentVariables(target), details, broken);
    }

    private static TaskbarItem FromAppId(int position, string name, string appId)
    {
        DateTime? date = null;
        var path = "";
        int bang = appId.IndexOf('!');
        if (bang > 0)
        {
            try
            {
                Package? package = new PackageManager().FindPackagesForUser("", appId[..bang]).FirstOrDefault();
                if (package is not null)
                {
                    date = package.InstalledDate.LocalDateTime;
                    path = package.InstalledLocation.Path;
                }
            }
            catch
            {
                // Package is being updated or its folder can't be read; show the app ID only.
            }
        }
        return new TaskbarItem(position, name, PinnedApp, date, "App installed or updated", path, "App ID: " + appId);
    }

    private static (string? Name, string? ParsingName) ReadIdList(byte[] data, int offset, int length)
    {
        // Two extra zero bytes guarantee a terminator even if the data is damaged.
        var pidl = Marshal.AllocCoTaskMem(length + 2);
        try
        {
            Marshal.Copy(data, offset, pidl, length);
            Marshal.WriteInt16(pidl, length, 0);
            if (!IsValidIdList(data, offset, length)) return (null, null);
            return (NameOf(pidl, SIGDN_NORMALDISPLAY), NameOf(pidl, SIGDN_DESKTOPABSOLUTEPARSING));
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>Checks that the item sizes stay inside the buffer before the shell walks them.</summary>
    private static bool IsValidIdList(byte[] data, int offset, int length)
    {
        int end = offset + length;
        while (offset + 2 <= end)
        {
            int size = BitConverter.ToUInt16(data, offset);
            if (size == 0) return true;
            if (size < 2 || size > end - offset) return false;
            offset += size;
        }
        return offset == end;
    }

    private static string? NameOf(IntPtr pidl, uint form)
    {
        if (SHGetNameFromIDList(pidl, form, out var ptr) != 0) return null;
        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    // ---- Open windows ----

    private static void AddWindows(List<TaskbarItem> items, CancellationToken ct)
    {
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (HasTaskbarButton(hwnd)) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        foreach (var hwnd in windows)
        {
            ct.ThrowIfCancellationRequested();
            var title = WindowText(hwnd);
            if (title.Length == 0) continue;
            uint pid = OwnerProcess(hwnd);
            var (path, started) = ProcessInfo(pid);
            items.Add(new TaskbarItem(items.Count + 1, title, OpenWindow, started, "Program started", path,
                $"Process ID {pid}" + (path.Length > 0 ? $", {System.IO.Path.GetFileName(path)}" : "")));
        }
    }

    /// <summary>The documented taskbar rule: visible, and either unowned and not a tool window, or WS_EX_APPWINDOW.</summary>
    private static bool HasTaskbarButton(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) return false;
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_APPWINDOW) == 0 &&
            ((ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0 || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)) return false;
        // Suspended Store apps keep a "visible" window that is cloaked by the app or shell. Windows on another
        // virtual desktop are cloaked by the shell too, and are left out like the taskbar does by default.
        return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    /// <summary>Store app windows belong to ApplicationFrameHost; the app itself owns the CoreWindow child.</summary>
    private static uint OwnerProcess(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (ClassName(hwnd) != "ApplicationFrameWindow") return pid;
        var core = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
        if (core != IntPtr.Zero) _ = GetWindowThreadProcessId(core, out pid);
        return pid;
    }

    private static string WindowText(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Path and start time, using limited access so it also works for elevated programs.</summary>
    private static (string Path, DateTime? Started) ProcessInfo(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return ("", null);
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            var path = QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : "";
            DateTime? started = GetProcessTimes(handle, out long created, out _, out _, out _) ? DateTime.FromFileTime(created) : null;
            return (path, started);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---- Notification area ----

    /// <summary>
    /// Windows 11 records every tray icon it has ever shown under NotifyIconSettings. Only those whose
    /// program is running now are listed. Windows 10 has no such list, so nothing is added there.
    /// </summary>
    private static void AddTrayIcons(List<TaskbarItem> items, CancellationToken ct)
    {
        using var root = Registry.CurrentUser.OpenSubKey(NotifyIconPath);
        if (root is null) return;

        var running = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var (path, started) = ProcessInfo((uint)process.Id);
                if (path.Length > 0) running.TryAdd(path, started);
            }
        }

        var seen = new HashSet<(string, string)>(); // one program can have the same icon recorded several times
        foreach (var name in root.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            using var key = root.OpenSubKey(name);
            if (key?.GetValue("ExecutablePath") is not string raw) continue;
            var path = ExpandKnownFolder(raw);
            if (!running.TryGetValue(path, out var started)) continue;

            var tip = (key.GetValue("InitialTooltip") as string)?.ReplaceLineEndings(" ").Trim();
            bool promoted = key.GetValue("IsPromoted") is 1;
            if (string.IsNullOrEmpty(tip)) tip = ProgramName(path);
            if (!seen.Add((tip, path.ToUpperInvariant()))) continue;
            items.Add(new TaskbarItem(items.Count + 1, tip, TrayIcon, started, "Program started", path,
                promoted ? "Always shown on the taskbar" : "In the hidden icons menu"));
        }
    }

    private static string ProgramName(string path)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(description)) return description;
        }
        catch
        {
            // Fall back to the file name.
        }
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Replaces a leading known-folder ID, as in <c>{6D809377-...}\App\app.exe</c>.</summary>
    private static string ExpandKnownFolder(string path)
    {
        int close = path.IndexOf('}');
        if (!path.StartsWith('{') || close < 0 || !Guid.TryParse(path[..(close + 1)], out var id)) return path;
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var ptr) != 0)
        {
            Marshal.FreeCoTaskMem(ptr);
            return path;
        }
        var folder = Marshal.PtrToStringUni(ptr);
        Marshal.FreeCoTaskMem(ptr);
        return folder + path[(close + 1)..];
    }

    private const uint SIGDN_NORMALDISPLAY = 0;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint GW_OWNER = 4;
    private const int DWMWA_CLOAKED = 14;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr name);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
}
