using System;
using System.Collections.Generic;
using System.Text;

namespace GimmeCapture.Services.Translation;

/// <summary>
/// A text cut into pieces the model translates one at a time, and how long an answer each may have. An answer used to
/// stop at 192 tokens whatever the text, about 250 Chinese characters: the rest of a longer one was missing, and
/// nothing said so.
/// </summary>
internal static class TranslationChunks
{
    /// <param name="StartsLine">False for a piece cut out of the middle of a line, which goes on from the one before.</param>
    internal readonly record struct Chunk(string Text, bool StartsLine);

    /// <summary>The most a piece may hold, by <see cref="EstimateTokens"/>, in a context of <paramref name="contextSize"/>.</summary>
    /// <remarks>A fifth: the instructions, the piece and an answer two and a half times as long as it all fit.</remarks>
    public static int BudgetFor(int contextSize) => Math.Clamp(contextSize / 5, 80, 400);

    /// <summary>About how many tokens the text is: one a character in Chinese, Japanese and Korean, else one for three.</summary>
    public static int EstimateTokens(ReadOnlySpan<char> text)
    {
        int wide = 0;
        foreach (char c in text)
        {
            if (c >= '\u2E80')
            {
                wide++;
            }
        }

        return wide + ((text.Length - wide + 2) / 3);
    }

    /// <summary>
    /// Where the answer is cut off, should the model not end it: well past any real translation, as Chinese comes out in
    /// about as many tokens as English, and Japanese or Korean in up to twice as many.
    /// </summary>
    public static int MaxAnswerTokens(string text)
    {
        int length = text.Trim().Length;
        return length == 0 ? 48 : Math.Max(Math.Clamp(length * 4, 24, 192), EstimateTokens(text) * 5 / 2);
    }

    public static List<Chunk> Split(string text, int budget)
    {
        var chunks = new List<Chunk>();
        if (EstimateTokens(text) <= budget)
        {
            chunks.Add(new Chunk(text, true));
            return chunks;
        }

        var pending = new StringBuilder();
        void Flush()
        {
            if (pending.Length > 0)
            {
                chunks.Add(new Chunk(pending.ToString(), true));
                pending.Clear();
            }
        }

        foreach (string line in text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (EstimateTokens(line) > budget)
            {
                Flush();
                SplitLine(line, budget, chunks);
                continue;
            }

            if (pending.Length > 0 && EstimateTokens(pending.ToString()) + EstimateTokens(line) > budget)
            {
                Flush();
            }

            if (pending.Length > 0)
            {
                pending.Append('\n');
            }

            pending.Append(line);
        }

        Flush();
        return chunks;
    }

    // At the last end of a sentence that fits, else at the last space, else in the middle of a word.
    private static void SplitLine(string line, int budget, List<Chunk> chunks)
    {
        bool startsLine = true;
        string rest = line.Trim();
        while (EstimateTokens(rest) > budget)
        {
            int fits = 0, sentence = 0, space = 0;
            while (fits < rest.Length && EstimateTokens(rest.AsSpan(0, fits + 1)) <= budget)
            {
                char c = rest[fits++];
                if (c is '。' or '！' or '？' || (c is '.' or '!' or '?' && fits < rest.Length && rest[fits] == ' '))
                {
                    sentence = fits;
                }
                else if (c == ' ')
                {
                    space = fits;
                }
            }

            int cut = sentence > 0 ? sentence : space > 0 ? space : fits;
            chunks.Add(new Chunk(rest[..cut].TrimEnd(), startsLine));
            startsLine = false;
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            chunks.Add(new Chunk(rest, startsLine));
        }
    }
}
