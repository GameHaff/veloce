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

namespace Veloce.Optimization.Optimizers;

internal interface INetworkAdapterDnsProvider
{
    IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters();
    PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action);
    Task<IReadOnlyList<PowerBrokerActionResult>> ExecuteDnsBatchAsync(IReadOnlyList<PowerBrokerActionItem> actions)
    {
        var results = new List<PowerBrokerActionResult>(actions.Count);
        foreach (var action in actions)
        {
            var res = ExecuteDnsAction(action);
            results.Add(res);
            if (res.Outcome != PowerBrokerOutcome.Applied) break;
        }
        return Task.FromResult<IReadOnlyList<PowerBrokerActionResult>>(results);
    }
}

internal sealed class WindowsNetworkAdapterDnsProvider : INetworkAdapterDnsProvider
{
    private static readonly string[] VirtualKeywords =
        ["loopback", "virtual", "hyper-v", "vethernet", "tap", "tun", "wireguard", "openvpn", "nordlynx", "tailscale", "zerotier", "hamachi", "wan miniport", "kernel debug", "teredo", "isatap", "vmware", "virtualbox", "bluetooth"];

    public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters()
    {
        var list = new List<AdapterDnsStateSnapshot>();
        try
        {
            foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (iface.OperationalStatus != OperationalStatus.Up || iface.NetworkInterfaceType is not (
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.Ethernet3Megabit or NetworkInterfaceType.FastEthernetT or
                    NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)) continue;
                string combined = $"{iface.Name} {iface.Description}";
                if (!VirtualKeywords.Any(kw => combined.Contains(kw, StringComparison.OrdinalIgnoreCase)) && Guid.TryParse(iface.Id, out var guid) && guid != Guid.Empty)
                    list.Add(ReadAdapterState(guid, iface.Name));
            }
        }
        catch { }
        return list;
    }

    public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action)
    {
        if (PowerBrokerClient.IsElevated()) return ElevatedActionExecutor.ExecuteAction(0, action, _ => null);
        var res = new PowerBrokerClient().ExecuteBatchAsync([action]).GetAwaiter().GetResult();
        return res.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult { Outcome = res.Outcome == PowerBrokerOutcome.Applied ? PowerBrokerOutcome.Failed : res.Outcome, Message = res.Message };
    }

    public async Task<IReadOnlyList<PowerBrokerActionResult>> ExecuteDnsBatchAsync(IReadOnlyList<PowerBrokerActionItem> actions)
    {
        if (actions.Count == 0) return Array.Empty<PowerBrokerActionResult>();
        if (PowerBrokerClient.IsElevated())
        {
            var results = new List<PowerBrokerActionResult>(actions.Count);
            for (int i = 0; i < actions.Count; i++)
            {
                var r = ElevatedActionExecutor.ExecuteAction(i, actions[i], _ => null);
                results.Add(r);
                if (r.Outcome != PowerBrokerOutcome.Applied) break;
            }
            return results;
        }
        var br = await new PowerBrokerClient().ExecuteBatchAsync(actions).ConfigureAwait(false);
        if (br.ActionResults.Count > 0) return br.ActionResults;
        var outcome = br.Outcome == PowerBrokerOutcome.Applied ? PowerBrokerOutcome.Failed : br.Outcome;
        string msg = string.IsNullOrWhiteSpace(br.Message) ? "The elevated broker did not apply the DNS change." : br.Message;
        return actions.Select((a, idx) => new PowerBrokerActionResult { Index = idx, ActionType = a.ActionType, Outcome = outcome, Message = msg }).ToArray();
    }

    private static AdapterDnsStateSnapshot ReadAdapterState(Guid interfaceGuid, string adapterName)
    {
        var snap = new AdapterDnsStateSnapshot { InterfaceGuid = interfaceGuid.ToString("D"), AdapterName = adapterName, UseDhcp = true };
        if (!OperatingSystem.IsWindows()) return snap;
        string g = interfaceGuid.ToString("B");
        var v4 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{g}");
        var v6 = ReadStaticServers($@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{g}");
        if (v4.Count > 0 || v6.Count > 0) { snap.UseDhcp = false; snap.Ipv4Servers = v4; snap.Ipv6Servers = v6; }
        snap.DohTemplate = ReadDohTemplate(g, v4, v6);
        return snap;
    }

    private static List<string> ReadStaticServers(string subKeyPath)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, false);
            return (key?.GetValue("NameServer")?.ToString() ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return []; }
    }

    private static string ReadDohTemplate(string guidBraced, IReadOnlyList<string> v4Servers, IReadOnlyList<string> v6Servers)
    {
        string root = $@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{guidBraced}\DohInterfaceSettings";
        foreach (string s in v4Servers) if (ReadDohEntry($@"{root}\Doh\{s}", s) is { Length: > 0 } tpl) return tpl;
        foreach (string s in v6Servers) if (ReadDohEntry($@"{root}\Doh6\{s}", s) is { Length: > 0 } tpl) return tpl;
        return string.Empty;
    }

    private static string ReadDohEntry(string subKeyPath, string ip)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, false);
            if (key == null) return string.Empty;
            if (key.GetValue("DohTemplate") is string tpl && !string.IsNullOrWhiteSpace(tpl)) return tpl.Trim();
            object? flags = key.GetValue("DohFlags");
            if (flags != null && Convert.ToInt64(flags) != 0)
            {
                using var wk = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DohWellKnownServers\{ip}", false);
                if (wk?.GetValue("Template") is string wkTpl && !string.IsNullOrWhiteSpace(wkTpl)) return wkTpl.Trim();
                return NetworkDnsPresets.All.FirstOrDefault(p => p.Ipv4Servers.Contains(ip, StringComparer.OrdinalIgnoreCase) || p.Ipv6Servers.Contains(ip, StringComparer.OrdinalIgnoreCase))?.DohTemplate ?? string.Empty;
            }
        }
        catch { }
        return string.Empty;
    }
}

