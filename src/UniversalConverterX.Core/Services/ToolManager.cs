using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalConverterX.Core.Configuration;
using UniversalConverterX.Core.Interfaces;
using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Core.Services;

/// <summary>
/// Manages CLI tool binaries and their availability
/// </summary>
public class ToolManager : IToolManager
{
    private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromSeconds(10);
    private readonly ILogger<ToolManager>? _logger;
    private readonly ConverterXOptions _options;
    private readonly IToolDownloader? _downloader;
    private readonly Dictionary<string, ToolDefinition> _toolDefinitions;
    // ConcurrentDictionary does not accept null values, so keep the nullable
    // result inside a non-null cache entry rather than using a sentinel string.
    private readonly ConcurrentDictionary<string, VersionCacheEntry> _versionCache = new(StringComparer.OrdinalIgnoreCase);

    public ToolManager(IOptions<ConverterXOptions> options, ILogger<ToolManager>? logger = null)
    {
        _options = options.Value;
        _logger = logger;
        _toolDefinitions = InitializeToolDefinitions();
    }

    public ToolManager(IOptions<ConverterXOptions> options, IToolDownloader downloader)
        : this(options, logger: null)
    {
        _downloader = downloader;
    }

    public string ToolsBasePath => _options.ToolsBasePath;

    public string GetToolPath(string toolName)
    {
        var id = toolName.ToLowerInvariant();
        if (!_toolDefinitions.TryGetValue(id, out var def))
        {
            throw new ArgumentException($"Unknown tool: {toolName}", nameof(toolName));
        }

        var exeName = OperatingSystem.IsWindows() ? $"{def.Executable}.exe" : def.Executable;

        // Check tools directory first. A tool that needs its libraries beside
        // it installs into a folder of its own; a copy someone put in the
        // shared bin folder still counts, as the converters run it from there.
        var binPath = Path.Combine(ToolsBasePath, "bin", exeName);
        var toolPath = def.OwnFolder ? Path.Combine(ToolsBasePath, id, exeName) : binPath;
        if (File.Exists(toolPath))
            return toolPath;
        if (def.OwnFolder && File.Exists(binPath))
            return binPath;

        if (_options.SearchSystemTools)
        {
            // Check PATH
            var pathDirs = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? [];
            foreach (var dir in pathDirs)
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;

                var fullPath = Path.Combine(dir, exeName);
                if (File.Exists(fullPath))
                    return fullPath;
            }

            // Check common installation paths
            var commonPaths = GetCommonPaths(def.Executable);
            foreach (var path in commonPaths)
            {
                if (File.Exists(path))
                    return path;
            }
        }

