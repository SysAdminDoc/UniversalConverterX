using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UniversalConverterX.Core.Interfaces;
using UniversalConverterX.Core.Services;
using UniversalConverterX.UI.Views;

namespace UniversalConverterX.UI.Services;

/// <summary>
/// Options parsed from the <c>--ui-smoke</c> command line switch.
/// </summary>
internal sealed record UiSmokeOptions(
    string ReportDirectory,
    bool CaptureEveryPage,
    TimeSpan PageTimeout,
    bool SkipRoutes = false);

/// <summary>
/// Result of navigating one route in one theme.
/// </summary>
internal sealed record UiSmokeResult(
    string RouteKey,
    string Theme,
    string ExpectedPage,
    string? ActualPage,
    bool Passed,
    string? Failure,
    string? ScreenshotPath,
    double ElapsedMilliseconds);

/// <summary>
/// Drives the real shell through every registered route in both themes and at
/// the reflow-critical window sizes, then writes a machine-readable report.
///
/// Static XAML inspection cannot prove that a page constructs, lays out, and
/// exposes a reachable focus target at runtime; every historical page-init NRE
/// and window <c>x:Uid</c> parse failure in this project was found by hand.
/// This harness is the automated replacement.
/// </summary>
internal static class UiSmokeHarness
{
    private const string SwitchName = "--ui-smoke";
    private const string ReportFileName = "ui-smoke.json";
    private const string LogFileName = "ui-smoke.ndjson";

    private static readonly (string Name, ElementTheme Theme)[] Themes =
    [
        ("light", ElementTheme.Light),
        ("dark", ElementTheme.Dark),
    ];

    // Tools whose offline dialog the Settings pass opens: one with a pinned
    // direct link, one whose link is a release page, and one that comes with
    // its own installer.
    private static readonly string[] OfflineDialogTools = ["ffmpeg", "vips", "pandoc", "libheif", "libreoffice"];

    private static readonly List<string> UnhandledExceptions = [];

    /// <summary>True once the harness has taken over this process.</summary>
    internal static bool IsActive { get; private set; }

