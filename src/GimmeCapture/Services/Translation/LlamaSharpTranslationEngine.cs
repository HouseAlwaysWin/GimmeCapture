using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Models;
using GimmeCapture.Services.Core.AI;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.Core.Interfaces;
using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Sampling;

namespace GimmeCapture.Services.Translation;

public sealed class LlamaSharpTranslationEngine : ITranslationModelEngine
{
    private const string TranslationPromptCacheVersion = "prompt-v9";
    private const string TranslationEndMarker = "<<END_TRANSLATION>>";

    /// <summary>
    /// How long the model stays loaded after its last use. The app keeps one engine for the whole run, and the end of
    /// a translate press no longer frees the model, so this countdown is what gives the memory back. It was two minutes,
    /// as for OCR's sessions: reading something with a text to translate every few minutes loaded the 1.3 GB model again
    /// each time. An idle trim can now run while the model is loaded, which costs the model nothing: a trim collects the
    /// managed heap, and takes no memory still in use away (<see cref="ProcessMemoryTrimService.CanReturnFreedMemory"/>).
    /// </summary>
    internal static readonly TimeSpan UnloadIdleDelay = TimeSpan.FromMinutes(10);

    public TranslationEngine EngineType => TranslationEngine.LlamaSharp;

    private readonly AIResourceService _aiResourceService;
    private readonly IAppSettingsService _settingsService;
    private readonly ITranslationCache _cache;

    private LLamaWeights? _weights;
    private ModelParams? _modelParams;
    private StatelessExecutor? _executor;
    // Generates every request that fits on a context kept while the model is loaded; _executor takes the rest.
    private LlamaKeptContextGenerator? _generator;
    private string? _loadedModelPath;
    // The loaded model's own chat template, read from its GGUF metadata when it loads. Kept as a string so building a
    // prompt never touches the native model, which the idle unloader can free outside the inference lock.
    private string? _chatTemplate;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly SemaphoreSlim _inferLock = new(1, 1);
    private volatile bool _disposed;
    // Unload the (multi-GB) GGUF weights after they've gone unused for UnloadIdleDelay, so leaving the app idle
    // doesn't hold RAM/VRAM. A subsequent translation transparently reloads.
    private readonly IdleReleaseScheduler _idleUnload;

    public bool IsModelLoaded => _executor != null && _weights != null;

    private int ContextSize => Math.Clamp(_settingsService.Settings.LlamaContextSize, 512, 8192);

    public LlamaSharpTranslationEngine(
        AIResourceService aiResourceService,
        IAppSettingsService settingsService,
        ITranslationCache cache)
    {
        _aiResourceService = aiResourceService ?? throw new ArgumentNullException(nameof(aiResourceService));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _idleUnload = new IdleReleaseScheduler(UnloadIdleDelay, ReleaseIdleModel);
    }

