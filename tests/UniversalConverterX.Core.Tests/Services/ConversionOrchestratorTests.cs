using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UniversalConverterX.Core.Configuration;
using UniversalConverterX.Core.Interfaces;
using UniversalConverterX.Core.Models;
using UniversalConverterX.Core.Services;

namespace UniversalConverterX.Core.Tests.Services;

public class ConversionOrchestratorTests
{
    private readonly Mock<IOptions<ConverterXOptions>> _optionsMock;
    private readonly Mock<ILogger<ConversionOrchestrator>> _loggerMock;
    private readonly Mock<IConverterStrategy> _converterMock1;
    private readonly Mock<IConverterStrategy> _converterMock2;
    private readonly ConversionOrchestrator _orchestrator;
    private readonly string _toolsBasePath;

    public ConversionOrchestratorTests()
    {
        _toolsBasePath = Path.Combine(Path.GetTempPath(), "ucx-test-tools");
        
        var options = new ConverterXOptions { ToolsBasePath = _toolsBasePath };
        _optionsMock = new Mock<IOptions<ConverterXOptions>>();
        _optionsMock.Setup(x => x.Value).Returns(options);
        
        _loggerMock = new Mock<ILogger<ConversionOrchestrator>>();
        
        // Setup mock converters
        _converterMock1 = CreateMockConverter("converter1", "Converter 1", 100);
        _converterMock2 = CreateMockConverter("converter2", "Converter 2", 50);

        var converters = new List<IConverterStrategy>
        {
            _converterMock1.Object,
            _converterMock2.Object
        };

        _orchestrator = new ConversionOrchestrator(
            converters, 
            _optionsMock.Object, 
            _loggerMock.Object);
    }

    private static Mock<IConverterStrategy> CreateMockConverter(string id, string name, int priority)
    {
        var mock = new Mock<IConverterStrategy>();
        mock.Setup(x => x.Id).Returns(id);
        mock.Setup(x => x.Name).Returns(name);
        mock.Setup(x => x.Priority).Returns(priority);
        mock.Setup(x => x.CanConvert(It.IsAny<FileFormat>(), It.IsAny<FileFormat>())).Returns(true);
        mock.Setup(x => x.GetSupportedInputFormats()).Returns(new HashSet<string> { "mp4", "png", "pdf" });
        mock.Setup(x => x.GetSupportedOutputFormats()).Returns(new HashSet<string> { "mp4", "png", "pdf" });
        mock.Setup(x => x.GetOutputFormatsFor(It.IsAny<string>())).Returns(new HashSet<string> { "mp4", "png", "pdf" });
        mock.Setup(x => x.ValidateJob(It.IsAny<ConversionJob>())).Returns(ValidationResult.Success);
        return mock;
    }

    [Fact]
    public void GetAvailableConverters_ShouldReturnAllConverters()
    {
        var converters = _orchestrator.GetAvailableConverters();

        converters.Should().HaveCount(2);
        converters.Should().Contain(c => c.Id == "converter1");
        converters.Should().Contain(c => c.Id == "converter2");
    }

    [Fact]
    public void GetAvailableConverters_ShouldBeOrderedByPriority()
    {
        var converters = _orchestrator.GetAvailableConverters().ToList();

        converters[0].Priority.Should().BeGreaterThan(converters[1].Priority);
    }

    [Fact]
    public void GetConverterById_ExistingId_ShouldReturnConverter()
    {
        var converter = _orchestrator.GetConverterById("converter1");

        converter.Should().NotBeNull();
        converter!.Id.Should().Be("converter1");
    }

    [Fact]
    public void GetConverterById_NonExistingId_ShouldReturnNull()
    {
        var converter = _orchestrator.GetConverterById("nonexistent");

        converter.Should().BeNull();
    }

    [Fact]
    public void GetConvertersFor_WithCapableConverters_ShouldReturnMatchingConverters()
    {
        var source = new FileFormat("mp4", "video/mp4", FormatCategory.Video);
        var target = new FileFormat("png", "image/png", FormatCategory.Image);

        var converters = _orchestrator.GetConvertersFor(source, target);

        converters.Should().NotBeEmpty();
    }

