using System;
using System.Threading.Tasks;
using Veloce.Native;

namespace Veloce.Cleaner.Modules
{
    public class RecycleBinCleaner : ICleanerModule
    {
        public string Name => "Recycle Bin";
        public string Description => "Empties discarded files from the Windows Recycle Bin.";

        public Task<CleanerCategoryResult> ScanAsync()
        {
            // Scanning exact RecycleBin size requires SHQueryRecycleBin
            return Task.FromResult(new CleanerCategoryResult
            {
                CategoryName = Name,
                Description = Description,
                BytesTotal = 0,
                FileCount = 0
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                int res = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null,
                    NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);

                return new CleanerCleanSummary
                {
                    DeletedBytes = 0,
                    DeletedFiles = (res == 0) ? 1 : 0,
                    FailedFiles = (res == 0) ? 0 : 1
                };
            });
        }
    }
}
