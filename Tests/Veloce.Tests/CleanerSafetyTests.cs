using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Cleaner.Modules;
using Xunit;

namespace Veloce.Tests
{
    public class CleanerSafetyTests
    {
        [Fact]
        public async Task TempCleaner_ScansWithoutExceptions()
        {
            var cleaner = new TempCleaner();
            var result = await cleaner.ScanAsync();

            Assert.NotNull(result);
            Assert.Equal("User Temp Files", result.CategoryName);
            Assert.True(result.BytesTotal >= 0);
            Assert.True(result.FileCount >= 0);
        }

        [Fact]
        public async Task CleanerEngine_AggregatesAllModules()
        {
            var engine = new CleanerEngine();
            Assert.Equal(6, engine.Modules.Count);

            var scanResults = await engine.ScanAllAsync();
            Assert.Equal(6, scanResults.Count);
        }
    }
}
