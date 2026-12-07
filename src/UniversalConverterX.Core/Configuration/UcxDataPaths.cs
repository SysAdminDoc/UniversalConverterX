namespace UniversalConverterX.Core.Configuration;

/// <summary>
/// Where the app keeps its own files: settings, history, logs, presets,
/// downloaded tools and models. An installed copy uses
/// <c>%LocalAppData%\UniversalConverterX</c>. A portable copy, marked by a
/// <see cref="PortableMarkerName"/> file next to the app, keeps all of it in a
/// <c>data</c> folder beside that file, and points temp files and the AI
/// engines' download caches there too.
/// </summary>
public static class UcxDataPaths
{
    public const string AppFolderName = "UniversalConverterX";
    public const string PortableMarkerName = "UniversalConverterX.portable";
    public const string PortableDataFolderName = "data";

    /// <summary>Environment variable that hands the data folder to sidecars.</summary>
    public const string DataDirectoryVariable = "UCX_DATA_DIR";

    private static readonly Lazy<UcxDataLocation> CurrentLocation = new(() => Resolve(
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    public static UcxDataLocation Current => CurrentLocation.Value;

    /// <summary>The data folder for this process.</summary>
    public static string Root => Current.Root;

    public static bool IsPortable => Current.IsPortable;

    /// <summary>A path under <see cref="Root"/>.</summary>
    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>
    /// Finds the data folder for an app running from <paramref name="baseDirectory"/>.
    /// The marker is looked for there and one folder up, so the CLI in the
    /// portable package's <c>cli</c> folder shares the app's data.
    /// </summary>
    public static UcxDataLocation Resolve(string baseDirectory, string? localAppData)
    {
        var home = FindPortableHome(baseDirectory);
        if (home is not null)
            return new UcxDataLocation(Path.Combine(home, PortableDataFolderName), true, home);

        return new UcxDataLocation(ProfileRoot(localAppData), false, null);
    }

    /// <summary>The data folder an installed copy uses.</summary>
    public static string ProfileRoot(string? localAppData) => Path.Combine(
        string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData,
        AppFolderName);

    /// <summary>The data folder an installed copy uses on this PC.</summary>
    public static string CurrentProfileRoot() =>
        ProfileRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The folder holding the portable marker, or null for an installed copy.</summary>
    public static string? FindPortableHome(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return null;

        var dir = new DirectoryInfo(Path.GetFullPath(baseDirectory));
        for (var level = 0; dir is not null && level < 2; level++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, PortableMarkerName)))
                return Path.TrimEndingDirectorySeparator(dir.FullName);
        }

        return null;
    }

    /// <summary>
    /// The next folder up for searches that walk toward the drive root looking
    /// for tools, presets or manifests. A portable copy stops at its own folder,
    /// so it never runs a tool that happens to sit higher up on the drive.
    /// </summary>
    public static DirectoryInfo? ParentWithin(DirectoryInfo directory) =>
        ParentWithin(directory, Current.PortableHome);

    public static DirectoryInfo? ParentWithin(DirectoryInfo directory, string? portableHome) =>
        portableHome is not null && string.Equals(
            Path.TrimEndingDirectorySeparator(directory.FullName),
            Path.TrimEndingDirectorySeparator(portableHome),
            StringComparison.OrdinalIgnoreCase)
            ? null
            : directory.Parent;

    /// <summary>
    /// Variables this process sets for itself and every tool it starts. A
    /// portable copy also sends temp files, the Hugging Face, PyTorch and
    /// generic cache folders, and the profile folders of the tools it runs
    /// into its data folder, so nothing it starts fills the user profile.
    /// </summary>
    public static IReadOnlyDictionary<string, string> EnvironmentFor(UcxDataLocation location)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [DataDirectoryVariable] = location.Root,
        };
        if (!location.IsPortable)
            return variables;

        var temp = Path.Combine(location.Root, "temp");
        var cache = Path.Combine(location.Root, "cache");
        variables["TEMP"] = temp;
        variables["TMP"] = temp;
        variables["HF_HOME"] = Path.Combine(cache, "huggingface");
        variables["TORCH_HOME"] = Path.Combine(cache, "torch");
        variables["XDG_CACHE_HOME"] = cache;

        // Tools that otherwise keep a profile or cache under %APPDATA%,
        // %LOCALAPPDATA% or the home folder: Deno (run by yt-dlp), Calibre,
        // Inkscape, matplotlib and Ultralytics in the sidecars, and the CUDA
        // JIT cache. Each name is the tool's documented override.
        variables["DENO_DIR"] = Path.Combine(cache, "deno");
        variables["CALIBRE_CONFIG_DIRECTORY"] = Path.Combine(cache, "calibre", "config");
        variables["CALIBRE_CACHE_DIRECTORY"] = Path.Combine(cache, "calibre", "cache");
        variables["INKSCAPE_PROFILE_DIR"] = Path.Combine(cache, "inkscape");
        variables["MPLCONFIGDIR"] = Path.Combine(cache, "matplotlib");
        variables["YOLO_CONFIG_DIR"] = Path.Combine(cache, "ultralytics");
        variables["CUDA_CACHE_PATH"] = Path.Combine(cache, "nvidia");
        return variables;
    }

    /// <summary>
    /// Applies <see cref="EnvironmentFor"/> to this process. Call once at
    /// startup, before anything asks for a temp path or starts a tool.
    /// </summary>
    public static void ApplyToProcess()
    {
        var location = Current;
        var variables = new Dictionary<string, string>(EnvironmentFor(location), StringComparer.OrdinalIgnoreCase);
        if (location.IsPortable)
        {
            try
            {
                Directory.CreateDirectory(variables["TEMP"]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read-only app folder keeps the system temp folder; the rest still applies.
                variables.Remove("TEMP");
                variables.Remove("TMP");
            }
        }

        foreach (var (name, value) in variables)
            Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>
    /// Turns portable mode on or off for the app in <paramref name="appDirectory"/>
    /// by writing or deleting the marker. Takes effect on the next start.
    /// </summary>
    public static void SetPortable(string appDirectory, bool portable)
    {
        var marker = Path.Combine(appDirectory, PortableMarkerName);
        if (portable)
        {
            File.WriteAllText(
                marker,
                "This file keeps UniversalConverterX's settings, history, logs, tools and models in the data folder next to it. The first start with it copies settings, history and presets over from the Windows profile folder. Delete it to go back to the profile folder.\r\n");
        }
        else if (File.Exists(marker))
        {
            File.Delete(marker);
        }
    }
}

/// <param name="Root">The data folder.</param>
/// <param name="IsPortable">True when a portable marker was found.</param>
/// <param name="PortableHome">The folder holding the marker, for a portable copy.</param>
public sealed record UcxDataLocation(string Root, bool IsPortable, string? PortableHome);
