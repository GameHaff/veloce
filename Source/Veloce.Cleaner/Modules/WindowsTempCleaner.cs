using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class WindowsTempCleaner : ICleanerModule
    {
        public string Name => "Windows System Temp";
        public string Description => "Cleans temporary system logs and installer caches in C:\\Windows\\Temp.";

        private static string[] Directories => new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
        };

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                var (bytes, count) = DirectoryCleaner.Scan(Directories);
                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync() => Task.Run(() => DirectoryCleaner.Clean(Directories));
    }
}
