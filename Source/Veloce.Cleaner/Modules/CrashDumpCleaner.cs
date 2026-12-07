using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class CrashDumpCleaner : ICleanerModule
    {
        private readonly string? _rootDirectory;

        public CrashDumpCleaner() : this(null) { }

        internal CrashDumpCleaner(string? rootDirectory)
        {
            _rootDirectory = rootDirectory;
        }

        public string Name => "Application Crash Dumps";
        public string Description => "Cleans accumulated user-mode application crash dump (.dmp) files from %LOCALAPPDATA%\\CrashDumps.";

        private string ResolveRoot()
        {
            if (!string.IsNullOrWhiteSpace(_rootDirectory))
                return _rootDirectory;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(localAppData)
                ? string.Empty
                : Path.Combine(localAppData, "CrashDumps");
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                var (bytes, count) = SafeDirectoryCleaner.ScanDirectory(ResolveRoot());
                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count,
                    RequiresExplicitSelection = true,
                    IsSelected = false
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync() =>
            Task.Run(() => SafeDirectoryCleaner.CleanDirectory(ResolveRoot()));
    }
}
