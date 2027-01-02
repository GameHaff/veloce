using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Native;

namespace Veloce.Cleaner.Modules;

public class RecycleBinCleaner : ICleanerModule
{
    public string Name => "Recycle Bin";
    public string Description => "Empties discarded files from the Windows Recycle Bin.";

    public Task<CleanerCategoryResult> ScanAsync() => Task.Run(() =>
    {
        long bytes = 0, items = 0;
        if (OperatingSystem.IsWindows())
        {
            try { var info = Query(); bytes = info.Bytes; items = info.Items; }
            catch { }
        }
        return new CleanerCategoryResult
        {
            CategoryName = Name, Description = Description, BytesTotal = bytes, FileCount = items,
            RequiresExplicitSelection = true, IsSelected = false
        };
    });

    public Task<CleanerCleanSummary> CleanAsync() => Task.Run(() =>
    {
        if (!OperatingSystem.IsWindows()) return new CleanerCleanSummary();
        var before = Query();
        if (before.Items == 0) return new CleanerCleanSummary();
        int result = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null,
            NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);
        var after = Query();
        bool ok = result == 0 || result == unchecked((int)0x8000FFFF) || after.Items == 0;
        return new CleanerCleanSummary
        {
            DeletedBytes = Math.Max(0, before.Bytes - after.Bytes),
            DeletedFiles = Math.Max(0, before.Items - after.Items),
            FailedFiles = ok ? 0 : Math.Max(1, after.Items)
        };
    });

    private static NativeMethods.RecycleBinInfo Query()
    {
        var info = new NativeMethods.RecycleBinInfo { Size = (uint)Marshal.SizeOf<NativeMethods.RecycleBinInfo>() };
        Marshal.ThrowExceptionForHR(NativeMethods.SHQueryRecycleBin(null, ref info));
        return info;
    }
}
