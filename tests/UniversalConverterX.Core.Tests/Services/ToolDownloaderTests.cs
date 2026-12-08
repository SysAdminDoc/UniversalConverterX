using System.Net;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using UniversalConverterX.Core.Configuration;
using UniversalConverterX.Core.Services;

namespace UniversalConverterX.Core.Tests.Services;

public class ToolDownloaderTests : IDisposable
{
    private readonly string _toolsBasePath = Path.Combine(
        Path.GetTempPath(),
        "ucx-tool-downloader-tests",
        Guid.NewGuid().ToString("N"));

    // Stands in for the folder a downloaded file was copied to, well away from
    // the tools directory.
    private readonly string _incomingPath = Path.Combine(
        Path.GetTempPath(),
        "ucx-tool-downloader-incoming",
        Guid.NewGuid().ToString("N"));

    // A 7z holding portable/magick.exe ("UCX-MAGICK") and portable/README.txt.
    private const string Tiny7zBase64 =
        "N3q8ryccAAQI8ig5kAAAAAAAAAAhAAAAAAAAACwCbQQBAA5VQ1gtTUFHSUNLbm90ZXMAAACBMweuD88n8IwHyEN/QbH6/eEttTvWSAj8" +
        "CW3ObwMba6JBapJHuxb/vAheG5vML44eByrbG9GrDaFGx4OI6tDv2EVgGCETlYnAE69GYJapM8tqi1cQegxPkhJ3KdRl0m5yX2bDgih6" +
        "tuAVAZJ785BT6HOfjF72EP+UFQEXBhMBCX0ABwsBAAEjAwEBBV0AEAAADIDCCgFgnQfpAAA=";

    // File names of real releases, in the order GitHub lists them.
    private static readonly string[] PandocAssets =
    [
        "pandoc-3.14-1-amd64.deb", "pandoc-3.14-1-arm64.deb", "pandoc-3.14-arm64-macOS.pkg",
        "pandoc-3.14-arm64-macOS.zip", "pandoc-3.14-linux-amd64.tar.gz", "pandoc-3.14-linux-arm64.tar.gz",
        "pandoc-3.14-wasm.zip", "pandoc-3.14-windows-x86_64.msi", "pandoc-3.14-windows-x86_64.zip",
        "pandoc-3.14-x86_64-macOS.pkg", "pandoc-3.14-x86_64-macOS.zip",
    ];

    private static readonly string[] ResvgAssets =
    [
        "resvg-0.50.0.tar.xz", "resvg-explorer-extension.exe", "resvg-linux-aarch64.tar.gz",
        "resvg-linux-x86_64.tar.gz", "resvg-macos-aarch64.zip", "resvg-macos-x86_64.zip",
        "resvg-win-aarch64.zip", "resvg-win-x86_64.zip", "usvg-linux-aarch64.tar.gz",
        "usvg-linux-x86_64.tar.gz", "usvg-macos-aarch64.zip", "usvg-macos-x86_64.zip",
        "usvg-win-aarch64.zip", "usvg-win-x86_64.zip",
    ];

    private static readonly string[] JxlAssets =
    [
        "jxl-arm64-windows-static.7z", "jxl-arm64-windows-static.zip", "jxl-arm64-windows.7z",
        "jxl-arm64-windows.zip", "jxl-debs-amd64-debian-bookworm.tar", "jxl-debs-amd64-debian-sid.tar",
        "jxl-debs-amd64-debian-trixie.tar", "jxl-debs-amd64-ubuntu-22.04.tar", "jxl-debs-amd64-ubuntu-24.04.tar",
        "jxl-linux-aarch64-static.tar.lz", "jxl-linux-x86_64-static.tar.lz", "jxl-x64-windows-static.7z",
        "jxl-x64-windows-static.zip", "jxl-x64-windows.7z", "jxl-x64-windows.zip",
        "jxl-x86-windows-static.7z", "jxl-x86-windows-static.zip", "jxl-x86-windows.7z", "jxl-x86-windows.zip",
    ];

    private static bool IsWindowsX64 =>
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    [Fact]
    public async Task DownloadToolAsync_WithChecksumMismatch_ShouldFailBeforeInstall()
    {
        Directory.CreateDirectory(Path.Combine(_toolsBasePath, "bin"));
        var previousBytes = new byte[] { 9, 9, 9 };
        await File.WriteAllBytesAsync(
            ExpectedToolPath("ffmpeg"),
            previousBytes,
            TestContext.Current.CancellationToken);

        var downloader = CreateDownloader([1, 2, 3]);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = new string('0', 64);
        SetAllPlatformUrls(info, "https://example.test/ffmpeg.zip");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Checksum mismatch");
        File.ReadAllBytes(ExpectedToolPath("ffmpeg")).Should().Equal(previousBytes);
    }

