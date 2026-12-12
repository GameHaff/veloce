using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Veloce.Core.PowerBroker;

public sealed record DnsPresetDefinition(string Id, string DisplayName, IReadOnlyList<string> Ipv4Servers, IReadOnlyList<string> Ipv6Servers, string DohTemplate);

public sealed class AdapterDnsStateSnapshot
{
    public string InterfaceGuid { get; set; } = string.Empty;
    public string AdapterName { get; set; } = string.Empty;
    public bool UseDhcp { get; set; }
    public List<string> Ipv4Servers { get; set; } = [];
    public List<string> Ipv6Servers { get; set; } = [];
    public string DohTemplate { get; set; } = string.Empty;
}

public static class NetworkDnsPresets
{
    public static readonly DnsPresetDefinition Cloudflare = new("Cloudflare", "Cloudflare (1.1.1.1)", ["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111", "2606:4700:4700::1001"], "https://cloudflare-dns.com/dns-query");
    public static readonly DnsPresetDefinition Google = new("Google", "Google Public DNS (8.8.8.8)", ["8.8.8.8", "8.8.4.4"], ["2001:4860:4860::8888", "2001:4860:4860::8844"], "https://dns.google/dns-query");
    public static readonly DnsPresetDefinition Quad9 = new("Quad9", "Quad9 Security (9.9.9.9)", ["9.9.9.9", "149.112.112.112"], ["2620:fe::fe", "2620:fe::9"], "https://dns.quad9.net/dns-query");
    public static readonly IReadOnlyList<DnsPresetDefinition> All = [Cloudflare, Google, Quad9];

    public static DnsPresetDefinition? FindPreset(string? id) => string.IsNullOrWhiteSpace(id)
        ? null : All.FirstOrDefault(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsSafeDnsAddress(string? candidate, AddressFamily expectedFamily)
    {
        if (string.IsNullOrWhiteSpace(candidate) || !IPAddress.TryParse(candidate.Trim(), out var ip) || ip.AddressFamily != expectedFamily) return false;
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
            ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.None) || ip.Equals(IPAddress.IPv6None)) return false;
        return expectedFamily != AddressFamily.InterNetworkV6 || (!ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast && !ip.IsIPv6SiteLocal);
    }

    public static bool IsAllowedPresetPayload(string? presetId, IReadOnlyList<string> ipv4, IReadOnlyList<string> ipv6, string? dohTemplate) =>
        FindPreset(presetId) is { } p && p.Ipv4Servers.SequenceEqual(ipv4 ?? [], StringComparer.OrdinalIgnoreCase) &&
        p.Ipv6Servers.SequenceEqual(ipv6 ?? [], StringComparer.OrdinalIgnoreCase) && string.Equals(p.DohTemplate, dohTemplate ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Canonical display of one adapter's DNS state, shared by the optimizer,
/// the broker validator and the broker executor so the "expected current
/// value" comparison always includes the DoH template.
/// </summary>
public static class DnsStateDisplay
{
    public static string NormalizeDohTemplate(string? template) => (template ?? string.Empty).Trim();

    public static bool MatchesPreset(AdapterDnsStateSnapshot adapter, DnsPresetDefinition preset) =>
        !adapter.UseDhcp &&
        adapter.Ipv4Servers.SequenceEqual(preset.Ipv4Servers, StringComparer.OrdinalIgnoreCase) &&
        (adapter.Ipv6Servers.Count == 0 ||
         adapter.Ipv6Servers.SequenceEqual(preset.Ipv6Servers, StringComparer.OrdinalIgnoreCase)) &&
        string.Equals(NormalizeDohTemplate(adapter.DohTemplate),
            NormalizeDohTemplate(preset.DohTemplate), StringComparison.OrdinalIgnoreCase);

    public static DnsPresetDefinition? IdentifyPreset(AdapterDnsStateSnapshot adapter) =>
        adapter.UseDhcp ? null : NetworkDnsPresets.All.FirstOrDefault(p => MatchesPreset(adapter, p));

    public static string Format(AdapterDnsStateSnapshot adapter)
    {
        if (IdentifyPreset(adapter) is { } preset) return preset.Id;
        if (adapter.UseDhcp) return "DHCP";
        string servers = string.Join(",", adapter.Ipv4Servers);
        string doh = NormalizeDohTemplate(adapter.DohTemplate);
        return doh.Length == 0 ? servers : $"{servers} (DoH:{doh})";
    }

    public static bool StatesEqual(AdapterDnsStateSnapshot a, AdapterDnsStateSnapshot b) =>
        a.UseDhcp == b.UseDhcp &&
        a.Ipv4Servers.SequenceEqual(b.Ipv4Servers, StringComparer.OrdinalIgnoreCase) &&
        a.Ipv6Servers.SequenceEqual(b.Ipv6Servers, StringComparer.OrdinalIgnoreCase) &&
        string.Equals(NormalizeDohTemplate(a.DohTemplate),
            NormalizeDohTemplate(b.DohTemplate), StringComparison.OrdinalIgnoreCase);
}
