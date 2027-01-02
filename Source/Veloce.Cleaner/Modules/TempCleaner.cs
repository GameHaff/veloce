using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules;

public class TempCleaner : ICleanerModule
{
    private readonly string? _rootDirectory;
    public TempCleaner() : this(null) { }
    internal TempCleaner(string? rootDirectory) => _rootDirectory = rootDirectory;

    public string Name => "User Temp Files";
    public string Description => "Cleans temporary files and caches stored in user %TEMP% directory.";
    private string ResolveRoot() => string.IsNullOrWhiteSpace(_rootDirectory) ? Path.GetTempPath() : _rootDirectory;

    private static readonly System.TimeSpan TempMinFileAge = System.TimeSpan.FromSeconds(60);

    public Task<CleanerCategoryResult> ScanAsync() => SafeDirectoryCleaner.ScanModuleAsync(Name, Description, ResolveRoot, minFileAge: TempMinFileAge, excludeLockedOnScan: true);
    public Task<CleanerCleanSummary> CleanAsync() => SafeDirectoryCleaner.CleanModuleAsync(ResolveRoot, minFileAge: TempMinFileAge);
}
