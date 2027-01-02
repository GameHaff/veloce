using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Optimization.Optimizers;

public sealed class WindowsUpdateDriverPolicyOptimizer : HklmDwordPolicyOptimizerBase
{
    internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    internal const string ValueName = "ExcludeWUDriversInQualityUpdate";
    public override string Id => "WindowsUpdateDriverPolicy";
    public override string CategoryKey => "UpdateTelemetry";
    public override string TargetValueDisplay => "1 (Exclude GPU Drivers via WU)";
    protected override string RegPath => RegistryPath;
    protected override string ValName => ValueName;
    protected override string LocKey => "Opt_WindowsUpdateDriverPolicy";
    protected override string LocDescKey => "Opt_WindowsUpdateDriverPolicy_Desc";
    protected override string QueryOptText => "Driver Updates Excluded (1)";
    protected override string QueryDefText => "Default (Included)";
    protected override string LiveOptText => "Excluded (1)";
}

public sealed class WindowsUpdateNoAutoRebootOptimizer : HklmDwordPolicyOptimizerBase
{
    internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
    internal const string ValueName = "NoAutoRebootWithLoggedOnUsers";
    public override string Id => "WindowsUpdateNoAutoReboot";
    public override string CategoryKey => "UpdateTelemetry";
    public override string TargetValueDisplay => "1 (No Auto-Reboot While Logged On)";
    protected override string RegPath => RegistryPath;
    protected override string ValName => ValueName;
    protected override string LocKey => "Opt_WindowsUpdateNoAutoReboot";
    protected override string LocDescKey => "Opt_WindowsUpdateNoAutoReboot_Desc";
    protected override string QueryOptText => "Auto-Reboot Prevented (1)";
    protected override string QueryDefText => "Default";
    protected override string LiveOptText => "Protected (1)";
}

public sealed class OsTelemetryPolicyOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
{
    internal const string DataCollectionPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection";
    internal const string AllowTelemetryValue = "AllowTelemetry";
    internal const int MinimumSupportedTelemetryLevel = 1; // Never set 0.
    internal const string ContentDeliveryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    internal static readonly string[] ContentDeliveryFlags =
    [
        "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled",
        "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled",
        "RotatingLockScreenOverlayEnabled", "SystemPaneSuggestionsEnabled"
    ];

