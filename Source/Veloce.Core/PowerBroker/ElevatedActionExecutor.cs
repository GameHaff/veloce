using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using Veloce.Core.Management;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Core.PowerBroker;

internal static class ElevatedActionExecutor
{
    public static PowerBrokerActionResult ExecuteAction(int index, PowerBrokerActionItem action, Func<string, string?> readRelativeDataJson)
    {
        try
        {
            return action.ActionType switch
            {
                PowerBrokerActionType.SetPowerScheme => ExecutePowerSchemeOrCoreParking(index, action),
                PowerBrokerActionType.SetWhitelistedRegistryValue => ExecuteWhitelistedRegistry(index, action),
                PowerBrokerActionType.SetServiceStateAndStartType => ExecuteServiceChange(index, action),
                PowerBrokerActionType.SetScheduledTaskState => ExecuteScheduledTaskChange(index, action, readRelativeDataJson),
                PowerBrokerActionType.ToggleHklmStartup => ExecuteToggleHklmStartup(index, action),
                PowerBrokerActionType.CreateSystemRestorePoint => ExecuteCreateRestorePoint(index, action),
                PowerBrokerActionType.SetNetworkAdapterDns => ExecuteNetworkDnsChange(index, action),
                _ => Result(index, action.ActionType, PowerBrokerOutcome.Failed, "Unsupported action type.")
            };
        }
        catch (Exception ex) { return Result(index, action.ActionType, PowerBrokerOutcome.Failed, ex.Message); }
    }

