using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;

namespace Veloce.Management
{
    public enum SecurityModuleState
    {
        Detected,
        UninstallerLaunched,
        UninstalledVerified,
        NotPresent
    }

    public sealed record UninstallRegistryEntry(
        string DisplayName,
        string Publisher,
        string InstallLocation,
        string UninstallString);

    public class DetectedSecurityModule
    {
        public string Name { get; set; } = string.Empty;
        public string Vendor { get; set; } = string.Empty;
        public string DetectedPath { get; set; } = string.Empty;
        public string? UninstallerPath { get; set; }
        public string DetectionSource { get; set; } = "Filesystem";
        public bool IsRunning { get; set; }
        public string Description { get; set; } = string.Empty;
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string RecommendationText { get; set; } = "선택 사항";
        public string RiskText { get; set; } = "낮음";
        public string RiskLevel { get; set; } = "Low";
        public string RecommendationCode { get; set; } = "Optional";
        public bool HasOfficialUninstaller => !string.IsNullOrEmpty(UninstallerPath) && File.Exists(UninstallerPath);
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
        private readonly Func<IReadOnlyList<UninstallRegistryEntry>> _uninstallReader;
        private readonly Func<IReadOnlySet<string>> _runningProcessReader;

        public SecurityScanner()
            : this(ReadWindowsUninstallEntries, ReadRunningProcessNames)
        {
        }

        internal SecurityScanner(
            Func<IReadOnlyList<UninstallRegistryEntry>> uninstallReader,
            Func<IReadOnlySet<string>> runningProcessReader)
        {
            _uninstallReader = uninstallReader;
            _runningProcessReader = runningProcessReader;
        }

