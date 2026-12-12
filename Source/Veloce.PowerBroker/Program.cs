using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Veloce.Core.PowerBroker;
using Veloce.Native;
using Veloce.Optimization.Optimizers;

namespace Veloce.PowerBroker
{
    /// <summary>
    /// The elevated half of the power plan flow. It performs exactly one validated
    /// operation: activate the power scheme named by a request that the validator
    /// corroborated against the requester's own recovery record. It never writes to
    /// the recovery store itself, and it resolves every path from the requester's
    /// SID, so approving the prompt with a different administrator account still
    /// reads and reports in the requesting user's profile.
    /// </summary>
    internal static class Program
    {
        private const int ExitApplied = 0;
        private const int ExitRefused = 2;
        private const int ExitFailed = 3;
        private const int ExitBadRequest = 4;
        private static readonly Regex RequestFileNamePattern = new(@"^[0-9a-fA-F]{32}\.request\.json$", RegexOptions.Compiled);

        private static int Main(string[] args)
        {
            string? requestPath = null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--request") requestPath = args[i + 1];
            if (!IsReadableBrokerFile(requestPath, PowerBrokerProtocol.MaxRequestFileBytes, requireRequestFileName: true))
                return ExitBadRequest;

            PowerBrokerRequest? request;
            try { request = PowerBrokerProtocol.Deserialize<PowerBrokerRequest>(File.ReadAllText(requestPath!)); }
            catch { return ExitBadRequest; }
            if (request == null) return ExitBadRequest;

            var schemes = PowerPlanOptimizer.EnumerateAllSchemes().Select(scheme => scheme.Guid).ToList();
            Guid active = PowerPlanOptimizer.GetActiveSchemeGuid();
            int? currentCoreParking = ReadCoreParkingPercent(request.TargetSchemeGuid);
            string? currentDnsDisplay = string.Equals(request.Operation,
                    PowerBrokerProtocol.SetNetworkAdapterDnsOperation, StringComparison.Ordinal) &&
                Guid.TryParse(request.DnsInterfaceGuid, out var dnsGuid)
                ? DnsStateDisplay.Format(ReadAdapterDnsState(dnsGuid))
                : null;
            var validation = PowerBrokerRequestValidator.Validate(
                request,
                requestPath!,
                ProfilePathForSid,
                snapshotId => ReadSnapshot(request, snapshotId),
                schemes,
                active,
                DateTime.UtcNow,
                currentCoreParking,
                currentDnsDisplay);

            if (validation.DataDirectory != null)
            {
                string resultPath = PowerBrokerProtocol.GetResultPath(validation.DataDirectory, request.RequestId);
                if (File.Exists(resultPath) || PowerBrokerProtocol.HasReparsePointInPath(validation.DataDirectory))
                {
                    TryDelete(requestPath!);
                    return ExitRefused;
                }
            }

            if (!validation.IsValid || validation.DataDirectory == null)
            {
                if (validation.DataDirectory != null)
                    TryWriteResult(validation.DataDirectory, request, PowerBrokerOutcome.Refused, active,
                        validation.Error ?? "The request was refused.");
                return ExitRefused;
            }

            // Consume single-use request before mutating system power state.
            TryDelete(requestPath!);

            if (string.Equals(request.Operation, PowerBrokerProtocol.SetNetworkAdapterDnsOperation, StringComparison.Ordinal))
                return ExecuteDnsWrite(validation.DataDirectory, request, active);
            if (string.Equals(request.Operation, PowerBrokerProtocol.CreateRestorePointOperation, StringComparison.Ordinal))
                return ExecuteCreateRestorePoint(validation.DataDirectory, request, active);
            if (string.Equals(request.Operation, PowerBrokerProtocol.SetCoreParkingOperation, StringComparison.Ordinal))
                return ExecuteCoreParkingWrite(validation.DataDirectory, request, active);

            var target = request.TargetSchemeGuid;
            uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
            Guid observed = PowerPlanOptimizer.GetActiveSchemeGuid();
            bool applied = setResult == 0 && observed == target;
            if (!TryWriteResult(validation.DataDirectory, request,
                    applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    observed,
                    applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; the active scheme is {observed}."))
                return ExitRefused;
            return applied ? ExitApplied : ExitFailed;
        }

        private static bool IsReadableBrokerFile(string? path, int maxBytes, bool requireRequestFileName)
        {
            try
            {
                if (!PowerBrokerProtocol.IsSafeLocalFilePath(path)) return false;
                string fullPath = Path.GetFullPath(path!);
                if (requireRequestFileName && !RequestFileNamePattern.IsMatch(Path.GetFileName(fullPath)))
                    return false;
                if (PowerBrokerProtocol.HasReparsePointInPath(fullPath)) return false;
                var info = new FileInfo(fullPath);
                return info.Exists && info.Length > 0 && info.Length <= maxBytes;
            }
            catch
            {
                return false;
            }
        }

        private static string? ReadSnapshot(PowerBrokerRequest request, string snapshotId)
        {
            // The snapshot path is derived from the requester's profile, never from
            // this process's own data directory: the broker may run under a different
            // administrator account than the user who asked for the change.
            string? profile = ProfilePathForSid(request.RequesterSid);
            if (profile == null) return null;
            string path = Path.Combine(profile, "AppData", "Local", "Veloce", "Snapshots", snapshotId + ".json");
            if (!IsReadableBrokerFile(path, PowerBrokerProtocol.MaxSnapshotFileBytes, requireRequestFileName: false))
                return null;
            return File.ReadAllText(path);
        }

        private static string? ProfilePathForSid(string sid)
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            if (key?.GetValue("ProfileImagePath") is string raw)
                return Environment.ExpandEnvironmentVariables(raw);
            return null;
        }

        private static int ExecuteDnsWrite(string dataDirectory, PowerBrokerRequest request, Guid active)
        {
            var interfaceGuid = Guid.Parse(request.DnsInterfaceGuid);
            var iface = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => Guid.TryParse(n.Id, out var parsed) && parsed == interfaceGuid);
            if (iface == null)
            {
                TryWriteResult(dataDirectory, request, PowerBrokerOutcome.Failed, active,
                    "The network adapter was not found.");
                return ExitFailed;
            }
            string adapterName = iface.Name;
            string netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
            try
            {
                if (request.DnsUseDhcp)
                {
                    RunNetsh(netsh, "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
                    RunNetsh(netsh, "interface", "ipv6", "set", "dnsservers", $"name={adapterName}", "source=dhcp");
                    ClearAdapterDohSettings(interfaceGuid);
                }
                else
                {
                    ApplyStaticServers(netsh, "ipv4", adapterName, request.DnsIpv4Servers);
                    ApplyStaticServers(netsh, "ipv6", adapterName, request.DnsIpv6Servers);
                    ClearAdapterDohSettings(interfaceGuid);
                    string doh = DnsStateDisplay.NormalizeDohTemplate(request.DnsDohTemplate);
                    if (doh.Length > 0)
                    {
                        foreach (string server in request.DnsIpv4Servers.Concat(request.DnsIpv6Servers))
                            TryRunNetsh(netsh, "dns", "add", "encryption", $"server={server}",
                                $"dohtemplate={doh}", "autoupgrade=yes", "udpfallback=no");
                        WriteAdapterDohSettings(interfaceGuid, request.DnsIpv4Servers, request.DnsIpv6Servers, doh);
                    }
                }
            }
            catch (Exception ex)
            {
                TryWriteResult(dataDirectory, request, PowerBrokerOutcome.Failed, active, ex.Message);
                return ExitFailed;
            }

            // Verify against the requested state, DoH template included.
            var observed = ReadAdapterDnsState(interfaceGuid);
            var expected = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = interfaceGuid.ToString("D"),
                UseDhcp = request.DnsUseDhcp,
                Ipv4Servers = request.DnsUseDhcp ? new List<string>() : request.DnsIpv4Servers,
                Ipv6Servers = request.DnsUseDhcp ? new List<string>() : request.DnsIpv6Servers,
                DohTemplate = request.DnsUseDhcp ? string.Empty : DnsStateDisplay.NormalizeDohTemplate(request.DnsDohTemplate)
            };
            bool applied = DnsStateDisplay.StatesEqual(observed, expected);
            if (!TryWriteResult(dataDirectory, request,
                    applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed, active,
                    applied ? "Applied."
                        : $"DNS verification failed; observed {DnsStateDisplay.Format(observed)}."))
                return ExitRefused;
            return applied ? ExitApplied : ExitFailed;
        }

