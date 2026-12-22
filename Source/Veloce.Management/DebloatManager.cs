using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.Storage;

namespace Veloce.Management;

public enum DebloatRemovalState { Present, RemoveRequested, RemoveExecuted, RemoveVerified, RemoveFailed }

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
    public bool IsRemovable => !IsProtected && !IsFramework && !NonRemovable &&
        RecommendationCode is not ("Protected" or "Keep" or "Unknown" or "NeedsReview");
    public bool CanRemoveWithConsent => !IsProtected && !IsFramework && !NonRemovable &&
        RecommendationCode is "Unknown" or "NeedsReview";
    public DebloatRemovalState State { get; set; } = DebloatRemovalState.Present;
}

public enum DebloatScanState { Scanning, ScanSucceeded, EmptyResult, ScanFailed }

public class DebloatScanResult
{
    public DebloatScanState State { get; set; }
    public List<AppxPackageItem> Packages { get; set; } = [];
    public string ErrorMessage { get; set; } = string.Empty;
}

public class DebloatManager
{
    private static readonly Regex PackageFamilyNamePattern = new(@"^[A-Za-z0-9.\-_]+_[a-z0-9]{13}$", RegexOptions.Compiled);
    private static readonly object HistoryLock = new();
    private sealed record RawAppxDto(string? Name, string? PackageFullName, string? PackageFamilyName, string? Publisher, bool? IsFramework, bool? NonRemovable, string? InstallLocation);

    private static string HistoryPath() => VeloceDataPaths.GetManagementBackupPath("debloat-history.json");

    private static ProcessStartInfo CreatePowerShellStart(string script, (string Key, string Value)? env = null)
    {
        string full = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var psi = new ProcessStartInfo
        {
            FileName = File.Exists(full) ? full : "powershell.exe",
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true
        };
        if (env is var (k, v)) psi.Environment[k] = v;
        string utf8Script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + script;
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command", utf8Script })
            psi.ArgumentList.Add(arg);
        return psi;
    }

    private static void ObserveTaskFault(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    public static string? BuildStoreRecoveryUri(string? packageFamilyName) =>
        !string.IsNullOrWhiteSpace(packageFamilyName) && PackageFamilyNamePattern.IsMatch(packageFamilyName.Trim())
            ? $"ms-windows-store://pdp/?PFN={packageFamilyName.Trim()}" : null;

    public static bool OpenStoreRecoveryPage(string? packageFamilyName)
    {
        string? uri = BuildStoreRecoveryUri(packageFamilyName);
        if (uri == null) return false;
        try { using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); return true; }
        catch (Exception ex) { Logger.Error($"Failed to launch Store recovery URI '{uri}': {ex.Message}", "DebloatManager"); return false; }
    }

    public IReadOnlyList<DebloatHistoryRecord> GetRemovalHistory() => ManagementSupport.SafeReadList<DebloatHistoryRecord>(HistoryLock, HistoryPath);

