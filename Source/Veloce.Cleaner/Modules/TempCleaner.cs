using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class TempCleaner : ICleanerModule
    {
        private readonly string? _rootDirectory;

        public TempCleaner() : this(null) { }

        internal TempCleaner(string? rootDirectory)
        {
            _rootDirectory = rootDirectory;
        }

        public string Name => "User Temp Files";
        public string Description => "Cleans temporary files and caches stored in user %TEMP% directory.";

        private string ResolveRoot() => string.IsNullOrWhiteSpace(_rootDirectory) ? Path.GetTempPath() : _rootDirectory;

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
                    FileCount = count
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync() =>
            Task.Run(() => SafeDirectoryCleaner.CleanDirectory(ResolveRoot()));
    }
}
