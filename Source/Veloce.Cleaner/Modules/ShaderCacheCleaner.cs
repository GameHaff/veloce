using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class ShaderCacheCleaner : ICleanerModule
    {
        public string Name => "GPU & DirectX Shader Cache";
        public string Description => "Cleans outdated DirectX, NVIDIA, AMD, and Intel compiled shader caches.";

        private static IEnumerable<string> GetShaderCacheDirectories()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return Path.Combine(localAppData, "D3DSCache");
            yield return Path.Combine(localAppData, "NVIDIA", "DXCache");
            yield return Path.Combine(localAppData, "AMD", "DxCache");
            yield return Path.Combine(localAppData, "Intel", "ShaderCache");
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                long count = 0;

                foreach (var dir in GetShaderCacheDirectories())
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
                    FileCount = count,
                    IsSelected = false
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                var total = new CleanerCleanSummary();

                foreach (var dir in GetShaderCacheDirectories())
                {
                    var summary = SafeDirectoryCleaner.CleanDirectory(dir);
                    total.DeletedBytes += summary.DeletedBytes;
                    total.DeletedFiles += summary.DeletedFiles;
                    total.FailedFiles += summary.FailedFiles;
                }

                return total;
            });
        }
    }
}
