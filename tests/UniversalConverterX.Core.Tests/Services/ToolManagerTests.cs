using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UniversalConverterX.Core.Configuration;
using UniversalConverterX.Core.Interfaces;
using UniversalConverterX.Core.Services;

namespace UniversalConverterX.Core.Tests.Services;

public class ToolManagerTests
{
    private readonly Mock<IOptions<ConverterXOptions>> _optionsMock;
    private readonly Mock<ILogger<ToolManager>> _loggerMock;
    private readonly string _toolsBasePath;
    private readonly ToolManager _toolManager;

    public ToolManagerTests()
    {
        _toolsBasePath = Path.Combine(Path.GetTempPath(), "ucx-test-tools");

        var options = new ConverterXOptions
        {
            ToolsBasePath = _toolsBasePath,
            SearchSystemTools = false
        };
        _optionsMock = new Mock<IOptions<ConverterXOptions>>();
        _optionsMock.Setup(x => x.Value).Returns(options);

        _loggerMock = new Mock<ILogger<ToolManager>>();

        _toolManager = new ToolManager(_optionsMock.Object, _loggerMock.Object);
    }

    [Fact]
    public void ToolsBasePath_ShouldReturnConfiguredPath()
    {
        _toolManager.ToolsBasePath.Should().Be(_toolsBasePath);
    }

    [Theory]
    [InlineData("ffmpeg")]
    [InlineData("imagemagick")]
    [InlineData("pandoc")]
    [InlineData("calibre")]
    [InlineData("libreoffice")]
    [InlineData("7zip")]
    [InlineData("inkscape")]
    [InlineData("ghostscript")]
    public void GetToolPath_KnownTool_ShouldReturnPath(string toolName)
    {
        var path = _toolManager.GetToolPath(toolName);

        path.Should().NotBeNullOrEmpty();
        path.Should().StartWith(_toolsBasePath);
        path.Should().Contain(toolName == "imagemagick" ? "magick" :
                             toolName == "ghostscript" ? "gs" :
                             toolName == "calibre" ? "ebook-convert" :
                             toolName == "libreoffice" ? "soffice" :
                             toolName == "7zip" ? "7z" :
                             toolName);
    }

    [Theory]
    [InlineData("vips", "vips", "vips")]
    [InlineData("libjxl", "bin", "cjxl")]
    [InlineData("libheif", "bin", "heif-convert")]
    [InlineData("resvg", "bin", "resvg")]
    [InlineData("potrace", "bin", "potrace")]
    public void GetToolPath_ImageTools_ShouldPointWhereTheDownloaderInstallsThem(
        string toolName,
        string folder,
        string executable)
    {
        var exeName = executable + (OperatingSystem.IsWindows() ? ".exe" : "");

        _toolManager.GetToolPath(toolName).Should().Be(Path.Combine(_toolsBasePath, folder, exeName));
    }

    [Fact]
    public void GetToolPath_VipsOnlyInTheSharedBinFolder_IsFound()
    {
        // VipsConverter runs a vips.exe left in tools/bin, so Settings and
        // `ucx tools check` must not call it missing.
        // Its own tools folder: a vips.exe left in the shared one would answer
        // for every other test that expects the tools/vips default.
        var toolsPath = Path.Combine(Path.GetTempPath(), "ucx-test-tools-vipsbin", Guid.NewGuid().ToString("N"));
        var exeName = OperatingSystem.IsWindows() ? "vips.exe" : "vips";
        var binDir = Path.Combine(toolsPath, "bin");
        try
        {
            Directory.CreateDirectory(binDir);
            File.WriteAllText(Path.Combine(binDir, exeName), "fake");
            var manager = new ToolManager(Options.Create(new ConverterXOptions
            {
                ToolsBasePath = toolsPath,
                SearchSystemTools = false,
            }), _loggerMock.Object);

            manager.GetToolPath("vips").Should().Be(Path.Combine(binDir, exeName));
        }
        finally
        {
            if (Directory.Exists(toolsPath))
                Directory.Delete(toolsPath, recursive: true);
        }
    }

