using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Veloce.Core.Metadata
{
    public sealed class CatalogMetadataEntry
    {
        public string Id { get; set; } = string.Empty;
        public string MatchMode { get; set; } = "Exact"; // Exact | Prefix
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
        public List<string> ProcessNames { get; set; } = new();
        public List<string> DefaultFolderPaths { get; set; } = new();
        public List<string> UninstallerFileNames { get; set; } = new();
        public List<string> DisplayNamePatterns { get; set; } = new();
        public List<string> PublisherPatterns { get; set; } = new();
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

    /// <summary>
    /// Loads signed-assembly embedded JSON catalogs strictly from Veloce.Core's manifest
    /// resources. Writable disk paths are never consulted.
    /// </summary>
    public static class CatalogRepository
    {
        private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> AppxLazy =
            new(() => LoadEmbeddedList<CatalogMetadataEntry>("Veloce.Core.Catalogs.appx-catalog.json"));

        private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> ServicesLazy =
            new(() => LoadEmbeddedList<CatalogMetadataEntry>("Veloce.Core.Catalogs.services-catalog.json"));

        private static readonly Lazy<IReadOnlyList<CatalogMetadataEntry>> StartupLazy =
            new(() => LoadEmbeddedList<CatalogMetadataEntry>("Veloce.Core.Catalogs.startup-catalog.json"));

        private static readonly Lazy<IReadOnlyList<SecurityCatalogEntry>> SecurityLazy =
            new(() => LoadEmbeddedList<SecurityCatalogEntry>("Veloce.Core.Catalogs.korean-security-catalog.json"));

        public static IReadOnlyList<CatalogMetadataEntry> AppxCatalog => AppxLazy.Value;
        public static IReadOnlyList<CatalogMetadataEntry> ServicesCatalog => ServicesLazy.Value;
        public static IReadOnlyList<CatalogMetadataEntry> StartupCatalog => StartupLazy.Value;
        public static IReadOnlyList<SecurityCatalogEntry> SecurityCatalog => SecurityLazy.Value;

        public static CatalogMetadataEntry? FindAppxEntry(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName)) return null;
            return AppxCatalog.FirstOrDefault(e => Matches(packageName, e))
                ?? AppxCatalog.FirstOrDefault(e =>
                    string.Equals(e.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase) &&
                    packageName.StartsWith(e.Id, StringComparison.OrdinalIgnoreCase));
        }

        public static CatalogMetadataEntry? FindServiceEntry(string serviceName)
        {
            if (string.IsNullOrWhiteSpace(serviceName)) return null;
            return ServicesCatalog.FirstOrDefault(e =>
                string.Equals(e.Id, serviceName, StringComparison.OrdinalIgnoreCase));
        }

        public static CatalogMetadataEntry? FindStartupEntry(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return StartupCatalog.FirstOrDefault(e => Matches(name, e))
                ?? StartupCatalog.FirstOrDefault(e => name.Contains(e.Id, StringComparison.OrdinalIgnoreCase));
        }

        public static SecurityCatalogEntry? FindSecurityEntry(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return SecurityCatalog.FirstOrDefault(e =>
                string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase) ||
                name.Contains(e.Id, StringComparison.OrdinalIgnoreCase) ||
                e.DisplayNamePatterns.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase)));
        }

        private static bool Matches(string target, CatalogMetadataEntry entry)
        {
            if (string.Equals(entry.MatchMode, "Prefix", StringComparison.OrdinalIgnoreCase))
                return target.StartsWith(entry.Id, StringComparison.OrdinalIgnoreCase);
            return string.Equals(target, entry.Id, StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<T> LoadEmbeddedList<T>(string resourceName)
        {
            var assembly = typeof(CatalogRepository).Assembly;
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Missing embedded catalog resource '{resourceName}'.");
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            var list = JsonSerializer.Deserialize<List<T>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? throw new InvalidDataException($"Catalog resource '{resourceName}' deserialized to null.");

            if (list.Count == 0)
                throw new InvalidDataException($"Catalog resource '{resourceName}' cannot be empty.");

            return list.AsReadOnly();
        }
    }
}
