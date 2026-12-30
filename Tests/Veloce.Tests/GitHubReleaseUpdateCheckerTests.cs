using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Updates;
using Xunit;

namespace Veloce.Tests;

public sealed class GitHubReleaseUpdateCheckerTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsResult_WhenNewerStableReleaseExists()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            {
              "tag_name": "v2.1.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.1.0"
            }
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0", handler: handler);

        Assert.NotNull(result);
        Assert.Equal("v2.1.0", result!.LatestVersion);
        Assert.Equal("https://github.com/GameHaff/veloce/releases/tag/v2.1.0", result.ReleaseUrl);
    }

    [Theory]
    [InlineData("v2.0.0", "v2.0.0")]
    [InlineData("2.0.0", "v1.9.5")]
    public async Task CheckForUpdateAsync_ReturnsNull_WhenCurrentVersionIsUpToDate(string current, string tag)
    {
        using var handler = new StubHandler(_ => JsonResponse($$"""
            { "tag_name": "{{tag}}", "draft": false, "prerelease": false, "html_url": "https://github.com/GameHaff/veloce/releases/tag/{{tag}}" }
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync(current, handler: handler);
        Assert.Null(result);
    }

    [Fact]
    public async Task CheckForUpdateAsync_IgnoresDraftAndPrerelease()
    {
        using var preHandler = new StubHandler(_ => JsonResponse("""
            { "tag_name": "v2.2.0-beta.1", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.2.0-beta.1" }
            """));
        using var draftHandler = new StubHandler(_ => JsonResponse("""
            { "tag_name": "v2.2.0", "draft": true, "prerelease": false, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.2.0" }
            """));

        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: preHandler));
        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: draftHandler));
    }

    [Fact]
    public async Task CheckForUpdateAsync_FailsSilently_OnHttpErrorNetworkExceptionOrBadJson()
    {
        using var notFound = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var throwing = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var badJson = new StubHandler(_ => JsonResponse("{ not valid json"));

        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: notFound));
        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: throwing));
        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: badJson));
    }

    [Fact]
    public async Task CheckForUpdateAsync_FallsBackToOfficialUrl_WhenReleaseUrlIsUntrusted()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            { "tag_name": "2.3.0", "draft": false, "prerelease": false, "html_url": "https://evil.example/download" }
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("2.0.0", handler: handler);

        Assert.NotNull(result);
        Assert.Equal("v2.3.0", result!.LatestVersion);
        Assert.Equal(GitHubReleaseUpdateChecker.LatestReleasePageUrl, result.ReleaseUrl);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReturnsResult_WhenCurrentIsPrereleaseAndStableSameVersionExists()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            {
              "tag_name": "v2.0.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0"
            }
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0-alpha.1", handler: handler);

        Assert.NotNull(result);
        Assert.Equal("v2.0.0", result!.LatestVersion);
    }
}
