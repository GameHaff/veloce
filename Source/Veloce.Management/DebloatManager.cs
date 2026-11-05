using Veloce.Core.Metadata;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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

    public class AppxPackageItem : ObservableItem
    {
        public string Name { get; set; } = string.Empty;
        public string PackageFullName { get; set; } = string.Empty;
        public string InstallLocation { get; set; } = string.Empty;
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
        /// <summary>Description/publisher Windows provides for this item (null when unavailable).</summary>
        public SystemItemInfo? SystemInfo { get; set; }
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
        // Package full names only contain these characters; anything else is rejected before it can
        // reach a PowerShell command line.
        private static readonly Regex SafePackageName = new(@"^[A-Za-z0-9._\-~]+$", RegexOptions.Compiled);

        public async Task<DebloatScanResult> ScanPackagesAsync()
        {
            return await Task.Run(() =>
            {
                var result = new DebloatScanResult { State = DebloatScanState.Scanning };
                try
                {
                    // One package per line, tab separated. Format-List output wraps long values and breaks parsing.
                    var (exitCode, output, error) = RunPowerShell(
                        "Get-AppxPackage | ForEach-Object { \"$($_.Name)`t$($_.PackageFullName)`t$($_.Publisher)`t$($_.IsFramework)`t$($_.NonRemovable)`t$($_.InstallLocation)\" }",
                        TimeSpan.FromSeconds(30));

                    if (exitCode != 0 && string.IsNullOrWhiteSpace(output))
                    {
                        result.State = DebloatScanState.ScanFailed;
                        result.ErrorMessage = string.IsNullOrWhiteSpace(error) ? $"PowerShell exited with code {exitCode}" : error.Trim();
                        return result;
                    }

                    var list = ParsePackageList(output);
                    // Display texts from each package's manifest, for packages Veloce has no curated entry for.
                    foreach (var item in list)
                    {
                        item.SystemInfo = SystemDescriptionProvider.GetPackageInfo(item.Name, item.PackageFullName, item.InstallLocation);
                        ApplyLocalizedTexts(item);
                    }
                    result.Packages = list.OrderBy(p => p.Recommendation).ThenBy(p => p.Name).ToList();
                    result.State = list.Count > 0 ? DebloatScanState.ScanSucceeded : DebloatScanState.EmptyResult;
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

        /// <summary>Parses the tab separated output produced by <see cref="ScanPackagesAsync"/>.</summary>
        public static List<AppxPackageItem> ParsePackageList(string output)
        {
            var list = new List<AppxPackageItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split('\t');
                if (parts.Length < 3) continue;

                string name = parts[0].Trim();
                string fullName = parts[1].Trim();
                string publisher = parts[2].Trim();
                bool isFramework = parts.Length > 3 && parts[3].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                bool nonRemovable = parts.Length > 4 && parts[4].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                string installLocation = parts.Length > 5 ? parts[5].Trim() : string.Empty;

                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(fullName)) continue;
                // Frameworks (VCLibs, .NET Native, UI.Xaml ...) are dependencies, never user facing apps.
                if (isFramework) continue;
                if (!seen.Add(fullName)) continue;

                var exp = ExplanationMetadataRepository.GetDebloatExplanation(name);

                PackageRecommendation rec = exp.RecommendationCode switch
                {
                    "Protected" or "Keep" => PackageRecommendation.Keep,
                    "Optional" => PackageRecommendation.Optional,
                    "Remove" or "RemoveConsidered" => PackageRecommendation.Remove,
                    _ => PackageRecommendation.Unknown
                };

                list.Add(new AppxPackageItem
                {
                    Name = name,
                    PackageFullName = fullName,
                    InstallLocation = installLocation,
                    Publisher = exp.RecommendationCode == "NeedsReview" ? FormatPublisher(publisher) : exp.Publisher,
                    Recommendation = rec,
                    Description = exp.RoleDescription,
                    Category = exp.Category,
                    RoleDescription = exp.RoleDescription,
                    ImpactDescription = exp.ImpactDescription,
                    RecommendationText = exp.RecommendationText,
                    RiskText = exp.RiskText,
                    RiskLevel = exp.RiskLevel,
                    RecommendationCode = exp.RecommendationCode,
                    IsProtected = nonRemovable || exp.IsProtected || exp.RecommendationCode == "Protected",
                    State = DebloatRemovalState.Present
                });
            }

            return list;
        }

        /// <summary>Turns "CN=Spotify AB, O=..., C=SE" into "Spotify AB".</summary>
        /// <summary>
        /// Refills the language-dependent description texts of an already scanned package with the
        /// current UI language. Classification (recommendation, risk, protection) is untouched.
        /// </summary>
        public static void ApplyLocalizedTexts(AppxPackageItem item)
        {
            var exp = ExplanationMetadataRepository.GetDebloatExplanation(item.Name, null, item.SystemInfo);
            // Unknown packages keep the publisher from the scan unless the manifest names one.
            if (exp.RecommendationCode != "NeedsReview" || item.SystemInfo?.Publisher != null) item.Publisher = exp.Publisher;
            item.Description = exp.RoleDescription;
            item.Category = exp.Category;
            item.RoleDescription = exp.RoleDescription;
            item.ImpactDescription = exp.ImpactDescription;
            item.RecommendationText = exp.RecommendationText;
            item.RiskText = exp.RiskText;
            item.NotifyAllChanged();
        }

        private static string FormatPublisher(string publisher)
        {
            var m = Regex.Match(publisher, @"CN=([^,]+)");
            return m.Success ? m.Groups[1].Value.Trim().Trim('"') : publisher;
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

                if (!SafePackageName.IsMatch(package.PackageFullName))
                {
                    Logger.Warning($"Rejected removal of package with unexpected name '{package.PackageFullName}'.", "DebloatManager");
                    package.State = DebloatRemovalState.RemoveFailed;
                    return DebloatRemovalState.RemoveFailed;
                }

                try
                {
                    package.State = DebloatRemovalState.RemoveRequested;
                    Logger.Info($"Removing AppX package: {package.PackageFullName}", "DebloatManager");

                    var (_, _, removeError) = RunPowerShell(
                        $"Remove-AppxPackage -Package '{package.PackageFullName}' -ErrorAction Stop",
                        TimeSpan.FromMinutes(2));
                    package.State = DebloatRemovalState.RemoveExecuted;

                    // Verify removal (Get-AppxPackage has no -Package parameter, so filter explicitly).
                    var (_, verifyOut, _) = RunPowerShell(
                        $"Get-AppxPackage | Where-Object {{ $_.PackageFullName -eq '{package.PackageFullName}' }} | ForEach-Object {{ $_.PackageFullName }}",
                        TimeSpan.FromSeconds(30));

                    bool stillPresent = !string.IsNullOrWhiteSpace(verifyOut);
                    package.State = stillPresent ? DebloatRemovalState.RemoveFailed : DebloatRemovalState.RemoveVerified;

                    if (stillPresent && !string.IsNullOrWhiteSpace(removeError))
                    {
                        Logger.Warning($"Remove-AppxPackage reported: {removeError.Trim()}", "DebloatManager");
                    }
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

        private static (int ExitCode, string Output, string Error) RunPowerShell(string command, TimeSpan timeout)
        {
            string script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + command;
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(script);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start PowerShell process.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { proc.Kill(true); } catch { }
                throw new TimeoutException($"PowerShell command timed out after {timeout.TotalSeconds:0}s.");
            }

            return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
        }
    }
}
