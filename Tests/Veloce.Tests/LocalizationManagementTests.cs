using System;
using Veloce.Core.Metadata;
using Xunit;

namespace Veloce.Tests
{
    public class LocalizationManagementTests : IsolatedTest
    {
        [Theory]
        [InlineData("Microsoft.XboxApp")]
        [InlineData("Microsoft.YourPhone")]
        [InlineData("Microsoft.WindowsStore")]
        public void DebloatMetadata_ProvidesBothKoreanAndEnglish(string packageName)
        {
            var kr = ExplanationMetadataRepository.GetDebloatExplanation(packageName, "ko-KR");
            var en = ExplanationMetadataRepository.GetDebloatExplanation(packageName, "en-US");

            Assert.NotNull(kr.RoleDescription);
            Assert.NotNull(en.RoleDescription);
            Assert.NotEqual(kr.RoleDescription, en.RoleDescription);

            Assert.NotNull(kr.ImpactDescription);
            Assert.NotNull(en.ImpactDescription);
            Assert.NotNull(kr.RecommendationText);
            Assert.NotNull(en.RecommendationText);
        }

        [Theory]
        [InlineData("DiagTrack")]
        [InlineData("Spooler")]
        [InlineData("RpcSs")]
        public void ServiceMetadata_ProvidesBothKoreanAndEnglish(string serviceName)
        {
            var kr = ExplanationMetadataRepository.GetServiceExplanation(serviceName, "ko-KR");
            var en = ExplanationMetadataRepository.GetServiceExplanation(serviceName, "en-US");

            Assert.NotNull(kr.RoleDescription);
            Assert.NotNull(en.RoleDescription);
            Assert.NotNull(kr.ImpactDescription);
            Assert.NotNull(en.ImpactDescription);
        }

        [Theory]
        [InlineData("Discord")]
        [InlineData("Steam")]
        public void StartupMetadata_ProvidesBothKoreanAndEnglish(string startupName)
        {
            var kr = ExplanationMetadataRepository.GetStartupExplanation(startupName, "ko-KR");
            var en = ExplanationMetadataRepository.GetStartupExplanation(startupName, "en-US");

            Assert.NotNull(kr.RoleDescription);
            Assert.NotNull(en.RoleDescription);
            Assert.NotNull(kr.ImpactDescription);
            Assert.NotNull(en.ImpactDescription);
        }

        [Theory]
        [InlineData("AhnLab Safe Transaction")]
        [InlineData("NAT Service")]
        public void SecurityMetadata_ProvidesBothKoreanAndEnglish(string securityName)
        {
            var kr = ExplanationMetadataRepository.GetSecurityExplanation(securityName, "ko-KR");
            var en = ExplanationMetadataRepository.GetSecurityExplanation(securityName, "en-US");

            Assert.NotNull(kr.RoleDescription);
            Assert.NotNull(en.RoleDescription);
            Assert.NotNull(kr.ImpactDescription);
            Assert.NotNull(en.ImpactDescription);
        }
    }
}
