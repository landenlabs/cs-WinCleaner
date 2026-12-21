using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinCleaner.Core.Modules.DiskCleanup;

/// <summary>One Disk Cleanup (cleanmgr.exe) handler and the space it reports for a drive.</summary>
public sealed class DiskCleanupItem
{
    /// <summary>Subkey name under VolumeCaches, e.g. "Update Cleanup".</summary>
    public required string KeyName { get; init; }

    public required string DisplayName { get; init; }

    public string Description { get; init; } = "";

    public long Bytes { get; init; }

    /// <summary>Disk Cleanup checks this item by default.</summary>
    public bool EnabledByDefault { get; init; }

    /// <summary>false when Disk Cleanup would leave this item out of its list (empty, not applicable, or failed).</summary>
    public bool ShownByDiskCleanup { get; init; }

    /// <summary>Why the item is hidden or could not be measured.</summary>
    public string? Note { get; init; }

    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// Reads the same handlers cleanmgr.exe uses (HKLM\...\Explorer\VolumeCaches) and asks each one
/// how much space it would free. Nothing is deleted: Purge is never called.
/// Run elevated to get the "Clean up system files" list (Windows Update Cleanup, previous installations, ...).
/// </summary>
public static class DiskCleanupScanner
{
    private const string VolumeCachesKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