        internal static AdapterDnsStateSnapshot ReadAdapterDnsState(Guid interfaceGuid)
        {
            var snap = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = interfaceGuid.ToString("D"), UseDhcp = true
            };
            string braced = interfaceGuid.ToString("B");
            var v4 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{braced}");
            var v6 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{braced}");
            if (v4.Count > 0 || v6.Count > 0)
            {
                snap.UseDhcp = false;
                snap.Ipv4Servers = v4;
                snap.Ipv6Servers = v6;
            }
            snap.DohTemplate = ReadDohTemplate(braced, v4, v6);
            return snap;
        }

        private static List<string> ReadStaticServers(string subKeyPath)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, false);
                return (key?.GetValue("NameServer")?.ToString() ?? string.Empty)
                    .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { return new List<string>(); }
        }

        private static string ReadDohTemplate(string guidBraced, IReadOnlyList<string> v4, IReadOnlyList<string> v6)
        {
            string root = $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{guidBraced}\DohInterfaceSettings";
            foreach (string s in v4)
                if (ReadDohEntry($@"{root}\Doh\{s}", s) is { Length: > 0 } tpl) return tpl;
            foreach (string s in v6)
                if (ReadDohEntry($@"{root}\Doh6\{s}", s) is { Length: > 0 } tpl) return tpl;
            return string.Empty;
        }

        private static string ReadDohEntry(string subKeyPath, string ip)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, false);
                if (key == null) return string.Empty;
                if (key.GetValue("DohTemplate") is string tpl && !string.IsNullOrWhiteSpace(tpl))
                    return tpl.Trim();
                object? flags = key.GetValue("DohFlags");
                if (flags != null && Convert.ToInt64(flags) != 0)
                {
                    using var wk = Registry.LocalMachine.OpenSubKey(
                        $@"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DohWellKnownServers\{ip}", false);
                    if (wk?.GetValue("Template") is string wkTpl && !string.IsNullOrWhiteSpace(wkTpl))
                        return wkTpl.Trim();
                    return NetworkDnsPresets.All.FirstOrDefault(preset =>
                        preset.Ipv4Servers.Contains(ip, StringComparer.OrdinalIgnoreCase) ||
                        preset.Ipv6Servers.Contains(ip, StringComparer.OrdinalIgnoreCase))?.DohTemplate ?? string.Empty;
                }
            }
            catch { }
            return string.Empty;
        }

        private static void ApplyStaticServers(string netsh, string family, string adapterName, IReadOnlyList<string> servers)
        {
            if (servers.Count == 0)
            {
                RunNetsh(netsh, "interface", family, "set", "dnsservers", $"name={adapterName}", "source=dhcp");
                return;
            }
            RunNetsh(netsh, "interface", family, "set", "dnsservers", $"name={adapterName}", "static", servers[0], "primary", "validate=no");
            for (int i = 1; i < servers.Count; i++)
                RunNetsh(netsh, "interface", family, "add", "dnsservers", $"name={adapterName}", servers[i], $"index={i + 1}", "validate=no");
        }

        private static void ClearAdapterDohSettings(Guid interfaceGuid)
        {
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(
                    $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{interfaceGuid:B}\DohInterfaceSettings",
                    throwOnMissingSubKey: false);
            }
            catch { }
        }

        private static void WriteAdapterDohSettings(Guid interfaceGuid,
            IReadOnlyList<string> ipv4, IReadOnlyList<string> ipv6, string dohTemplate)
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
            var psi = new ProcessStartInfo
            {
                FileName = netshPath, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start netsh.exe.");
            var stderrTask = proc.StandardError.ReadToEndAsync();
            string stdout = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("netsh.exe timed out after 15 seconds.");
            }
            string stderr = stderrTask.GetAwaiter().GetResult();
            if (proc.ExitCode != 0)
                throw new InvalidOperationException(
                    $"netsh exited with {proc.ExitCode}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
        }

        private static void TryRunNetsh(string netshPath, params string[] args)
        {
            try { RunNetsh(netshPath, args); } catch { }
        }

        private static int ExecuteCreateRestorePoint(string dataDirectory, PowerBrokerRequest request, Guid active)
        {
            string outcome;
            string message;
            try
            {
                using var cls = new ManagementClass(
                    new ManagementScope(@"\\localhost\root\default"), new ManagementPath("SystemRestore"), null);
                using var inParams = cls.GetMethodParameters("CreateRestorePoint");
                inParams["Description"] = request.RestorePointDescription;
                inParams["RestorePointType"] = 12; // MODIFY_SETTINGS
                inParams["EventType"] = 100;        // BEGIN_SYSTEM_CHANGE
                using var outParams = cls.InvokeMethod("CreateRestorePoint", inParams, null);
                uint rv = outParams?["ReturnValue"] != null ? Convert.ToUInt32(outParams["ReturnValue"]) : 1u;
                (outcome, message) = rv switch
                {
                    0 => ("Created", "System restore point created."),
                    1058 => ("SystemProtectionDisabled", "System Protection is disabled on the system drive."),
                    _ => ("Failed", $"CreateRestorePoint returned code {rv}.")
                };
            }
            catch (Exception ex) when (ex is COMException or ManagementException or UnauthorizedAccessException)
            {
                outcome = ex.Message.Contains("1058") ? "SystemProtectionDisabled" : "Failed";
                message = ex.Message;
            }
            bool created = outcome == "Created";
            if (!TryWriteResult(dataDirectory, request,
                    created ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    active, $"{outcome}: {message}"))
                return ExitRefused;
            return created ? ExitApplied : ExitFailed;
        }

        private static int ExecuteCoreParkingWrite(string dataDirectory, PowerBrokerRequest request, Guid active)
        {
            var scheme = request.TargetSchemeGuid;
            uint targetPercent = (uint)request.TargetCoreParkingPercent!.Value;
            Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            uint writeResult = NativeMethods.PowerWriteACValueIndex(
                IntPtr.Zero, ref scheme, ref subGroup, ref setting, targetPercent);
            uint reactivateResult = 0;
            if (writeResult == 0 && active == scheme)
                reactivateResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            int? observedPercent = ReadCoreParkingPercent(scheme);
            bool applied = writeResult == 0 && reactivateResult == 0 &&
                           observedPercent == request.TargetCoreParkingPercent;
            if (!TryWriteResult(dataDirectory, request,
                    applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    PowerPlanOptimizer.GetActiveSchemeGuid(),
                    applied ? "Applied."
                        : $"Core parking write returned {writeResult}/{reactivateResult}; the observed value is {observedPercent}.",
                    observedPercent))
                return ExitRefused;
            return applied ? ExitApplied : ExitFailed;
        }

        private static int? ReadCoreParkingPercent(Guid schemeGuid)
        {
            if (schemeGuid == Guid.Empty) return null;
            Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            return NativeMethods.PowerReadACValueIndex(
                       IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out uint value) == 0
                ? checked((int)value)
                : null;
        }

        private static bool TryWriteResult(string dataDirectory, PowerBrokerRequest request,
            PowerBrokerOutcome outcome, Guid observed, string message, int? observedCoreParkingPercent = null)
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var result = new PowerBrokerResult
                {
                    RequestId = request.RequestId,
                    Outcome = outcome,
                    ObservedActiveSchemeGuid = observed,
                    ObservedCoreParkingPercent = observedCoreParkingPercent,
                    BrokerSid = identity.User?.Value ?? string.Empty,
                    Message = message,
                    CompletedUtc = DateTime.UtcNow
                };
                PowerBrokerProtocol.WriteFileAtomic(
                    PowerBrokerProtocol.GetResultPath(dataDirectory, request.RequestId),
                    PowerBrokerProtocol.Serialize(result));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