        public Task<List<DetectedSecurityModule>> ScanModulesAsync()
        {
            return Task.Run(() =>
            {
                var detected = new List<DetectedSecurityModule>();
                var runningProcesses = _runningProcessReader();
                var uninstallEntries = _uninstallReader();

                foreach (var mod in CatalogRepository.SecurityCatalog)
                {
                    var regMatch = uninstallEntries.FirstOrDefault(entry => MatchesRegistryEntry(mod, entry));
                    string? existingFolder = mod.DefaultFolderPaths.FirstOrDefault(Directory.Exists);
                    if (existingFolder == null && regMatch != null && !string.IsNullOrWhiteSpace(regMatch.InstallLocation) &&
                        Directory.Exists(regMatch.InstallLocation))
                    {
                        existingFolder = regMatch.InstallLocation;
                    }

                    bool isProcessRunning = mod.ProcessNames.Any(runningProcesses.Contains);
                    if (existingFolder == null && !isProcessRunning && regMatch == null)
                        continue;

                    string detectedRoot = existingFolder ?? string.Empty;
                    string? uninstallerPath = null;

                    if (regMatch != null &&
                        TryExtractSafeUninstallerExe(regMatch.UninstallString, existingFolder, out string regUninstaller, out string derivedRoot))
                    {
                        uninstallerPath = regUninstaller;
                        if (string.IsNullOrEmpty(detectedRoot))
                            detectedRoot = derivedRoot;
                    }

                    if (uninstallerPath == null && !string.IsNullOrEmpty(detectedRoot))
                    {
                        foreach (var fileName in mod.UninstallerFileNames)
                        {
                            string candidate = Path.Combine(detectedRoot, fileName);
                            if (TryValidateUninstallerPath(detectedRoot, candidate, out string validCandidate))
                            {
                                uninstallerPath = validCandidate;
                                break;
                            }
                        }
                    }

                    var exp = ExplanationMetadataRepository.GetSecurityExplanation(mod.Id);
                    detected.Add(new DetectedSecurityModule
                    {
                        Name = mod.Id,
                        Vendor = mod.Vendor,
                        DetectedPath = detectedRoot,
                        UninstallerPath = uninstallerPath,
                        DetectionSource = regMatch != null ? "Uninstall Registry" : (existingFolder != null ? "Filesystem" : "Running Process"),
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

        public async Task<SecurityModuleState> VerifyUninstallationAsync(DetectedSecurityModule module)
        {
            var list = await ScanModulesAsync().ConfigureAwait(false);
            bool stillExists = list.Any(m => m.Name.Equals(module.Name, StringComparison.OrdinalIgnoreCase));
            module.State = stillExists ? SecurityModuleState.Detected : SecurityModuleState.UninstalledVerified;
            return module.State;
        }

        internal static bool MatchesRegistryEntry(SecurityCatalogEntry entry, UninstallRegistryEntry reg)
        {
            if (string.IsNullOrWhiteSpace(reg.DisplayName)) return false;

            bool nameMatch = entry.DisplayNamePatterns.Any(p =>
                reg.DisplayName.Contains(p, StringComparison.OrdinalIgnoreCase));
            if (!nameMatch) return false;

            if (entry.PublisherPatterns.Count == 0 || string.IsNullOrWhiteSpace(reg.Publisher))
                return true;

            return entry.PublisherPatterns.Any(pub =>
                reg.Publisher.Contains(pub, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool TryExtractSafeUninstallerExe(
            string? rawUninstallString,
            string? expectedInstallLocation,
            out string validatedExePath,
            out string rootDirectory)
        {
            validatedExePath = string.Empty;
            rootDirectory = string.Empty;
            if (string.IsNullOrWhiteSpace(rawUninstallString)) return false;

            string trimmed = rawUninstallString.Trim();
            string candidate;
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
            {
                int closing = trimmed.IndexOf('"', 1);
                if (closing <= 1) return false;
                candidate = trimmed[1..closing];
            }
            else
            {
                int exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIndex < 0) return false;
                candidate = trimmed[..(exeIndex + 4)];
            }

            string fileName = Path.GetFileName(candidate);
            if (string.IsNullOrWhiteSpace(fileName) ||
                fileName.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("mshta.exe", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                string fullCandidate = Path.GetFullPath(candidate);
                string root = !string.IsNullOrWhiteSpace(expectedInstallLocation)
                    ? expectedInstallLocation
                    : (Path.GetDirectoryName(fullCandidate) ?? string.Empty);

                if (!TryValidateUninstallerPath(root, fullCandidate, out string valid))
                    return false;

                validatedExePath = valid;
                rootDirectory = Path.GetFullPath(root);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryValidateUninstallerPath(string detectedRoot, string? uninstallerPath, out string validatedPath)
        {
            validatedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(detectedRoot) || string.IsNullOrWhiteSpace(uninstallerPath))
                return false;

            try
            {
                if (uninstallerPath.IndexOf('\0') >= 0 ||
                    uninstallerPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                    uninstallerPath.StartsWith("//", StringComparison.Ordinal))
                    return false;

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

        private static IReadOnlySet<string> ReadRunningProcessNames()
        {
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    try { running.Add(proc.ProcessName); }
                    catch { }
                }
            }
            return running;
        }

        private static IReadOnlyList<UninstallRegistryEntry> ReadWindowsUninstallEntries()
        {
            var list = new List<UninstallRegistryEntry>();
            if (!OperatingSystem.IsWindows()) return list;

            const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var root = hklm.OpenSubKey(uninstallPath, false);
                    if (root == null) continue;
                    foreach (string subName in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = root.OpenSubKey(subName, false);
                            if (sub == null) continue;
                            string displayName = sub.GetValue("DisplayName")?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(displayName)) continue;
                            string publisher = sub.GetValue("Publisher")?.ToString() ?? string.Empty;
                            string installLoc = sub.GetValue("InstallLocation")?.ToString() ?? string.Empty;
                            string uninstallStr = sub.GetValue("UninstallString")?.ToString() ?? string.Empty;
                            list.Add(new UninstallRegistryEntry(displayName, publisher, installLoc, uninstallStr));
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return list;
        }
    }
}
