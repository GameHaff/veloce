using System;
using System.Threading;
using System.Threading.Tasks;
using Veloce.App;
using Veloce.App.Preload;
using Xunit;

namespace Veloce.Tests
{
    public class PreloadManagerTests : IsolatedTest
    {
        [Fact]
        public async Task DebloatCache_PopulatesCorrectly()
        {
            using var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadDebloatAsync(TestInventory.Debloat(), cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.DebloatCache.Status);
            Assert.NotNull(preload.DebloatCache.Data);
            Assert.Equal(3, preload.DebloatCache.Data.Count);
            Assert.True(preload.DebloatCache.IsReady);
        }

        [Fact]
        public async Task ServiceCache_PopulatesCorrectly()
        {
            using var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadServicesAsync(TestInventory.Services(), cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.ServiceCache.Status);
            Assert.NotNull(preload.ServiceCache.Data);
            Assert.Equal("RpcSs", Assert.Single(preload.ServiceCache.Data).ServiceName);
        }

        [Fact]
        public async Task StartupCache_PopulatesCorrectly()
        {
            using var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadStartupAsync(new FakeStartupManager(System.IO.Path.Combine(StorageRoot, "Startup")), cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.StartupCache.Status);
            Assert.NotNull(preload.StartupCache.Data);
            Assert.Equal("Fixture startup", Assert.Single(preload.StartupCache.Data).Name);
        }

        [Fact]
        public async Task SecurityCache_PopulatesCorrectly()
        {
            using var preload = new BackgroundPreloadManager();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await preload.PreloadSecurityAsync(new FakeSecurityScanner(), cts.Token);

            Assert.Equal(PreloadStatus.Ready, preload.SecurityCache.Status);
            Assert.NotNull(preload.SecurityCache.Data);
            Assert.Equal("Fixture module", Assert.Single(preload.SecurityCache.Data).Name);
        }

        [Fact]
        public void FailedModule_DoesNotThrowUncaughtException()
        {
            using var preload = new BackgroundPreloadManager();
            var task = preload.PreloadDebloatAsync(null, CancellationToken.None);
            Assert.True(task.IsCompletedSuccessfully);
        }

        [Fact]
        public void Shutdown_CancelsPreloadCleanly()
        {
            using var preload = new BackgroundPreloadManager();
            preload.Cancel();
            preload.Dispose();
        }
    }
}
