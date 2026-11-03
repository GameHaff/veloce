using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class NexonScanner : IGameScanner
    {
        public string LauncherName => "Nexon";

        // Relative to "<drive>:\Nexon".
        private static readonly (string Name, string RelativeExe)[] KnownGames =
        {
            ("MapleStory", @"Maple\MapleStory.exe"),
            ("MapleStory", @"MapleStory\MapleStory.exe"),
            ("Sudden Attack", @"SuddenAttack\SuddenAttack.exe"),
            ("Dungeon & Fighter", @"DNF\DNF.exe"),
            ("Mabinogi", @"Mabinogi\Client.exe"),
            ("KartRider: Drift", @"KartDrift\KartDrift.exe"),
            ("The First Descendant", @"M1\M1.exe")
        };

        // Nexon launcher infrastructure folders, not games.
        private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Library", "Nexon Launcher", "NexonPlug", "Common"
        };

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    foreach (var drive in ScannerUtils.FixedDriveRoots())
                    {
                        if (ct.IsCancellationRequested) break;
                        string nexonRoot = Path.Combine(drive, "Nexon");
                        if (!Directory.Exists(nexonRoot)) continue;

                        foreach (var (name, relativeExe) in KnownGames)
                        {
                            string exe = Path.Combine(nexonRoot, relativeExe);
                            if (File.Exists(exe))
                            {
                                list.Add(ScannerUtils.CreateProfile(name, exe, "Nexon"));
                            }
                        }

                        // Generic fallback for other titles installed under the Nexon folder.
                        foreach (var sub in Directory.GetDirectories(nexonRoot))
                        {
                            if (ct.IsCancellationRequested) break;
                            if (IgnoredFolders.Contains(Path.GetFileName(sub))) continue;
                            if (list.Any(g => g.InstallationDirectory.Equals(sub, StringComparison.OrdinalIgnoreCase))) continue;

                            var mainExe = ScannerUtils.FindLargestExe(sub);
                            if (mainExe != null)
                            {
                                list.Add(ScannerUtils.CreateProfile(Path.GetFileName(sub), mainExe, "Nexon", sub));
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Nexon scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
