using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class EpicGamesScanner : IGameScanner
    {
        public string LauncherName => "Epic";

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    string manifestsDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        @"Epic\EpicGamesLauncher\Data\Manifests");

                    if (!Directory.Exists(manifestsDir)) return list;

                    foreach (var file in Directory.GetFiles(manifestsDir, "*.item"))
                    {
                        if (ct.IsCancellationRequested) break;
                        try
                        {
                            string json = File.ReadAllText(file);
                            using var doc = JsonDocument.Parse(json);
                            var root = doc.RootElement;

                            string name = root.TryGetProperty("DisplayName", out var nameProp) ? nameProp.GetString() ?? "" : "";
                            string installLoc = root.TryGetProperty("InstallLocation", out var locProp) ? locProp.GetString() ?? "" : "";
                            string launchExe = root.TryGetProperty("LaunchExecutable", out var exeProp) ? exeProp.GetString() ?? "" : "";

                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(installLoc) && !string.IsNullOrEmpty(launchExe))
                            {
                                string fullExe = Path.Combine(installLoc, launchExe);
                                if (File.Exists(fullExe))
                                {
                                    list.Add(new GameProfile
                                    {
                                        Name = name,
                                        ExecutablePath = fullExe,
                                        ProcessName = Path.GetFileNameWithoutExtension(fullExe),
                                        Launcher = "Epic",
                                        DiscoverySource = "AutoDiscovered",
                                        InstallationDirectory = installLoc,
                                        AutoBoost = true,
                                        AutoRestore = true,
                                        Priority = ProcessPriorityLevel.High,
                                        ProfileType = PerformanceProfileType.Gaming
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Epic Games scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
