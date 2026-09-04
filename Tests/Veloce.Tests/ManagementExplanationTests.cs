using System;
using Veloce.Core.Metadata;
using Xunit;

namespace Veloce.Tests
{
    public class ManagementExplanationTests : IsolatedTest
    {
        [Fact]
        public void UnknownApp_ShowsNeedsReview()
        {
            var exp = ExplanationMetadataRepository.GetDebloatExplanation("UnknownWeirdPackage_12345", "ko-KR");
            Assert.Equal("NeedsReview", exp.RecommendationCode);
            Assert.Contains("확인 필요", exp.RecommendationText);
            Assert.False(exp.CanDisableOrRemove);
        }

        [Fact]
        public void ProtectedService_CannotBeDisabled()
        {
            var exp = ExplanationMetadataRepository.GetServiceExplanation("RpcSs", "ko-KR");
            Assert.True(exp.IsProtected);
            Assert.Equal("Protected", exp.RecommendationCode);
            Assert.False(exp.CanDisableOrRemove);
        }

        [Fact]
        public void UnknownService_NotRecommendedForDisable()
        {
            var exp = ExplanationMetadataRepository.GetServiceExplanation("UnknownCustomDriverSvc", "ko-KR");
            Assert.Equal("NeedsReview", exp.RecommendationCode);
            Assert.Contains("확인 필요", exp.RecommendationText);
            Assert.False(exp.CanDisableOrRemove);
        }

        [Fact]
        public void ProtectedPackage_CannotBeRemoved()
        {
            var exp = ExplanationMetadataRepository.GetDebloatExplanation("Microsoft.WindowsStore", "ko-KR");
            Assert.True(exp.IsProtected);
            Assert.Equal("Protected", exp.RecommendationCode);
            Assert.False(exp.CanDisableOrRemove);
        }
    }
}
