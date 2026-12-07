using System.Text.Json;
using FluentAssertions;
using UniversalConverterX.Console.Commands;
using UniversalConverterX.Core.Services;
using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Core.Tests.Commands;

public sealed class ToolsCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ucx-tools-command-tests",
        Guid.NewGuid().ToString("N"));

    private static readonly ToolOfflineSource Pinned = new(
        "ffmpeg",
        "https://example.test/builds/ffmpeg-8.1+full.zip",
        "https://example.test/builds",
        "ffmpeg-8.1+full.zip",
        "0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0",
        "8.1",
        CanImport: true);

    private static readonly ToolOfflineSource InstallerOnly = new(
        "calibre",
        null,
        "https://calibre-ebook.com/download",
        null,
        null,
        null,
        CanImport: false);

    [Theory]
    [InlineData("https://ucx.test/a")]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe")]
    public void QrConsoleText_ShouldDrawEveryModuleInsideAQuietZone(string link)
    {
        var code = QrCode.EncodeText(link);
        var side = code.Size + 2 * QrCode.QuietZone;

        var lines = QrConsoleText.Render(code);

        QrConsoleText.WidthOf(code).Should().Be(side);
        lines.Should().HaveCount((side + 1) / 2);
        lines.Should().OnlyContain(line => line.Length == side);
        for (var row = 0; row < side; row++)
        {
            for (var column = 0; column < side; column++)
            {
                var glyph = lines[row / 2][column];
                var drawnDark = row % 2 == 0 ? glyph is '█' or '▀' : glyph is '█' or '▄';
                var x = column - QrCode.QuietZone;
                var y = row - QrCode.QuietZone;
                var inside = x >= 0 && y >= 0 && x < code.Size && y < code.Size;
                drawnDark.Should().Be(inside && code.IsDark(x, y), $"module {x},{y}");
            }
        }
    }

    [Fact]
    public void FormatLinksJson_ShouldCarryEveryFieldAndKeepLinksIntact()
    {
        var json = ToolsCommand.FormatLinksJson([Pinned, InstallerOnly]);

        using var document = JsonDocument.Parse(json);
        var rows = document.RootElement.EnumerateArray().ToList();
        rows.Should().HaveCount(2);

        rows[0].GetProperty("tool").GetString().Should().Be("ffmpeg");
        rows[0].GetProperty("link").GetString().Should().Be("https://example.test/builds/ffmpeg-8.1+full.zip");
        rows[0].GetProperty("downloadUrl").GetString().Should().Be("https://example.test/builds/ffmpeg-8.1+full.zip");
        rows[0].GetProperty("pageUrl").GetString().Should().Be("https://example.test/builds");
        rows[0].GetProperty("fileName").GetString().Should().Be("ffmpeg-8.1+full.zip");
        rows[0].GetProperty("sha256").GetString().Should().Be(Pinned.Sha256);
        rows[0].GetProperty("version").GetString().Should().Be("8.1");
        rows[0].GetProperty("canImport").GetBoolean().Should().BeTrue();

        rows[1].GetProperty("tool").GetString().Should().Be("calibre");
        rows[1].GetProperty("link").GetString().Should().Be("https://calibre-ebook.com/download");
        rows[1].GetProperty("downloadUrl").ValueKind.Should().Be(JsonValueKind.Null);
        rows[1].GetProperty("fileName").ValueKind.Should().Be(JsonValueKind.Null);
        rows[1].GetProperty("sha256").ValueKind.Should().Be(JsonValueKind.Null);
        rows[1].GetProperty("canImport").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void FormatLinkText_ShouldPutTheWholeLinkOnOneLine()
    {
        var pinned = ToolsCommand.FormatLinkText(Pinned).Split(Environment.NewLine);
        pinned[0].Should().Be("ffmpeg");
        pinned.Should().Contain("  File:    ffmpeg-8.1+full.zip");
        pinned.Should().Contain("  Link:    https://example.test/builds/ffmpeg-8.1+full.zip");
        pinned.Should().Contain("  Version: 8.1");
        pinned.Should().Contain("  SHA-256: " + Pinned.Sha256);

        var installer = ToolsCommand.FormatLinkText(InstallerOnly).Split(Environment.NewLine);
        installer.Should().Contain("  Page:    https://calibre-ebook.com/download");
        installer.Should().NotContain(line => line.StartsWith("  Link:", StringComparison.Ordinal));
        installer.Should().Contain(line => line.Contains("its own installer", StringComparison.Ordinal));
    }

    [Fact]
    public void ExpandImportTarget_ShouldTakeAFileOrTheFilesDirectlyInAFolder()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "nested"));
        var second = Path.Combine(_directory, "b.zip");
        var first = Path.Combine(_directory, "A.zip");
        File.WriteAllText(second, "b");
        File.WriteAllText(first, "a");
        File.WriteAllText(Path.Combine(_directory, "nested", "c.zip"), "c");

        ToolsCommand.ExpandImportTarget(first, toolNamed: true, out var fileError).Should().Equal(first);
        fileError.Should().BeEmpty();

        ToolsCommand.ExpandImportTarget(_directory, toolNamed: false, out var folderError).Should().Equal(first, second);
        folderError.Should().BeEmpty();
    }

    [Fact]
    public void ExpandImportTarget_ShouldSayWhyATargetCannotBeUsed()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "empty"));
        File.WriteAllText(Path.Combine(_directory, "tool.zip"), "x");

        ToolsCommand.ExpandImportTarget(Path.Combine(_directory, "missing.zip"), false, out var missing).Should().BeNull();
        missing.Should().Contain("not found");

        ToolsCommand.ExpandImportTarget(Path.Combine(_directory, "empty"), false, out var empty).Should().BeNull();
        empty.Should().Contain("No files");

        ToolsCommand.ExpandImportTarget(_directory, toolNamed: true, out var folderWithTool).Should().BeNull();
        folderWithTool.Should().Contain("--tool");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
