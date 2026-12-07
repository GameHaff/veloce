using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.Storage;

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
        public string PackageFamilyName { get; set; } = string.Empty;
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
        public bool IsFramework { get; set; }
        public bool NonRemovable { get; set; }
        public bool IsRemovable => !IsProtected &&
            !IsFramework &&
            !NonRemovable &&
            RecommendationCode != "Protected" &&
            RecommendationCode != "Keep" &&
            RecommendationCode != "Unknown" &&
            RecommendationCode != "NeedsReview";
        public bool CanRemoveWithConsent => !IsProtected &&
            !IsFramework &&
            !NonRemovable &&
            RecommendationCode != "Protected" &&
            RecommendationCode != "Keep" &&
            (RecommendationCode == "Unknown" || RecommendationCode == "NeedsReview");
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
        private static readonly Regex PackageFamilyNamePattern = new(@"^[A-Za-z0-9.\-_]+_[a-z0-9]{13}$", RegexOptions.Compiled);
        private static readonly object HistoryLock = new();
        private sealed record RawAppxDto(
            string? Name,
            string? PackageFullName,
            string? PackageFamilyName,
            string? Publisher,
            bool IsFramework,
            bool NonRemovable,
            string? InstallLocation);

        private static string PowerShellExecutable
        {
            get
            {
                string full = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                return File.Exists(full) ? full : "powershell.exe";
            }
        }

        public static string? BuildStoreRecoveryUri(string? packageFamilyName)
        {
            if (string.IsNullOrWhiteSpace(packageFamilyName)) return null;
            string trimmed = packageFamilyName.Trim();
            if (!PackageFamilyNamePattern.IsMatch(trimmed)) return null;
            return $"ms-windows-store://pdp/?PFN={trimmed}";
        }

        public static bool OpenStoreRecoveryPage(string? packageFamilyName)
        {
            string? uri = BuildStoreRecoveryUri(packageFamilyName);
            if (uri == null) return false;
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to launch Store recovery URI '{uri}': {ex.Message}", "DebloatManager");
                return false;
            }
        }

        public IReadOnlyList<DebloatHistoryRecord> GetRemovalHistory()
        {
            lock (HistoryLock)
            {
                try
                {
                    return AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(
                        VeloceDataPaths.GetManagementBackupPath("debloat-history.json")) ?? new List<DebloatHistoryRecord>();
                }
                catch
                {
                    return Array.Empty<DebloatHistoryRecord>();
                }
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
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command" })
                        psi.ArgumentList.Add(arg);
                    psi.ArgumentList.Add(
                        "Get-AppxPackage | Select-Object Name, PackageFullName, PackageFamilyName, Publisher, IsFramework, NonRemovable, InstallLocation | ForEach-Object { $_ } | ConvertTo-Json -Compress");

                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd().Trim();
                        proc.WaitForExit(12000);

                        if (!string.IsNullOrWhiteSpace(output))
                        {
                            List<RawAppxDto>? rawItems;
                            if (output.StartsWith("[", StringComparison.Ordinal))
                                rawItems = JsonSerializer.Deserialize<List<RawAppxDto>>(output);
                            else
                            {
                                var single = JsonSerializer.Deserialize<RawAppxDto>(output);
                                rawItems = single != null ? new List<RawAppxDto> { single } : new List<RawAppxDto>();
                            }

                            if (rawItems != null)
                            {
                                foreach (var raw in rawItems)
                                {
                                    if (string.IsNullOrWhiteSpace(raw.Name)) continue;
                                    var exp = ExplanationMetadataRepository.GetDebloatExplanation(raw.Name);
                                    bool hardProtected = exp.IsProtected || raw.IsFramework || raw.NonRemovable ||
                                                         exp.RecommendationCode == "Protected";

                                    PackageRecommendation rec;
                                    if (hardProtected || exp.RecommendationCode == "Keep") rec = PackageRecommendation.Keep;
                                    else if (exp.RecommendationCode == "Optional") rec = PackageRecommendation.Optional;
                                    else if (exp.RecommendationCode is "Remove" or "RemoveConsidered") rec = PackageRecommendation.Remove;
                                    else rec = PackageRecommendation.Unknown;

                                    list.Add(new AppxPackageItem
                                    {
                                        Name = raw.Name,
                                        PackageFullName = raw.PackageFullName ?? string.Empty,
                                        PackageFamilyName = raw.PackageFamilyName ?? string.Empty,
                                        InstallLocation = raw.InstallLocation ?? string.Empty,
                                        Publisher = string.IsNullOrEmpty(raw.Publisher) ? exp.Publisher : raw.Publisher,
                                        Recommendation = rec,
                                        Description = exp.RoleDescription,
                                        Category = exp.Category,
                                        RoleDescription = exp.RoleDescription,
                                        ImpactDescription = exp.ImpactDescription,
                                        RecommendationText = hardProtected && !exp.IsProtected
                                            ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
                                                ? "시스템 필수 구성요소 (제거 불가)"
                                                : "Protected System Component")
                                            : exp.RecommendationText,
                                        RiskText = exp.RiskText,
                                        RiskLevel = hardProtected ? "Protected" : exp.RiskLevel,
                                        RecommendationCode = hardProtected ? "Protected" : exp.RecommendationCode,
                                        IsProtected = hardProtected,
                                        IsFramework = raw.IsFramework,
                                        NonRemovable = raw.NonRemovable,
                                        State = DebloatRemovalState.Present
                                    });
                                }
                            }
                        }

                        result.Packages = list.OrderBy(p => p.Recommendation).ThenBy(p => p.Name).ToList();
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

        public Task<DebloatRemovalState> RemovePackageAsync(AppxPackageItem package) =>
            RemovePackageAsync(package, allowUnclassifiedConfirmed: false);

        public async Task<DebloatRemovalState> RemovePackageAsync(AppxPackageItem package, bool allowUnclassifiedConfirmed)
        {
            bool permitted = package.IsRemovable || (allowUnclassifiedConfirmed && package.CanRemoveWithConsent);
            if (!permitted || string.IsNullOrWhiteSpace(package.PackageFullName))
                return package.State = DebloatRemovalState.RemoveFailed;

            var historyRecord = RecordHistoryBeforeRemoval(package);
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
                    await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                    string output = await outputTask.ConfigureAwait(false);
                    string errors = await errorTask.ConfigureAwait(false);
                    if (process.ExitCode == 0 && string.IsNullOrWhiteSpace(errors) &&
                        output.Split('\n').Any(line => line.Trim() == "VELOCE_APPX_REMOVAL_VERIFIED"))
                    {
                        UpdateHistoryVerification(historyRecord.Id, "RemoveVerified");
                        return package.State = DebloatRemovalState.RemoveVerified;
                    }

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

            UpdateHistoryVerification(historyRecord.Id, "RemoveFailed");
            return package.State = DebloatRemovalState.RemoveFailed;
        }

        public async Task<(bool Success, string Message)> ReRegisterPackageAsync(DebloatHistoryRecord record)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(record.PackageFamilyName) ||
                !PackageFamilyNamePattern.IsMatch(record.PackageFamilyName.Trim()))
            {
                return (false, isKr
                    ? "유효한 패키지 패밀리 이름(PFN)이 없어 재등록할 수 없습니다."
                    : "Cannot re-register package because PackageFamilyName is invalid or unavailable.");
            }

            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = PowerShellExecutable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                start.Environment["VELOCE_APPX_PFN"] = record.PackageFamilyName.Trim();
                foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command" })
                    start.ArgumentList.Add(argument);
                start.ArgumentList.Add("""
                    $ErrorActionPreference = 'Stop'
                    $pfn = $env:VELOCE_APPX_PFN
                    Add-AppxPackage -RegisterByFamilyName -MainPackage $pfn
                    $installed = @(Get-AppxPackage | Where-Object { $_.PackageFamilyName -eq $pfn })
                    if ($installed.Count -eq 0) { exit 2 }
                    [Console]::WriteLine('VELOCE_APPX_REREGISTERED')
                    """);

                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start PowerShell.");
                using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
                var outputTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var errorTask = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                string output = await outputTask.ConfigureAwait(false);
                string errors = await errorTask.ConfigureAwait(false);

                if (process.ExitCode == 0 && output.Split('\n').Any(line => line.Trim() == "VELOCE_APPX_REREGISTERED"))
                {
                    MarkHistoryRecovered(record.Id);
                    return (true, isKr
                        ? $"패키지 '{record.Name}'이(가) 시스템 프로비저닝에서 재등록되었습니다."
                        : $"Re-registered package '{record.Name}' from system provisioning.");
                }

                return (false, isKr
                    ? $"시스템 내 프로비저닝 패키지를 찾을 수 없습니다. Microsoft Store에서 다시 설치하세요. ({errors.Trim()})"
                    : $"System provisioned package unavailable. Use Microsoft Store recovery. ({errors.Trim()})");
            }
            catch (Exception ex)
            {
                Logger.Error($"AppX re-registration failed for {record.Name}: {ex.Message}", "DebloatManager");
                return (false, ex.Message);
            }
        }

        internal DebloatHistoryRecord RecordHistoryBeforeRemoval(AppxPackageItem package)
        {
            var record = new DebloatHistoryRecord
            {
                Name = package.Name,
                PackageFullName = package.PackageFullName,
                PackageFamilyName = package.PackageFamilyName,
                Publisher = package.Publisher,
                InstallLocation = package.InstallLocation,
                RemovedAtUtc = DateTime.UtcNow,
                VerificationState = "RemoveRequested"
            };

            lock (HistoryLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("debloat-history.json");
                var records = AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(path) ?? new List<DebloatHistoryRecord>();
                records.Insert(0, record);
                if (records.Count > 200)
                    records.RemoveRange(200, records.Count - 200);
                AtomicFileStore.WriteJsonAtomic(path, records);
            }

            return record;
        }

        private static void UpdateHistoryVerification(string id, string state)
        {
            lock (HistoryLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("debloat-history.json");
                var records = AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(path) ?? new List<DebloatHistoryRecord>();
                var match = records.FirstOrDefault(r => r.Id == id);
                if (match == null) return;
                match.VerificationState = state;
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private static void MarkHistoryRecovered(string id)
        {
            lock (HistoryLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("debloat-history.json");
                var records = AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(path) ?? new List<DebloatHistoryRecord>();
                var match = records.FirstOrDefault(r => r.Id == id);
                if (match == null) return;
                match.VerificationState = "ReRegistered";
                match.RecoveredAtUtc = DateTime.UtcNow;
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }
    }
}
