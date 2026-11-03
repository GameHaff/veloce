using System;
using System.IO;
using Veloce.Core;
using Xunit;

namespace Veloce.Tests
{
    public class TestDataIsolationTests
    {
        [Fact]
        public void AppData_IsRedirectedAwayFromRealUserProfile()
        {
            string real = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce");

            Assert.Equal(TestDataIsolation.DataRoot, AppPaths.DataRoot);
            Assert.NotEqual(Path.GetFullPath(real), Path.GetFullPath(AppPaths.DataRoot), StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith(AppPaths.DataRoot, AppPaths.ConfigFile);
            Assert.StartsWith(AppPaths.DataRoot, AppPaths.SnapshotsDirectory);
            Assert.StartsWith(AppPaths.DataRoot, AppPaths.LogsDirectory);
            Assert.StartsWith(AppPaths.DataRoot, AppPaths.DisabledStartupDirectory);
        }
    }
}
