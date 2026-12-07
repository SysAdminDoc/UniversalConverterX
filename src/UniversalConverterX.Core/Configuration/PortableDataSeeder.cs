namespace UniversalConverterX.Core.Configuration;

/// <summary>
/// Brings an installed copy's data into a portable copy the first time it
/// starts, so turning portable mode on keeps settings, history, presets,
/// watch folders, plugins and queues instead of starting blank. The profile
/// folder is only read; nothing there is changed or removed.
/// </summary>
public static class PortableDataSeeder
{
    /// <summary>Folder inside the portable data folder that a copy is built in.</summary>
    public const string StagingFolderName = ".profile-copy";

    /// <summary>
    /// Note left in the data folder by the first portable start, saying what
    /// was copied. While it's there, the copy never runs again.
    /// </summary>
    public const string DoneFileName = ".profile-copied";

    /// <summary>The settings file, moved in after everything it refers to.</summary>
    private const string SettingsFileName = "settings.json";

    /// <summary>
    /// Entries in the profile data folder that stay behind: logs and crash
    /// reports, caches the app rebuilds, temp files, and the tools folder,
    /// since a portable copy keeps its tools and models beside the app.
    /// </summary>
    public static readonly IReadOnlySet<string> LeftBehind = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "logs",
        "crashes",
        "temp",
        "cache",
        "preview-cache",
        "update-cache.json",
        "tools",
        StagingFolderName,
    };

    /// <summary>What <see cref="SeedCurrent"/> copied in this process, or null.</summary>
    public static PortableSeedResult? LastResult { get; private set; }

    /// <summary>
    /// Seeds this process's portable data folder from the profile folder. Call
    /// once at startup, before anything reads settings or opens history. A
    /// failed copy leaves the data folder as it was and is tried again on the
    /// next start.
    /// </summary>
    public static PortableSeedResult? SeedCurrent()
    {
        try
        {
            LastResult = Seed(UcxDataPaths.Current, UcxDataPaths.CurrentProfileRoot());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastResult = null;
        }

        return LastResult;
    }

    /// <summary>
    /// On the first start of a portable copy, copies the profile folder's data
    /// into <paramref name="location"/>'s data folder and leaves a
    /// <see cref="DoneFileName"/> note there, so later starts never copy again,
    /// even after the user clears their history. Returns what was copied, or
    /// null when nothing was.
    /// </summary>
    public static PortableSeedResult? Seed(UcxDataLocation location, string? profileRoot)
    {
        if (!location.IsPortable || string.IsNullOrWhiteSpace(profileRoot))
            return null;

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Root));
        if (File.Exists(Path.Combine(root, DoneFileName)))
            return null;

        var source = new DirectoryInfo(Path.GetFullPath(profileRoot));
        if (!source.Exists || string.Equals(
                Path.TrimEndingDirectorySeparator(source.FullName), root, StringComparison.OrdinalIgnoreCase))
        {
            MarkDone(root, "Nothing to copy: no profile data folder at " + source.FullName);
            return null;
        }

        var entries = source.EnumerateFileSystemInfos()
            .Where(entry => !LeftBehind.Contains(entry.Name) && !IsReparsePoint(entry))
            .OrderBy(entry => string.Equals(entry.Name, SettingsFileName, StringComparison.OrdinalIgnoreCase))
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (entries.Count == 0)
        {
            MarkDone(root, "Nothing to copy from " + source.FullName);
            return null;
        }

        // A data folder that already has any of these is in use; never mix or overwrite.
        if (entries.Any(entry => Path.Exists(Path.Combine(root, entry.Name))))
        {
            MarkDone(root, "Not copied: this data folder was already in use");
            return null;
        }

        var staging = Path.Combine(root, StagingFolderName);
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);

        try
        {
            foreach (var entry in entries)
            {
                var target = Path.Combine(staging, entry.Name);
                if (entry is DirectoryInfo directory)
                    CopyDirectory(directory, target);
                else
                    File.Copy(entry.FullName, target);
            }

            foreach (var entry in entries)
            {
                var staged = Path.Combine(staging, entry.Name);
                var target = Path.Combine(root, entry.Name);
                if (entry is DirectoryInfo)
                    Directory.Move(staged, target);
                else
                    File.Move(staged, target);
            }
        }
        finally
        {
            TryDelete(staging);
        }

        var result = new PortableSeedResult(
            Path.TrimEndingDirectorySeparator(source.FullName),
            root,
            entries.Select(entry => entry.Name).ToList());
        MarkDone(root, $"Copied {string.Join(", ", result.Entries)} from {result.Source}");
        return result;
    }

    private static void MarkDone(string root, string what)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            Path.Combine(root, DoneFileName),
            $"{DateTime.UtcNow:O} {what}{Environment.NewLine}");
    }

    private static void CopyDirectory(DirectoryInfo source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var entry in source.EnumerateFileSystemInfos())
        {
            // A link could point anywhere on the PC; the copy stays inside the profile folder.
            if (IsReparsePoint(entry))
                continue;

            var destination = Path.Combine(target, entry.Name);
            if (entry is DirectoryInfo directory)
                CopyDirectory(directory, destination);
            else
                File.Copy(entry.FullName, destination);
        }
    }

    private static bool IsReparsePoint(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing reads this folder, and a later copy clears it first.
        }
    }
}

/// <param name="Source">The profile data folder the entries came from.</param>
/// <param name="Destination">The portable data folder they went to.</param>
/// <param name="Entries">Top-level files and folders copied, by name.</param>
public sealed record PortableSeedResult(string Source, string Destination, IReadOnlyList<string> Entries);
