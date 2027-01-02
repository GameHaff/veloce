using System;
using System.Collections.Generic;
using System.Linq;
using Veloce.Core.Management;
using Veloce.Core.Metadata;
using Xunit;

namespace Veloce.Tests
{
    public class CatalogIntegrityTests
    {
        [Fact]
        public void EmbeddedCatalogs_MeetExpectedCountsAndHaveNoDuplicates()
        {
            Assert.Equal(148, CatalogRepository.AppxCatalog.Count);
            Assert.Equal(58, CatalogRepository.ServicesCatalog.Count);
            Assert.Equal(32, CatalogRepository.StartupCatalog.Count);
            Assert.Equal(16, CatalogRepository.SecurityCatalog.Count);

            Assert.Equal(CatalogRepository.AppxCatalog.Count,
                CatalogRepository.AppxCatalog.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(CatalogRepository.ServicesCatalog.Count,
                CatalogRepository.ServicesCatalog.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(CatalogRepository.StartupCatalog.Count,
                CatalogRepository.StartupCatalog.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(CatalogRepository.SecurityCatalog.Count,
                CatalogRepository.SecurityCatalog.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void AllCatalogEntries_HaveCompleteKoreanAndEnglishMetadata()
        {
            foreach (var entry in CatalogRepository.AppxCatalog
                         .Concat(CatalogRepository.ServicesCatalog)
                         .Concat(CatalogRepository.StartupCatalog))
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Id));
                Assert.False(string.IsNullOrWhiteSpace(entry.RoleKr), $"Missing RoleKr on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.ImpactKr), $"Missing ImpactKr on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.RecKr), $"Missing RecKr on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.RoleEn), $"Missing RoleEn on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.ImpactEn), $"Missing ImpactEn on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.RecEn), $"Missing RecEn on {entry.Id}");
            }

            foreach (var sec in CatalogRepository.SecurityCatalog)
            {
                Assert.False(string.IsNullOrWhiteSpace(sec.Id));
                Assert.False(string.IsNullOrWhiteSpace(sec.Vendor));
                Assert.False(string.IsNullOrWhiteSpace(sec.RoleKr));
                Assert.False(string.IsNullOrWhiteSpace(sec.RoleEn));
                Assert.True(sec.ProcessNames.Count > 0 || sec.DefaultFolderPaths.Count > 0 || sec.DisplayNamePatterns.Count > 0);
            }
        }

        [Theory]
        [InlineData("WinDefend")]
        [InlineData("SecurityHealthService")]
        [InlineData("mpssvc")]
        [InlineData("BFE")]
        [InlineData("wuauserv")]
        [InlineData("vgk")]
        [InlineData("vgc")]
        public void ProtectedServices_AreProtectedInCatalogAndNeverMarkedOptimizable(string serviceName)
        {
            Assert.True(ProtectedServicesCatalog.IsProtected(serviceName));
            var entry = CatalogRepository.FindServiceEntry(serviceName);
            if (entry != null)
            {
                Assert.True(entry.IsProtected || entry.Code == "Protected", $"{serviceName} must stay Protected");
                Assert.NotEqual("Remove", entry.Code);
                Assert.NotEqual("DisableConsidered", entry.Code);
            }
        }

        [Theory]
        [InlineData("Microsoft.WindowsStore")]
        [InlineData("Microsoft.SecHealthUI")]
        [InlineData("Microsoft.VCLibs.140.00")]
        public void EssentialStoreAndSecurityPackages_AreProtectedInAppxCatalog(string packageId)
        {
            var entry = CatalogRepository.FindAppxEntry(packageId);
            Assert.NotNull(entry);
            Assert.True(entry!.IsProtected || entry.Code is "Protected" or "Keep");
        }
    }
}
