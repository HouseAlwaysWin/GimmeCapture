using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Models;
using SkiaSharp;

namespace GimmeCapture.Services.Abstractions;

public interface ITranslationSessionService : IDisposable
{
    Task<ResourceReadyResult> CheckEngineReadyAsync(
        OCRLanguage sourceLanguage,
        TranslationLanguage targetLanguage);

    void StartWarmup(
        OCRLanguage sourceLanguage,
        TranslationLanguage targetLanguage);

    void CancelWarmup();

    Task AwaitWarmupAsync(CancellationToken ct = default);

    Task<bool> EnsureOcrReadyAsync(
        OCRLanguage sourceLanguage,
        CancellationToken ct = default);

    /// <param name="onPartial">Given the translation so far while the rest is made, on the thread that makes it.</param>
    Task<(List<TranslatedBlock> Blocks, string ErrorKey)> AnalyzeAndTranslateAsync(
        SKBitmap bitmap,
        double scale,
        OCRLanguage sourceLanguage,
        TranslationLanguage targetLanguage,
        CancellationToken ct = default,
        Action<TranslatedBlock>? onPartial = null);
}
