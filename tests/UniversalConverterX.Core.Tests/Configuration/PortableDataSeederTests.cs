using FluentAssertions;
using UniversalConverterX.Core.Configuration;

namespace UniversalConverterX.Core.Tests.Configuration;

public sealed class PortableDataSeederTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ucx-seed-" + Guid.NewGuid().ToString("N"));
    private readonly string _profile;
    private readonly string _app;
    private readonly UcxDataLocation _portable;

    public PortableDataSeederTests()
    {
        _profile = Path.Combine(_root, "profile", "UniversalConverterX");
        _app = Path.Combine(_root, "usb", "UniversalConverterX");
        Directory.CreateDirectory(_profile);
        Directory.CreateDirectory(_app);
        _portable = new UcxDataLocation(Path.Combine(_app, "data"), true, _app);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void WriteProfile(string relativePath, string content)
    {
        var path = Path.Combine(_profile, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string DataFile(string relativePath) => Path.Combine(_portable.Root, relativePath);

    [Fact]
    public void Seed_ShouldCopySettingsHistoryAndPresetsIntoANewPortableDataFolder()
    {
        WriteProfile("settings.json", """{"Theme":"Dark"}""");
        WriteProfile("history.db", "history");
        WriteProfile("history.db-wal", "wal");
        WriteProfile("watches.json", "[]");
        WriteProfile(Path.Combine("presets", "web.preset.xml"), "<preset/>");
        WriteProfile(Path.Combine("plugins", "sample", "manifest.json"), "{}");
        // The app makes its own temp folder before the copy runs.
        Directory.CreateDirectory(DataFile("temp"));

        var result = PortableDataSeeder.Seed(_portable, _profile);

        result.Should().NotBeNull();
        result!.Source.Should().Be(_profile);
        result.Destination.Should().Be(_portable.Root);
        result.Entries.Should().BeEquivalentTo(
            "settings.json", "history.db", "history.db-wal", "watches.json", "presets", "plugins");
        File.ReadAllText(DataFile("settings.json")).Should().Be("""{"Theme":"Dark"}""");
        File.ReadAllText(DataFile("history.db")).Should().Be("history");
        File.ReadAllText(DataFile("history.db-wal")).Should().Be("wal");
        File.ReadAllText(DataFile(Path.Combine("presets", "web.preset.xml"))).Should().Be("<preset/>");
        File.Exists(DataFile(Path.Combine("plugins", "sample", "manifest.json"))).Should().BeTrue();
        Directory.Exists(DataFile(PortableDataSeeder.StagingFolderName)).Should().BeFalse();
        File.ReadAllText(DataFile(PortableDataSeeder.DoneFileName)).Should().Contain("Copied").And.Contain(_profile);
    }

    [Fact]
    public void Seed_ShouldLeaveLogsCachesAndToolsBehind()
    {
        WriteProfile("settings.json", "{}");
        WriteProfile(Path.Combine("logs", "ucx-1.ndjson"), "log");
        WriteProfile(Path.Combine("crashes", "crash.zip"), "crash");
        WriteProfile(Path.Combine("tools", "bin", "ffmpeg.exe"), "exe");
        WriteProfile(Path.Combine("tools", "_models", "model.onnx"), "model");
        WriteProfile(Path.Combine("preview-cache", "thumb.png"), "png");
        WriteProfile("update-cache.json", "{}");

        var result = PortableDataSeeder.Seed(_portable, _profile);

        result!.Entries.Should().Equal("settings.json");
        foreach (var name in new[] { "logs", "crashes", "tools", "preview-cache", "update-cache.json" })
            Path.Exists(DataFile(name)).Should().BeFalse(name + " stays in the profile folder");
    }

    [Fact]
    public void Seed_ShouldNotChangeTheProfileFolder()
    {
        WriteProfile("settings.json", "{}");
        WriteProfile(Path.Combine("presets", "web.preset.xml"), "<preset/>");
        var before = Directory.GetFiles(_profile, "*", SearchOption.AllDirectories)
            .Select(path => (path, File.ReadAllText(path))).ToList();

        PortableDataSeeder.Seed(_portable, _profile);

        Directory.GetFiles(_profile, "*", SearchOption.AllDirectories)
            .Select(path => (path, File.ReadAllText(path))).Should().Equal(before);
    }

    [Fact]
    public void Seed_ShouldLeaveADataFolderThatIsAlreadyInUseAlone()
    {
        WriteProfile("settings.json", "profile");
        WriteProfile("history.db", "profile history");
        Directory.CreateDirectory(_portable.Root);
        File.WriteAllText(DataFile("settings.json"), "portable");

        var result = PortableDataSeeder.Seed(_portable, _profile);

        result.Should().BeNull();
        File.ReadAllText(DataFile("settings.json")).Should().Be("portable");
        File.Exists(DataFile("history.db")).Should().BeFalse();
        File.ReadAllText(DataFile(PortableDataSeeder.DoneFileName)).Should().Contain("already in use");
    }

    [Fact]
    public void Seed_ShouldNotCopyAgainAfterTheUserClearsTheirHistory()
    {
        WriteProfile("history.db", "profile history");
        PortableDataSeeder.Seed(_portable, _profile).Should().NotBeNull();
        File.Delete(DataFile("history.db"));

        PortableDataSeeder.Seed(_portable, _profile).Should().BeNull();

        File.Exists(DataFile("history.db")).Should().BeFalse();
    }

    [Fact]
    public void Seed_ShouldCopyOnlyOnce()
    {
        WriteProfile("settings.json", "first");
        PortableDataSeeder.Seed(_portable, _profile).Should().NotBeNull();
        WriteProfile("settings.json", "second");

        PortableDataSeeder.Seed(_portable, _profile).Should().BeNull();

        File.ReadAllText(DataFile("settings.json")).Should().Be("first");
    }

    [Fact]
    public void Seed_ShouldStartOverAfterACopyThatWasCutOff()
    {
        WriteProfile("settings.json", "profile");
        var leftover = DataFile(PortableDataSeeder.StagingFolderName);
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "settings.json"), "half copied");

        var result = PortableDataSeeder.Seed(_portable, _profile);

        result.Should().NotBeNull();
        File.ReadAllText(DataFile("settings.json")).Should().Be("profile");
        Directory.Exists(leftover).Should().BeFalse();
    }

    [Fact]
    public void Seed_ShouldDoNothingForAnInstalledCopy()
    {
        WriteProfile("settings.json", "{}");
        var installed = new UcxDataLocation(Path.Combine(_root, "elsewhere"), false, null);

        PortableDataSeeder.Seed(installed, _profile).Should().BeNull();

        Directory.Exists(installed.Root).Should().BeFalse();
    }

    [Fact]
    public void Seed_ShouldOnlyEverCopyOnTheFirstStart()
    {
        PortableDataSeeder.Seed(_portable, Path.Combine(_root, "missing")).Should().BeNull();
        WriteProfile("settings.json", "{}");

        PortableDataSeeder.Seed(_portable, _profile).Should().BeNull("the first start already happened");

        File.Exists(DataFile("settings.json")).Should().BeFalse();
        File.ReadAllText(DataFile(PortableDataSeeder.DoneFileName)).Should().Contain("Nothing to copy");
    }

    [Fact]
    public void Seed_ShouldCopyNothingFromAnEmptyProfileFolder()
    {
        PortableDataSeeder.Seed(_portable, _profile).Should().BeNull();

        Directory.GetFileSystemEntries(_portable.Root).Select(path => Path.GetFileName(path))
            .Should().Equal(PortableDataSeeder.DoneFileName);
    }

    [Fact]
    public void ProfileRoot_ShouldMatchTheFolderAnInstalledCopyResolvesTo()
    {
        var profile = Path.Combine(_root, "profile");

        UcxDataPaths.ProfileRoot(profile).Should().Be(UcxDataPaths.Resolve(_app, profile).Root);
    }
}
