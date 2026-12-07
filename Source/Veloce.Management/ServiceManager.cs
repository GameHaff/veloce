using System;
using System.Collections.Generic;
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

namespace Veloce.Management
{
    public class WindowsServiceItem
    {
        public string ServiceName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string StatusDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Status.Equals("Running", StringComparison.OrdinalIgnoreCase) ? "실행 중" :
               Status.Equals("Stopped", StringComparison.OrdinalIgnoreCase) ? "중지됨" :
               Status.Equals("StartPending", StringComparison.OrdinalIgnoreCase) ? "시작 중" :
               Status.Equals("StopPending", StringComparison.OrdinalIgnoreCase) ? "중지 중" :
               Status.Equals("Paused", StringComparison.OrdinalIgnoreCase) ? "일시 중지됨" :
               Status.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? "알 수 없음" : Status)
            : Status;
        public string StartType { get; set; } = string.Empty;
        public string StartTypeDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (StartType.Equals("Automatic", StringComparison.OrdinalIgnoreCase) ? "자동" :
               StartType.Equals("Manual", StringComparison.OrdinalIgnoreCase) ? "수동" :
               StartType.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ? "사용 안 함" :
               StartType.Contains("Delayed", StringComparison.OrdinalIgnoreCase) ? "자동(지연 시작)" : StartType)
            : StartType;
        public ServiceRiskLevel RiskLevel { get; set; } = ServiceRiskLevel.Safe;
        public string Recommendation { get; set; } = string.Empty;
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string RecommendationText { get; set; } = string.Empty;
        public string RiskText { get; set; } = string.Empty;
        public string RecommendationCode { get; set; } = "Keep";
        public bool IsProtected => RiskLevel == ServiceRiskLevel.Protected;
        public bool IsOptimizable => !IsProtected && (RiskLevel == ServiceRiskLevel.Safe || RiskLevel == ServiceRiskLevel.LowRisk);
        public bool IsRunning => Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
        public bool HasBackup { get; set; }
        public string BackupOriginalStartType { get; set; } = string.Empty;
        public string BackupOriginalStatus { get; set; } = string.Empty;
        public bool RequiresElevation => true;
    }

    public sealed record ServiceRestoreResult(
        bool Success,
        bool ConflictDetected,
        string Message,
        string? ObservedState = null);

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
            string status = controller.Status.ToString();
            string startType = ElevatedActionExecutor.ReadServiceStartType(serviceName);
            bool canStop = controller.CanStop;
            var dependents = new List<string>();
            foreach (var dep in controller.DependentServices)
            {
                using (dep)
                {
                    if (dep.Status != ServiceControllerStatus.Stopped)
                        dependents.Add(dep.DisplayName);
                }
            }
            return (status, startType, canStop, dependents);
        }

        public void StartService(string serviceName)
        {
            using var controller = new ServiceController(serviceName);
            if (controller.Status == ServiceControllerStatus.Running || controller.Status == ServiceControllerStatus.StartPending)
                return;
            controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
        }

        public PowerBrokerActionResult ExecuteServiceAction(PowerBrokerActionItem action, bool isElevated, PowerBrokerClient brokerClient)
        {
            if (isElevated)
            {
                return ElevatedActionExecutor.ExecuteAction(0, action, _ => null);
            }

            var result = brokerClient.ExecuteBatchAsync(new[] { action }).GetAwaiter().GetResult();
            if (result.ActionResults.Count > 0)
                return result.ActionResults[0];

            return new PowerBrokerActionResult
            {
                Index = 0,
                ActionType = action.ActionType,
                Outcome = result.Outcome,
                Message = result.Message
            };
        }
    }

    public class ServiceManager
    {
        private const string BackupFileName = "services.json";
        private static readonly object BackupLock = new();

        private readonly IServiceControlBackend _backend;
        private readonly PowerBrokerClient _brokerClient;
        private readonly Func<string> _backupPathResolver;

        public ServiceManager()
            : this(new WindowsServiceControlBackend(), new PowerBrokerClient(), () => VeloceDataPaths.GetManagementBackupPath(BackupFileName))
        {
        }

        internal ServiceManager(
            IServiceControlBackend backend,
            PowerBrokerClient brokerClient,
            Func<string>? backupPathResolver = null)
        {
            _backend = backend;
            _brokerClient = brokerClient;
            _backupPathResolver = backupPathResolver ?? (() => VeloceDataPaths.GetManagementBackupPath(BackupFileName));
        }

        internal static bool IsProtectedService(string serviceName) =>
            ProtectedServicesCatalog.IsProtected(serviceName);

        public IReadOnlyList<ServiceBackupRecord> ReadBackups()
        {
            lock (BackupLock)
            {
                try
                {
                    return AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(_backupPathResolver())
                        ?? new List<ServiceBackupRecord>();
                }
                catch
                {
                    return Array.Empty<ServiceBackupRecord>();
                }
            }
        }

        public Task<List<WindowsServiceItem>> GetAllServicesAsync()
        {
            return Task.Run(() =>
            {
                var list = new List<WindowsServiceItem>();
                var backups = ReadBackups().ToDictionary(b => b.ServiceName, StringComparer.OrdinalIgnoreCase);

                try
                {
                    var services = ServiceController.GetServices();
                    foreach (var service in services)
                    {
                        using var s = service;
                        try
                        {
                            string svcName = s.ServiceName ?? "Unknown";
                            string dispName = string.Empty;
                            try { dispName = s.DisplayName ?? svcName; } catch { dispName = svcName; }

                            string status = "Unknown";
                            try { status = s.Status.ToString(); } catch { }

                            string startType = "Unknown";
                            try { startType = ElevatedActionExecutor.ReadServiceStartType(svcName); }
                            catch
                            {
                                try { startType = s.StartType.ToString(); } catch { }
                            }

                            var risk = ClassifyService(svcName);
                            var exp = ExplanationMetadataRepository.GetServiceExplanation(svcName);
                            backups.TryGetValue(svcName, out var backup);

                            list.Add(new WindowsServiceItem
                            {
                                ServiceName = svcName,
                                DisplayName = dispName,
                                Status = status,
                                StartType = startType,
                                RiskLevel = exp.IsProtected ? ServiceRiskLevel.Protected : risk,
                                Recommendation = exp.RecommendationText ?? "",
                                RoleDescription = string.IsNullOrWhiteSpace(exp.RoleDescription)
                                    ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "설명이 제공되지 않습니다." : "No description available.")
                                    : exp.RoleDescription,
                                ImpactDescription = string.IsNullOrWhiteSpace(exp.ImpactDescription)
                                    ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "알 수 없음" : "Unknown")
                                    : exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText ?? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "확인 필요" : "Needs Review"),
                                RiskText = exp.RiskText ?? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "안전" : "Safe"),
                                RecommendationCode = exp.RecommendationCode ?? "NeedsReview",
                                HasBackup = backup != null,
                                BackupOriginalStartType = backup?.OriginalStartType ?? string.Empty,
                                BackupOriginalStatus = backup?.OriginalStatus ?? string.Empty
                            });
                        }
                        catch (Exception ex)
                        {
                            Logger.Warning($"Failed to read details for a service: {ex.Message}", "ServiceManager");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Error enumerating services: {ex.Message}", "ServiceManager");
                }

                return list.OrderBy(s => s.RiskLevel).ThenBy(s => s.DisplayName).ToList();
            });
        }

        public async Task<(bool Success, string Message)> StopServiceAsync(WindowsServiceItem item)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            if (item.IsProtected || IsProtectedService(item.ServiceName) ||
                ExplanationMetadataRepository.GetServiceExplanation(item.ServiceName).IsProtected)
            {
                Logger.Warning($"Attempted to stop protected service '{item.ServiceName}'. Operation blocked.", "ServiceManager");
                return (false, isKr ? "Windows 핵심 보호 서비스는 중지할 수 없습니다." : "Cannot modify protected core Windows service");
            }

            return await Task.Run(() =>
            {
                try
                {
                    var (currentStatus, currentStartType, canStop, dependents) = _backend.InspectService(item.ServiceName);

                    bool alreadyStopped = string.Equals(currentStatus, "Stopped", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(currentStatus, "StopPending", StringComparison.OrdinalIgnoreCase);
                    bool alreadyManual = string.Equals(currentStartType, "Manual", StringComparison.OrdinalIgnoreCase);

                    if (alreadyStopped && alreadyManual)
                    {
                        item.Status = "Stopped";
                        item.StartType = "Manual";
                        return (true, isKr
                            ? $"서비스 {item.ServiceName}이(가) 이미 중지(수동) 상태입니다."
                            : $"Service {item.ServiceName} is already stopped (Manual)");
                    }

                    if (!alreadyStopped && !canStop)
                    {
                        return (false, isKr
                            ? $"정책상 서비스 {item.ServiceName}을(를) 중지할 수 없습니다."
                            : $"Service {item.ServiceName} cannot be stopped by policy");
                    }

                    if (dependents.Count != 0)
                    {
                        var services = string.Join(", ", dependents);
                        return (false, isKr
                            ? $"이 서비스에 의존하는 실행 중인 서비스가 있습니다. {services}"
                            : $"These running services depend on the selected service. {services}");
                    }

                    // Persist backup atomically BEFORE changing service start type or stopping it.
                    var backupRecord = UpsertBackupBeforeChange(new ServiceBackupRecord
                    {
                        ServiceName = item.ServiceName,
                        DisplayName = string.IsNullOrWhiteSpace(item.DisplayName) ? item.ServiceName : item.DisplayName,
                        OriginalStartType = currentStartType,
                        OriginalStatus = currentStatus,
                        TargetStartType = "Manual",
                        TargetStatus = "Stopped",
                        IsPendingOrApplied = true,
                        ChangedAtUtc = DateTime.UtcNow
                    });

                    var action = new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                        ServiceName = item.ServiceName,
                        TargetStartType = "Manual",
                        TargetStatus = "Stopped",
                        ExpectedCurrentStartType = currentStartType,
                        ExpectedCurrentStatus = currentStatus,
                        IsRestore = false
                    };

                    var execResult = _backend.ExecuteServiceAction(action, _brokerClient.IsElevatedInstance, _brokerClient);
                    var after = _backend.InspectService(item.ServiceName);
                    item.Status = after.Status;
                    item.StartType = after.StartType;

                    if (execResult.Outcome != PowerBrokerOutcome.Applied)
                    {
                        if (string.Equals(after.Status, currentStatus, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(after.StartType, currentStartType, StringComparison.OrdinalIgnoreCase))
                        {
                            RemoveBackup(item.ServiceName);
                            item.HasBackup = false;
                        }
                        else
                        {
                            UpdateObservedBackup(item.ServiceName, after.StartType, after.Status);
                            item.HasBackup = true;
                        }
                        return (false, execResult.Message);
                    }

                    UpdateObservedBackup(item.ServiceName, after.StartType, after.Status);
                    item.HasBackup = true;
                    item.BackupOriginalStartType = backupRecord.OriginalStartType;
                    item.BackupOriginalStatus = backupRecord.OriginalStatus;

                    bool stopped = string.Equals(after.Status, "Stopped", StringComparison.OrdinalIgnoreCase);
                    return (stopped, stopped
                        ? (isKr
                            ? $"서비스 {item.ServiceName}을(를) 중지하고 시작 유형을 '수동'으로 백업 전환했습니다."
                            : $"Stopped service {item.ServiceName} and switched start type to Manual (backup saved).")
                        : (isKr ? $"서비스 상태: {after.Status}" : $"Service {item.ServiceName} status is {after.Status}"));
                }
                catch (OperationCanceledException)
                {
                    return (false, isKr ? "관리자 권한 승인이 취소되었습니다." : "Administrator approval was cancelled.");
                }
                catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception w32 && w32.NativeErrorCode == 5)
                {
                    Logger.Error($"Access denied stopping {item.ServiceName}: Administrator elevation required.", "ServiceManager");
                    return (false, isKr ? "서비스를 변경하려면 관리자 권한이 필요합니다." : "Administrator permissions required to modify services");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to stop service {item.ServiceName}: {ex.Message}", "ServiceManager");
                    return (false, ex.Message);
                }
            });
        }

        public async Task<ServiceRestoreResult> RestoreServiceAsync(WindowsServiceItem item, bool forceOverwriteConflict = false)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            return await Task.Run(() =>
            {
                var backup = ReadBackups().FirstOrDefault(b =>
                    string.Equals(b.ServiceName, item.ServiceName, StringComparison.OrdinalIgnoreCase));
                if (backup == null)
                {
                    return new ServiceRestoreResult(false, false,
                        isKr ? $"서비스 {item.ServiceName}의 백업 기록이 없습니다." : $"No backup record found for {item.ServiceName}.");
                }

                try
                {
                    var (currentStatus, currentStartType, _, _) = _backend.InspectService(item.ServiceName);
                    item.Status = currentStatus;
                    item.StartType = currentStartType;

                    bool alreadyAtOriginal =
                        string.Equals(currentStartType, backup.OriginalStartType, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(currentStatus, backup.OriginalStatus, StringComparison.OrdinalIgnoreCase);

                    if (alreadyAtOriginal)
                    {
                        RemoveBackup(item.ServiceName);
                        item.HasBackup = false;
                        return new ServiceRestoreResult(true, false,
                            isKr ? $"서비스 {item.ServiceName}이(가) 이미 원래 상태입니다." : $"Service {item.ServiceName} is already at its original state.");
                    }

                    string expectedStartType = backup.ObservedStartType ?? backup.TargetStartType;
                    string expectedStatus = backup.ObservedStatus ?? backup.TargetStatus;
                    bool externalChange =
                        !string.Equals(currentStartType, expectedStartType, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(currentStatus, expectedStatus, StringComparison.OrdinalIgnoreCase);

                    string observedSummary = $"{currentStartType} / {currentStatus}";
                    if (externalChange && !forceOverwriteConflict)
                    {
                        return new ServiceRestoreResult(false, true,
                            isKr
                                ? $"서비스 {item.ServiceName}이(가) Veloce 외부에서 변경되었습니다(현재: {observedSummary}). 덮어쓰고 원래 상태({backup.OriginalStartType} / {backup.OriginalStatus})로 복원할까요?"
                                : $"Service {item.ServiceName} changed outside Veloce (current: {observedSummary}). Overwrite and restore to {backup.OriginalStartType} / {backup.OriginalStatus}?",
                            observedSummary);
                    }

                    if (forceOverwriteConflict)
                    {
                        RecordConflictApproval(item.ServiceName, currentStartType);
                    }

                    var action = new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                        ServiceName = item.ServiceName,
                        TargetStartType = backup.OriginalStartType,
                        TargetStatus = backup.OriginalStatus,
                        ExpectedCurrentStartType = currentStartType,
                        ExpectedCurrentStatus = currentStatus,
                        IsRestore = true
                    };

                    var execResult = _backend.ExecuteServiceAction(action, _brokerClient.IsElevatedInstance, _brokerClient);
                    var after = _backend.InspectService(item.ServiceName);
                    item.Status = after.Status;
                    item.StartType = after.StartType;

                    if (execResult.Outcome != PowerBrokerOutcome.Applied)
                    {
                        return new ServiceRestoreResult(false, false, execResult.Message, $"{after.StartType} / {after.Status}");
                    }

                    RemoveBackup(item.ServiceName);
                    item.HasBackup = false;
                    item.BackupOriginalStartType = string.Empty;
                    item.BackupOriginalStatus = string.Empty;

                    return new ServiceRestoreResult(true, false,
                        isKr
                            ? $"서비스 {item.ServiceName}을(를) 원래 상태({after.StartType} / {after.Status})로 복원했습니다."
                            : $"Restored service {item.ServiceName} to {after.StartType} / {after.Status}.");
                }
                catch (OperationCanceledException)
                {
                    return new ServiceRestoreResult(false, false,
                        isKr ? "관리자 권한 승인이 취소되었습니다." : "Administrator approval was cancelled.");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to restore service {item.ServiceName}: {ex.Message}", "ServiceManager");
                    return new ServiceRestoreResult(false, false, ex.Message);
                }
            });
        }

        public async Task<(bool Success, string Message)> StartServiceAsync(WindowsServiceItem item)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            return await Task.Run(() =>
            {
                try
                {
                    _backend.StartService(item.ServiceName);
                    var after = _backend.InspectService(item.ServiceName);
                    item.Status = after.Status;
                    item.StartType = after.StartType;
                    bool running = string.Equals(after.Status, "Running", StringComparison.OrdinalIgnoreCase);
                    return (running, running
                        ? (isKr ? $"서비스 {item.ServiceName}이(가) 성공적으로 시작되었습니다." : $"Service {item.ServiceName} started successfully")
                        : (isKr ? $"서비스 상태: {after.Status}" : $"Service {item.ServiceName} status is {after.Status}"));
                }
                catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception w32 && w32.NativeErrorCode == 5)
                {
                    Logger.Error($"Access denied starting {item.ServiceName}: Administrator elevation required.", "ServiceManager");
                    return (false, isKr ? "서비스를 변경하려면 관리자 권한이 필요합니다." : "Administrator permissions required to modify services");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to start service {item.ServiceName}: {ex.Message}", "ServiceManager");
                    return (false, ex.Message);
                }
            });
        }

        private ServiceBackupRecord UpsertBackupBeforeChange(ServiceBackupRecord candidate)
        {
            lock (BackupLock)
            {
                string path = _backupPathResolver();
                var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
                var existing = records.FirstOrDefault(r => string.Equals(r.ServiceName, candidate.ServiceName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    // Preserve original baseline from initial backup if not yet restored.
                    existing.TargetStartType = candidate.TargetStartType;
                    existing.TargetStatus = candidate.TargetStatus;
                    existing.IsPendingOrApplied = true;
                    existing.ChangedAtUtc = DateTime.UtcNow;
                    candidate = existing;
                }
                else
                {
                    records.Add(candidate);
                }

                AtomicFileStore.WriteJsonAtomic(path, records);
                return candidate;
            }
        }

        private void UpdateObservedBackup(string serviceName, string observedStartType, string observedStatus)
        {
            lock (BackupLock)
            {
                string path = _backupPathResolver();
                var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
                var match = records.FirstOrDefault(r => string.Equals(r.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
                if (match == null) return;
                match.ObservedStartType = observedStartType;
                match.ObservedStatus = observedStatus;
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private void RecordConflictApproval(string serviceName, string expectedCurrentStartType)
        {
            lock (BackupLock)
            {
                string path = _backupPathResolver();
                var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
                var match = records.FirstOrDefault(r => string.Equals(r.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
                if (match == null) return;
                match.LastConflictDecision = new SnapshotConflictDecision(expectedCurrentStartType, KeepCurrentValue: false, DateTime.UtcNow);
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private void RemoveBackup(string serviceName)
        {
            lock (BackupLock)
            {
                string path = _backupPathResolver();
                if (!System.IO.File.Exists(path)) return;
                var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
                records.RemoveAll(r => string.Equals(r.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private static ServiceRiskLevel ClassifyService(string name)
        {
            if (IsProtectedService(name))
                return ServiceRiskLevel.Protected;

            if (name.Equals("DiagTrack", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("dmwappushservice", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RetailDemo", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("MapsBroker", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("lfsvc", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceRiskLevel.Safe;
            }

            if (name.Equals("WSearch", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SysMain", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Fax", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceRiskLevel.LowRisk;
            }

            return ServiceRiskLevel.MediumRisk;
        }
    }
}
