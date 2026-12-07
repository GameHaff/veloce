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
        public bool IsRemovable => !IsProtected &&
            RecommendationCode != "Protected" &&
            RecommendationCode != "Keep" &&
            RecommendationCode != "Unknown" &&
            RecommendationCode != "NeedsReview";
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
        private static string PowerShellExecutable
        {
            get
            {
                string full = System.IO.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                return System.IO.File.Exists(full) ? full : "powershell.exe";
            }
        }

        public async Task<DebloatScanResult> ScanPackagesAsync()
        {
            return await Task.Run(() =>
            {
                var result = new DebloatScanResult { State = DebloatScanState.Scanning };
                var list = new List<AppxPackageItem>();
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = PowerShellExecutable,
                        Arguments = "-NoProfile -Command \"Get-AppxPackage | Select-Object Name, PackageFullName, Publisher | Format-List\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd();
                        proc.WaitForExit(8000);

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
            if (!package.IsRemovable || string.IsNullOrWhiteSpace(package.PackageFullName))
                return package.State = DebloatRemovalState.RemoveFailed;

            try
            {
                package.State = DebloatRemovalState.RemoveRequested;
                var start = new ProcessStartInfo
                {
                    FileName = PowerShellExecutable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                start.Environment["VELOCE_APPX_FULL_NAME"] = package.PackageFullName;
                foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command" })
                    start.ArgumentList.Add(argument);
                start.ArgumentList.Add("""
                    $ErrorActionPreference = 'Stop'
                    $fullName = $env:VELOCE_APPX_FULL_NAME
                    Remove-AppxPackage -Package $fullName
                    $remaining = @(Get-AppxPackage | Where-Object { $_.PackageFullName -eq $fullName })
                    if ($remaining.Count -ne 0) { exit 2 }
                    [Console]::WriteLine('VELOCE_APPX_REMOVAL_VERIFIED')
                    """);

                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start PowerShell.");
                using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
                var outputTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var errorTask = process.StandardError.ReadToEndAsync(deadline.Token);
                try
                {
                    await process.WaitForExitAsync(deadline.Token);
                    string output = await outputTask;
                    string errors = await errorTask;
                    if (process.ExitCode == 0 && string.IsNullOrWhiteSpace(errors) &&
                        output.Split('\n').Any(line => line.Trim() == "VELOCE_APPX_REMOVAL_VERIFIED"))
                        return package.State = DebloatRemovalState.RemoveVerified;

                    Logger.Warning($"AppX removal not verified (PowerShell exit {process.ExitCode}): {errors.Trim()}", "DebloatManager");
                }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                    Logger.Warning("AppX removal verification timed out.", "DebloatManager");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"AppX removal could not be verified: {ex.Message}", "DebloatManager");
            }

            return package.State = DebloatRemovalState.RemoveFailed;
        }
    }
}
