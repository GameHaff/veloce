using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules;

public class ShaderCacheCleaner : ICleanerModule
{
    public string Name => "GPU & DirectX Shader Cache";
    public string Description => "Cleans outdated DirectX, NVIDIA, AMD, and Intel compiled shader caches.";

    private static IEnumerable<string> GetShaderCacheDirectories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) yield break;
        yield return Path.Combine(local, "D3DSCache");
        yield return Path.Combine(local, "NVIDIA", "DXCache");
        yield return Path.Combine(local, "AMD", "DxCache");
        yield return Path.Combine(local, "Intel", "ShaderCache");
    }

    public Task<CleanerCategoryResult> ScanAsync() => Task.Run(() =>
    {
        long bytes = 0, count = 0;
        foreach (var dir in GetShaderCacheDirectories())
        { var (b, c) = SafeDirectoryCleaner.ScanDirectory(dir); bytes += b; count += c; }
        return new CleanerCategoryResult { CategoryName = Name, Description = Description, BytesTotal = bytes, FileCount = count, IsSelected = false };
    });

    public Task<CleanerCleanSummary> CleanAsync() => Task.Run(() =>
    {
        var total = new CleanerCleanSummary();
        foreach (var dir in GetShaderCacheDirectories())
        {
            var s = SafeDirectoryCleaner.CleanDirectory(dir);
            total.DeletedBytes += s.DeletedBytes;
            total.DeletedFiles += s.DeletedFiles;
            total.FailedFiles += s.FailedFiles;
        }
        return total;
    });
}
