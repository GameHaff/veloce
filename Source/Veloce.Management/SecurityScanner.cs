using Veloce.Core.Metadata;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Localization;

namespace Veloce.Management
{
    public enum SecurityModuleState
    {
        Detected,
        UninstallerLaunched,
        UninstalledVerified,
        NotPresent
    }

    public class DetectedSecurityModule
    {
        public string Name { get; set; } = string.Empty;
        public string Vendor { get; set; } = string.Empty;
        public string DetectedPath { get; set; } = string.Empty;
        public string? UninstallerPath { get; set; }
        public bool IsRunning { get; set; }
        public string Description { get; set; } = string.Empty;
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string RecommendationText { get; set; } = "선택 사항";
        public string RiskText { get; set; } = "낮음";
        public string RiskLevel { get; set; } = "Low";
        public string RecommendationCode { get; set; } = "Optional";
        public bool HasOfficialUninstaller => !string.IsNullOrEmpty(UninstallerPath) && System.IO.File.Exists(UninstallerPath);
        public SecurityModuleState State { get; set; } = SecurityModuleState.Detected;
        public string StateDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (State switch
            {
                SecurityModuleState.Detected => "발견됨",
                SecurityModuleState.UninstallerLaunched => "제거 프로그램 실행됨",
                SecurityModuleState.UninstalledVerified => "제거 완료",
                _ => "미설치"
            })
            : State.ToString();
    }

    public class SecurityScanner
    {
        private static readonly List<(string Name, string Vendor, string ProcessName, string FolderPath, string UninstallerRelPath, string Desc)> KnownModules = new()
        {
            ("AhnLab Safe Transaction", "AhnLab", "ASTx64", @"C:\Program Files\AhnLab\Safe Transaction", "UnInstall.exe", "Online banking security agent"),
            ("nProtect Netizen / Online Security", "INCA Internet", "NosApp", @"C:\Program Files\INCAInternet\nProtect", "uninst.exe", "Online anti-cheat & banking keyboard protector"),
            ("TouchEn nxKey", "RaonSecure", "TouchEn_nxKey", @"C:\Program Files (x86)\RaonSecure\TouchEn nxKey", "uninstall.exe", "Keyboard security module"),
            ("Veraport", "Wizvera", "Veraport", @"C:\Program Files\Wizvera\Veraport20", "unins000.exe", "Banking integration manager"),
            ("AnySign4PC", "Hancom WITH", "AnySign4PC", @"C:\Program Files (x86)\Hancom\AnySign4PC", "uninst.exe", "Public certification & authentication module"),
            ("NAT Service", "KGrid", "natsvc", @"C:\Program Files (x86)\NAT Service", "unins000.exe", "Background Grid / P2P distributor"),
            ("FGrid Service", "FGrid", "fgridsvc", @"C:\Program Files\FGrid", "unins000.exe", "Grid computing distribution service")
        };

        public Task<List<DetectedSecurityModule>> ScanModulesAsync()
        {
            return Task.Run(() =>
            {
                var detected = new List<DetectedSecurityModule>();
                var runningProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var proc in Process.GetProcesses())
                {
                    using (proc)
                    {
                        try { runningProcesses.Add(proc.ProcessName); }
                        catch { }
                    }
                }

                foreach (var mod in KnownModules)
                {
                    bool folderExists = Directory.Exists(mod.FolderPath);
                    bool isProcessRunning = runningProcesses.Contains(mod.ProcessName);

                    if (folderExists || isProcessRunning)
                    {
                        string uninstallerPath = Path.Combine(mod.FolderPath, mod.UninstallerRelPath);
                        var exp = ExplanationMetadataRepository.GetSecurityExplanation(mod.Name);
                        detected.Add(new DetectedSecurityModule
                        {
                            Name = mod.Name,
                            Vendor = mod.Vendor,
                            DetectedPath = mod.FolderPath,
                            UninstallerPath = File.Exists(uninstallerPath) ? uninstallerPath : null,
                            IsRunning = isProcessRunning,
                            Description = exp.RoleDescription,
                            RoleDescription = exp.RoleDescription,
                            ImpactDescription = exp.ImpactDescription,
                            RecommendationText = exp.RecommendationText,
                            RiskText = exp.RiskText,
                            RiskLevel = exp.RiskLevel,
                            RecommendationCode = exp.RecommendationCode,
                            State = SecurityModuleState.Detected
                        });
                    }
                }

                return detected;
            });
        }

        public bool LaunchOfficialUninstaller(DetectedSecurityModule module)
        {
            try
            {
                if (!TryValidateUninstallerPath(module.DetectedPath, module.UninstallerPath, out string validatedPath))
                    return false;

                Logger.Info($"Launching official vendor uninstaller for '{module.Name}': {validatedPath}", "SecurityScanner");
                using var started = Process.Start(new ProcessStartInfo
                {
                    FileName = validatedPath,
                    UseShellExecute = true
                });
                module.State = SecurityModuleState.UninstallerLaunched;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to launch uninstaller for {module.Name}: {ex.Message}", "SecurityScanner");
            }
            return false;
        }

        private static bool TryValidateUninstallerPath(string detectedRoot, string? uninstallerPath, out string validatedPath)
        {
            validatedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(detectedRoot) || string.IsNullOrWhiteSpace(uninstallerPath))
                return false;

            try
            {
                string fullExe = Path.GetFullPath(uninstallerPath);
                string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(detectedRoot)) + Path.DirectorySeparatorChar;
                if (new Uri(fullExe).IsUnc ||
                    !fullExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !fullExe.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(fullExe) ||
                    (File.GetAttributes(fullExe) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                validatedPath = fullExe;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public async Task<SecurityModuleState> VerifyUninstallationAsync(DetectedSecurityModule module)
        {
            var list = await ScanModulesAsync();
            bool stillExists = list.Any(m => m.Name.Equals(module.Name, StringComparison.OrdinalIgnoreCase));
            module.State = stillExists ? SecurityModuleState.Detected : SecurityModuleState.UninstalledVerified;
            return module.State;
        }
    }
}
