using System;
using System.Linq;
using Avalonia;
using GimmeCapture.Services.Core.Rendering;
using SkiaSharp;

namespace GimmeCapture.Tests.Rendering;

/// <summary>
/// Translated text in copied, saved and pinned pictures. Lines broke only at spaces, so a Chinese or Japanese paragraph
/// stayed one line that ran out of its box and across the picture. The width of a text here is its number of characters.
/// </summary>
public class TranslationBoxRendererTests
{
    private static float Length(string text) => text.Length;

    [Fact]
    public void Chinese_BreaksBetweenCharacters()
        => Assert.Equal(["一二三四", "五六七八", "九"], TranslationBoxRenderer.Wrap("一二三四五六七八九", 4, Length));

    [Fact]
    public void PunctuationStaysWithItsCharacter()
    {
        Assert.Equal(["一二三", "四，五六"], TranslationBoxRenderer.Wrap("一二三四，五六", 4, Length));
        Assert.Equal(["一二三", "「四」五"], TranslationBoxRenderer.Wrap("一二三「四」五", 4, Length));
    }

    [Fact]
    public void English_BreaksAtSpaces()
        => Assert.Equal(["The quick", "brown fox"], TranslationBoxRenderer.Wrap("The quick brown fox", 10, Length));

    [Fact]
    public void AWordWiderThanTheBox_IsCut()
        => Assert.Equal(["abcd", "efgh", "ij"], TranslationBoxRenderer.Wrap("abcdefghij", 4, Length));

    [Fact]
    public void MixedText_KeepsWordsWhole()
        => Assert.Equal(["請重新啟動", "Windows 後", "再試"], TranslationBoxRenderer.Wrap("請重新啟動 Windows 後再試", 9, Length));

    [Fact]
    public void LineBreaksInTheText_AreKept()
        => Assert.Equal(["一", "", "二"], TranslationBoxRenderer.Wrap("一\r\n\r\n二", 10, Length));

    [Fact]
    public void NothingIsDrawnOutsideTheBox()
    {
        using var bitmap = new SKBitmap(400, 200);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            TranslationBoxRenderer.Draw(
                canvas, new Rect(20, 20, 120, 60), string.Concat(Enumerable.Repeat("這項更新改善了穩定性。", 12)), 20, 1f);
        }

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (x < 20 || x >= 140 || y < 20 || y >= 80)
                {
                    Assert.True(bitmap.GetPixel(x, y) == SKColors.Red, $"Drawn at {x},{y}, outside the box.");
                }
            }
        }
    }
}
