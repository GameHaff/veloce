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
                        string? normalizedRoot = ExecutableCandidate.TryNormalizePath(root);
                        if (normalizedRoot == null || !Directory.Exists(normalizedRoot)) continue;

                        IEnumerable<string> subDirs;
                        try { subDirs = Directory.EnumerateDirectories(normalizedRoot); }
                        catch { continue; }

                        foreach (var sub in subDirs)
                        {
                            if (ct.IsCancellationRequested) break;
                            try
                            {
                                string? normSub = ExecutableCandidate.TryNormalizePath(sub);
                                if (normSub == null) continue;

                                string gameName = Path.GetFileName(normSub);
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
                                        Name = gameName,
                                        ExecutablePath = mainExe,
                                        ProcessName = Path.GetFileNameWithoutExtension(mainExe),
                                        Launcher = "EA",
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
                    Logger.Error($"EA scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
