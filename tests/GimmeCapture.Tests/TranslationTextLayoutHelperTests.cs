using System;
using Avalonia;
using GimmeCapture.Models;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

/// <summary>
/// The size of a translation box's text. It used to shrink down to 6 px, as the box never changed. The text is measured
/// here as Chinese is: every character as wide as the font size, a line 1.5 times as high.
/// </summary>
public class TranslationTextLayoutHelperTests
{
    private static readonly Rect Screen = new(0, 0, 1920, 1080);
    private static readonly Size Padding = new(14, 10);

    [Fact]
    public void TextThatFits_KeepsTheSizeOfWhatWasRead()
    {
        var box = new Rect(100, 100, 400, 200);

        var fit = Fit(Text(20), box, preferred: 24);

        Assert.Equal(24, fit.FontSize);
        Assert.Equal(box, fit.Bounds);
        Assert.False(fit.IsOverflowing);
    }

    [Fact]
    public void LongerText_ShrinksToTheReadableSizeAtMost_ThenTheBoxGrowsDown()
    {
        var box = new Rect(100, 100, 400, 60);

        var fit = Fit(Text(200), box, preferred: 24);

        Assert.Equal(TranslationTextLayoutHelper.ReadableFontSize, fit.FontSize);
        Assert.Equal(box.Position, fit.Bounds.Position);
        Assert.Equal(box.Width, fit.Bounds.Width);
        Assert.True(fit.Bounds.Height > box.Height);
        Assert.False(fit.IsOverflowing);
    }

    [Fact]
    public void ANarrowTallBox_GetsWiderOnlyUntilItsTextFits()
    {
        var box = new Rect(100, 100, 40, 300);

        var fit = Fit(Text(60), box, preferred: 14);

        Assert.InRange(fit.Bounds.Width, 41, 120);
        Assert.Equal(box.Height, fit.Bounds.Height);
        Assert.False(fit.IsOverflowing);
    }

    [Fact]
    public void AShortLabel_DoesNotGetWiderThanItsText()
    {
        var fit = Fit(Text(4), new Rect(100, 100, 30, 16), preferred: 14);

        Assert.Equal((4 * 14) + Padding.Width, fit.Bounds.Width);
    }

    [Fact]
    public void AtTheBottomOfTheScreen_TheBoxGrowsUpwards()
    {
        var fit = Fit(Text(200), new Rect(100, 1040, 400, 40), preferred: 14);

        Assert.Equal(Screen.Bottom, fit.Bounds.Bottom);
        Assert.True(fit.Bounds.Y < 1040);
    }

    [Fact]
    public void TextTallerThanTheScreen_StaysReadableAndScrolls()
    {
        var fit = Fit(Text(20000), new Rect(100, 100, 400, 40), preferred: 14);

        Assert.Equal(TranslationTextLayoutHelper.ReadableFontSize, fit.FontSize);
        Assert.Equal(Screen.Height, fit.Bounds.Height);
        Assert.True(fit.IsOverflowing);
    }

    [Fact]
    public void ABoxTheUserResized_KeepsItsSize()
    {
        var box = new Rect(1800, 100, 200, 40);

        var fit = Fit(Text(200), box, preferred: 24, grow: false);

        Assert.Equal(box, fit.Bounds);
        Assert.Equal(TranslationTextLayoutHelper.ReadableFontSize, fit.FontSize);
        Assert.True(fit.IsOverflowing);
    }

    [Fact]
    public void ASizeTheUserChose_IsNotShrunkToFit()
    {
        var fit = TranslationTextLayoutHelper.FitBounds(
            Text(200), new Rect(100, 100, 400, 60), 30, 30, Screen, Padding, grow: true, Measure);

        Assert.Equal(30, fit.FontSize);
        Assert.False(fit.IsOverflowing);
    }

    [Fact]
    public void ScreenOf_IsTheOneUnderTheBox()
    {
        Rect[] screens = [new(0, 0, 1920, 1080), new(1920, 0, 2560, 1440)];

        Assert.Equal(screens[1], TranslationTextLayoutHelper.ScreenOf(new Rect(1900, 10, 200, 40), screens, new Size(4480, 1440)));
        Assert.Equal(
            new Rect(0, 0, 4480, 1440),
            TranslationTextLayoutHelper.ScreenOf(new Rect(100, 1300, 200, 40), screens, new Size(4480, 1440)));
    }

    [Fact]
    public void AGrownBox_StillReadsTheAreaThatWasDrawn()
    {
        var drawn = new Rect(100, 100, 400, 60);
        var box = new UserSelectionRect { Bounds = drawn };

        box.GrowTo(new Rect(100, 100, 400, 200));
        box.GrowTo(new Rect(100, 80, 400, 300));
        Assert.Equal(drawn, box.SourceBounds);

        // Dragged, it reads an area of the same size at its new place.
        box.Bounds = new Rect(150, 90, 400, 300);
        Assert.Equal(new Rect(150, 110, 400, 60), box.SourceBounds);

        // Resized by hand, it reads what it covers.
        box.Bounds = new Rect(150, 90, 420, 300);
        Assert.Equal(box.Bounds, box.SourceBounds);
    }

    [Fact]
    public void ABoxLeftOnTheDesktop_KeepsItsAreaAndTheChosenSize()
    {
        var box = new UserSelectionRect { Bounds = new Rect(100, 100, 400, 60), ChosenFontSize = 20, DisplayFontSize = 20 };
        box.GrowTo(new Rect(100, 100, 400, 200));

        var item = TranslationResultItem.FromSelection(box);

        Assert.Equal(box.Bounds, item.Bounds);
        Assert.Equal(box.SourceBounds, item.SourceBounds);
        Assert.Equal(20, item.ChosenFontSize);
    }

    private static TranslationTextLayoutMetrics Fit(string text, Rect box, double preferred, bool grow = true)
        => TranslationTextLayoutHelper.FitBounds(
            text, box, preferred, TranslationTextLayoutHelper.ReadableFontSize, Screen, Padding, grow, Measure);

    private static string Text(int length) => new('\u7ffb', length);

    private static Size Measure(string text, double fontSize, double width)
    {
        int perLine = double.IsInfinity(width) ? text.Length : Math.Max(1, (int)(width / fontSize));
        int lines = (text.Length + perLine - 1) / perLine;
        return new Size(Math.Min(perLine, text.Length) * fontSize, lines * fontSize * 1.5);
    }
}