    public string Id => "OsTelemetryPolicy";
    public string Name => LocalizationManager.Instance["Opt_OsTelemetryPolicy"];
    public string Description => LocalizationManager.Instance["Opt_OsTelemetryPolicy_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "UpdateTelemetry";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => $@"HKLM\{DataCollectionPath}\{AllowTelemetryValue}=1 + HKCU\...\ContentDeliveryManager (6 flags=0)";
    public string TargetValueDisplay => "AllowTelemetry=1 (Min Supported) & Suggestions=0";
    public bool IsSupported() => true;

    private static (string Tel, int OffFlags) ReadTelemetryState() => (
        RegistryDwordChange.Read(Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue),
        ContentDeliveryFlags.Count(f => RegistryDwordChange.Read(Registry.CurrentUser, ContentDeliveryPath, f) == "0"));

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(true, "", () =>
    {
        var (tel, offFlags) = ReadTelemetryState();
        return $"AllowTelemetry: {(string.IsNullOrEmpty(tel) ? "Default" : tel)}, Ads/Tips Off: {offFlags}/{ContentDeliveryFlags.Length}";
    });

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        try
        {
            var (tel, offFlags) = ReadTelemetryState();
            return Task.FromResult(tel == "1" && offFlags == ContentDeliveryFlags.Length
                ? new OptimizerLiveState(OptimizerLiveStatus.Optimized, $"AllowTelemetry=1 · {offFlags}/6 Off", "1,6/6")
                : string.IsNullOrEmpty(tel) && offFlags == 0
                    ? new OptimizerLiveState(OptimizerLiveStatus.Default, "Default", "Default")
                    : new OptimizerLiveState(OptimizerLiveStatus.Custom, $"Tel={(string.IsNullOrEmpty(tel) ? "Default" : tel)} · {offFlags}/6", $"{tel},{offFlags}"));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public bool HasPendingLocalChanges() { try { return ContentDeliveryFlags.Any(f => RegistryDwordChange.Read(Registry.CurrentUser, ContentDeliveryPath, f) != "0"); } catch { return false; } }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var currentTel = RegistryDwordChange.Read(Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue);
        OptimizationResult hklmResult = currentTel == "0"
            ? RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "AllowTelemetry is already set to 0 (Security); preserved.")
            : await RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue, MinimumSupportedTelemetryLevel).ConfigureAwait(false);
        return hklmResult.Status == OptimizerStatus.Failed ? hklmResult : CombineWithContentDelivery(snapshot, hklmResult, includeValues: true);
    }

    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile) =>
        RegistryDwordChange.Read(Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue) == "0"
            ? Array.Empty<PreparedBrokerChange>()
            : RegistryDwordChange.PrepareSingleHklm(this, true, snapshot, DataCollectionPath, AllowTelemetryValue, MinimumSupportedTelemetryLevel);

    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults)
    {
        var hklmResult = prepared.Count > 0 ? RegistryDwordChange.FinalizeSingleHklm(this, DataCollectionPath, AllowTelemetryValue, prepared, actionResults) : RegistryDwordChange.Result(this, OptimizerStatus.Skipped, string.Empty);
        return hklmResult.Status == OptimizerStatus.Failed ? hklmResult : CombineWithContentDelivery(snapshot, hklmResult, includeValues: false);
    }

    private OptimizationResult CombineWithContentDelivery(SnapshotRecord snapshot, OptimizationResult hklmResult, bool includeValues)
    {
        bool anyHkcu = false;
        foreach (string flag in ContentDeliveryFlags)
        {
            var r = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, ContentDeliveryPath, flag, 0);
            if (r.Status == OptimizerStatus.Failed) return r;
            if (r.Status == OptimizerStatus.Success) anyHkcu = true;
        }
        bool anyApplied = hklmResult.Status == OptimizerStatus.Success || anyHkcu;
        return RegistryDwordChange.Result(this, anyApplied ? OptimizerStatus.Success : OptimizerStatus.Skipped,
            anyApplied ? "Applied OS minimal diagnostic policy (1) and disabled consumer suggestions." : "OS telemetry and suggestion settings already match the target.",
            before: includeValues ? hklmResult.BeforeValue : null, target: includeValues ? "AllowTelemetry=1, Ads/Tips=0" : null, actual: includeValues ? "AllowTelemetry=1, Ads/Tips=0" : null);
    }

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item) =>
        string.Equals(item.TargetName, AllowTelemetryValue, StringComparison.OrdinalIgnoreCase)
            ? RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue, item)
            : ContentDeliveryFlags.FirstOrDefault(f => string.Equals(f, item.TargetName, StringComparison.OrdinalIgnoreCase)) is { } flag
                ? RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.CurrentUser, ContentDeliveryPath, flag, item)
                : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"Unknown telemetry snapshot target '{item.TargetName}'."));

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
            "No telemetry changes require restoration.", "Restored OS telemetry and suggestion policies.", "Original telemetry settings already present.");
}

internal sealed record NvidiaTelemetryHostTargets(bool ServiceExists, string ServiceStartType, string ServiceStatus, IReadOnlyList<(string Path, bool Enabled, string Xml)> Tasks);

internal interface INvidiaTelemetryBackend
{
    NvidiaTelemetryHostTargets InspectHost();
    PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action);
}

internal sealed class WindowsNvidiaTelemetryBackend : INvidiaTelemetryBackend
{
    public NvidiaTelemetryHostTargets InspectHost()
    {
        if (!OperatingSystem.IsWindows()) return new NvidiaTelemetryHostTargets(false, string.Empty, string.Empty, Array.Empty<(string, bool, string)>());
        bool exists = false;
        string start = string.Empty, status = string.Empty;
        try
        {
            var allServices = ServiceController.GetServices();
            try
            {
                var svc = allServices.FirstOrDefault(s => string.Equals(s.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase));
                if (svc != null) { exists = true; status = svc.Status.ToString(); start = ElevatedActionExecutor.ReadServiceStartType("NvTelemetryContainer"); }
            }
            finally { foreach (var s in allServices) s.Dispose(); }
        }
        catch { }
        var tasks = new List<(string Path, bool Enabled, string Xml)>();
        try
        {
            if (Type.GetTypeFromProgID("Schedule.Service") is { } st)
            {
                dynamic sched = Activator.CreateInstance(st)!;
                try { sched.Connect(); CollectNvidiaTasks(sched.GetFolder("\\"), tasks); } finally { Marshal.ReleaseComObject(sched); }
            }
        }
        catch { }
        return new NvidiaTelemetryHostTargets(exists, start, status, tasks);
    }

