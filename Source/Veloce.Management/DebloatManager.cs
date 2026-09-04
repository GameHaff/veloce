using Veloce.Core.Metadata;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Localization;

namespace Veloce.Management
{
    public enum DebloatRemovalState
    {
        Present,
        RemoveRequested,
        RemoveExecuted,
        RemoveVerified,
        RemoveFailed
    }

    public class AppxPackageItem
    {
        public string Name { get; set; } = string.Empty;
        public string PackageFullName { get; set; } = string.Empty;
        public string Publisher { get; set; } = string.Empty;
        public PackageRecommendation Recommendation { get; set; } = PackageRecommendation.Keep;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = "Windows 기본 앱";
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string RecommendationText { get; set; } = "유지 권장";
        public string RiskText { get; set; } = "낮음";
        public string RiskLevel { get; set; } = "Low";
        public string RecommendationCode { get; set; } = "Keep";
        public bool IsProtected { get; set; }
        public bool IsRemovable => !IsProtected && RecommendationCode != "Protected" && RecommendationCode != "Keep" && RecommendationCode != "Unknown";
        public DebloatRemovalState State { get; set; } = DebloatRemovalState.Present;
    }

    public enum DebloatScanState
    {
        Scanning,
        ScanSucceeded,
        EmptyResult,
        ScanFailed
    }

    public class DebloatScanResult
    {
        public DebloatScanState State { get; set; }
        public List<AppxPackageItem> Packages { get; set; } = new();
        public string ErrorMessage { get; set; } = string.Empty;
    }

    public class DebloatManager
    {
        private readonly Func<string?> _queryPackages;
        public DebloatManager() : this(QueryWindowsPackages) { }
        public DebloatManager(Func<string?> queryPackages)
        {
            _queryPackages = queryPackages ?? throw new ArgumentNullException(nameof(queryPackages));
        }

        private static string? QueryWindowsPackages()
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -Command \"Get-AppxPackage | Select-Object Name, PackageFullName, Publisher | Format-List\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(8000);
            return output;
        }

        public async Task<DebloatScanResult> ScanPackagesAsync()
        {
            return await Task.Run(() =>
            {
                var result = new DebloatScanResult { State = DebloatScanState.Scanning };
                var list = new List<AppxPackageItem>();
                try
                {
                    string? output = _queryPackages();
                    if (output != null)
                    {
                        var lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        string currentName = "";
                        string currentFullName = "";
                        string currentPub = "";

                        foreach (var line in lines)
                        {
                            string trimmed = line.Trim();
                            if (trimmed.StartsWith("Name", StringComparison.OrdinalIgnoreCase))
                            {
                                int colon = trimmed.IndexOf(':');
                                if (colon > 0) currentName = trimmed.Substring(colon + 1).Trim();
                            }
                            else if (trimmed.StartsWith("PackageFullName", StringComparison.OrdinalIgnoreCase))
                            {
                                int colon = trimmed.IndexOf(':');
                                if (colon > 0) currentFullName = trimmed.Substring(colon + 1).Trim();
                            }
                            else if (trimmed.StartsWith("Publisher", StringComparison.OrdinalIgnoreCase))
                            {
                                int colon = trimmed.IndexOf(':');
                                if (colon > 0) currentPub = trimmed.Substring(colon + 1).Trim();

                                if (!string.IsNullOrEmpty(currentName))
                                {
                                    var exp = ExplanationMetadataRepository.GetDebloatExplanation(currentName);
                                      
                                      PackageRecommendation rec;
                                      if (exp.RecommendationCode == "Protected") rec = PackageRecommendation.Keep;
                                      else if (exp.RecommendationCode == "Keep") rec = PackageRecommendation.Keep;
                                      else if (exp.RecommendationCode == "Optional") rec = PackageRecommendation.Optional;
                                      else if (exp.RecommendationCode == "Remove" || exp.RecommendationCode == "RemoveConsidered") rec = PackageRecommendation.Remove;
                                      else rec = PackageRecommendation.Unknown;

                                      list.Add(new AppxPackageItem
                                      {
                                          Name = currentName,
                                          PackageFullName = currentFullName,
                                          Publisher = string.IsNullOrEmpty(currentPub) ? exp.Publisher : currentPub,
                                          Recommendation = rec,
                                          Description = exp.RoleDescription,
                                          Category = exp.Category,
                                          RoleDescription = exp.RoleDescription,
                                          ImpactDescription = exp.ImpactDescription,
                                          RecommendationText = exp.RecommendationText,
                                          RiskText = exp.RiskText,
                                          RiskLevel = exp.RiskLevel,
                                          RecommendationCode = exp.RecommendationCode,
                                          IsProtected = exp.IsProtected || exp.RecommendationCode == "Protected",
                                          State = DebloatRemovalState.Present
                                      });
                                      currentName = "";
                                    currentFullName = "";
                                    currentPub = "";
                                }
                            }
                        }
                        
                        result.Packages = list.OrderBy(p => p.Recommendation).ToList();
                        result.State = list.Count > 0 ? DebloatScanState.ScanSucceeded : DebloatScanState.EmptyResult;
                    }
                    else
                    {
                        result.State = DebloatScanState.ScanFailed;
                        result.ErrorMessage = "Failed to start PowerShell process.";
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Debloat scan error: {ex.Message}", "DebloatManager");
                    result.State = DebloatScanState.ScanFailed;
                    result.ErrorMessage = ex.Message;
                }

                return result;
            });
        }

        public async Task<DebloatRemovalState> RemovePackageAsync(AppxPackageItem package)
        {
            return await Task.Run(() =>
            {
                if (!package.IsRemovable)
                {
                    Logger.Warning($"Attempted removal of protected core package '{package.Name}' blocked by policy.", "DebloatManager");
                    return DebloatRemovalState.RemoveFailed;
                }

                try
                {
                    package.State = DebloatRemovalState.RemoveRequested;
                    Logger.Info($"Removing AppX package: {package.PackageFullName}", "DebloatManager");
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -Command \"Remove-AppxPackage -Package '{package.PackageFullName}'\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = Process.Start(psi);
                    proc?.WaitForExit(10000);
                    package.State = DebloatRemovalState.RemoveExecuted;

                    // Verify removal
                    var verifyPsi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -Command \"Get-AppxPackage -Package '{package.PackageFullName}'\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var verifyProc = Process.Start(verifyPsi);
                    string verifyOut = verifyProc?.StandardOutput.ReadToEnd() ?? "";
                    verifyProc?.WaitForExit(5000);

                    bool stillPresent = !string.IsNullOrWhiteSpace(verifyOut);
                    package.State = stillPresent ? DebloatRemovalState.RemoveFailed : DebloatRemovalState.RemoveVerified;

                    Logger.Info($"Package removal result for {package.Name}: {package.State}", "DebloatManager");
                    return package.State;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to remove package {package.PackageFullName}: {ex.Message}", "DebloatManager");
                    package.State = DebloatRemovalState.RemoveFailed;
                    return DebloatRemovalState.RemoveFailed;
                }
            });
        }
    }
}