    internal static UiSmokeOptions? TryParse(IReadOnlyList<string>? argv)
    {
        if (argv is null)
        {
            return null;
        }

        string? reportDirectory = null;
        var captureEveryPage = false;
        var skipRoutes = false;
        var timeout = TimeSpan.FromSeconds(20);
        var requested = false;

        for (var index = 0; index < argv.Count; index++)
        {
            var argument = argv[index];
            if (argument.Equals(SwitchName, StringComparison.OrdinalIgnoreCase))
            {
                requested = true;
                if (index + 1 < argv.Count && !argv[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    reportDirectory = argv[++index];
                }
            }
            else if (argument.Equals("--ui-smoke-capture-all", StringComparison.OrdinalIgnoreCase))
            {
                captureEveryPage = true;
            }
            else if (argument.Equals("--ui-smoke-skip-routes", StringComparison.OrdinalIgnoreCase))
            {
                // Settings pass only, for a quick check of that window.
                skipRoutes = true;
            }
            else if (argument.Equals("--ui-smoke-timeout", StringComparison.OrdinalIgnoreCase)
                && index + 1 < argv.Count
                && int.TryParse(argv[index + 1], out var seconds)
                && seconds is > 0 and <= 600)
            {
                timeout = TimeSpan.FromSeconds(seconds);
                index++;
            }
        }

        if (!requested)
        {
            return null;
        }

        reportDirectory ??= Path.Combine(
            Path.GetTempPath(),
            "ucx-ui-smoke-" + Guid.NewGuid().ToString("N"));
        return new UiSmokeOptions(
            Path.GetFullPath(reportDirectory),
            captureEveryPage,
            timeout,
            skipRoutes);
    }

    /// <summary>
    /// Records an unhandled exception seen while the sweep is running. In smoke
    /// mode the exception is swallowed so the run reports every broken page
    /// instead of dying on the first one.
    /// </summary>
    internal static void RecordUnhandled(string source, Exception? exception)
    {
        lock (UnhandledExceptions)
        {
            UnhandledExceptions.Add(
                $"{source}: {exception?.GetType().FullName}: {exception?.Message}");
        }
    }

    internal static async Task RunAsync(MainWindow window, UiSmokeOptions options)
    {
        IsActive = true;
        Directory.CreateDirectory(options.ReportDirectory);

        var log = new StreamWriter(
            Path.Combine(options.ReportDirectory, LogFileName),
            append: false,
            Encoding.UTF8);
        await using var _ = log.ConfigureAwait(true);

        var results = new List<UiSmokeResult>();
        try
        {
            var themes = options.SkipRoutes ? Array.Empty<(string Name, ElementTheme Theme)>() : Themes;
            foreach (var (themeName, theme) in themes)
            {
                UiTestHooks.ApplyTheme(window, theme);
                await SettleAsync().ConfigureAwait(true);

                foreach (var routeKey in NavigationRoutes.RouteKeys)
                {
                    var result = await NavigateAndInspectAsync(
                        window,
                        routeKey,
                        themeName,
                        options).ConfigureAwait(true);
                    results.Add(result);
                    await log.WriteLineAsync(
                        JsonSerializer.Serialize(result)).ConfigureAwait(true);
                    await log.FlushAsync().ConfigureAwait(true);
                }
            }

            if (!options.SkipRoutes)
            {
                // Narrow-window reflow: every page must survive the smallest
                // supported width without throwing during re-layout.
                UiTestHooks.ResizeWindow(window, 640, 720);
                await SettleAsync().ConfigureAwait(true);
                foreach (var routeKey in NavigationRoutes.RouteKeys)
                {
                    var result = await NavigateAndInspectAsync(
                        window,
                        routeKey,
                        "dark-narrow",
                        options).ConfigureAwait(true);
                    results.Add(result);
                    await log.WriteLineAsync(
                        JsonSerializer.Serialize(result)).ConfigureAwait(true);
                    await log.FlushAsync().ConfigureAwait(true);
                }
                UiTestHooks.ResizeWindow(window, 1280, 820);
            }

            // The Settings window is not a route, so it gets its own pass.
            foreach (var result in await InspectSettingsAsync(options).ConfigureAwait(true))
            {
                results.Add(result);
                await log.WriteLineAsync(
                    JsonSerializer.Serialize(result)).ConfigureAwait(true);
                await log.FlushAsync().ConfigureAwait(true);
            }
        }
        catch (Exception exception)
        {
            RecordUnhandled("harness", exception);
        }

        string[] unhandled;
        lock (UnhandledExceptions)
        {
            unhandled = [.. UnhandledExceptions];
        }

        var failed = results.Count(result => !result.Passed);
        var report = new
        {
            schemaVersion = 1,
            generatedAtUtc = DateTime.UtcNow.ToString("O"),
            routeCount = NavigationRoutes.RouteKeys.Count,
            passes = results.Count - failed,
            failures = failed,
            unhandledExceptions = unhandled,
            results,
        };
        File.WriteAllText(
            Path.Combine(options.ReportDirectory, ReportFileName),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8);

        // Shut XAML down and let Main return, the way a closed window ends the
        // app. Environment.Exit from this dispatcher callback ran DLL detach
        // with XAML still live, and Microsoft.UI.Xaml's detach could wait
        // forever: exit code set, process never gone, its files still open.
        Environment.ExitCode = failed == 0 && unhandled.Length == 0 ? 0 : 1;
        Application.Current.Exit();
    }

    private static async Task<UiSmokeResult> NavigateAndInspectAsync(
        MainWindow window,
        string routeKey,
        string themeName,
        UiSmokeOptions options)
    {
        var started = DateTime.UtcNow;
        var (expected, _) = NavigationRoutes.Resolve(routeKey);
        var frame = window.NavigationFrame;
        string? failure = null;
        Page? page = null;

        try
        {
            window.RequestNavigation(routeKey);
            page = await WaitForPageAsync(frame, expected, options.PageTimeout)
                .ConfigureAwait(true);
            if (page is null)
            {
                failure = frame.Content is Page actual
                    ? $"Navigated to {actual.GetType().Name} instead of {expected.Name}."
                    : $"{expected.Name} never became a laid-out page.";
            }
            else if (page.ActualWidth <= 0 || page.ActualHeight <= 0)
            {
                failure =
                    $"{expected.Name} laid out to an empty rect "
                    + $"({page.ActualWidth}x{page.ActualHeight}).";
            }
            else if (FocusManager.FindFirstFocusableElement(page) is null)
            {
                failure = $"{expected.Name} exposes no reachable focus target.";
            }
        }
        catch (Exception exception)
        {
            failure = $"{exception.GetType().FullName}: {exception.Message}";
        }

        string? screenshot = null;
        if (failure is not null || options.CaptureEveryPage)
        {
            if (options.CaptureEveryPage)
            {
                // NavigationThemeTransition can still be compositing the old
                // page after Frame.Content has switched. Marketing and visual
                // audit captures must name the page that is actually visible.
                await Task.Delay(450).ConfigureAwait(true);
            }
            screenshot = await TryCaptureAsync(
                window.Content,
                Path.Combine(
                    options.ReportDirectory,
                    $"{themeName}--{routeKey.Replace(':', '_')}.png")).ConfigureAwait(true);
        }

        return new UiSmokeResult(
            routeKey,
            themeName,
            expected.Name,
            (frame.Content as Page)?.GetType().Name,
            failure is null,
            failure,
            screenshot,
            (DateTime.UtcNow - started).TotalMilliseconds);
    }

    /// <summary>
    /// Opens the Settings window offscreen, checks that every tool row offers
    /// its offline link, then opens the link dialog through the row's own
    /// buttons and captures it. The captures are what a QR scanner is pointed
    /// at afterwards, so they are always written.
    /// </summary>
    private static async Task<List<UiSmokeResult>> InspectSettingsAsync(UiSmokeOptions options)
    {
        var results = new List<UiSmokeResult>();
        var started = DateTime.UtcNow;
        SettingsWindow? settings = null;

        UiSmokeResult Result(string key, string? failure, string? screenshot) => new(
            key,
            "default",
            nameof(SettingsWindow),
            settings is null ? null : nameof(SettingsWindow),
            failure is null,
            failure,
            screenshot,
            (DateTime.UtcNow - started).TotalMilliseconds);

        try
        {
            settings = new SettingsWindow(App.Services);
            UiTestHooks.ShowOffscreen(settings);

            var downloader = App.Services.GetService<IToolDownloader>();
            var expectedRows = App.Services.GetRequiredService<IToolManager>().GetAvailableTools().Count;
            var root = await WaitForAsync(
                () => settings.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0 } loaded ? loaded : null,
                options.PageTimeout).ConfigureAwait(true);
            if (root is null
                || root.FindName("ConverterToolsExpander") is not Expander expander
                || root.FindName("ToolsListView") is not ListView list)
            {
                results.Add(Result("settings:tools", "The Settings window did not lay out its tools section.", null));
                return results;
            }

            expander.IsExpanded = true;
            // Rows arrive one at a time while each installed tool reports its
            // version, so allow for a slow probe per row.
            var rowTimeout = options.PageTimeout + TimeSpan.FromSeconds(6 * expectedRows);
            var rows = await WaitForAsync(
                () => list.Items.Count >= expectedRows ? list.Items.OfType<ToolViewModel>().ToList() : null,
                rowTimeout).ConfigureAwait(true);
            expander.StartBringIntoView();
            await Task.Delay(450).ConfigureAwait(true);
            var windowShot = await TryCaptureAsync(
                root,
                Path.Combine(options.ReportDirectory, "settings--tools.png")).ConfigureAwait(true);

            string? listFailure = null;
            if (rows is null)
            {
                listFailure = $"The tools list stopped at {list.Items.Count} of {expectedRows} rows.";
            }
            else if (root.FindName("ImportToolFilesButton") is not Button { ActualWidth: > 0 })
            {
                listFailure = "The import button is not shown.";
            }
            else if (downloader is not null)
            {
                foreach (var row in rows)
                {
                    var source = downloader.GetOfflineSource(row.Id);
                    if (source is not null
                        && (row.OfflineVisibility != Visibility.Visible
                            || !row.OfflineTip.Contains(source.Link, StringComparison.Ordinal)))
                    {
                        listFailure = $"The {row.Id} row does not offer its offline link.";
                        break;
                    }
                }
            }

            results.Add(Result("settings:tools", listFailure, windowShot));
            if (rows is not null && downloader is not null)
            {
                foreach (var toolId in OfflineDialogTools)
                {
                    started = DateTime.UtcNow;
                    var (failure, screenshot) = await OpenOfflineDialogAsync(
                        root, list, rows, downloader, toolId, options).ConfigureAwait(true);
                    results.Add(Result("settings:offline:" + toolId, failure, screenshot));
                }
            }

            started = DateTime.UtcNow;
            if (root.FindName("ModelPacksExpander") is not Expander packsExpander
                || root.FindName("ModelPacksListView") is not ListView packList)
            {
                results.Add(Result("settings:model-packs", "The Settings window has no model packs section.", null));
                return results;
            }

            expander.IsExpanded = false;
            packsExpander.IsExpanded = true;
            packsExpander.StartBringIntoView();
            await Task.Delay(450).ConfigureAwait(true);
            var packsShot = await TryCaptureAsync(
                root,
                Path.Combine(options.ReportDirectory, "settings--model-packs.png")).ConfigureAwait(true);
            var packRows = packList.Items.OfType<ModelPackViewModel>().ToList();
            results.Add(Result(
                $"settings:model-packs:{packRows.Count}",
                packsShot is null ? "The model packs section could not be captured." : null,
                packsShot));

            // Every listed engine is installed, so each row runs its real
            // sidecar. An older sidecar build without the source op has to end
            // in a plain message, never a hang or a crash.
            foreach (var row in packRows)
            {
                started = DateTime.UtcNow;
                var (outcome, failure, screenshot) = await OpenModelPackDialogAsync(
                    root, packList, row, options).ConfigureAwait(true);
                results.Add(Result($"settings:model-pack:{row.Id}:{outcome}", failure, screenshot));
            }
        }
        catch (Exception exception)
        {
            results.Add(Result("settings", $"{exception.GetType().FullName}: {exception.Message}", null));
        }
        finally
        {
            try
            {
                settings?.Close();
            }
            catch (Exception exception)
            {
                RecordUnhandled("settings-close", exception);
            }
        }

        return results;
    }

