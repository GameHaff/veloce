using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using Veloce.Core.Management;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Core.PowerBroker
{
    internal static class ElevatedActionExecutor
    {
        public static PowerBrokerActionResult ExecuteAction(
            int index,
            PowerBrokerActionItem action,
            Func<string, string?> readRelativeDataJson)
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
                    _ => FailResult(index, action.ActionType, "Unsupported action type.")
                };
            }
            catch (Exception ex)
            {
                return FailResult(index, action.ActionType, ex.Message);
            }
        }

        public static Guid GetActivePowerSchemeGuid()
        {
            if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try { return Marshal.PtrToStructure<Guid>(ptr); }
                finally { NativeMethods.LocalFree(ptr); }
            }
            return Guid.Empty;
        }

        public static List<Guid> EnumeratePowerSchemeGuids()
        {
            var list = new List<Guid>();
            const uint accessScheme = 16;
            uint guidSize = (uint)Marshal.SizeOf<Guid>();
            IntPtr buffer = Marshal.AllocHGlobal((int)guidSize);
            try
            {
                for (uint idx = 0; ; idx++)
                {
                    uint size = guidSize;
                    if (NativeMethods.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, accessScheme, idx, buffer, ref size) != 0 || size != guidSize)
                        break;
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
                if (pct < 0 || pct > 100)
                    return FailResult(index, action.ActionType, "Core parking percentage out of range.");

                Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref target, ref subGroup, ref setting, (uint)pct);
                if (writeRes != 0)
                    return FailResult(index, action.ActionType, $"PowerWriteACValueIndex failed with code {writeRes}.");

                Guid active = GetActivePowerSchemeGuid();
                if (active == target)
                {
                    uint refreshRes = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
                    if (refreshRes != 0)
                        return FailResult(index, action.ActionType, $"PowerSetActiveScheme refresh failed with code {refreshRes}.");
                }

                uint readRes = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref target, ref subGroup, ref setting, out uint actual);
                bool verified = readRes == 0 && actual == (uint)pct;
                return new PowerBrokerActionResult
                {
                    Index = index,
                    ActionType = action.ActionType,
                    Outcome = verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    ObservedValue = actual.ToString(),
                    Message = verified ? $"Core parking set to {actual}%." : $"Failed to verify core parking ({actual}%)."
                };
            }

            uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
            Guid observed = GetActivePowerSchemeGuid();
            bool applied = setResult == 0 && observed == target;
            return new PowerBrokerActionResult
            {
                Index = index,
                ActionType = action.ActionType,
                Outcome = applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                ObservedValue = observed.ToString(),
                Message = applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; active scheme is {observed}."
            };
        }

        private static PowerBrokerActionResult ExecuteWhitelistedRegistry(int index, PowerBrokerActionItem action)
        {
            if (!PowerBrokerRegistryWhitelist.IsAllowed(
                    action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out var rule) ||
                rule == null)
                return FailResult(index, action.ActionType, "Registry target is not whitelisted.");

            using var key = Registry.LocalMachine.CreateSubKey(rule.SubKeyPath, writable: true)
                ?? throw new InvalidOperationException($"Registry key '{rule.SubKeyPath}' is unavailable.");

            if (action.DeleteValue)
            {
                key.DeleteValue(rule.ValueName, throwOnMissingValue: false);
            }
            else
            {
                int number = int.Parse(action.ValueData);
                key.SetValue(rule.ValueName, number, RegistryValueKind.DWord);
            }

            object? observedRaw = key.GetValue(rule.ValueName);
            string observed = observedRaw is int num ? num.ToString() : string.Empty;
            string expected = action.DeleteValue ? string.Empty : action.ValueData;
            bool verified = string.Equals(observed, expected, StringComparison.OrdinalIgnoreCase);

            return new PowerBrokerActionResult
            {
                Index = index,
                ActionType = action.ActionType,
                Outcome = verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                ObservedValue = observed,
                Message = verified ? "Verified HKLM registry change." : $"Registry verification mismatch (observed '{observed}')."
            };
        }

        private static PowerBrokerActionResult ExecuteServiceChange(int index, PowerBrokerActionItem action)
        {
            if (ProtectedServicesCatalog.IsProtected(action.ServiceName))
                return FailResult(index, action.ActionType, "Protected service cannot be modified.");

            using var controller = new ServiceController(action.ServiceName);

            if (string.Equals(action.TargetStatus, "Stopped", StringComparison.OrdinalIgnoreCase) &&
                controller.Status != ServiceControllerStatus.Stopped &&
                controller.Status != ServiceControllerStatus.StopPending)
            {
                if (!controller.CanStop)
                    return FailResult(index, action.ActionType, $"Service '{action.ServiceName}' cannot be stopped by policy.");

                var activeDependents = new List<string>();
                foreach (var dependent in controller.DependentServices)
                {
                    using (dependent)
                    {
                        if (dependent.Status != ServiceControllerStatus.Stopped)
                            activeDependents.Add(dependent.DisplayName);
                    }
                }
                if (activeDependents.Count > 0)
                    return FailResult(index, action.ActionType, $"Active dependent services running: {string.Join(", ", activeDependents)}");

                controller.Stop(stopDependentServices: false);
                controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            }

            ApplyServiceStartType(action.ServiceName, action.TargetStartType);

            if (string.Equals(action.TargetStatus, "Running", StringComparison.OrdinalIgnoreCase))
            {
                controller.Refresh();
                if (controller.Status != ServiceControllerStatus.Running &&
                    controller.Status != ServiceControllerStatus.StartPending)
                {
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                }
            }

            controller.Refresh();
            string observedStatus = controller.Status.ToString();
            string observedStartType = ReadServiceStartType(action.ServiceName);
            bool verified =
                string.Equals(observedStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(observedStartType, action.TargetStartType, StringComparison.OrdinalIgnoreCase);

            return new PowerBrokerActionResult
            {
                Index = index,
                ActionType = action.ActionType,
                Outcome = verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                ObservedValue = $"{observedStartType}:{observedStatus}",
                Message = verified
                    ? $"Service '{action.ServiceName}' updated ({observedStartType}, {observedStatus})."
                    : $"Service state mismatch (StartType={observedStartType}, Status={observedStatus})."
            };
        }

        internal static void ApplyServiceStartType(string serviceName, string startType)
        {
            uint win32StartType;
            bool? delayed = null;
            if (string.Equals(startType, "AutomaticDelayedStart", StringComparison.OrdinalIgnoreCase))
            {
                win32StartType = NativeMethods.SERVICE_AUTO_START;
                delayed = true;
            }
            else if (string.Equals(startType, "Automatic", StringComparison.OrdinalIgnoreCase))
            {
                win32StartType = NativeMethods.SERVICE_AUTO_START;
                delayed = false;
            }
            else if (string.Equals(startType, "Manual", StringComparison.OrdinalIgnoreCase))
            {
                win32StartType = NativeMethods.SERVICE_DEMAND_START;
                delayed = false;
            }
            else if (string.Equals(startType, "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                win32StartType = NativeMethods.SERVICE_DISABLED;
            }
            else
            {
                throw new InvalidOperationException($"Unsupported service start type '{startType}'.");
            }

            IntPtr scManager = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
            if (scManager == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager failed.");
            try
            {
                IntPtr service = NativeMethods.OpenService(scManager, serviceName, NativeMethods.SERVICE_CHANGE_CONFIG);
                if (service == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenService('{serviceName}') failed.");
                try
                {
                    if (!NativeMethods.ChangeServiceConfig(
                            service,
                            NativeMethods.SERVICE_NO_CHANGE,
                            win32StartType,
                            NativeMethods.SERVICE_NO_CHANGE,
                            null, null, IntPtr.Zero, null, null, null, null))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), $"ChangeServiceConfig('{serviceName}') failed.");
                    }

                    if (delayed.HasValue)
                    {
                        var info = new NativeMethods.SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = delayed.Value };
                        NativeMethods.ChangeServiceConfig2(service, NativeMethods.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info);
                    }
                }
                finally
                {
                    NativeMethods.CloseServiceHandle(service);
                }
            }
            finally
            {
                NativeMethods.CloseServiceHandle(scManager);
            }
        }

        internal static string ReadServiceStartType(string serviceName)
        {
            using var controller = new ServiceController(serviceName);
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            bool isDelayed = key?.GetValue("DelayedAutostart") is int d && d == 1;
            if (controller.StartType == ServiceStartMode.Automatic && isDelayed)
                return "AutomaticDelayedStart";
            return controller.StartType.ToString();
        }

        private static PowerBrokerActionResult ExecuteScheduledTaskChange(
            int index,
            PowerBrokerActionItem action,
            Func<string, string?> readRelativeDataJson)
        {
            string path = action.TaskPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(path) ||
                !path.StartsWith(@"\", StringComparison.Ordinal) ||
                path.Contains("..", StringComparison.Ordinal) ||
                path.Any(char.IsControl) ||
                path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                return FailResult(index, action.ActionType, "Protected or invalid scheduled task path.");

            int boundary = path.LastIndexOf('\\');
            if (boundary < 0 || boundary == path.Length - 1)
                return FailResult(index, action.ActionType, "Invalid scheduled task path.");

            TaskBackupRecord? backup = null;
            if (action.IsRestore)
            {
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
                string? backupRaw = readRelativeDataJson($"TaskBackups/{hash}.json");
                backup = string.IsNullOrWhiteSpace(backupRaw) ? null : JsonSerializer.Deserialize<TaskBackupRecord>(backupRaw);
                if (backup == null)
                    return FailResult(index, action.ActionType, "Scheduled task backup is missing.");
            }

            Type serviceType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            dynamic service = Activator.CreateInstance(serviceType)!;
            try
            {
                service.Connect();
                dynamic folder = service.GetFolder(boundary == 0 ? @"\" : path[..boundary]);
                try
                {
                    dynamic task = folder.GetTask(path[(boundary + 1)..]);
                    try
                    {
                        string? resolvedPath = task.Path as string;
                        if (string.IsNullOrWhiteSpace(resolvedPath) ||
                            !resolvedPath.StartsWith(@"\", StringComparison.Ordinal) ||
                            resolvedPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(resolvedPath, path, StringComparison.OrdinalIgnoreCase))
                            return FailResult(index, action.ActionType, "Resolved scheduled task path mismatch.");

                        if (action.IsRestore && backup != null)
                        {
                            if (!XNode.DeepEquals(WithoutEnabled(backup.Xml), WithoutEnabled((string)task.Xml)))
                                return FailResult(index, action.ActionType, "The task definition changed outside Veloce. Current state preserved.");
                        }

                        if ((bool)task.Enabled != action.TargetEnabled)
                            task.Enabled = action.TargetEnabled;

                        bool observed = (bool)task.Enabled;
                        bool verified = observed == action.TargetEnabled;
                        return new PowerBrokerActionResult
                        {
                            Index = index,
                            ActionType = action.ActionType,
                            Outcome = verified ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                            ObservedValue = observed.ToString(),
                            Message = verified ? "Scheduled task state updated." : "Task Scheduler did not confirm target state."
                        };
                    }
                    finally { Marshal.ReleaseComObject(task); }
                }
                finally { Marshal.ReleaseComObject(folder); }
            }
            finally { Marshal.ReleaseComObject(service); }
        }

        private static XDocument WithoutEnabled(string xml)
        {
            var definition = XDocument.Parse(xml);
            var root = definition.Root!;
            root.Element(root.Name.Namespace + "Settings")?.Element(root.Name.Namespace + "Enabled")?.Remove();
            return definition;
        }

        private static PowerBrokerActionResult ExecuteToggleHklmStartup(int index, PowerBrokerActionItem action)
        {
            const string runKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            const string disabledKeyPath = @"SOFTWARE\Veloce\DisabledStartup";

            var view = action.Use32BitView ? RegistryView.Registry32 : RegistryView.Registry64;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);

            if (!action.TargetEnabled)
            {
                using var runKey = hklm.OpenSubKey(runKeyPath, writable: true);
                using var disabledKey = hklm.CreateSubKey(disabledKeyPath, writable: true);
                if (runKey == null || disabledKey == null)
                    return FailResult(index, action.ActionType, "Could not open HKLM startup registry key.");

                object? rawVal = runKey.GetValue(action.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (rawVal == null)
                    return FailResult(index, action.ActionType, $"Startup entry '{action.EntryName}' was not found.");

                var kind = runKey.GetValueKind(action.EntryName);
                disabledKey.SetValue(action.EntryName, rawVal, kind);
                runKey.DeleteValue(action.EntryName, throwOnMissingValue: false);

                return new PowerBrokerActionResult
                {
                    Index = index,
                    ActionType = action.ActionType,
                    Outcome = PowerBrokerOutcome.Applied,
                    ObservedValue = "Disabled",
                    Message = $"Disabled HKLM startup entry '{action.EntryName}'."
                };
            }
            else
            {
                using var runKey = hklm.CreateSubKey(runKeyPath, writable: true);
                using var disabledKey = hklm.OpenSubKey(disabledKeyPath, writable: true);
                if (runKey == null || disabledKey == null)
                    return FailResult(index, action.ActionType, "Could not open HKLM startup backup registry key.");

                object? rawVal = disabledKey.GetValue(action.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (rawVal == null)
                    return FailResult(index, action.ActionType, $"Disabled startup entry '{action.EntryName}' was not found.");

                var kind = disabledKey.GetValueKind(action.EntryName);
                runKey.SetValue(action.EntryName, rawVal, kind);
                disabledKey.DeleteValue(action.EntryName, throwOnMissingValue: false);

                return new PowerBrokerActionResult
                {
                    Index = index,
                    ActionType = action.ActionType,
                    Outcome = PowerBrokerOutcome.Applied,
                    ObservedValue = "Enabled",
                    Message = $"Restored HKLM startup entry '{action.EntryName}'."
                };
            }
        }

        internal static (RestorePointOutcome Outcome, string Message) ExecuteCreateRestorePointCore(string description)
        {
            if (!OperatingSystem.IsWindows())
                return (RestorePointOutcome.Unsupported, "System restore points are only supported on Windows.");

            try
            {
                var scope = new ManagementScope(@"\\localhost\root\default");
                var path = new ManagementPath("SystemRestore");
                using var restoreClass = new ManagementClass(scope, path, null);
                using var inParams = restoreClass.GetMethodParameters("CreateRestorePoint");
                inParams["Description"] = description;
                inParams["RestorePointType"] = 12; // MODIFY_SETTINGS
                inParams["EventType"] = 100; // BEGIN_SYSTEM_CHANGE

                using var outParams = restoreClass.InvokeMethod("CreateRestorePoint", inParams, null);
                uint returnValue = outParams?["ReturnValue"] != null ? Convert.ToUInt32(outParams["ReturnValue"]) : 1u;
                if (returnValue == 0)
                    return (RestorePointOutcome.Created, "System restore point created.");

                return returnValue switch
                {
                    1058 => (RestorePointOutcome.SystemProtectionDisabled, "System Protection is disabled on the system drive."),
                    _ => (RestorePointOutcome.Failed, $"CreateRestorePoint returned code {returnValue}.")
                };
            }
            catch (COMException ex)
            {
                unchecked
                {
                    int hr = ex.ErrorCode;
                    if (hr == (int)0x80070422 || ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase))
                        return (RestorePointOutcome.SystemProtectionDisabled, ex.Message);
                    if (hr == (int)0x800423F3 || ex.Message.Contains("frequency", StringComparison.OrdinalIgnoreCase))
                        return (RestorePointOutcome.FrequencyLimitReached, ex.Message);
                }
                return (RestorePointOutcome.Failed, ex.Message);
            }
            catch (ManagementException ex)
            {
                if (ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase))
                    return (RestorePointOutcome.SystemProtectionDisabled, ex.Message);
                return (RestorePointOutcome.Failed, ex.Message);
            }
            catch (Exception ex)
            {
                return (RestorePointOutcome.Failed, ex.Message);
            }
        }

        private static PowerBrokerActionResult ExecuteCreateRestorePoint(int index, PowerBrokerActionItem action)
        {
            var (outcome, message) = ExecuteCreateRestorePointCore(action.RestorePointDescription);
            return new PowerBrokerActionResult
            {
                Index = index,
                ActionType = action.ActionType,
                Outcome = outcome == RestorePointOutcome.Created ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                ObservedValue = outcome.ToString(),
                Message = message
            };
        }

        private static PowerBrokerActionResult ExecuteNetworkDnsChange(int index, PowerBrokerActionItem action)
        {
            if (!Guid.TryParse(action.InterfaceGuid, out var targetGuid) || targetGuid == Guid.Empty)
                return FailResult(index, action.ActionType, "Invalid network interface GUID.");

            var iface = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                Guid.TryParse(n.Id, out var parsed) && parsed == targetGuid);
            if (iface == null)
                return FailResult(index, action.ActionType, $"Network adapter '{action.AdapterName}' was not found.");

            string adapterName = iface.Name;
            string netshPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");

            if (action.UseDhcp)
            {
                RunNetsh(netshPath, "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
                RunNetsh(netshPath, "interface", "ipv6", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
                ClearAdapterDohSettings(targetGuid);
                return new PowerBrokerActionResult
                {
                    Index = index,
                    ActionType = action.ActionType,
                    Outcome = PowerBrokerOutcome.Applied,
                    ObservedValue = "DHCP",
                    Message = $"Restored DNS on '{adapterName}' to DHCP."
                };
            }

            if (action.Ipv4Servers.Count > 0)
            {
                RunNetsh(netshPath, "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "static", action.Ipv4Servers[0], "primary", "validate=no");
                for (int i = 1; i < action.Ipv4Servers.Count; i++)
                {
                    RunNetsh(netshPath, "interface", "ipv4", "add", "dnsservers", $"name={adapterName}", action.Ipv4Servers[i], $"index={i + 1}", "validate=no");
                }
            }
            else
            {
                RunNetsh(netshPath, "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
            }

            if (action.Ipv6Servers.Count > 0)
            {
                RunNetsh(netshPath, "interface", "ipv6", "set", "dnsservers", $"name={adapterName}", "static", action.Ipv6Servers[0], "primary", "validate=no");
                for (int i = 1; i < action.Ipv6Servers.Count; i++)
                {
                    RunNetsh(netshPath, "interface", "ipv6", "add", "dnsservers", $"name={adapterName}", action.Ipv6Servers[i], $"index={i + 1}", "validate=no");
                }
            }
            else
            {
                RunNetsh(netshPath, "interface", "ipv6", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
            }

            ClearAdapterDohSettings(targetGuid);
            if (!string.IsNullOrWhiteSpace(action.DohTemplate))
            {
                foreach (string server in action.Ipv4Servers.Concat(action.Ipv6Servers))
                {
                    TryRunNetsh(netshPath, "dns", "add", "encryption", $"server={server}",
                        $"dohtemplate={action.DohTemplate}", "autoupgrade=yes", "udpfallback=no");
                }
            }

            return new PowerBrokerActionResult
            {
                Index = index,
                ActionType = action.ActionType,
                Outcome = PowerBrokerOutcome.Applied,
                ObservedValue = string.IsNullOrWhiteSpace(action.DnsPresetId) ? "Custom" : action.DnsPresetId,
                Message = $"Updated DNS configuration on '{adapterName}'."
            };
        }

        private static void ClearAdapterDohSettings(Guid interfaceGuid)
        {
            try
            {
                string dohPath = $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{interfaceGuid:B}\DohInterfaceSettings";
                Registry.LocalMachine.DeleteSubKeyTree(dohPath, throwOnMissingSubKey: false);
            }
            catch
            {
                // Best effort when DoH registry path does not exist on older builds.
            }
        }

        private static void RunNetsh(string netshPath, params string[] arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = netshPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start netsh.exe.");
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new InvalidOperationException("netsh.exe timed out.");
            }
            if (proc.ExitCode != 0)
            {
                string err = proc.StandardError.ReadToEnd().Trim();
                string output = proc.StandardOutput.ReadToEnd().Trim();
                throw new InvalidOperationException($"netsh exited with {proc.ExitCode}: {(string.IsNullOrEmpty(err) ? output : err)}");
            }
        }

        private static void TryRunNetsh(string netshPath, params string[] arguments)
        {
            try { RunNetsh(netshPath, arguments); }
            catch { }
        }

        private static PowerBrokerActionResult FailResult(int index, PowerBrokerActionType type, string message) => new()
        {
            Index = index,
            ActionType = type,
            Outcome = PowerBrokerOutcome.Failed,
            Message = message
        };
    }
}
