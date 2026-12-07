using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using UniversalConverterX.Core.Utilities;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace UniversalConverterX.UI.Services;

/// <summary>
/// One file a person can fetch on another device.
/// </summary>
/// <param name="Name">File name to show, as it will be saved.</param>
/// <param name="Link">Address to open or scan.</param>
/// <param name="SizeBytes">Download size, when known.</param>
/// <param name="Sha256">Checksum the app holds the file to, when it pins one.</param>
internal sealed record OfflineSourceFile(string Name, string Link, long? SizeBytes, string? Sha256);

/// <summary>
/// What the "get it on another device" dialog shows.
/// </summary>
/// <param name="Title">Dialog title, usually the tool or model name.</param>
/// <param name="Intro">One or two sentences on what to do with the links.</param>
/// <param name="Files">Files to fetch, in download order.</param>
/// <param name="Note">Extra condition worth reading first (a sign-in, an installer), or null.</param>
/// <param name="ImportButtonText">Label of the import button, or null when there is nothing to import.</param>
internal sealed record OfflineSourceRequest(
    string Title,
    string Intro,
    IReadOnlyList<OfflineSourceFile> Files,
    string? Note,
    string? ImportButtonText);

/// <summary>
/// Shows download links as text and QR codes so a PC without a connection can
/// hand them to a phone. Nothing here touches the network.
/// </summary>
internal static class OfflineSourceDialog
{
    // Wide enough for a phone camera at arm's length, small enough to fit the
    // Settings window beside the link.
    private const double QrTargetSize = 264;
    private const int QrMinimumModuleSize = 3;

    /// <summary>
    /// Shows the dialog. Returns true when the person asked to import.
    /// </summary>
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, OfflineSourceRequest request)
    {
        var dialog = Build(xamlRoot, request);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    internal static ContentDialog Build(XamlRoot xamlRoot, OfflineSourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(request);

        var dialog = new ContentDialog
        {
            Title = request.Title,
            Content = BuildContent(request),
            CloseButtonText = AppLocalizer.Get("Close"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };
        if (!string.IsNullOrEmpty(request.ImportButtonText))
        {
            dialog.PrimaryButtonText = request.ImportButtonText;
            dialog.DefaultButton = ContentDialogButton.Primary;
        }

        return dialog;
    }

    internal static FrameworkElement BuildContent(OfflineSourceRequest request)
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = 520 };
        panel.Children.Add(new TextBlock
        {
            Text = request.Intro,
            TextWrapping = TextWrapping.Wrap,
            Style = LookupStyle("BodyTextStyle"),
        });

        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Message = request.Note,
            });
        }

        for (var index = 0; index < request.Files.Count; index++)
        {
            var file = request.Files[index];
            var body = BuildFilePanel(file, index);
            if (request.Files.Count == 1)
            {
                panel.Children.Add(body);
                continue;
            }

            panel.Children.Add(new Expander
            {
                Header = FileHeading(file),
                Content = body,
                IsExpanded = index == 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
        }

        return new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private static string FileHeading(OfflineSourceFile file) =>
        file.SizeBytes is { } size and > 0
            ? $"{file.Name} ({HistoryRecord.FormatBytes(size)})"
            : file.Name;

    private static StackPanel BuildFilePanel(OfflineSourceFile file, int index)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = FileHeading(file),
            TextWrapping = TextWrapping.Wrap,
            Style = LookupStyle("LabelTextStyle"),
        });

        var linkBox = new TextBox
        {
            Text = file.Link,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
        };
        AutomationProperties.SetName(linkBox, AppLocalizer.Format($"Download link for {file.Name}"));
        AutomationProperties.SetAutomationId(linkBox, $"OfflineSourceLink{index}");
        panel.Children.Add(linkBox);

        var copyButton = new Button
        {
            Content = AppLocalizer.Get("Copy link"),
            Style = LookupStyle("SecondaryButtonStyle"),
        };
        AutomationProperties.SetAutomationId(copyButton, $"OfflineSourceCopy{index}");
        copyButton.Click += (_, _) =>
            copyButton.Content = TryCopy(file.Link)
                ? AppLocalizer.Get("Copied")
                : AppLocalizer.Get("Could not copy");

        var openButton = new Button
        {
            Content = AppLocalizer.Get("Open in browser"),
            Style = LookupStyle("SecondaryButtonStyle"),
        };
        AutomationProperties.SetAutomationId(openButton, $"OfflineSourceOpen{index}");
        openButton.Click += async (_, _) =>
        {
            if (!await TryOpenAsync(file.Link))
                openButton.Content = AppLocalizer.Get("Could not open");
        };

        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { copyButton, openButton },
        });

        var code = BuildQrCode(file.Link);
        if (code is not null)
        {
            AutomationProperties.SetName(code, AppLocalizer.Format($"QR code for {file.Name}"));
            AutomationProperties.SetAutomationId(code, $"OfflineSourceQr{index}");
            panel.Children.Add(code);
            panel.Children.Add(new TextBlock
            {
                Text = AppLocalizer.Get("Scan with a phone camera to open the link there."),
                TextWrapping = TextWrapping.Wrap,
                Style = LookupStyle("MutedTextStyle"),
            });
        }

        if (!string.IsNullOrWhiteSpace(file.Sha256))
        {
            var checksum = new TextBlock
            {
                Text = AppLocalizer.Format($"SHA-256: {file.Sha256}"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
            };
            if (LookupBrush("TextSecondaryBrush") is { } secondary)
                checksum.Foreground = secondary;
            AutomationProperties.SetAutomationId(checksum, $"OfflineSourceSha{index}");
            panel.Children.Add(checksum);
        }

        return panel;
    }

    /// <summary>
    /// Draws the link as a QR code: black modules on white with the quiet zone
    /// the standard asks for, whatever the app theme. Null when the link is too
    /// long for a symbol.
    /// </summary>
    internal static FrameworkElement? BuildQrCode(string link)
    {
        QrCode code;
        try
        {
            code = QrCode.EncodeText(link);
        }
        catch (ArgumentException)
        {
            return null;
        }

        var modules = code.Size + 2 * QrCode.QuietZone;
        var moduleSize = Math.Max(QrMinimumModuleSize, (int)(QrTargetSize / modules));
        var side = modules * moduleSize;

        // One geometry for the whole symbol, so neighbouring modules fill as a
        // single shape and no hairlines show between them at fractional DPI.
        var geometry = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var (x, y, length) in code.DarkRuns())
        {
            geometry.Children.Add(new RectangleGeometry
            {
                Rect = new Rect(
                    (x + QrCode.QuietZone) * moduleSize,
                    (y + QrCode.QuietZone) * moduleSize,
                    length * moduleSize,
                    moduleSize),
            });
        }

        return new Border
        {
            Width = side,
            Height = side,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Colors.White),
            Child = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                Fill = new SolidColorBrush(Colors.Black),
                Width = side,
                Height = side,
            },
        };
    }

    private static bool TryCopy(string link)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(link);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Another program is holding the clipboard open.
            return false;
        }
    }

    private static async Task<bool> TryOpenAsync(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        try
        {
            return await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Style? LookupStyle(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static Brush? LookupBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
}
