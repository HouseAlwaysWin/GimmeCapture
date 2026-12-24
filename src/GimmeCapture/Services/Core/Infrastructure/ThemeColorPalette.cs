using System;
using Avalonia.Media;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// Pure mapping from a theme accent color to its matching "deep" companion color.
/// Extracted from <c>MainWindowViewModel.Settings</c> so the mapping can be unit
/// tested without spinning up a ViewModel / UI thread.
/// </summary>
public static class ThemeColorPalette
{
    private static readonly Color Gold = Color.Parse("#D4AF37");
    private static readonly Color GoldDeep = Color.Parse("#8B7500");
    private static readonly Color Silver = Color.Parse("#E0E0E0");
    private static readonly Color SilverDeep = Color.Parse("#606060");
    private static readonly Color DefaultDeep = Color.Parse("#900000");

    /// <summary>
    /// Returns the companion deep color for the given theme accent color.
    /// Unknown colors fall back to the default deep red.
    /// </summary>
    public static Color GetDeepColor(Color themeColor)
    {
        if (themeColor == Gold) return GoldDeep;
        if (themeColor == Silver) return SilverDeep;
        return DefaultDeep;
    }

    // The panels text sits on (#1A1A1A), the lightest of the settings' backgrounds, and what text needs to read on them:
    // 4.5:1 is WCAG's minimum, and the serif fonts' thin strokes need a little more.
    private static readonly Color Panel = Color.Parse("#1A1A1A");
    private const double MinimumTextContrast = 5;

    /// <summary>
    /// The accent as a text color: itself where it reads on the dark panels, or else mixed with just enough white. The
    /// default red is 3.6:1 there, too dim for text.
    /// </summary>
    public static Color GetTextColor(Color accent)
    {
        var color = accent;
        for (int percent = 1; percent <= 100 && ContrastWithPanel(color) < MinimumTextContrast; percent++)
        {
            color = Color.FromRgb(Lighten(accent.R, percent), Lighten(accent.G, percent), Lighten(accent.B, percent));
        }

        return color;
    }

    /// <summary>WCAG's contrast ratio between a color and the panels.</summary>
    internal static double ContrastWithPanel(Color color)
    {
        double a = Luminance(color), b = Luminance(Panel);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static byte Lighten(byte channel, int percent) => (byte)(channel + (255 - channel) * percent / 100.0 + 0.5);

    private static double Luminance(Color color) =>
        0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
