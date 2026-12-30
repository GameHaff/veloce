using System;
using System.IO;
using Veloce.Core.Configuration;
using Veloce.Core.Storage;

namespace Veloce.Tests
{
    internal sealed class TestDataIsolation : IDisposable
    {
        private readonly string? _previousDataDir;
        public string RootDirectory { get; }

        public TestDataIsolation(string? prefix = null)
        {
            Veloce.Core.Logging.Logger.Flush(TimeSpan.FromSeconds(2));
            _previousDataDir = Environment.GetEnvironmentVariable(VeloceDataPaths.DataDirectoryEnvironmentVariable);
            RootDirectory = Path.Combine(
                Path.GetTempPath(),
                $"{prefix ?? "veloce-test-data"}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(RootDirectory);
            Environment.SetEnvironmentVariable(VeloceDataPaths.DataDirectoryEnvironmentVariable, RootDirectory);
            ConfigurationManager.ReloadFromCurrentPath();
        }

        public string SnapshotsDirectory => Path.Combine(RootDirectory, "Snapshots");
        public string ManagementBackupsDirectory => Path.Combine(RootDirectory, "ManagementBackups");
        public string TaskBackupsDirectory => Path.Combine(RootDirectory, "TaskBackups");
        public string PowerBrokerDirectory => Path.Combine(RootDirectory, "PowerBroker");

        public void Dispose()
        {
            Veloce.Core.Logging.Logger.Flush(TimeSpan.FromSeconds(2));
            Environment.SetEnvironmentVariable(VeloceDataPaths.DataDirectoryEnvironmentVariable, _previousDataDir);
            ConfigurationManager.ReloadFromCurrentPath();
            try
            {
                if (Directory.Exists(RootDirectory))
                    Directory.Delete(RootDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore transient file locks on teardown.
            }
        }
    }
}
