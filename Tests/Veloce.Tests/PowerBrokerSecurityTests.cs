using System;
using System.IO;
using Veloce.Core.PowerBroker;
using Xunit;

namespace Veloce.Tests
{
    public class PowerBrokerSecurityTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("relative\\broker.json")]
        [InlineData("broker.json")]
        [InlineData("C:\\Temp\\bad\0file.json")]
        [InlineData(@"\\server\share\request.json")]
        [InlineData("//server/share/request.json")]
        public void IsSafeLocalFilePath_RejectsUnsafeInputs(string? candidate)
        {
            Assert.False(PowerBrokerProtocol.IsSafeLocalFilePath(candidate));
        }

        [Fact]
        public void IsSafeLocalFilePath_AcceptsLocalRootedPath()
        {
            string localPath = Path.Combine(Path.GetTempPath(), $"veloce-broker-{Guid.NewGuid():N}.json");
            Assert.True(PowerBrokerProtocol.IsSafeLocalFilePath(localPath));
        }

        [Fact]
        public void ProtocolSizeBounds_MatchDocumentedLimits()
        {
            Assert.Equal(64 * 1024, PowerBrokerProtocol.MaxRequestFileBytes);
            Assert.Equal(2 * 1024 * 1024, PowerBrokerProtocol.MaxSnapshotFileBytes);
        }

        [Fact]
        public void WriteFileAtomic_WritesOverwritesAndLeavesNoTempFiles()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"veloce-atomic-{Guid.NewGuid():N}");
            string targetFile = Path.Combine(tempDir, "result.json");
            try
            {
                PowerBrokerProtocol.WriteFileAtomic(targetFile, "{\"step\":1}");
                Assert.True(File.Exists(targetFile));
                Assert.Equal("{\"step\":1}", File.ReadAllText(targetFile));

                PowerBrokerProtocol.WriteFileAtomic(targetFile, "{\"step\":2}");
                Assert.Equal("{\"step\":2}", File.ReadAllText(targetFile));
                Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void WriteFileAtomic_RejectsUncPath()
        {
            Assert.Throws<InvalidOperationException>(() =>
                PowerBrokerProtocol.WriteFileAtomic(@"\\server\share\result.json", "{}"));
        }
    }
}
