using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Veloce.Core.Metadata;

public sealed class CatalogMetadataEntry
{
    public string Id { get; set; } = string.Empty;
    public string MatchMode { get; set; } = "Exact";
    public string Publisher { get; set; } = string.Empty;
    public string RoleKr { get; set; } = string.Empty;
    public string ImpactKr { get; set; } = string.Empty;
    public string RecKr { get; set; } = string.Empty;
    public string RiskKr { get; set; } = string.Empty;
    public string Code { get; set; } = "Keep";
    public string RiskLevel { get; set; } = "Low";
    public bool IsProtected { get; set; }
    public string RoleEn { get; set; } = string.Empty;
    public string ImpactEn { get; set; } = string.Empty;
    public string RecEn { get; set; } = string.Empty;
    public string RiskEn { get; set; } = string.Empty;
}

public sealed class SecurityCatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public List<string> ProcessNames { get; set; } = [];
    public List<string> DefaultFolderPaths { get; set; } = [];
    public List<string> UninstallerFileNames { get; set; } = [];
    public List<string> DisplayNamePatterns { get; set; } = [];
    public List<string> PublisherPatterns { get; set; } = [];
    public string RoleKr { get; set; } = string.Empty;
    public string ImpactKr { get; set; } = string.Empty;
    public string RecKr { get; set; } = string.Empty;
    public string RiskKr { get; set; } = string.Empty;
    public string Code { get; set; } = "Optional";
    public string RiskLevel { get; set; } = "Low";
    public string RoleEn { get; set; } = string.Empty;
    public string ImpactEn { get; set; } = string.Empty;
    public string RecEn { get; set; } = string.Empty;
    public string RiskEn { get; set; } = string.Empty;
}

public static class CatalogRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> AppxLazy = new(() => Load<CatalogMetadataEntry>("Veloce.Core.Catalogs.appx-catalog.json"));
    private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> ServicesLazy = new(() => Load<CatalogMetadataEntry>("Veloce.Core.Catalogs.services-catalog.json"));
    private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> StartupLazy = new(() => Load<CatalogMetadataEntry>("Veloce.Core.Catalogs.startup-catalog.json"));
    private static readonly Lazy<IReadOnlyList<SecurityCatalogEntry>> SecurityLazy = new(() => Load<SecurityCatalogEntry>("Veloce.Core.Catalogs.korean-security-catalog.json"));

    public static IReadOnlyList<CatalogMetadataEntry> AppxCatalog => AppxLazy.Value;
    public static IReadOnlyList<CatalogMetadataEntry> ServicesCatalog => ServicesLazy.Value;
    public static IReadOnlyList<CatalogMetadataEntry> StartupCatalog => StartupLazy.Value;
    public static IReadOnlyList<SecurityCatalogEntry> SecurityCatalog => SecurityLazy.Value;

    public static CatalogMetadataEntry? FindAppxEntry(string packageName) => string.IsNullOrWhiteSpace(packageName) ? null
        : AppxCatalog.FirstOrDefault(e => !string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) && string.Equals(packageName, e.Id, StringComparison.OrdinalIgnoreCase))
        ?? AppxCatalog.FirstOrDefault(e => string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) && packageName.StartsWith(e.Id, StringComparison.OrdinalIgnoreCase));

    public static CatalogMetadataEntry? FindServiceEntry(string serviceName) => string.IsNullOrWhiteSpace(serviceName) ? null
        : ServicesCatalog.FirstOrDefault(e => string.Equals(e.Id, serviceName, StringComparison.OrdinalIgnoreCase));

    public static CatalogMetadataEntry? FindStartupEntry(string name) => string.IsNullOrWhiteSpace(name) ? null
        : StartupCatalog.FirstOrDefault(e => !string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) && string.Equals(name, e.Id, StringComparison.OrdinalIgnoreCase))
        ?? StartupCatalog.FirstOrDefault(e => string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) && name.StartsWith(e.Id, StringComparison.OrdinalIgnoreCase))
        ?? StartupCatalog.FirstOrDefault(e => string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) && name.Contains(e.Id, StringComparison.OrdinalIgnoreCase));

    public static SecurityCatalogEntry? FindSecurityEntry(string name) => string.IsNullOrWhiteSpace(name) ? null
        : SecurityCatalog.FirstOrDefault(e => string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase) ||
            name.Contains(e.Id, StringComparison.OrdinalIgnoreCase) || e.DisplayNamePatterns.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase)));

    private static bool Matches(string target, CatalogMetadataEntry e) =>
        string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase)
            ? target.StartsWith(e.Id, StringComparison.OrdinalIgnoreCase)
            : string.Equals(target, e.Id, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<T> Load<T>(string resourceName)
    {
        using var stream = typeof(CatalogRepository).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded catalog resource '{resourceName}'.");
        using var reader = new StreamReader(stream);
        var list = JsonSerializer.Deserialize<List<T>>(reader.ReadToEnd(), JsonOpts)
            ?? throw new InvalidDataException($"Catalog resource '{resourceName}' deserialized to null.");
        if (list.Count == 0) throw new InvalidDataException($"Catalog resource '{resourceName}' cannot be empty.");
        return list.AsReadOnly();
    }
}
