using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    // Cleans Windows Error Reporting archives and queues. These are system
    // generated diagnostic reports, not user data. Directories that cannot be
    // read (for example the shared %ProgramData% location without elevation)
    // are safely skipped by SafeDirectoryCleaner instead of failing the scan.
    public class WindowsErrorReportsCleaner : ICleanerModule
    {
        private readonly string? _programDataOverride;
        private readonly string? _localAppDataOverride;

        public WindowsErrorReportsCleaner() : this(null, null) { }

        internal WindowsErrorReportsCleaner(string? programDataOverride, string? localAppDataOverride)
        {
            _programDataOverride = programDataOverride;
            _localAppDataOverride = localAppDataOverride;
        }

        public string Name => "Windows Error Reports";
        public string Description => "Cleans archived and queued Windows Error Reporting (WER) reports.";

        private IEnumerable<string> GetReportDirectories()
        {
            string programData = string.IsNullOrWhiteSpace(_programDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                : _programDataOverride;
            string localAppData = string.IsNullOrWhiteSpace(_localAppDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : _localAppDataOverride;

            yield return Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive");
            yield return Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue");
            yield return Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive");
            yield return Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue");
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                long count = 0;
                foreach (var dir in GetReportDirectories())
                {
                    var (dirBytes, dirCount) = SafeDirectoryCleaner.ScanDirectory(dir);
                    bytes += dirBytes;
                    count += dirCount;
                }

                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                var total = new CleanerCleanSummary();
                foreach (var dir in GetReportDirectories())
                    total.Add(SafeDirectoryCleaner.CleanDirectory(dir));
                return total;
            });
        }
    }
}
