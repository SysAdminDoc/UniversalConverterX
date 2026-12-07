using FluentAssertions;
using UniversalConverterX.Console.Commands;

namespace UniversalConverterX.Core.Tests.Commands;

public sealed class ConvertCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ucx-convert-command-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExpandFiles_ReportsMissingLiteralInputsWithoutDroppingExistingFiles()
    {
        Directory.CreateDirectory(_directory);
        var existing = Path.Combine(_directory, "existing.mp4");
        var missing = Path.Combine(_directory, "missing.mp4");
        File.WriteAllText(existing, "fixture");

        var files = ConvertCommand.ExpandFiles([existing, missing], out var missingFiles);

        files.Should().ContainSingle().Which.Should().Be(Path.GetFullPath(existing));
        missingFiles.Should().ContainSingle().Which.Should().Be(missing);
    }

    [Fact]
    public void ExpandFiles_DoesNotTreatAnUnmatchedGlobAsAnExplicitMissingFile()
    {
        Directory.CreateDirectory(_directory);
        var pattern = Path.Combine(_directory, "*.mp4");

        var files = ConvertCommand.ExpandFiles([pattern], out var missingFiles);

        files.Should().BeEmpty();
        missingFiles.Should().BeEmpty();
    }

    [Theory]
    // 237,763-byte PNG to a 29,390-byte JPG: 87.6% smaller, so the change is negative.
    [InlineData(237_763L, 29_390L, "[green]-87.6%[/]")]
    [InlineData(1_000L, 1_250L, "[yellow]+25.0%[/]")]
    [InlineData(1_000L, 1_000L, "[yellow]0.0%[/]")]
    public void FormatSizeChange_ShowsASmallerOutputAsANegativeChange(long inputSize, long outputSize, string expected)
    {
        var result = new UniversalConverterX.Core.Models.ConversionResult
        {
            Success = true,
            Job = new UniversalConverterX.Core.Models.ConversionJob
            {
                InputPath = "sample.png",
                OutputPath = "sample.jpg",
                InputFileSize = inputSize,
            },
            OutputSize = outputSize,
        };
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

            ConvertCommand.FormatSizeChange(result).Should().Be(expected);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void FormatSizeChange_WithoutAnOutputSize_ShouldLeaveTheRowOut()
    {
        var result = new UniversalConverterX.Core.Models.ConversionResult
        {
            Success = true,
            Job = new UniversalConverterX.Core.Models.ConversionJob
            {
                InputPath = "sample.png",
                OutputPath = "sample.jpg",
                InputFileSize = 1_000,
            },
        };

        ConvertCommand.FormatSizeChange(result).Should().BeNull();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Best effort; the test uses an isolated directory.
        }
    }
}
