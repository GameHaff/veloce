using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Management;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Management;

internal static class ManagementSupport
{
    internal static bool IsKorean => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    internal static string L(string ko, string en) => IsKorean ? ko : en;

    internal static PowerBrokerActionResult ExecuteSingleBroker(PowerBrokerClient client, PowerBrokerActionItem action, bool? forceElevated = null)
    {
        if (forceElevated ?? client.IsElevatedInstance)
            return ElevatedActionExecutor.ExecuteAction(0, action, _ => null);
        var res = client.ExecuteBatchAsync([action]).GetAwaiter().GetResult();
        return res.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult { Index = 0, ActionType = action.ActionType, Outcome = res.Outcome, Message = res.Message };
    }

    internal static async Task ExecuteSingleBrokerAsync(PowerBrokerActionItem action)
    {
        var res = await new PowerBrokerClient().ExecuteBatchAsync([action]).ConfigureAwait(false);
        if (res.Outcome != PowerBrokerOutcome.Applied)
            throw new InvalidOperationException(res.ActionResults.FirstOrDefault()?.Message ?? res.Message);
    }

    internal static IReadOnlyList<T> SafeReadList<T>(object syncLock, Func<string> pathResolver)
    {
        lock (syncLock)
        {
            try { return AtomicFileStore.ReadJsonOrDefault<List<T>>(pathResolver()) ?? []; }
            catch { return []; }
        }
    }

    internal static void MutateList<T>(object syncLock, Func<string> pathResolver, Action<List<T>> mutate)
    {
        lock (syncLock)
        {
            string path = pathResolver();
            var items = AtomicFileStore.ReadJsonOrDefault<List<T>>(path) ?? [];
            mutate(items);
            AtomicFileStore.WriteJsonAtomic(path, items);
        }
    }
}

public class WindowsServiceItem
{
    public string ServiceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string StatusDisplay => !ManagementSupport.IsKorean ? Status : Status.ToLowerInvariant() switch
    {
        "running" => "실행 중",
        "stopped" => "중지됨",
        "startpending" => "시작 중",
        "stoppending" => "중지 중",
        "paused" => "일시 중지됨",
        "unknown" => "알 수 없음",
        _ => Status
    };
    public string StartType { get; set; } = string.Empty;
    public string StartTypeDisplay => !ManagementSupport.IsKorean ? StartType :
        StartType.Equals("Automatic", StringComparison.OrdinalIgnoreCase) ? "자동" :
        StartType.Equals("Manual", StringComparison.OrdinalIgnoreCase) ? "수동" :
        StartType.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ? "사용 안 함" :
        StartType.Contains("Delayed", StringComparison.OrdinalIgnoreCase) ? "자동(지연 시작)" : StartType;
    public ServiceRiskLevel RiskLevel { get; set; } = ServiceRiskLevel.Safe;
    public string Recommendation { get; set; } = string.Empty;
    public string RoleDescription { get; set; } = string.Empty;
    public string ImpactDescription { get; set; } = string.Empty;
    public string RecommendationText { get; set; } = string.Empty;
    public string RiskText { get; set; } = string.Empty;
    public string RecommendationCode { get; set; } = "Keep";
    public bool IsProtected => RiskLevel == ServiceRiskLevel.Protected;
    public bool IsOptimizable => !IsProtected && RiskLevel is ServiceRiskLevel.Safe or ServiceRiskLevel.LowRisk;
    public bool IsRunning => Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
    public bool HasBackup { get; set; }
    public string BackupOriginalStartType { get; set; } = string.Empty;
    public string BackupOriginalStatus { get; set; } = string.Empty;
    public bool RequiresElevation => true;
}

public sealed record ServiceRestoreResult(bool Success, bool ConflictDetected, string Message, string? ObservedState = null);

internal interface IServiceControlBackend
{
    (string Status, string StartType, bool CanStop, IReadOnlyList<string> RunningDependents) InspectService(string serviceName);
    void StartService(string serviceName);
    PowerBrokerActionResult ExecuteServiceAction(PowerBrokerActionItem action, bool isElevated, PowerBrokerClient brokerClient);
}

