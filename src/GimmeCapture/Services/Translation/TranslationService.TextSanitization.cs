using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using Avalonia;
using GimmeCapture.Models;
using GimmeCapture.Services.Core.Interfaces;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.OCR;
using GimmeCapture.Services.Translation;
using SkiaSharp;
using SKRectI = SkiaSharp.SKRectI;

namespace GimmeCapture.Services.Translation;

// Pure, stateless text sanitization / validation helpers for translation output.
// Split out of TranslationService.cs (god class reduction) — no behavior change.
public partial class TranslationService
{
    internal static bool IsTranslationAcceptableCore(string original, string translated, TranslationLanguage target)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return false;
        }

        string trimmed = translated.Trim();
        if (IsObviousPromptOrControlText(trimmed) || LooksLikeTranslationMetaOrAssistantReply(original, trimmed, target))
        {
            return false;
        }

        if (LooksLikeRunawayRepetition(original, trimmed))
        {
            return false;
        }

        if (HasUnexpectedTranslationLineCount(original, trimmed))
        {
            return false;
        }

        string normalizedOriginal = NormalizeTranslationComparisonText(original);
        string normalizedTranslated = NormalizeTranslationComparisonText(trimmed);
        if (normalizedTranslated.Length >= 4
            && string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal))
        {
            return false;
        }

        return target switch
        {
            TranslationLanguage.English => ContainsLatinLetter(trimmed),
            TranslationLanguage.Korean => ContainsHangul(trimmed),
            TranslationLanguage.Japanese => IsJapaneseTranslationAcceptableCore(original, trimmed, normalizedOriginal, normalizedTranslated),
            TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese => IsChineseTranslationAcceptable(original, trimmed, normalizedOriginal, normalizedTranslated),
            _ => true
        };
    }

    internal static string SanitizeTranslationCandidateCore(string original, string translated, TranslationLanguage target)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return string.Empty;
        }

        string normalizedOriginal = NormalizeTranslationComparisonText(original);
        string[] rawLines = translated.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();
        foreach (var rawLine in rawLines)
        {
            string line = SanitizeTranslationCandidateLine(original, rawLine, target);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string normalizedLine = NormalizeTranslationComparisonText(line);
            if (normalizedLine.Length == 0 || !seen.Add(normalizedLine))
            {
                continue;
            }

            candidates.Add(line);
        }

        if (candidates.Count == 0)
        {
            return string.Empty;
        }

        if (candidates.Count > 1)
        {
            candidates.RemoveAll(line =>
            {
                string normalized = NormalizeTranslationComparisonText(line);
                return normalized.Length >= 4
                    && string.Equals(normalized, normalizedOriginal, StringComparison.Ordinal);
            });
        }

        if (candidates.Count == 0)
        {
            return string.Empty;
        }

        var targetPreferred = SelectTargetPreferredLines(candidates, original, target);
        if (targetPreferred.Count > 0)
        {
            candidates = targetPreferred;
        }
        else
        {
            var strippedCandidates = StripSourceLanguageArtifacts(candidates, original, target);
            if (strippedCandidates.Count > 0)
            {
                var strippedPreferred = SelectTargetPreferredLines(strippedCandidates, original, target);
                candidates = strippedPreferred.Count > 0 ? strippedPreferred : strippedCandidates;
            }
        }

        return string.Join(Environment.NewLine, candidates).Trim();
    }

    private static string SanitizeTranslationCandidateLine(string original, string line, TranslationLanguage target)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        string cleaned = CollapseRepeatedTranslationArtifacts(original, line.Trim());
        cleaned = StripRomanizedGlosses(original, cleaned);
        cleaned = TrimTranslationArtifacts(cleaned);
        if (IsObviousPromptOrControlText(cleaned) || LooksLikeTranslationMetaOrAssistantReply(original, cleaned, target))
        {
            return string.Empty;
        }

        return cleaned;
    }

    private static List<string> SelectTargetPreferredLines(List<string> lines, string original, TranslationLanguage target)
    {
        static List<string> KeepWhere(IEnumerable<string> source, Func<string, bool> predicate)
        {
            var kept = source.AsValueEnumerable().Where(predicate).ToList();
            return kept;
        }

        return target switch
        {
            TranslationLanguage.English => KeepWhere(lines, ContainsLatinLetter),
            TranslationLanguage.Korean => KeepWhere(lines, ContainsHangul),
            TranslationLanguage.Japanese => KeepWhere(
                lines,
                line => (ContainsJapaneseKana(line) || ContainsCjk(line)) && !LooksLikeMostlyLatinInstruction(line)),
            TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese when ContainsJapaneseKana(original) =>
                KeepWhere(lines, line => ContainsCjk(line) && !ContainsJapaneseKana(line)),
            TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese when ContainsHangul(original) =>
                KeepWhere(lines, line => ContainsCjk(line) && !ContainsHangul(line)),
            TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese when ContainsLatinLetter(original) =>
                KeepWhere(lines, ContainsCjk),
            _ => new List<string>()
        };
    }

    private static List<string> StripSourceLanguageArtifacts(List<string> lines, string original, TranslationLanguage target)
    {
        bool stripJapanese = target is TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese
            && ContainsJapaneseKana(original);
        bool stripKorean = target is TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese
            && ContainsHangul(original);

        if (!stripJapanese && !stripKorean)
        {
            return new List<string>();
        }

        var stripped = new List<string>(lines.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in lines)
        {
            string cleaned = StripSourceLanguageArtifactsFromLine(line, stripJapanese, stripKorean);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            string normalized = NormalizeTranslationComparisonText(cleaned);
            if (normalized.Length == 0 || !seen.Add(normalized))
            {
                continue;
            }

            stripped.Add(cleaned);
        }

        return stripped;
    }

    private static string StripSourceLanguageArtifactsFromLine(string line, bool stripJapanese, bool stripKorean)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        string cleaned = line.Trim();
        cleaned = RemoveBracketedSourceSegmentsSafe(cleaned, stripJapanese, stripKorean);
        cleaned = StripTrailingSourceSegment(cleaned, stripJapanese, stripKorean);
        return TrimSourceArtifacts(cleaned);
    }

    // Latin letters the original has too, such as "(NVENC)" or ": report.pdf", are part of the text and not a gloss.
    private static string StripRomanizedGlosses(string original, string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        if (!ContainsCjk(line) && !ContainsHangul(line))
        {
            return line.Trim();
        }

        string cleaned = line.Trim();
        string normalizedOriginal = NormalizeTranslationComparisonText(original);
        cleaned = RemoveBracketedLatinGlossSegments(cleaned, normalizedOriginal);
        cleaned = StripTrailingLatinGlossSegment(cleaned, normalizedOriginal);
        return TrimTranslationArtifacts(cleaned);
    }

    private static string RemoveBracketedLatinGlossSegments(string value, string normalizedOriginal)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        ReadOnlySpan<(char Open, char Close)> brackets =
        [
            ('(', ')'),
            ('\uFF08', '\uFF09'),
            ('[', ']'),
            ('\uFF3B', '\uFF3D'),
            ('{', '}'),
            ('\uFF5B', '\uFF5D')
        ];

        string result = value;
        foreach (var (open, close) in brackets)
        {
            int searchStart = 0;
            while (searchStart < result.Length)
            {
                int start = result.IndexOf(open, searchStart);
                if (start < 0)
                {
                    break;
                }

                int end = result.IndexOf(close, start + 1);
                if (end < 0)
                {
                    break;
                }

                string inner = result.Substring(start + 1, end - start - 1);
                if (!ContainsLatinLetter(inner) || ContainsCjk(inner) || ContainsHangul(inner)
                    || IsInOriginal(inner, normalizedOriginal))
                {
                    searchStart = end + 1;
                    continue;
                }

                string left = result[..start].TrimEnd();
                string right = result[(end + 1)..].TrimStart();
                result = left.Length > 0 && right.Length > 0
                    ? $"{left} {right}"
                    : left + right;
                searchStart = 0;
            }
        }

        return result;
    }

    private static string StripTrailingLatinGlossSegment(string value, string normalizedOriginal)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string[] separators =
        [
            " - ",
            " / ",
            " | ",
            ":",
            "/",
            "|"
        ];

        foreach (var separator in separators)
        {
            int index = value.LastIndexOf(separator, StringComparison.Ordinal);
            if (index <= 0 || index + separator.Length >= value.Length)
            {
                continue;
            }

            string left = value[..index].TrimEnd();
            string right = value[(index + separator.Length)..].TrimStart();
            if (left.Length == 0 || right.Length == 0)
            {
                continue;
            }

            if ((ContainsCjk(left) || ContainsHangul(left))
                && ContainsLatinLetter(right)
                && !ContainsCjk(right)
                && !ContainsHangul(right)
                && !IsInOriginal(right, normalizedOriginal))
            {
                return left;
            }
        }

        return value;
    }

    private static bool IsInOriginal(string segment, string normalizedOriginal) =>
        normalizedOriginal.Contains(NormalizeTranslationComparisonText(segment), StringComparison.Ordinal);

    private static string TrimTranslationArtifacts(string value)
    {
        return value.Trim().Trim(
            ' ',
            '\t',
            '-',
            '/',
            '|',
            ':',
            ',',
            ';',
            '\u3001',
            '\u3002',
            '\uFF0C',
            '\uFF1B',
            '\uFF1A');
    }

    private static bool LooksLikeMostlyLatinInstruction(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = NormalizeTranslationComparisonText(value);
        if (normalized.Length == 0)
        {
            return false;
        }

        int latinCount = 0;
        foreach (char c in normalized)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
            {
                latinCount++;
            }
        }

        return latinCount >= Math.Max(8, normalized.Length / 2);
    }

    private static bool HasUnexpectedTranslationLineCount(string original, string translated)
    {
        string[] originalLines = original.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] translatedLines = translated.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (originalLines.Length == 0 || translatedLines.Length == 0)
        {
            return false;
        }

        if (originalLines.Length == 1)
        {
            return translatedLines.Length > 1;
        }

        return translatedLines.Length > Math.Max(originalLines.Length + 1, originalLines.Length * 2);
    }

    private static bool LooksLikeTranslationMetaOrAssistantReply(string original, string line, TranslationLanguage target)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmed = line.Trim();
        string normalized = NormalizeTranslationComparisonText(trimmed);
        string[] extraGenericMarkers =
        [
            "thetranslationis",
            "translationonly",
            "\u4ee5\u4e0b\u662f\u7ffb\u8b6f",
            "\u7ffb\u8b6f\u5982\u4e0b",
            "\u4ee5\u4e0b\u304c\u7ffb\u8a33",
            "\u7ffb\u8a33\u7d50\u679c"
        ];

        foreach (string marker in extraGenericMarkers)
        {
            if (normalized.Contains(NormalizeTranslationComparisonText(marker), StringComparison.Ordinal))
            {
                return true;
            }
        }

        string[] genericMarkers =
        [
            "translationresult",
            "translatedtext",
            "hereisthetranslation",
            "followingtranslation",
            "以下是翻譯",
            "以下是翻译",
            "翻譯如下",
            "翻译如下",
            "日本語訳",
            "翻訳結果",
            "以下の通り",
            "以下は",
            "以下を"
        ];

        foreach (string marker in genericMarkers)
        {
            if (normalized.Contains(NormalizeTranslationComparisonText(marker), StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Words any text can have, so they mark a comment of the model's own only as a label the original has none of.
        // Looked for anywhere, "note" threw out every translation with Notepad in it.
        ReadOnlySpan<string> labels = ["summary", "note", "説明", "解説"];
        if (original.AsSpan().IndexOfAny(':', '：') < 0)
        {
            foreach (string label in labels)
            {
                if (trimmed.StartsWith(label, StringComparison.OrdinalIgnoreCase)
                    && trimmed.AsSpan(label.Length).TrimStart() is [':' or '：', ..])
                {
                    return true;
                }
            }
        }

        if (target != TranslationLanguage.Japanese)
        {
            return false;
        }

        string[] explicitJapaneseAssistantMarkers =
        [
            "\u627f\u77e5\u3044\u305f\u3057\u307e\u3057\u305f",
            "\u304b\u3057\u3053\u307e\u308a\u307e\u3057\u305f",
            "\u7533\u3057\u8a33\u3054\u3056\u3044\u307e\u305b\u3093",
            "\u78ba\u8a8d\u3055\u305b\u3066\u3044\u305f\u3060\u304d\u307e\u3059",
            "\u304a\u8abf\u3079\u3044\u305f\u3057\u307e\u3059",
            "\u304a\u77e5\u3089\u305b\u304f\u3060\u3055\u3044",
            "\u3082\u3057\u53ef\u80fd\u3067\u3042\u308c\u3070",
            "\u304a\u624b\u6570\u3067\u3059\u304c",
            "\u304a\u554f\u3044\u5408\u308f\u305b",
            "\u3054\u9023\u7d61\u304f\u3060\u3055\u3044",
            "\u3054\u78ba\u8a8d\u304f\u3060\u3055\u3044",
            "\u3044\u305f\u3060\u3051\u307e\u3059\u304b"
        ];

        foreach (string marker in explicitJapaneseAssistantMarkers)
        {
            if (normalized.Contains(NormalizeTranslationComparisonText(marker), StringComparison.Ordinal))
            {
                return true;
            }
        }

        string[] japaneseAssistantMarkers =
        [
            "承知いたしました",
            "申し訳ございません",
            "お調べいたします",
            "確認させていただきます",
            "もし可能であれば",
            "お客様",
            "ご提示",
            "させていただきます",
            "大変申し訳",
            "ご連絡ください"
        ];

        foreach (string marker in japaneseAssistantMarkers)
        {
            if (trimmed.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string RemoveBracketedSourceSegmentsSafe(string value, bool stripJapanese, bool stripKorean)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        ReadOnlySpan<(char Open, char Close)> brackets =
        [
            ('(', ')'),
            ('\uFF08', '\uFF09'),
            ('[', ']'),
            ('\uFF3B', '\uFF3D'),
            ('{', '}'),
            ('\uFF5B', '\uFF5D'),
            ('\u300C', '\u300D'),
            ('\u300E', '\u300F'),
            ('\u3010', '\u3011'),
            ('\u3008', '\u3009'),
            ('\u300A', '\u300B')
        ];

        string result = value;
        foreach (var (open, close) in brackets)
        {
            int searchStart = 0;
            while (searchStart < result.Length)
            {
                int start = result.IndexOf(open, searchStart);
                if (start < 0)
                {
                    break;
                }

                int end = result.IndexOf(close, start + 1);
                if (end < 0)
                {
                    break;
                }

                string inner = result.Substring(start + 1, end - start - 1);
                if (!ContainsSourceScript(inner, stripJapanese, stripKorean))
                {
                    searchStart = end + 1;
                    continue;
                }

                string left = result[..start].TrimEnd();
                string right = result[(end + 1)..].TrimStart();
                result = left.Length > 0 && right.Length > 0
                    ? $"{left} {right}"
                    : left + right;
                searchStart = 0;
            }
        }

        return result;
    }

    private static string RemoveBracketedSourceSegments(string value, bool stripJapanese, bool stripKorean)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        ReadOnlySpan<(char Open, char Close)> brackets =
        [
            ('(', ')'),
            ('（', '）'),
            ('[', ']'),
            ('［', '］'),
            ('{', '}'),
            ('｛', '｝'),
            ('「', '」'),
            ('『', '』'),
            ('【', '】'),
            ('〈', '〉'),
            ('《', '》')
        ];

        string result = value;
        foreach (var (open, close) in brackets)
        {
            int searchStart = 0;
            while (searchStart < result.Length)
            {
                int start = result.IndexOf(open, searchStart);
                if (start < 0)
                {
                    break;
                }

                int end = result.IndexOf(close, start + 1);
                if (end < 0)
                {
                    break;
                }

                string inner = result.Substring(start + 1, end - start - 1);
                if (!ContainsSourceScript(inner, stripJapanese, stripKorean))
                {
                    searchStart = end + 1;
                    continue;
                }

                string left = result[..start].TrimEnd();
                string right = result[(end + 1)..].TrimStart();
                result = left.Length > 0 && right.Length > 0
                    ? $"{left} {right}"
                    : left + right;
                searchStart = 0;
            }
        }

        return result;
    }

    private static string StripTrailingSourceSegment(string value, bool stripJapanese, bool stripKorean)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string[] separators =
        [
            " - ",
            " – ",
            " — ",
            " / ",
            " | ",
            "：",
            ":",
            "/",
            "|"
        ];

        foreach (var separator in separators)
        {
            int index = value.LastIndexOf(separator, StringComparison.Ordinal);
            if (index <= 0 || index + separator.Length >= value.Length)
            {
                continue;
            }

            string left = value[..index].TrimEnd();
            string right = value[(index + separator.Length)..].TrimStart();
            if (left.Length == 0 || right.Length == 0)
            {
                continue;
            }

            if (ContainsSourceScript(right, stripJapanese, stripKorean)
                && ContainsCjk(left)
                && !ContainsSourceScript(left, stripJapanese, stripKorean))
            {
                return left;
            }
        }

        return value;
    }

    private static string TrimSourceArtifacts(string value)
    {
        return value.Trim().Trim(
            ' ',
            '\t',
            '-',
            '–',
            '—',
            '/',
            '|',
            ':',
            '：',
            '・',
            '･',
            '、',
            '，',
            ',',
            ';',
            '；');
    }

    private static string CollapseRepeatedTranslationArtifacts(string original, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        string normalizedOriginal = NormalizeTranslationComparisonText(original);
        string collapsed = TryCollapseRepeatedTokenCycle(TokenizeTranslationValue(trimmed), normalizedOriginal);
        return string.IsNullOrWhiteSpace(collapsed) ? trimmed : collapsed;
    }

    private static bool LooksLikeRunawayRepetition(string original, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        if (trimmed.Length <= Math.Max(24, original.Length * 4))
        {
            return false;
        }

        string[] tokens = TokenizeTranslationValue(trimmed);
        if (tokens.Length < 6)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(TryCollapseRepeatedTokenCycle(tokens, NormalizeTranslationComparisonText(original))))
        {
            return true;
        }

        int uniqueCount = new HashSet<string>(tokens, StringComparer.OrdinalIgnoreCase).Count;
        return uniqueCount <= 3 && tokens.Length >= uniqueCount * 4;
    }

    private static string[] TokenizeTranslationValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        return Array.FindAll(
            System.Text.RegularExpressions.Regex.Split(value.Trim(), @"[\s,\u3001\uFF0C;\uFF1B/|]+"),
            static token => !string.IsNullOrWhiteSpace(token));
    }

    private static string TryCollapseRepeatedTokenCycle(string[] tokens, string normalizedOriginal)
    {
        if (tokens.Length < 4)
        {
            return string.Empty;
        }

        for (int cycleLength = 1; cycleLength <= Math.Min(4, tokens.Length / 2); cycleLength++)
        {
            if (!IsMostlyRepeatedTokenCycle(tokens, cycleLength))
            {
                continue;
            }

            var cycleTokens = new List<string>(cycleLength);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < cycleLength && i < tokens.Length; i++)
            {
                if (seen.Add(tokens[i]))
                {
                    cycleTokens.Add(tokens[i]);
                }
            }

            foreach (string token in cycleTokens)
            {
                if (!string.IsNullOrWhiteSpace(normalizedOriginal)
                    && string.Equals(NormalizeTranslationComparisonText(token), normalizedOriginal, StringComparison.Ordinal))
                {
                    return token.Trim();
                }
            }

            return string.Join("\u3001", cycleTokens).Trim();
        }

        return string.Empty;
    }

    private static bool IsMostlyRepeatedTokenCycle(string[] tokens, int cycleLength)
    {
        if (tokens.Length < (cycleLength * 2) + 1)
        {
            return false;
        }

        int comparisons = 0;
        int matches = 0;
        for (int i = cycleLength; i < tokens.Length; i++)
        {
            comparisons++;
            if (string.Equals(tokens[i], tokens[i % cycleLength], StringComparison.Ordinal))
            {
                matches++;
            }
        }

        return comparisons > 0 && matches * 5 >= comparisons * 4;
    }

    internal static bool IsJapaneseTranslationAcceptableCore(
        string original,
        string translated,
        string normalizedOriginal,
        string normalizedTranslated)
    {
        if (LooksLikeMostlyLatinInstruction(translated))
        {
            return false;
        }

        if (ContainsJapaneseKana(translated))
        {
            return true;
        }

        if (string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal))
        {
            return false;
        }

        if (ContainsJapaneseKana(original))
        {
            return ContainsCjk(translated);
        }

        if (ContainsLatinLetter(original) || ContainsHangul(original))
        {
            return ContainsCjk(translated);
        }

        if (ContainsCjk(original))
        {
            if (!ContainsCjk(translated))
            {
                return false;
            }

            if (CountMeaningfulChars(original) > 4 && !ContainsJapaneseKana(translated))
            {
                return false;
            }

            return true;
        }

        return ContainsCjk(translated);
    }

    internal static string TryPromoteBestEffortTranslationCore(string original, string translated, TranslationLanguage target)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return string.Empty;
        }

        string trimmed = translated.Trim();
        if (IsObviousPromptOrControlText(trimmed) || LooksLikeTranslationMetaOrAssistantReply(original, trimmed, target))
        {
            return string.Empty;
        }

        string normalizedOriginal = NormalizeTranslationComparisonText(original);
        string normalizedTranslated = NormalizeTranslationComparisonText(trimmed);
        if (normalizedTranslated.Length == 0
            || string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        if (trimmed.Length > Math.Max(80, original.Length * 6))
        {
            return string.Empty;
        }

        if (LooksLikeRunawayRepetition(original, trimmed))
        {
            return string.Empty;
        }

        if (HasUnexpectedTranslationLineCount(original, trimmed))
        {
            return string.Empty;
        }

        return target switch
        {
            TranslationLanguage.TraditionalChinese or TranslationLanguage.SimplifiedChinese =>
                ContainsCjk(trimmed) ? trimmed : string.Empty,
            TranslationLanguage.Japanese =>
                IsJapaneseTranslationAcceptableCore(original, trimmed, normalizedOriginal, normalizedTranslated)
                    ? trimmed
                    : string.Empty,
            TranslationLanguage.Korean =>
                ContainsHangul(trimmed) ? trimmed : string.Empty,
            TranslationLanguage.English =>
                ContainsLatinLetter(trimmed) ? trimmed : string.Empty,
            _ => trimmed
        };
    }

    private static bool ContainsSourceScript(string text, bool stripJapanese, bool stripKorean)
    {
        return (stripJapanese && ContainsJapaneseKana(text))
            || (stripKorean && ContainsHangul(text));
    }

    private static bool IsObviousPromptOrControlText(string text)
    {
        string trimmed = text.Trim();
        string normalized = NormalizeTranslationComparisonText(trimmed);
        return trimmed.StartsWith("User:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Assistant:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Input:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Output:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("System:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("翻譯:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("翻訳:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("譯文:", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Translate the following", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Translate into", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Translate to", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("target language is", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("translatethefollowing", StringComparison.Ordinal)
            || normalized.Contains("translateinto", StringComparison.Ordinal)
            || normalized.Contains("translateto", StringComparison.Ordinal)
            || normalized.Contains("thetargetlanguageis", StringComparison.Ordinal)
            || normalized.Contains("targetlanguageis", StringComparison.Ordinal)
            || trimmed.Contains("Output ONLY", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("No explanations", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("No markdown", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("No json", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("翻訳してください", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTranslationComparisonText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (!char.IsWhiteSpace(c) && !char.IsPunctuation(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString().Trim();
    }

    private static bool IsChineseTranslationAcceptable(string original, string translated, string normalizedOriginal, string normalizedTranslated)
    {
        if (ContainsJapaneseKana(original))
        {
            return ContainsCjk(translated)
                && !ContainsJapaneseKana(translated)
                && !string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal);
        }

        if (ContainsHangul(original))
        {
            return ContainsCjk(translated)
                && !ContainsHangul(translated)
                && !string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal);
        }

        if (ContainsLatinLetter(original))
        {
            return ContainsCjk(translated);
        }

        return ContainsCjk(translated)
            || !string.Equals(normalizedOriginal, normalizedTranslated, StringComparison.Ordinal);
    }

    private static bool ContainsLatinLetter(string text) =>
        text.AsValueEnumerable().Any(static c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'));

    private static bool ContainsHangul(string text) =>
        text.AsValueEnumerable().Any(static c => c >= '\uAC00' && c <= '\uD7AF');

    private static bool ContainsCjk(string text) =>
        text.AsValueEnumerable().Any(static c => c >= '\u4E00' && c <= '\u9FFF');

    private static int CountMeaningfulChars(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        int count = 0;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c)
                || (c >= '\u4E00' && c <= '\u9FFF')
                || (c >= '\u3040' && c <= '\u30FF')
                || (c >= '\uAC00' && c <= '\uD7AF'))
            {
                count++;
            }
        }

        return count;
    }
}