    private static async Task<(string? Failure, string? Screenshot)> OpenOfflineDialogAsync(
        FrameworkElement root,
        ListView list,
        IReadOnlyList<ToolViewModel> rows,
        IToolDownloader downloader,
        string toolId,
        UiSmokeOptions options)
    {
        var row = rows.FirstOrDefault(item => item.Id == toolId);
        var source = downloader.GetOfflineSource(toolId);
        if (row is null || source is null)
            return ($"{toolId} has no row or no offline source.", null);

        list.ScrollIntoView(row);
        var container = await WaitForAsync(
            () => list.ContainerFromItem(row) as FrameworkElement,
            options.PageTimeout).ConfigureAwait(true);
        if (container is null)
            return ($"The {toolId} row was never realized.", null);
        await SettleAsync().ConfigureAwait(true);

        // A tool with its own installer is reached through its action button,
        // which used to fail with "Unknown tool". The others use the code button.
        var buttons = Descendants(container).OfType<Button>().ToList();
        var button = source.CanImport
            ? buttons.FirstOrDefault(item => AutomationProperties.GetName(item) == row.OfflineLabel)
            : buttons.FirstOrDefault(item => item.Content is string);
        if (button is null)
            return ($"The {toolId} row has no button for its link.", null);
        if (source.CanImport
            && (ToolTipService.GetToolTip(button) as string)?.Contains(source.Link, StringComparison.Ordinal) != true)
        {
            return ($"The {toolId} code button does not show the link in its tooltip.", null);
        }

        if (FrameworkElementAutomationPeer.CreatePeerForElement(button)
                ?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoker)
        {
            return ($"The {toolId} button cannot be invoked.", null);
        }

        invoker.Invoke();
        var dialog = await WaitForAsync(
            () => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .Select(popup => popup.Child)
                .OfType<ContentDialog>()
                .FirstOrDefault(),
            options.PageTimeout).ConfigureAwait(true);
        if (dialog is null)
            return ($"Invoking the {toolId} button opened no dialog.", null);

        try
        {
            // Let the open animation finish so the capture is the settled dialog.
            await Task.Delay(600).ConfigureAwait(true);
            var screenshot = await TryCaptureAsync(
                dialog,
                Path.Combine(options.ReportDirectory, $"settings--offline-{toolId}.png")).ConfigureAwait(true);

            var parts = Descendants(dialog).OfType<FrameworkElement>().ToList();
            var linkBox = parts.OfType<TextBox>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OfflineSourceLink0");
            var code = parts.FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OfflineSourceQr0");
            var failure =
                (dialog.Title as string) != row.Name ? $"The {toolId} dialog is titled '{dialog.Title}'."
                : linkBox?.Text != source.Link ? $"The {toolId} dialog shows '{linkBox?.Text}' instead of its link."
                : code is not { ActualWidth: >= 100, ActualHeight: >= 100 } ? $"The {toolId} dialog drew no QR code."
                : string.IsNullOrEmpty(dialog.PrimaryButtonText) == source.CanImport
                    ? $"The {toolId} dialog has the wrong import button state."
                : screenshot is null ? $"The {toolId} dialog could not be captured."
                : null;
            return (failure, screenshot);
        }
        finally
        {
            dialog.Hide();
            await WaitForAsync(
                () => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0 ? root : null,
                options.PageTimeout).ConfigureAwait(true);
        }
    }

