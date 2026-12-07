using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Console.Commands;

/// <summary>
/// Draws a QR code with half-block characters, two module rows per text line,
/// so the modules come out roughly square in a terminal font. The lines are
/// meant to be printed black on white: a space is a light module.
/// </summary>
internal static class QrConsoleText
{
    private const char Both = '█';
    private const char Upper = '▀';
    private const char Lower = '▄';
    private const char None = ' ';

    /// <summary>Columns a symbol needs, quiet zone included.</summary>
    public static int WidthOf(QrCode code) => code.Size + 2 * QrCode.QuietZone;

    public static IReadOnlyList<string> Render(QrCode code)
    {
        ArgumentNullException.ThrowIfNull(code);

        var side = WidthOf(code);
        var lines = new List<string>((side + 1) / 2);
        var line = new char[side];
        for (var row = 0; row < side; row += 2)
        {
            for (var column = 0; column < side; column++)
            {
                var upper = IsDark(code, column, row);
                var lower = IsDark(code, column, row + 1);
                line[column] = upper ? (lower ? Both : Upper) : (lower ? Lower : None);
            }

            lines.Add(new string(line));
        }

        return lines;
    }

    // Coordinates here include the quiet zone, which is always light.
    private static bool IsDark(QrCode code, int column, int row)
    {
        var x = column - QrCode.QuietZone;
        var y = row - QrCode.QuietZone;
        return x >= 0 && y >= 0 && x < code.Size && y < code.Size && code.IsDark(x, y);
    }
}
