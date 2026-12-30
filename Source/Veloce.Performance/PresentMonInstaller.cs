using System.Security.Cryptography;

namespace Veloce.Performance;

public static class PresentMonInstaller
{
    public const string OfficialVersion = "2.6.0";
    public const string OfficialFileName = "PresentMon-2.6.0-x64.exe";
    public const string OfficialDownloadUrl = "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe";
    public const string OfficialReleasePageUrl = "https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0";
    public const string OfficialSha256 = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";
    public const long MaxDownloadBytes = 32L * 1024 * 1024;

    public static string? ResolveInstalledPath(
        string? configuredPath,
        string? userToolsDirectory,
        string? appBaseDirectory,
        Func<string, bool>? isSafePath = null)
    {
        static string? CombineCandidate(string? directory, string fileName) =>
            string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, fileName);

        string?[] candidates =
        [
            configuredPath,
            CombineCandidate(userToolsDirectory, OfficialFileName),
            string.IsNullOrWhiteSpace(appBaseDirectory) ? null : Path.Combine(appBaseDirectory, "Tools", OfficialFileName),
            CombineCandidate(appBaseDirectory, OfficialFileName)
        ];

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            try
            {
                string full = Path.GetFullPath(candidate);
                if (File.Exists(full) && (isSafePath == null || isSafePath(full)))
                    return full;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Skip invalid or inaccessible candidate paths and continue checking fallbacks.
            }
        }

        return null;
    }

    public static Task<bool> VerifySha256Async(string filePath, CancellationToken cancellationToken = default) =>
        VerifySha256Async(filePath, OfficialSha256, cancellationToken);

    internal static async Task<bool> VerifySha256Async(string filePath, string expectedSha256, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(expectedSha256) || !File.Exists(filePath))
            return false;

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        return string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    public static Task<string> DownloadAndVerifyAsync(
        string destinationPath,
        IProgress<double?>? progress = null,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null) =>
        DownloadAndVerifyAsync(destinationPath, OfficialDownloadUrl, OfficialSha256, MaxDownloadBytes, progress, cancellationToken, handler);

    internal static async Task<string> DownloadAndVerifyAsync(
        string destinationPath,
        string downloadUrl,
        string expectedSha256,
        long maxBytes,
        IProgress<double?>? progress = null,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("Destination path must not be empty.", nameof(destinationPath));
        if (string.IsNullOrWhiteSpace(downloadUrl) || (handler == null && !downloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Download URL must use HTTPS.", nameof(downloadUrl));
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new ArgumentException("Expected SHA-256 checksum must not be empty.", nameof(expectedSha256));
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        string fullPath = Path.GetFullPath(destinationPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(90);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Veloce/2.0");

            using var response = await client.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalLength = response.Content.Headers.ContentLength;
            if (totalLength.HasValue && totalLength.Value > maxBytes)
                throw new InvalidDataException($"Downloaded file size ({totalLength.Value} bytes) exceeds limit ({maxBytes} bytes).");

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long readTotal = 0;
                int bytesRead;
                while ((bytesRead = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    readTotal += bytesRead;
                    if (readTotal > maxBytes)
                        throw new InvalidDataException($"Downloaded stream exceeded limit ({maxBytes} bytes).");

                    hasher.AppendData(buffer, 0, bytesRead);
                    await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    progress?.Report(totalLength is > 0 ? Math.Clamp((double)readTotal / totalLength.Value, 0d, 1d) : null);
                }
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            var actualHash = Convert.ToHexString(hasher.GetHashAndReset());
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Downloaded PresentMon SHA-256 checksum did not match.");

            File.Move(tempPath, fullPath, overwrite: true);
            return fullPath;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
