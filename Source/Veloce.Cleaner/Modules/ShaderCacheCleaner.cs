using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class ShaderCacheCleaner : ICleanerModule
    {
        public string Name => "GPU & DirectX Shader Cache";
        public string Description => "Cleans outdated DirectX, NVIDIA, AMD, and Intel compiled shader caches.";

        private static List<string> Directories
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string localLow = Path.Combine(Path.GetDirectoryName(localAppData) ?? localAppData, "LocalLow");
                return new[]
                {
                    Path.Combine(localAppData, "D3DSCache"),
                    Path.Combine(localAppData, "NVIDIA", "DXCache"),
                    Path.Combine(localAppData, "NVIDIA", "GLCache"),
                    Path.Combine(localLow, "NVIDIA", "PerDriverVersion", "DXCache"),
                    Path.Combine(localAppData, "AMD", "DxCache"),
                    Path.Combine(localAppData, "AMD", "DxcCache"),
                    Path.Combine(localAppData, "AMD", "GLCache"),
                    Path.Combine(localAppData, "AMD", "VkCache"),
                    Path.Combine(localAppData, "Intel", "ShaderCache"),
                    Path.Combine(localLow, "Intel", "ShaderCache")
                }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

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
