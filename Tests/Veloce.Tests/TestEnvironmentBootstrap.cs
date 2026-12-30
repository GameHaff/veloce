using System;
using System.IO;
using System.Runtime.CompilerServices;
using Veloce.Core.Configuration;
using Veloce.Core.Logging;
using Veloce.Core.Storage;

namespace Veloce.Tests
{
    /// <summary>
    /// Isolates VELOCE_DATA_DIR and Logger output for the entire test process
    /// before any static Logger or storage type initializes.
    /// </summary>
    internal static class TestEnvironmentBootstrap
    {
        private static bool _ownsSessionDirectory;

        internal static string? SessionDataDirectory { get; private set; }

        [ModuleInitializer]
        internal static void Initialize()
        {
            string? existing = Environment.GetEnvironmentVariable(VeloceDataPaths.DataDirectoryEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                SessionDataDirectory = Path.GetFullPath(existing);
                ConfigurationManager.ReloadFromCurrentPath();
                return;
            }

            string sessionDir = Path.Combine(
                Path.GetTempPath(),
                $"veloce-test-session-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(sessionDir);
            SessionDataDirectory = sessionDir;
            _ownsSessionDirectory = true;

            Environment.SetEnvironmentVariable(VeloceDataPaths.DataDirectoryEnvironmentVariable, sessionDir);
            ConfigurationManager.ReloadFromCurrentPath();
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        private static void OnProcessExit(object? sender, EventArgs e)
        {
            if (!_ownsSessionDirectory || string.IsNullOrWhiteSpace(SessionDataDirectory))
                return;

            try { Logger.Flush(TimeSpan.FromSeconds(1)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }

            try
            {
                if (Directory.Exists(SessionDataDirectory))
                    Directory.Delete(SessionDataDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore transient file locks during test host shutdown.
            }
        }
    }
}
