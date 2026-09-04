using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Cleaner.Modules;
using Xunit;

namespace Veloce.Tests
{
    public class CleanerSafetyTests : IsolatedTest
    {
        [Fact]
        public async Task TempCleaner_ScansWithoutExceptions()
        {
            var cleaner = new TempCleaner(StorageRoot);
            var result = await cleaner.ScanAsync();

            Assert.NotNull(result);
            Assert.Equal("User Temp Files", result.CategoryName);
            Assert.True(result.BytesTotal >= 0);
            Assert.True(result.FileCount >= 0);
        }

        [Fact]
        public async Task CleanerEngine_AggregatesAllModules()
        {
            var engine = new CleanerEngine(new ICleanerModule[]
            {
                new FakeCleanerModule("User Temp Files"), new FakeCleanerModule("Windows Temp"),
                new FakeCleanerModule("Shader Cache"), new FakeCleanerModule("Recycle Bin")
            });
            Assert.Equal(4, engine.Modules.Count);

            var scanResults = await engine.ScanAllAsync();
            Assert.Equal(4, scanResults.Count);
        }
    }
}
