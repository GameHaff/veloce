using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Veloce.Core.PowerBroker
{
    public sealed record DnsPresetDefinition(
        string Id,
        string DisplayName,
        IReadOnlyList<string> Ipv4Servers,
        IReadOnlyList<string> Ipv6Servers,
        string DohTemplate);

    public sealed class AdapterDnsStateSnapshot
    {
        public string InterfaceGuid { get; set; } = string.Empty;
        public string AdapterName { get; set; } = string.Empty;
        public bool UseDhcp { get; set; }
        public List<string> Ipv4Servers { get; set; } = new();
        public List<string> Ipv6Servers { get; set; } = new();
        public string DohTemplate { get; set; } = string.Empty;
    }

    public static class NetworkDnsPresets
    {
        public static readonly DnsPresetDefinition Cloudflare = new(
            "Cloudflare",
            "Cloudflare (1.1.1.1)",
            new[] { "1.1.1.1", "1.0.0.1" },
            new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" },
            "https://cloudflare-dns.com/dns-query");

        public static readonly DnsPresetDefinition Google = new(
            "Google",
            "Google Public DNS (8.8.8.8)",
            new[] { "8.8.8.8", "8.8.4.4" },
            new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" },
            "https://dns.google/dns-query");

        public static readonly DnsPresetDefinition Quad9 = new(
            "Quad9",
            "Quad9 Security (9.9.9.9)",
            new[] { "9.9.9.9", "149.112.112.112" },
            new[] { "2620:fe::fe", "2620:fe::9" },
            "https://dns.quad9.net/dns-query");

        public static readonly IReadOnlyList<DnsPresetDefinition> All = new[] { Cloudflare, Google, Quad9 };

        public static DnsPresetDefinition? FindPreset(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return All.FirstOrDefault(p => string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsSafeDnsAddress(string? candidate, AddressFamily expectedFamily)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            if (!IPAddress.TryParse(candidate.Trim(), out var ip)) return false;
            if (ip.AddressFamily != expectedFamily) return false;
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
                ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.None) || ip.Equals(IPAddress.IPv6None))
                return false;
            if (expectedFamily == AddressFamily.InterNetworkV6 &&
                (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal))
                return false;
            return true;
        }

        public static bool IsAllowedPresetPayload(string? presetId, IReadOnlyList<string> ipv4, IReadOnlyList<string> ipv6, string? dohTemplate)
        {
            var preset = FindPreset(presetId);
            if (preset == null) return false;
            if (!preset.Ipv4Servers.SequenceEqual(ipv4 ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase))
                return false;
            if (!preset.Ipv6Servers.SequenceEqual(ipv6 ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase))
                return false;
            return string.Equals(preset.DohTemplate, dohTemplate ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }
}