    public Task PreloadAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        // A model no translation ends up needing is then freed like an idle one.
        NoteModelUse();
        return EnsureLoadedAsync(ct);
    }

    /// <summary>
    /// Restarts the idle countdown, and counts as activity for the process's idle trim. Called as a use starts and
    /// again as a load or a generation lets go of the model: the unloader leaves a model in use alone, so a use longer
    /// than the idle delay would otherwise leave it loaded with no countdown left. With every use reported at both
    /// ends, no idle trim runs, and pauses it, while one is going on.
    /// </summary>
    private void NoteModelUse()
    {
        ProcessMemoryTrimService.NotifyActivity("translation");
        _idleUnload.NotifyUse();
    }

    public async Task<string> TranslateAsync(
        string text,
        OCRLanguage sourceLang,
        TranslationLanguage targetLang,
        CancellationToken ct = default,
        Action<string>? onPartial = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // A disposed engine must not quietly load a multi-GB model again that nothing will ever free.
        ObjectDisposedException.ThrowIf(_disposed, this);

        // With the model's file, so that a text translated again after picking another model is translated by that one.
        string modelFile = System.IO.Path.GetFileName(_aiResourceService.GetSelectedLlamaModelPath());
        var cacheKey = $"{TranslationPromptCacheVersion}|{modelFile}|{_cache.BuildKey(EngineType, sourceLang, targetLang, text)}";
        if (_cache.TryGet(cacheKey, out var cached))
        {
            return cached;
        }

        NoteModelUse();
        await EnsureLoadedAsync(ct);
        if (_executor == null)
        {
            return string.Empty;
        }

        var chunks = TranslationChunks.Split(text, TranslationChunks.BudgetFor(ContextSize));
        string result;
        if (chunks.Count == 1)
        {
            result = await TranslateChunkAsync(text, sourceLang, targetLang, ct, onPartial);
        }
        else
        {
            var joined = new StringBuilder();
            foreach (var chunk in chunks)
            {
                string before = joined.Length == 0 ? string.Empty : joined + Between(chunk.StartsLine, targetLang);
                string translated = await TranslateChunkAsync(
                    chunk.Text, sourceLang, targetLang, ct, onPartial == null ? null : part => onPartial(before + part));
                if (string.IsNullOrWhiteSpace(translated))
                {
                    // Part of a text missing with nothing to say so is worse than none: the caller then falls back.
                    return string.Empty;
                }

                joined.Clear().Append(before).Append(translated);
            }

            result = joined.ToString();
        }

        if (ShouldCacheTranslation(text, result, targetLang))
        {
            _cache.Set(cacheKey, result);
        }

        return result;
    }

    private static string Between(bool startsLine, TranslationLanguage targetLang) =>
        startsLine ? "\n" : targetLang is TranslationLanguage.English or TranslationLanguage.Korean ? " " : string.Empty;

    private async Task<string> TranslateChunkAsync(
        string text,
        OCRLanguage sourceLang,
        TranslationLanguage targetLang,
        CancellationToken ct,
        Action<string>? onPartial)
    {
        string targetLangName = GetTargetLanguageName(targetLang);
        string sourceLangName = ResolveSourceLanguageForPrompt(text, sourceLang);
        // Hy-MT and TranslateGemma, made for translating, have prompts of their own. Every other model gets the instructions
        // inside its own chat template: handed bare text, an instruction-tuned model continues it rather than following it.
        // Both go by the file that is loaded: a custom model is loaded under a preset's name.
        bool isHyMt = HyMtPrompt.IsHyMtModel(_loadedModelPath);
        bool isTranslationModel = isHyMt || IsTranslateGemmaModel();
        string? chatTemplate = _chatTemplate;
        string prompt = isHyMt
            ? HyMtPrompt.Build(text, targetLang)
            : isTranslationModel
                ? BuildTranslateGemmaPrompt(text, sourceLang, targetLang)
                : ApplyChatTemplate(chatTemplate, BuildTranslationPrompt(text, sourceLangName, targetLangName, targetLang));
        // A translation model writes the translation and nothing else. Any other can think aloud, quote or explain first,
        // which only the finished answer can be cleaned of.
        string result = await TranslateWithPromptAsync(prompt, text, isTranslationModel, ct, isTranslationModel ? onPartial : null);

        if (!isTranslationModel && ShouldRetryWithMinimalPrompt(text, result, targetLang))
        {
            string retryPrompt = ApplyChatTemplate(chatTemplate, BuildMinimalRetryPrompt(text, sourceLangName, targetLangName, targetLang));
            string retried = await TranslateWithPromptAsync(retryPrompt, text, false, ct);
            if (!string.IsNullOrWhiteSpace(retried))
            {
                result = retried;
            }
        }

        return result;
    }

    private async Task<string> TranslateWithPromptAsync(
        string prompt,
        string sourceText,
        bool useGreedySampling,
        CancellationToken ct,
        Action<string>? onPartial = null)
    {
        if (_executor == null)
        {
            return string.Empty;
        }

        var inference = new InferenceParams
        {
            MaxTokens = TranslationChunks.MaxAnswerTokens(sourceText),
            AntiPrompts =
            [
                TranslationEndMarker,
                "<end_of_turn>",
                "<start_of_turn>",
                "\nUser:",
                "\nAssistant:",
                "User:",
                "Assistant:"
            ],
            OverflowStrategy = ContextOverflowStrategy.TruncateAndReprefill,
            SamplingPipeline = useGreedySampling
                ? new GreedySamplingPipeline()
                : new DefaultSamplingPipeline
                {
                    Temperature = 0.10f,
                    TopK = 12,
                    TopP = 0.35f,
                    RepeatPenalty = 1.10f,
                    Seed = 1337,
                    PenalizeNewline = false
                }
        };

        var sb = new StringBuilder();
        var showPart = PartialText.Every(PartialText.Interval, onPartial);
        await _inferLock.WaitAsync(ct);
        try
        {
            // Read under the lock: the idle unloader may have freed the model between loading it and getting here,
            // and nothing can free it while this lock is held.
            var executor = _executor;
            if (executor == null)
            {
                return string.Empty;
            }

            if (_generator is { } generator
                && await generator.TryGenerateAsync(prompt, inference, ct, showPart) is { } generated)
            {
                sb.Append(generated);
                AppLog.Information("Translation.Timings", generator.LastTimings ?? string.Empty);
            }
            else
            {
                await foreach (var token in executor.InferAsync(prompt, inference, ct))
                {
                    sb.Append(token);
                    showPart?.Invoke(sb);
                }
            }
        }
        finally
        {
            _inferLock.Release();

            // Dispose could not free the model while this translation was generating on it; it is done now.
            if (_disposed)
            {
                ReleaseIdleModel();
            }
            else
            {
                NoteModelUse();
            }
        }

        // A generation cancelled between two tokens ends like a finished one, with part of the text. Returned, that part was
        // kept as the translation, and the next press on the same text showed it again.
        ct.ThrowIfCancellationRequested();
        return CleanupTranslationResult(sb.ToString());
    }

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        string modelPath = _aiResourceService.GetSelectedLlamaModelPath();
        if (string.IsNullOrWhiteSpace(modelPath) || !System.IO.File.Exists(modelPath))
        {
            throw new InvalidOperationException("No GGUF model available. Please download one from Translation settings.");
        }

        if (_executor != null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Replacing the model frees the current weights, so no inference may be running on them: take the inference
        // lock first. This used to hold only _loadLock, and switching models while a translation was generating freed
        // the native weights under it — a use-after-free in llama.cpp. Lock order is always _inferLock → _loadLock,
        // the same as TryFreeModel, which every release goes through, so these can never deadlock each other.
        await _inferLock.WaitAsync(ct);
        try
        {
            await _loadLock.WaitAsync(ct);
            try
            {
                await LoadModelHoldingBothLocksAsync(modelPath, ct);
            }
            finally
            {
                _loadLock.Release();
            }
        }
        finally
        {
            _inferLock.Release();

            if (!_disposed)
            {
                NoteModelUse();
            }
        }

        // Disposed while this was loading: Dispose could not free a model that did not exist yet, and nothing will
        // translate with it or unload it now — so free it here rather than leak gigabytes for the rest of the run.
        if (_disposed)
        {
            ReleaseIdleModel();
            ObjectDisposedException.ThrowIf(true, this);
        }
    }

    /// <summary>Caller MUST hold <c>_inferLock</c> then <c>_loadLock</c>: this frees the current weights.</summary>
    private async Task LoadModelHoldingBothLocksAsync(string modelPath, CancellationToken ct)
    {
        if (_executor != null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DisposeModel();

        var settings = _settingsService.Settings;
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)ContextSize,
            GpuLayerCount = Math.Max(0, settings.LlamaGpuLayers)
        };

        try
        {
            var load = Stopwatch.StartNew();
            _weights = await LLamaWeights.LoadFromFileAsync(parameters, ct);
            AppLog.Information(
                "Translation.ModelLoaded", $"{System.IO.Path.GetFileName(modelPath)} in {load.ElapsedMilliseconds} ms");
            _chatTemplate = _weights.Metadata.TryGetValue("tokenizer.chat_template", out string? template)
                && !string.IsNullOrWhiteSpace(template)
                    ? template
                    : null;
            _modelParams = parameters;
            _executor = new StatelessExecutor(_weights, parameters);
            _generator = new LlamaKeptContextGenerator(_weights, parameters);
            _loadedModelPath = modelPath;
        }
        catch (Exception ex) when (ex is TypeInitializationException or RuntimeError)
        {
            throw new InvalidOperationException(
                "Llama backend is not available. Install LLamaSharp.Backend.Cpu (or another matching backend) and ensure native files are present in output.",
                ex);
        }
    }

    private void DisposeModel()
    {
        // The kept context goes before the weights it was built from.
        _generator?.Dispose();
        _generator = null;
        (_executor as IDisposable)?.Dispose();
        _executor = null;
        _modelParams = null;
        _weights?.Dispose();
        _weights = null;
        _chatTemplate = null;
        _loadedModelPath = null;
    }

    /// <summary>
    /// Wraps <paramref name="prompt"/> as a single user turn in <paramref name="chatTemplate"/> and opens the
    /// assistant's turn, so the model answers the instructions instead of continuing them as text. A model without a
    /// template, or with one llama.cpp cannot interpret, gets the bare prompt — what every model got before.
    /// </summary>
    /// <remarks>
    /// Without this, gemma-3-4b-it translated "このボタンを押すと設定が保存されます。" as "保存して閉じる" ("save and close",
    /// still Japanese) and "変更内容は保存されていません。" (not saved) as "保存しました。" (saved). Takes the template string
    /// rather than the model so it can run without one loaded, and so tests can call it.
    /// </remarks>
    internal static string ApplyChatTemplate(string? chatTemplate, string prompt)
    {
        if (string.IsNullOrWhiteSpace(chatTemplate))
        {
            return prompt;
        }

        if (HyMtPrompt.IsHunyuanTemplate(chatTemplate))
        {
            return HyMtPrompt.Wrap(prompt);
        }

        try
        {
            var template = new LLamaTemplate(chatTemplate) { AddAssistant = true };
            template.Add("user", prompt);
            return Encoding.UTF8.GetString(template.Apply());
        }
        catch (Exception ex)
        {
            AppLog.Debug("LlamaSharpTranslation.ChatTemplate", ex);
            return prompt;
        }
    }

    public void ReleaseModel()
    {
        // Never free the native weights out from under a running inference or load. Non-blocking, so turning AI off
        // on the UI thread never sits out a generation or a multi-GB load: the translation or load in flight restarts
        // the idle countdown as it ends, and the countdown frees the model.
        TryFreeModel(TimeSpan.Zero, "llama-released");
    }

    public bool UnloadModel(TimeSpan timeout) => TryFreeModel(timeout, "llama-unloaded");

    // Idle-unload callback: free the weights only if no translation is in flight. One that is restarts the countdown
    // when it ends, so skipping here never leaves the model loaded for good.
    private void ReleaseIdleModel() => TryFreeModel(TimeSpan.Zero, "llama-idle");

    /// <summary>
    /// Frees the weights once nothing translates with them or loads them, waiting up to <paramref name="wait"/> for
    /// that, then asks for a working-set trim. Takes both locks in the usual order, so it cannot race a load or an
    /// inference. False when one still held the model after the wait.
    /// </summary>
    private bool TryFreeModel(TimeSpan wait, string trimReason)
    {
        if (!_inferLock.Wait(wait))
        {
            return false;
        }

        bool released = false;
        try
        {
            // Loads take _inferLock first, so with it held this lock is free; the wait is only a guard.
            if (!_loadLock.Wait(wait))
            {
                return false;
            }

            try
            {
                _idleUnload.Cancel();
                released = IsModelLoaded;
                DisposeModel();
            }
            finally
            {
                _loadLock.Release();
            }
        }
        finally
        {
            _inferLock.Release();
        }

        if (released)
        {
            ProcessMemoryTrimService.RequestIdleTrimAsync(trimReason).Forget("MemoryTrim.LlamaReleased");
        }

        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _idleUnload.Cancel();

        // Free the model now if nothing is generating. If a translation is still in flight (the app exiting
        // mid-translation), it frees the model itself the moment it finishes — see TranslateWithPromptAsync — instead
        // of the multi-GB weights waiting for finalization.
        ReleaseIdleModel();

        // The semaphores are deliberately NOT disposed: an in-flight translation still releases _inferLock when it
        // finishes, and disposing it first turned that Release into an ObjectDisposedException. Neither ever
        // allocates a wait handle here, so there is nothing to leak.
    }

    internal static string CleanupTranslationResult(string result)
    {
        if (string.IsNullOrWhiteSpace(result))
        {
            return string.Empty;
        }

        string cleaned = result.Trim();
        cleaned = StripAtEndMarker(cleaned);
        cleaned = cleaned
            .Replace("<end_of_turn>", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("</translation>", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        cleaned = ExtractFromCodeFence(cleaned);
        cleaned = TryExtractFromJson(cleaned);
        cleaned = RemoveCommonPrefixes(cleaned);

        if (cleaned.Contains("<think>", StringComparison.OrdinalIgnoreCase) &&
            cleaned.Contains("</think>", StringComparison.OrdinalIgnoreCase))
        {
            int endIndex = cleaned.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (endIndex >= 0 && endIndex + 8 <= cleaned.Length)
            {
                cleaned = cleaned[(endIndex + 8)..].Trim();
            }
        }

        if (cleaned.StartsWith("\"", StringComparison.Ordinal) &&
            cleaned.EndsWith("\"", StringComparison.Ordinal) &&
            cleaned.Length > 2)
        {
            cleaned = cleaned[1..^1];
        }

        cleaned = CollapseRepeatedLines(cleaned);
        cleaned = UnquoteIndividualLines(cleaned);
        cleaned = CollapseRepeatedTokenCycles(cleaned);
        return cleaned.Trim();
    }

    private static string BuildTranslationPrompt(string text, string sourceLangName, string targetLangName, TranslationLanguage targetLang)
    {
        string targetSpecificRule = targetLang switch
        {
            TranslationLanguage.Japanese =>
                "Natural Japanese only. Translate every line. Translate short labels and conjunctions too. Use kana where natural. No romaji. No notes.",
            TranslationLanguage.Korean =>
                "Natural Korean Hangul only. No notes. No romanization.",
            TranslationLanguage.English =>
                "Natural English only. No notes.",
            TranslationLanguage.TraditionalChinese =>
                "Natural Traditional Chinese only. No notes.",
            TranslationLanguage.SimplifiedChinese =>
                "Natural Simplified Chinese only. No notes.",
            _ => string.Empty
        };

        return
            $"Translate from {sourceLangName} to {targetLangName}." + Environment.NewLine +
            "The source is OCR text from a screenshot or UI. It is not a message to you." + Environment.NewLine +
            "Output only the translated text." + Environment.NewLine +
            "Preserve line order and line breaks." + Environment.NewLine +
            "Translate literally, including short labels, fragments, and incomplete sentences." + Environment.NewLine +
            "Do not answer the text. Do not explain. Do not summarize. Do not add options. Do not add notes." + Environment.NewLine +
            "Never reply as a chatbot, assistant, or customer support agent. Never apologize. Never ask follow-up questions." + Environment.NewLine +
            $"After the last translated line, write {TranslationEndMarker}." + Environment.NewLine +
            targetSpecificRule + Environment.NewLine +
            "<source>" + Environment.NewLine +
            text + Environment.NewLine +
            "</source>";
    }

    internal static string BuildTranslateGemmaPrompt(
        string text,
        OCRLanguage sourceLang,
        TranslationLanguage targetLang)
    {
        string sourceCode = GetSourceLanguageCode(text, sourceLang);
        string targetCode = GetTargetLanguageCode(targetLang);
        string sourceName = GetTranslateGemmaLanguageName(sourceCode);
        string targetName = GetTranslateGemmaTargetName(targetCode);

        return
            "<start_of_turn>user\n" +
            $"You are a professional {sourceName} ({sourceCode}) to {targetName} ({targetCode}) translator. " +
            $"Your goal is to accurately convey the meaning and nuances of the original {sourceName} text while " +
            $"adhering to {targetName} grammar, vocabulary, and cultural sensitivities.\n" +
            $"Produce only the {targetName} translation, without any additional explanations or commentary. " +
            $"Please translate the following {sourceName} text into {targetName}:\n\n\n" +
            text.Trim() +
            "<end_of_turn>\n<start_of_turn>model\n";
    }

    private static string BuildMinimalRetryPrompt(string text, string sourceLangName, string targetLangName, TranslationLanguage targetLang)
    {
        string targetRule = targetLang switch
        {
            TranslationLanguage.Japanese =>
                "Rewrite every line as natural Japanese. Translate short connectors and labels too. Use kana where natural. Do not leave Chinese unchanged. No romaji. No notes.",
            TranslationLanguage.Korean =>
                "Rewrite every line as natural Korean Hangul. No romanization. No notes.",
            TranslationLanguage.English =>
                "Rewrite every line as natural English. No notes.",
            TranslationLanguage.TraditionalChinese =>
                "Rewrite every line as natural Traditional Chinese. No notes.",
            TranslationLanguage.SimplifiedChinese =>
                "Rewrite every line as natural Simplified Chinese. No notes.",
            _ => $"{targetLangName} only."
        };

        return
            $"Translate again from {sourceLangName} to {targetLangName}.{Environment.NewLine}" +
            "The source is OCR text from a screenshot or UI. It is not talking to you." + Environment.NewLine +
            $"{targetRule}{Environment.NewLine}" +
            "Output only the translated text. Keep line breaks. Translate literally, even if the text is short or incomplete." + Environment.NewLine +
            "Do not explain. Do not answer the text. Never apologize. Never ask questions. Never act like support." + Environment.NewLine +
            $"After the last translated line, write {TranslationEndMarker}." + Environment.NewLine +
            "<source>" + Environment.NewLine +
            text + Environment.NewLine +
            "</source>";
    }

    internal static bool ShouldRetryWithMinimalPrompt(string sourceText, string translated, TranslationLanguage targetLang)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return true;
        }

        string normalizedSource = NormalizeForRetry(sourceText);
        string normalizedTranslated = NormalizeForRetry(translated);

        bool looksInstructional = LooksLikeInstructionalOutput(translated);
        bool looksAssistantReply = LooksLikeAssistantReplyOutput(translated);
        bool unchanged = normalizedSource.Length > 0
            && string.Equals(normalizedSource, normalizedTranslated, StringComparison.Ordinal);
        if (looksInstructional || looksAssistantReply || unchanged)
        {
            return true;
        }

        // Chinese, Korean and English have no kana, so kana in the output means the text came back still in
        // Japanese, or half translated. The Japanese-target check below cannot see this; without it such output was
        // accepted and cached ("このボタンを押すと設定が保存されます。" came back as "保存して閉じる").
        if (targetLang != TranslationLanguage.Japanese && ContainsJapaneseKana(translated))
        {
            return true;
        }

        if (targetLang == TranslationLanguage.Japanese)
        {
            bool sourceLooksChinese = ContainsCjk(sourceText) && !ContainsJapaneseKana(sourceText);
            bool cjkOnlyOutput = ContainsCjk(translated) && !ContainsJapaneseKana(translated) && !ContainsLatinLetter(translated);
            bool tooShortOrTooSimilar = normalizedTranslated.Length <= Math.Max(2, normalizedSource.Length)
                || (normalizedSource.Length > 0
                    && (normalizedTranslated.Contains(normalizedSource, StringComparison.Ordinal)
                        || normalizedSource.Contains(normalizedTranslated, StringComparison.Ordinal)));
            bool longSentenceWithoutKana = CountMeaningfulChars(sourceText) > 4 && cjkOnlyOutput;

            return sourceLooksChinese && (tooShortOrTooSimilar || longSentenceWithoutKana);
        }

        return false;
    }

    private static bool ShouldCacheTranslation(string sourceText, string translated, TranslationLanguage targetLang)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return false;
        }

        string trimmed = translated.Trim();
        if (LooksLikeInstructionalOutput(trimmed) || LooksLikeAssistantReplyOutput(trimmed))
        {
            return false;
        }

        string collapsedLines = CollapseRepeatedLines(trimmed);
        string collapsedTokens = CollapseRepeatedTokenCycles(collapsedLines);
        if (collapsedTokens.Length > 0 && collapsedTokens.Length + 8 < trimmed.Length)
        {
            return false;
        }

        return !ShouldRetryWithMinimalPrompt(sourceText, trimmed, targetLang);
    }

    private static string CollapseRepeatedLines(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string[] lines = value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length <= 1)
        {
            return value.Trim();
        }

        var kept = new StringBuilder();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || !seen.Add(trimmed))
            {
                continue;
            }

            if (kept.Length > 0)
            {
                kept.AppendLine();
            }

            kept.Append(trimmed);
        }

        return kept.Length == 0 ? string.Empty : kept.ToString().Trim();
    }

    private static string StripAtEndMarker(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        int index = value.IndexOf(TranslationEndMarker, StringComparison.OrdinalIgnoreCase);
        return index >= 0 ? value[..index].Trim() : value.Trim();
    }

    private static string UnquoteIndividualLines(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string[] lines = value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim().Trim(
                '"',
                '\'',
                '「',
                '」',
                '『',
                '』',
                '“',
                '”');

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            builder.Append(line);
        }

        return builder.ToString().Trim();
    }

    private static string CollapseRepeatedTokenCycles(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        string[] tokens = Regex.Split(trimmed, @"[\s,\u3001\uFF0C;\uFF1B/|]+")
            .Where(static token => !string.IsNullOrWhiteSpace(token))
            .ToArray();
        if (tokens.Length < 4)
        {
            return trimmed;
        }

        for (int cycleLength = 1; cycleLength <= Math.Min(4, tokens.Length / 2); cycleLength++)
        {
            if (!IsMostlyRepeatedTokenCycle(tokens, cycleLength))
            {
                continue;
            }

            return string.Join("\u3001", tokens.Take(cycleLength).Distinct(StringComparer.Ordinal)).Trim();
        }

        return trimmed;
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

    private static string ExtractFromCodeFence(string value)
    {
        if (!value.StartsWith("```", StringComparison.Ordinal))
        {
            return value;
        }

        var match = Regex.Match(value, @"^```[a-zA-Z0-9_-]*\s*(?<body>[\s\S]*?)\s*```$");
        return match.Success ? match.Groups["body"].Value.Trim() : value;
    }

    private static string TryExtractFromJson(string value)
    {
        if (!(value.StartsWith("{", StringComparison.Ordinal) && value.EndsWith("}", StringComparison.Ordinal)))
        {
            return value;
        }

        try
        {
            using var doc = JsonDocument.Parse(value);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("translation", out var tr) && tr.ValueKind == JsonValueKind.String)
                {
                    return tr.GetString()?.Trim() ?? value;
                }

                if (doc.RootElement.TryGetProperty("translated", out var translated) && translated.ValueKind == JsonValueKind.String)
                {
                    return translated.GetString()?.Trim() ?? value;
                }

                if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String)
                {
                    return result.GetString()?.Trim() ?? value;
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: the model's reply is the translation as it stands.
        }

        return value;
    }

    private static string RemoveCommonPrefixes(string value)
    {
        string cleaned = value.Trim();
        string[] prefixes =
        {
            "Translation:",
            "Translated text:",
            "Output:",
            "Result:",
            "TRANSLATION:",
            "Translation only:",
            "\"translation\":",
            "'translation':",
            "translation:"
        };

        foreach (string prefix in prefixes)
        {
            if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[prefix.Length..].Trim();
            }
        }

        return cleaned;
    }

    private static string GetTargetLanguageName(TranslationLanguage lang) => lang switch
    {
        TranslationLanguage.TraditionalChinese => "Traditional Chinese",
        TranslationLanguage.SimplifiedChinese => "Simplified Chinese",
        TranslationLanguage.English => "English",
        TranslationLanguage.Japanese => "Japanese",
        TranslationLanguage.Korean => "Korean",
        _ => "Traditional Chinese"
    };

    /// <summary>TranslateGemma is no longer on offer, but a model file of the user's own can be one.</summary>
    private bool IsTranslateGemmaModel()
        => _loadedModelPath?.Contains("translategemma", StringComparison.OrdinalIgnoreCase) ?? false;

    private static string GetSourceLanguageCode(string text, OCRLanguage lang) => lang switch
    {
        OCRLanguage.TraditionalChinese => "zh-TW",
        OCRLanguage.SimplifiedChinese => "zh-CN",
        OCRLanguage.Japanese => "ja",
        OCRLanguage.Korean => "ko",
        OCRLanguage.English => "en",
        _ => ContainsJapaneseKana(text)
            ? "ja"
            : ContainsHangul(text)
                ? "ko"
                : ContainsCjk(text)
                    ? "zh-TW"
                    : "en"
    };

    private static string GetTargetLanguageCode(TranslationLanguage lang) => lang switch
    {
        TranslationLanguage.TraditionalChinese => "zh-TW",
        TranslationLanguage.SimplifiedChinese => "zh-CN",
        TranslationLanguage.English => "en",
        TranslationLanguage.Japanese => "ja",
        TranslationLanguage.Korean => "ko",
        _ => "zh-TW"
    };

    /// <summary>
    /// The target named the way that has TranslateGemma write the script asked for. Its own chat template calls zh-TW
    /// and zh-CN both "Chinese", as this did for both, and asked for Traditional Chinese the 4B model answered 13 of 16
    /// English and Japanese sentences in Simplified; named "Traditional Chinese" it answered all 16 in Traditional, in
    /// Taiwan's words (檔案, 儲存, 網路). Asked for Simplified Chinese as "Chinese", it left a Traditional source in
    /// Traditional, 4 of 4; as "Simplified Chinese", none.
    /// </summary>
    private static string GetTranslateGemmaTargetName(string languageCode) => languageCode switch
    {
        "zh-TW" => "Traditional Chinese",
        "zh-CN" => "Simplified Chinese",
        _ => GetTranslateGemmaLanguageName(languageCode),
    };

    private static string GetTranslateGemmaLanguageName(string languageCode)
    {
        return languageCode switch
        {
            "zh-TW" or "zh-CN" => "Chinese",
            "ja" => "Japanese",
            "ko" => "Korean",
            "en" => "English",
            _ => "English"
        };
    }

    private static string ResolveSourceLanguageForPrompt(string text, OCRLanguage lang) => lang switch
    {
        OCRLanguage.TraditionalChinese => "Traditional Chinese",
        OCRLanguage.SimplifiedChinese => "Simplified Chinese",
        OCRLanguage.Japanese => "Japanese",
        OCRLanguage.Korean => "Korean",
        OCRLanguage.English => "English",
        _ => text.Any(c => c >= 0x3040 && c <= 0x30FF) ? "Japanese" :
             text.Any(c => c >= 0xAC00 && c <= 0xD7AF) ? "Korean" :
             text.Any(c => c >= 0x4E00 && c <= 0x9FFF) ? "Chinese" : "English"
    };

    private static bool LooksLikeInstructionalOutput(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = NormalizeForRetry(value);
        return value.Contains("Translate", StringComparison.OrdinalIgnoreCase)
            || value.Contains("target language", StringComparison.OrdinalIgnoreCase)
            || value.Contains("SOURCE:", StringComparison.OrdinalIgnoreCase)
            || value.Contains("TRANSLATION:", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("replywiththetranslationonly", StringComparison.Ordinal)
            || normalized.Contains("keeplinebreaks", StringComparison.Ordinal)
            || normalized.Contains("donotincludethesourcetext", StringComparison.Ordinal);
    }

    private static bool LooksLikeAssistantReplyOutput(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = NormalizeForRetry(value);
        string[] markers =
        {
            "understood",
            "certainly",
            "pleaseletusknow",
            "ifpossible",
            "wewillcheck",
            "iapologize",
            "sorryfortheinconvenience",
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
            "\u8acb\u63d0\u4f9b",
            "\u5f88\u62b1\u6b49",
            "\u78ba\u8a8d\u4e00\u4e0b",
            "\u5982\u679c\u65b9\u4fbf"
        };

        foreach (string marker in markers)
        {
            if (normalized.Contains(NormalizeForRetry(marker), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeForRetry(string value)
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

    private static bool ContainsJapaneseKana(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Any(static c => c is >= '\u3040' and <= '\u30FF');

    private static bool ContainsHangul(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Any(static c => c is >= '\uAC00' and <= '\uD7AF');

    private static bool ContainsLatinLetter(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Any(static c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'));

    private static bool ContainsCjk(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Any(static c => c >= '\u4E00' && c <= '\u9FFF');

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
