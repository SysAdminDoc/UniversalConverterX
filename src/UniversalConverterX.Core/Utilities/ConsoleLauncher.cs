namespace UniversalConverterX.Core.Utilities;

/// <summary>
/// LibreOffice and Inkscape ship a GUI <c>.exe</c> next to a console
/// <c>.com</c> launcher. Asked for <c>--version</c> through a pipe, the GUI
/// launcher prints nothing and <c>soffice.exe</c> never exits, while the
/// console launcher prints the version and quits.
/// </summary>
public static class ConsoleLauncher
{
    /// <summary>The console launcher beside a Windows executable, or the executable itself.</summary>
    public static string ForVersionProbe(string executablePath)
    {
        if (!OperatingSystem.IsWindows()
            || string.IsNullOrWhiteSpace(executablePath)
            || !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return executablePath;

        var console = Path.ChangeExtension(executablePath, ".com");
        return File.Exists(console) ? console : executablePath;
    }
}
