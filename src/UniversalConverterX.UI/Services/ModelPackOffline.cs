using Microsoft.UI.Xaml;
using UniversalConverterX.Core.Services;
using Windows.Storage.Pickers;

namespace UniversalConverterX.UI.Services;

/// <summary>
/// The sidecar ops that describe one model pack and install it from local files.
/// </summary>
/// <param name="Sidecar">Sidecar name, as <see cref="ISidecarRunner.Locate"/> takes it.</param>
/// <param name="Title">Dialog title, the model's display name.</param>
/// <param name="SourceArgs">Arguments that make the sidecar print its <c>model_source</c> event.</param>
/// <param name="ImportArgs">Arguments that import the pack from the picked file or folder, license flag included.</param>
internal sealed record ModelPackOfflineSpec(
    string Sidecar,
    string Title,
    IReadOnlyList<string> SourceArgs,
    Func<string, IReadOnlyList<string>> ImportArgs);

internal enum ModelPackOfflineOutcome
{
    Cancelled,
    Imported,
    Failed,
    Unavailable,
}

internal sealed record ModelPackOfflineResult(ModelPackOfflineOutcome Outcome, string? Message);

/// <summary>
/// "Get it on another device" for model packs: shows each file's link and QR
/// code, then installs the files once they have been copied over. The sidecar
/// checks every file against its pinned size and SHA-256 before anything is
/// installed.
/// </summary>
internal static class ModelPackOffline
{
    public static async Task<ModelPackOfflineResult> RunAsync(
        XamlRoot xamlRoot,
        ISidecarRunner runner,
        ModelPackOfflineSpec spec,
        IProgress<SidecarProgress>? progress = null,
        Window? owner = null)
    {
        ModelPackSource? source = null;
        var listed = await runner.RunAsync(
            spec.Sidecar,
            spec.SourceArgs,
            ct: CancellationToken.None,
            onRawEvent: (name, payload) =>
            {
                if (name == ModelPackSource.EventName)
                    source = ModelPackSource.Parse(payload) ?? source;
            },
            silenceTimeout: TimeSpan.FromMinutes(2));

        if (source is null)
        {
            // An older sidecar build has no source op and fails on the argument.
            return new ModelPackOfflineResult(
                ModelPackOfflineOutcome.Unavailable,
                listed.ErrorCode == "sidecar_not_found"
                    ? AppLocalizer.Get("This part of the app is not installed in this build.")
                    : AppLocalizer.Get("This build cannot list the download links for this model. Update the app, or download the model on a PC with a connection."));
        }

        if (!await OfflineSourceDialog.ShowAsync(xamlRoot, BuildRequest(spec.Title, source)))
            return new ModelPackOfflineResult(ModelPackOfflineOutcome.Cancelled, null);

        var path = await PickAsync(owner ?? App.MainWindowHandle, singleFile: source.Files.Count == 1);
        if (path is null)
            return new ModelPackOfflineResult(ModelPackOfflineOutcome.Cancelled, null);

        var imported = await runner.RunAsync(
            spec.Sidecar,
            spec.ImportArgs(path),
            progress,
            ct: CancellationToken.None,
            silenceTimeout: TimeSpan.FromHours(1));
        return imported.Success
            ? new ModelPackOfflineResult(ModelPackOfflineOutcome.Imported, null)
            : new ModelPackOfflineResult(
                ModelPackOfflineOutcome.Failed,
                imported.ErrorMessage ?? AppLocalizer.Get("Unknown error"));
    }

    /// <summary>
    /// Progress for an import, shown through <paramref name="show"/> on the UI thread.
    /// </summary>
    public static IProgress<SidecarProgress> ImportProgress(
        Microsoft.UI.Dispatching.DispatcherQueue queue,
        Action<string> show) =>
        new Progress<SidecarProgress>(value => queue.TryEnqueue(() => show(
            string.IsNullOrWhiteSpace(value.Stage)
                ? AppLocalizer.Format($"Importing... {value.Percent:F0}%")
                : AppLocalizer.Format($"{value.Stage} ({value.Percent:F0}%)"))));

    /// <summary>
    /// Status line a page shows after an attempt, or null when its own model
    /// check should speak (the import finished, or the person stopped).
    /// </summary>
    public static string? StatusText(ModelPackOfflineResult result) => result.Outcome switch
    {
        ModelPackOfflineOutcome.Failed => AppLocalizer.Format($"Import failed: {result.Message}"),
        ModelPackOfflineOutcome.Unavailable => result.Message,
        _ => null,
    };

    internal static OfflineSourceRequest BuildRequest(string title, ModelPackSource source)
    {
        var files = source.Files
            .Select(file => new OfflineSourceFile(file.Name, file.Url, file.SizeBytes, file.Sha256))
            .ToList();

        var intro = files.Count == 1
            ? AppLocalizer.Get("Open this link on a device with a connection, or scan the code with a phone. Copy the file to this PC, then choose Import and pick it.")
            : AppLocalizer.Format($"This model has {files.Count} files. Download each one on a device with a connection and put them in one folder on this PC. Then choose Import and pick that folder. Files are matched by name or size, so renamed downloads still work.");

        var notes = new List<string>();
        if (source.Installed)
            notes.Add(AppLocalizer.Get("This model is already installed. Importing it again checks the files and replaces them."));
        if (!string.IsNullOrWhiteSpace(source.Message))
            notes.Add(source.Message);
        if (!string.IsNullOrWhiteSpace(source.TermsUrl))
            notes.Add(AppLocalizer.Format($"Model terms: {source.TermsUrl}"));
        notes.Add(string.IsNullOrWhiteSpace(source.License)
            ? AppLocalizer.Get("Importing the model confirms that you accept its license.")
            : AppLocalizer.Format($"The model is licensed under {source.License}. Importing it confirms that you accept that license."));

        return new OfflineSourceRequest(
            title,
            intro,
            files,
            string.Join(Environment.NewLine + Environment.NewLine, notes),
            AppLocalizer.Get("Import"));
    }

    private static async Task<string?> PickAsync(Window owner, bool singleFile)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        if (singleFile)
        {
            var filePicker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            filePicker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(filePicker, hwnd);
            return (await filePicker.PickSingleFileAsync())?.Path;
        }

        var folderPicker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        folderPicker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);
        return (await folderPicker.PickSingleFolderAsync())?.Path;
    }
}
