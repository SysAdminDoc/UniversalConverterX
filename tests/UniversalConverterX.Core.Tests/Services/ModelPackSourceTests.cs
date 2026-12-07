using System.Text.Json;
using FluentAssertions;
using UniversalConverterX.Core.Services;

namespace UniversalConverterX.Core.Tests.Services;

public sealed class ModelPackSourceTests
{
    // Lines printed by `alphacut --model-source` and `whisper-stt model-source`.
    private const string AlphacutEvent =
        """{"event":"model_source","model":"u2net_human_seg","license":"Apache-2.0","installed":false,"path":"C:\\models","files":[{"name":"u2net_human_seg.onnx","url":"https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2net_human_seg.onnx","size_bytes":175997641,"sha256":"01eb6a29a5c4d8edb30b56adad9bb3a2a0535338e480724a213e0acfd2d1c73c"}]}""";

    private const string DiarizationEvent =
        """{"event":"model_source","model":"pyannote-speaker-diarization-3.1","license":"MIT","terms_url":"https://huggingface.co/pyannote/speaker-diarization-3.1","installed":true,"path":"C:\\models\\dia","files":[{"name":"pyannote_model_segmentation-3.0.bin","url":"https://huggingface.co/pyannote/segmentation-3.0/resolve/e66f3d3b9eb0873085418a7b813d3b369bf160bb/pytorch_model.bin","size_bytes":5905440,"sha256":"da85c29829d4002daedd676e012936488234d9255e65e86dfab9bec6b1729298"},{"name":"pyannote_model_wespeaker-voxceleb-resnet34-LM.bin","url":"https://huggingface.co/pyannote/wespeaker-voxceleb-resnet34-LM/resolve/837717ddb9ff5507820346191109dc79c958d614/pytorch_model.bin","size_bytes":26645418,"sha256":"366edf44f4c80889a3eb7a9d7bdf02c4aede3127f7dd15e274dcdb826b143c56"}],"message":"pyannote/segmentation-3.0 is gated on Hugging Face. Sign in and accept its terms on the model page before its link will download. pyannote/wespeaker-voxceleb-resnet34-LM is public."}""";

    [Fact]
    public void Parse_ShouldReadASingleFilePack()
    {
        var source = Parse(AlphacutEvent);

        source.Should().NotBeNull();
        source!.Model.Should().Be("u2net_human_seg");
        source.License.Should().Be("Apache-2.0");
        source.Installed.Should().BeFalse();
        source.Message.Should().BeNull();
        source.TermsUrl.Should().BeNull();
        source.Files.Should().Equal(new ModelPackFile(
            "u2net_human_seg.onnx",
            "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2net_human_seg.onnx",
            175997641,
            "01eb6a29a5c4d8edb30b56adad9bb3a2a0535338e480724a213e0acfd2d1c73c"));
        source.TotalBytes.Should().Be(175997641);
    }

    [Fact]
    public void Parse_ShouldKeepEachFilesOwnNameAndTheGatedNote()
    {
        var source = Parse(DiarizationEvent);

        source.Should().NotBeNull();
        source!.Installed.Should().BeTrue();
        source.Files.Select(file => file.Name).Should().Equal(
            "pyannote_model_segmentation-3.0.bin",
            "pyannote_model_wespeaker-voxceleb-resnet34-LM.bin");
        source.Files.Should().OnlyContain(file => file.Url.EndsWith("/pytorch_model.bin", StringComparison.Ordinal));
        source.TotalBytes.Should().Be(5905440 + 26645418);
        source.Message.Should().StartWith("pyannote/segmentation-3.0 is gated on Hugging Face.");
        source.TermsUrl.Should().Be("https://huggingface.co/pyannote/speaker-diarization-3.1");
    }

    [Fact]
    public void Parse_ShouldDropFilesNothingCanFetchAndNameTheRestFromTheirLink()
    {
        var source = Parse(
            """{"event":"model_source","terms_url":"javascript:alert(1)","files":[{"name":"a.bin","url":"file:///C:/a.bin"},{"name":"b.bin"},"c.bin",{"url":"https://example.test/packs/d%20e.onnx","sha256":"ABCDEF","size_bytes":-4}]}""");

        source.Should().NotBeNull();
        source!.Files.Should().Equal(new ModelPackFile("d e.onnx", "https://example.test/packs/d%20e.onnx", null, "abcdef"));
        source.TotalBytes.Should().BeNull();
        source.TermsUrl.Should().BeNull();
        source.License.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"event":"complete","files":[{"name":"a","url":"https://example.test/a"}]}""")]
    [InlineData("""{"event":"model_source","files":[]}""")]
    [InlineData("""{"event":"model_source","files":[{"name":"a","url":"ftp://example.test/a"}]}""")]
    [InlineData("""{"event":"model_source"}""")]
    [InlineData("""["model_source"]""")]
    public void Parse_ShouldRefuseAnythingButAUsableSourceEvent(string line)
    {
        Parse(line).Should().BeNull();
    }

    private static ModelPackSource? Parse(string line)
    {
        using var document = JsonDocument.Parse(line);
        return ModelPackSource.Parse(document.RootElement.Clone());
    }
}
