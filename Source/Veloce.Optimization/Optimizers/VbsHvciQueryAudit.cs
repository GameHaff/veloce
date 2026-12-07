using System;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    internal sealed record VbsHvciHostSnapshot(
        int? VbsRegistryEnabled,
        int? HvciRegistryEnabled,
        int? WmiVbsStatus,
        bool WmiHvciRunning);

    /// <summary>
    /// Strictly read-only security guardrail audit for VBS / HVCI (Memory Integrity).
    /// Veloce never disables or alters VBS/HVCI or core security protections.
    /// </summary>
    public sealed class VbsHvciQueryAudit : ISystemAudit
    {
        private readonly Func<VbsHvciHostSnapshot> _inspector;

        public VbsHvciQueryAudit()
            : this(InspectWindowsHost)
        {
        }

        internal VbsHvciQueryAudit(Func<VbsHvciHostSnapshot> inspector)
        {
            _inspector = inspector;
        }

        public string Id => "VbsHvci";
        public string Name => LocalizationManager.Instance["Opt_VbsHvci"];
        public string Description => LocalizationManager.Instance["Opt_VbsHvci_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public string CategoryKey => "Audit";
        public string TechnicalTarget => @"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard + WMI Win32_DeviceGuard (Read-Only)";
        public bool RequiresReboot => false;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            var snap = _inspector();
            return Task.FromResult(FormatSummary(snap));
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            var snap = _inspector();
            bool vbsActive = snap.WmiVbsStatus == 2 || snap.VbsRegistryEnabled == 1;
            bool hvciActive = snap.WmiHvciRunning || snap.HvciRegistryEnabled == 1;
            string summary = FormatSummary(snap);

            var status = vbsActive || hvciActive ? OptimizerLiveStatus.Default : OptimizerLiveStatus.Custom;
            return Task.FromResult(new OptimizerLiveState(status, summary, $"{snap.WmiVbsStatus ?? -1}:{hvciActive}"));
        }

        public Task<OptimizationResult> AuditAsync()
        {
            var sw = Stopwatch.StartNew();
            var snap = _inspector();
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);

            bool vbsActive = snap.WmiVbsStatus == 2 || snap.VbsRegistryEnabled == 1;
            bool hvciActive = snap.WmiHvciRunning || snap.HvciRegistryEnabled == 1;

            string msg = isKr
                ? $"[읽기 전용 감사] VBS: {(vbsActive ? "활성" : "비활성")}, 메모리 무결성(HVCI): {(hvciActive ? "활성" : "비활성")}. " +
                  "일부 게임 프레임에 소폭 영향을 줄 수 있으나, Riot Vanguard·FACEIT·EA Javelin 등 커널 안티치트가 요구할 수 있어 Veloce는 상태를 절대 수정하지 않습니다."
                : $"[Read-Only Audit] VBS: {(vbsActive ? "Active" : "Inactive")}, Memory Integrity (HVCI): {(hvciActive ? "Active" : "Inactive")}. " +
                  "This security feature may slightly affect game FPS in some workloads, but kernel anti-cheats (Riot Vanguard, FACEIT, EA Javelin) can require it, so Veloce never disables VBS/HVCI.";

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = "Read-Only Audit",
                TargetValue = "Security Guardrail Check",
                ActualValue = FormatSummary(snap),
                Message = msg,
                Duration = sw.Elapsed
            });
        }

        private static string FormatSummary(VbsHvciHostSnapshot snap)
        {
            bool vbsActive = snap.WmiVbsStatus == 2 || snap.VbsRegistryEnabled == 1;
            bool hvciActive = snap.WmiHvciRunning || snap.HvciRegistryEnabled == 1;
            return $"VBS: {(vbsActive ? "Active" : "Inactive")} | HVCI: {(hvciActive ? "Active" : "Inactive")}";
        }

        private static VbsHvciHostSnapshot InspectWindowsHost()
        {
            if (!OperatingSystem.IsWindows())
                return new VbsHvciHostSnapshot(null, null, null, false);

            int? vbsReg = null;
            int? hvciReg = null;
            int? wmiStatus = null;
            bool hvciRunning = false;

            try
            {
                using var dgKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard", false);
                if (dgKey?.GetValue("EnableVirtualizationBasedSecurity") is int v) vbsReg = v;
                using var hvciKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", false);
                if (hvciKey?.GetValue("Enabled") is int h) hvciReg = h;
            }
            catch { }

            try
            {
                using var searcher = new ManagementObjectSearcher(
                    @"\\.\root\Microsoft\Windows\DeviceGuard",
                    "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard");
                foreach (var obj in searcher.Get().OfType<ManagementObject>())
                {
                    if (obj["VirtualizationBasedSecurityStatus"] != null)
                        wmiStatus = Convert.ToInt32(obj["VirtualizationBasedSecurityStatus"]);
                    if (obj["SecurityServicesRunning"] is uint[] services && services.Contains(2u))
                        hvciRunning = true;
                }
            }
            catch { }

            return new VbsHvciHostSnapshot(vbsReg, hvciReg, wmiStatus, hvciRunning);
        }
    }
}
