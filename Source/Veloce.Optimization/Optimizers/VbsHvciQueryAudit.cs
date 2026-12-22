using System;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

internal sealed record VbsHvciHostSnapshot(int? VbsRegistryEnabled, int? HvciRegistryEnabled, int? WmiVbsStatus, bool WmiHvciRunning);

public sealed class VbsHvciQueryAudit : ISystemAudit
{
    private readonly Func<VbsHvciHostSnapshot> _inspector;
    public VbsHvciQueryAudit() : this(InspectWindowsHost) { }
    internal VbsHvciQueryAudit(Func<VbsHvciHostSnapshot> inspector) => _inspector = inspector;

    public string Id => "VbsHvci";
    public string Name => LocalizationManager.Instance["Opt_VbsHvci"];
    public string Description => LocalizationManager.Instance["Opt_VbsHvci_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public string CategoryKey => "Audit";
    public string TechnicalTarget => @"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard + WMI Win32_DeviceGuard (Read-Only)";
    public bool RequiresReboot => false;
    public bool IsSupported() => true;
    public Task<string> QueryCurrentValueAsync() => Task.FromResult(FormatSummary(_inspector()));

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        var snap = _inspector();
        var (vbsActive, hvciActive) = Evaluate(snap);
        return Task.FromResult(new OptimizerLiveState(vbsActive || hvciActive ? OptimizerLiveStatus.Default : OptimizerLiveStatus.Custom, FormatSummary(snap), $"{snap.WmiVbsStatus ?? -1}:{hvciActive}"));
    }

    public Task<OptimizationResult> AuditAsync()
    {
        var sw = Stopwatch.StartNew();
        var snap = _inspector();
        var (vbsActive, hvciActive) = Evaluate(snap);
        bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        string msg = isKr
            ? $"[읽기 전용 감사] VBS: {(vbsActive ? "활성" : "비활성")}, 메모리 무결성(HVCI): {(hvciActive ? "활성" : "비활성")}. 일부 게임 프레임에 소폭 영향을 줄 수 있으나, Riot Vanguard·FACEIT·EA Javelin 등 커널 안티치트가 요구할 수 있어 Veloce는 상태를 절대 수정하지 않습니다."
            : $"[Read-Only Audit] VBS: {(vbsActive ? "Active" : "Inactive")}, Memory Integrity (HVCI): {(hvciActive ? "Active" : "Inactive")}. This security feature may slightly affect game FPS in some workloads, but kernel anti-cheats (Riot Vanguard, FACEIT, EA Javelin) can require it, so Veloce never disables VBS/HVCI.";
        return Task.FromResult(new OptimizationResult
        {
            OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Success,
            BeforeValue = "Read-Only Audit", TargetValue = "Security Guardrail Check", ActualValue = FormatSummary(snap), Message = msg, Duration = sw.Elapsed
        });
    }

    private static (bool Vbs, bool Hvci) Evaluate(VbsHvciHostSnapshot s) =>
        s.WmiVbsStatus.HasValue ? (s.WmiVbsStatus.Value == 2, s.WmiHvciRunning) : (s.VbsRegistryEnabled == 1, s.HvciRegistryEnabled == 1);
    private static string FormatSummary(VbsHvciHostSnapshot snap) { var (vbs, hvci) = Evaluate(snap); return $"VBS: {(vbs ? "Active" : "Inactive")} | HVCI: {(hvci ? "Active" : "Inactive")}"; }

    private static VbsHvciHostSnapshot InspectWindowsHost()
    {
        if (!OperatingSystem.IsWindows()) return new VbsHvciHostSnapshot(null, null, null, false);
        int? vbsReg = null, hvciReg = null, wmiStatus = null;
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
            using var searcher = new ManagementObjectSearcher(@"\\.\root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard");
            using var col = searcher.Get();
            foreach (var obj in col.OfType<ManagementObject>()) using (obj)
            {
                if (obj["VirtualizationBasedSecurityStatus"] != null) wmiStatus = Convert.ToInt32(obj["VirtualizationBasedSecurityStatus"]);
                if (obj["SecurityServicesRunning"] is uint[] svcs && svcs.Contains(2u)) hvciRunning = true;
            }
        }
        catch { }
        return new VbsHvciHostSnapshot(vbsReg, hvciReg, wmiStatus, hvciRunning);
    }
}
