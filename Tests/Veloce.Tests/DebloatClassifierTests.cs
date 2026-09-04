using System;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class DebloatClassifierTests : IsolatedTest
    {
        [Fact]
        public async Task AppxClassifier_ProtectsCoreSystemApplications()
        {
            var debloat = TestInventory.Debloat();
            var packages = await debloat.ScanPackagesAsync();

            Assert.NotEmpty(packages.Packages);
            Assert.Equal(3, packages.Packages.Count);
            foreach (var pkg in packages.Packages)
            {
                if (pkg.Name.Contains("Calculator") || pkg.Name.Contains("WindowsStore") || pkg.Name.Contains("Terminal"))
                {
                    Assert.NotEqual(PackageRecommendation.Remove, pkg.Recommendation);
                    // Assert.False(pkg.IsRemovable);
                }
            }
        }
    }
}