    /// <summary>
    /// Asks each handler in name order. A handler that crashes takes the process with it, so the app calls this
    /// from a worker process and uses <paramref name="startAfter"/> to carry on past the one that crashed.
    /// </summary>
    /// <param name="onStep">Called before each call into the handler, so a crash can be pinned to one.</param>
    /// <param name="onStart">Called with the handler name, its number and the total, before it is asked.</param>
    public static Task ScanAsync(string drive, string? startAfter, Action<string, int, int> onStart,
        Action<string> onStep, Action<DiskCleanupItem> onItem, CancellationToken ct)
    {
        var volume = Path.GetPathRoot(drive) ?? drive;
        if (!volume.EndsWith('\\')) volume += "\\";

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // cleanmgr runs its handlers on an STA thread, so do the same.
        var thread = new Thread(() =>
        {
            try
            {
                ScanAll(volume, startAfter, onStart, onStep, onItem, ct);
                tcs.SetResult();
            }
            catch (OperationCanceledException)
            {
                tcs.SetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Disk Cleanup scan",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static void ScanAll(string volume, string? startAfter, Action<string, int, int> onStart,
        Action<string> onStep, Action<DiskCleanupItem> onItem, CancellationToken ct)
    {
        using var root = Registry.LocalMachine.OpenSubKey(VolumeCachesKey);
        if (root is null) return;

        var names = root.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (startAfter is not null && StringComparer.OrdinalIgnoreCase.Compare(names[i], startAfter) <= 0) continue;
            onStart(names[i], i + 1, names.Length);
            onItem(ScanHandler(names[i], volume, onStep, ct));
        }
        ct.ThrowIfCancellationRequested();
    }

    private static DiskCleanupItem ScanHandler(string keyName, string volume, Action<string> onStep, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        // Some handlers save state in their key, so open it writable when we can (admin only).
        RegistryKey? key = null;
        try
        {
            key = Registry.LocalMachine.OpenSubKey($@"{VolumeCachesKey}\{keyName}", writable: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // fall back to read-only below
        }
        key ??= Registry.LocalMachine.OpenSubKey($@"{VolumeCachesKey}\{keyName}");

        using (key)
        {
            var regDisplay = ResolveIndirect(key?.GetValue("Display") as string);
            var regDescription = ResolveIndirect(key?.GetValue("Description") as string);
            DiskCleanupItem Fail(string note) => new()
            {
                KeyName = keyName,
                DisplayName = regDisplay ?? keyName,
                Description = regDescription ?? "",
                ShownByDiskCleanup = false,
                Note = note,
                Elapsed = DateTime.UtcNow - started,
            };

            if (key is null) return Fail("Registry key could not be opened");
            if (key.GetValue(null) is not string clsidText || !Guid.TryParse(clsidText, out var clsid))
                return Fail("No handler CLSID registered");

            object? instance = null;
            try
            {
                var type = Type.GetTypeFromCLSID(clsid, throwOnError: false);
                if (type is null) return Fail("Handler is not registered");
                try
                {
                    onStep("Create");
                    instance = Activator.CreateInstance(type);
                }
                catch (Exception ex)
                {
                    return Fail($"Handler could not be loaded ({HResultText(ex)})");
                }
                if (instance is not IEmptyVolumeCache cache) return Fail("Handler does not implement IEmptyVolumeCache");

                var hkey = key.Handle.DangerousGetHandle();
                uint flags = 0;
                IntPtr pDisplay = IntPtr.Zero, pDescription = IntPtr.Zero;
                onStep(instance is IEmptyVolumeCache2 ? "InitializeEx" : "Initialize");
                int hr = instance is IEmptyVolumeCache2 cache2
                    ? cache2.InitializeEx(hkey, volume, keyName, out pDisplay, out pDescription, out _, ref flags)
                    : cache.Initialize(hkey, volume, out pDisplay, out pDescription, ref flags);

                onStep("Read returned text");
                var display = ReadString(pDisplay) ?? regDisplay ?? keyName;
                var description = ReadString(pDescription) ?? regDescription ?? "";

                if (hr < 0) return Fail($"Initialize failed (0x{hr:X8})");
                bool enabledByDefault = (flags & EVCF_ENABLEBYDEFAULT) != 0;
                if (hr == S_FALSE)
                {
                    // The handler says there is nothing to clean on this drive, so cleanmgr hides it.
                    onStep("Deactivate");
                    Deactivate(cache);
                    return new DiskCleanupItem
                    {
                        KeyName = keyName, DisplayName = display, Description = description,
                        EnabledByDefault = enabledByDefault, ShownByDiskCleanup = false,
                        // System handlers (Windows Update Cleanup, ...) also answer this way when not elevated.
                        Note = Util.SystemInfo.IsElevated() ? "Nothing to clean on this drive" : "Nothing to clean, or requires administrator",
                        Elapsed = DateTime.UtcNow - started,
                    };
                }

                var callback = new ScanCallback(ct);
                ulong used = 0;
                onStep("GetSpaceUsed");
                hr = cache.GetSpaceUsed(out used, callback);
                ct.ThrowIfCancellationRequested();
                onStep("Deactivate");
                Deactivate(cache);

                if (hr < 0)
                {
                    return new DiskCleanupItem
                    {
                        KeyName = keyName, DisplayName = display, Description = description,
                        EnabledByDefault = enabledByDefault, ShownByDiskCleanup = false,
                        Note = $"GetSpaceUsed failed (0x{hr:X8})", Elapsed = DateTime.UtcNow - started,
                    };
                }

                bool hideIfZero = (flags & EVCF_DONTSHOWIFZERO) != 0;
                bool removed = (flags & EVCF_REMOVEFROMLIST) != 0;
                bool shown = !removed && !(hideIfZero && used == 0);
                return new DiskCleanupItem
                {
                    KeyName = keyName,
                    DisplayName = display,
                    Description = description,
                    Bytes = (long)Math.Min(used, long.MaxValue),
                    EnabledByDefault = enabledByDefault,
                    ShownByDiskCleanup = shown,
                    Note = removed ? "Handler asked to be left out of the list" : !shown ? "Empty (hidden by Disk Cleanup)" : null,
                    Elapsed = DateTime.UtcNow - started,
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Fail($"Handler failed ({HResultText(ex)})");
            }
            finally
            {
                if (instance is not null && Marshal.IsComObject(instance))
                {
                    onStep("Release");
                    Marshal.FinalReleaseComObject(instance);
                }
            }
        }
    }

    /// <summary>The handler's class ID, DLL and version, for error reports. Doesn't load the handler.</summary>
    public static string DescribeHandler(string keyName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{VolumeCachesKey}\{keyName}");
            if (key?.GetValue(null) is not string clsid) return "no class ID registered";
            using var server = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
            if (server?.GetValue(null) is not string dll) return clsid;
            dll = Environment.ExpandEnvironmentVariables(dll.Trim('"'));
            var version = File.Exists(dll) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(dll) : null;
            return $"{clsid} {dll} (version {version?.FileVersion ?? "unknown"}, {version?.CompanyName ?? "unknown company"})";
        }
        catch (Exception ex)
        {
            return "could not be read: " + ex.Message;
        }
    }

    private static void Deactivate(IEmptyVolumeCache cache)
    {
        try
        {
            cache.Deactivate(out _);
        }
        catch
        {
            // Some handlers fail Deactivate when nothing was purged; that is harmless.
        }
    }

    private static string HResultText(Exception ex) => $"0x{ex.HResult:X8}: {ex.Message}";

    /// <summary>
    /// Copies a string returned by a handler. It is deliberately not freed: handlers should allocate it with
    /// CoTaskMemAlloc, but freeing one that doesn't would corrupt the heap. The worker process exits soon anyway.
    /// </summary>
    private static string? ReadString(IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        var s = Marshal.PtrToStringUni(p);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    /// <summary>Turns "@C:\Windows\system32\foo.dll,-101" into the localized text.</summary>
    private static string? ResolveIndirect(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith('@')) return value;
        var buffer = new char[1024];
        return SHLoadIndirectString(value, buffer, (uint)buffer.Length, IntPtr.Zero) == 0
            ? new string(buffer, 0, Array.IndexOf(buffer, '\0') is var n and >= 0 ? n : buffer.Length)
            : null;
    }

    // --- COM interop (emptyvc.h) ---

    private const int S_FALSE = 1;
    private const int E_ABORT = unchecked((int)0x80004004);
    private const uint EVCF_ENABLEBYDEFAULT = 0x0002;
    private const uint EVCF_REMOVEFROMLIST = 0x0004;
    private const uint EVCF_DONTSHOWIFZERO = 0x0010;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, [Out] char[] pszOutBuf, uint cchOutBuf, IntPtr ppvReserved);

    [ComImport, Guid("8FCE5227-04DA-11d1-A004-00805F8ABE06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEmptyVolumeCache
    {
        [PreserveSig]
        int Initialize(IntPtr hkRegKey, [MarshalAs(UnmanagedType.LPWStr)] string pcwszVolume,
            out IntPtr ppwszDisplayName, out IntPtr ppwszDescription, ref uint pdwFlags);

        [PreserveSig]
        int GetSpaceUsed(out ulong pdwlSpaceUsed, IEmptyVolumeCacheCallBack picb);

        [PreserveSig]
        int Purge(ulong dwlSpaceToFree, IEmptyVolumeCacheCallBack picb);

        [PreserveSig]
        int ShowProperties(IntPtr hwnd);

        [PreserveSig]
        int Deactivate(out uint pdwFlags);
    }

    [ComImport, Guid("02b7e3ba-4db3-11d2-b2d9-00c04f8eec8c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEmptyVolumeCache2 : IEmptyVolumeCache
    {
        // Base interface methods must be redeclared, in order, for COM vtable layout.
        [PreserveSig]
        new int Initialize(IntPtr hkRegKey, [MarshalAs(UnmanagedType.LPWStr)] string pcwszVolume,
            out IntPtr ppwszDisplayName, out IntPtr ppwszDescription, ref uint pdwFlags);

        [PreserveSig]
        new int GetSpaceUsed(out ulong pdwlSpaceUsed, IEmptyVolumeCacheCallBack picb);

        [PreserveSig]
        new int Purge(ulong dwlSpaceToFree, IEmptyVolumeCacheCallBack picb);

        [PreserveSig]
        new int ShowProperties(IntPtr hwnd);

        [PreserveSig]
        new int Deactivate(out uint pdwFlags);

        [PreserveSig]
        int InitializeEx(IntPtr hkRegKey, [MarshalAs(UnmanagedType.LPWStr)] string pcwszVolume,
            [MarshalAs(UnmanagedType.LPWStr)] string pcwszKeyName,
            out IntPtr ppwszDisplayName, out IntPtr ppwszDescription, out IntPtr ppwszBtnText, ref uint pdwFlags);
    }

    [ComImport, Guid("6E793361-73C6-11D0-8469-00AA00442901"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEmptyVolumeCacheCallBack
    {
        [PreserveSig]
        int ScanProgress(ulong dwlSpaceUsed, uint dwFlags, [MarshalAs(UnmanagedType.LPWStr)] string? pcwszStatus);

        [PreserveSig]
        int PurgeProgress(ulong dwlSpaceFreed, ulong dwlSpaceToFree, uint dwFlags, [MarshalAs(UnmanagedType.LPWStr)] string? pcwszStatus);
    }

    /// <summary>Lets the user cancel a slow handler (Windows Update Cleanup can take minutes).</summary>
    [ComVisible(true)]
    private sealed class ScanCallback(CancellationToken ct) : IEmptyVolumeCacheCallBack
    {
        public int ScanProgress(ulong dwlSpaceUsed, uint dwFlags, string? pcwszStatus) => ct.IsCancellationRequested ? E_ABORT : 0;

        // Never purging, so abort if a handler ever calls this.
        public int PurgeProgress(ulong dwlSpaceFreed, ulong dwlSpaceToFree, uint dwFlags, string? pcwszStatus) => E_ABORT;
    }
}
