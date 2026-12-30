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

    [Fact]
    public async Task CheckForUpdateAsync_DetectsNewerAlphaRelease_WhenRunningAlpha()
    {
        string? requestedUrl = null;
        using var handler = new StubHandler(req =>
        {
            requestedUrl = req.RequestUri?.ToString();
            return JsonResponse("""
                [
                  { "tag_name": "v2.0.0-alpha.3", "draft": true, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.3" },
                  { "tag_name": "v2.0.0-alpha.2", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.2" },
                  { "tag_name": "v2.0.0-alpha.1", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.1" },
                  { "tag_name": "v1.0.9", "draft": false, "prerelease": false, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v1.0.9" }
                ]
                """);
        });

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0-alpha.1", handler: handler);

        Assert.Equal(GitHubReleaseUpdateChecker.ReleasesListApiUrl, requestedUrl);
        Assert.NotNull(result);
        Assert.Equal("v2.0.0-alpha.2", result!.LatestVersion);
        Assert.True(result.IsPrerelease);
        Assert.Equal("https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.2", result.ReleaseUrl);
    }

    [Theory]
    [InlineData("v2.0.0-alpha.2", "v2.0.0-alpha.10")]
    [InlineData("v2.0.0-alpha.10", "v2.0.0-beta.1")]
    [InlineData("v2.0.0-beta.1", "v2.0.0-rc.1")]
    [InlineData("v2.0.0-rc.1", "v2.0.0")]
    public async Task CheckForUpdateAsync_ComparesPrereleaseNumericallyAndByStage(string current, string newer)
    {
        using var handler = new StubHandler(_ => JsonResponse($$"""
            [
              { "tag_name": "{{newer}}", "draft": false, "prerelease": {{(newer.Contains('-') ? "true" : "false")}}, "html_url": "https://github.com/GameHaff/veloce/releases/tag/{{newer}}" },
              { "tag_name": "{{current}}", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/{{current}}" }
            ]
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync(current, handler: handler);

        Assert.NotNull(result);
        Assert.Equal(newer, result!.LatestVersion);
    }

    [Fact]
    public async Task CheckForUpdateAsync_PrefersStableOverPrerelease_WhenBothExistInList()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            [
              { "tag_name": "v2.0.0-alpha.2", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.2" },
              { "tag_name": "v2.0.0", "draft": false, "prerelease": false, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0" }
            ]
            """));

        var result = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0-alpha.1", handler: handler);

        Assert.NotNull(result);
        Assert.Equal("v2.0.0", result!.LatestVersion);
        Assert.False(result.IsPrerelease);
    }

    [Fact]
    public async Task CheckForUpdateDetailedAsync_ReturnsUpToDate_WhenNoNewerAlphaExists()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            [
              { "tag_name": "v2.0.0-alpha.1", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-alpha.1" },
              { "tag_name": "v1.0.9", "draft": false, "prerelease": false, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v1.0.9" }
            ]
            """));

        var outcome = await GitHubReleaseUpdateChecker.CheckForUpdateDetailedAsync("v2.0.0-alpha.1", handler: handler);

        Assert.Equal(UpdateCheckStatus.UpToDate, outcome.Status);
        Assert.Null(outcome.Update);
    }

    [Fact]
    public async Task CheckForUpdateDetailedAsync_ReturnsFailed_OnNetworkOrHttpError()
    {
        using var serverError = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var throwing = new StubHandler(_ => throw new HttpRequestException("offline"));

        var httpOutcome = await GitHubReleaseUpdateChecker.CheckForUpdateDetailedAsync("v2.0.0-alpha.1", handler: serverError);
        var netOutcome = await GitHubReleaseUpdateChecker.CheckForUpdateDetailedAsync("v2.0.0-alpha.1", handler: throwing);

        Assert.Equal(UpdateCheckStatus.Failed, httpOutcome.Status);
        Assert.Null(httpOutcome.Update);
        Assert.Equal(UpdateCheckStatus.Failed, netOutcome.Status);
        Assert.Null(netOutcome.Update);
    }

    [Fact]
    public async Task CheckForUpdateAsync_StableBuildIgnoresPrerelease_UnlessExplicitlyIncluded()
    {
        using var handler = new StubHandler(_ => JsonResponse("""
            [
              { "tag_name": "v2.1.0-alpha.1", "draft": false, "prerelease": true, "html_url": "https://github.com/GameHaff/veloce/releases/tag/v2.1.0-alpha.1" }
            ]
            """));

        Assert.Null(await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0", handler: handler));

        var optedIn = await GitHubReleaseUpdateChecker.CheckForUpdateAsync("v2.0.0", handler: handler, includePrereleases: true);
        Assert.NotNull(optedIn);
        Assert.Equal("v2.1.0-alpha.1", optedIn!.LatestVersion);
        Assert.True(optedIn.IsPrerelease);
    }
}
