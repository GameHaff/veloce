using System.IO;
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
        var previousTemp = Environment.GetEnvironmentVariable("TEMP");
        var previousTmp = Environment.GetEnvironmentVariable("TMP");
        Environment.SetEnvironmentVariable("TEMP", temp);
        Environment.SetEnvironmentVariable("TMP", temp);
        try
        {
            Assert.Equal(Path.GetFullPath(temp), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), ignoreCase: true);
            var disposable = Path.Combine(temp, "disposable.tmp");
            var locked = Path.Combine(temp, "open.tmp");
            var recent = Path.Combine(temp, "recent.tmp");
            var outside = Path.Combine(sandbox, "outside.txt");
            byte[] contents = new byte[512];
            File.WriteAllBytes(disposable, contents);
            File.WriteAllBytes(locked, [1, 2, 3, 4]);
            File.WriteAllText(recent, "Keep recent");
            File.WriteAllText(outside, "Keep me");
            DateTime oldUtc = DateTime.UtcNow.AddMinutes(-5);
            File.SetLastWriteTimeUtc(disposable, oldUtc);
            File.SetLastWriteTimeUtc(locked, oldUtc);
            using (var handle = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var tempCleaner = new TempCleaner();
                var scan = await tempCleaner.ScanAsync();
                Assert.Equal(1, scan.FileCount);
                var result = await new CleanerEngine().CleanSelectedAsync(new[] { tempCleaner.Name });
                Assert.Equal(1, result.DeletedFiles);
                Assert.Equal(contents.Length, result.DeletedBytes);
                Assert.Equal(1, result.FailedFiles);
                Assert.False(File.Exists(disposable));
                Assert.True(File.Exists(locked));
                Assert.True(File.Exists(recent));
                Assert.Equal("Keep me", File.ReadAllText(outside));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEMP", previousTemp);
            Environment.SetEnvironmentVariable("TMP", previousTmp);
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

        using var dependent = new ServiceController(RequiredVariable("VELOCE_TEST_DEPENDENT_SERVICE"));
        dependent.Start();
        dependent.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
        var rejected = await manager.StopServiceAsync(item);
        Assert.False(rejected.Success);
        Assert.Contains(dependent.DisplayName, rejected.Message);
        controller.Refresh();
        dependent.Refresh();
        Assert.Equal(ServiceControllerStatus.Running, controller.Status);
        Assert.Equal(ServiceControllerStatus.Running, dependent.Status);
        dependent.Stop();
        dependent.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));

        var stop = await manager.StopServiceAsync(item);
        Assert.True(stop.Success, stop.Message);
        controller.Refresh();
        Assert.Equal(ServiceControllerStatus.Stopped, controller.Status);
        Assert.Equal("Stopped", item.Status);
    }

    [WindowsHostIntegrationFact("mutations")]
    public async Task ScheduledTasksReturnsRegisteredWindowsTaskPaths()
    {
        var taskPath = RequiredVariable("VELOCE_TEST_TASK_PATH");
        Assert.StartsWith(@"\VeloceIntegrationTest", taskPath);
        var tasks = await ScheduledTasks.ReadAsync();
        Assert.NotEmpty(tasks);
        Assert.All(tasks, task => Assert.StartsWith(@"\", task.Path));
        Assert.Equal(tasks.Count, tasks.Select(task => task.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var original = Assert.Single(tasks, task => task.Path == taskPath);
        Assert.True(original.Enabled);
        Assert.False(original.HasBackup);
        await ScheduledTasks.SetEnabledAsync(taskPath, false);
        var disabled = Assert.Single(await ScheduledTasks.ReadAsync(), task => task.Path == taskPath);
        Assert.False(disabled.Enabled);
        Assert.True(disabled.HasBackup);
        await ScheduledTasks.RestoreAsync(taskPath);
        var restored = Assert.Single(await ScheduledTasks.ReadAsync(), task => task.Path == taskPath);
        Assert.True(restored.Enabled);
        Assert.False(restored.HasBackup);
    }

    private static string RequiredVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Missing integration variable {name}.");

    private sealed record DiscoveryFixture(string Launcher, string Name, string Path);
}