    public static Guid GetActivePowerSchemeGuid()
    {
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try { return Marshal.PtrToStructure<Guid>(ptr); } finally { NativeMethods.LocalFree(ptr); }
        }
        return Guid.Empty;
    }

    public static List<Guid> EnumeratePowerSchemeGuids()
    {
        var list = new List<Guid>();
        uint guidSize = (uint)Marshal.SizeOf<Guid>();
        IntPtr buffer = Marshal.AllocHGlobal((int)guidSize);
        try
        {
            for (uint idx = 0; ; idx++)
            {
                uint size = guidSize;
                if (NativeMethods.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, idx, buffer, ref size) != 0 || size != guidSize) break;
                var guid = Marshal.PtrToStructure<Guid>(buffer);
                if (guid != Guid.Empty) list.Add(guid);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    private static PowerBrokerActionResult ExecutePowerSchemeOrCoreParking(int index, PowerBrokerActionItem action)
    {
        var target = action.TargetSchemeGuid;
        if (action.CoreParkingMinCoresPercent.HasValue)
        {
            int pct = action.CoreParkingMinCoresPercent.Value;
            if (pct is < 0 or > 100) return Fail(index, action, "Core parking percentage out of range.");
            Guid sub = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP, setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref target, ref sub, ref setting, (uint)pct);
            if (writeRes != 0) return Fail(index, action, $"PowerWriteACValueIndex failed with code {writeRes}.");
            if (GetActivePowerSchemeGuid() == target && NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target) is var rr && rr != 0)
                return Fail(index, action, $"PowerSetActiveScheme refresh failed with code {rr}.");
            bool ok = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref target, ref sub, ref setting, out uint actual) == 0 && actual == (uint)pct;
            return Result(index, action.ActionType, ok ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                ok ? $"Core parking set to {actual}%." : $"Failed to verify core parking ({actual}%).", actual.ToString());
        }
        uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
        Guid observed = GetActivePowerSchemeGuid();
        bool applied = setResult == 0 && observed == target;
        return Result(index, action.ActionType, applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
            applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; active scheme is {observed}.", observed.ToString());
    }

    private static PowerBrokerActionResult ExecuteWhitelistedRegistry(int index, PowerBrokerActionItem action)
    {
        bool allowed = action.IsRestore
            ? PowerBrokerRegistryWhitelist.IsAllowedForRestore(action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out var rule)
            : PowerBrokerRegistryWhitelist.IsAllowed(action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out rule);
        if (!allowed || rule == null)
            return Fail(index, action, "Registry target is not whitelisted.");
        using var key = Registry.LocalMachine.CreateSubKey(rule.SubKeyPath, writable: true) ?? throw new InvalidOperationException($"Registry key '{rule.SubKeyPath}' is unavailable.");
        if (action.DeleteValue) key.DeleteValue(rule.ValueName, throwOnMissingValue: false);
        else key.SetValue(rule.ValueName, int.Parse(action.ValueData), RegistryValueKind.DWord);
        string observed = key.GetValue(rule.ValueName) is int num ? num.ToString() : string.Empty;
        string expected = action.DeleteValue ? string.Empty : action.ValueData;
        bool verified = string.Equals(observed, expected, StringComparison.OrdinalIgnoreCase);
        return Result(index, action.ActionType, verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
            verified ? "Verified HKLM registry change." : $"Registry verification mismatch (observed '{observed}').", observed);
    }

    private static PowerBrokerActionResult ExecuteServiceChange(int index, PowerBrokerActionItem action)
    {
        if (ProtectedServicesCatalog.IsProtected(action.ServiceName)) return Fail(index, action, "Protected service cannot be modified.");
        using var controller = new ServiceController(action.ServiceName);
        if (string.Equals(action.TargetStatus, "Stopped", StringComparison.OrdinalIgnoreCase))
        {
            if (controller.Status == ServiceControllerStatus.StopPending) controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            else if (controller.Status != ServiceControllerStatus.Stopped)
            {
                if (!controller.CanStop) return Fail(index, action, $"Service '{action.ServiceName}' cannot be stopped by policy.");
                var deps = new List<string>();
                ServiceController[] depControllers = controller.DependentServices;
                try
                {
                    foreach (var d in depControllers)
                        if (d.Status != ServiceControllerStatus.Stopped) deps.Add(d.DisplayName);
                }
                finally
                {
                    foreach (var d in depControllers) { try { d.Dispose(); } catch { } }
                }
                if (deps.Count > 0) return Fail(index, action, $"Active dependent services running: {string.Join(", ", deps)}");
                controller.Stop(stopDependentServices: false);
                controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            }
        }
        ApplyServiceStartType(action.ServiceName, action.TargetStartType);
        if (string.Equals(action.TargetStatus, "Running", StringComparison.OrdinalIgnoreCase))
        {
            controller.Refresh();
            if (controller.Status == ServiceControllerStatus.StartPending) controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            else if (controller.Status == ServiceControllerStatus.Paused) { controller.Continue(); controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10)); }
            else if (controller.Status != ServiceControllerStatus.Running)
            { controller.Start(); controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10)); }
        }
        controller.Refresh();
        string observedStatus = controller.Status.ToString(), observedStart = ReadServiceStartType(action.ServiceName);
        bool verified = string.Equals(observedStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) && string.Equals(observedStart, action.TargetStartType, StringComparison.OrdinalIgnoreCase);
        return Result(index, action.ActionType, verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
            verified ? $"Service '{action.ServiceName}' updated ({observedStart}, {observedStatus})." : $"Service state mismatch (StartType={observedStart}, Status={observedStatus}).", $"{observedStart}:{observedStatus}");
    }

    internal static void ApplyServiceStartType(string serviceName, string startType)
    {
        (uint win32Type, bool? delayed) = startType.ToLowerInvariant() switch
        {
            "automaticdelayedstart" => (NativeMethods.SERVICE_AUTO_START, (bool?)true),
            "automatic" => (NativeMethods.SERVICE_AUTO_START, (bool?)false),
            "manual" => (NativeMethods.SERVICE_DEMAND_START, (bool?)false),
            "disabled" => (NativeMethods.SERVICE_DISABLED, (bool?)null),
            _ => throw new InvalidOperationException($"Unsupported service start type '{startType}'.")
        };
        IntPtr scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager failed.");
        try
        {
            IntPtr svc = NativeMethods.OpenService(scm, serviceName, NativeMethods.SERVICE_CHANGE_CONFIG);
            if (svc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenService('{serviceName}') failed.");
            try
            {
                if (!NativeMethods.ChangeServiceConfig(svc, NativeMethods.SERVICE_NO_CHANGE, win32Type, NativeMethods.SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"ChangeServiceConfig('{serviceName}') failed.");
                if (delayed.HasValue)
                {
                    var info = new NativeMethods.SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = delayed.Value };
                    if (!NativeMethods.ChangeServiceConfig2(svc, NativeMethods.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), $"ChangeServiceConfig2('{serviceName}') failed.");
                }
            }
            finally { NativeMethods.CloseServiceHandle(svc); }
        }
        finally { NativeMethods.CloseServiceHandle(scm); }
    }

    internal static string ReadServiceStartType(string serviceName)
    {
        using var controller = new ServiceController(serviceName);
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
        return controller.StartType == ServiceStartMode.Automatic && key?.GetValue("DelayedAutostart") is int d && d == 1 ? "AutomaticDelayedStart" : controller.StartType.ToString();
    }

    private static PowerBrokerActionResult ExecuteScheduledTaskChange(int index, PowerBrokerActionItem action, Func<string, string?> readRelativeDataJson)
    {
        string path = action.TaskPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(@"\", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) ||
            path.Any(char.IsControl) || path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            return Fail(index, action, "Protected or invalid scheduled task path.");
        int boundary = path.LastIndexOf('\\');
        if (boundary < 0 || boundary == path.Length - 1) return Fail(index, action, "Invalid scheduled task path.");

        TaskBackupRecord? backup = null;
        if (action.IsRestore)
        {
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            string? backupRaw = readRelativeDataJson($"TaskBackups/{hash}.json");
            backup = string.IsNullOrWhiteSpace(backupRaw) ? null : JsonSerializer.Deserialize<TaskBackupRecord>(backupRaw);
            if (backup == null) return Fail(index, action, "Scheduled task backup is missing.");
        }

        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        try
        {
            service.Connect();
            dynamic folder = service.GetFolder(boundary == 0 ? @"\" : path[..boundary]);
            try
            {
                dynamic task = folder.GetTask(path[(boundary + 1)..]);
                try
                {
                    string? resolved = task.Path as string;
                    if (string.IsNullOrWhiteSpace(resolved) || !resolved.StartsWith(@"\", StringComparison.Ordinal) ||
                        resolved.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) || !string.Equals(resolved, path, StringComparison.OrdinalIgnoreCase))
                        return Fail(index, action, "Resolved scheduled task path mismatch.");
                    if (action.IsRestore && backup != null && !XNode.DeepEquals(WithoutEnabled(backup.Xml), WithoutEnabled((string)task.Xml)))
                        return Fail(index, action, "The task definition changed outside Veloce. Current state preserved.");
                    if ((bool)task.Enabled != action.TargetEnabled) task.Enabled = action.TargetEnabled;
                    bool observed = (bool)task.Enabled, verified = observed == action.TargetEnabled;
                    return Result(index, action.ActionType, verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                        verified ? "Scheduled task state updated." : "Task Scheduler did not confirm target state.", observed.ToString());
                }
                finally { Marshal.ReleaseComObject(task); }
            }
            finally { Marshal.ReleaseComObject(folder); }
        }
        finally { Marshal.ReleaseComObject(service); }
    }

    private static XDocument WithoutEnabled(string xml)
    {
        var def = XDocument.Parse(xml);
        var root = def.Root!;
        var settings = root.Element(root.Name.Namespace + "Settings");
        if (settings != null)
        {
            settings.Element(root.Name.Namespace + "Enabled")?.Remove();
            if (!settings.HasElements && !settings.HasAttributes) settings.Remove();
        }
        return def;
    }

    private static PowerBrokerActionResult ExecuteToggleHklmStartup(int index, PowerBrokerActionItem action)
    {
        if (CatalogRepository.FindStartupEntry(action.EntryName)?.IsProtected == true)
            return Fail(index, action, "Protected startup entry cannot be modified.");
        const string runPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", disabledPath = @"SOFTWARE\Veloce\DisabledStartup";
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, action.Use32BitView ? RegistryView.Registry32 : RegistryView.Registry64);
        string srcPath = action.TargetEnabled ? disabledPath : runPath, dstPath = action.TargetEnabled ? runPath : disabledPath;
        using var srcKey = hklm.OpenSubKey(srcPath, writable: true);
        using var dstKey = hklm.CreateSubKey(dstPath, writable: true);
        if (srcKey == null || dstKey == null) return Fail(index, action, action.TargetEnabled ? "Could not open HKLM startup backup registry key." : "Could not open HKLM startup registry key.");
        object? rawVal = srcKey.GetValue(action.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (rawVal == null) return Fail(index, action, action.TargetEnabled ? $"Disabled startup entry '{action.EntryName}' was not found." : $"Startup entry '{action.EntryName}' was not found.");
        dstKey.SetValue(action.EntryName, rawVal, srcKey.GetValueKind(action.EntryName));
        srcKey.DeleteValue(action.EntryName, throwOnMissingValue: false);
        return Result(index, action.ActionType, PowerBrokerOutcome.Applied,
            action.TargetEnabled ? $"Restored HKLM startup entry '{action.EntryName}'." : $"Disabled HKLM startup entry '{action.EntryName}'.", action.TargetEnabled ? "Enabled" : "Disabled");
    }

    internal static (RestorePointOutcome Outcome, string Message) ExecuteCreateRestorePointCore(string description)
    {
        if (!OperatingSystem.IsWindows()) return (RestorePointOutcome.Unsupported, "System restore points are only supported on Windows.");
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\localhost\root\default"), new ManagementPath("SystemRestore"), null);
            using var inParams = cls.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = description; inParams["RestorePointType"] = 12; inParams["EventType"] = 100;
            using var outParams = cls.InvokeMethod("CreateRestorePoint", inParams, null);
            uint rv = outParams?["ReturnValue"] != null ? Convert.ToUInt32(outParams["ReturnValue"]) : 1u;
            return rv == 0 ? (RestorePointOutcome.Created, "System restore point created.")
                : rv == 1058 ? (RestorePointOutcome.SystemProtectionDisabled, "System Protection is disabled on the system drive.")
                : (RestorePointOutcome.Failed, $"CreateRestorePoint returned code {rv}.");
        }
        catch (COMException ex)
        {
            unchecked
            {
                if (ex.ErrorCode == (int)0x80070422 || ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase)) return (RestorePointOutcome.SystemProtectionDisabled, ex.Message);
                if (ex.ErrorCode == (int)0x800423F3 || ex.Message.Contains("frequency", StringComparison.OrdinalIgnoreCase)) return (RestorePointOutcome.FrequencyLimitReached, ex.Message);
            }
            return (RestorePointOutcome.Failed, ex.Message);
        }
        catch (ManagementException ex) { return (ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.SystemProtectionDisabled : RestorePointOutcome.Failed, ex.Message); }
        catch (Exception ex) { return (RestorePointOutcome.Failed, ex.Message); }
    }

    private static PowerBrokerActionResult ExecuteCreateRestorePoint(int index, PowerBrokerActionItem action)
    {
        var (outcome, msg) = ExecuteCreateRestorePointCore(action.RestorePointDescription);
        return Result(index, action.ActionType, outcome == RestorePointOutcome.Created ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed, msg, outcome.ToString());
    }

    private static PowerBrokerActionResult ExecuteNetworkDnsChange(int index, PowerBrokerActionItem action)
    {
        if (!Guid.TryParse(action.InterfaceGuid, out var targetGuid) || targetGuid == Guid.Empty) return Fail(index, action, "Invalid network interface GUID.");
        var iface = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => Guid.TryParse(n.Id, out var p) && p == targetGuid);
        if (iface == null) return Fail(index, action, $"Network adapter '{action.AdapterName}' was not found.");
        string adapterName = iface.Name, netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
        bool ipv4 = iface.Supports(NetworkInterfaceComponent.IPv4), ipv6 = iface.Supports(NetworkInterfaceComponent.IPv6), ipv6Applied = ApplyAdapterDnsCore(adapterName, ipv4, ipv6, action, a => RunNetsh(netsh, a));
        ClearAdapterDohSettings(targetGuid);
        if (action.UseDhcp) return Result(index, action.ActionType, PowerBrokerOutcome.Applied, $"Restored DNS on '{adapterName}' to DHCP.", "DHCP");
        if (!string.IsNullOrWhiteSpace(action.DohTemplate)) { IReadOnlyList<string> v4 = ipv4 ? action.Ipv4Servers : [], v6 = ipv6Applied ? action.Ipv6Servers : []; foreach (string s in v4.Concat(v6)) TryRunNetsh(netsh, "dns", "add", "encryption", $"server={s}", $"dohtemplate={action.DohTemplate}", "autoupgrade=yes", "udpfallback=no"); WriteAdapterDohSettings(targetGuid, v4, v6, action.DohTemplate); }
        return Result(index, action.ActionType, PowerBrokerOutcome.Applied, $"Updated DNS configuration on '{adapterName}'.", string.IsNullOrWhiteSpace(action.DnsPresetId) ? "Custom" : action.DnsPresetId);
    }

    internal static bool ApplyAdapterDnsCore(string adapterName, bool ipv4Enabled, bool ipv6Enabled, PowerBrokerActionItem action, Action<string[]> runNetsh)
    {
        if (!ipv4Enabled && !ipv6Enabled) throw new InvalidOperationException($"Adapter '{adapterName}' has neither IPv4 nor IPv6 enabled.");
        if (action.UseDhcp) { if (ipv4Enabled) runNetsh(["interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp"]); if (ipv6Enabled) runNetsh(["interface", "ipv6", "set", "dnsservers", $"name={adapterName}", "source=dhcp"]); return false; }
        if (ipv4Enabled) ApplyStaticServersCore(runNetsh, "ipv4", adapterName, action.Ipv4Servers);
        else if (action.Ipv4Servers.Count > 0 && action.Ipv6Servers.Count == 0) throw new InvalidOperationException($"IPv4 is disabled on '{adapterName}'.");
        bool ipv6Applied = false;
        if (ipv6Enabled) try { ApplyStaticServersCore(runNetsh, "ipv6", adapterName, action.Ipv6Servers); ipv6Applied = action.Ipv6Servers.Count > 0; } catch (InvalidOperationException) when (ipv4Enabled && !action.IsRestore) { ipv6Applied = false; }
        return ipv6Applied;
    }

    private static void ApplyStaticServersCore(Action<string[]> runNetsh, string family, string adapterName, IReadOnlyList<string> servers)
    {
        if (servers.Count == 0) { runNetsh(["interface", family, "set", "dnsservers", $"name={adapterName}", "source=dhcp"]); return; }
        runNetsh(["interface", family, "set", "dnsservers", $"name={adapterName}", "static", servers[0], "primary", "validate=no"]);
        for (int i = 1; i < servers.Count; i++) runNetsh(["interface", family, "add", "dnsservers", $"name={adapterName}", servers[i], $"index={i + 1}", "validate=no"]);
    }

    private static void ClearAdapterDohSettings(Guid interfaceGuid)
    { try { Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{interfaceGuid:B}\DohInterfaceSettings", throwOnMissingSubKey: false); } catch { } }

    private static void WriteAdapterDohSettings(Guid interfaceGuid, IReadOnlyList<string> ipv4, IReadOnlyList<string> ipv6, string dohTemplate)
    {
        string baseRoot = $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{interfaceGuid:B}\DohInterfaceSettings";
        foreach (string ip in ipv4) SetServerDohKeys($@"{baseRoot}\Doh\{ip}", dohTemplate);
        foreach (string ip in ipv6) SetServerDohKeys($@"{baseRoot}\Doh6\{ip}", dohTemplate);
    }

    private static void SetServerDohKeys(string path, string dohTemplate)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path, writable: true);
        if (key == null) return;
        key.SetValue("DohFlags", 1L, RegistryValueKind.QWord);
        key.SetValue("DohTemplate", dohTemplate, RegistryValueKind.String);
    }

    private static void RunNetsh(string netshPath, params string[] args)
    {
        var psi = new ProcessStartInfo { FileName = netshPath, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start netsh.exe.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(15000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            _ = stdoutTask.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
            _ = stderrTask.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
            throw new System.TimeoutException("netsh.exe timed out after 15 seconds.");
        }
        string stdout = stdoutTask.GetAwaiter().GetResult(), stderr = stderrTask.GetAwaiter().GetResult();
        if (proc.ExitCode != 0) throw new InvalidOperationException($"netsh exited with {proc.ExitCode}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
    }

    private static void TryRunNetsh(string netshPath, params string[] args) { try { RunNetsh(netshPath, args); } catch { } }
    private static PowerBrokerActionResult Fail(int index, PowerBrokerActionItem action, string msg) => Result(index, action.ActionType, PowerBrokerOutcome.Failed, msg);
    private static PowerBrokerActionResult Result(int index, PowerBrokerActionType type, PowerBrokerOutcome outcome, string msg, string observed = "") =>
        new() { Index = index, ActionType = type, Outcome = outcome, Message = msg, ObservedValue = observed };
}
