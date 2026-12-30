using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Veloce.Core.Updates;

public sealed record UpdateCheckResult(string CurrentVersion, string LatestVersion, string ReleaseUrl);

public static class GitHubReleaseUpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/GameHaff/veloce/releases/latest";
    public const string LatestReleasePageUrl = "https://github.com/GameHaff/veloce/releases/latest";
    private const string AllowedReleaseUrlPrefix = "https://github.com/GameHaff/veloce/";

    public static async Task<UpdateCheckResult?> CheckForUpdateAsync(
        string currentVersion,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null)
    {
        if (!TryParseVersion(currentVersion, out var current, out bool currentIsPrerelease))
            return null;

        try
        {
            using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Veloce/2.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var response = await client.GetAsync(LatestReleaseApiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                return null;

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
                return null;
            string tag = tagProp.GetString()?.Trim() ?? string.Empty;
            if (!TryParseVersion(tag, out var latest, out bool latestIsPrerelease))
                return null;

            bool isNewer = latest > current || (latest == current && currentIsPrerelease && !latestIsPrerelease);
            if (!isNewer)
                return null;

            string releaseUrl = LatestReleasePageUrl;
            if (root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
            {
                string candidate = urlProp.GetString()?.Trim() ?? string.Empty;
                if (candidate.StartsWith(AllowedReleaseUrlPrefix, StringComparison.OrdinalIgnoreCase))
                    releaseUrl = candidate;
            }

            string displayLatest = tag.StartsWith('v') || tag.StartsWith('V') ? tag : "v" + tag;
            return new UpdateCheckResult(currentVersion, displayLatest, releaseUrl);
        }
        catch
        {
            // Requirement: silently skip on any network/API/parsing failure without interrupting the user.
            return null;
        }
    }

    internal static bool TryParseVersion(string? raw, out Version version) =>
        TryParseVersion(raw, out version, out _);

    internal static bool TryParseVersion(string? raw, out Version version, out bool isPrerelease)
    {
        version = new Version(0, 0);
        isPrerelease = false;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            isPrerelease = true;
            s = s[..dash];
        }
        int plus = s.IndexOf('+');
        if (plus >= 0)
            s = s[..plus];

        if (!Version.TryParse(s, out var parsed) || parsed == null)
            return false;

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }
}
