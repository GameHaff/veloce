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
                        string? normExe = ExecutableCandidate.TryNormalizePath(exe);
                        if (normExe != null && File.Exists(normExe))
                        {
                            list.Add(new GameProfile
                            {
                                Name = name,
                                ExecutablePath = normExe,
                                ProcessName = Path.GetFileNameWithoutExtension(normExe),
                                Launcher = "Nexon",
                                DiscoverySource = "AutoDiscovered",
                                InstallationDirectory = Path.GetDirectoryName(normExe) ?? "",
                                AutoRestore = true,
                                ProfileType = PerformanceProfileType.Gaming
                            });
                        }
                    }

                    string? nexonRoot = ExecutableCandidate.TryNormalizePath(@"C:\Nexon");
                    if (nexonRoot != null && Directory.Exists(nexonRoot))
                    {
                        IEnumerable<string> subDirs;
                        try { subDirs = Directory.EnumerateDirectories(nexonRoot); }
                        catch { subDirs = Array.Empty<string>(); }

                        foreach (var sub in subDirs)
                        {
                            if (ct.IsCancellationRequested) break;
                            try
                            {
                                string? normSub = ExecutableCandidate.TryNormalizePath(sub);
                                if (normSub == null) continue;

                                string folderName = Path.GetFileName(normSub);
                                if (list.Any(g => g.InstallationDirectory.Equals(normSub, StringComparison.OrdinalIgnoreCase))) continue;

                                var mainExe = Directory.GetFiles(normSub, "*.exe", SearchOption.TopDirectoryOnly)
                                    .Select(ExecutableCandidate.TryNormalizePath)
                                    .Where(e => e != null && !ExecutableCandidate.IsAuxiliary(e) &&
                                                ExecutableCandidate.TryResolveContainedPath(normSub, Path.GetFileName(e), requireExe: true) != null)
                                    .Select(e => e!)
                                    .OrderByDescending(ExecutableCandidate.SafeFileLength)
                                    .FirstOrDefault();
                                if (mainExe != null)
                                {
                                    list.Add(new GameProfile
                                    {
                                        Name = folderName,
                                        ExecutablePath = mainExe,
                                        ProcessName = Path.GetFileNameWithoutExtension(mainExe),
                                        Launcher = "Nexon",
                                        DiscoverySource = "AutoDiscovered",
                                        InstallationDirectory = normSub,
                                        AutoRestore = true,
                                        ProfileType = PerformanceProfileType.Gaming
                                    });
                                }
                            }
                            catch { }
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
