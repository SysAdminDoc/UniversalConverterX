using FluentAssertions;
using UniversalConverterX.Core.Configuration;

namespace UniversalConverterX.Core.Tests.Configuration;

public sealed class UcxDataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ucx-appdata-" + Guid.NewGuid().ToString("N"));
    private readonly string _profile;
    private readonly string _app;
    private readonly string _cli;

    public UcxDataPathsTests()
    {
        _profile = Path.Combine(_root, "profile");
        _app = Path.Combine(_root, "usb", "UniversalConverterX");
        _cli = Path.Combine(_app, "cli");
        Directory.CreateDirectory(_profile);
        Directory.CreateDirectory(_cli);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Resolve_ShouldUseTheProfileFolderWithoutAMarker()
    {
        var location = UcxDataPaths.Resolve(_app, _profile);

        location.IsPortable.Should().BeFalse();
        location.PortableHome.Should().BeNull();
        location.Root.Should().Be(Path.Combine(_profile, "UniversalConverterX"));
    }

    [Fact]
    public void Resolve_ShouldKeepDataNextToTheAppWhenTheMarkerIsThere()
    {
        File.WriteAllText(Path.Combine(_app, "UniversalConverterX.portable"), "");

        var location = UcxDataPaths.Resolve(_app, _profile);

        location.IsPortable.Should().BeTrue();
        location.PortableHome.Should().Be(_app);
        location.Root.Should().Be(Path.Combine(_app, "data"));
    }

    [Fact]
    public void Resolve_ShouldGiveTheCliInItsSubfolderTheSameDataFolderAsTheApp()
    {
        File.WriteAllText(Path.Combine(_app, "UniversalConverterX.portable"), "");

        UcxDataPaths.Resolve(_cli + Path.DirectorySeparatorChar, _profile).Root
            .Should().Be(UcxDataPaths.Resolve(_app, _profile).Root);
    }

    [Fact]
    public void Resolve_ShouldIgnoreAMarkerMoreThanOneFolderUp()
    {
        // A stray marker in a drive's root folder must not turn every copy below it portable.
        File.WriteAllText(Path.Combine(_root, "UniversalConverterX.portable"), "");

        UcxDataPaths.Resolve(_cli, _profile).IsPortable.Should().BeFalse();
    }

    [Fact]
    public void Resolve_ShouldNotTakeAFolderNamedLikeTheMarker()
    {
        Directory.CreateDirectory(Path.Combine(_app, "UniversalConverterX.portable"));

        UcxDataPaths.Resolve(_app, _profile).IsPortable.Should().BeFalse();
    }

    [Fact]
    public void Resolve_ShouldFallBackToTempWhenTheProfileFolderIsUnknown()
    {
        UcxDataPaths.Resolve(_app, "").Root
            .Should().Be(Path.Combine(Path.GetTempPath(), "UniversalConverterX"));
    }

    [Fact]
    public void EnvironmentFor_ShouldOnlyNameTheDataFolderForAnInstalledCopy()
    {
        var location = UcxDataPaths.Resolve(_app, _profile);

        UcxDataPaths.EnvironmentFor(location).Should().Equal(new Dictionary<string, string>
        {
            ["UCX_DATA_DIR"] = Path.Combine(_profile, "UniversalConverterX"),
        });
    }

    [Fact]
    public void EnvironmentFor_ShouldKeepTempAndDownloadCachesInsideAPortableCopy()
    {
        File.WriteAllText(Path.Combine(_app, "UniversalConverterX.portable"), "");
        var data = Path.Combine(_app, "data");

        var variables = UcxDataPaths.EnvironmentFor(UcxDataPaths.Resolve(_app, _profile));

        variables.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["UCX_DATA_DIR"] = data,
            ["TEMP"] = Path.Combine(data, "temp"),
            ["TMP"] = Path.Combine(data, "temp"),
            ["HF_HOME"] = Path.Combine(data, "cache", "huggingface"),
            ["TORCH_HOME"] = Path.Combine(data, "cache", "torch"),
            ["XDG_CACHE_HOME"] = Path.Combine(data, "cache"),
            ["DENO_DIR"] = Path.Combine(data, "cache", "deno"),
            ["CALIBRE_CONFIG_DIRECTORY"] = Path.Combine(data, "cache", "calibre", "config"),
            ["CALIBRE_CACHE_DIRECTORY"] = Path.Combine(data, "cache", "calibre", "cache"),
            ["INKSCAPE_PROFILE_DIR"] = Path.Combine(data, "cache", "inkscape"),
            ["MPLCONFIGDIR"] = Path.Combine(data, "cache", "matplotlib"),
            ["YOLO_CONFIG_DIR"] = Path.Combine(data, "cache", "ultralytics"),
            ["CUDA_CACHE_PATH"] = Path.Combine(data, "cache", "nvidia"),
        });
        variables.Values.Should().OnlyContain(value => value.StartsWith(_app + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    [Fact]
    public void SetPortable_ShouldWriteAndRemoveTheMarkerThatResolveLooksFor()
    {
        UcxDataPaths.SetPortable(_app, true);
        UcxDataPaths.Resolve(_cli, _profile).IsPortable.Should().BeTrue();

        UcxDataPaths.SetPortable(_app, false);
        UcxDataPaths.Resolve(_cli, _profile).IsPortable.Should().BeFalse();
        File.Exists(Path.Combine(_app, "UniversalConverterX.portable")).Should().BeFalse();

        // Turning it off twice is harmless.
        UcxDataPaths.SetPortable(_app, false);
    }

    [Fact]
    public void ParentWithin_ShouldStopAWalkAtThePortableFolder()
    {
        var installed = new List<string>();
        for (var dir = new DirectoryInfo(_cli); dir is not null; dir = UcxDataPaths.ParentWithin(dir, null))
            installed.Add(dir.FullName);
        var portable = new List<string>();
        for (var dir = new DirectoryInfo(_cli); dir is not null; dir = UcxDataPaths.ParentWithin(dir, _app + Path.DirectorySeparatorChar))
            portable.Add(dir.FullName);

        installed.Should().Contain(Path.Combine(_root, "usb"));
        portable.Should().Equal(_cli, _app);
    }
}
