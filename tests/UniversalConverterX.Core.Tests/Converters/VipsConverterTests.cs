using FluentAssertions;
using UniversalConverterX.Core.Converters;
using UniversalConverterX.Core.Interfaces;
using UniversalConverterX.Core.Models;

namespace UniversalConverterX.Core.Tests.Converters;

public class VipsConverterTests
{
    private readonly VipsConverter _converter =
        new(Path.Combine(Path.GetTempPath(), "ucx-test-tools"));

    [Fact]
    public void BuildArguments_NoResize_PassesSaveOptionsAsNamedFlags()
    {
        var job = CreateTestJob("input.png", "output.jpg");
        var options = new ConversionOptions
        {
            Quality = QualityPreset.High,
            Image = new ImageOptions { StripMetadata = true, Progressive = true }
        };

        var args = _converter.BuildArguments(job, options);

        // vips 8.18 fails "jpegsave: too many arguments" on a bare Q=85.
        args.Should().Equal("jpegsave", "input.png", "output.jpg", "--Q=85", "--interlace=true", "--strip=true");
    }

    [Fact]
    public void BuildArguments_ToJxl_PassesQualityAndEffortAsNamedFlags()
    {
        var job = CreateTestJob("input.png", "output.jxl");

        var args = _converter.BuildArguments(job, new ConversionOptions { Quality = QualityPreset.Highest });

        args.Should().Equal("jxlsave", "input.png", "output.jxl", "--Q=95", "--effort=7");
    }

    [Fact]
    public void BuildArguments_ToAvif_SavesThroughHeifWithTheAv1Codec()
    {
        var job = CreateTestJob("input.png", "output.avif");

        var args = _converter.BuildArguments(job, new ConversionOptions { Quality = QualityPreset.High });

        // There is no avifsave operation in vips.
        args.Should().Equal("heifsave", "input.png", "output.avif", "--Q=85", "--compression=av1");
    }

    [Fact]
    public void SupportedOutputFormats_OnWindows_LeaveOutTheHevcFormats()
    {
        var formats = _converter.GetSupportedOutputFormats();

        formats.Should().Contain(new[] { "avif", "jxl", "webp" });
        // The official Windows build fails "Unsupported compression" for HEVC,
        // so another tool has to take HEIC and HEIF output there.
        if (OperatingSystem.IsWindows())
            formats.Should().NotContain(new[] { "heic", "heif" });
        else
            formats.Should().Contain(new[] { "heic", "heif" });
    }

    [Fact]
    public void CanConvert_HeicInputOnWindows_IsLeftToAnotherTool()
    {
        // The Windows build has no HEVC decoder either: a real .heic fails
        // "error in tile 0 x 0". AVIF (AV1) still decodes.
        var heic = new FileFormat("heic", "image/heic", FormatCategory.Image);
        var avif = new FileFormat("avif", "image/avif", FormatCategory.Image);
        var jpg = new FileFormat("jpg", "image/jpeg", FormatCategory.Image);

        _converter.CanConvert(heic, jpg).Should().Be(!OperatingSystem.IsWindows());
        _converter.CanConvert(avif, jpg).Should().BeTrue();
    }

    [Fact]
    public void BuildArguments_WithResize_PreservesSaveOptionsInFilenameSuffix()
    {
        var job = CreateTestJob("input.png", "output.jpg");
        var options = new ConversionOptions
        {
            Quality = QualityPreset.Low, // Q=55
            Image = new ImageOptions
            {
                Width = 500,
                StripMetadata = true,
            }
        };

        var args = _converter.BuildArguments(job, options);

        args[0].Should().Be("thumbnail");
        args[1].Should().Be("input.png");
        // The critical regression: quality/strip must ride in the output suffix,
        // not be discarded when a resize dimension is set.
        args[2].Should().Be("output.jpg[Q=55,strip=true]");
        // Width alone: without an unbounded height, vips uses 500 for the
        // height too and a tall image comes out 500 high instead of 500 wide.
        args[3..].Should().Equal("500", "--height=10000000");
    }

    [Fact]
    public void BuildArguments_WithWidthAndHeight_PassesTheHeightAsANamedFlag()
    {
        var job = CreateTestJob("input.png", "output.gif");
        var options = new ConversionOptions
        {
            Image = new ImageOptions { Width = 200, Height = 100 }
        };

        var args = _converter.BuildArguments(job, options);

        args[0].Should().Be("thumbnail");
        // gif carries effort=7, so it still gets a suffix; assert it's bracketed.
        args[2].Should().Be("output.gif[effort=7]");
        // "200x100" is vipsthumbnail syntax; vips thumbnail reads 200 and drops the height.
        args[3..].Should().Equal("200", "--height=100");
    }

    [Fact]
    public void BuildArguments_WithHeightOnly_LeavesTheWidthUnbounded()
    {
        var job = CreateTestJob("input.png", "output.png");
        var options = new ConversionOptions
        {
            Image = new ImageOptions { Height = 100 }
        };

        var args = _converter.BuildArguments(job, options);

        // "x100" fails: "thumbnail: 'x100' is not an integer".
        args[3..].Should().Equal("10000000", "--height=100");
    }

    [Fact]
    public void BuildArguments_WithResizeNoAspect_AddsCropCentre()
    {
        var job = CreateTestJob("input.png", "output.png");
        var options = new ConversionOptions
        {
            Image = new ImageOptions
            {
                Width = 300,
                Height = 300,
                MaintainAspectRatio = false,
            }
        };

        var args = _converter.BuildArguments(job, options);

        args[0].Should().Be("thumbnail");
        args[^1].Should().Be("--crop=centre");
        args.Should().NotContain("crop=centre");
    }

    [Fact]
    public void BuildArguments_WithOneSideAndNoAspect_DoesNotCrop()
    {
        var job = CreateTestJob("input.png", "output.png");
        var options = new ConversionOptions
        {
            Image = new ImageOptions { Width = 300, MaintainAspectRatio = false }
        };

        var args = _converter.BuildArguments(job, options);

        args.Should().NotContain(arg => arg.Contains("crop", StringComparison.Ordinal));
    }

    private static ConversionJob CreateTestJob(string input, string output) => new()
    {
        InputPath = input,
        OutputPath = output,
        Options = new ConversionOptions()
    };
}
