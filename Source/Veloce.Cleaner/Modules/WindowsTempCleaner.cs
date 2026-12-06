using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class WindowsTempCleaner : ICleanerModule
    {
        private readonly string? _rootDirectory;

        public WindowsTempCleaner() : this(null) { }

        internal WindowsTempCleaner(string? rootDirectory)
        {
            _rootDirectory = rootDirectory;
        }

        public string Name => "Windows System Temp";
        public string Description => "Cleans temporary system logs and installer caches in C:\\Windows\\Temp.";

        private string ResolveRoot() => string.IsNullOrWhiteSpace(_rootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
            : _rootDirectory;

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
