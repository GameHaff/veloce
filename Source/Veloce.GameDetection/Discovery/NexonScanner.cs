using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class NexonScanner : IGameScanner
    {
        public string LauncherName => "Nexon";

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var candidatePaths = new[]
                    {
                        (Name: "MapleStory", Exe: @"C:\Nexon\Maple\MapleStory.exe"),
                        (Name: "MapleStory", Exe: @"C:\Nexon\MapleStory\MapleStory.exe"),
                        (Name: "Sudden Attack", Exe: @"C:\Nexon\SuddenAttack\SuddenAttack.exe"),
                        (Name: "Dungeon & Fighter", Exe: @"C:\Nexon\DNF\DNF.exe"),
                        (Name: "Mabinogi", Exe: @"C:\Nexon\Mabinogi\Client.exe"),
                        (Name: "KartRider: Drift", Exe: @"C:\Nexon\KartDrift\KartDrift.exe"),
                        (Name: "The First Descendant", Exe: @"C:\Nexon\M1\M1.exe")
                    };

                    foreach (var (name, exe) in candidatePaths)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (File.Exists(exe))
                        {
                            list.Add(new GameProfile
                            {
                                Name = name,
                                ExecutablePath = exe,
                                ProcessName = Path.GetFileNameWithoutExtension(exe),
                                Launcher = "Nexon",
                                DiscoverySource = "AutoDiscovered",
                                InstallationDirectory = Path.GetDirectoryName(exe) ?? "",
                                AutoBoost = true,
                                AutoRestore = true,
                                Priority = ProcessPriorityLevel.High,
                                ProfileType = PerformanceProfileType.Gaming
                            });
                        }
                    }

                    if (Directory.Exists(@"C:\Nexon"))
                    {
                        foreach (var sub in Directory.GetDirectories(@"C:\Nexon"))
                        {
                            if (ct.IsCancellationRequested) break;
                            string folderName = Path.GetFileName(sub);
                            if (list.Any(g => g.InstallationDirectory.Equals(sub, StringComparison.OrdinalIgnoreCase))) continue;

                            var exes = Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly);
                            var mainExe = exes.Where(e => !ExecutableCandidate.IsAuxiliary(e)).OrderByDescending(e => new FileInfo(e).Length).FirstOrDefault();
                            if (mainExe != null)
                            {
                                list.Add(new GameProfile
                                {
                                    Name = folderName,
                                    ExecutablePath = mainExe,
                                    ProcessName = Path.GetFileNameWithoutExtension(mainExe),
                                    Launcher = "Nexon",
                                    DiscoverySource = "AutoDiscovered",
                                    InstallationDirectory = sub,
                                    AutoBoost = true,
                                    AutoRestore = true,
                                    Priority = ProcessPriorityLevel.High,
                                    ProfileType = PerformanceProfileType.Gaming
                                });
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
