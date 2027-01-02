using System;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class DebloatClassifierTests
    {
        [Fact]
        public async Task AppxClassifier_ProtectsCoreSystemApplications()
        {
            using var isolation = new TestDataIsolation("debloat-classifier");
            var debloat = new DebloatManager();
            var packages = await debloat.ScanPackagesAsync();

            Assert.NotEmpty(packages.Packages);
            foreach (var pkg in packages.Packages)
            {
                if (pkg.Name.Contains("Calculator") || pkg.Name.Contains("WindowsStore") || pkg.Name.Contains("Terminal"))
                {
                    Assert.NotEqual(PackageRecommendation.Remove, pkg.Recommendation);
                    Assert.False(pkg.IsRemovable);
                }
            }
        }
    }
}
