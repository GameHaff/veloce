using Veloce.Cleaner;
using Veloce.Core.Models;
using Veloce.GameDetection.Discovery;
using Veloce.Management;

namespace Veloce.Tests;

internal sealed class FakeCleanerModule(string name) : ICleanerModule
{
    public string Name => name;
    public string Description => "In-memory cleaner";
    public int CleanCalls { get; private set; }
    public Task<CleanerCategoryResult> ScanAsync() => Task.FromResult(new CleanerCategoryResult
        { CategoryName = Name, FileCount = 2, BytesTotal = 20 });
    public Task<CleanerCleanSummary> CleanAsync()
    {
        CleanCalls++;
        return Task.FromResult(new CleanerCleanSummary { DeletedFiles = 2, DeletedBytes = 20 });
    }
}

internal sealed class FakeGameScanner(string executablePath) : IGameScanner
{
    public string LauncherName => "Fixture";
    public int ScanCalls { get; private set; }
    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ScanCalls++;
        return Task.FromResult(new List<GameProfile> { new()
        {
            Name = "Fixture game", ExecutablePath = executablePath,
            ProcessName = "fixture", DiscoverySource = "AutoDiscovered"
        } });
    }
}

internal sealed class FakeStartupManager(string storagePath) : StartupManager(storagePath)
{
    public override Task<List<StartupItem>> GetStartupItemsAsync() => Task.FromResult(
        new List<StartupItem> { new() { Name = "Fixture startup" } });
}

internal sealed class FakeSecurityScanner : SecurityScanner
{
    public override Task<List<DetectedSecurityModule>> ScanModulesAsync() => Task.FromResult(
        new List<DetectedSecurityModule> { new() { Name = "Fixture module" } });
}

internal static class TestInventory
{
    public static DebloatManager Debloat() => new(() => string.Join("\n", new[]
    {
        "Name : Microsoft.WindowsCalculator", "PackageFullName : Calculator_fixture", "Publisher : Microsoft",
        "Name : Microsoft.WindowsStore", "PackageFullName : Store_fixture", "Publisher : Microsoft",
        "Name : Microsoft.WindowsTerminal", "PackageFullName : Terminal_fixture", "Publisher : Microsoft"
    }));
    public static ServiceManager Services() => new(() => new[]
    {
        new WindowsServiceItem { ServiceName = "RpcSs", DisplayName = "Fixture RPC", Status = "Running", StartType = "Automatic" }
    });
}
