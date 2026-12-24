using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GimmeCapture.Models;

namespace GimmeCapture.Services.Core.Infrastructure;

internal readonly record struct TranslationTextLayoutMetrics(
    Rect Bounds,
    double ContentHeight,
    double FontSize,
    bool IsOverflowing);

/// <summary>
/// Sizes a translation box's text, and the box with it. The text starts at the size of what was read and shrinks to fit
/// the box, but never below <see cref="ReadableFontSize"/>: it used to go down to 6 px, as the box never changed. What
/// does not fit at that size makes the box grow, as little as it takes, within its own screen; the rest scrolls.
/// </summary>
internal static class TranslationTextLayoutHelper
{
    public const double ReadableFontSize = 14.0;
    private const double MinChosenFontSize = 8.0;
    private const double MaxFontSize = 72.0;
    private const double FontSizeStep = 2.0;

    /// <summary>The box's border and padding (SnipWindow.axaml, FloatingTranslationWindow.axaml).</summary>
    private const double HorizontalPadding = 14.0;
    private const double VerticalPadding = 10.0;
    private const double AudioPanelPadding = 22.0;

    private const double OverflowTolerance = 2.0;

    /// <summary>How many characters wide a narrow box may become before it grows downwards instead.</summary>
    private const double ComfortableLineLength = 16.0;

    /// <summary>
    /// Fits the box's text. <paramref name="grow"/> is false right after the user resized the box: the size they gave
    /// it stands, and the text follows.
    /// </summary>
    public static void Fit(TranslationBox box, Rect area, bool grow = true)
    {
        if (string.IsNullOrWhiteSpace(box.PrimaryText))
        {
            return;
        }

        // The audio panel is a fixed, scrolling container.
        grow &= !box.IsAudioPanel;
        double preferred = box.ChosenFontSize ?? Math.Max(box.InferredFontSize, ReadableFontSize);
        double smallest = box.ChosenFontSize ?? ReadableFontSize;
        var padding = box.IsAudioPanel
            ? new Size(AudioPanelPadding, AudioPanelPadding)
            : new Size(HorizontalPadding, VerticalPadding);
        var metrics = FitBounds(
            box.PrimaryText, grow ? box.SourceBounds : box.Bounds, preferred, smallest, area, padding, grow, MeasureText);

        box.DisplayFontSize = metrics.FontSize;
        box.IsTextOverflowing = metrics.IsOverflowing;
        box.EstimatedTextHeight = Math.Max(0, metrics.ContentHeight + padding.Height - metrics.Bounds.Height);
        if (grow && metrics.Bounds != box.Bounds)
        {
            box.GrowTo(metrics.Bounds);
        }
    }

    /// <summary>Makes the text one step larger or smaller, and keeps that size for this box's next translations.</summary>
    public static void ChangeFontSize(TranslationBox box, Rect area, bool larger)
    {
        double size = Math.Round(box.DisplayFontSize) + (larger ? FontSizeStep : -FontSizeStep);
        box.ChosenFontSize = Math.Clamp(size, MinChosenFontSize, MaxFontSize);
        Fit(box, area);
    }

    /// <summary>
    /// The screen the box is on, which it may not grow out of: the overlay covers every screen, and the middle of two
    /// is no place for text. The whole viewport when no screen holds the box's middle.
    /// </summary>
    public static Rect ScreenOf(Rect box, IEnumerable<Rect> screens, Size viewportSize)
    {
        foreach (var screen in screens)
        {
            if (screen.Width > 0 && screen.Height > 0 && screen.Contains(box.Center))
            {
                return screen;
            }
        }

        return new Rect(viewportSize);
    }

    internal static TranslationTextLayoutMetrics FitBounds(
        string text,
        Rect current,
        double preferredFontSize,
        double smallestFontSize,
        Rect area,
        Size padding,
        bool grow,
        Func<string, double, double, Size> measure)
    {
        var bounds = grow ? KeepInside(current, area) : current;
        double fontSize = Math.Clamp(preferredFontSize, smallestFontSize, Math.Max(smallestFontSize, MaxFontSize));
        var desired = measure(text, fontSize, bounds.Width - padding.Width);
        while (!Fits(desired, bounds, padding) && fontSize > smallestFontSize)
        {
            fontSize = Math.Max(smallestFontSize, fontSize - 0.5);
            desired = measure(text, fontSize, bounds.Width - padding.Width);
        }

        if (Fits(desired, bounds, padding) || !grow)
        {
            return new TranslationTextLayoutMetrics(bounds, desired.Height, fontSize, !Fits(desired, bounds, padding));
        }

        // A narrow box first gets wider, up to a line that reads well or the text's own width: one step at a time, as a
        // tall narrow one (vertical Japanese) then has room after a few characters.
        double widest = Math.Min(
            Math.Min((ComfortableLineLength * fontSize) + padding.Width, area.Width),
            Math.Ceiling(measure(text, fontSize, double.PositiveInfinity).Width) + padding.Width);
        while (!Fits(desired, bounds, padding) && bounds.Width < widest)
        {
            bounds = bounds.WithWidth(Math.Min(widest, bounds.Width + fontSize));
            desired = measure(text, fontSize, bounds.Width - padding.Width);
        }

        double height = Math.Max(bounds.Height, Math.Ceiling(desired.Height) + padding.Height);
        bounds = KeepInside(bounds.WithHeight(height), area);
        return new TranslationTextLayoutMetrics(bounds, desired.Height, fontSize, !Fits(desired, bounds, padding));
    }

    private static bool Fits(Size text, Rect bounds, Size padding)
        => text.Height <= bounds.Height - padding.Height + OverflowTolerance
            && text.Width <= bounds.Width - padding.Width + OverflowTolerance;

    private static Size MeasureText(string text, double fontSize, double width)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            FontFamily = LocalizationService.Instance.CurrentFontFamily,
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap
        };

        textBlock.Measure(new Size(Math.Max(fontSize, width), double.PositiveInfinity));
        return textBlock.DesiredSize;
    }

    /// <summary>The bounds, at most as large as the area and moved into it.</summary>
    private static Rect KeepInside(Rect bounds, Rect area)
    {
        double width = Math.Max(40, Math.Min(bounds.Width, Math.Max(40, area.Width)));
        double height = Math.Max(24, Math.Min(bounds.Height, Math.Max(24, area.Height)));
        double x = Math.Max(area.X, Math.Min(bounds.X, area.Right - width));
        double y = Math.Max(area.Y, Math.Min(bounds.Y, area.Bottom - height));
        return new Rect(x, y, width, height);
    }
}
