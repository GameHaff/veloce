using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class BlizzardScanner : IGameScanner
    {
        public string LauncherName => "Blizzard";

        // Paths are relative to a "Program Files (x86)" (default) or drive root (custom installs).
        private static readonly (string Name, string RelativeExe)[] KnownGames =
        {
            ("Overwatch 2", @"Overwatch\_retail_\Overwatch.exe"),
            ("Diablo IV", @"Diablo IV\Diablo IV.exe"),
            ("World of Warcraft", @"World of Warcraft\_retail_\Wow.exe"),
            ("StarCraft II", @"StarCraft II\Support64\SC2_x64.exe"),
            ("Hearthstone", @"Hearthstone\Hearthstone.exe"),
            ("Call of Duty", @"Call of Duty\_retail_\cod.exe")
        };

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var roots = new List<string>();
                    foreach (var drive in ScannerUtils.FixedDriveRoots())
                    {
                        roots.Add(Path.Combine(drive, "Program Files (x86)"));
                        roots.Add(Path.Combine(drive, "Program Files"));
                        roots.Add(drive);
                    }

                    foreach (var (name, relativeExe) in KnownGames)
                    {
                        if (ct.IsCancellationRequested) break;
                        foreach (var root in roots)
                        {
                            string exe = Path.Combine(root, relativeExe);
                            if (File.Exists(exe))
                            {
                                string installDir = Path.Combine(root, relativeExe.Split('\\')[0]);
                                list.Add(ScannerUtils.CreateProfile(name, exe, "Blizzard", installDir));
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Blizzard scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
