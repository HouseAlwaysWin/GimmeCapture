using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Avalonia;
using SkiaSharp;

namespace GimmeCapture.Services.Core.Rendering;

/// <summary>
/// Draws a translation box into a captured picture, for copying, saving and pinning, the way the overlay shows it.
/// </summary>
internal static class TranslationBoxRenderer
{
    private const float CornerRadius = 4.0f;
    private const float HorizontalPadding = 7.0f;
    private const float VerticalPadding = 5.0f;
    private const float LineHeight = 1.42f;
    private const float SmallestFontSize = 6.0f;

    /// <summary>The mark that lengthens the kana before it, which is a letter to Unicode.</summary>
    private const char ProlongedSoundMark = '\u30fc';

    public static void Draw(SKCanvas canvas, Rect bounds, string text, double fontSize, float scale)
    {
        var box = new SKRect(
            (float)bounds.X * scale, (float)bounds.Y * scale, (float)bounds.Right * scale, (float)bounds.Bottom * scale);
        using var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawRoundRect(box, CornerRadius * scale, CornerRadius * scale, fill);

        float width = box.Width - (HorizontalPadding * 2 * scale);
        float height = box.Height - (VerticalPadding * 2 * scale);

        // Cached and shared: only the SKFont is disposed.
        using var font = new SKFont(TypefaceFor(text), (float)fontSize * scale);
        var lines = Wrap(text, width, s => font.MeasureText(s));

        // The overlay's box scrolls when it cannot hold its text; a picture cannot, so there the text gets smaller.
        while (lines.Count * font.Size * LineHeight > height + (2 * scale) && font.Size > SmallestFontSize * scale)
        {
            font.Size = Math.Max(SmallestFontSize * scale, font.Size - (0.5f * scale));
            lines = Wrap(text, width, s => font.MeasureText(s));
        }

        float lineHeight = font.Size * LineHeight;
        float top = box.Top + (VerticalPadding * scale) + Math.Max(0, (height - (lines.Count * lineHeight)) / 2);
        var metrics = font.Metrics;
        float baseline = top + ((lineHeight - (metrics.Descent - metrics.Ascent)) / 2) - metrics.Ascent;

        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.Save();
        canvas.ClipRect(box);
        foreach (string line in lines)
        {
            canvas.DrawText(line, box.Left + (HorizontalPadding * scale), baseline, font, paint);
            baseline += lineHeight;
        }

        canvas.Restore();
    }

    /// <summary>
    /// Breaks the text into lines no wider than <paramref name="maxWidth"/>. Chinese and Japanese break between any two
    /// characters, not only at spaces: a whole paragraph used to stay one line that ran out of its box.
    /// </summary>
    internal static List<string> Wrap(string text, float maxWidth, Func<string, float> measure)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = new StringBuilder();
            float lineWidth = 0;
            foreach (string unit in Units(paragraph))
            {
                float unitWidth = measure(unit);
                if (lineWidth + measure(unit.TrimEnd()) <= maxWidth)
                {
                    line.Append(unit);
                    lineWidth += unitWidth;
                    continue;
                }

                if (line.Length > 0)
                {
                    lines.Add(line.ToString().TrimEnd());
                    line.Clear();
                    lineWidth = 0;
                }

                if (measure(unit.TrimEnd()) <= maxWidth)
                {
                    line.Append(unit);
                    lineWidth = unitWidth;
                    continue;
                }

                // A word or a link wider than the box.
                foreach (string character in Characters(unit))
                {
                    float width = measure(character);
                    if (line.Length > 0 && lineWidth + width > maxWidth)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                        lineWidth = 0;
                    }

                    line.Append(character);
                    lineWidth += width;
                }
            }

            lines.Add(line.ToString().TrimEnd());
        }

        return lines;
    }

    /// <summary>The pieces a line may break between: words with their spaces, and single CJK characters with their punctuation.</summary>
    private static List<string> Units(string paragraph)
    {
        var units = new List<string>();
        var current = new StringBuilder();
        string previous = string.Empty;
        foreach (string character in Characters(paragraph))
        {
            bool canBreak = current.Length > 0
                && !string.IsNullOrWhiteSpace(character)
                && (string.IsNullOrWhiteSpace(previous)
                    || ((IsCjk(character) || IsCjk(previous)) && !MayNotStartALine(character) && !MayNotEndALine(previous)));
            if (canBreak)
            {
                units.Add(current.ToString());
                current.Clear();
            }

            current.Append(character);
            previous = character;
        }

        if (current.Length > 0)
        {
            units.Add(current.ToString());
        }

        return units;
    }

    private static bool MayNotStartALine(string character)
        => CharUnicodeInfo.GetUnicodeCategory(character, 0)
            is UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation
            || character[0] == ProlongedSoundMark;

    private static bool MayNotEndALine(string character)
        => CharUnicodeInfo.GetUnicodeCategory(character, 0)
            is UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation;

    private static IEnumerable<string> Characters(string text)
    {
        var characters = StringInfo.GetTextElementEnumerator(text);
        while (characters.MoveNext())
        {
            yield return characters.GetTextElement();
        }
    }

    /// <summary>Kana, ideographs and their punctuation and full-width forms. Korean breaks at its spaces.</summary>
    private static bool IsCjk(string character)
    {
        int code = char.ConvertToUtf32(character, 0);
        return code is (>= 0x2E80 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF00 and <= 0xFFEF)
            or (>= 0x20000 and <= 0x3FFFF);
    }

    /// <summary>Microsoft JhengHei, or a font that has the first character it lacks (Korean).</summary>
    private static SKTypeface TypefaceFor(string text)
    {
        var typeface = TypefaceCache.Get("Microsoft JhengHei");
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && typeface.GetGlyph(rune.Value) == 0)
            {
                using var match = SKFontManager.Default.MatchCharacter(rune.Value);
                return match != null ? TypefaceCache.Get(match.FamilyName) : typeface;
            }
        }

        return typeface;
    }
}