    private static async Task<(string Outcome, string? Failure, string? Screenshot)> OpenModelPackDialogAsync(
        FrameworkElement root,
        ListView list,
        ModelPackViewModel row,
        UiSmokeOptions options)
    {
        list.ScrollIntoView(row);
        var container = await WaitForAsync(
            () => list.ContainerFromItem(row) as FrameworkElement,
            options.PageTimeout).ConfigureAwait(true);
        if (container is null)
            return ("none", $"The {row.Id} row was never realized.", null);
        await SettleAsync().ConfigureAwait(true);

        var button = Descendants(container).OfType<Button>()
            .FirstOrDefault(item => AutomationProperties.GetName(item) == row.OfflineLabel);
        if (button is null)
            return ("none", $"The {row.Id} row has no code button.", null);
        if ((ToolTipService.GetToolTip(button) as string) != row.OfflineLabel)
            return ("none", $"The {row.Id} code button has no tooltip.", null);
        if (FrameworkElementAutomationPeer.CreatePeerForElement(button)
                ?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoker)
        {
            return ("none", $"The {row.Id} button cannot be invoked.", null);
        }

        invoker.Invoke();
        // The row first runs the engine's source op, so allow for a cold start.
        var dialog = await WaitForAsync(
            () => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .Select(popup => popup.Child)
                .OfType<ContentDialog>()
                .FirstOrDefault(),
            options.PageTimeout + TimeSpan.FromSeconds(60)).ConfigureAwait(true);
        if (dialog is null)
            return ("none", $"Invoking the {row.Id} button opened no dialog.", null);

        try
        {
            await Task.Delay(600).ConfigureAwait(true);
            var screenshot = await TryCaptureAsync(
                dialog,
                Path.Combine(options.ReportDirectory, $"settings--model-pack-{row.Id}.png")).ConfigureAwait(true);

            if ((dialog.Title as string) != row.Name)
            {
                // Not the link dialog: the engine could not describe its pack.
                var said = Descendants(dialog).OfType<TextBlock>().Select(text => text.Text)
                    .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text) && text != dialog.Title as string);
                return ("unavailable", string.IsNullOrWhiteSpace(said) ? $"The {row.Id} message is empty." : null, screenshot);
            }

