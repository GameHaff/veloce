using System;
using System.IO;
using Veloce.GameDetection.Discovery;
using Xunit;

namespace Veloce.Tests
{
    public class DiscoveryPathSecurityTests
    {
        [Fact]
        public void TryNormalizePath_StripsQuotesAndTrailingSeparators()
        {
            string tempDir = Path.GetFullPath(Path.GetTempPath());
            string quoted = $"  \"{tempDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}{Path.DirectorySeparatorChar}\"  ";

            string? normalized = ExecutableCandidate.TryNormalizePath(quoted);

            Assert.Equal(Path.TrimEndingDirectorySeparator(tempDir), normalized);
            Assert.Null(ExecutableCandidate.TryNormalizePath("   "));
            Assert.Null(ExecutableCandidate.TryNormalizePath("invalid\0path"));
        }

        [Fact]
        public void TryResolveContainedPath_AcceptsChildAndBlocksTraversalOrNonExe()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), $"veloce-contain-{Guid.NewGuid():N}");
            string childExe = ExecutableCandidate.TryResolveContainedPath(baseDir, @"bin\Game.exe", requireExe: true)!;

            Assert.NotNull(childExe);
            Assert.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir)), childExe, StringComparison.OrdinalIgnoreCase);

            Assert.Null(ExecutableCandidate.TryResolveContainedPath(baseDir, @"..\escape.exe", requireExe: true));
            Assert.Null(ExecutableCandidate.TryResolveContainedPath(baseDir, Path.Combine(Path.GetTempPath(), "outside.exe"), requireExe: true));
            Assert.Null(ExecutableCandidate.TryResolveContainedPath(baseDir, ".", requireExe: false));
            Assert.Null(ExecutableCandidate.TryResolveContainedPath(baseDir, @"bin\readme.txt", requireExe: true));
        }

        [Fact]
        public void SteamScanner_ParsesVdfLibrariesAndManifestStateFlags()
        {
            string root = Path.Combine(Path.GetTempPath(), "SteamRoot");
            string secondary = Path.Combine(Path.GetTempPath(), "SteamLib2");
            string escapedSecondary = secondary.Replace(@"\", @"\\");
            string vdf = $@"
""libraryfolders""
{{
    ""0"" {{ ""path"" ""{root.Replace(@"\", @"\\")}"" }}
    ""1"" {{ ""path"" ""{escapedSecondary}"" }}
    ""2"" {{ ""path"" ""{escapedSecondary.ToLowerInvariant()}"" }}
}}";

            var libs = SteamScanner.ParseLibraryPathsFromVdf(root, vdf);
            Assert.Equal(2, libs.Count);
            Assert.Contains(libs, p => string.Equals(p, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(libs, p => string.Equals(p, Path.TrimEndingDirectorySeparator(Path.GetFullPath(secondary)), StringComparison.OrdinalIgnoreCase));

            var installed = SteamScanner.ParseManifest("\"AppState\" { \"name\" \"Cyber Game\" \"installdir\" \"CyberGame\" \"StateFlags\" \"4\" }");
            Assert.True(installed.IsInstalled);
            Assert.Equal("Cyber Game", installed.Name);
            Assert.Equal("CyberGame", installed.InstallDir);

            var updating = SteamScanner.ParseManifest("\"AppState\" { \"name\" \"Cyber Game\" \"installdir\" \"CyberGame\" \"StateFlags\" \"2\" }");
            Assert.False(updating.IsInstalled);
        }

        [Fact]
        public void EpicGamesScanner_CreateProfile_ValidatesContainmentAndExecutable()
        {
            string installRoot = Path.Combine(Path.GetTempPath(), $"veloce-epic-{Guid.NewGuid():N}");
            string exeDir = Path.Combine(installRoot, "Binaries", "Win64");
            string exePath = Path.Combine(exeDir, "SampleGame.exe");
            string notesPath = Path.Combine(exeDir, "notes.txt");
            try
            {
                Directory.CreateDirectory(exeDir);
                File.WriteAllBytes(exePath, new byte[] { 1, 2, 3 });
                File.WriteAllText(notesPath, "txt");

                var profile = EpicGamesScanner.CreateProfile(" Sample Game ", installRoot, @"Binaries\Win64\SampleGame.exe");
                Assert.NotNull(profile);
                Assert.Equal("Sample Game", profile.Name);
                Assert.Equal("Epic", profile.Launcher);
                Assert.Equal("SampleGame", profile.ProcessName);
                Assert.Equal(Path.GetFullPath(exePath), profile.ExecutablePath);

                Assert.Null(EpicGamesScanner.CreateProfile("Escape", installRoot, @"..\..\outside.exe"));
                Assert.Null(EpicGamesScanner.CreateProfile("NonExe", installRoot, @"Binaries\Win64\notes.txt"));
            }
            finally
            {
                if (Directory.Exists(installRoot))
                    Directory.Delete(installRoot, recursive: true);
            }
        }

        [Fact]
        public void GogScanner_CreateProfile_ParsesQuotedAndSpacedCommandsAndRejectsTraversal()
        {
            string installRoot = Path.Combine(Path.GetTempPath(), $"veloce-gog-{Guid.NewGuid():N}");
            string binDir = Path.Combine(installRoot, "Bin");
            string exePath = Path.Combine(binDir, "Game One.exe");
            try
            {
                Directory.CreateDirectory(binDir);
                File.WriteAllBytes(exePath, new byte[] { 1, 2, 3 });

                var quoted = GogScanner.CreateProfile("Game One", installRoot, "\"Bin\\Game One.exe\" -fullscreen");
                Assert.NotNull(quoted);
                Assert.Equal("Game One", quoted.ProcessName);
                Assert.Equal("GOG", quoted.Launcher);

                var unquoted = GogScanner.CreateProfile("Game One", installRoot, @"Bin\Game One.exe -windowed");
                Assert.NotNull(unquoted);
                Assert.Equal(Path.GetFullPath(exePath), unquoted.ExecutablePath);

                Assert.Null(GogScanner.CreateProfile("Escape", installRoot, @"..\..\evil.exe"));
                Assert.Null(GogScanner.CreateProfile("Missing", installRoot, @"Bin\missing.exe"));
            }
            finally
            {
                if (Directory.Exists(installRoot))
                    Directory.Delete(installRoot, recursive: true);
            }
        }
    }
}
