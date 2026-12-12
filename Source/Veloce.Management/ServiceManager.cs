using Veloce.Core.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Localization;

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
    }

    public class ServiceManager
    {
        private static readonly HashSet<string> ProtectedCoreServices = new(StringComparer.OrdinalIgnoreCase)
        {
            "RpcSs", "RpcEptMapper", "EventLog", "EventSystem", "SENS",
            "CryptSvc", "DcomLaunch", "WinDefend", "SecurityHealthService",
            "BFE", "mpssvc", "PlugPlay", "DeviceInstall",
            "Dnscache", "Dhcp", "TrustedInstaller", "wuauserv",
            "LanmanWorkstation", "LanmanServer",
            "BrokerInfrastructure", "SystemEventsBroker", "LSM", "SamSs",
            "UserManager", "CoreMessagingRegistrar", "StateRepository",
            "Appinfo", "Power", "Schedule", "Winmgmt", "ProfSvc",
            // Anti-cheat services: disabling these breaks the games that
            // require them and can trigger anti-cheat enforcement.
            "vgk", "vgc"
        };

        internal static bool IsProtectedService(string serviceName) =>
            !string.IsNullOrWhiteSpace(serviceName) && ProtectedCoreServices.Contains(serviceName);

        public Task<List<WindowsServiceItem>> GetAllServicesAsync()
        {
            return Task.Run(() =>
            {
                var list = new List<WindowsServiceItem>();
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
                            try { startType = s.StartType.ToString(); } catch { }

                            var risk = ClassifyService(svcName);
                            var exp = ExplanationMetadataRepository.GetServiceExplanation(svcName);
                            
                            list.Add(new WindowsServiceItem
                            {
                                ServiceName = svcName,
                                DisplayName = dispName,
                                Status = status,
                                StartType = startType,
                                RiskLevel = exp.IsProtected ? ServiceRiskLevel.Protected : risk,
                                Recommendation = exp.RecommendationText ?? "",
                                RoleDescription = string.IsNullOrWhiteSpace(exp.RoleDescription) ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "설명이 제공되지 않습니다." : "No description available.") : exp.RoleDescription,
                                ImpactDescription = string.IsNullOrWhiteSpace(exp.ImpactDescription) ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "알 수 없음" : "Unknown") : exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText ?? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "확인 필요" : "Needs Review"),
                                RiskText = exp.RiskText ?? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko") ? "안전" : "Safe"),
                                RecommendationCode = exp.RecommendationCode ?? "NeedsReview"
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
            if (item.IsProtected || ProtectedCoreServices.Contains(item.ServiceName) ||
                ExplanationMetadataRepository.GetServiceExplanation(item.ServiceName).IsProtected)
            {
                Logger.Warning($"Attempted to stop protected service '{item.ServiceName}'. Operation blocked.", "ServiceManager");
                return (false, isKr ? "Windows 핵심 보호 서비스는 중지할 수 없습니다." : "Cannot modify protected core Windows service");
            }

            return await Task.Run(() =>
            {
                try
                {
                    using var controller = new ServiceController(item.ServiceName);
                    if (controller.Status == ServiceControllerStatus.Stopped || controller.Status == ServiceControllerStatus.StopPending)
                    {
                        item.Status = "Stopped";
                        return (true, isKr ? $"서비스 {item.ServiceName}이(가) 이미 중지되어 있습니다." : $"Service {item.ServiceName} is already stopped");
                    }

                    if (!controller.CanStop)
                    {
                        return (false, isKr ? $"정책상 서비스 {item.ServiceName}을(를) 중지할 수 없습니다." : $"Service {item.ServiceName} cannot be stopped by policy");
                    }

                    var activeDependents = new List<string>();
                    foreach (var dependent in controller.DependentServices)
                    {
                        using (dependent)
                        {
                            if (dependent.Status != ServiceControllerStatus.Stopped)
                                activeDependents.Add(dependent.DisplayName);
                        }
                    }
                    if (activeDependents.Count != 0)
                    {
                        var services = string.Join(", ", activeDependents);
                        return (false, isKr ? $"이 서비스에 의존하는 실행 중인 서비스가 있습니다. {services}" :
                            $"These running services depend on the selected service. {services}");
                    }

                    Logger.Info($"Stopping service: {item.ServiceName}", "ServiceManager");
                    controller.Stop(stopDependentServices: false);
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));

                    controller.Refresh();
                    item.Status = controller.Status.ToString();
                    bool stopped = controller.Status == ServiceControllerStatus.Stopped;
                    return (stopped, stopped ? (isKr ? $"서비스 {item.ServiceName}이(가) 성공적으로 중지되었습니다." : $"Service {item.ServiceName} stopped successfully") : (isKr ? $"서비스 상태: {controller.Status}" : $"Service {item.ServiceName} status is {controller.Status}"));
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

        public async Task<(bool Success, string Message)> StartServiceAsync(WindowsServiceItem item)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            return await Task.Run(() =>
            {
                try
                {
                    using var controller = new ServiceController(item.ServiceName);
                    if (controller.Status == ServiceControllerStatus.Running || controller.Status == ServiceControllerStatus.StartPending)
                    {
                        item.Status = "Running";
                        return (true, isKr ? $"서비스 {item.ServiceName}이(가) 이미 실행 중입니다." : $"Service {item.ServiceName} is already running");
                    }

                    Logger.Info($"Starting service: {item.ServiceName}", "ServiceManager");
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));

                    controller.Refresh();
                    item.Status = controller.Status.ToString();
                    bool running = controller.Status == ServiceControllerStatus.Running;
                    return (running, running ? (isKr ? $"서비스 {item.ServiceName}이(가) 성공적으로 시작되었습니다." : $"Service {item.ServiceName} started successfully") : (isKr ? $"서비스 상태: {controller.Status}" : $"Service {item.ServiceName} status is {controller.Status}"));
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

        private static ServiceRiskLevel ClassifyService(string name)
        {
            if (ProtectedCoreServices.Contains(name))
            {
                return ServiceRiskLevel.Protected;
            }

            // Safe Non-Essential Telemetry Services
            if (name.Equals("DiagTrack", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("dmwappushservice", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RetailDemo", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("MapsBroker", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("lfsvc", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceRiskLevel.Safe;
            }

            // Low Risk non-essential indexing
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