internal sealed class WindowsServiceControlBackend : IServiceControlBackend
{
    public (string Status, string StartType, bool CanStop, IReadOnlyList<string> RunningDependents) InspectService(string serviceName)
    {
        using var controller = new ServiceController(serviceName);
        var dependents = new List<string>();
        foreach (var dep in controller.DependentServices)
            using (dep)
                if (dep.Status != ServiceControllerStatus.Stopped) dependents.Add(dep.DisplayName);
        return (controller.Status.ToString(), ElevatedActionExecutor.ReadServiceStartType(serviceName), controller.CanStop, dependents);
    }

    public void StartService(string serviceName)
    {
        using var controller = new ServiceController(serviceName);
        if (controller.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending) return;
        controller.Start();
        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
    }

    public PowerBrokerActionResult ExecuteServiceAction(PowerBrokerActionItem action, bool isElevated, PowerBrokerClient brokerClient) =>
        ManagementSupport.ExecuteSingleBroker(brokerClient, action, isElevated);
}

public class ServiceManager
{
    private const string BackupFileName = "services.json";
    private static readonly object BackupLock = new();
    private readonly IServiceControlBackend _backend;
    private readonly PowerBrokerClient _brokerClient;
    private readonly Func<string> _backupPathResolver;

    public ServiceManager()
        : this(new WindowsServiceControlBackend(), new PowerBrokerClient(), () => VeloceDataPaths.GetManagementBackupPath(BackupFileName)) { }

    internal ServiceManager(IServiceControlBackend backend, PowerBrokerClient brokerClient, Func<string>? backupPathResolver = null)
    {
        _backend = backend;
        _brokerClient = brokerClient;
        _backupPathResolver = backupPathResolver ?? (() => VeloceDataPaths.GetManagementBackupPath(BackupFileName));
    }

    internal static bool IsProtectedService(string serviceName) => ProtectedServicesCatalog.IsProtected(serviceName);

    public IReadOnlyList<ServiceBackupRecord> ReadBackups() => ManagementSupport.SafeReadList<ServiceBackupRecord>(BackupLock, _backupPathResolver);

