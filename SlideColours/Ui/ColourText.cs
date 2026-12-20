using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfColors = System.Windows.Media.Colors;

namespace SlideColours.Ui;

/// <summary>
/// Settings store colours as hex strings. A hand-edited file can hold anything, so parse
/// failures fall back to a colour the caller chooses.
/// </summary>
internal static class ColourText
{
    public static WpfColor Parse(string? value, WpfColor fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value))
                return (WpfColor)WpfColorConverter.ConvertFromString(value);
        }
        catch
        {
            // hand-edited settings file — fall through
        }

        return fallback;
    }

    public static WpfColor ParseOrWhite(string? value) => Parse(value, WpfColors.White);

    public static WpfColor ParseOrBlack(string? value) => Parse(value, WpfColors.Black);

    public static string ToHex(WpfColor color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