public sealed class NetworkDnsOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
{
    private readonly INetworkAdapterDnsProvider _provider;
    public NetworkDnsOptimizer() : this(new WindowsNetworkAdapterDnsProvider()) { }
    internal NetworkDnsOptimizer(INetworkAdapterDnsProvider provider) => _provider = provider;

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
        return Task.FromResult($"{first.AdapterName}: {(first.UseDhcp ? "DHCP (Auto)" : $"{string.Join(", ", first.Ipv4Servers)}{(string.IsNullOrEmpty(first.DohTemplate) ? "" : " + DoH")}")}");
    }

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        var adapters = _provider.GetActivePhysicalAdapters();
        if (adapters.Count == 0) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "No Physical Adapters"));
        var selected = GetSelectedPreset();
        if (adapters.All(a => IsAlreadyMatchingPreset(a, selected)))
            return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, $"{adapters[0].AdapterName}: {selected.Id}", selected.Id));
        if (IdentifyPreset(adapters[0]) is { } match)
            return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, $"{adapters[0].AdapterName}: {match.Id}", match.Id));
        if (adapters.All(a => a.UseDhcp)) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, $"{adapters[0].AdapterName}: DHCP", "DHCP"));
        return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, $"{adapters[0].AdapterName}: {FormatObservedPresetOrState(adapters[0])}", JsonSerializer.Serialize(adapters[0])));
    }

    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
    {
        var preset = GetSelectedPreset();
        var prepared = new List<PreparedBrokerChange>();
        foreach (var adapter in _provider.GetActivePhysicalAdapters())
        {
            if (IsAlreadyMatchingPreset(adapter, preset)) continue;
            var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = adapter.InterfaceGuid, BeforeValue = JsonSerializer.Serialize(adapter), TargetValue = preset.Id });
            prepared.Add(new PreparedBrokerChange(this, item, new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns, SnapshotId = snapshot.Id, OptimizerId = Id, AdapterName = adapter.AdapterName,
                InterfaceGuid = adapter.InterfaceGuid, DnsPresetId = preset.Id, UseDhcp = false,
                Ipv4Servers = [.. preset.Ipv4Servers], Ipv6Servers = [.. preset.Ipv6Servers], DohTemplate = preset.DohTemplate
            }));
        }
        return prepared;
    }

    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults)
    {
        if (prepared.Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Active network adapters already use the selected DNS preset.");
        bool allApplied = true;
        string? firstError = null;
        var adaptersAfter = _provider.GetActivePhysicalAdapters().ToDictionary(a => a.InterfaceGuid, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < prepared.Count; i++)
        {
            var p = prepared[i];
            var brokerRes = actionResults.ElementAtOrDefault(i);
            string targetPreset = p.SnapshotItem.TargetValue;
            bool brokerApplied = brokerRes is { Outcome: PowerBrokerOutcome.Applied };
            bool hasLive = adaptersAfter.TryGetValue(p.SnapshotItem.TargetName, out var live);
            string liveDisplay = hasLive ? FormatObservedPresetOrState(live!) : string.Empty;
            bool ok = brokerApplied && hasLive && string.Equals(liveDisplay, targetPreset, StringComparison.OrdinalIgnoreCase);
            string observed = ok ? liveDisplay
                : hasLive ? (TryDeserializeState(p.SnapshotItem.BeforeValue) is { } before && StatesEqual(before, live!) ? p.SnapshotItem.BeforeValue : liveDisplay)
                : (brokerApplied ? targetPreset : p.SnapshotItem.BeforeValue);
            p.SnapshotItem.RecordObservedValue(observed, ok);
            if (!ok) { allApplied = false; if (string.IsNullOrWhiteSpace(firstError)) firstError = !string.IsNullOrWhiteSpace(brokerRes?.Message) ? brokerRes.Message : (actionResults.Count == 0 ? "The elevated broker did not confirm the DNS change." : null); }
        }
        return RegistryDwordChange.Result(this, allApplied ? OptimizerStatus.Success : OptimizerStatus.Failed,
            allApplied ? $"Applied {GetSelectedPreset().DisplayName} DNS and DoH settings." : (firstError ?? "Failed to update one or more network adapters."), target: GetSelectedPreset().Id);
    }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        if (_provider.GetActivePhysicalAdapters().Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Unsupported, "No active physical Ethernet or Wi-Fi adapters were detected.");
        var prepared = PrepareApplyBatch(snapshot, profile);
        if (prepared.Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Active physical adapters already use the selected DNS preset.");
        try { return FinalizeBatchApply(snapshot, prepared, await _provider.ExecuteDnsBatchAsync(prepared.Select(p => p.Action).ToArray()).ConfigureAwait(false)); }
        catch (OperationCanceledException) { foreach (var p in prepared) p.SnapshotItem.RecordObservedValue(p.SnapshotItem.BeforeValue, false); throw; }
        catch (Exception ex)
        {
            var failSlice = prepared.Select((p, i) => new PowerBrokerActionResult { Index = i, ActionType = p.Action.ActionType, Outcome = PowerBrokerOutcome.Failed, Message = ex.Message }).ToArray();
            FinalizeBatchApply(snapshot, prepared, failSlice);
            throw;
        }
    }

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
    {
        if (!item.NeedsRestore) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No network DNS change requires restoration."));
        var before = TryDeserializeState(item.BeforeValue);
        if (before == null || string.IsNullOrWhiteSpace(before.InterfaceGuid)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Snapshot does not contain a valid adapter DNS backup."));
        var live = _provider.GetActivePhysicalAdapters().FirstOrDefault(a => string.Equals(a.InterfaceGuid, before.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
        if (live == null) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"Adapter '{before.AdapterName}' is not currently connected. Reconnect it and retry restore."));
        if (StatesEqual(live, before)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, $"Adapter '{before.AdapterName}' already has its original DNS configuration.", alreadySatisfied: true));
        if (RestoreValueGuard.Check(this, item, FormatObservedPresetOrState(live)) is { } guarded) return Task.FromResult(guarded);

        var res = _provider.ExecuteDnsAction(new PowerBrokerActionItem
        {
            ActionType = PowerBrokerActionType.SetNetworkAdapterDns, SnapshotId = snapshot.Id, OptimizerId = Id, AdapterName = before.AdapterName, InterfaceGuid = before.InterfaceGuid,
            UseDhcp = before.UseDhcp, Ipv4Servers = [.. before.Ipv4Servers], Ipv6Servers = [.. before.Ipv6Servers], DohTemplate = before.DohTemplate ?? string.Empty,
            ExpectedCurrentValue = FormatObservedPresetOrState(live), IsRestore = true
        });
        return Task.FromResult(res.Outcome == PowerBrokerOutcome.Applied
            ? RegistryDwordChange.Result(this, OptimizerStatus.Success, $"Restored DNS configuration on '{before.AdapterName}'.")
            : RegistryDwordChange.Result(this, OptimizerStatus.Failed, res.Message));
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
            "No network DNS changes require restoration.", "Restored original DNS configuration.", "Original DNS configuration already active.");

    private static AdapterDnsStateSnapshot? TryDeserializeState(string json) { try { return JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(json); } catch { return null; } }
    private static DnsPresetDefinition GetSelectedPreset() => NetworkDnsPresets.FindPreset(ConfigurationManager.Current.PreferredDnsPreset) ?? NetworkDnsPresets.Cloudflare;
    private static DnsPresetDefinition? IdentifyPreset(AdapterDnsStateSnapshot adapter) => adapter.UseDhcp ? null : NetworkDnsPresets.All.FirstOrDefault(p => IsAlreadyMatchingPreset(adapter, p));
    private static string NormalizeDohTemplate(string? template) => (template ?? string.Empty).Trim();

    private static bool IsAlreadyMatchingPreset(AdapterDnsStateSnapshot a, DnsPresetDefinition p)
    {
        if (a.UseDhcp) return false;
        bool hasV4 = a.Ipv4Servers.Count > 0, hasV6 = a.Ipv6Servers.Count > 0;
        if (!hasV4 && !hasV6) return false;
        bool v4Ok = !hasV4 || a.Ipv4Servers.SequenceEqual(p.Ipv4Servers, StringComparer.OrdinalIgnoreCase);
        bool v6Ok = !hasV6 || a.Ipv6Servers.SequenceEqual(p.Ipv6Servers, StringComparer.OrdinalIgnoreCase);
        return v4Ok && v6Ok && string.Equals(NormalizeDohTemplate(a.DohTemplate), NormalizeDohTemplate(p.DohTemplate), StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatObservedPresetOrState(AdapterDnsStateSnapshot a)
    {
        if (IdentifyPreset(a) is { } preset) return preset.Id;
        if (a.UseDhcp) return "DHCP";
        string servers = string.Join(",", a.Ipv4Servers.Concat(a.Ipv6Servers));
        string doh = NormalizeDohTemplate(a.DohTemplate);
        return string.IsNullOrEmpty(doh) ? servers : $"{servers} (DoH:{doh})";
    }

    private static bool StatesEqual(AdapterDnsStateSnapshot a, AdapterDnsStateSnapshot b) =>
        a.UseDhcp == b.UseDhcp && a.Ipv4Servers.SequenceEqual(b.Ipv4Servers, StringComparer.OrdinalIgnoreCase) &&
        a.Ipv6Servers.SequenceEqual(b.Ipv6Servers, StringComparer.OrdinalIgnoreCase) &&
        string.Equals(NormalizeDohTemplate(a.DohTemplate), NormalizeDohTemplate(b.DohTemplate), StringComparison.OrdinalIgnoreCase);
}
