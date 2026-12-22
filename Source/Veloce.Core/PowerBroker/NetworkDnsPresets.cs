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
        if (string.IsNullOrWhiteSpace(candidate) || !string.Equals(candidate, candidate.Trim(), StringComparison.Ordinal) ||
            candidate.Any(char.IsControl) || candidate.Contains('%', StringComparison.Ordinal) ||
            !IPAddress.TryParse(candidate, out var ip) || ip.AddressFamily != expectedFamily) return false;
        if (ip.IsIPv4MappedToIPv6) return IsSafeDnsAddress(ip.MapToIPv4().ToString(), AddressFamily.InterNetwork);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
            ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.None) || ip.Equals(IPAddress.IPv6None)) return false;
        if (expectedFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0 || (b[0] & 0xF0) == 0xE0) return false;
            return true;
        }
        return !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast && !ip.IsIPv6SiteLocal;
    }

    public static bool IsValidRestoreDnsAddress(string? candidate, AddressFamily expectedFamily) =>
        !string.IsNullOrWhiteSpace(candidate) && string.Equals(candidate, candidate.Trim(), StringComparison.Ordinal) &&
        !candidate.Any(char.IsControl) && !candidate.Contains('%', StringComparison.Ordinal) &&
        IPAddress.TryParse(candidate, out var ip) && ip.AddressFamily == expectedFamily;

    public static bool IsAllowedPresetPayload(string? presetId, IReadOnlyList<string> ipv4, IReadOnlyList<string> ipv6, string? dohTemplate) =>
        FindPreset(presetId) is { } p && p.Ipv4Servers.SequenceEqual(ipv4 ?? [], StringComparer.OrdinalIgnoreCase) &&
        p.Ipv6Servers.SequenceEqual(ipv6 ?? [], StringComparer.OrdinalIgnoreCase) && string.Equals(p.DohTemplate, dohTemplate ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
