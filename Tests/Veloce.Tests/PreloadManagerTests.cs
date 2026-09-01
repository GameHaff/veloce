using System;
using System.Threading;
using System.Threading.Tasks;
using Veloce.App;
using Veloce.App.Preload;
using Xunit;

namespace Veloce.Tests
{
    public class PreloadManagerTests
    {
        [Fact]
        public async Task DebloatCache_PopulatesCorrectly()
        {
            var container = await BackgroundInitializationManager.InitializeSubsystemsAsync(null, true);
            var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadDebloatAsync(container.DebloatManager, cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.DebloatCache.Status);
            Assert.NotNull(preload.DebloatCache.Data);
            Assert.True(preload.DebloatCache.IsReady);
        }

        [Fact]
        public async Task ServiceCache_PopulatesCorrectly()
        {
            var container = await BackgroundInitializationManager.InitializeSubsystemsAsync(null, true);
            var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadServicesAsync(container.ServiceManager, cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.ServiceCache.Status);
            Assert.NotNull(preload.ServiceCache.Data);
        }

        [Fact]
        public async Task StartupCache_PopulatesCorrectly()
        {
            var container = await BackgroundInitializationManager.InitializeSubsystemsAsync(null, true);
            var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadStartupAsync(container.StartupManager, cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.StartupCache.Status);
            Assert.NotNull(preload.StartupCache.Data);
        }

        [Fact]
        public async Task SecurityCache_PopulatesCorrectly()
        {
            var container = await BackgroundInitializationManager.InitializeSubsystemsAsync(null, true);
            var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadSecurityAsync(container.SecurityScanner, cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.SecurityCache.Status);
            Assert.NotNull(preload.SecurityCache.Data);
        }

        [Fact]
        public void FailedModule_DoesNotThrowUncaughtException()
        {
            var preload = new BackgroundPreloadManager();
            var task = preload.PreloadDebloatAsync(null, CancellationToken.None);
            Assert.True(task.IsCompletedSuccessfully);
        }

        [Fact]
        public void Shutdown_CancelsPreloadCleanly()
        {
            var preload = new BackgroundPreloadManager();
            preload.Cancel();
            preload.Dispose();
        }
    }
}
