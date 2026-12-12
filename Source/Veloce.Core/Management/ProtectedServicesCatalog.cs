using System;
using System.Collections.Generic;

namespace Veloce.Core.Management
{
    /// <summary>
    /// Single source of truth for core Windows and security services that must never be
    /// stopped or disabled by either ServiceManager or Veloce.PowerBroker.
    /// </summary>
    public static class ProtectedServicesCatalog
    {
        public static readonly IReadOnlySet<string> ProtectedCoreServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "RpcSs", "RpcEptMapper", "EventLog", "EventSystem", "SENS",
            "CryptSvc", "DcomLaunch", "WinDefend", "SecurityHealthService",
            "WdNisSvc", "Sense", "wscsvc",
            "BFE", "mpssvc", "PlugPlay", "DeviceInstall",
            "Dnscache", "Dhcp", "TrustedInstaller", "wuauserv",
            "LanmanWorkstation", "LanmanServer",
            "BrokerInfrastructure", "SystemEventsBroker", "LSM", "SamSs",
            "UserManager", "CoreMessagingRegistrar", "StateRepository",
            "Appinfo", "Power", "Schedule", "Winmgmt", "ProfSvc",
            "UsoSvc", "WaaSMedicSvc", "NlaSvc", "netprofm", "nsi", "WinHttpAutoProxySvc",
            "vgc", "vgk", "FACEIT", "FACEITService", "EAAntiCheatService"
        };

        public static bool IsProtected(string? serviceName) =>
            !string.IsNullOrWhiteSpace(serviceName) && ProtectedCoreServices.Contains(serviceName.Trim());
    }
}
