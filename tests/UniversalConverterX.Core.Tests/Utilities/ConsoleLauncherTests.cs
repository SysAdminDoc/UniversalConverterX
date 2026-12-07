using FluentAssertions;
using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Core.Tests.Utilities;

public sealed class ConsoleLauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ucx-console-" + Guid.NewGuid().ToString("N"));

    public ConsoleLauncherTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void ForVersionProbe_ShouldUseTheConsoleLauncherBesideAGuiExe()
    {
        var gui = Path.Combine(_root, "soffice.exe");
        var console = Path.Combine(_root, "soffice.com");
        File.WriteAllText(gui, "fixture");
        File.WriteAllText(console, "fixture");

        ConsoleLauncher.ForVersionProbe(gui).Should().Be(console);
    }

    [Fact]
    public void ForVersionProbe_ShouldKeepAnExeWithNoConsoleLauncher()
    {
        var ffmpeg = Path.Combine(_root, "ffmpeg.exe");
        File.WriteAllText(ffmpeg, "fixture");

        ConsoleLauncher.ForVersionProbe(ffmpeg).Should().Be(ffmpeg);
    }

    [Theory]
    [InlineData("")]
    [InlineData("soffice")]
    public void ForVersionProbe_ShouldLeaveOtherNamesAlone(string name)
    {
        ConsoleLauncher.ForVersionProbe(name).Should().Be(name);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
