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

        [Fact]
        public void ParsePackageList_ReadsInstallLocation()
        {
            var list = DebloatManager.ParsePackageList("Microsoft.Pkg\tMicrosoft.Pkg_1.0_x64__abc\tCN=Microsoft\tFalse\tFalse\tC:\\Program Files\\WindowsApps\\Microsoft.Pkg_1.0_x64__abc");
            Assert.Single(list);
            Assert.Equal("C:\\Program Files\\WindowsApps\\Microsoft.Pkg_1.0_x64__abc", list[0].InstallLocation);
        }
    }
}
