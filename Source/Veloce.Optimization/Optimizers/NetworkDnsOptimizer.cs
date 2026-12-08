using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.Optimization.Optimizers
{
    internal interface INetworkAdapterDnsProvider
    {
        IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters();
        PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action);
    }

    internal sealed class WindowsNetworkAdapterDnsProvider : INetworkAdapterDnsProvider
    {
        private static readonly string[] VirtualKeywords =
        {
            "loopback", "virtual", "hyper-v", "vethernet", "tap", "tun", "wireguard",
            "openvpn", "nordlynx", "tailscale", "zerotier", "hamachi", "wan miniport",
            "kernel debug", "teredo", "isatap", "vmware", "virtualbox", "bluetooth"
        };

        public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters()
        {
            var list = new List<AdapterDnsStateSnapshot>();
            try
            {
                foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (iface.OperationalStatus != OperationalStatus.Up)
                        continue;

                    bool physicalType = iface.NetworkInterfaceType is NetworkInterfaceType.Ethernet or
                        NetworkInterfaceType.Ethernet3Megabit or
                        NetworkInterfaceType.FastEthernetT or
                        NetworkInterfaceType.FastEthernetFx or
                        NetworkInterfaceType.GigabitEthernet or
                        NetworkInterfaceType.Wireless80211;
                    if (!physicalType)
                        continue;

                    string combinedName = $"{iface.Name} {iface.Description}";
                    if (VirtualKeywords.Any(kw => combinedName.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (!Guid.TryParse(iface.Id, out var guid) || guid == Guid.Empty)
                        continue;

                    list.Add(ReadAdapterState(guid, iface.Name));
                }
            }
            catch { }

            return list;
        }

        public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action)
        {
            if (PowerBrokerClient.IsElevated())
            {
                return ElevatedActionExecutor.ExecuteAction(0, action, _ => null);
            }

            var client = new PowerBrokerClient();
            var result = client.ExecuteBatchAsync(new[] { action }).GetAwaiter().GetResult();
            return result.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult
            {
                Outcome = result.Outcome,
                Message = result.Message
            };
        }

        private static AdapterDnsStateSnapshot ReadAdapterState(Guid interfaceGuid, string adapterName)
        {
            var snap = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = interfaceGuid.ToString("D"),
                AdapterName = adapterName,
                UseDhcp = true
            };

            if (!OperatingSystem.IsWindows())
                return snap;

            string guidBraced = interfaceGuid.ToString("B");
            List<string> staticV4 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{guidBraced}");
            List<string> staticV6 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{guidBraced}");

            if (staticV4.Count > 0 || staticV6.Count > 0)
            {
                snap.UseDhcp = false;
                snap.Ipv4Servers = staticV4;
                snap.Ipv6Servers = staticV6;
            }

            snap.DohTemplate = ReadDohTemplate(guidBraced, staticV4.Concat(staticV6));
            return snap;
        }

        private static List<string> ReadStaticServers(string subKeyPath)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, false);
                string raw = key?.GetValue("NameServer")?.ToString() ?? string.Empty;
                return raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static string ReadDohTemplate(string guidBraced, IEnumerable<string> servers)
        {
            try
            {
                string basePath = $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{guidBraced}\DohInterfaceSettings\Doh";
                foreach (string server in servers)
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"{basePath}\{server}", false);
                    if (key?.GetValue("DohTemplate") is string tpl && !string.IsNullOrWhiteSpace(tpl))
                        return tpl;
                }
            }
            catch { }

            return string.Empty;
        }
    }

    public sealed class NetworkDnsOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        private readonly INetworkAdapterDnsProvider _provider;

        public NetworkDnsOptimizer()
            : this(new WindowsNetworkAdapterDnsProvider())
        {
        }

        internal NetworkDnsOptimizer(INetworkAdapterDnsProvider provider)
        {
            _provider = provider;
        }

        public string Id => "NetworkDns";
        public string Name => LocalizationManager.Instance["Opt_NetworkDns"];
        public string Description => LocalizationManager.Instance["Opt_NetworkDns_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Network";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => "netsh interface ipv4/ipv6 dnsservers + DoH (Active Physical Adapters)";
        public string TargetValueDisplay
        {
            get
            {
                var preset = GetSelectedPreset();
                return $"{preset.DisplayName} + DoH";
            }
        }

        public bool IsSupported() => _provider.GetActivePhysicalAdapters().Count > 0;

        public Task<string> QueryCurrentValueAsync()
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0)
                return Task.FromResult("No active physical adapters");

            var first = adapters[0];
            string dnsSummary = first.UseDhcp
                ? "DHCP (Auto)"
                : $"{string.Join(", ", first.Ipv4Servers)}{(string.IsNullOrEmpty(first.DohTemplate) ? "" : " + DoH")}";
            return Task.FromResult($"{first.AdapterName}: {dnsSummary}");
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0)
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "No Physical Adapters"));

            var selectedPreset = GetSelectedPreset();
            var matchingPreset = IdentifyPreset(adapters[0]);
            if (matchingPreset != null)
            {
                var status = string.Equals(matchingPreset.Id, selectedPreset.Id, StringComparison.OrdinalIgnoreCase)
                    ? OptimizerLiveStatus.Optimized
                    : OptimizerLiveStatus.Custom;
                return Task.FromResult(new OptimizerLiveState(status, $"{adapters[0].AdapterName}: {matchingPreset.Id}", matchingPreset.Id));
            }

            if (adapters.All(a => a.UseDhcp))
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, $"{adapters[0].AdapterName}: DHCP", "DHCP"));

            return Task.FromResult(new OptimizerLiveState(
                OptimizerLiveStatus.Custom,
                $"{adapters[0].AdapterName}: {string.Join(", ", adapters[0].Ipv4Servers)}",
                JsonSerializer.Serialize(adapters[0])));
        }

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            var preset = GetSelectedPreset();
            var adapters = _provider.GetActivePhysicalAdapters();
            var prepared = new List<PreparedBrokerChange>();

            foreach (var adapter in adapters)
            {
                if (IsAlreadyMatchingPreset(adapter, preset))
                    continue;

                string serializedBefore = JsonSerializer.Serialize(adapter);
                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = adapter.InterfaceGuid,
                    BeforeValue = serializedBefore,
                    TargetValue = preset.Id
                });

                var action = new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                    SnapshotId = snapshot.Id,
                    OptimizerId = Id,
                    AdapterName = adapter.AdapterName,
                    InterfaceGuid = adapter.InterfaceGuid,
                    DnsPresetId = preset.Id,
                    UseDhcp = false,
                    Ipv4Servers = preset.Ipv4Servers.ToList(),
                    Ipv6Servers = preset.Ipv6Servers.ToList(),
                    DohTemplate = preset.DohTemplate,
                    IsRestore = false
                };

                prepared.Add(new PreparedBrokerChange(this, item, action));
            }

            return prepared;
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            if (prepared.Count == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Active network adapters already use the selected DNS preset."
                };
            }

            bool allApplied = true;
            string? firstError = null;
            var adaptersAfter = _provider.GetActivePhysicalAdapters()
                .ToDictionary(a => a.InterfaceGuid, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < prepared.Count; i++)
            {
                var p = prepared[i];
                var brokerItemResult = actionResults.ElementAtOrDefault(i);
                bool actionOk = brokerItemResult == null || brokerItemResult.Outcome == PowerBrokerOutcome.Applied;

                string targetPreset = p.SnapshotItem.TargetValue;
                string observed = adaptersAfter.TryGetValue(p.SnapshotItem.TargetName, out var live)
                    ? FormatObservedPresetOrState(live)
                    : targetPreset;

                bool ok = actionOk && string.Equals(observed, targetPreset, StringComparison.OrdinalIgnoreCase);
                p.SnapshotItem.RecordObservedValue(observed, ok);
                if (!ok)
                {
                    allApplied = false;
                    firstError ??= brokerItemResult?.Message;
                }
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = allApplied ? OptimizerStatus.Success : OptimizerStatus.Failed,
                TargetValue = GetSelectedPreset().Id,
                Message = allApplied
                    ? $"Applied {GetSelectedPreset().DisplayName} DNS and DoH settings."
                    : (firstError ?? "Failed to update one or more network adapters.")
            };
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "No active physical Ethernet or Wi-Fi adapters were detected."
                };
            }

            var prepared = PrepareApplyBatch(snapshot, profile);
            if (prepared.Count == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Active physical adapters already use the selected DNS preset."
                };
            }

            var actionResults = new List<PowerBrokerActionResult>(prepared.Count);
            if (PowerBrokerClient.IsElevated())
            {
                foreach (var p in prepared)
                {
                    var res = _provider.ExecuteDnsAction(p.Action);
                    actionResults.Add(res);
                    if (res.Outcome != PowerBrokerOutcome.Applied) break;
                }
            }
            else
            {
                var client = new PowerBrokerClient();
                var batch = await client.ExecuteBatchAsync(prepared.Select(p => p.Action).ToArray()).ConfigureAwait(false);
                actionResults.AddRange(batch.ActionResults);
            }

            return FinalizeBatchApply(snapshot, prepared, actionResults);
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (!item.NeedsRestore)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No network DNS change requires restoration."
                });
            }

            AdapterDnsStateSnapshot? beforeState;
            try
            {
                beforeState = JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(item.BeforeValue);
            }
            catch
            {
                beforeState = null;
            }

            if (beforeState == null || string.IsNullOrWhiteSpace(beforeState.InterfaceGuid))
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = "Snapshot does not contain a valid adapter DNS backup."
                });
            }

            var liveAdapter = _provider.GetActivePhysicalAdapters().FirstOrDefault(a =>
                string.Equals(a.InterfaceGuid, beforeState.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
            if (liveAdapter == null)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    RestoreAlreadySatisfied = true,
                    Message = $"Adapter '{beforeState.AdapterName}' is not currently connected."
                });
            }

            if (StatesEqual(liveAdapter, beforeState))
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    RestoreAlreadySatisfied = true,
                    Message = $"Adapter '{beforeState.AdapterName}' already has its original DNS configuration."
                });
            }

            string currentSummary = FormatObservedPresetOrState(liveAdapter);
            if (RestoreValueGuard.Check(this, item, currentSummary) is { } guarded)
                return Task.FromResult(guarded);

            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                SnapshotId = snapshot.Id,
                OptimizerId = Id,
                AdapterName = beforeState.AdapterName,
                InterfaceGuid = beforeState.InterfaceGuid,
                UseDhcp = beforeState.UseDhcp,
                Ipv4Servers = beforeState.Ipv4Servers.ToList(),
                Ipv6Servers = beforeState.Ipv6Servers.ToList(),
                DohTemplate = beforeState.DohTemplate ?? string.Empty,
                ExpectedCurrentValue = currentSummary,
                IsRestore = true
            };

            var execResult = _provider.ExecuteDnsAction(action);
            if (execResult.Outcome != PowerBrokerOutcome.Applied)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = execResult.Message
                });
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                Message = $"Restored DNS configuration on '{beforeState.AdapterName}'."
            });
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var items = snapshot.Items.Where(i => i.Category == Id && i.NeedsRestore).ToArray();
            if (items.Length == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No network DNS changes require restoration."
                };
            }

            bool anySuccess = false;
            bool allSatisfied = true;
            foreach (var item in items)
            {
                var res = await RestoreItemAsync(snapshot, item).ConfigureAwait(false);
                if (res.Status == OptimizerStatus.Failed) return res;
                if (res.Status == OptimizerStatus.Success) anySuccess = true;
                if (!res.RestoreAlreadySatisfied) allSatisfied = false;
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anySuccess ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                RestoreAlreadySatisfied = !anySuccess && allSatisfied,
                Message = anySuccess ? "Restored original DNS configuration." : "Original DNS configuration already active."
            };
        }

        private static DnsPresetDefinition GetSelectedPreset() =>
            NetworkDnsPresets.FindPreset(ConfigurationManager.Current.PreferredDnsPreset) ?? NetworkDnsPresets.Cloudflare;

        private static DnsPresetDefinition? IdentifyPreset(AdapterDnsStateSnapshot adapter)
        {
            if (adapter.UseDhcp) return null;
            return NetworkDnsPresets.All.FirstOrDefault(p => IsAlreadyMatchingPreset(adapter, p));
        }

        private static string NormalizeDohTemplate(string? template) => (template ?? string.Empty).Trim();

        private static bool IsAlreadyMatchingPreset(AdapterDnsStateSnapshot adapter, DnsPresetDefinition preset) =>
            !adapter.UseDhcp &&
            adapter.Ipv4Servers.SequenceEqual(preset.Ipv4Servers, StringComparer.OrdinalIgnoreCase) &&
            (adapter.Ipv6Servers.Count == 0 || adapter.Ipv6Servers.SequenceEqual(preset.Ipv6Servers, StringComparer.OrdinalIgnoreCase)) &&
            string.Equals(NormalizeDohTemplate(adapter.DohTemplate), NormalizeDohTemplate(preset.DohTemplate), StringComparison.OrdinalIgnoreCase);

        private static string FormatObservedPresetOrState(AdapterDnsStateSnapshot adapter)
        {
            if (IdentifyPreset(adapter) is { } preset) return preset.Id;
            if (adapter.UseDhcp) return "DHCP";
            string servers = string.Join(",", adapter.Ipv4Servers);
            string doh = NormalizeDohTemplate(adapter.DohTemplate);
            return string.IsNullOrEmpty(doh) ? servers : $"{servers} (DoH:{doh})";
        }

        private static bool StatesEqual(AdapterDnsStateSnapshot a, AdapterDnsStateSnapshot b) =>
            a.UseDhcp == b.UseDhcp &&
            a.Ipv4Servers.SequenceEqual(b.Ipv4Servers, StringComparer.OrdinalIgnoreCase) &&
            a.Ipv6Servers.SequenceEqual(b.Ipv6Servers, StringComparer.OrdinalIgnoreCase) &&
            string.Equals(NormalizeDohTemplate(a.DohTemplate), NormalizeDohTemplate(b.DohTemplate), StringComparison.OrdinalIgnoreCase);
    }
}
