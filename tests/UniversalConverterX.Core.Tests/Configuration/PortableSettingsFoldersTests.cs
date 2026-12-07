using FluentAssertions;
using UniversalConverterX.Core.Configuration;

namespace UniversalConverterX.Core.Tests.Configuration;

public sealed class PortableSettingsFoldersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ucx-folders-" + Guid.NewGuid().ToString("N"));
    private readonly string _app;
    private readonly string _cli;

    public PortableSettingsFoldersTests()
    {
        _app = Path.Combine(_root, "usb", "UniversalConverterX");
        _cli = Path.Combine(_app, "cli");
        Directory.CreateDirectory(_cli);
        Directory.CreateDirectory(Path.Combine(_app, "tools"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void DefaultToolsPath_ShouldFindTheAppToolsFolderFromTheCliFolder()
    {
        ConverterXOptions.DefaultToolsPath(_cli).Should().Be(Path.Combine(_app, "tools"));
        ConverterXOptions.DefaultToolsPath(_cli + Path.DirectorySeparatorChar)
            .Should().Be(Path.Combine(_app, "tools"));
    }

    [Fact]
    public void DefaultToolsPath_ShouldPreferAToolsFolderBesideTheProgram()
    {
        var cliTools = Path.Combine(_cli, "tools");
        Directory.CreateDirectory(cliTools);

        ConverterXOptions.DefaultToolsPath(_cli).Should().Be(cliTools);
    }

    [Fact]
    public void DefaultToolsPath_ShouldNotLookAboveAFolderThatIsNotCli()
    {
        var other = Path.Combine(_app, "bin");
        Directory.CreateDirectory(other);

        ConverterXOptions.DefaultToolsPath(other).Should().NotBe(Path.Combine(_app, "tools"));
    }

    [Fact]
    public void ResetPortableFolders_ShouldResetFoldersLeftOnTheOldDriveLetter()
    {
        var oldDrive = Path.Combine(_root, "old-drive", "UniversalConverterX");
        var options = new ConverterXOptions
        {
            ToolsBasePath = Path.Combine(oldDrive, "tools"),
            TempDirectory = Path.Combine(oldDrive, "data", "temp") + Path.DirectorySeparatorChar,
        };

        options.ResetPortableFolders(_app).Should().BeTrue();

        options.ToolsBasePath.Should().Be(ConverterXOptions.DefaultToolsPath());
        options.TempDirectory.Should().Be(Path.GetTempPath());
    }

    [Fact]
    public void ResetPortableFolders_ShouldResetFoldersOfTheCopyThisOneWasCopiedFrom()
    {
        var original = Path.Combine(_root, "original", "UniversalConverterX");
        Directory.CreateDirectory(Path.Combine(original, "tools"));
        Directory.CreateDirectory(Path.Combine(original, "data", "temp"));
        File.WriteAllText(Path.Combine(original, UcxDataPaths.PortableMarkerName), "");
        File.WriteAllText(Path.Combine(_app, UcxDataPaths.PortableMarkerName), "");
        var options = new ConverterXOptions
        {
            ToolsBasePath = Path.Combine(original, "tools"),
            TempDirectory = Path.Combine(original, "data", "temp") + Path.DirectorySeparatorChar,
        };

        options.ResetPortableFolders(_app).Should().BeTrue();

        options.ToolsBasePath.Should().Be(ConverterXOptions.DefaultToolsPath());
        options.TempDirectory.Should().Be(Path.GetTempPath());
    }

    [Fact]
    public void ResetPortableFolders_ShouldKeepItsOwnFoldersAndFoldersTheUserChose()
    {
        File.WriteAllText(Path.Combine(_app, UcxDataPaths.PortableMarkerName), "");
        var tools = Path.Combine(_app, "tools");
        var temp = Path.Combine(_root, "elsewhere-temp");
        Directory.CreateDirectory(temp);
        var options = new ConverterXOptions { ToolsBasePath = tools, TempDirectory = temp };

        options.ResetPortableFolders(_app + Path.DirectorySeparatorChar).Should().BeFalse();

        options.ToolsBasePath.Should().Be(tools);
        options.TempDirectory.Should().Be(temp);
    }
}