    private static void CollectNvidiaTasks(dynamic folder, List<(string Path, bool Enabled, string Xml)> result)
    {
        try
        {
            string? folderPath = null;
            try { folderPath = folder.Path as string; } catch { }
            if (folderPath != null && (folderPath.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase) || folderPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)))
                return;
            try
            {
                dynamic tasks = folder.GetTasks(0);
                try
                {
                    for (int i = 1; i <= (int)tasks.Count; i++)
                    {
                        try
                        {
                            dynamic task = tasks.Item(i);
                            try
                            {
                                string path = task.Path, leaf = path[(path.LastIndexOf('\\') + 1)..];
                                if (!path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && (leaf.StartsWith("NvTmRep_", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("NvTmMon_", StringComparison.OrdinalIgnoreCase)))
                                    result.Add((path, (bool)task.Enabled, (string)task.Xml));
                            }
                            finally { Marshal.ReleaseComObject(task); }
                        }
                        catch { }
                    }
                }
                finally { Marshal.ReleaseComObject(tasks); }
            }
            catch { }
            try
            {
                dynamic folders = folder.GetFolders(0);
                try
                {
                    for (int i = 1; i <= (int)folders.Count; i++)
                    {
                        try { CollectNvidiaTasks(folders.Item(i), result); } catch { }
                    }
                }
                finally { Marshal.ReleaseComObject(folders); }
            }
            catch { }
        }
        finally { Marshal.ReleaseComObject(folder); }
    }

    public PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action)
    {
        if (PowerBrokerClient.IsElevated())
            return ElevatedActionExecutor.ExecuteAction(0, action, rel => { string p = Path.Combine(VeloceDataPaths.GetBaseDirectory(), rel.Replace('/', Path.DirectorySeparatorChar)); return File.Exists(p) ? File.ReadAllText(p) : null; });
        var result = new PowerBrokerClient().ExecuteBatchAsync([action]).GetAwaiter().GetResult();
        return result.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult { Outcome = result.Outcome, Message = result.Message };
    }
}

public sealed class NvidiaTelemetryOptimizer : IOptimizer
{
    private readonly INvidiaTelemetryBackend _backend;
    public NvidiaTelemetryOptimizer() : this(new WindowsNvidiaTelemetryBackend()) { }
    internal NvidiaTelemetryOptimizer(INvidiaTelemetryBackend backend) => _backend = backend;

