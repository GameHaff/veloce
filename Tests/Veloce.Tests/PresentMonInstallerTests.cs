using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class PresentMonInstallerTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_WritesVerifiedFileAndReportsProgress()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "veloce-pm-ok-" + Guid.NewGuid().ToString("N"));
        string dest = Path.Combine(tempDir, "Tools", "PresentMon.exe");
        byte[] payload = Encoding.UTF8.GetBytes("presentmon-mock-binary-payload-1234567890");
        string expectedHash = Convert.ToHexString(SHA256.HashData(payload));
        var reported = new List<double?>();

        try
        {
            using var handler = new StubHttpMessageHandler(_ =>
            {
                var content = new ByteArrayContent(payload);
                content.Headers.ContentLength = payload.Length;
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

            string result = await PresentMonInstaller.DownloadAndVerifyAsync(
                dest,
                "https://example.invalid/PresentMon.exe",
                expectedHash,
                maxBytes: 1024,
                progress: new Progress<double?>(reported.Add),
                handler: handler);

            Assert.Equal(Path.GetFullPath(dest), result);
            Assert.True(File.Exists(dest));
            Assert.Equal(payload, await File.ReadAllBytesAsync(dest));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(dest)!, "*.tmp"));
            Assert.True(await PresentMonInstaller.VerifySha256Async(dest, expectedHash));
            Assert.False(await PresentMonInstaller.VerifySha256Async(dest, "0000"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_RejectsHashMismatchAndDeletesTempFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "veloce-pm-bad-" + Guid.NewGuid().ToString("N"));
        string dest = Path.Combine(tempDir, "PresentMon.exe");
        byte[] payload = Encoding.UTF8.GetBytes("corrupted-payload");

        try
        {
            using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            });

            await Assert.ThrowsAsync<InvalidDataException>(() => PresentMonInstaller.DownloadAndVerifyAsync(
                dest,
                "https://example.invalid/PresentMon.exe",
                "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                maxBytes: 1024,
                handler: handler));

            Assert.False(File.Exists(dest));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_RejectsOversizedPayloadAndDeletesTempFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "veloce-pm-size-" + Guid.NewGuid().ToString("N"));
        string dest = Path.Combine(tempDir, "PresentMon.exe");
        byte[] payload = new byte[256];
        string expectedHash = Convert.ToHexString(SHA256.HashData(payload));

        try
        {
            using var handler = new StubHttpMessageHandler(_ =>
            {
                var content = new ByteArrayContent(payload);
                content.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

            await Assert.ThrowsAsync<InvalidDataException>(() => PresentMonInstaller.DownloadAndVerifyAsync(
                dest,
                "https://example.invalid/PresentMon.exe",
                expectedHash,
                maxBytes: 64,
                handler: handler));

            Assert.False(File.Exists(dest));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifySha256Async_ReturnsFalseForMissingFile()
    {
        string missing = Path.Combine(Path.GetTempPath(), "veloce-missing-" + Guid.NewGuid().ToString("N") + ".exe");
        Assert.False(await PresentMonInstaller.VerifySha256Async(missing));
    }

    [Fact]
    public void PresetService_StripsLocalPresentMonPath()
    {
        var config = new AppConfig
        {
            PresentMonPath = @"C:\Users\Secret\Tools\PresentMon-2.6.0-x64.exe",
            EnableCaptureHotkey = false,
            EnableAutoPerformanceCapture = true,
            AutoCaptureDelaySeconds = 45
        };

        var pkg = PresetService.CreatePackage(config, Array.Empty<GameProfile>());
        Assert.Equal(string.Empty, pkg.Config.PresentMonPath);
    }

    [Fact]
    public void ConfigurationManager_ClampsAutoCaptureDelaySeconds()
    {
        using var isolation = new TestDataIsolation("perf-config-clamp");
        var cfg = new AppConfig { AutoCaptureDelaySeconds = 2, PresentMonPath = null! };
        ConfigurationManager.Save(cfg);
        Assert.Equal(10, cfg.AutoCaptureDelaySeconds);
        Assert.Equal(string.Empty, cfg.PresentMonPath);

        cfg.AutoCaptureDelaySeconds = 9999;
        ConfigurationManager.Save(cfg);
        Assert.Equal(300, cfg.AutoCaptureDelaySeconds);
    }

    [Fact]
    public void MainViewModel_SetAutoCaptureDelayCommand_UpdatesConfigAndPresetFlags()
    {
        using var isolation = new TestDataIsolation("perf-delay-presets");
        using var vm = new Veloce.App.ViewModels.MainViewModel(
            new Veloce.Core.Snapshot.SnapshotEngine(isolation.SnapshotsDirectory),
            null);

        Assert.Equal(60, vm.AutoCaptureDelaySeconds);
        Assert.True(vm.IsAutoCaptureDelay60);
        Assert.False(vm.IsAutoCaptureDelay30);
        Assert.False(vm.IsAutoCaptureDelay120);

        vm.SetAutoCaptureDelayCommand.Execute("30");
        Assert.Equal(30, vm.AutoCaptureDelaySeconds);
        Assert.True(vm.IsAutoCaptureDelay30);
        Assert.False(vm.IsAutoCaptureDelay60);
        Assert.Contains("30", vm.AutoCaptureHintText);
        Assert.Equal(30, ConfigurationManager.Load().AutoCaptureDelaySeconds);

        vm.SetAutoCaptureDelayCommand.Execute("120");
        Assert.Equal(120, vm.AutoCaptureDelaySeconds);
        Assert.True(vm.IsAutoCaptureDelay120);
        Assert.False(vm.IsAutoCaptureDelay30);

        vm.SetAutoCaptureDelayCommand.Execute("invalid");
        Assert.Equal(120, vm.AutoCaptureDelaySeconds);
    }
}
