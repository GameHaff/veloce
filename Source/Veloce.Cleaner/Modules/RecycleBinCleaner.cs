using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Native;

namespace Veloce.Cleaner.Modules
{
    public class RecycleBinCleaner : ICleanerModule
    {
        public string Name => "Recycle Bin";
        public string Description => "Empties discarded files from the Windows Recycle Bin.";

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                var (bytes, items) = Query();
                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = (int)Math.Min(items, int.MaxValue)
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                var (bytes, items) = Query();
                if (items == 0)
                {
                    return new CleanerCleanSummary();
                }

                int res = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null,
                    NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);

                bool ok = res == 0 || res == NativeMethods.E_UNEXPECTED; // E_UNEXPECTED = already empty
                if (!ok)
                {
                    Logger.Warning($"SHEmptyRecycleBin failed with HRESULT 0x{res:X8}", "Cleaner");
                }

                return new CleanerCleanSummary
                {
                    DeletedBytes = ok ? bytes : 0,
                    DeletedFiles = ok ? (int)Math.Min(items, int.MaxValue) : 0,
                    FailedFiles = ok ? 0 : (int)Math.Min(items, int.MaxValue)
                };
            });
        }

        private static (long Bytes, long Items) Query()
        {
            try
            {
                var info = new NativeMethods.SHQUERYRBINFO { cbSize = Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>() };
                if (NativeMethods.SHQueryRecycleBin(null, ref info) == 0)
                {
                    return (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems));
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"SHQueryRecycleBin failed: {ex.Message}", "Cleaner");
            }
            return (0, 0);
        }
    }
}