    [Fact]
    public async Task DownloadToolAsync_WhenContentLengthExceedsCap_ShouldRejectBeforeWriting()
    {
        var payload = new byte[4096];
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        info.MaxDownloadBytes = 1024;
        SetAllPlatformUrls(info, "https://example.test/ffmpeg.zip");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds the");
        File.Exists(ExpectedToolPath("ffmpeg")).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_WhenBodyStreamsPastCapWithoutContentLength_ShouldAbortCopy()
    {
        var payload = new byte[64 * 1024];
        var downloader = CreateDownloader(new NoLengthPayloadHandler(payload));
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        info.MaxDownloadBytes = 1024;
        SetAllPlatformUrls(info, "https://example.test/ffmpeg.zip");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeded the");
        File.Exists(ExpectedToolPath("ffmpeg")).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_WithInstallerExecutable_ShouldFailClosed()
    {
        var payload = new byte[] { 1, 2, 3 };
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/setup.exe");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Automatic execution of downloaded installers is disabled");
        File.Exists(ExpectedToolPath("ffmpeg")).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_WithZip_ShouldExtractExecutableAndCompanionFiles()
    {
        var exeName = "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var companionName = "ffprobe" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(
            ("nested/" + exeName, [1, 2, 3]),
            ("nested/" + companionName, [4, 5, 6]));
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/ffmpeg.zip");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        File.Exists(ExpectedToolPath("ffmpeg")).Should().BeTrue();
        File.Exists(Path.Combine(_toolsBasePath, "bin", companionName)).Should().BeTrue();
    }

    [Fact]
    public async Task DownloadToolAsync_WithExistingTool_ShouldRetainRollbackBackup()
    {
        var exeName = "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var companionName = "ffprobe" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var binDir = Path.Combine(_toolsBasePath, "bin");
        Directory.CreateDirectory(binDir);
        await File.WriteAllBytesAsync(
            Path.Combine(binDir, exeName),
            [7, 7, 7],
            TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(
            Path.Combine(binDir, companionName),
            [8, 8, 8],
            TestContext.Current.CancellationToken);

        var payload = CreateZip(
            ("nested/" + exeName, [1, 2, 3]),
            ("nested/" + companionName, [4, 5, 6]));
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/ffmpeg.zip");

        var result = await downloader.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        File.ReadAllBytes(Path.Combine(binDir, exeName)).Should().Equal([1, 2, 3]);
        File.ReadAllBytes(Path.Combine(binDir, companionName)).Should().Equal([4, 5, 6]);

        var rollbackDirs = Directory.GetDirectories(Path.Combine(_toolsBasePath, "rollback", "ffmpeg"));
        rollbackDirs.Should().ContainSingle();
        File.ReadAllBytes(Path.Combine(rollbackDirs[0], exeName)).Should().Equal([7, 7, 7]);
        File.ReadAllBytes(Path.Combine(rollbackDirs[0], companionName)).Should().Equal([8, 8, 8]);
        File.Exists(Path.Combine(rollbackDirs[0], "manifest.json")).Should().BeTrue();
    }

    [Fact]
    public async Task DownloadToolAsync_WithExactGitHubAsset_ShouldVerifyDigestAndPromote()
    {
        var payload = new byte[] { 7, 6, 5, 4 };
        var assetName = OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp";
        var assetUrl = $"https://github.com/yt-dlp/yt-dlp/releases/download/2099.01.01/{assetName}";
        var releaseJson = $$"""
            {
              "tag_name": "2099.01.01",
              "assets": [
                {
                  "name": "{{assetName}}",
                  "browser_download_url": "{{assetUrl}}",
                  "digest": "sha256:{{Sha256(payload)}}"
                }
              ]
            }
            """;
        var downloader = CreateDownloader(new ReleasePayloadHandler(releaseJson, payload));
        var info = downloader.GetToolDownloadInfo("yt-dlp");
        info.Should().NotBeNull();
        info!.RequireReleaseVersionMatch = false;
        info.AssetNames = info.AssetNames!.Keys.ToDictionary(key => key, _ => assetName);

        var result = await downloader.DownloadToolAsync(
            "yt-dlp",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        File.ReadAllBytes(ExpectedToolPath("yt-dlp")).Should().Equal(payload);
    }

    [Fact]
    public void FfmpegDownloadInfo_ShouldUsePinnedChecksumProtectedBuild()
    {
        var downloader = CreateDownloader([]);

        var info = downloader.GetToolDownloadInfo("ffmpeg");

        info.Should().NotBeNull();
        info!.LatestVersion.Should().Be("8.1.2");
        info.RequireChecksum.Should().BeTrue();
        info.RequireReleaseVersionMatch.Should().BeTrue();
        info.PlatformUrls.Should().NotBeNull();
        info.PlatformUrls!.Values.Should().OnlyContain(url =>
            url.StartsWith("https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-06-30-13-34/", StringComparison.Ordinal)
            && !url.Contains("/latest/", StringComparison.OrdinalIgnoreCase));
        info.ExpectedChecksums.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["windows-x64"] = "682361e32c9631caec09e5d9f09077101c9ed90c14e275f62014fefa6d397990",
            ["linux-x64"] = "0ba73bbd93472c7622f6dec26d334c5e62e64d858d072490b2844320970456cd",
        });
    }

    [Fact]
    public async Task CheckForUpdateAsync_UninstalledFfmpeg_ShouldUsePinnedManifestVersion()
    {
        var downloader = CreateDownloader([]);

        var result = await downloader.CheckForUpdateAsync(
            "ffmpeg",
            TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result!.IsInstalled.Should().BeFalse();
        result.UpdateAvailable.Should().BeTrue();
        result.LatestVersion.Should().Be("8.1.2");
    }

    [Theory]
    [InlineData("yt-dlp 2026.07.04", "2026.07.04", true)]
    [InlineData("2026.07.04\r\n", "2026.07.04", true)]
    [InlineData("deno 2.9.3", "v2.9.3", true)]
    [InlineData("deno 2.2.0", "v2.9.3", false)]
    [InlineData("ffmpeg version n8.1.2-21-gce3c09c101-20260630", "8.1.2", true)]
    [InlineData("ffmpeg version n8.1.3-2-g123abc", "8.1.2", false)]
    [InlineData("ffmpeg version n8.1.2-rc1", "8.1.2", false)]
    [InlineData("not a version", "v2.9.3", false)]
    public void ReleaseVersionMatches_ShouldRequireExactParsedVersion(
        string reported,
        string release,
        bool expected)
    {
        ToolDownloader.ReleaseVersionMatches(reported, release).Should().Be(expected);
    }

    [Theory]
    [InlineData("8.1.2-21-gce3c09c101-20260630", "8.1.2", false)]
    [InlineData("8.1.1", "8.1.2", true)]
    [InlineData("2.23.0-nightly.20260716", "2.22.1", false)]
    [InlineData("unknown", "8.1.2", false)]
    public void IsToolUpdateAvailable_ShouldUseSemanticPinnedVersionComparison(
        string current,
        string latest,
        bool expected)
    {
        ToolDownloader.IsToolUpdateAvailable(current, latest).Should().Be(expected);
    }

    [Theory]
    [InlineData("imagemagick")]
    [InlineData("potrace")]
    public async Task DownloadToolAsync_ForPinnedTool_ShouldRefuseAFileWithAnotherChecksum(string toolName)
    {
        Assert.SkipUnless(IsWindowsX64, "The pinned builds are Windows x64 files.");
        var downloader = CreateDownloader(CreateZip(("anything.txt", [1])));

        var result = await downloader.DownloadToolAsync(
            toolName,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Checksum mismatch");
        Directory.EnumerateFiles(Path.Combine(_toolsBasePath, "bin")).Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadToolAsync_ForToolWithNoSource_ShouldSaySoWithoutCallingOut()
    {
        var handler = new CountingHandler();
        var downloader = CreateDownloader(handler);

        var result = await downloader.DownloadToolAsync(
            "libheif",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("No download available")
            .And.Contain("Its page is https://github.com/strukturag/libheif");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadToolAsync_ForToolWithItsOwnInstaller_PointsToTheInstallerPage()
    {
        var handler = new CountingHandler();

        var result = await CreateDownloader(handler).DownloadToolAsync(
            "calibre",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("own installer").And.Contain("https://");
        result.ErrorMessage.Should().NotContain("Unknown tool");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadToolAsync_With7zArchive_ShouldInstallTheExecutable()
    {
        Assert.SkipUnless(
            OperatingSystem.IsWindows() && ToolDownloader.FindWindowsTar() is not null,
            "Needs the tar.exe that ships with Windows.");
        var payload = Convert.FromBase64String(Tiny7zBase64);
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("imagemagick");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/ImageMagick-portable.7z");

        var result = await downloader.DownloadToolAsync(
            "imagemagick",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        File.ReadAllBytes(ExpectedToolPath("magick")).Should().Equal(Encoding.ASCII.GetBytes("UCX-MAGICK"));
    }

    [Fact]
    public async Task ExtractWithWindowsTarAsync_ShouldOpenA7zArchive()
    {
        var tarPath = ToolDownloader.FindWindowsTar();
        Assert.SkipWhen(tarPath is null, "Needs the tar.exe that ships with Windows.");
        var archive = WriteIncomingFile("tool.7z", Convert.FromBase64String(Tiny7zBase64));
        var destination = Path.Combine(_incomingPath, "out");
        Directory.CreateDirectory(destination);

        await ToolDownloader.ExtractWithWindowsTarAsync(
            tarPath!,
            archive,
            destination,
            TestContext.Current.CancellationToken);

        File.ReadAllBytes(Path.Combine(destination, "portable", "magick.exe"))
            .Should().Equal(Encoding.ASCII.GetBytes("UCX-MAGICK"));
    }

    [Theory]
    [InlineData("pandoc", "windows", "x64", "pandoc-3.14-windows-x86_64.zip")]
    [InlineData("pandoc", "windows", "arm64", "pandoc-3.14-windows-x86_64.zip")]
    [InlineData("pandoc", "linux", "x64", "pandoc-3.14-linux-amd64.tar.gz")]
    [InlineData("pandoc", "linux", "arm64", "pandoc-3.14-linux-arm64.tar.gz")]
    [InlineData("pandoc", "macos", "x64", "pandoc-3.14-x86_64-macOS.zip")]
    [InlineData("pandoc", "macos", "arm64", "pandoc-3.14-arm64-macOS.zip")]
    [InlineData("resvg", "windows", "x64", "resvg-win-x86_64.zip")]
    [InlineData("resvg", "windows", "arm64", "resvg-win-aarch64.zip")]
    [InlineData("resvg", "linux", "x64", "resvg-linux-x86_64.tar.gz")]
    [InlineData("resvg", "macos", "arm64", "resvg-macos-aarch64.zip")]
    [InlineData("cjxl", "windows", "x64", "jxl-x64-windows-static.zip")]
    [InlineData("cjxl", "windows", "arm64", "jxl-arm64-windows-static.zip")]
    [InlineData("cjxl", "windows", "x86", "jxl-x86-windows-static.zip")]
    [InlineData("cjxl", "linux", "x64", "jxl-linux-x86_64-static.tar.lz")]
    [InlineData("cjxl", "linux", "arm64", "jxl-linux-aarch64-static.tar.lz")]
    [InlineData("cjxl", "macos", "arm64", null)]
    public void SelectReleaseAssetName_ShouldPickAFileThisPcCanInstall(
        string executable,
        string platform,
        string architecture,
        string? expected)
    {
        var assets = executable switch
        {
            "pandoc" => PandocAssets,
            "resvg" => ResvgAssets,
            _ => JxlAssets,
        };

        ToolDownloader.SelectReleaseAssetName(assets, executable, platform, architecture).Should().Be(expected);
    }

    [Fact]
    public async Task DownloadToolAsync_WhenTheInstallerIsListedFirst_ShouldFetchTheArchive()
    {
        Assert.SkipUnless(IsWindowsX64, "The release below is matched for Windows x64.");
        var payload = CreateZip(("pandoc-3.14/pandoc.exe", [3, 1, 4]));
        var assets = string.Join(",", PandocAssets.Select(name => $$"""
            { "name": "{{name}}", "browser_download_url": "https://github.com/jgm/pandoc/releases/download/3.14/{{name}}", "digest": "sha256:{{Sha256(payload)}}" }
            """));
        var handler = new CountingHandler($$"""{ "tag_name": "3.14", "assets": [{{assets}}] }""", payload);
        var downloader = CreateDownloader(handler);

        var result = await downloader.DownloadToolAsync(
            "pandoc",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        handler.Requests.Should().Contain("https://github.com/jgm/pandoc/releases/download/3.14/pandoc-3.14-windows-x86_64.zip");
        handler.Requests.Should().NotContain(url => url.EndsWith(".msi", StringComparison.Ordinal));
        File.ReadAllBytes(ExpectedToolPath("pandoc")).Should().Equal([3, 1, 4]);
    }

    [Fact]
    public void GetOfflineSource_ForPinnedTool_GivesTheExactFileAndChecksumWithoutCallingOut()
    {
        Assert.SkipUnless(IsWindowsX64, "The pinned build is a Windows x64 file.");
        var handler = new CountingHandler();
        var downloader = CreateDownloader(handler);

        var source = downloader.GetOfflineSource("FFmpeg");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().Be(
            "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-06-30-13-34/ffmpeg-n8.1.2-21-gce3c09c101-win64-gpl-8.1.zip");
        source.Link.Should().Be(source.DownloadUrl);
        source.FileName.Should().Be("ffmpeg-n8.1.2-21-gce3c09c101-win64-gpl-8.1.zip");
        source.Sha256.Should().Be("682361e32c9631caec09e5d9f09077101c9ed90c14e275f62014fefa6d397990");
        source.Version.Should().Be("8.1.2");
        source.CanImport.Should().BeTrue();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void GetOfflineSource_ForToolThatFollowsItsLatestRelease_UsesTheFixedLatestAddress()
    {
        Assert.SkipUnless(IsWindowsX64, "The file name below is the Windows x64 one.");
        var source = CreateDownloader(new CountingHandler()).GetOfflineSource("yt-dlp");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().Be("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe");
        source.PageUrl.Should().Be("https://github.com/yt-dlp/yt-dlp/releases/latest");
        source.FileName.Should().Be("yt-dlp.exe");
        source.Sha256.Should().BeNull();
        source.CanImport.Should().BeTrue();
    }

    [Fact]
    public void GetOfflineSource_WhenTheFileNameCarriesAVersion_GivesTheReleasePage()
    {
        var source = CreateDownloader(new CountingHandler()).GetOfflineSource("pandoc");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().BeNull();
        source.Link.Should().Be("https://github.com/jgm/pandoc/releases/latest");
        source.CanImport.Should().BeTrue();
    }

    [Fact]
    public void GetOfflineSource_ForToolWithItsOwnInstaller_GivesTheVendorPageAndNoImport()
    {
        var source = CreateDownloader(new CountingHandler()).GetOfflineSource("libreoffice");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().BeNull();
        source.PageUrl.Should().Be("https://www.libreoffice.org/download/download-libreoffice/");
        source.CanImport.Should().BeFalse();
        source.CanDownload.Should().BeFalse();
    }

    [Fact]
    public void GetOfflineSource_ForToolWithNoPinnableDownload_OffersImportButNoDownload()
    {
        var handler = new CountingHandler();

        var source = CreateDownloader(handler).GetOfflineSource("libheif");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().BeNull();
        source.Link.Should().StartWith("https://github.com/strukturag/libheif");
        source.CanImport.Should().BeTrue();
        source.CanDownload.Should().BeFalse();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void GetOfflineSource_ForVips_GivesThePinnedAllBuildWithItsSize()
    {
        Assert.SkipUnless(IsWindowsX64, "The pinned build is a Windows x64 file.");

        var source = CreateDownloader(new CountingHandler()).GetOfflineSource("vips");

        source.Should().NotBeNull();
        source!.DownloadUrl.Should().Be(
            "https://github.com/libvips/build-win64-mxe/releases/download/v8.18.8/vips-dev-x64-all-8.18.8.zip");
        source.FileName.Should().Be("vips-dev-x64-all-8.18.8.zip");
        source.Sha256.Should().Be("c80b24bda79039d17407d2fd8235044e99b9534995e8bffa7488e1c25dd07c30");
        source.SizeBytes.Should().Be(19_877_150);
        source.Version.Should().Be("8.18.8");
        source.CanImport.Should().BeTrue();
        source.CanDownload.Should().BeTrue();
    }

    [Fact]
    public void VipsPin_ShouldStayAboveTheSecurityFloorAndOffTheBlockedRelease()
    {
        var info = CreateDownloader(new CountingHandler()).GetToolDownloadInfo("vips");

        info.Should().NotBeNull();
        info!.InstallAsFolder.Should().BeTrue();
        info.RequireChecksum.Should().BeTrue();
        var assessment = ToolVersionPolicy.Assess("vips", info.LatestVersion);
        assessment.HasRequirement.Should().BeTrue();
        assessment.MeetsMinimum.Should().BeTrue();
        info.PlatformUrls.Values.Should().OnlyContain(url => url.Contains(info.LatestVersion!, StringComparison.Ordinal));
        info.ExpectedChecksums!.Keys.Should().BeEquivalentTo(info.PlatformUrls.Keys);
        info.ExpectedSizes!.Keys.Should().BeEquivalentTo(info.PlatformUrls.Keys);
    }

    [Fact]
    public void GetOfflineSource_ShouldCoverEveryToolTheToolManagerLists()
    {
        var options = Options.Create(new ConverterXOptions
        {
            ToolsBasePath = _toolsBasePath,
            SearchSystemTools = false,
        });
        var downloader = CreateDownloader(new CountingHandler());

        foreach (var tool in new ToolManager(options, downloader).GetAvailableTools())
        {
            var source = downloader.GetOfflineSource(tool.Id);

            source.Should().NotBeNull($"{tool.Id} is listed in Settings");
            Uri.TryCreate(source!.Link, UriKind.Absolute, out var link).Should().BeTrue(tool.Id);
            link!.Scheme.Should().Be("https", tool.Id);
        }

        downloader.GetOfflineSources().Select(source => source.ToolName)
            .Should().OnlyHaveUniqueItems()
            .And.Contain(["ffmpeg", "imagemagick", "potrace", "libheif", "7zip"]);
    }

    [Fact]
    public async Task ImportToolAsync_WithThePinnedFile_ShouldInstallWithoutLeavingTheToolsFolder()
    {
        var exeName = "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var companionName = "ffprobe" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(
            ("build/bin/" + exeName, [1, 2, 3]),
            ("build/bin/" + companionName, [4, 5, 6]),
            ("build/LICENSE.txt", [7]));
        var file = WriteIncomingFile("ffmpeg-build.zip", payload);
        var handler = new CountingHandler();
        var downloader = CreateDownloader(handler);
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        info.RequireReleaseVersionMatch = false;

        var result = await downloader.ImportToolAsync(
            "ffmpeg",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.ChecksumVerified.Should().BeTrue();
        result.Sha256.Should().Be(Sha256(payload));
        File.ReadAllBytes(ExpectedToolPath("ffmpeg")).Should().Equal([1, 2, 3]);
        File.ReadAllBytes(Path.Combine(_toolsBasePath, "bin", companionName)).Should().Equal([4, 5, 6]);
        File.Exists(Path.Combine(_toolsBasePath, "bin", "LICENSE.txt")).Should().BeFalse();
        Directory.GetFileSystemEntries(_toolsBasePath).Select(entry => Path.GetFileName(entry)).Should().Equal(["bin"]);
        Directory.GetFileSystemEntries(_incomingPath).Select(entry => Path.GetFileName(entry)).Should().Equal(["ffmpeg-build.zip"]);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportToolAsync_WithAnotherFileThanThePinnedOne_ShouldLeaveTheInstalledToolAlone()
    {
        var previousBytes = new byte[] { 9, 9, 9 };
        await File.WriteAllBytesAsync(
            ExpectedToolPathAfterCreatingBin("ffmpeg"),
            previousBytes,
            TestContext.Current.CancellationToken);
        var exeName = "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip((exeName, [1, 2, 3]));
        var file = WriteIncomingFile("ffmpeg-other.zip", payload);
        var downloader = CreateDownloader(new CountingHandler());
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = new string('0', 64);

        var result = await downloader.ImportToolAsync(
            "ffmpeg",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ChecksumVerified.Should().BeFalse();
        result.Sha256.Should().Be(Sha256(payload));
        result.ErrorMessage.Should().Contain("Expected SHA-256").And.Contain(Sha256(payload));
        File.ReadAllBytes(ExpectedToolPath("ffmpeg")).Should().Equal(previousBytes);
        Directory.GetFileSystemEntries(_toolsBasePath).Select(entry => Path.GetFileName(entry)).Should().Equal(["bin"]);
    }

    [Fact]
    public async Task ImportToolAsync_OverAnInstalledTool_ShouldKeepTheOldCopyForRollback()
    {
        var exeName = "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "");
        await File.WriteAllBytesAsync(
            ExpectedToolPathAfterCreatingBin("ffmpeg"),
            [7, 7, 7],
            TestContext.Current.CancellationToken);
        var payload = CreateZip((exeName, [1, 2, 3]));
        var file = WriteIncomingFile("ffmpeg-build.zip", payload);
        var downloader = CreateDownloader(new CountingHandler());
        var info = downloader.GetToolDownloadInfo("ffmpeg");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        info.RequireReleaseVersionMatch = false;

        var result = await downloader.ImportToolAsync(
            "ffmpeg",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        File.ReadAllBytes(ExpectedToolPath("ffmpeg")).Should().Equal([1, 2, 3]);
        var rollbackDirs = Directory.GetDirectories(Path.Combine(_toolsBasePath, "rollback", "ffmpeg"));
        rollbackDirs.Should().ContainSingle();
        File.ReadAllBytes(Path.Combine(rollbackDirs[0], exeName)).Should().Equal([7, 7, 7]);
    }

    [Theory]
    [InlineData("yt-dlp")]
    [InlineData("yt-dlp (1)")]
    public async Task ImportToolAsync_ForToolWithoutAPin_ShouldAcceptTheFileAndReportItsChecksum(string baseName)
    {
        var payload = new byte[] { 7, 6, 5, 4 };
        var file = WriteIncomingFile(baseName + (OperatingSystem.IsWindows() ? ".exe" : ""), payload);
        var handler = new CountingHandler();
        var downloader = CreateDownloader(handler);
        var info = downloader.GetToolDownloadInfo("yt-dlp");
        info.Should().NotBeNull();
        info!.AssetNames = info.AssetNames!.Keys.ToDictionary(
            key => key,
            _ => OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");

        var result = await downloader.ImportToolAsync(
            "yt-dlp",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.ChecksumVerified.Should().BeFalse();
        result.Sha256.Should().Be(Sha256(payload));
        File.ReadAllBytes(ExpectedToolPath("yt-dlp")).Should().Equal(payload);
        Directory.GetFileSystemEntries(_toolsBasePath).Select(entry => Path.GetFileName(entry)).Should().Equal(["bin"]);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportToolAsync_ForToolWithItsOwnInstaller_ShouldExplainThereIsNothingToImport()
    {
        var file = WriteIncomingFile("LibreOffice_Win_x86-64.msi", [1]);

        var result = await CreateDownloader(new CountingHandler()).ImportToolAsync(
            "libreoffice",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("own installer");
    }

    [Fact]
    public async Task DownloadToolAsync_ForVips_InstallsTheWholeBinFolderInItsOwnFolder()
    {
        var exeName = "vips" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(
            ("vips-dev-8.18/bin/" + exeName, [1, 2, 3]),
            ("vips-dev-8.18/bin/libvips-42.dll", [4, 5]),
            ("vips-dev-8.18/bin/vips-modules-8.18/vips-jxl.dll", [6]),
            ("vips-dev-8.18/include/vips/vips.h", [7]),
            ("vips-dev-8.18/README.md", [8]));
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/vips-dev-x64-all.zip");

        var result = await downloader.DownloadToolAsync(
            "vips",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var vipsDir = Path.Combine(_toolsBasePath, "vips");
        File.ReadAllBytes(Path.Combine(vipsDir, exeName)).Should().Equal([1, 2, 3]);
        File.ReadAllBytes(Path.Combine(vipsDir, "libvips-42.dll")).Should().Equal([4, 5]);
        File.ReadAllBytes(Path.Combine(vipsDir, "vips-modules-8.18", "vips-jxl.dll")).Should().Equal([6]);
        Directory.EnumerateFiles(vipsDir, "*", SearchOption.AllDirectories).Should().HaveCount(3);
        File.Exists(ExpectedToolPath("vips")).Should().BeFalse();
        // The downloader keeps an empty bin folder from its start; vips adds only its own folder.
        Directory.GetFileSystemEntries(_toolsBasePath).Select(entry => Path.GetFileName(entry))
            .Should().BeEquivalentTo(["bin", "vips"]);
        Directory.EnumerateFileSystemEntries(Path.Combine(_toolsBasePath, "bin")).Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadToolAsync_ForVipsOverAnInstalledCopy_KeepsTheOldFolderForRollback()
    {
        var exeName = "vips" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var vipsDir = Path.Combine(_toolsBasePath, "vips");
        Directory.CreateDirectory(vipsDir);
        await File.WriteAllBytesAsync(Path.Combine(vipsDir, exeName), [7, 7, 7], TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(vipsDir, "old-only.dll"), [8], TestContext.Current.CancellationToken);
        var payload = CreateZip(("vips-dev-8.18/bin/" + exeName, [1, 2, 3]));
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/vips-dev-x64-all.zip");

        var result = await downloader.DownloadToolAsync(
            "vips",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        File.ReadAllBytes(Path.Combine(vipsDir, exeName)).Should().Equal([1, 2, 3]);
        File.Exists(Path.Combine(vipsDir, "old-only.dll")).Should().BeFalse();
        var rollbackDirs = Directory.GetDirectories(Path.Combine(_toolsBasePath, "rollback", "vips"));
        rollbackDirs.Should().ContainSingle();
        File.ReadAllBytes(Path.Combine(rollbackDirs[0], "vips", exeName)).Should().Equal([7, 7, 7]);
        File.ReadAllBytes(Path.Combine(rollbackDirs[0], "vips", "old-only.dll")).Should().Equal([8]);
        File.Exists(Path.Combine(rollbackDirs[0], "manifest.json")).Should().BeTrue();
        Directory.GetDirectories(_toolsBasePath, ".install-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ImportToolAsync_ForVips_RefusesAnEntryThatClimbsOutOfTheFolder()
    {
        // An import unpacks under tools/.import-*/stage, so "../../" from
        // there would land in the tools folder itself.
        var exeName = "vips" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(
            ("vips-dev-8.18/bin/" + exeName, [1, 2, 3]),
            ("vips-dev-8.18/bin/../../escaped.dll", [6]));
        var file = WriteIncomingFile("vips-dev-x64-all-8.18.8.zip", payload);
        var downloader = CreateDownloader(new CountingHandler());
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        SetAllPlatformUrls(info!, "https://example.test/vips-dev-x64-all-8.18.8.zip");
        info!.ExpectedChecksum = Sha256(payload);

        var result = await downloader.ImportToolAsync(
            "vips",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("outside the install folder");
        File.Exists(Path.Combine(_toolsBasePath, "escaped.dll")).Should().BeFalse();
        Directory.Exists(Path.Combine(_toolsBasePath, "vips")).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_ForPinnedVips_RefusesAFileOfAnotherSize()
    {
        Assert.SkipUnless(IsWindowsX64, "The pinned build is a Windows x64 file.");
        var payload = CreateZip(("anything.txt", [1]));
        var downloader = CreateDownloader(payload);

        var result = await downloader.DownloadToolAsync(
            "vips",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain($"is {payload.Length:N0} bytes").And.Contain($"{19_877_150:N0}");
        Directory.Exists(Path.Combine(_toolsBasePath, "vips")).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_WhenTheServerSendsMoreThanThePinnedSize_StopsAtThatSize()
    {
        var payload = new byte[4096];
        var downloader = CreateDownloader(payload);
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        info!.ExpectedChecksum = Sha256(payload);
        SetAllPlatformUrls(info, "https://example.test/vips-dev-x64-all.zip");
        info.ExpectedSizes = info.PlatformUrls.Keys.ToDictionary(key => key, _ => 1024L);

        var result = await downloader.DownloadToolAsync(
            "vips",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain($"exceeds the {1024:N0}-byte limit");
        Directory.Exists(Path.Combine(_toolsBasePath, "vips")).Should().BeFalse();
    }

    [Fact]
    public async Task ImportToolAsync_WithAFileOfAnotherSizeThanThePin_SaysWhichFileItExpects()
    {
        var exeName = "vips" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(("vips-dev-8.18/bin/" + exeName, [1, 2, 3]));
        var file = WriteIncomingFile("vips-dev-x64-all-8.18.8.zip", payload);
        var downloader = CreateDownloader(new CountingHandler());
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        SetAllPlatformUrls(info!, "https://example.test/vips-dev-x64-all-8.18.8.zip");
        info!.ExpectedChecksum = Sha256(payload);
        info.ExpectedSizes = info.PlatformUrls.Keys.ToDictionary(key => key, _ => payload.Length + 1L);

        var result = await downloader.ImportToolAsync(
            "vips",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("is not the vips file this version expects")
            .And.Contain($"It is {payload.Length:N0} bytes, and that file is {payload.Length + 1:N0}");
        Directory.Exists(Path.Combine(_toolsBasePath, "vips")).Should().BeFalse();
    }

    [Fact]
    public async Task ImportToolAsync_ForVipsWithTheRightFile_InstallsItsFolder()
    {
        var exeName = "vips" + (OperatingSystem.IsWindows() ? ".exe" : "");
        var payload = CreateZip(
            ("vips-dev-8.18/bin/" + exeName, [1, 2, 3]),
            ("vips-dev-8.18/bin/vips-modules-8.18/vips-heif.dll", [5]));
        var file = WriteIncomingFile("vips-dev-x64-all-8.18.8.zip", payload);
        var handler = new CountingHandler();
        var downloader = CreateDownloader(handler);
        var info = downloader.GetToolDownloadInfo("vips");
        info.Should().NotBeNull();
        SetAllPlatformUrls(info!, "https://example.test/vips-dev-x64-all-8.18.8.zip");
        info!.ExpectedChecksum = Sha256(payload);
        info.ExpectedSizes = info.PlatformUrls.Keys.ToDictionary(key => key, _ => (long)payload.Length);

        var result = await downloader.ImportToolAsync(
            "vips",
            file,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.ChecksumVerified.Should().BeTrue();
        File.ReadAllBytes(Path.Combine(_toolsBasePath, "vips", exeName)).Should().Equal([1, 2, 3]);
        File.ReadAllBytes(Path.Combine(_toolsBasePath, "vips", "vips-modules-8.18", "vips-heif.dll")).Should().Equal([5]);
        Directory.GetFileSystemEntries(_toolsBasePath).Select(entry => Path.GetFileName(entry))
            .Should().BeEquivalentTo(["bin", "vips"]);
        Directory.EnumerateFileSystemEntries(Path.Combine(_toolsBasePath, "bin")).Should().BeEmpty();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void IdentifyToolFile_ShouldRecognizeDownloadsByNameOrContents()
    {
        var downloader = CreateDownloader(new CountingHandler());
        var exeSuffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var pandocZip = WriteIncomingFile(
            "renamed-on-the-phone.zip",
            CreateZip(("pandoc-3.14/pandoc" + exeSuffix, [1])));
        var unrelatedZip = WriteIncomingFile("photos.zip", CreateZip(("holiday.jpg", [1])));
        var brokenZip = WriteIncomingFile("broken.zip", [1, 2, 3]);

        downloader.IdentifyToolFile(pandocZip).Should().Be("pandoc");
        downloader.IdentifyToolFile(unrelatedZip).Should().BeNull();
        downloader.IdentifyToolFile(brokenZip).Should().BeNull();
        downloader.IdentifyToolFile(Path.Combine(_incomingPath, "notes.txt")).Should().BeNull();
        downloader.IdentifyToolFile(Path.Combine(_incomingPath, "deno (2)" + exeSuffix)).Should().Be("deno");

        var pinnedName = downloader.GetOfflineSource("ffmpeg")?.FileName;
        if (pinnedName is not null)
            downloader.IdentifyToolFile(Path.Combine(_incomingPath, pinnedName)).Should().Be("ffmpeg");
    }

    [Theory]
    [InlineData("yt-dlp (1).exe", "yt-dlp.exe")]
    [InlineData("deno-x86_64-pc-windows-msvc (12).zip", "deno-x86_64-pc-windows-msvc.zip")]
    [InlineData("yt-dlp_linux (3)", "yt-dlp_linux")]
    [InlineData("tool (final).zip", "tool (final).zip")]
    [InlineData("a (1) b.zip", "a (1) b.zip")]
    [InlineData(" (1).zip", " (1).zip")]
    [InlineData("plain.zip", "plain.zip")]
    public void NormalizeImportedFileName_ShouldDropOnlyABrowserCopyNumber(string fileName, string expected)
    {
        ToolDownloader.NormalizeImportedFileName(fileName).Should().Be(expected);
    }

    public void Dispose()
    {
        foreach (var path in new[] { _toolsBasePath, _incomingPath })
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch { }
        }
    }

    private string WriteIncomingFile(string name, byte[] content)
    {
        Directory.CreateDirectory(_incomingPath);
        var path = Path.Combine(_incomingPath, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string ExpectedToolPathAfterCreatingBin(string executableName)
    {
        Directory.CreateDirectory(Path.Combine(_toolsBasePath, "bin"));
        return ExpectedToolPath(executableName);
    }

    private ToolDownloader CreateDownloader(byte[] payload)
    {
        var options = Options.Create(new ConverterXOptions
        {
            ToolsBasePath = _toolsBasePath,
            SearchSystemTools = false,
        });
        return new ToolDownloader(options, new HttpClient(new StaticPayloadHandler(payload)));
    }

    private ToolDownloader CreateDownloader(HttpMessageHandler handler)
    {
        var options = Options.Create(new ConverterXOptions
        {
            ToolsBasePath = _toolsBasePath,
            SearchSystemTools = false,
        });
        return new ToolDownloader(options, new HttpClient(handler));
    }

    private static byte[] CreateZip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static string Sha256(byte[] payload)
    {
        var hash = SHA256.HashData(payload);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string ExpectedToolPath(string executableName)
    {
        var exeName = executableName + (OperatingSystem.IsWindows() ? ".exe" : "");
        return Path.Combine(_toolsBasePath, "bin", exeName);
    }

    private static void SetAllPlatformUrls(ToolDownloadInfo info, string url)
    {
        info.ExpectedChecksums = null;
        info.ExpectedSizes = null;
        info.RequireReleaseVersionMatch = false;
        info.PlatformUrls = new Dictionary<string, string>
        {
            ["windows-x64"] = url,
            ["windows-arm64"] = url,
            ["linux-x64"] = url,
            ["linux-arm64"] = url,
            ["macos-x64"] = url,
            ["macos-arm64"] = url,
            ["windows"] = url,
            ["linux"] = url,
            ["macos"] = url,
        };
    }

    private sealed class StaticPayloadHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            response.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(response);
        }
    }

    // Records every address asked for. Serves the release JSON to the GitHub
    // API and the payload to anything else.
    private sealed class CountingHandler(string releaseJson = "{}", byte[]? payload = null) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            HttpContent content = request.RequestUri.Host == "api.github.com"
                ? new StringContent(releaseJson, Encoding.UTF8, "application/json")
                : new ByteArrayContent(payload ?? []);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class NoLengthPayloadHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            // StreamContent does not expose a Content-Length, forcing the
            // downloader to rely on the streaming byte-count guard.
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new ForwardOnlyStream(payload))
            };
            return Task.FromResult(response);
        }
    }

    // A non-seekable read stream so StreamContent cannot derive a
    // Content-Length, forcing the downloader onto its streaming byte guard.
    private sealed class ForwardOnlyStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ReleasePayloadHandler(string releaseJson, byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpContent content = request.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal)
                ? new StringContent(releaseJson, Encoding.UTF8, "application/json")
                : new ByteArrayContent(payload);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            content.Headers.ContentLength ??= content is ByteArrayContent ? payload.Length : null;
            return Task.FromResult(response);
        }
    }
}
