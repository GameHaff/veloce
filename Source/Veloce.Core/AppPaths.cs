using System;
using System.IO;
using System.Threading;

namespace Veloce.Core
{
    /// <summary>
    /// Single source of truth for where Veloce keeps its per-user data
    /// (config, game profiles, snapshots, logs, disabled startup entries).
    /// Defaults to <c>%LOCALAPPDATA%\Veloce</c>.
    /// </summary>
    public static class AppPaths
    {
        private static string? _dataRoot;
        private static int _rootRead;

        public static string DataRoot
        {
            get
            {
                Interlocked.Exchange(ref _rootRead, 1);
                return _dataRoot ??= Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce");
            }
        }

        public static string LogsDirectory => Path.Combine(DataRoot, "Logs");
        public static string SnapshotsDirectory => Path.Combine(DataRoot, "Snapshots");
        public static string ConfigFile => Path.Combine(DataRoot, "config.json");
        public static string DisabledStartupDirectory => Path.Combine(DataRoot, "DisabledStartup");

        /// <summary>
        /// Redirects all Veloce data to <paramref name="root"/>. Test-only: lets the test run use an
        /// isolated folder instead of the real user's config, game profiles and snapshots.
        /// Must be called before anything reads a data path, because several components cache them
        /// in static fields.
        /// </summary>
        internal static void OverrideDataRootForTesting(string root)
        {
            if (Volatile.Read(ref _rootRead) != 0)
                throw new InvalidOperationException("AppPaths.DataRoot was already read; override it before any Veloce component is used.");
            _dataRoot = root;
        }
    }
}