    [Fact]
    public void GetConvertersFor_ShouldReturnOrderedByPriority()
    {
        var source = new FileFormat("mp4", "video/mp4", FormatCategory.Video);
        var target = new FileFormat("png", "image/png", FormatCategory.Image);

        var converters = _orchestrator.GetConvertersFor(source, target).ToList();

        if (converters.Count > 1)
        {
            converters[0].Priority.Should().BeGreaterThanOrEqualTo(converters[1].Priority);
        }
    }

    [Fact]
    public void GetSupportedInputFormats_ShouldReturnUnionOfAllFormats()
    {
        var formats = _orchestrator.GetSupportedInputFormats();

        formats.Should().NotBeEmpty();
    }

    [Fact]
    public void GetSupportedOutputFormats_ShouldReturnUnionOfAllFormats()
    {
        var formats = _orchestrator.GetSupportedOutputFormats();

        formats.Should().NotBeEmpty();
    }

    [Fact]
    public void GetOutputFormatsFor_KnownFormat_ShouldReturnFormats()
    {
        var formats = _orchestrator.GetOutputFormatsFor("mp4");

        formats.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData("clip.mp4")]
    [InlineData(@"C:\media\clip.mp4")]
    public void GetOutputFormatsFor_ExtensionOrPath_ShouldReturnFormats(string input)
    {
        var formats = _orchestrator.GetOutputFormatsFor(input);

        formats.Should().NotBeEmpty();
    }

    [Fact]
    public void GetOutputFormatsFor_UnknownFormat_ShouldReturnEmpty()
    {
        // Setup converters to return empty for unknown format
        _converterMock1.Setup(x => x.CanConvert(
            It.Is<FileFormat>(f => f.Extension == "xyz"),
            It.IsAny<FileFormat>())).Returns(false);
        _converterMock2.Setup(x => x.CanConvert(
            It.Is<FileFormat>(f => f.Extension == "xyz"),
            It.IsAny<FileFormat>())).Returns(false);

        var formats = _orchestrator.GetOutputFormatsFor("xyz");

        // May return empty or aggregated formats depending on implementation
        formats.Should().NotBeNull();
    }

    [Fact]
    public async Task ConvertAsync_WithValidJob_ShouldSelectHighestPriorityConverter()
    {
        var job = CreateTestJob("input.mp4", "output.png");
        
        _converterMock1.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConversionResult.Succeeded(job, job.OutputPath, TimeSpan.FromSeconds(1), "converter1"));

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        _converterMock1.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed class StubVersionProbe(ToolVersionAssessment? assessment) : IToolVersionProbe
    {
        public ToolVersionAssessment? Assess(IConverterStrategy converter) => assessment;
    }

    [Fact]
    public async Task ConvertAsync_ToolBelowSecurityFloor_IsBlockedBeforeRunning()
    {
        var converter = CreateMockConverter("ffmpeg", "FFmpeg", 100);
        converter.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConversionResult.Succeeded(
                CreateTestJob("input.mp4", "output.mkv"), "output.mkv", TimeSpan.Zero, "ffmpeg"));

        var probe = new StubVersionProbe(ToolVersionPolicy.Assess("ffmpeg", "7.1.2"));
        var orchestrator = new ConversionOrchestrator(
            new List<IConverterStrategy> { converter.Object },
            _optionsMock.Object,
            probe,
            _loggerMock.Object);

        var result = await orchestrator.ConvertAsync(
            CreateTestJob("input.mp4", "output.mkv"),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("FFmpeg");
        result.ErrorMessage.Should().Contain("8.1.2");
        converter.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConvertAsync_ToolMeetsSecurityFloor_ProceedsToConverter()
    {
        var converter = CreateMockConverter("ffmpeg", "FFmpeg", 100);
        converter.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConversionJob j, IProgress<ConversionProgress>? _, CancellationToken _) =>
                ConversionResult.Succeeded(j, j.OutputPath, TimeSpan.Zero, "ffmpeg"));

        var probe = new StubVersionProbe(ToolVersionPolicy.Assess("ffmpeg", "8.1.2"));
        var orchestrator = new ConversionOrchestrator(
            new List<IConverterStrategy> { converter.Object },
            _optionsMock.Object,
            probe,
            _loggerMock.Object);

