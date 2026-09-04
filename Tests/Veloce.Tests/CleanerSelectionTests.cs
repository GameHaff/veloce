using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Xunit;

namespace Veloce.Tests
{
    public class CleanerSelectionTests : IsolatedTest
    {
        [Fact]
        public void SelectSingleItem_CalculatesCorrectSize()
        {
            var item1 = new CleanerCategoryResult { CategoryName = "Temp", BytesTotal = 1000, IsSelected = true };
            var item2 = new CleanerCategoryResult { CategoryName = "WindowsTemp", BytesTotal = 2000, IsSelected = false };

            var list = new List<CleanerCategoryResult> { item1, item2 };
            long selectedBytes = list.Where(i => i.IsSelected).Sum(i => i.BytesTotal);

            Assert.Equal(1000, selectedBytes);
        }

        [Fact]
        public void SelectAll_And_DeselectAll()
        {
            var list = new List<CleanerCategoryResult>
            {
                new() { CategoryName = "Temp", BytesTotal = 1000, IsSelected = false },
                new() { CategoryName = "WindowsTemp", BytesTotal = 2000, IsSelected = false },
                new() { CategoryName = "ShaderCache", BytesTotal = 3000, IsSelected = false }
            };

            // Select all
            foreach (var item in list) item.IsSelected = true;
            Assert.Equal(6000, list.Where(i => i.IsSelected).Sum(i => i.BytesTotal));

            // Deselect all
            foreach (var item in list) item.IsSelected = false;
            Assert.Equal(0, list.Where(i => i.IsSelected).Sum(i => i.BytesTotal));
        }

        [Fact]
        public async Task CleanOnlySelectedModules_LeavesUnselectedUntouched()
        {
            var shader = new FakeCleanerModule("Shader Cache");
            var temp = new FakeCleanerModule("User Temp Files");
            var engine = new CleanerEngine(new ICleanerModule[] { shader, temp });
            // Clean only Shader Cache
            var summary = await engine.CleanSelectedAsync(new[] { "Shader Cache" });
            Assert.NotNull(summary);
            Assert.Equal(1, shader.CleanCalls);
            Assert.Equal(0, temp.CleanCalls);
            Assert.Equal(2, summary.DeletedFiles);
            Assert.Equal(20, summary.DeletedBytes);
        }
    }
}