            var parts = Descendants(dialog).OfType<FrameworkElement>().ToList();
            var linkBox = parts.OfType<TextBox>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OfflineSourceLink0");
            var code = parts.FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OfflineSourceQr0");
            var sha = parts.OfType<TextBlock>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OfflineSourceSha0");
            var failure =
                linkBox?.Text?.StartsWith("https://", StringComparison.Ordinal) != true
                    ? $"The {row.Id} dialog shows '{linkBox?.Text}' as its link."
                : code is not { ActualWidth: >= 100, ActualHeight: >= 100 } ? $"The {row.Id} dialog drew no QR code."
                : sha is null ? $"The {row.Id} dialog shows no checksum."
                : string.IsNullOrEmpty(dialog.PrimaryButtonText) ? $"The {row.Id} dialog has no import button."
                : screenshot is null ? $"The {row.Id} dialog could not be captured."
                : null;
            return ("links", failure, screenshot);
        }
        finally
        {
            dialog.Hide();
            await WaitForAsync(
                () => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0 ? root : null,
                options.PageTimeout).ConfigureAwait(true);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private static async Task<T?> WaitForAsync<T>(Func<T?> probe, TimeSpan timeout)
        where T : class
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (probe() is { } found)
                return found;
            if (DateTime.UtcNow >= deadline)
                return null;
            await Task.Delay(25).ConfigureAwait(true);
        }
    }

    private static async Task<Page?> WaitForPageAsync(
        Frame frame,
        Type expected,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (frame.Content is Page page
                && page.GetType() == expected
                && page.IsLoaded
                && page.ActualWidth > 0
                && page.ActualHeight > 0)
            {
                // One more settle pass so deferred loading (x:Load, incremental
                // list realization) finishes before the focus assertion.
                await SettleAsync().ConfigureAwait(true);
                return frame.Content as Page;
            }

            await Task.Delay(25).ConfigureAwait(true);
        }

        return null;
    }

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(30).ConfigureAwait(true);
        }
    }

    private static async Task<string?> TryCaptureAsync(UIElement? root, string path)
    {
        try
        {
            if (root is null)
            {
                return null;
            }

            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root);
            var pixelBuffer = await bitmap.GetPixelsAsync();
            var pixels = new byte[pixelBuffer.Length];
            using (var pixelReader = Windows.Storage.Streams.DataReader.FromBuffer(pixelBuffer))
            {
                pixelReader.ReadBytes(pixels);
            }

            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
                stream);
            encoder.SetPixelData(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth,
                (uint)bitmap.PixelHeight,
                96,
                96,
                pixels);
            await encoder.FlushAsync();

            var buffer = new byte[stream.Size];
            using var reader = new Windows.Storage.Streams.DataReader(
                stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(buffer);
            await File.WriteAllBytesAsync(path, buffer).ConfigureAwait(true);
            return path;
        }
        catch (Exception exception)
        {
            RecordUnhandled("screenshot", exception);
            return null;
        }
    }
}