    public Task<DebloatScanResult> ScanPackagesAsync() => Task.Run(() =>
    {
        var result = new DebloatScanResult { State = DebloatScanState.Scanning };
        var list = new List<AppxPackageItem>();
        try
        {
            const string script = "Get-AppxPackage | Select-Object Name, PackageFullName, PackageFamilyName, Publisher, IsFramework, NonRemovable, InstallLocation | ForEach-Object { $_ } | ConvertTo-Json -Compress";
            using var proc = Process.Start(CreatePowerShellStart(script));
            if (proc == null)
            {
                result.State = DebloatScanState.ScanFailed;
                result.ErrorMessage = "Failed to start PowerShell process.";
                return result;
            }

            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(12000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                ObserveTaskFault(outTask);
                ObserveTaskFault(errTask);
                result.State = DebloatScanState.ScanFailed;
                result.ErrorMessage = "PowerShell package scan timed out.";
                return result;
            }
            string output = outTask.GetAwaiter().GetResult().Trim();
            string errors = errTask.GetAwaiter().GetResult().Trim();
            if (proc.ExitCode != 0 || (string.IsNullOrWhiteSpace(output) && !string.IsNullOrWhiteSpace(errors)))
            {
                result.State = DebloatScanState.ScanFailed;
                result.ErrorMessage = string.IsNullOrWhiteSpace(errors) ? $"PowerShell exited with code {proc.ExitCode}." : errors;
                return result;
            }
            if (!string.IsNullOrWhiteSpace(output))
            {
                var rawItems = output.StartsWith("[", StringComparison.Ordinal)
                    ? JsonSerializer.Deserialize<List<RawAppxDto>>(output)
                    : (JsonSerializer.Deserialize<RawAppxDto>(output) is { } single ? [single] : []);
                foreach (var raw in rawItems ?? [])
                {
                    if (string.IsNullOrWhiteSpace(raw?.Name)) continue;
                    bool isFramework = raw.IsFramework ?? false;
                    bool nonRemovable = raw.NonRemovable ?? false;
                    var exp = ExplanationMetadataRepository.GetDebloatExplanation(raw.Name);
                    bool hardProtected = exp.IsProtected || isFramework || nonRemovable || exp.RecommendationCode == "Protected";
                    var rec = hardProtected || exp.RecommendationCode == "Keep" ? PackageRecommendation.Keep :
                        exp.RecommendationCode == "Optional" ? PackageRecommendation.Optional :
                        exp.RecommendationCode is "Remove" or "RemoveConsidered" ? PackageRecommendation.Remove : PackageRecommendation.Unknown;
                    list.Add(new AppxPackageItem
                    {
                        Name = raw.Name,
                        PackageFullName = raw.PackageFullName ?? string.Empty,
                        PackageFamilyName = raw.PackageFamilyName ?? string.Empty,
                        InstallLocation = raw.InstallLocation ?? string.Empty,
                        Publisher = string.IsNullOrEmpty(raw.Publisher) ? exp.Publisher : raw.Publisher,
                        Recommendation = rec, Description = exp.RoleDescription, Category = exp.Category,
                        RoleDescription = exp.RoleDescription, ImpactDescription = exp.ImpactDescription,
                        RecommendationText = hardProtected && !exp.IsProtected ? ManagementSupport.L("시스템 필수 구성요소 (제거 불가)", "Protected System Component") : exp.RecommendationText,
                        RiskText = exp.RiskText,
                        RiskLevel = hardProtected ? "Protected" : exp.RiskLevel,
                        RecommendationCode = hardProtected ? "Protected" : exp.RecommendationCode,
                        IsProtected = hardProtected, IsFramework = isFramework, NonRemovable = nonRemovable,
                        State = DebloatRemovalState.Present
                    });
                }
            }

            result.Packages = list.OrderBy(p => p.Recommendation).ThenBy(p => p.Name).ToList();
            result.State = list.Count > 0 ? DebloatScanState.ScanSucceeded : DebloatScanState.EmptyResult;
        }
        catch (Exception ex) { Logger.Error($"Debloat scan error: {ex.Message}", "DebloatManager"); result.State = DebloatScanState.ScanFailed; result.ErrorMessage = ex.Message; }
        return result;
    });

    public Task<DebloatRemovalState> RemovePackageAsync(AppxPackageItem package) => RemovePackageAsync(package, allowUnclassifiedConfirmed: false);

    public async Task<DebloatRemovalState> RemovePackageAsync(AppxPackageItem package, bool allowUnclassifiedConfirmed)
    {
        var exp = ExplanationMetadataRepository.GetDebloatExplanation(package.Name ?? string.Empty);
        if (exp.IsProtected || exp.RecommendationCode == "Protected" ||
            !(package.IsRemovable || (allowUnclassifiedConfirmed && package.CanRemoveWithConsent)) ||
            string.IsNullOrWhiteSpace(package.PackageFullName))
            return package.State = DebloatRemovalState.RemoveFailed;

        DebloatHistoryRecord? historyRecord = null;
        try { historyRecord = RecordHistoryBeforeRemoval(package); }
        catch (Exception ex) { Logger.Warning($"Could not record debloat history before removal: {ex.Message}", "DebloatManager"); }

        try
        {
            package.State = DebloatRemovalState.RemoveRequested;
            const string script = """
                $ErrorActionPreference = 'Stop'
                $fullName = $env:VELOCE_APPX_FULL_NAME
                Remove-AppxPackage -Package $fullName
                $remaining = @(Get-AppxPackage | Where-Object { $_.PackageFullName -eq $fullName })
                if ($remaining.Count -ne 0) { exit 2 }
                [Console]::WriteLine('VELOCE_APPX_REMOVAL_VERIFIED')
                """;
            using var process = Process.Start(CreatePowerShellStart(script, ("VELOCE_APPX_FULL_NAME", package.PackageFullName)))
                ?? throw new InvalidOperationException("Could not start PowerShell.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var outTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errTask = process.StandardError.ReadToEndAsync(deadline.Token);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                string output = await outTask.ConfigureAwait(false), errors = await errTask.ConfigureAwait(false);
                if (process.ExitCode == 0 && output.Split('\n').Any(l => l.Trim() == "VELOCE_APPX_REMOVAL_VERIFIED"))
                {
                    if (historyRecord != null)
                        try { MutateHistory(historyRecord.Id, m => m.VerificationState = "RemoveVerified"); }
                        catch (Exception ex) { Logger.Warning($"Could not update debloat history state: {ex.Message}", "DebloatManager"); }
                    return package.State = DebloatRemovalState.RemoveVerified;
                }
                Logger.Warning($"AppX removal not verified (PowerShell exit {process.ExitCode}): {errors.Trim()}", "DebloatManager");
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                ObserveTaskFault(outTask);
                ObserveTaskFault(errTask);
                Logger.Warning("AppX removal verification timed out.", "DebloatManager");
            }
        }
        catch (Exception ex) { Logger.Error($"AppX removal could not be verified: {ex.Message}", "DebloatManager"); }

        if (historyRecord != null)
            try { MutateHistory(historyRecord.Id, m => m.VerificationState = "RemoveFailed"); }
            catch (Exception ex) { Logger.Warning($"Could not update debloat history failure state: {ex.Message}", "DebloatManager"); }
        return package.State = DebloatRemovalState.RemoveFailed;
    }

