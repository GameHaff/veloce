using System.ServiceProcess;
using System.Text.Json;
using Veloce.Cleaner;
using Veloce.Cleaner.Modules;
using Veloce.GameDetection.Discovery;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests;

public class WindowsHostIntegrationFactAttribute : FactAttribute
{
    public WindowsHostIntegrationFactAttribute(string area)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("VELOCE_WINDOWS_INTEGRATION") != area)
        {
            Skip = "Run on the dedicated GitHub-hosted Windows integration job.";
        }
    }
}

public class WindowsHostIntegrationTests
{
    [WindowsHostIntegrationFact("discovery")]
    public async Task InstalledLaunchersDiscoverGamesAndIgnoreMissingExecutables()
    {
        var expected = Assert.IsType<DiscoveryFixture[]>(JsonSerializer.Deserialize<DiscoveryFixture[]>(
            File.ReadAllText(RequiredVariable("VELOCE_DISCOVERY_FIXTURES"))));
        var discovered = await new GameDiscoveryEngine().DiscoverAllGamesAsync();
        Assert.Equal(new[] { "Epic", "Steam" }, expected.Select(fixture => fixture.Launcher).OrderBy(name => name).ToArray());
        foreach (var fixture in expected)
        {
            var game = Assert.Single(discovered, item => item.Launcher == fixture.Launcher && item.Name == fixture.Name);
            Assert.Equal("AutoDiscovered", game.DiscoverySource);
            Assert.Equal(Path.GetFullPath(fixture.Path), Path.GetFullPath(game.ExecutablePath), ignoreCase: true);
            Assert.Equal(Path.GetFileNameWithoutExtension(fixture.Path), game.ProcessName);
        }
        Assert.DoesNotContain(discovered, item => item.Name == "Veloce missing game fixture");
    }

    [WindowsHostIntegrationFact("mutations")]
    public async Task CleanerDeletesSelectedTemporaryFileButLeavesLockedAndOutsideFiles()
    {
        var sandbox = RequiredVariable("VELOCE_CLEANER_SANDBOX");
        var temp = Path.Combine(sandbox, "temp");
        Assert.Equal(Path.GetFullPath(temp), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), ignoreCase: true);
        var disposable = Path.Combine(temp, "disposable.tmp");
        var locked = Path.Combine(temp, "open.tmp");
        var outside = Path.Combine(sandbox, "outside.txt");
        byte[] contents = new byte[512];
        File.WriteAllBytes(disposable, contents);
        File.WriteAllText(outside, "Keep me");
        using (var handle = new FileStream(locked, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            var tempCleaner = new TempCleaner();
            var scan = await tempCleaner.ScanAsync();
            Assert.True(scan.FileCount >= 2);
            var result = await new CleanerEngine().CleanSelectedAsync(new[] { tempCleaner.Name });
            Assert.True(result.DeletedFiles >= 1);
            Assert.True(result.DeletedBytes >= contents.Length);
            Assert.True(result.FailedFiles >= 1);
            Assert.False(File.Exists(disposable));
            Assert.True(File.Exists(locked));
            Assert.Equal("Keep me", File.ReadAllText(outside));
        }
    }

    [WindowsHostIntegrationFact("mutations")]
    public async Task ServiceManagerStartsAndStopsOnlyTheDisposableWindowsService()
    {
        var serviceName = RequiredVariable("VELOCE_TEST_SERVICE");
        Assert.StartsWith("VeloceIntegrationTest", serviceName);
        var manager = new ServiceManager();
        var item = Assert.Single(await manager.GetAllServicesAsync(), entry => entry.ServiceName == serviceName);
        using var controller = new ServiceController(serviceName);
        Assert.Equal(ServiceControllerStatus.Stopped, controller.Status);

        var start = await manager.StartServiceAsync(item);
        Assert.True(start.Success, start.Message);
        controller.Refresh();
        Assert.Equal(ServiceControllerStatus.Running, controller.Status);
        Assert.Equal("Running", item.Status);

        var stop = await manager.StopServiceAsync(item);
        Assert.True(stop.Success, stop.Message);
        controller.Refresh();
        Assert.Equal(ServiceControllerStatus.Stopped, controller.Status);
        Assert.Equal("Stopped", item.Status);
    }

    private static string RequiredVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Missing integration variable {name}.");

    private sealed record DiscoveryFixture(string Launcher, string Name, string Path);
}