    public Task<List<WindowsServiceItem>> GetAllServicesAsync() => Task.Run(() =>
    {
        var list = new List<WindowsServiceItem>();
        var backups = ReadBackups().ToDictionary(b => b.ServiceName, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var service in ServiceController.GetServices())
            {
                using var s = service;
                try
                {
                    string svcName = s.ServiceName ?? "Unknown", dispName = svcName, status = "Unknown", startType = "Unknown";
                    try { dispName = s.DisplayName ?? svcName; } catch { }
                    try { status = s.Status.ToString(); } catch { }
                    try { startType = ElevatedActionExecutor.ReadServiceStartType(svcName); }
                    catch { try { startType = s.StartType.ToString(); } catch { } }

                    var exp = ExplanationMetadataRepository.GetServiceExplanation(svcName);
                    backups.TryGetValue(svcName, out var backup);
                    list.Add(new WindowsServiceItem
                    {
                        ServiceName = svcName, DisplayName = dispName, Status = status, StartType = startType,
                        RiskLevel = exp.IsProtected ? ServiceRiskLevel.Protected : ClassifyService(svcName),
                        Recommendation = exp.RecommendationText ?? "",
                        RoleDescription = string.IsNullOrWhiteSpace(exp.RoleDescription) ? ManagementSupport.L("설명이 제공되지 않습니다.", "No description available.") : exp.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(exp.ImpactDescription) ? ManagementSupport.L("알 수 없음", "Unknown") : exp.ImpactDescription,
                        RecommendationText = exp.RecommendationText ?? ManagementSupport.L("확인 필요", "Needs Review"),
                        RiskText = exp.RiskText ?? ManagementSupport.L("안전", "Safe"),
                        RecommendationCode = exp.RecommendationCode ?? "NeedsReview",
                        HasBackup = backup != null,
                        BackupOriginalStartType = backup?.OriginalStartType ?? string.Empty,
                        BackupOriginalStatus = backup?.OriginalStatus ?? string.Empty
                    });
                }
                catch (Exception ex) { Logger.Warning($"Failed to read details for a service: {ex.Message}", "ServiceManager"); }
            }
        }
        catch (Exception ex) { Logger.Error($"Error enumerating services: {ex.Message}", "ServiceManager"); }
        return list.OrderBy(s => s.RiskLevel).ThenBy(s => s.DisplayName).ToList();
    });

    public async Task<(bool Success, string Message)> StopServiceAsync(WindowsServiceItem item)
    {
        if (item.IsProtected || IsProtectedService(item.ServiceName) || ExplanationMetadataRepository.GetServiceExplanation(item.ServiceName).IsProtected)
        {
            Logger.Warning($"Attempted to stop protected service '{item.ServiceName}'. Operation blocked.", "ServiceManager");
            return (false, ManagementSupport.L("Windows 핵심 보호 서비스는 중지할 수 없습니다.", "Cannot modify protected core Windows service"));
        }

        return await Task.Run(() =>
        {
            bool createdNewBackup = false;
            string curStatus = string.Empty, curStart = string.Empty;
            void RollbackNewBackup(bool verifyUnchanged) { if (!createdNewBackup) return; if (verifyUnchanged) try { var now = _backend.InspectService(item.ServiceName); if (!now.Status.Equals(curStatus, StringComparison.OrdinalIgnoreCase) || !now.StartType.Equals(curStart, StringComparison.OrdinalIgnoreCase)) return; } catch { return; } RemoveBackup(item.ServiceName); item.HasBackup = false; }
            try
            {
                bool canStop; IReadOnlyList<string> dependents;
                (curStatus, curStart, canStop, dependents) = _backend.InspectService(item.ServiceName);
                bool stopped = curStatus.Equals("Stopped", StringComparison.OrdinalIgnoreCase) || curStatus.Equals("StopPending", StringComparison.OrdinalIgnoreCase);
                if (stopped && curStart.Equals("Manual", StringComparison.OrdinalIgnoreCase))
                {
                    item.Status = "Stopped";
                    item.StartType = "Manual";
                    return (true, ManagementSupport.L($"서비스 {item.ServiceName}이(가) 이미 중지(수동) 상태입니다.", $"Service {item.ServiceName} is already stopped (Manual)"));
                }
                if (!stopped && !canStop)
                    return (false, ManagementSupport.L($"정책상 서비스 {item.ServiceName}을(를) 중지할 수 없습니다.", $"Service {item.ServiceName} cannot be stopped by policy"));
                if (dependents.Count != 0)
                    return (false, ManagementSupport.L($"이 서비스에 의존하는 실행 중인 서비스가 있습니다. {string.Join(", ", dependents)}", $"These running services depend on the selected service. {string.Join(", ", dependents)}"));

                // Persist backup atomically BEFORE changing service start type or stopping it.
                bool hadBackup = ReadBackups().Any(b => b.ServiceName.Equals(item.ServiceName, StringComparison.OrdinalIgnoreCase));
                var backupRecord = UpsertBackupBeforeChange(new ServiceBackupRecord
                {
                    ServiceName = item.ServiceName,
                    DisplayName = string.IsNullOrWhiteSpace(item.DisplayName) ? item.ServiceName : item.DisplayName,
                    OriginalStartType = curStart, OriginalStatus = curStatus,
                    TargetStartType = "Manual", TargetStatus = "Stopped",
                    IsPendingOrApplied = true, ChangedAtUtc = DateTime.UtcNow
                });
                createdNewBackup = !hadBackup;

                var action = new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                    ServiceName = item.ServiceName, TargetStartType = "Manual", TargetStatus = "Stopped",
                    ExpectedCurrentStartType = curStart, ExpectedCurrentStatus = curStatus, IsRestore = false
                };
                var execResult = _backend.ExecuteServiceAction(action, _brokerClient.IsElevatedInstance, _brokerClient);
                var after = _backend.InspectService(item.ServiceName);
                item.Status = after.Status;
                item.StartType = after.StartType;

                if (execResult.Outcome != PowerBrokerOutcome.Applied)
                {
                    if (createdNewBackup && after.Status.Equals(curStatus, StringComparison.OrdinalIgnoreCase) && after.StartType.Equals(curStart, StringComparison.OrdinalIgnoreCase))
                    { RemoveBackup(item.ServiceName); item.HasBackup = false; }
                    else { UpdateBackup(item.ServiceName, m => { m.ObservedStartType = after.StartType; m.ObservedStatus = after.Status; }); item.HasBackup = true; }
                    return (false, execResult.Message);
                }

                UpdateBackup(item.ServiceName, m => { m.ObservedStartType = after.StartType; m.ObservedStatus = after.Status; });
                item.HasBackup = true;
                item.BackupOriginalStartType = backupRecord.OriginalStartType;
                item.BackupOriginalStatus = backupRecord.OriginalStatus;

                bool isStopped = after.Status.Equals("Stopped", StringComparison.OrdinalIgnoreCase);
                return (isStopped, isStopped
                    ? ManagementSupport.L($"서비스 {item.ServiceName}을(를) 중지하고 시작 유형을 '수동'으로 백업 전환했습니다.", $"Stopped service {item.ServiceName} and switched start type to Manual (backup saved).")
                    : ManagementSupport.L($"서비스 상태: {after.Status}", $"Service {item.ServiceName} status is {after.Status}"));
            }
            catch (OperationCanceledException) { RollbackNewBackup(verifyUnchanged: false); return (false, ManagementSupport.L("관리자 권한 승인이 취소되었습니다.", "Administrator approval was cancelled.")); }
            catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 5 })
            {
                RollbackNewBackup(verifyUnchanged: false);
                Logger.Error($"Access denied stopping {item.ServiceName}: Administrator elevation required.", "ServiceManager");
                return (false, ManagementSupport.L("서비스를 변경하려면 관리자 권한이 필요합니다.", "Administrator permissions required to modify services"));
            }
            catch (Exception ex) { RollbackNewBackup(verifyUnchanged: true); Logger.Error($"Failed to stop service {item.ServiceName}: {ex.Message}", "ServiceManager"); return (false, ex.Message); }
        });
    }

    public async Task<ServiceRestoreResult> RestoreServiceAsync(WindowsServiceItem item, bool forceOverwriteConflict = false) => await Task.Run(() =>
    {
        var backup = ReadBackups().FirstOrDefault(b => b.ServiceName.Equals(item.ServiceName, StringComparison.OrdinalIgnoreCase));
        if (backup == null)
            return new ServiceRestoreResult(false, false, ManagementSupport.L($"서비스 {item.ServiceName}의 백업 기록이 없습니다.", $"No backup record found for {item.ServiceName}."));

        try
        {
            var (curStatus, curStart, _, _) = _backend.InspectService(item.ServiceName);
            item.Status = curStatus;
            item.StartType = curStart;

            if (curStart.Equals(backup.OriginalStartType, StringComparison.OrdinalIgnoreCase) && curStatus.Equals(backup.OriginalStatus, StringComparison.OrdinalIgnoreCase))
            {
                RemoveBackup(item.ServiceName);
                item.HasBackup = false;
                return new ServiceRestoreResult(true, false, ManagementSupport.L($"서비스 {item.ServiceName}이(가) 이미 원래 상태입니다.", $"Service {item.ServiceName} is already at its original state."));
            }

            string observedSummary = $"{curStart} / {curStatus}";
            bool externalChange = !curStart.Equals(backup.ObservedStartType ?? backup.TargetStartType, StringComparison.OrdinalIgnoreCase)
                               || !curStatus.Equals(backup.ObservedStatus ?? backup.TargetStatus, StringComparison.OrdinalIgnoreCase);
            if (externalChange && !forceOverwriteConflict)
            {
                return new ServiceRestoreResult(false, true, ManagementSupport.L(
                    $"서비스 {item.ServiceName}이(가) Veloce 외부에서 변경되었습니다(현재: {observedSummary}). 덮어쓰고 원래 상태({backup.OriginalStartType} / {backup.OriginalStatus})로 복원할까요?",
                    $"Service {item.ServiceName} changed outside Veloce (current: {observedSummary}). Overwrite and restore to {backup.OriginalStartType} / {backup.OriginalStatus}?"), observedSummary);
            }

            if (forceOverwriteConflict)
                UpdateBackup(item.ServiceName, m => m.LastConflictDecision = new SnapshotConflictDecision(curStart, KeepCurrentValue: false, DateTime.UtcNow));

            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                ServiceName = item.ServiceName, TargetStartType = backup.OriginalStartType, TargetStatus = backup.OriginalStatus,
                ExpectedCurrentStartType = curStart, ExpectedCurrentStatus = curStatus, IsRestore = true
            };
            var execResult = _backend.ExecuteServiceAction(action, _brokerClient.IsElevatedInstance, _brokerClient);
            var after = _backend.InspectService(item.ServiceName);
            item.Status = after.Status;
            item.StartType = after.StartType;

            if (execResult.Outcome != PowerBrokerOutcome.Applied)
                return new ServiceRestoreResult(false, false, execResult.Message, $"{after.StartType} / {after.Status}");

            RemoveBackup(item.ServiceName);
            item.HasBackup = false;
            item.BackupOriginalStartType = item.BackupOriginalStatus = string.Empty;
            return new ServiceRestoreResult(true, false, ManagementSupport.L(
                $"서비스 {item.ServiceName}을(를) 원래 상태({after.StartType} / {after.Status})로 복원했습니다.",
                $"Restored service {item.ServiceName} to {after.StartType} / {after.Status}."));
        }
        catch (OperationCanceledException) { return new ServiceRestoreResult(false, false, ManagementSupport.L("관리자 권한 승인이 취소되었습니다.", "Administrator approval was cancelled.")); }
        catch (Exception ex) { Logger.Error($"Failed to restore service {item.ServiceName}: {ex.Message}", "ServiceManager"); return new ServiceRestoreResult(false, false, ex.Message); }
    });

    public async Task<(bool Success, string Message)> StartServiceAsync(WindowsServiceItem item) => await Task.Run(() =>
    {
        try
        {
            _backend.StartService(item.ServiceName);
            var after = _backend.InspectService(item.ServiceName);
            item.Status = after.Status;
            item.StartType = after.StartType;
            bool running = after.Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
            return (running, running
                ? ManagementSupport.L($"서비스 {item.ServiceName}이(가) 성공적으로 시작되었습니다.", $"Service {item.ServiceName} started successfully")
                : ManagementSupport.L($"서비스 상태: {after.Status}", $"Service {item.ServiceName} status is {after.Status}"));
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 5 })
        {
            Logger.Error($"Access denied starting {item.ServiceName}: Administrator elevation required.", "ServiceManager");
            return (false, ManagementSupport.L("서비스를 변경하려면 관리자 권한이 필요합니다.", "Administrator permissions required to modify services"));
        }
        catch (Exception ex) { Logger.Error($"Failed to start service {item.ServiceName}: {ex.Message}", "ServiceManager"); return (false, ex.Message); }
    });

    private ServiceBackupRecord UpsertBackupBeforeChange(ServiceBackupRecord candidate)
    {
        ManagementSupport.MutateList<ServiceBackupRecord>(BackupLock, _backupPathResolver, records =>
        {
            var existing = records.FirstOrDefault(r => r.ServiceName.Equals(candidate.ServiceName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.TargetStartType = candidate.TargetStartType;
                existing.TargetStatus = candidate.TargetStatus;
                existing.IsPendingOrApplied = true;
                existing.ChangedAtUtc = DateTime.UtcNow;
                candidate = existing;
            }
            else records.Add(candidate);
        });
        return candidate;
    }

    private void UpdateBackup(string serviceName, Action<ServiceBackupRecord> update) =>
        ManagementSupport.MutateList<ServiceBackupRecord>(BackupLock, _backupPathResolver, records =>
        {
            var match = records.FirstOrDefault(r => r.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));
            if (match != null) update(match);
        });

    private void RemoveBackup(string serviceName)
    {
        lock (BackupLock)
        {
            string path = _backupPathResolver();
            if (!File.Exists(path)) return;
            var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? [];
            records.RemoveAll(r => r.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));
            AtomicFileStore.WriteJsonAtomic(path, records);
        }
    }

    private static ServiceRiskLevel ClassifyService(string name)
    {
        if (IsProtectedService(name)) return ServiceRiskLevel.Protected;
        if (name.Equals("DiagTrack", StringComparison.OrdinalIgnoreCase) || name.Equals("dmwappushservice", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("RetailDemo", StringComparison.OrdinalIgnoreCase) || name.Equals("MapsBroker", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("lfsvc", StringComparison.OrdinalIgnoreCase)) return ServiceRiskLevel.Safe;
        if (name.Equals("WSearch", StringComparison.OrdinalIgnoreCase) || name.Equals("SysMain", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Fax", StringComparison.OrdinalIgnoreCase)) return ServiceRiskLevel.LowRisk;
        return ServiceRiskLevel.MediumRisk;
    }
}