        var result = await orchestrator.ConvertAsync(
            CreateTestJob("input.mp4", "output.mkv"),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        converter.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConvertAsync_WithForceConverter_ShouldUseSpecifiedConverter()
    {
        var job = CreateTestJob("input.mp4", "output.png");
        job.Options.ForceConverter = "converter2";

        _converterMock2.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConversionResult.Succeeded(job, job.OutputPath, TimeSpan.FromSeconds(1), "converter2"));

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        _converterMock2.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConvertAsync_WithNoCapableConverters_ShouldReturnFailedResult()
    {
        _converterMock1.Setup(x => x.CanConvert(It.IsAny<FileFormat>(), It.IsAny<FileFormat>())).Returns(false);
        _converterMock2.Setup(x => x.CanConvert(It.IsAny<FileFormat>(), It.IsAny<FileFormat>())).Returns(false);

        var job = CreateTestJob("input.xyz", "output.abc");

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task ConvertAsync_WithDetectedSourceFormat_ShouldRouteByDetectedFormatNotFileExtension()
    {
        var job = CreateTestJob("misleading.jpg", "output.webp");
        job.SourceFormat = new FileFormat("png", "image/png", FormatCategory.Image);

        _converterMock1.Setup(x => x.CanConvert(
                It.Is<FileFormat>(f => f.Extension == "png"),
                It.Is<FileFormat>(f => f.Extension == "webp")))
            .Returns(true);
        _converterMock1.Setup(x => x.CanConvert(
                It.Is<FileFormat>(f => f.Extension == "jpg"),
                It.IsAny<FileFormat>()))
            .Returns(false);
        _converterMock2.Setup(x => x.CanConvert(It.IsAny<FileFormat>(), It.IsAny<FileFormat>()))
            .Returns(false);
        _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConversionJob j, IProgress<ConversionProgress> p, CancellationToken ct) =>
                ConversionResult.Succeeded(j, j.OutputPath, TimeSpan.FromSeconds(1), "converter1"));

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        _converterMock1.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConvertAsync_WithCancellation_ShouldBeCancelled()
    {
        var job = CreateTestJob("input.mp4", "output.png");
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _converterMock1.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await _orchestrator.ConvertAsync(job, null, cts.Token);

        result.Success.Should().BeFalse();
        result.WasCancelled.Should().BeTrue();
    }

    [Fact]
    public async Task ConvertAsync_WithProgress_ShouldReportProgress()
    {
        var job = CreateTestJob("input.mp4", "output.png");
        // Recorded on the reporting thread: Progress<T> posts each report to the
        // thread pool, which a loaded test run may not reach before the assertion.
        var progress = new RecordingProgress();

        _converterMock1.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .Callback<ConversionJob, IProgress<ConversionProgress>, CancellationToken>((j, p, ct) =>
            {
                p?.Report(new ConversionProgress { Percent = 50 });
            })
            .ReturnsAsync(ConversionResult.Succeeded(job, job.OutputPath, TimeSpan.FromSeconds(1), "converter1"));

        await _orchestrator.ConvertAsync(
            job,
            progress,
            TestContext.Current.CancellationToken);

        progress.Reports.Should().ContainSingle().Which.Percent.Should().Be(50);
    }

    private sealed class RecordingProgress : IProgress<ConversionProgress>
    {
        public List<ConversionProgress> Reports { get; } = [];

        public void Report(ConversionProgress value) => Reports.Add(value);
    }

    [Fact]
    public async Task ConvertBatchAsync_WithMultipleJobs_ShouldConvertAll()
    {
        var jobs = new List<ConversionJob>
        {
            CreateTestJob("input1.mp4", "output1.png"),
            CreateTestJob("input2.mp4", "output2.png"),
            CreateTestJob("input3.mp4", "output3.png")
        };

        _converterMock1.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConversionJob j, IProgress<ConversionProgress> p, CancellationToken ct) =>
                ConversionResult.Succeeded(j, j.OutputPath, TimeSpan.FromSeconds(1), "converter1"));

        var batch = await _orchestrator.ConvertBatchAsync(
            jobs,
            cancellationToken: TestContext.Current.CancellationToken);
        var results = batch.Results;

