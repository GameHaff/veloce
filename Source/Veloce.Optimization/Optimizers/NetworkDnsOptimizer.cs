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
                    if (iface.OperationalStatus != OperationalStatus.Up ||
                        iface.NetworkInterfaceType is not (
                            NetworkInterfaceType.Ethernet or NetworkInterfaceType.Ethernet3Megabit or
                            NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or
                            NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211))
                        continue;
                    string combined = $"{iface.Name} {iface.Description}";
                    if (!VirtualKeywords.Any(kw => combined.Contains(kw, StringComparison.OrdinalIgnoreCase)) &&
                        Guid.TryParse(iface.Id, out var guid) && guid != Guid.Empty)
                        list.Add(ReadAdapterState(guid, iface.Name));
                }
            }
            catch { }
            return list;
        }

        private static AdapterDnsStateSnapshot ReadAdapterState(Guid interfaceGuid, string adapterName)
        {
            var snap = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = interfaceGuid.ToString("D"), AdapterName = adapterName, UseDhcp = true
            };
            if (!OperatingSystem.IsWindows()) return snap;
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
    }

    /// <summary>
    /// Applies an approved DNS preset (servers + DoH template) to active
    /// physical adapters. Every write goes through the elevated broker,
    /// which re-validates the preset payload and the live adapter state —
    /// DoH template included — against the persisted snapshot record.
    /// </summary>
    public sealed class NetworkDnsOptimizer : IOptimizer
    {
        private readonly INetworkAdapterDnsProvider _provider;
        private readonly BrokerPowerSchemeSetter _broker;

        public NetworkDnsOptimizer() : this(new WindowsNetworkAdapterDnsProvider(), new BrokerPowerSchemeSetter()) { }

        internal NetworkDnsOptimizer(INetworkAdapterDnsProvider provider, BrokerPowerSchemeSetter broker)
        {
            _provider = provider;
            _broker = broker;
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
        public string TargetValueDisplay => $"{GetSelectedPreset().DisplayName} + DoH";
        public bool IsSupported() => _provider.GetActivePhysicalAdapters().Count > 0;

        public Task<string> QueryCurrentValueAsync()
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0) return Task.FromResult("No active physical adapters");
            var first = adapters[0];
            return Task.FromResult(
                $"{first.AdapterName}: {(first.UseDhcp ? "DHCP (Auto)" : $"{string.Join(", ", first.Ipv4Servers)}{(string.IsNullOrEmpty(first.DohTemplate) ? "" : " + DoH")}")}");
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0)
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "No Physical Adapters"));
            var selected = GetSelectedPreset();
            if (DnsStateDisplay.IdentifyPreset(adapters[0]) is { } match)
                return Task.FromResult(new OptimizerLiveState(
                    string.Equals(match.Id, selected.Id, StringComparison.OrdinalIgnoreCase)
                        ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Custom,
                    $"{adapters[0].AdapterName}: {match.Id}", match.Id));
            if (adapters.All(a => a.UseDhcp))
                return Task.FromResult(new OptimizerLiveState(
                    OptimizerLiveStatus.Default, $"{adapters[0].AdapterName}: DHCP", "DHCP"));
            return Task.FromResult(new OptimizerLiveState(
                OptimizerLiveStatus.Custom,
                $"{adapters[0].AdapterName}: {string.Join(", ", adapters[0].Ipv4Servers)}",
                JsonSerializer.Serialize(adapters[0])));
        }

        public async Task<OptimizationResult> ApplyAsync(
            SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var adapters = _provider.GetActivePhysicalAdapters();
            if (adapters.Count == 0)
                return RegistryDwordChange.Result(this, OptimizerStatus.Unsupported,
                    "No active physical Ethernet or Wi-Fi adapters were detected.");
            var preset = GetSelectedPreset();
            var targets = adapters.Where(a => !DnsStateDisplay.MatchesPreset(a, preset)).ToList();
            if (targets.Count == 0)
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped,
                    "Active physical adapters already use the selected DNS preset.");

            foreach (var adapter in targets)
            {
                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = adapter.InterfaceGuid,
                    BeforeValue = JsonSerializer.Serialize(adapter),
                    TargetValue = preset.Id
                });
                try
                {
                    await _broker.SetNetworkAdapterDnsAsync(new PowerBrokerRequest
                    {
                        SnapshotId = snapshot.Id,
                        DnsInterfaceGuid = adapter.InterfaceGuid,
                        DnsPresetId = preset.Id,
                        DnsUseDhcp = false,
                        DnsIpv4Servers = preset.Ipv4Servers.ToList(),
                        DnsIpv6Servers = preset.Ipv6Servers.ToList(),
                        DnsDohTemplate = preset.DohTemplate,
                        DnsExpectedCurrentValue = DnsStateDisplay.Format(adapter),
                        DnsIsRestore = false
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var live = _provider.GetActivePhysicalAdapters().FirstOrDefault(a =>
                        string.Equals(a.InterfaceGuid, adapter.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
                    item.RecordObservedValue(
                        live != null && DnsStateDisplay.StatesEqual(live, adapter)
                            ? item.BeforeValue
                            : live != null ? DnsStateDisplay.Format(live) : item.BeforeValue,
                        false);
                    return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, target: preset.Id);
                }

                var after = _provider.GetActivePhysicalAdapters().FirstOrDefault(a =>
                    string.Equals(a.InterfaceGuid, adapter.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
                bool ok = after != null && DnsStateDisplay.MatchesPreset(after, preset);
                item.RecordObservedValue(ok ? preset.Id
                    : after != null ? DnsStateDisplay.Format(after) : item.BeforeValue, ok);
                if (!ok)
                    return RegistryDwordChange.Result(this, OptimizerStatus.Failed,
                        $"Could not verify DNS preset on '{adapter.AdapterName}'.", target: preset.Id);
            }

            return RegistryDwordChange.Result(this, OptimizerStatus.Success,
                $"Applied {preset.DisplayName} DNS and DoH settings.", target: preset.Id);
        }

        public async Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (!item.NeedsRestore)
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped,
                    "No network DNS change requires restoration.");
            AdapterDnsStateSnapshot? before;
            try { before = JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(item.BeforeValue); }
            catch { before = null; }
            if (before == null || string.IsNullOrWhiteSpace(before.InterfaceGuid))
                return RegistryDwordChange.Result(this, OptimizerStatus.Failed,
                    "Snapshot does not contain a valid adapter DNS backup.");
            var live = _provider.GetActivePhysicalAdapters().FirstOrDefault(a =>
                string.Equals(a.InterfaceGuid, before.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
            if (live == null)
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped,
                    $"Adapter '{before.AdapterName}' is not currently connected.", alreadySatisfied: true);
            if (DnsStateDisplay.StatesEqual(live, before))
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped,
                    $"Adapter '{before.AdapterName}' already has its original DNS configuration.",
                    alreadySatisfied: true);
            if (RestoreValueGuard.Check(this, item, DnsStateDisplay.Format(live)) is { } guarded)
                return guarded;

            try
            {
                await _broker.SetNetworkAdapterDnsAsync(new PowerBrokerRequest
                {
                    SnapshotId = snapshot.Id,
                    DnsInterfaceGuid = before.InterfaceGuid,
                    DnsPresetId = string.Empty,
                    DnsUseDhcp = before.UseDhcp,
                    DnsIpv4Servers = before.Ipv4Servers.ToList(),
                    DnsIpv6Servers = before.Ipv6Servers.ToList(),
                    DnsDohTemplate = before.DohTemplate ?? string.Empty,
                    DnsExpectedCurrentValue = DnsStateDisplay.Format(live),
                    DnsIsRestore = true
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message);
            }

            var after = _provider.GetActivePhysicalAdapters().FirstOrDefault(a =>
                string.Equals(a.InterfaceGuid, before.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
            bool restored = after != null && DnsStateDisplay.StatesEqual(after, before);
            return RegistryDwordChange.Result(this,
                restored ? OptimizerStatus.Success : OptimizerStatus.Failed,
                restored
                    ? $"Restored DNS configuration on '{before.AdapterName}'."
                    : $"Could not verify DNS restoration on '{before.AdapterName}'.");
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
                "No network DNS changes require restoration.",
                "Restored original DNS configuration.",
                "Original DNS configuration already active.");

        private static DnsPresetDefinition GetSelectedPreset() =>
            NetworkDnsPresets.FindPreset(ConfigurationManager.Current.PreferredDnsPreset)
            ?? NetworkDnsPresets.Cloudflare;
    }
}