    public async Task<(bool Success, string Message)> ReRegisterPackageAsync(DebloatHistoryRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.PackageFamilyName) || !PackageFamilyNamePattern.IsMatch(record.PackageFamilyName.Trim()))
            return (false, ManagementSupport.L("유효한 패키지 패밀리 이름(PFN)이 없어 재등록할 수 없습니다.", "Cannot re-register package because PackageFamilyName is invalid or unavailable."));

        try
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                $pfn = $env:VELOCE_APPX_PFN
                Add-AppxPackage -RegisterByFamilyName -MainPackage $pfn
                $installed = @(Get-AppxPackage | Where-Object { $_.PackageFamilyName -eq $pfn })
                if ($installed.Count -eq 0) { exit 2 }
                [Console]::WriteLine('VELOCE_APPX_REREGISTERED')
                """;
            using var process = Process.Start(CreatePowerShellStart(script, ("VELOCE_APPX_PFN", record.PackageFamilyName.Trim())))
                ?? throw new InvalidOperationException("Could not start PowerShell.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var outTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errTask = process.StandardError.ReadToEndAsync(deadline.Token);
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                ObserveTaskFault(outTask);
                ObserveTaskFault(errTask);
                return (false, ManagementSupport.L("패키지 재등록 시간이 초과되었습니다.", "Package re-registration timed out."));
            }
            string output = await outTask.ConfigureAwait(false), errors = await errTask.ConfigureAwait(false);
            if (process.ExitCode == 0 && output.Split('\n').Any(l => l.Trim() == "VELOCE_APPX_REREGISTERED"))
            {
                try { MutateHistory(record.Id, m => { m.VerificationState = "ReRegistered"; m.RecoveredAtUtc = DateTime.UtcNow; }); }
                catch (Exception ex) { Logger.Warning($"Could not update debloat recovery history: {ex.Message}", "DebloatManager"); }
                return (true, ManagementSupport.L($"패키지 '{record.Name}'이(가) 시스템 프로비저닝에서 재등록되었습니다.", $"Re-registered package '{record.Name}' from system provisioning."));
            }
            return (false, ManagementSupport.L(
                $"시스템 내 프로비저닝 패키지를 찾을 수 없습니다. Microsoft Store에서 다시 설치하세요. ({errors.Trim()})",
                $"System provisioned package unavailable. Use Microsoft Store recovery. ({errors.Trim()})"));
        }
        catch (Exception ex) { Logger.Error($"AppX re-registration failed for {record.Name}: {ex.Message}", "DebloatManager"); return (false, ex.Message); }
    }

    internal DebloatHistoryRecord RecordHistoryBeforeRemoval(AppxPackageItem package)
    {
        var record = new DebloatHistoryRecord
        {
            Name = package.Name, PackageFullName = package.PackageFullName, PackageFamilyName = package.PackageFamilyName,
            Publisher = package.Publisher, InstallLocation = package.InstallLocation,
            RemovedAtUtc = DateTime.UtcNow, VerificationState = "RemoveRequested"
        };
        ManagementSupport.MutateList<DebloatHistoryRecord>(HistoryLock, HistoryPath, records =>
        {
            records.Insert(0, record);
            if (records.Count > 200) records.RemoveRange(200, records.Count - 200);
        });
        return record;
    }

    private static void MutateHistory(string id, Action<DebloatHistoryRecord> update) =>
        ManagementSupport.MutateList<DebloatHistoryRecord>(HistoryLock, HistoryPath, records =>
        {
            if (records.FirstOrDefault(r => r.Id == id) is { } match) update(match);
        });
}
