using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Cli;
using UniversalConverterX.Console.Configuration;
using UniversalConverterX.Core.Configuration;
using UniversalConverterX.Core.Services;
using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Console.Commands;

public class ToolsCommand : AsyncCommand<ToolsCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandArgument(0, "<ACTION>")]
        [Description("Action: list, check, download, links, import, path, qnn")]
        public string Action { get; set; } = "list";

        [CommandArgument(1, "[TOOL]")]
        [Description("Tool name (for download and links), or a file or folder (for import)")]
        public string? ToolName { get; set; }

        [CommandOption("--tool <NAME>")]
        [Description("Tool a file belongs to (for import, when its name does not say)")]
        public string? ImportAs { get; set; }

        [CommandOption("--qr")]
        [Description("Draw each link as a QR code (for links)")]
        public bool Qr { get; set; }

        [CommandOption("--tools-path <PATH>")]
        [Description("Path to converter tools")]
        public string? ToolsPath { get; set; }

        [CommandOption("--python <PATH>")]
        [Description("Python executable used by the local QNN provider probe")]
        public string? PythonPath { get; set; }

        [CommandOption("--json")]
        [Description("Emit machine-readable JSON (supported by links and qnn)")]
        public bool Json { get; set; }
    }

    private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromSeconds(10);

    private static readonly Dictionary<string, ToolDefinition> KnownTools = new()
    {
        ["ffmpeg"] = new("ffmpeg", "FFmpeg", "https://ffmpeg.org/", "Video and audio processing"),
        ["imagemagick"] = new("magick", "ImageMagick", "https://imagemagick.org/", "Image processing"),
        ["pandoc"] = new("pandoc", "Pandoc", "https://pandoc.org/", "Document conversion"),
        ["calibre"] = new("ebook-convert", "Calibre", "https://calibre-ebook.com/", "Ebook conversion"),
        ["libreoffice"] = new("soffice", "LibreOffice", "https://www.libreoffice.org/", "Office document conversion"),
        ["7zip"] = new("7z", "7-Zip", "https://www.7-zip.org/", "Archive extraction"),
        ["inkscape"] = new("inkscape", "Inkscape", "https://inkscape.org/", "Vector graphics"),
        ["ghostscript"] = new("gs", "Ghostscript", "https://www.ghostscript.com/", "PDF processing"),
        ["yt-dlp"] = new("yt-dlp", "yt-dlp", "https://github.com/yt-dlp/yt-dlp", "Downloader extractor and update channel"),
        ["deno"] = new("deno", "Deno", "https://deno.com/", "JavaScript runtime for full YouTube extraction"),
    };

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var cliOptions = CliConfiguration.Get(context);
        var requestedToolsPath = settings.ToolsPath ?? cliOptions.ToolsBasePath;
        if (!CliConfiguration.TryNormalizeToolsPath(requestedToolsPath, out var normalizedToolsPath, out var pathError))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Invalid --tools-path: {Markup.Escape(pathError)}");
            return 1;
        }

        settings.ToolsPath = normalizedToolsPath;

        return settings.Action.ToLowerInvariant() switch
        {
            "list" => ListTools(settings),
            "check" => await CheckTools(settings, cancellationToken),
            "download" => await DownloadTool(settings, cancellationToken),
            "links" => ShowLinks(settings),
            "import" => await ImportTools(settings, cancellationToken),
            "path" => ShowToolsPath(settings),
            "qnn" => await ProbeQnn(settings, cancellationToken),
            _ => InvalidAction(settings.Action)
        };
    }

    private int ListTools(Settings settings)
    {
        var toolsPath = settings.ToolsPath ?? GetDefaultToolsPath();

        AnsiConsole.MarkupLine("[green]Converter Tools:[/]");
        AnsiConsole.WriteLine();

        var table = new Table();
        table.Border = TableBorder.Rounded;
        table.AddColumn("Tool");
        table.AddColumn("Executable");
        table.AddColumn("Description");
        table.AddColumn("Website");

        foreach (var (id, tool) in KnownTools)
        {
            table.AddRow(
                $"[cyan]{tool.Name}[/]",
                tool.Executable,
                tool.Description,
                $"[link={tool.Website}]{tool.Website}[/]");
        }

        AnsiConsole.Write(table);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[dim]Use 'ucx tools check' to verify which tools are available[/]");

        return 0;
    }

    private async Task<int> CheckTools(Settings settings, CancellationToken cancellationToken)
    {
        var toolsPath = settings.ToolsPath ?? GetDefaultToolsPath();

        AnsiConsole.MarkupLine("[green]Checking tool availability...[/]");
        AnsiConsole.WriteLine();

        var table = new Table();
        table.Border = TableBorder.Rounded;
        table.AddColumn("Tool");
        table.AddColumn("Status");
        table.AddColumn("Version");
        table.AddColumn("Path");

        foreach (var (id, tool) in KnownTools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (found, version, path) = await FindTool(tool.Executable, toolsPath, cancellationToken);

            var assessment = ToolVersionPolicy.Assess(id, version);
            var status = !found
                ? "[red]✗ Not Found[/]"
                : assessment.HasRequirement && !assessment.VersionKnown
                    ? "[yellow]⚠ Unverified[/]"
                    : assessment.HasRequirement && !assessment.MeetsMinimum
                        ? assessment.IsExplicitlyRejected
                            ? "[red]✗ Blocked[/]"
                            : "[yellow]⚠ Outdated[/]"
                        : "[green]✓ Found[/]";
            var versionStr = version is null ? "[dim]N/A[/]" : Markup.Escape(version);
            var pathStr = found
                ? $"[dim]{Markup.Escape(TruncatePath(path!, 40))}[/]"
                : "[dim]N/A[/]";

            table.AddRow(tool.Name, status, versionStr, pathStr);

            if (found && assessment.HasRequirement && !assessment.MeetsMinimum)
            {
                var requirement = assessment.Requirement!;
                var detected = assessment.VersionKnown
                    ? $"detected {assessment.DetectedVersion}"
                    : "version could not be determined";
                var warning = assessment.IsExplicitlyRejected
                    ? $"{tool.Name} {assessment.DetectedVersion} is an explicitly blocked build " +
                      $"for {requirement.SecurityReason}; install an approved release."
                    : $"{tool.Name} requires >= {requirement.MinimumVersion} " +
                      $"for {requirement.SecurityReason}; {detected}.";
                AnsiConsole.MarkupLine($"[yellow]Warning:[/] {Markup.Escape(warning)}");
            }
        }

        AnsiConsole.Write(table);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[dim]Tools path: {Markup.Escape(toolsPath)}[/]");

        return 0;
    }

    private async Task<int> DownloadTool(Settings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(settings.ToolName))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] Tool name is required for download");
            AnsiConsole.MarkupLine("[dim]Available tools: " + string.Join(", ", KnownTools.Keys) + "[/]");
            return 1;
        }

        var toolId = settings.ToolName.ToLowerInvariant();
        if (!KnownTools.TryGetValue(toolId, out var tool))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Unknown tool: {Markup.Escape(settings.ToolName)}");
            AnsiConsole.MarkupLine("[dim]Available tools: " + string.Join(", ", KnownTools.Keys) + "[/]");
            return 1;
        }

        var toolsPath = settings.ToolsPath ?? GetDefaultToolsPath();
        var downloader = new ToolDownloader(
            Options.Create(new ConverterXOptions
            {
                ToolsBasePath = toolsPath,
                SearchSystemTools = false,
            }),
            new HttpClient());

        if (downloader.GetToolDownloadInfo(toolId) is not null)
        {
            AnsiConsole.MarkupLine($"[green]Downloading {tool.Name} to:[/] {Markup.Escape(toolsPath)}");
            cancellationToken.ThrowIfCancellationRequested();
            var result = await downloader.DownloadToolAsync(toolId);
            if (result.Success)
            {
                var version = string.IsNullOrWhiteSpace(result.Version) ? "" : $" {result.Version}";
                AnsiConsole.MarkupLine($"[green]Installed {tool.Name}{Markup.Escape(version)}.[/]");
                AnsiConsole.MarkupLine("[dim]Existing binaries, if replaced, were retained under tools/rollback.[/]");
                return 0;
            }

            AnsiConsole.MarkupLine($"[red]Download failed:[/] {Markup.Escape(result.ErrorMessage ?? "unknown error")}");
            AnsiConsole.WriteLine();
            return 1;
        }

        AnsiConsole.MarkupLine($"Please install [cyan]{tool.Name}[/] manually from:");
        AnsiConsole.MarkupLine($"  [link={tool.Website}]{tool.Website}[/]");
        AnsiConsole.WriteLine();

        // Provide platform-specific instructions
        if (OperatingSystem.IsWindows())
        {
            AnsiConsole.MarkupLine("[green]Windows installation options:[/]");
            AnsiConsole.MarkupLine($"  • winget install {GetWingetId(toolId)}");
            AnsiConsole.MarkupLine($"  • choco install {toolId}");
            AnsiConsole.MarkupLine($"  • scoop install {toolId}");
        }
        else if (OperatingSystem.IsMacOS())
        {
            AnsiConsole.MarkupLine("[green]macOS installation:[/]");
            AnsiConsole.MarkupLine($"  brew install {GetBrewId(toolId)}");
        }
        else
        {
            AnsiConsole.MarkupLine("[green]Linux installation:[/]");
            AnsiConsole.MarkupLine($"  sudo apt install {GetAptId(toolId)}");
            AnsiConsole.MarkupLine("  or use your distribution's package manager");
        }

        return 0;
    }

    private int ShowToolsPath(Settings settings)
    {
        var toolsPath = settings.ToolsPath ?? GetDefaultToolsPath();

        AnsiConsole.MarkupLine($"[green]Tools path:[/] {Markup.Escape(toolsPath)}");

        if (Directory.Exists(toolsPath))
        {
            AnsiConsole.MarkupLine("[dim]Directory exists[/]");

            var binPath = Path.Combine(toolsPath, "bin");
            if (Directory.Exists(binPath))
            {
                var files = Directory.GetFiles(binPath);
                if (files.Length > 0)
                {
                    AnsiConsole.MarkupLine($"[dim]Found {files.Length} file(s) in bin directory[/]");
                }
            }
        }
        else
        {
            AnsiConsole.MarkupLine("[yellow]Directory does not exist[/]");
        }

        return 0;
    }

    private static int InvalidAction(string action)
    {
        AnsiConsole.MarkupLine($"[red]Unknown action:[/] {Markup.Escape(action)}");
        AnsiConsole.MarkupLine("[dim]Valid actions: list, check, download, links, import, path, qnn[/]");
        return 1;
    }

    private static ToolDownloader CreateDownloader(string toolsPath) =>
        new(
            Options.Create(new ConverterXOptions
            {
                ToolsBasePath = toolsPath,
                SearchSystemTools = false,
            }),
            new HttpClient());

    /// <summary>
    /// Prints where each tool can be fetched by hand. Nothing here uses the
    /// network, so it works on a PC that is never online.
    /// </summary>
    private static int ShowLinks(Settings settings)
    {
        var downloader = CreateDownloader(settings.ToolsPath ?? GetDefaultToolsPath());
        IReadOnlyList<ToolOfflineSource> sources;
        if (string.IsNullOrEmpty(settings.ToolName))
        {
            sources = downloader.GetOfflineSources()
                .OrderBy(source => source.ToolName, StringComparer.Ordinal)
                .ToList();
        }
        else
        {
            var source = downloader.GetOfflineSource(settings.ToolName);
            if (source is null)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Unknown tool: {Markup.Escape(settings.ToolName)}");
                var known = downloader.GetOfflineSources().Select(item => item.ToolName).Order(StringComparer.Ordinal);
                AnsiConsole.MarkupLine("[dim]Available tools: " + Markup.Escape(string.Join(", ", known)) + "[/]");
                return 1;
            }

            sources = [source];
        }

        // Written straight to standard output so a long link is never wrapped
        // or cut to the window width.
        var output = System.Console.Out;
        if (settings.Json)
        {
            output.WriteLine(FormatLinksJson(sources));
            return 0;
        }

        foreach (var source in sources)
        {
            output.WriteLine(FormatLinkText(source));
            if (settings.Qr)
                WriteQrCode(source.Link);
            output.WriteLine();
        }

        output.WriteLine("Fetch the file on a device with a connection, copy it to this PC,");
        output.WriteLine("then run: ucx tools import <file or folder>");
        return 0;
    }

    internal static string FormatLinkText(ToolOfflineSource source)
    {
        var lines = new List<string> { source.ToolName };
        if (source.FileName is not null)
            lines.Add($"  File:    {source.FileName}");
        lines.Add(source.DownloadUrl is null ? $"  Page:    {source.PageUrl}" : $"  Link:    {source.DownloadUrl}");
        if (source.Version is not null)
            lines.Add($"  Version: {source.Version}");
        if (source.Sha256 is not null)
            lines.Add($"  SHA-256: {source.Sha256}");
        if (!source.CanImport)
            lines.Add("  Comes with its own installer. Run it on this PC, there is nothing to import.");
        return string.Join(Environment.NewLine, lines);
    }

    internal static string FormatLinksJson(IReadOnlyList<ToolOfflineSource> sources)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            foreach (var source in sources)
            {
                writer.WriteStartObject();
                writer.WriteString("tool", source.ToolName);
                writer.WriteString("link", source.Link);
                writer.WriteString("downloadUrl", source.DownloadUrl);
                writer.WriteString("pageUrl", source.PageUrl);
                writer.WriteString("fileName", source.FileName);
                writer.WriteString("sha256", source.Sha256);
                writer.WriteString("version", source.Version);
                writer.WriteBoolean("canImport", source.CanImport);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteQrCode(string link)
    {
        QrCode code;
        try
        {
            code = QrCode.EncodeText(link);
        }
        catch (ArgumentException)
        {
            AnsiConsole.MarkupLine("[yellow]This link is too long for a QR code.[/]");
            return;
        }

        var width = QrConsoleText.WidthOf(code);
        if (AnsiConsole.Profile.Width < width)
        {
            AnsiConsole.MarkupLine($"[yellow]The window is too narrow for the QR code. It needs {width} columns.[/]");
            return;
        }

        // Black on white whatever the terminal theme, the way scanners expect.
        var style = new Style(Color.Black, Color.White);
        foreach (var line in QrConsoleText.Render(code))
        {
            AnsiConsole.Write(new Text(line, style));
            AnsiConsole.WriteLine();
        }
    }

    /// <summary>
    /// Files an import should look at: the file itself, or every file directly
    /// inside a folder. Null with a message when the target cannot be used.
    /// </summary>
    internal static IReadOnlyList<string>? ExpandImportTarget(string target, bool toolNamed, out string error)
    {
        error = "";
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(target);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Not a usable path: {target}";
            return null;
        }

        if (File.Exists(fullPath))
            return [fullPath];

        if (!Directory.Exists(fullPath))
        {
            error = $"File or folder not found: {fullPath}";
            return null;
        }

        if (toolNamed)
        {
            error = "--tool names one tool, so it needs one file rather than a folder.";
            return null;
        }

        var files = Directory.GetFiles(fullPath).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0)
        {
            error = $"No files in {fullPath}";
            return null;
        }

        return files;
    }

    /// <summary>
    /// Installs tools from files fetched on another device.
    /// </summary>
    private static async Task<int> ImportTools(Settings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(settings.ToolName))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] A file or folder is required: ucx tools import <FILE-OR-FOLDER>");
            AnsiConsole.MarkupLine("[dim]Run 'ucx tools links' to see where each tool comes from.[/]");
            return 1;
        }

        var importAs = string.IsNullOrWhiteSpace(settings.ImportAs) ? null : settings.ImportAs.ToLowerInvariant();
        var files = ExpandImportTarget(settings.ToolName, importAs is not null, out var targetError);
        if (files is null)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(targetError)}");
            return 1;
        }

        var toolsPath = settings.ToolsPath ?? GetDefaultToolsPath();
        var downloader = CreateDownloader(toolsPath);
        var installed = 0;
        var failed = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(file);
            var toolId = importAs ?? downloader.IdentifyToolFile(file);
            if (toolId is null)
            {
                AnsiConsole.MarkupLine($"[dim]Skipped {Markup.Escape(fileName)}: not a tool file ucx recognizes. Name its tool with --tool to import it anyway.[/]");
                continue;
            }

            var result = await downloader.ImportToolAsync(toolId, file, cancellationToken);
            if (!result.Success)
            {
                failed++;
                AnsiConsole.MarkupLine($"[red]Import failed:[/] {Markup.Escape(fileName)}: {Markup.Escape(result.ErrorMessage ?? "unknown error")}");
                continue;
            }

            installed++;
            AnsiConsole.MarkupLine($"[green]Installed {Markup.Escape(result.ToolName ?? toolId)}[/] from {Markup.Escape(fileName)}");
            AnsiConsole.MarkupLine(result.ChecksumVerified
                ? "[dim]  The file matches the checksum ucx expects.[/]"
                : $"[dim]  ucx has no checksum for this tool. The file's SHA-256 is {Markup.Escape(result.Sha256 ?? "unknown")}.[/]");
        }

        AnsiConsole.WriteLine();
        if (installed == 0 && failed == 0)
            AnsiConsole.MarkupLine("[yellow]Nothing was imported.[/]");
        AnsiConsole.MarkupLine($"[dim]Tools path: {Markup.Escape(toolsPath)}[/]");
        return installed > 0 && failed == 0 ? 0 : 1;
    }

    private static async Task<int> ProbeQnn(Settings settings, CancellationToken cancellationToken)
    {
        var report = await QnnCapabilityProbe.ProbeAsync(settings.PythonPath, cancellationToken);
        if (settings.Json)
        {
            var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
            jsonOptions.Converters.Add(new JsonStringEnumConverter());
            AnsiConsole.WriteLine(JsonSerializer.Serialize(report, jsonOptions));
        }
        else
        {
            var color = report.Ready ? "green" : "yellow";
            AnsiConsole.MarkupLine($"[{color}]QNN status: {report.Status}[/]");
            AnsiConsole.MarkupLine($"[dim]Process/OS: {report.ProcessArchitecture}/{report.OperatingSystemArchitecture}[/]");
            AnsiConsole.MarkupLine($"[dim]Python: {Markup.Escape(report.PythonArchitecture ?? "unavailable")}[/]");
            AnsiConsole.MarkupLine($"[dim]ONNX Runtime: {Markup.Escape(report.OnnxRuntimeVersion ?? "unavailable")}[/]");
            AnsiConsole.MarkupLine($"[dim]Providers: {Markup.Escape(report.Providers.Count == 0 ? "none" : string.Join(", ", report.Providers))}[/]");
            AnsiConsole.WriteLine(report.Detail);
        }
        return report.Ready ? 0 : 2;
    }

    private static async Task<(bool Found, string? Version, string? Path)> FindTool(
        string executable,
        string toolsPath,
        CancellationToken cancellationToken)
    {
        var exeName = OperatingSystem.IsWindows() ? $"{executable}.exe" : executable;

        // Check tools directory first
        var toolPath = Path.Combine(toolsPath, "bin", exeName);
        if (File.Exists(toolPath))
        {
            var version = await GetToolVersion(toolPath, executable, cancellationToken);
            return (true, version, toolPath);
        }

        // Check PATH
        var pathDirs = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? [];
        foreach (var dir in pathDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(dir, exeName);
            if (File.Exists(fullPath))
            {
                var version = await GetToolVersion(fullPath, executable, cancellationToken);
                return (true, version, fullPath);
            }
        }

        // Check common installation paths
        var commonPaths = GetCommonPaths(executable);
        foreach (var path in commonPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                var version = await GetToolVersion(path, executable, cancellationToken);
                return (true, version, path);
            }
        }

        return (false, null, null);
    }

    private static async Task<string?> GetToolVersion(string path, string toolName, CancellationToken cancellationToken)
    {
        try
        {
            var versionArg = toolName switch
            {
                "ffmpeg" => "-version",
                "magick" => "--version",
                "pandoc" => "--version",
                "ebook-convert" => "--version",
                "soffice" => "--version",
                "7z" => "i",
                "inkscape" => "--version",
                "gs" => "--version",
                _ => "--version"
            };

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ConsoleLauncher.ForVersionProbe(path),
                    Arguments = versionArg,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            // A tool that never answers must not stall the whole check.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(VersionProbeTimeout);
            process.Start();
            string output;
            try
            {
                var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                output = await outputTask;
                await errorTask;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }

            // Extract version from first line
            var firstLine = output
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0);
            if (!string.IsNullOrEmpty(firstLine))
            {
                // Try to extract just the version number
                var parts = firstLine.Split(' ');
                foreach (var part in parts)
                {
                    if (part.Any(char.IsDigit) && part.Contains('.'))
                    {
                        return part.Trim(',', ')', '(');
                    }
                }
                return firstLine.Length > 30 ? firstLine[..30] + "..." : firstLine;
            }
        }
        catch
        {
            // Ignore errors
        }

        return null;
    }

    private static string[] GetCommonPaths(string executable)
    {
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            return executable switch
            {
                "ffmpeg" => [$@"{programFiles}\FFmpeg\bin\ffmpeg.exe", $@"{programFilesX86}\FFmpeg\bin\ffmpeg.exe"],
                "magick" => [$@"{programFiles}\ImageMagick-7.1.1-Q16-HDRI\magick.exe"],
                "soffice" => [$@"{programFiles}\LibreOffice\program\soffice.exe"],
                "ebook-convert" => [$@"{programFiles}\Calibre2\ebook-convert.exe"],
                "7z" => [
                    $@"{programFiles}\7-Zip\7z.exe",
                    $@"{programFilesX86}\7-Zip\7z.exe",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "7-Zip", "7z.exe")
                ],
                "inkscape" => [$@"{programFiles}\Inkscape\bin\inkscape.exe"],
                "gs" => [$@"{programFiles}\gs\gs10.02.1\bin\gswin64c.exe"],
                _ => []
            };
        }
        else if (OperatingSystem.IsMacOS())
        {
            return executable switch
            {
                "soffice" => ["/Applications/LibreOffice.app/Contents/MacOS/soffice"],
                "ebook-convert" => ["/Applications/calibre.app/Contents/MacOS/ebook-convert"],
                "inkscape" => ["/Applications/Inkscape.app/Contents/MacOS/inkscape"],
                _ => [$"/usr/local/bin/{executable}", $"/opt/homebrew/bin/{executable}"]
            };
        }

        return [$"/usr/bin/{executable}", $"/usr/local/bin/{executable}"];
    }

    private static string GetWingetId(string toolId) => toolId switch
    {
        "ffmpeg" => "Gyan.FFmpeg",
        "imagemagick" => "ImageMagick.ImageMagick",
        "pandoc" => "JohnMacFarlane.Pandoc",
        "calibre" => "calibre.calibre",
        "libreoffice" => "TheDocumentFoundation.LibreOffice",
        "7zip" => "7zip.7zip",
        "inkscape" => "Inkscape.Inkscape",
        "ghostscript" => "ArtifexSoftware.GhostScript",
        "yt-dlp" => "yt-dlp.yt-dlp",
        "deno" => "DenoLand.Deno",
        _ => toolId
    };

    private static string GetBrewId(string toolId) => toolId switch
    {
        "imagemagick" => "imagemagick",
        "libreoffice" => "libreoffice",
        "7zip" => "sevenzip",
        _ => toolId
    };

    private static string GetAptId(string toolId) => toolId switch
    {
        "imagemagick" => "imagemagick",
        "libreoffice" => "libreoffice",
        "7zip" => "p7zip-full",
        "ghostscript" => "ghostscript",
        _ => toolId
    };

    private static string TruncatePath(string path, int maxLength)
    {
        if (path.Length <= maxLength) return path;
        return "..." + path[^(maxLength - 3)..];
    }

    private static string GetDefaultToolsPath()
    {
        var locations = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "tools"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UniversalConverterX", "tools"),
        };

        foreach (var loc in locations)
        {
            if (Directory.Exists(loc))
                return loc;
        }

        return locations[0];
    }

    private record ToolDefinition(string Executable, string Name, string Website, string Description);
}