    [Fact]
    public void GetToolPath_UnknownTool_ShouldThrowArgumentException()
    {
        var action = () => _toolManager.GetToolPath("unknown-tool");

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void IsToolAvailable_NonExistentTool_ShouldReturnFalse()
    {
        var result = _toolManager.IsToolAvailable("ffmpeg");

        result.Should().BeFalse();
    }

    [Fact]
    public void IsToolAvailable_ExistentTool_ShouldReturnTrue()
    {
        // Create a fake tool in the tools directory
        var binDir = Path.Combine(_toolsBasePath, "bin");
        Directory.CreateDirectory(binDir);

        var toolPath = Path.Combine(binDir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        File.WriteAllText(toolPath, "fake executable");

        try
        {
            var result = _toolManager.IsToolAvailable("ffmpeg");
            result.Should().BeTrue();
        }
        finally
        {
            if (File.Exists(toolPath))
                File.Delete(toolPath);
        }
    }

    [Fact]
    public async Task GetToolVersionAsync_NonExistentTool_ShouldReturnNull()
    {
        var version = await _toolManager.GetToolVersionAsync(
            "ffmpeg",
            TestContext.Current.CancellationToken);

        version.Should().BeNull();
    }

    [Fact]
    public async Task GetToolVersionAsync_WhenTheToolIsInstalledAfterTheFirstLookup_ShouldReadItsVersion()
    {
        // Any program that answers --version will do. The tar that ships with
        // Windows stands in for pandoc here.
        var windowsTar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        Assert.SkipUnless(
            OperatingSystem.IsWindows() && File.Exists(windowsTar),
            "Needs the tar.exe that ships with Windows.");
        var toolsPath = Path.Combine(Path.GetTempPath(), "ucx-test-tools-late", Guid.NewGuid().ToString("N"));
        try
        {
            var manager = new ToolManager(Options.Create(new ConverterXOptions
            {
                ToolsBasePath = toolsPath,
                SearchSystemTools = false,
            }));
            (await manager.GetToolVersionAsync("pandoc", TestContext.Current.CancellationToken)).Should().BeNull();

            Directory.CreateDirectory(Path.Combine(toolsPath, "bin"));
            File.Copy(windowsTar, Path.Combine(toolsPath, "bin", "pandoc.exe"));

            var version = await manager.GetToolVersionAsync("pandoc", TestContext.Current.CancellationToken);
            version.Should().NotBeNullOrEmpty();
            manager.GetAvailableTools().Single(tool => tool.Id == "pandoc").Version.Should().Be(version);

            File.Delete(Path.Combine(toolsPath, "bin", "pandoc.exe"));
            (await manager.GetToolVersionAsync("pandoc", TestContext.Current.CancellationToken)).Should().BeNull();
            manager.GetAvailableTools().Single(tool => tool.Id == "pandoc").Version.Should().BeNull();
        }
        finally
        {
            if (Directory.Exists(toolsPath))
                Directory.Delete(toolsPath, recursive: true);
        }
    }

    [Fact]
    public async Task GetToolVersionAsync_ConcurrentCallers_ShouldKeepVersionCacheConsistent()
    {
        var toolNames = new[]
        {
            "ffmpeg", "imagemagick", "pandoc", "calibre", "libreoffice",
            "7zip", "inkscape", "ghostscript", "yt-dlp", "deno"
        };
        var tasks = Enumerable.Range(0, 512)
            .Select(index => Task.Run(async () =>
            {
                var toolName = toolNames[index % toolNames.Length];
                var version = await _toolManager.GetToolVersionAsync(
                    index % 2 == 0 ? toolName : toolName.ToUpperInvariant());

                _toolManager.GetAvailableTools().Should().NotBeEmpty();
                return version;
            }))
            .ToArray();
        var allTasks = Task.WhenAll(tasks);

        var completed = await Task.WhenAny(
            allTasks,
            Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        completed.Should().Be(allTasks);
        await allTasks;
    }

    [Fact]
    public void GetAvailableTools_ShouldReturnAllKnownTools()
    {
        var tools = _toolManager.GetAvailableTools();

        tools.Should().NotBeEmpty();
        tools.Should().Contain(t => t.Id == "ffmpeg");
        tools.Should().Contain(t => t.Id == "imagemagick");
        tools.Should().Contain(t => t.Id == "pandoc");
        tools.Should().Contain(t => t.Id == "calibre");
        tools.Should().Contain(t => t.Id == "libreoffice");
        tools.Should().Contain(t => t.Id == "7zip");
        tools.Should().Contain(t => t.Id == "inkscape");
        tools.Should().Contain(t => t.Id == "ghostscript");
        tools.Should().Contain(t => t.Id == "yt-dlp");
        tools.Should().Contain(t => t.Id == "deno");
        tools.Should().Contain(t => t.Id == "vips");
        tools.Should().Contain(t => t.Id == "libjxl");
        tools.Should().Contain(t => t.Id == "libheif");
        tools.Should().Contain(t => t.Id == "resvg");
        tools.Should().Contain(t => t.Id == "potrace");
        tools.Select(t => t.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void GetAvailableTools_EveryToolNamesItsWebsite()
    {
        foreach (var tool in _toolManager.GetAvailableTools())
        {
            Uri.TryCreate(tool.Website, UriKind.Absolute, out var site).Should().BeTrue(tool.Id);
            site!.Scheme.Should().Be("https", tool.Id);
        }
    }

    [Fact]
    public void GetAvailableTools_ShouldIncludeToolDetails()
    {
        var tools = _toolManager.GetAvailableTools();
        var ffmpeg = tools.FirstOrDefault(t => t.Id == "ffmpeg");

        ffmpeg.Should().NotBeNull();
        ffmpeg!.Name.Should().Be("FFmpeg");
        ffmpeg.ExecutableName.Should().Be("ffmpeg");
        ffmpeg.Description.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task VerifyToolIntegrityAsync_NonExistentTool_ShouldReturnFalse()
    {
        var result = await _toolManager.VerifyToolIntegrityAsync(
            "ffmpeg",
            TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadToolAsync_WithoutConfiguredDownloader_ShouldReturnFailure()
    {
        var result = await _toolManager.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task DownloadToolAsync_WithConfiguredDownloader_ShouldDelegate()
    {
        var expected = new ToolDownloadResult(true, "ffmpeg", "1.0.0", null);
        var downloader = new RecordingToolDownloader(expected);
        var manager = new ToolManager(_optionsMock.Object, downloader);

        var result = await manager.DownloadToolAsync(
            "ffmpeg",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Should().Be(expected);
        downloader.ToolName.Should().Be("ffmpeg");
    }

    [Fact]
    public void GetToolPath_CaseInsensitive_ShouldWork()
    {
        var path1 = _toolManager.GetToolPath("FFmpeg");
        var path2 = _toolManager.GetToolPath("ffmpeg");
        var path3 = _toolManager.GetToolPath("FFMPEG");

        path1.Should().Be(path2);
        path2.Should().Be(path3);
    }

    [Theory]
    [InlineData("ffmpeg version n8.1.2-21-gce3c09c101 Copyright", "8.1.2-21-gce3c09c101")]
    [InlineData("deno 2.9.3", "2.9.3")]
    [InlineData("yt-dlp v2026.07.04", "2026.07.04")]
    [InlineData("vips-8.18.8", "8.18.8")]
    [InlineData("vips-8.18.8\r\n", "8.18.8")]
    public void ExtractVersion_ShouldReadPrefixedPrimaryVersion(string output, string expected)
    {
        ToolManager.ExtractVersion(output).Should().Be(expected);
    }

    private sealed class RecordingToolDownloader(ToolDownloadResult result) : IToolDownloader
    {
        public string? ToolName { get; private set; }

        public Task<ToolDownloadResult> DownloadToolAsync(
            string toolName,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ToolName = toolName;
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<ToolDownloadResult>> DownloadToolsAsync(
            IEnumerable<string> toolNames,
            IProgress<BatchDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ToolDownloadResult>>([result]);

        public Task<ToolUpdateInfo?> CheckForUpdateAsync(
            string toolName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ToolUpdateInfo?>(null);

        public ToolDownloadInfo? GetToolDownloadInfo(string toolName) => null;

        public IReadOnlyList<string> GetDownloadableTools() => [];

        public ToolOfflineSource? GetOfflineSource(string toolName) => null;

        public IReadOnlyList<ToolOfflineSource> GetOfflineSources() => [];

        public string? IdentifyToolFile(string filePath) => null;

        public Task<ToolImportResult> ImportToolAsync(
            string toolName,
            string filePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolImportResult(false, toolName, null, null, false, "not used"));
    }
}