        // Return expected path even if not found
        return toolPath;
    }

    public bool IsToolAvailable(string toolName)
    {
        var path = GetToolPath(toolName);
        return File.Exists(path);
    }

    public async Task<string?> GetToolVersionAsync(string toolName, CancellationToken cancellationToken = default)
    {
        var path = GetToolPath(toolName);
        var stamp = GetFileStamp(path);
        if (_versionCache.TryGetValue(toolName, out var cachedVersion) && cachedVersion.Stamp == stamp)
            return cachedVersion.Version;

        if (stamp is null)
        {
            _versionCache[toolName] = new VersionCacheEntry(null, null);
            return null;
        }

        var def = _toolDefinitions[toolName.ToLowerInvariant()];

        Process? process = null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(VersionProbeTimeout);
            var probeToken = timeoutCts.Token;

            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ConsoleLauncher.ForVersionProbe(path),
                    Arguments = def.VersionArg,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync(probeToken);
            var errorTask = process.StandardError.ReadToEndAsync(probeToken);

            await process.WaitForExitAsync(probeToken);
            var output = await outputTask;
            var error = await errorTask;

            var allOutput = output + error;
            var version = ExtractVersion(allOutput);
            _versionCache[toolName] = new VersionCacheEntry(version, stamp);

            return version;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { if (process is not null && !process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            _logger?.LogWarning("Timed out while getting version for {Tool}", toolName);
            _versionCache[toolName] = new VersionCacheEntry(null, stamp);
            return null;
        }
        catch (Exception ex)
        {
            try { if (process is not null && !process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            _logger?.LogWarning(ex, "Failed to get version for {Tool}", toolName);
            _versionCache[toolName] = new VersionCacheEntry(null, stamp);
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    public async Task<ToolDownloadResult> DownloadToolAsync(
        string toolName,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_downloader is not null)
        {
            var result = await _downloader.DownloadToolAsync(toolName, progress, cancellationToken)
                .ConfigureAwait(false);
            if (result.Success)
                _versionCache.TryRemove(toolName, out _);
            return result;
        }

        _logger?.LogWarning("Tool downloader is not configured. Please install {Tool} manually.", toolName);

        return new ToolDownloadResult(
            Success: false,
            ToolName: toolName,
            Version: null,
            ErrorMessage: "Tool downloader is not configured. Please install manually.");
    }

    public IReadOnlyCollection<ToolInfo> GetAvailableTools()
    {
        var tools = new List<ToolInfo>();

        foreach (var (id, def) in _toolDefinitions)
        {
            var path = GetToolPath(id);
            var isInstalled = File.Exists(path);
            long? size = null;

            if (isInstalled)
            {
                try
                {
                    size = new FileInfo(path).Length;
                }
                catch { }
            }

            var version = _versionCache.TryGetValue(id, out var cachedVersion)
                && cachedVersion.Stamp == GetFileStamp(path)
                ? cachedVersion.Version
                : null;

            tools.Add(new ToolInfo(
                Id: id,
                Name: def.Name,
                Version: version,
                ExecutableName: def.Executable,
                IsInstalled: isInstalled,
                SizeBytes: size,
                Description: def.Description,
                Website: def.Website));
        }

        return tools;
    }

    public async Task<bool> VerifyToolIntegrityAsync(string toolName, CancellationToken cancellationToken = default)
    {
        if (!IsToolAvailable(toolName))
            return false;

        // Basic verification - try to run version command
        var version = await GetToolVersionAsync(toolName, cancellationToken);
        return version != null;
    }

    /// <summary>
    /// The one list of converter tools. Settings and the ucx CLI both read it,
    /// so a tool added here shows up in both.
    /// </summary>
    private static Dictionary<string, ToolDefinition> InitializeToolDefinitions()
    {
        return new Dictionary<string, ToolDefinition>
        {
            ["ffmpeg"] = new("ffmpeg", "FFmpeg", "-version", "Video and audio processing", "https://ffmpeg.org/"),
            ["imagemagick"] = new("magick", "ImageMagick", "--version", "Image processing and conversion", "https://imagemagick.org/"),
            ["vips"] = new("vips", "libvips", "--version", "Fast image processing library", "https://www.libvips.org/", OwnFolder: true),
            ["libjxl"] = new("cjxl", "libjxl", "--version", "JPEG XL encoder/decoder", "https://github.com/libjxl/libjxl"),
            ["libheif"] = new("heif-convert", "libheif", "--version", "HEIC/HEIF image converter", "https://github.com/strukturag/libheif"),
            ["resvg"] = new("resvg", "resvg", "--version", "High-quality SVG renderer", "https://github.com/linebender/resvg"),
            ["potrace"] = new("potrace", "Potrace", "--version", "Bitmap to vector conversion", "https://potrace.sourceforge.net/"),
            ["pandoc"] = new("pandoc", "Pandoc", "--version", "Universal document converter", "https://pandoc.org/"),
            ["calibre"] = new("ebook-convert", "Calibre", "--version", "E-book conversion", "https://calibre-ebook.com/"),
            ["libreoffice"] = new("soffice", "LibreOffice", "--version", "Office document conversion", "https://www.libreoffice.org/"),
            ["7zip"] = new("7z", "7-Zip", "i", "Archive extraction", "https://www.7-zip.org/"),
            ["inkscape"] = new("inkscape", "Inkscape", "--version", "Vector graphics editor", "https://inkscape.org/"),
            ["ghostscript"] = new(OperatingSystem.IsWindows() ? "gswin64c" : "gs", "Ghostscript", "--version", "PDF and PostScript processing", "https://www.ghostscript.com/"),
            ["yt-dlp"] = new("yt-dlp", "yt-dlp", "--version", "Downloader extractor and update channel", "https://github.com/yt-dlp/yt-dlp"),
            ["deno"] = new("deno", "Deno", "--version", "JavaScript runtime for full YouTube extraction", "https://deno.com/"),
            ["rife-ncnn-vulkan"] = new("rife-ncnn-vulkan", "RIFE ncnn-vulkan", "-h", "Pinned Vulkan frame-interpolation runtime", "https://github.com/nihui/rife-ncnn-vulkan"),
        };
    }

    private static string[] GetCommonPaths(string executable)
    {
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            return executable switch
            {
                "ffmpeg" => [
                    $@"{programFiles}\FFmpeg\bin\ffmpeg.exe",
                    $@"{programFilesX86}\FFmpeg\bin\ffmpeg.exe"
                ],
                "magick" => [
                    $@"{programFiles}\ImageMagick-7.1.1-Q16-HDRI\magick.exe"
                ],
                "soffice" => [
                    $@"{programFiles}\LibreOffice\program\soffice.exe"
                ],
                "ebook-convert" => [
                    $@"{programFiles}\Calibre2\ebook-convert.exe"
                ],
                "7z" => [
                    $@"{programFiles}\7-Zip\7z.exe",
                    $@"{programFilesX86}\7-Zip\7z.exe",
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs", "7-Zip", "7z.exe")
                ],
                "inkscape" => [
                    $@"{programFiles}\Inkscape\bin\inkscape.exe"
                ],
                "gswin64c" => [
                    $@"{programFiles}\gs\gs10.02.1\bin\gswin64c.exe"
                ],
                "vips" => [
                    $@"{programFiles}\vips\bin\vips.exe"
                ],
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

    internal static string? ExtractVersion(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var firstLine = output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0);

        if (string.IsNullOrEmpty(firstLine))
            return null;

        var version = ToolVersionText.ExtractFirstDottedToken(firstLine);
        if (version is not null)
            return version;

        return firstLine.Length > 50 ? firstLine[..50] + "..." : firstLine;
    }

    /// <summary>
    /// Identifies the file a version was read from. A tool that is installed,
    /// replaced or removed while the app runs gets a different stamp, so its
    /// cached version is not reused.
    /// </summary>
    private static string? GetFileStamp(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{file.FullName}|{file.LastWriteTimeUtc.Ticks}|{file.Length}" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed record VersionCacheEntry(string? Version, string? Stamp);

    private record ToolDefinition(
        string Executable,
        string Name,
        string VersionArg,
        string Description,
        string Website,
        bool OwnFolder = false);
}
