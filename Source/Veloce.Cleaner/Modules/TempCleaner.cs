using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class TempCleaner : ICleanerModule
    {
        public string Name => "User Temp Files";
        public string Description => "Cleans temporary files and caches stored in user %TEMP% directory.";

        private static string[] Directories => new[] { Path.GetTempPath() };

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
