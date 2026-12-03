using System.Windows;
using System.Windows.Media;

namespace QingzhouDock.Infrastructure;

internal static class WindowsAccent
{
    internal static (Brush Background, Brush Foreground) ForTheme(bool dark, bool highContrast)
    {
        if (highContrast)
            return (SystemColors.HighlightBrush, SystemColors.HighlightTextBrush);
        var accent = dark ? SystemColors.AccentColorLight2Brush : SystemColors.AccentColorDark1Brush;
        var color = accent.Color;
        double luminance = .2126 * Linearize(color.R) + .7152 * Linearize(color.G) + .0722 * Linearize(color.B);
        return (accent, luminance > .179 ? Brushes.Black : Brushes.White);
    }

    private static double Linearize(byte channel)
    {
        double component = channel / 255d;
        return component <= .04045 ? component / 12.92 : Math.Pow((component + .055) / 1.055, 2.4);
    }
}
