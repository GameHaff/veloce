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
    public class EAScanner : IGameScanner
    {
        public string LauncherName => "EA";

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var eaRoots = new[] { @"C:\Program Files\EA Games", @"C:\Program Files (x86)\Electronic Arts" };
                    foreach (var root in eaRoots)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!Directory.Exists(root)) continue;

                        foreach (var sub in Directory.GetDirectories(root))
                        {
                            if (ct.IsCancellationRequested) break;
                            string gameName = Path.GetFileName(sub);
                            var exes = Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly)
                                .Where(e => !Path.GetFileName(e).ToLowerInvariant().Contains("unins"))
                                .OrderByDescending(e => new FileInfo(e).Length)
                                .ToList();

                            if (exes.Count > 0)
                            {
                                var mainExe = exes[0];
                                list.Add(new GameProfile
                                {
                                    Name = gameName,
                                    ExecutablePath = mainExe,
                                    ProcessName = Path.GetFileNameWithoutExtension(mainExe),
                                    Launcher = "EA",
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
                    Logger.Error($"EA scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