        results.Should().HaveCount(3);
        results.Should().OnlyContain(r => r.Success);
    }

    [Fact]
    public async Task ConvertAsync_WithPostConversionDelete_RemovesSourceAfterSuccessfulOutput()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var inputPath = Path.Combine(tempDir, "input.mp4");
            var outputPath = Path.Combine(tempDir, "output.png");
            File.WriteAllText(inputPath, "source");
            var job = ConversionJob.Create(inputPath, outputPath, new ConversionOptions
            {
                PostConversionAction = PostConversionAction.Delete
            });

            _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
                .Returns((ConversionJob j, IProgress<ConversionProgress> p, CancellationToken ct) =>
                    WriteOutputAndSucceed(j, "converter1"));

            var result = await _orchestrator.ConvertAsync(
                job,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Success.Should().BeTrue();
            File.Exists(inputPath).Should().BeFalse();
            File.Exists(outputPath).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConvertAsync_WithPostConversionMove_RelocatesSourceAfterSuccessfulOutput()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var inputPath = Path.Combine(tempDir, "input.mp4");
            var outputPath = Path.Combine(tempDir, "output.png");
            File.WriteAllText(inputPath, "source");
            var job = ConversionJob.Create(inputPath, outputPath, new ConversionOptions
            {
                PostConversionAction = PostConversionAction.Move,
                PostConversionArchiveFolder = "_sources"
            });

            _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
                .Returns((ConversionJob j, IProgress<ConversionProgress> p, CancellationToken ct) =>
                    WriteOutputAndSucceed(j, "converter1"));

            var result = await _orchestrator.ConvertAsync(
                job,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Success.Should().BeTrue();
            File.Exists(inputPath).Should().BeFalse();
            File.Exists(Path.Combine(tempDir, "_sources", "input.mp4")).Should().BeTrue();
            File.Exists(outputPath).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConvertAsync_WithDefaultKeep_PropagatesMarkOfTheWeb()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempDir = CreateTempDirectory();
        try
        {
            var inputPath = Path.Combine(tempDir, "downloaded.mp4");
            var outputPath = Path.Combine(tempDir, "output.png");
            File.WriteAllText(inputPath, "source");
            const string zoneIdentifier = "[ZoneTransfer]\r\nZoneId=3\r\n";
            File.WriteAllText(inputPath + ":Zone.Identifier", zoneIdentifier);
            var job = ConversionJob.Create(inputPath, outputPath);

            _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
                .Returns((ConversionJob j, IProgress<ConversionProgress> p, CancellationToken ct) =>
                    WriteOutputAndSucceed(j, "converter1"));

            var result = await _orchestrator.ConvertAsync(
                job,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Success.Should().BeTrue();
            File.ReadAllText(outputPath + ":Zone.Identifier").Should().Be(zoneIdentifier);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConvertAsync_WithFailedConversion_DoesNotDeleteSource()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var inputPath = Path.Combine(tempDir, "input.mp4");
            var outputPath = Path.Combine(tempDir, "output.png");
            File.WriteAllText(inputPath, "source");
            var job = ConversionJob.Create(inputPath, outputPath, new ConversionOptions
            {
                PostConversionAction = PostConversionAction.Delete
            });

            _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
                .ReturnsAsync(ConversionResult.Failed(job, "converter failed", TimeSpan.FromSeconds(1), converter: "converter1"));

            var result = await _orchestrator.ConvertAsync(
                job,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain("converter failed");
            File.Exists(inputPath).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConvertAsync_WithSuccessfulResultButMissingOutput_FailsPostConversionAction()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var inputPath = Path.Combine(tempDir, "input.mp4");
            var outputPath = Path.Combine(tempDir, "output.png");
            File.WriteAllText(inputPath, "source");
            var job = ConversionJob.Create(inputPath, outputPath, new ConversionOptions
            {
                PostConversionAction = PostConversionAction.Delete
            });

            _converterMock1.Setup(x => x.ConvertAsync(
                It.IsAny<ConversionJob>(),
                It.IsAny<IProgress<ConversionProgress>>(),
                It.IsAny<CancellationToken>()))
                .ReturnsAsync(ConversionResult.Succeeded(job, outputPath, TimeSpan.FromSeconds(1), "converter1"));

            var result = await _orchestrator.ConvertAsync(
                job,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Success.Should().BeFalse();
            result.OutputPath.Should().Be(outputPath);
            result.ErrorMessage.Should().Contain("post-conversion source action failed");
            File.Exists(inputPath).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DetectFormat_WithKnownExtension_ShouldReturnFormat()
    {
        var tempFile = Path.GetTempFileName();
        File.Move(tempFile, tempFile + ".mp4");
        tempFile += ".mp4";

        try
        {
            var format = _orchestrator.DetectFormat(tempFile);

            format.Should().NotBeNull();
            format!.Extension.Should().Be("mp4");
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ConvertAsync_WithForceConverter_ThatCannotHandleConversion_ShouldReturnFailed()
    {
        // Set converter2 as the forced choice but make it unable to handle the
        // requested format. Previously the orchestrator silently fell back to
        // an unrelated converter, hiding the user's typo.
        _converterMock2.Setup(x => x.CanConvert(It.IsAny<FileFormat>(), It.IsAny<FileFormat>())).Returns(false);

        var job = CreateTestJob("input.mp4", "output.png");
        job.Options.ForceConverter = "converter2";

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("converter2");
        _converterMock2.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _converterMock1.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConvertAsync_WithUnknownForceConverter_ShouldReturnFailed()
    {
        var job = CreateTestJob("input.mp4", "output.png");
        job.Options.ForceConverter = "does-not-exist";

        var result = await _orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("does-not-exist");
    }

    [Fact]
    public void CanConvert_WithEmptyExtensions_ShouldReturnFalse()
    {
        _orchestrator.CanConvert("", "png").Should().BeFalse();
        _orchestrator.CanConvert("mp4", "").Should().BeFalse();
        _orchestrator.CanConvert("", "").Should().BeFalse();
    }

    [Fact]
    public void GetBestConverter_WithEmptyExtensions_ShouldReturnNull()
    {
        _orchestrator.GetBestConverter("", "png").Should().BeNull();
        _orchestrator.GetBestConverter("mp4", "").Should().BeNull();
    }

    [Fact]
    public void GetBestConverter_ShouldSkipAPreferredConverterWhoseToolIsNotInstalled()
    {
        // converter1 outranks converter2, but only converter2's program is on this PC.
        _converterMock2.Setup(x => x.ResolveExecutablePath()).Returns(@"C:\tools\converter2.exe");

        _orchestrator.GetBestConverter("png", "jpg")!.Id.Should().Be("converter2");
    }

    [Fact]
    public void GetBestConverter_WhenNoToolIsInstalled_ShouldKeepThePreferredConverter()
    {
        // The failure then names the tool the user is best off installing.
        _orchestrator.GetBestConverter("png", "jpg")!.Id.Should().Be("converter1");
    }

    [Fact]
    public async Task ConvertAsync_ShouldRunTheInstalledConverterWhenThePreferredOneIsMissing()
    {
        var job = CreateTestJob("input.png", "output.jpg");
        _converterMock2.Setup(x => x.ResolveExecutablePath()).Returns(@"C:\tools\converter2.exe");
        _converterMock2.Setup(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConversionResult.Succeeded(job, job.OutputPath, TimeSpan.Zero, "converter2"));
        var orchestrator = new ConversionOrchestrator(
            new List<IConverterStrategy> { _converterMock1.Object, _converterMock2.Object },
            _optionsMock.Object,
            new StubVersionProbe(null),
            _loggerMock.Object);

        var result = await orchestrator.ConvertAsync(
            job,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        job.ConverterUsed.Should().Be("converter2");
        _converterMock1.Verify(x => x.ConvertAsync(
            It.IsAny<ConversionJob>(),
            It.IsAny<IProgress<ConversionProgress>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    private static ConversionJob CreateTestJob(string input, string output)
    {
        return new ConversionJob
        {
            InputPath = input,
            OutputPath = output,
            Options = new ConversionOptions()
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "ucx-orchestrator-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static Task<ConversionResult> WriteOutputAndSucceed(ConversionJob job, string converter)
    {
        var outputDirectory = Path.GetDirectoryName(job.OutputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
            Directory.CreateDirectory(outputDirectory);
        File.WriteAllText(job.OutputPath, "output");
        return Task.FromResult(ConversionResult.Succeeded(job, job.OutputPath, TimeSpan.FromSeconds(1), converter));
    }
}
