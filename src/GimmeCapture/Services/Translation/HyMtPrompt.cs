using System;
using GimmeCapture.Models;

namespace GimmeCapture.Services.Translation;

/// <summary>
/// The prompt and the conversation format of Tencent's Hy-MT translation models (Hy-MT3 1.8B is the default model).
/// </summary>
/// <remarks>
/// Measured on Hy-MT3 1.8B Q4_K_M, 2026-12-23, on 40 short texts, nearly all English or Japanese, into Traditional
/// Chinese. The model card has this prompt in Chinese and in English, and only the Chinese one will do: it came
/// back in Traditional Chinese for all 40 texts, while the English one gave Thai, Korean, Japanese or Burmese for
/// 18 of them, among them "Please save your work before closing the application.".
/// </remarks>
internal static class HyMtPrompt
{
    private const string UserMark = "<｜hy_User｜>";

    /// <summary>Whether the model file is one of the family. Its GGUF names the architecture only, which others share.</summary>
    public static bool IsHyMtModel(string? modelPath) =>
        System.IO.Path.GetFileName(modelPath)?.Contains("hy-mt", StringComparison.OrdinalIgnoreCase) ?? false;

    public static string Build(string text, TranslationLanguage target) =>
        Wrap($"将以下文本翻译为{NameOf(target)}，注意只需要输出翻译后的结果，不要额外解释：\n\n"
            + text.Trim().Replace("\r\n", "\n", StringComparison.Ordinal));

    /// <summary>Whether <paramref name="chatTemplate"/> is this format, which every Hunyuan model with these marks has.</summary>
    public static bool IsHunyuanTemplate(string chatTemplate) => chatTemplate.Contains(UserMark, StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="prompt"/> as the user's one turn, with the assistant's opened after it. llama.cpp, as LLamaSharp 0.30
    /// has it, takes this template for an older Hunyuan one: it put the user's mark after the text and opened no turn for
    /// the assistant. The first mark is written out because these files tell llama.cpp not to add one.
    /// </summary>
    public static string Wrap(string prompt) => $"<｜hy_begin▁of▁sentence｜>{UserMark}{prompt}<｜hy_Assistant｜>";

    private static string NameOf(TranslationLanguage language) => language switch
    {
        TranslationLanguage.SimplifiedChinese => "简体中文",
        TranslationLanguage.English => "英语",
        TranslationLanguage.Japanese => "日语",
        TranslationLanguage.Korean => "韩语",
        _ => "繁体中文",
    };
}
