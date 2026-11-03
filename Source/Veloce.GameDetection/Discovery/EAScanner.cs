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

        private static readonly string[] RootFolderNames =
        {
            @"Program Files\EA Games",
            @"Program Files\Electronic Arts",
            @"Program Files (x86)\EA Games",
            @"Program Files (x86)\Electronic Arts",
            "EA Games"
        };

        // EA App / Origin infrastructure folders, not games.
        private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            "EA Desktop", "EADesktop", "EA app", "Origin", "EA Core"
        };

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var roots = ScannerUtils.FixedDriveRoots()
                        .SelectMany(d => RootFolderNames.Select(r => Path.Combine(d, r)))
                        .Where(Directory.Exists)
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                    foreach (var root in roots)
                    {
                        if (ct.IsCancellationRequested) break;

                        foreach (var sub in Directory.GetDirectories(root))
                        {
                            if (ct.IsCancellationRequested) break;
                            string gameName = Path.GetFileName(sub);
                            if (IgnoredFolders.Contains(gameName)) continue;

                            var mainExe = ScannerUtils.FindLargestExe(sub);
                            if (mainExe != null)
                            {
                                list.Add(ScannerUtils.CreateProfile(gameName, mainExe, "EA", sub));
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
