using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class RiotGamesScanner : IGameScanner
    {
        public string LauncherName => "Riot";

        // Relative path of the real game process inside each product's install folder.
        private static readonly (string Product, string Name, string RelativeExe)[] Products =
        {
            ("valorant", "VALORANT", @"ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe"),
            ("league_of_legends", "League of Legends / TFT", @"Game\League of Legends.exe")
        };

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    foreach (var (product, name, relativeExe) in Products)
                    {
                        if (ct.IsCancellationRequested) break;

                        foreach (var installDir in GetCandidateInstallDirs(product))
                        {
                            string exe = Path.Combine(installDir, relativeExe);
                            if (File.Exists(exe))
                            {
                                list.Add(ScannerUtils.CreateProfile(name, exe, "Riot", installDir));
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Riot scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }

        /// <summary>
        /// Install folders come from the Riot Client product metadata when available, with the default
        /// "&lt;drive&gt;:\Riot Games\..." locations as fallback.
        /// </summary>
        private static IEnumerable<string> GetCandidateInstallDirs(string product)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string settings = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games", "Metadata", $"{product}.live", $"{product}.live.product_settings.yaml");

            string? fromMetadata = null;
            try
            {
                if (File.Exists(settings))
                {
                    fromMetadata = ParseInstallPath(File.ReadAllText(settings));
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(fromMetadata) && seen.Add(fromMetadata))
            {
                yield return fromMetadata;
            }

            string folder = product == "valorant" ? @"VALORANT\live" : "League of Legends";
            foreach (var root in ScannerUtils.FixedDriveRoots())
            {
                string candidate = Path.Combine(root, "Riot Games", folder);
                if (seen.Add(candidate)) yield return candidate;
            }
        }

        /// <summary>Extracts <c>product_install_full_path</c> from a Riot product_settings.yaml file.</summary>
        public static string? ParseInstallPath(string yaml)
        {
            var m = Regex.Match(yaml, @"product_install_full_path:\s*""?([^""\r\n]+)""?");
            if (!m.Success) return null;
            string path = m.Groups[1].Value.Trim().Replace('/', Path.DirectorySeparatorChar);
            return path.Length > 0 ? path : null;
        }
    }
}
