using System;
using System.IO;

namespace Veloce.Core.Storage
{
    /// <summary>
    /// Resolves Veloce's per-user local data directories.
    /// Supports VELOCE_DATA_DIR for isolated test execution without touching host %LOCALAPPDATA%\Veloce.
    /// Elevated broker boundaries must never consult VELOCE_DATA_DIR and instead resolve ProfileList\&lt;SID&gt;.
    /// </summary>
    public static class VeloceDataPaths
    {
        public const string DataDirectoryEnvironmentVariable = "VELOCE_DATA_DIR";

        public static string GetBaseDirectory()
        {
            string? overrideDir = Environment.GetEnvironmentVariable(DataDirectoryEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return Path.GetFullPath(overrideDir);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                localAppData = Path.GetTempPath();
            return Path.Combine(localAppData, "Veloce");
        }

        public static string SnapshotsDirectory => Path.Combine(GetBaseDirectory(), "Snapshots");
        public static string QuarantineDirectory => Path.Combine(SnapshotsDirectory, "Quarantine");
        public static string ManagementBackupsDirectory => Path.Combine(GetBaseDirectory(), "ManagementBackups");
        public static string TaskBackupsDirectory => Path.Combine(GetBaseDirectory(), "TaskBackups");
        public static string PowerBrokerDirectory => Path.Combine(GetBaseDirectory(), "PowerBroker");
        public static string LogsDirectory => Path.Combine(GetBaseDirectory(), "Logs");
        public static string PerformanceDirectory => Path.Combine(GetBaseDirectory(), "Performance");
        public static string ToolsDirectory => Path.Combine(GetBaseDirectory(), "Tools");
        public static string ConfigPath => Path.Combine(GetBaseDirectory(), "config.json");
        public static string GamesPath => Path.Combine(GetBaseDirectory(), "games.json");

        public static string GetManagementBackupPath(string fileName) =>
            Path.Combine(ManagementBackupsDirectory, fileName);
    }
}
