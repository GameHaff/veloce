using System.Text;
using System.Xml;
using System.Xml.Linq;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class XboxScanner : IGameScanner
{
    public string LauncherName => "Xbox / Microsoft Store";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var games = new List<GameProfile>();
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var root = drive.RootDirectory.FullName;
                var marker = new FileInfo(Path.Combine(root, ".GamingRoot"));
                var library = marker.Exists && marker.Length is >= 10 and <= 4096
                    ? ReadLibrary(root, File.ReadAllBytes(marker.FullName)) : Path.Combine(root, "XboxGames");
                if (library == null || !Directory.Exists(library)) continue;
                foreach (var folder in Directory.EnumerateDirectories(library))
                {
                    ct.ThrowIfCancellationRequested();
                    var profile = ReadInstalledGame(folder);
                    if (profile != null) games.Add(profile);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warning($"Could not read Xbox library on {drive.Name}: {ex.Message}", "GameDiscovery");
            }
        }
        return games;
    }, ct);

    internal static string? ReadLibrary(string root, ReadOnlySpan<byte> marker)
    {
        // Gaming Services stores a versioned UTF-16 path relative to the volume.
        if (marker.Length < 10 || (marker.Length & 1) != 0 || !marker[..4].SequenceEqual("RGBX"u8) ||
            !marker.Slice(4, 4).SequenceEqual(new byte[] { 1, 0, 0, 0 })) return null;
        var path = Encoding.Unicode.GetString(marker[8..]).TrimEnd('\0');
        if (path.StartsWith('\\') && !path.StartsWith(@"\\")) path = path[1..];
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return null;
        try
        {
            var library = Path.GetFullPath(path, root);
            var relative = Path.GetRelativePath(root, library);
            return relative != "." && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative) ? library : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    internal static GameProfile? ReadInstalledGame(string folder)
    {
        var content = Path.Combine(folder, "Content");
        var config = Path.Combine(content, "MicrosoftGame.config");
        if (!File.Exists(config)) return null;
        try
        {
            using var reader = XmlReader.Create(config, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 1_048_576
            });
            var game = XDocument.Load(reader).Root;
            if (game?.Name.LocalName != "Game") return null;
            var executable = game.Elements().FirstOrDefault(node => node.Name.LocalName == "ExecutableList")?
                .Elements().FirstOrDefault(node => node.Name.LocalName == "Executable" &&
                    !string.Equals((string?)node.Attribute("IsDevOnly"), "true", StringComparison.OrdinalIgnoreCase));
            var path = (string?)executable?.Attribute("Name");
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) return null;
            var name = (string?)executable!.Attribute("OverrideDisplayName") ??
                (string?)game.Elements().FirstOrDefault(node => node.Name.LocalName == "ShellVisuals")?
                    .Attribute("DefaultDisplayName");
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileName(folder);
            return GogScanner.CreateProfile(name, content, path, "Xbox / Microsoft Store");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            Logger.Warning($"Could not read Xbox game configuration {config}: {ex.Message}", "GameDiscovery");
            return null;
        }
    }
}
