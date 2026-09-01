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
                int count = 0;

                foreach (var dir in GetShaderCacheDirectories())
                {
                    try
                    {
                        if (Directory.Exists(dir))
                        {
                            var dirInfo = new DirectoryInfo(dir);
                            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.AllDirectories))
                            {
                                try
                                {
                                    bytes += file.Length;
                                    count++;
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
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
                long deletedBytes = 0;
                int deletedFiles = 0;
                int failedFiles = 0;

                foreach (var dir in GetShaderCacheDirectories())
                {
                    try
                    {
                        if (Directory.Exists(dir))
                        {
                            var dirInfo = new DirectoryInfo(dir);
                            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.AllDirectories))
                            {
                                try
                                {
                                    long len = file.Length;
                                    file.Delete();
                                    deletedBytes += len;
                                    deletedFiles++;
                                }
                                catch
                                {
                                    failedFiles++;
                                }
                            }
                        }
                    }
                    catch { }
                }

                return new CleanerCleanSummary
                {
                    DeletedBytes = deletedBytes,
                    DeletedFiles = deletedFiles,
                    FailedFiles = failedFiles
                };
            });
        }
    }
}
