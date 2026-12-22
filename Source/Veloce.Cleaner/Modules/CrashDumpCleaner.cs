using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules;

public class CrashDumpCleaner : ICleanerModule
{
    private readonly string? _rootDirectory;
    public CrashDumpCleaner() : this(null) { }
    internal CrashDumpCleaner(string? rootDirectory) => _rootDirectory = rootDirectory;

    public string Name => "Application Crash Dumps";
    public string Description => "Cleans accumulated user-mode application crash dump (.dmp) files from %LOCALAPPDATA%\\CrashDumps.";

    private string ResolveRoot() => !string.IsNullOrWhiteSpace(_rootDirectory) ? _rootDirectory :
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local ? Path.Combine(local, "CrashDumps") : string.Empty;

    public Task<CleanerCategoryResult> ScanAsync() =>
        SafeDirectoryCleaner.ScanModuleAsync(Name, Description, ResolveRoot, explicitSelection: true, selected: false, searchPattern: "*.dmp");

    public Task<CleanerCleanSummary> CleanAsync() => SafeDirectoryCleaner.CleanModuleAsync(ResolveRoot, searchPattern: "*.dmp");
}
