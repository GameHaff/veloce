using Veloce.Core.Localization;
using Veloce.Core.Metadata;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Items without a curated explanation now show the description Windows keeps for them
    /// (service description, executable file description, AppX manifest) instead of a generic line.
    /// </summary>
    public class SystemDescriptionTests
    {
        [Theory]
        [InlineData("\"C:\\Program Files\\Steam\\steam.exe\" -silent", "C:\\Program Files\\Steam\\steam.exe")]
        [InlineData("C:\\Program Files\\App Dir\\app.exe /min", "C:\\Program Files\\App Dir\\app.exe")]
        [InlineData("C:\\Users\\me\\Startup\\Discord.lnk", "C:\\Users\\me\\Startup\\Discord.lnk")]
        [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
        [InlineData("", null)]
        public void ExtractExecutablePath_HandlesRunKeyFormats(string command, string? expected)
        {
            Assert.Equal(expected, SystemDescriptionProvider.ExtractExecutablePath(command));
        }

        [Fact]
        public void ParseManifest_ReadsPropertiesAndVisualElements_IgnoringNamespaces()
        {
            const string xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Package xmlns=""http://schemas.microsoft.com/appx/manifest/foundation/windows10""
         xmlns:uap=""http://schemas.microsoft.com/appx/manifest/uap/windows10"">
  <Properties>
    <DisplayName>ms-resource:AppName</DisplayName>
    <PublisherDisplayName>Microsoft Corporation</PublisherDisplayName>
  </Properties>
  <Applications>
    <Application Id=""App"">
      <uap:VisualElements DisplayName=""ms-resource:AppName"" Description=""ms-resource:AppDescription"" />
    </Application>
  </Applications>
</Package>";
            var texts = SystemDescriptionProvider.ParseManifest(xml);
            Assert.Equal("ms-resource:AppName", texts.DisplayName);
            Assert.Equal("ms-resource:AppDescription", texts.Description);
            Assert.Equal("Microsoft Corporation", texts.PublisherDisplayName);
        }

        [Theory]
        [InlineData("Plain text", "Plain text")]
        [InlineData("ms-resource:AppDescription", "@{Pkg_1.0_x64__abc? ms-resource://Microsoft.Pkg/Resources/AppDescription}")]
        [InlineData("ms-resource:Strings/Desc", "@{Pkg_1.0_x64__abc? ms-resource://Microsoft.Pkg/Strings/Desc}")]
        [InlineData("ms-resource:/Strings/Desc", "@{Pkg_1.0_x64__abc? ms-resource://Microsoft.Pkg/Strings/Desc}")]
        [InlineData("ms-resource://Other/Res/X", "@{Pkg_1.0_x64__abc? ms-resource://Other/Res/X}")]
        public void ToIndirectResourceString_BuildsShellResourceReferences(string value, string expected)
        {
            Assert.Equal(expected, SystemDescriptionProvider.ToIndirectResourceString(value, "Microsoft.Pkg", "Pkg_1.0_x64__abc"));
        }

        [Fact]
        public void UnknownService_UsesWindowsDescription_AndStaysNeedsReview()
        {
            var system = new SystemItemInfo("이 서비스는 무선 연결을 관리합니다.", null);
            var exp = ExplanationMetadataRepository.GetServiceExplanation("VeloceTestUnknownService", "ko-KR", system);

            Assert.Equal("이 서비스는 무선 연결을 관리합니다.", exp.RoleDescription);
            Assert.Contains("Windows 제공 설명", exp.SourceInfo);
            // A description is not a recommendation: unknown services are never marked optimizable.
            Assert.Equal("NeedsReview", exp.RecommendationCode);
        }

        [Fact]
        public void UnknownPackage_UsesManifestDescriptionAndPublisher()
        {
            var system = new SystemItemInfo("Netflix", "Netflix, Inc.");
            var exp = ExplanationMetadataRepository.GetDebloatExplanation("4DF9E0F8.Netflix", "en-US", system);

            Assert.Equal("Netflix", exp.RoleDescription);
            Assert.Equal("Netflix, Inc.", exp.Publisher);
            Assert.Equal("NeedsReview", exp.RecommendationCode);
            Assert.Contains("package manifest", exp.SourceInfo);
        }

        [Fact]
        public void UnknownStartupItem_UsesFileDescriptionAndCompany()
        {
            var system = new SystemItemInfo("Steam Client Bootstrapper", "Valve Corporation");
            var exp = ExplanationMetadataRepository.GetStartupExplanation("VeloceTestUnknownStartup", "en-US", system);

            Assert.StartsWith("Steam Client Bootstrapper", exp.RoleDescription);
            Assert.Equal("Valve Corporation", exp.Publisher);
        }

        [Fact]
        public void CuratedEntry_WinsOverWindowsDescription()
        {
            var system = new SystemItemInfo("Windows text", "Someone");
            var curated = ExplanationMetadataRepository.GetDebloatExplanation("Microsoft.XboxGamingOverlay", "en-US");
            var withSystem = ExplanationMetadataRepository.GetDebloatExplanation("Microsoft.XboxGamingOverlay", "en-US", system);

            Assert.Equal(curated.RoleDescription, withSystem.RoleDescription);
            Assert.Equal(curated.Publisher, withSystem.Publisher);
        }

        [Fact]
        public void LanguageSwitch_KeepsWindowsDescription()
        {
            var loc = LocalizationManager.Instance;
            try
            {
                var item = new WindowsServiceItem
                {
                    ServiceName = "VeloceTestUnknownService",
                    SystemInfo = new SystemItemInfo("Windows-provided text", null)
                };
                loc.CurrentLanguage = "ko-KR";
                ServiceManager.ApplyLocalizedTexts(item);
                Assert.Equal("Windows-provided text", item.RoleDescription);

                loc.CurrentLanguage = "en-US";
                ServiceManager.ApplyLocalizedTexts(item);
                Assert.Equal("Windows-provided text", item.RoleDescription);
            }
            finally
            {
                loc.CurrentLanguage = "ko-KR";
            }
        }

        // Vendor services (Acer, Intel, ...) often have no Description; their binary's file
        // description is used instead, so the binary path must be resolved from ImagePath/ServiceDll.
        [Theory]
        [InlineData("\"C:\\Program Files\\Acer\\ACS.exe\" -run", "C:\\Program Files\\Acer\\ACS.exe")]
        [InlineData("C:\\Program Files\\Intel\\Intel Service.exe /svc", "C:\\Program Files\\Intel\\Intel Service.exe")]
        [InlineData("%SystemRoot%\\system32\\svchost.exe -k netsvcs -p", "C:\\Windows\\system32\\svchost.exe")]
        [InlineData("\\SystemRoot\\System32\\drivers\\x.sys", "C:\\Windows\\System32\\drivers\\x.sys")]
        [InlineData("System32\\svchost.exe -k LocalService", "C:\\Windows\\System32\\svchost.exe")]
        [InlineData("\\??\\C:\\Tools\\svc.exe", "C:\\Tools\\svc.exe")]
        [InlineData("%SystemRoot%\\System32\\wuaueng.dll", "C:\\Windows\\System32\\wuaueng.dll")]
        [InlineData("", null)]
        public void ResolveServiceBinaryPath_HandlesRegistryFormats(string imagePath, string? expected)
        {
            Assert.Equal(expected, SystemDescriptionProvider.ResolveServiceBinaryPath(imagePath, "C:\\Windows"));
        }

        [Theory]
        [InlineData("C:\\Windows\\System32\\svchost.exe", true)]
        [InlineData("C:\\Windows\\System32\\dllhost.exe", true)]
        [InlineData("C:\\Program Files\\Acer\\ACS.exe", false)]
        public void IsSharedServiceHost_DetectsHostsThatSayNothingAboutTheService(string path, bool expected)
        {
            Assert.Equal(expected, SystemDescriptionProvider.IsSharedServiceHost(path));
        }

        [Fact]
        public void UnknownService_UsesBinaryCompanyAsPublisher()
        {
            var exp = ExplanationMetadataRepository.GetServiceExplanation("VeloceTestUnknownService", "ko-KR",
                new SystemItemInfo("Acer Care Center Service", "Acer Incorporated"));
            Assert.Equal("Acer Care Center Service", exp.RoleDescription);
            Assert.Equal("Acer Incorporated", exp.Publisher);
            Assert.Contains("서비스 설명", exp.SourceInfo);

            var fromFile = ExplanationMetadataRepository.GetServiceExplanation("VeloceTestUnknownService", "ko-KR",
                new SystemItemInfo("Acer Care Center Software Component", "Acer Incorporated", FromFileInfo: true));
            Assert.Contains("실행 파일 정보", fromFile.SourceInfo);
            Assert.Equal("Acer Incorporated", fromFile.Publisher);
        }

        /// <summary>
        /// Refilling texts must notify the item's bindings (empty property name = all properties),
        /// so rows update in place on a language switch instead of the lists being rebuilt.
        /// </summary>
        [Fact]
        public void ApplyLocalizedTexts_NotifiesAllBindings()
        {
            int Count(System.ComponentModel.INotifyPropertyChanged item, System.Action apply)
            {
                int n = 0;
                item.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) n++; };
                apply();
                return n;
            }

            var service = new WindowsServiceItem { ServiceName = "X" };
            var startup = new StartupItem { Name = "X" };
            var package = new AppxPackageItem { Name = "X" };
            var module = new DetectedSecurityModule { Name = "X" };
            var cleaner = new Veloce.Cleaner.CleanerCategoryResult { CategoryName = "Recycle Bin" };

            Assert.Equal(1, Count(service, () => ServiceManager.ApplyLocalizedTexts(service)));
            Assert.Equal(1, Count(startup, () => StartupManager.ApplyLocalizedTexts(startup)));
            Assert.Equal(1, Count(package, () => DebloatManager.ApplyLocalizedTexts(package)));
            Assert.Equal(1, Count(module, () => SecurityScanner.ApplyLocalizedTexts(module)));
            Assert.Equal(1, Count(cleaner, () => Veloce.Cleaner.CleanerEngine.ApplyLocalizedTexts(cleaner)));
        }

        [Theory]
        [InlineData("Microsoft.Win32WebViewHost")]
        [InlineData("Microsoft.Windows.XGpuEjectDialog")]
        public void WindowsComponentsWithoutDescription_AreCuratedAndProtected(string package)
        {
            var exp = ExplanationMetadataRepository.GetDebloatExplanation(package, "ko-KR");
            Assert.Equal("Protected", exp.RecommendationCode);
            Assert.True(exp.IsProtected);
            Assert.DoesNotContain("등록된 기능 정보가 없습니다", exp.RoleDescription);
        }

        [Fact]
        public void ParsePackageList_ReadsInstallLocation()
        {
            var list = DebloatManager.ParsePackageList("Microsoft.Pkg\tMicrosoft.Pkg_1.0_x64__abc\tCN=Microsoft\tFalse\tFalse\tC:\\Program Files\\WindowsApps\\Microsoft.Pkg_1.0_x64__abc");
            Assert.Single(list);
            Assert.Equal("C:\\Program Files\\WindowsApps\\Microsoft.Pkg_1.0_x64__abc", list[0].InstallLocation);
        }
    }
}
