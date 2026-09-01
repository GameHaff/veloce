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

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var knownGames = new[]
                    {
                        (Name: "Overwatch 2", Exe: @"C:\Program Files (x86)\Overwatch\_retail_\Overwatch.exe"),
                        (Name: "Diablo IV", Exe: @"C:\Program Files (x86)\Diablo IV\Diablo IV.exe"),
                        (Name: "World of Warcraft", Exe: @"C:\Program Files (x86)\World of Warcraft\_retail_\Wow.exe"),
                        (Name: "StarCraft II", Exe: @"C:\Program Files (x86)\StarCraft II\Support64\SC2_x64.exe"),
                        (Name: "Hearthstone", Exe: @"C:\Program Files (x86)\Hearthstone\Hearthstone.exe")
                    };

                    foreach (var (name, exe) in knownGames)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (File.Exists(exe))
                        {
                            list.Add(new GameProfile
                            {
                                Name = name,
                                ExecutablePath = exe,
                                ProcessName = Path.GetFileNameWithoutExtension(exe),
                                Launcher = "Blizzard",
                                DiscoverySource = "AutoDiscovered",
                                InstallationDirectory = Path.GetDirectoryName(exe) ?? "",
                                AutoBoost = true,
                                AutoRestore = true,
                                Priority = ProcessPriorityLevel.High,
                                ProfileType = PerformanceProfileType.Gaming
                            });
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
