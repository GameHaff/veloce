using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Veloce.Core.Updates;

public sealed record UpdateCheckResult(string CurrentVersion, string LatestVersion, string ReleaseUrl, bool IsPrerelease = false);

public enum UpdateCheckStatus
{
    UpdateAvailable,
    UpToDate,
    Failed
}

public sealed record UpdateCheckOutcome(UpdateCheckStatus Status, UpdateCheckResult? Update = null);

public static class GitHubReleaseUpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/GameHaff/veloce/releases/latest";
    public const string ReleasesListApiUrl = "https://api.github.com/repos/GameHaff/veloce/releases?per_page=15";
    public const string LatestReleasePageUrl = "https://github.com/GameHaff/veloce/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/GameHaff/veloce/releases";
    private const string AllowedReleaseUrlPrefix = "https://github.com/GameHaff/veloce/";

    public static bool IsPrereleaseVersion(string? raw) =>
        TryParseSemanticVersion(raw, out var parsed) && parsed.IsPrerelease;

    public static async Task<UpdateCheckResult?> CheckForUpdateAsync(
        string currentVersion,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null,
        bool? includePrereleases = null)
    {
        var outcome = await CheckForUpdateDetailedAsync(currentVersion, cancellationToken, handler, includePrereleases)
            .ConfigureAwait(false);
        return outcome.Update;
    }

    public static async Task<UpdateCheckOutcome> CheckForUpdateDetailedAsync(
        string currentVersion,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null,
        bool? includePrereleases = null)
    {
        if (!TryParseSemanticVersion(currentVersion, out var current))
            return new UpdateCheckOutcome(UpdateCheckStatus.Failed);

        bool effectiveIncludePrereleases = includePrereleases ?? current.IsPrerelease;
        string apiUrl = effectiveIncludePrereleases ? ReleasesListApiUrl : LatestReleaseApiUrl;
        string fallbackPageUrl = effectiveIncludePrereleases ? ReleasesPageUrl : LatestReleasePageUrl;

        try
        {
            using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Veloce/2.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var response = await client.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckOutcome(UpdateCheckStatus.Failed);

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            ParsedSemanticVersion? bestVersion = null;
            UpdateCheckResult? bestResult = null;

            if (root.ValueKind == JsonValueKind.Object)
            {
                EvaluateCandidate(root, currentVersion, current, effectiveIncludePrereleases, fallbackPageUrl, ref bestVersion, ref bestResult);
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                        EvaluateCandidate(item, currentVersion, current, effectiveIncludePrereleases, fallbackPageUrl, ref bestVersion, ref bestResult);
                }
            }
            else
            {
                return new UpdateCheckOutcome(UpdateCheckStatus.Failed);
            }

            return bestResult != null
                ? new UpdateCheckOutcome(UpdateCheckStatus.UpdateAvailable, bestResult)
                : new UpdateCheckOutcome(UpdateCheckStatus.UpToDate);
        }
        catch
        {
            // Requirement: silently skip on any network/API/parsing failure without interrupting the user.
            return new UpdateCheckOutcome(UpdateCheckStatus.Failed);
        }
    }

    private static void EvaluateCandidate(
        JsonElement item,
        string currentVersion,
        ParsedSemanticVersion current,
        bool includePrereleases,
        string fallbackPageUrl,
        ref ParsedSemanticVersion? bestVersion,
        ref UpdateCheckResult? bestResult)
    {
        if (item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            return;

        if (!item.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
            return;

        string tag = tagProp.GetString()?.Trim() ?? string.Empty;
        if (!TryParseSemanticVersion(tag, out var candidate))
            return;

        bool candidateIsPrerelease =
            (item.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) ||
            candidate.IsPrerelease;

        if (!includePrereleases && candidateIsPrerelease)
            return;

        if (candidate.CompareTo(current) <= 0)
            return;

        if (bestVersion != null && candidate.CompareTo(bestVersion) <= 0)
            return;

        string releaseUrl = fallbackPageUrl;
        if (item.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
        {
            string candidateUrl = urlProp.GetString()?.Trim() ?? string.Empty;
            if (candidateUrl.StartsWith(AllowedReleaseUrlPrefix, StringComparison.OrdinalIgnoreCase))
                releaseUrl = candidateUrl;
        }

        string displayLatest = tag.StartsWith('v') || tag.StartsWith('V') ? tag : "v" + tag;
        bestVersion = candidate;
        bestResult = new UpdateCheckResult(currentVersion, displayLatest, releaseUrl, candidateIsPrerelease);
    }

    internal static bool TryParseVersion(string? raw, out Version version) =>
        TryParseVersion(raw, out version, out _);

    internal static bool TryParseVersion(string? raw, out Version version, out bool isPrerelease)
    {
        if (TryParseSemanticVersion(raw, out var parsed))
        {
            version = parsed.Core;
            isPrerelease = parsed.IsPrerelease;
            return true;
        }

        version = new Version(0, 0);
        isPrerelease = false;
        return false;
    }

    internal static bool TryParseSemanticVersion(string? raw, out ParsedSemanticVersion parsed)
    {
        parsed = default!;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plus = s.IndexOf('+');
        if (plus >= 0)
            s = s[..plus];

        string[] prereleaseParts = [];
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            string pre = s[(dash + 1)..];
            if (string.IsNullOrWhiteSpace(pre))
                return false;

            prereleaseParts = pre.Split('.');
            foreach (string part in prereleaseParts)
            {
                if (string.IsNullOrEmpty(part))
                    return false;
            }

            s = s[..dash];
        }

        if (!Version.TryParse(s, out var core) || core == null)
            return false;

        var normalized = new Version(
            Math.Max(0, core.Major),
            Math.Max(0, core.Minor),
            Math.Max(0, core.Build),
            Math.Max(0, core.Revision));

        parsed = new ParsedSemanticVersion(normalized, prereleaseParts);
        return true;
    }

    internal sealed class ParsedSemanticVersion(Version core, string[] prereleaseIdentifiers) : IComparable<ParsedSemanticVersion>
    {
        public Version Core { get; } = core;
        public string[] PrereleaseIdentifiers { get; } = prereleaseIdentifiers;
        public bool IsPrerelease => PrereleaseIdentifiers.Length > 0;

        public int CompareTo(ParsedSemanticVersion? other)
        {
            if (other == null) return 1;

            int coreComparison = Core.CompareTo(other.Core);
            if (coreComparison != 0) return coreComparison;

            if (!IsPrerelease && !other.IsPrerelease) return 0;
            if (!IsPrerelease) return 1;
            if (!other.IsPrerelease) return -1;

            int minLength = Math.Min(PrereleaseIdentifiers.Length, other.PrereleaseIdentifiers.Length);
            for (int i = 0; i < minLength; i++)
            {
                string left = PrereleaseIdentifiers[i];
                string right = other.PrereleaseIdentifiers[i];

                bool leftIsNumeric = TryParseNonNegativeLong(left, out long leftNum);
                bool rightIsNumeric = TryParseNonNegativeLong(right, out long rightNum);

                int cmp;
                if (leftIsNumeric && rightIsNumeric)
                    cmp = leftNum.CompareTo(rightNum);
                else if (leftIsNumeric != rightIsNumeric)
                    cmp = leftIsNumeric ? -1 : 1; // SemVer 2.0 §11.4.3: numeric < non-numeric
                else
                    cmp = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);

                if (cmp != 0) return cmp;
            }

            return PrereleaseIdentifiers.Length.CompareTo(other.PrereleaseIdentifiers.Length);
        }

        private static bool TryParseNonNegativeLong(string value, out long number)
        {
            number = 0;
            if (value.Length == 0) return false;
            foreach (char c in value)
            {
                if (c is < '0' or > '9')
                    return false;
            }

            return long.TryParse(value, out number) && number >= 0;
        }
    }
}
