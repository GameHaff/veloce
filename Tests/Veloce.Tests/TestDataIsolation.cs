using System;
using System.IO;
using System.Runtime.CompilerServices;
using Veloce.Core;

namespace Veloce.Tests
{
    /// <summary>
    /// Points all Veloce data (config.json, games.json, Snapshots, Logs, DisabledStartup) at a
    /// throw-away folder for this test run, so tests never read or modify the real user's
    /// <c>%LOCALAPPDATA%\Veloce</c>. Earlier runs left test game profiles and unrestored
    /// snapshots there, which the real app then acted on.
    /// </summary>
    internal static class TestDataIsolation
    {
        public static string DataRoot { get; } = Path.Combine(
            Path.GetTempPath(), "VeloceTests", $"{DateTime.Now:yyyyMMdd_HHmmss}_{Environment.ProcessId}");

        // Runs when the test assembly loads, before any test touches a Veloce component.
        [ModuleInitializer]
        internal static void Initialize()
        {
            Directory.CreateDirectory(DataRoot);
            AppPaths.OverrideDataRootForTesting(DataRoot);

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                // Best effort: the logger may still hold today's log file open.
                try { Directory.Delete(DataRoot, recursive: true); } catch { }
            };
        }
    }
}
