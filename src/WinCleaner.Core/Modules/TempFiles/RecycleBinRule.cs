using System.Runtime.InteropServices;

namespace WinCleaner.Core.Modules.TempFiles;

/// <summary>Empties the Recycle Bin, one entry per drive.</summary>
public sealed class RecycleBinRule : TempRule
{
    public override CleanupGroup Scan(CleanerContext ctx, CancellationToken ct)
    {
        var group = NewGroup(ctx);
        foreach (var drive in DriveInfo.GetDrives())
        {
            ct.ThrowIfCancellationRequested();
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;

            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(drive.RootDirectory.FullName, ref info) != 0 || info.i64NumItems == 0) continue;

            group.Entries.Add(new CleanupEntry
            {
                Key = "recyclebin:" + drive.Name,
                Display = $"Recycle Bin on {drive.Name}",
                Bytes = info.i64Size,
                FileCount = (int)Math.Min(int.MaxValue, info.i64NumItems),
                Tag = drive.RootDirectory.FullName,
            });
        }
        return group;
    }

    public override CleanResult Clean(CleanupGroup group, CleanerContext ctx, CancellationToken ct)
    {
        var result = new CleanResult();
        foreach (var entry in group.Entries.Where(e => e.Included))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Tag is not string root) continue;
            int hr = SHEmptyRecycleBin(IntPtr.Zero, root, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
            // S_OK, or E_UNEXPECTED when the bin was already empty.
            if (hr == 0 || hr == unchecked((int)0x8000FFFF))
            {
                result.BytesFreed += entry.Bytes;
                result.ItemsRemoved += entry.FileCount;
                result.CleanedEntryKeys.Add(entry.Key);
            }
            else
            {
                result.ItemsFailed++;
                result.Errors.Add($"{entry.Display}: SHEmptyRecycleBin failed (0x{hr:X8})");
            }
        }
        return result;
    }

    private const uint SHERB_NOCONFIRMATION = 0x1;
    private const uint SHERB_NOPROGRESSUI = 0x2;
    private const uint SHERB_NOSOUND = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
}