    public string Id => "NvidiaTelemetry";
    public string Name => LocalizationManager.Instance["Opt_NvidiaTelemetry"];
    public string Description => LocalizationManager.Instance["Opt_NvidiaTelemetry_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "UpdateTelemetry";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => @"NvTelemetryContainer service (Manual) + \NvTmRep_* / \NvTmMon_* scheduled tasks";
    public string TargetValueDisplay => "NVIDIA Telemetry Service & Tasks Disabled";

    public bool IsSupported() => _backend.InspectHost() is var t && (t.ServiceExists || t.Tasks.Count > 0);
    private static bool IsServiceDisabledTarget(NvidiaTelemetryHostTargets t) => !t.ServiceExists ||
        ((string.Equals(t.ServiceStartType, "Manual", StringComparison.OrdinalIgnoreCase) || string.Equals(t.ServiceStartType, "Disabled", StringComparison.OrdinalIgnoreCase)) &&
         string.Equals(t.ServiceStatus, "Stopped", StringComparison.OrdinalIgnoreCase));

    public Task<string> QueryCurrentValueAsync()
    {
        var t = _backend.InspectHost();
        return Task.FromResult(!t.ServiceExists && t.Tasks.Count == 0 ? "Not Installed" : $"Service: {(t.ServiceExists ? $"{t.ServiceStartType}/{t.ServiceStatus}" : "Absent")} | Tasks Active: {t.Tasks.Count(x => x.Enabled)}/{t.Tasks.Count}");
    }

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        var t = _backend.InspectHost();
        if (!t.ServiceExists && t.Tasks.Count == 0) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "NVIDIA Telemetry Absent"));
        bool svcOpt = IsServiceDisabledTarget(t);
        int enabled = t.Tasks.Count(x => x.Enabled);
        string display = t.ServiceExists ? $"Svc={t.ServiceStartType}/{t.ServiceStatus}, Tasks={enabled}/{t.Tasks.Count}" : $"Tasks={enabled}/{t.Tasks.Count}";
        return Task.FromResult(new OptimizerLiveState(svcOpt && enabled == 0 ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default, display, svcOpt && enabled == 0 ? "Disabled" : "Active"));
    }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var targets = _backend.InspectHost();
        if (!targets.ServiceExists && targets.Tasks.Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Unsupported, "NVIDIA Telemetry service and scheduled tasks were not found.");
        return await Task.Run(() =>
        {
            int changed = 0;
            if (!IsServiceDisabledTarget(targets))
            {
                string beforeSvc = $"{targets.ServiceStartType}/{targets.ServiceStatus}";
                var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = "Service:NvTelemetryContainer", BeforeValue = beforeSvc, TargetValue = "Manual/Stopped" });
                bool hadSvcBackup = false;
                try
                {
                    UpdateServiceBackups(list =>
                    {
                        if (list.FirstOrDefault(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)) is { } ex) { hadSvcBackup = true; ex.TargetStartType = "Manual"; ex.TargetStatus = "Stopped"; ex.IsPendingOrApplied = true; ex.ChangedAtUtc = DateTime.UtcNow; }
                        else list.Add(new ServiceBackupRecord { ServiceName = "NvTelemetryContainer", DisplayName = "NVIDIA Telemetry Container", OriginalStartType = targets.ServiceStartType, OriginalStatus = targets.ServiceStatus, TargetStartType = "Manual", TargetStatus = "Stopped", IsPendingOrApplied = true, ChangedAtUtc = DateTime.UtcNow });
                    });
                }
                catch { item.RecordObservedValue(beforeSvc, false); throw; }
                PowerBrokerActionResult res;
                try { res = _backend.ExecuteAction(new PowerBrokerActionItem { ActionType = PowerBrokerActionType.SetServiceStateAndStartType, ServiceName = "NvTelemetryContainer", TargetStartType = "Manual", TargetStatus = "Stopped", ExpectedCurrentStartType = targets.ServiceStartType, ExpectedCurrentStatus = targets.ServiceStatus }); }
                catch (Exception ex)
                {
                    var liveAfter = _backend.InspectHost();
                    string obs = liveAfter.ServiceExists ? $"{liveAfter.ServiceStartType}/{liveAfter.ServiceStatus}" : beforeSvc;
                    item.RecordObservedValue(obs, false);
                    if (!hadSvcBackup && (ex is OperationCanceledException || string.Equals(obs, beforeSvc, StringComparison.OrdinalIgnoreCase)))
                        UpdateServiceBackups(l => l.RemoveAll(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)));
                    throw;
                }
                if (res.Outcome != PowerBrokerOutcome.Applied)
                {
                    var liveAfter = _backend.InspectHost();
                    string obs = liveAfter.ServiceExists ? $"{liveAfter.ServiceStartType}/{liveAfter.ServiceStatus}" : beforeSvc;
                    item.RecordObservedValue(obs, false);
                    if (!hadSvcBackup && string.Equals(obs, beforeSvc, StringComparison.OrdinalIgnoreCase))
                        UpdateServiceBackups(l => l.RemoveAll(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)));
                    return RegistryDwordChange.Result(this, OptimizerStatus.Failed, res.Message);
                }
                UpdateServiceBackups(list => { if (list.FirstOrDefault(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)) is { } m) { m.ObservedStartType = "Manual"; m.ObservedStatus = "Stopped"; } });
                item.RecordObservedValue("Manual/Stopped", true);
                changed++;
            }
            foreach (var (taskPath, enabled, xml) in targets.Tasks.Where(t => t.Enabled))
            {
                var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = $"Task:{taskPath}", BeforeValue = "Enabled", TargetValue = "Disabled" });
                bool hadTaskBackup = File.Exists(TaskBackupPath(taskPath));
                try { UpsertTaskBackupAndIntent(taskPath, enabled, xml, targetEnabled: false); }
                catch { item.RecordObservedValue("Enabled", false); ClearTaskIntent(taskPath); throw; }
                PowerBrokerActionResult res;
                try { res = _backend.ExecuteAction(new PowerBrokerActionItem { ActionType = PowerBrokerActionType.SetScheduledTaskState, TaskPath = taskPath, TargetEnabled = false }); }
                catch (Exception ex)
                {
                    var liveTask = _backend.InspectHost().Tasks.FirstOrDefault(t => string.Equals(t.Path, taskPath, StringComparison.OrdinalIgnoreCase));
                    string obs = string.IsNullOrEmpty(liveTask.Path) ? "Enabled" : (liveTask.Enabled ? "Enabled" : "Disabled");
                    item.RecordObservedValue(obs, false);
                    if (!hadTaskBackup && (ex is OperationCanceledException || obs == "Enabled")) DeleteTaskBackup(taskPath);
                    throw;
                }
                finally { ClearTaskIntent(taskPath); }
                if (res.Outcome != PowerBrokerOutcome.Applied)
                {
                    var liveTask = _backend.InspectHost().Tasks.FirstOrDefault(t => string.Equals(t.Path, taskPath, StringComparison.OrdinalIgnoreCase));
                    string obs = string.IsNullOrEmpty(liveTask.Path) ? "Enabled" : (liveTask.Enabled ? "Enabled" : "Disabled");
                    item.RecordObservedValue(obs, false);
                    if (!hadTaskBackup && obs == "Enabled") DeleteTaskBackup(taskPath);
                    return RegistryDwordChange.Result(this, OptimizerStatus.Failed, res.Message);
                }
                item.RecordObservedValue("Disabled", true);
                changed++;
            }
            return RegistryDwordChange.Result(this, changed > 0 ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                changed > 0 ? $"Reversibly disabled {changed} NVIDIA Telemetry target(s)." : "NVIDIA Telemetry components are already disabled.");
        }).ConfigureAwait(false);
    }

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
    {
        if (!item.NeedsRestore) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No NVIDIA telemetry change requires restoration."));
        var targets = _backend.InspectHost();
        if (string.Equals(item.TargetName, "Service:NvTelemetryContainer", StringComparison.OrdinalIgnoreCase))
        {
            if (!targets.ServiceExists) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "NvTelemetryContainer service is no longer present.", alreadySatisfied: true));
            string[] beforeParts = item.BeforeValue.Split('/');
            if (beforeParts.Length != 2) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Corrupt NvTelemetryContainer snapshot value."));
            string current = $"{targets.ServiceStartType}/{targets.ServiceStatus}";
            if (string.Equals(current, item.BeforeValue, StringComparison.OrdinalIgnoreCase)) { UpdateServiceBackups(l => l.RemoveAll(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase))); return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "NvTelemetryContainer is already at its original state.", alreadySatisfied: true)); }
            if (RestoreValueGuard.Check(this, item, current) is { } guarded) return Task.FromResult(guarded);
            if (item.LastConflictDecision is { KeepCurrentValue: false } dec)
                UpdateServiceBackups(l => { if (l.FirstOrDefault(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)) is { } b) b.LastConflictDecision = new(targets.ServiceStartType, false, dec.RequestedAt); });
            var res = _backend.ExecuteAction(new PowerBrokerActionItem { ActionType = PowerBrokerActionType.SetServiceStateAndStartType, ServiceName = "NvTelemetryContainer", TargetStartType = beforeParts[0], TargetStatus = beforeParts[1], ExpectedCurrentStartType = targets.ServiceStartType, ExpectedCurrentStatus = targets.ServiceStatus, IsRestore = true });
            if (res.Outcome != PowerBrokerOutcome.Applied) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, res.Message));
            UpdateServiceBackups(l => l.RemoveAll(r => string.Equals(r.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase)));
            return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Success, $"Restored NvTelemetryContainer to {item.BeforeValue}."));
        }
        if (item.TargetName.StartsWith("Task:", StringComparison.OrdinalIgnoreCase))
        {
            string taskPath = item.TargetName["Task:".Length..];
            var liveTask = targets.Tasks.FirstOrDefault(t => string.Equals(t.Path, taskPath, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(liveTask.Path)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, $"Task '{taskPath}' is no longer present.", alreadySatisfied: true));
            string observed = liveTask.Enabled ? "Enabled" : "Disabled";
            if (string.Equals(observed, item.BeforeValue, StringComparison.OrdinalIgnoreCase)) { DeleteTaskBackup(taskPath); return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, $"Task '{taskPath}' is already at its original state.", alreadySatisfied: true)); }
            if (RestoreValueGuard.Check(this, item, observed) is { } guarded) return Task.FromResult(guarded);
            var res = _backend.ExecuteAction(new PowerBrokerActionItem { ActionType = PowerBrokerActionType.SetScheduledTaskState, TaskPath = taskPath, TargetEnabled = string.Equals(item.BeforeValue, "Enabled", StringComparison.OrdinalIgnoreCase), IsRestore = true });
            if (res.Outcome != PowerBrokerOutcome.Applied) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, res.Message));
            DeleteTaskBackup(taskPath);
            return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Success, $"Restored scheduled task '{taskPath}'."));
        }
        return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"Unknown NVIDIA telemetry snapshot item '{item.TargetName}'."));
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
            "No NVIDIA telemetry changes require restoration.", "Restored NVIDIA telemetry targets.", "Original NVIDIA telemetry states already active.");

    private static List<T> SafeReadJsonList<T>(string path) { try { return AtomicFileStore.ReadJsonOrDefault<List<T>>(path) ?? []; } catch { return []; } }

    private static void UpdateServiceBackups(Action<List<ServiceBackupRecord>> mutate)
    {
        string path = VeloceDataPaths.GetManagementBackupPath("services.json");
        var records = SafeReadJsonList<ServiceBackupRecord>(path);
        mutate(records);
        AtomicFileStore.WriteJsonAtomic(path, records);
    }

    private static string TaskBackupPath(string taskPath) => Path.Combine(VeloceDataPaths.TaskBackupsDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(taskPath.ToUpperInvariant()))) + ".json");

    private static void UpsertTaskBackupAndIntent(string taskPath, bool originalEnabled, string xml, bool targetEnabled)
    {
        string backupFile = TaskBackupPath(taskPath);
        if (!File.Exists(backupFile)) AtomicFileStore.WriteJsonAtomic(backupFile, new TaskBackupRecord(taskPath, originalEnabled, xml));
        UpdateIntents(taskPath, i => i.Add(new TaskIntentRecord { Path = taskPath, TargetEnabled = targetEnabled, IsRestore = false, RequestedAtUtc = DateTime.UtcNow }));
    }

    private static void ClearTaskIntent(string taskPath) { try { if (File.Exists(VeloceDataPaths.GetManagementBackupPath("task-intents.json"))) UpdateIntents(taskPath, _ => { }); } catch { } }

    private static void UpdateIntents(string taskPath, Action<List<TaskIntentRecord>> append)
    {
        string intentPath = VeloceDataPaths.GetManagementBackupPath("task-intents.json");
        var intents = SafeReadJsonList<TaskIntentRecord>(intentPath);
        intents.RemoveAll(i => string.Equals(i.Path, taskPath, StringComparison.OrdinalIgnoreCase));
        append(intents);
        AtomicFileStore.WriteJsonAtomic(intentPath, intents);
    }

    private static void DeleteTaskBackup(string taskPath) { try { string f = TaskBackupPath(taskPath); if (File.Exists(f)) File.Delete(f); } catch { } }
}
