using Avalonia;
using GimmeCapture.Models;
using GimmeCapture.Services.Core;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.OCR;
using GimmeCapture.Services.Translation;
using GimmeCapture.ViewModels.Floating;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace GimmeCapture.ViewModels.Main;

public partial class SnipWindowViewModel
{
    private const int TranslationSelectionCaptureMaxLongSide = 1600;
    private const int TranslationSearchCaptureMaxLongSide = 1600;

    /// <summary>
    /// 翻譯模式：翻譯所有 UserSelections 中的圈選區域
    /// </summary>
    private async Task TranslateAllSelectionsAsync()
    {
        try
        {
            AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] TranslateAllSelectionsAsync triggered");
            
            if (IsTranslating)
            {
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] Cancelling active translation...");
                _translationCts?.Cancel();
                // Do not set IsTranslating = false here, let the finally block handle it
                return;
            }

            _translationCts?.Cancel();
            _translationCts?.Dispose();
            _translationCts = new CancellationTokenSource();
            var token = _translationCts.Token;

            if (UserSelections.Count == 0)
            {
                // UX rule: translate button should only process explicit user selections.
                // If no selection exists, do nothing instead of scanning full screen.
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] No selections found. Skip translation.");
                _host.SetStatus("StatusTranslateNoSelection");
                return;
            }

        AppLog.Debug("SnipWindowViewModel.Selection.Translation", $"[TranslationMode] Proceeding to translate {UserSelections.Count} regions");
        IsTranslating = true;
        ShowTopLoadingBar = true;
        IsIndeterminate = true;
        ProcessingText = Localization["StatusProcessing"];

        try
        {
            if (!await EnsureTranslationEngineReadyAsync()) return;
            var settings = _settings;
            var translationSession = _translationSession;
            if (settings == null || translationSession == null) return;

            // Ensure warm-up has completed before the first actual translation pass.
            StartTranslationWarmup();
            await AwaitTranslationWarmupAsync(token);

            // Ensure OCR resources
            bool ready = await translationSession.EnsureOcrReadyAsync(settings.SourceLanguage, token);
            if (!ready)
            {
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] OCR not ready");
                return;
            }

            LogTranslationMemoryState("translate-all-begin", selectionCount: UserSelections.Count);

            // 逐一翻譯每個選取區域
            var selectionsCopy = UserSelections.AsValueEnumerable().ToList();
            foreach (var sel in selectionsCopy)
            {
                if (token.IsCancellationRequested) break;
                // 用戶點擊按鈕時，無論是否翻譯過都強制重新翻譯



                IsCapturing = true;
                await Task.Delay(50); // 等待 UI 隱藏

                using var bitmap = await _captureService.CaptureScreenAsync(sel.SourceBounds, ScreenOffset, VisualScaling, false);
                IsCapturing = false;

                if (bitmap == null) continue;

                LogTranslationMemoryState("translate-selection-capture", selectionBounds: sel.Bounds, bitmap: bitmap);

                token.ThrowIfCancellationRequested();
                double visualScaling = VisualScaling;
                // A box translated before keeps its text until the new one is whole.
                Action<TranslatedBlock>? showPart = sel.IsTranslated
                    ? null
                    : part => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            ShowPartialTranslation(sel, part);
                        }
                    });
                var (blocks, errorKey) = await Task.Run(
                    async () =>
                    {
                        // Brought down to size here, on the pool, with the reading: it was done on the UI thread.
                        using var resizedBitmap = CreateOptimizedTranslationBitmap(
                            bitmap,
                            visualScaling,
                            TranslationSelectionCaptureMaxLongSide,
                            out var effectiveScale);
                        return await translationSession.AnalyzeAndTranslateAsync(
                            resizedBitmap ?? bitmap,
                            effectiveScale,
                            settings.SourceLanguage,
                            settings.TargetLanguage,
                            token,
                            showPart);
                    },
                    token);
                
                if (token.IsCancellationRequested) break;

                // 合併所有翻譯結果作為這個區域的翻譯文字
                var combinedText = BuildCombinedBlockText(blocks, static block => block.TranslatedText);
                var combinedOriginalText = BuildCombinedBlockText(blocks, static block => block.OriginalText);
                var translatedOcrRects = blocks
                    .AsValueEnumerable()
                    .Select(static block => block.Bounds)
                    .Where(static bounds => bounds.Width > 0 && bounds.Height > 0)
                    .ToList();
                
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ClearPartialTranslation();
                    _ocrRawRects = translatedOcrRects;
                    if (ShowOcrResult)
                    {
                        RefreshProjectedOcrRects();
                    }

                    bool isOcrFallback = IsVisibleOcrFallback(combinedText, combinedOriginalText);
                    bool isFailed = !isOcrFallback
                        && ShouldRejectTranslatedSelectionResult(combinedText, combinedOriginalText);
                    if (isFailed)
                    {
                        var failMsgKey = string.IsNullOrEmpty(errorKey) ? "StatusTranslateFailed" : errorKey;
                        _host.SetStatus(failMsgKey);

                        if (sel.IsTranslated && !string.IsNullOrWhiteSpace(sel.TranslatedText))
                        {
                            sel.ConsecutiveTranslationMisses++;
                            RefreshInteractionRegion();
                            return;
                        }

                        sel.ConsecutiveTranslationMisses = 0;
                        sel.TranslatedText = string.Empty;
                        sel.OriginalText = combinedOriginalText;
                        sel.IsTranslated = false;
                        sel.EstimatedTextHeight = 0;
                        sel.IsTextOverflowing = false;
                        RefreshInteractionRegion();
                        return;
                    }

                    sel.TranslatedText = combinedText;
                    sel.OriginalText = combinedOriginalText;
                    sel.IsTranslated = !string.IsNullOrWhiteSpace(combinedText)
                        || !string.IsNullOrWhiteSpace(combinedOriginalText);
                    sel.ConsecutiveTranslationMisses = 0;

                    // Propagate inferred font size from blocks
                    if (blocks.AsValueEnumerable().Any())
                    {
                        double averageFontSize = blocks.AsValueEnumerable().Average(block => block.InferredFontSize);
                        sel.InferredFontSize = averageFontSize;
                        sel.DisplayFontSize = averageFontSize;
                    }
                    else if (isFailed)
                    {
                        sel.InferredFontSize = 14.0;
                        sel.DisplayFontSize = 14.0;
                    }

                    if (sel.IsTranslated)
                    {
                        AutoFitSelectionToText(sel);
                    }

                    // IsTranslated is not covered by the window-level subscription.
                    RefreshInteractionRegion();
                    if (ShowOcrResult)
                    {
                        RefreshProjectedOcrRects();
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            AppLog.Information("Translation.TranslateAllCancelled");
        }
        catch (Exception ex)
        {
            AppLog.Warning("Translation.TranslateAll", ex);
        }
        finally
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Stopped or failed halfway: half a translation reads like a whole one.
                ClearPartialTranslation();
                // Translation results should not keep OCR search/debug overlays alive after completion.
                ExitTranslationOcrSearch();
                AIScanRects = [];
                WindowRects = [];
                DismissWindowSnapHoverPreview(preserveTargetRect: false);
                if (ShowOcrResult)
                {
                    RefreshProjectedOcrRects();
                }
            });

            ReleaseTranslationHeavyResources(phase: "translate-all-finish");

            IsTranslating = false;
            ShowTopLoadingBar = false;
            IsIndeterminate = false;
        }
    }
    catch (Exception ex)
    {
        AppLog.Warning("Translation.Outer", ex);
    }
}

    internal static bool ShouldRejectTranslatedSelectionResult(string translatedText, string originalText)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
        {
            return true;
        }

        string normalizedTranslated = NormalizeTranslationValidationText(translatedText);

        if (string.IsNullOrWhiteSpace(normalizedTranslated))
        {
            return true;
        }

        string[] translatedLines = translatedText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (translatedLines.Length == 0)
        {
            return true;
        }

        foreach (var line in translatedLines)
        {
            if (!IsRejectedTranslationLine(line, originalText))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsVisibleOcrFallback(string translatedText, string originalText)
    {
        if (string.IsNullOrWhiteSpace(originalText))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(translatedText))
        {
            return true;
        }

        return string.Equals(
            NormalizeTranslationValidationText(translatedText),
            NormalizeTranslationValidationText(originalText),
            StringComparison.Ordinal);
    }

    private static bool IsRejectedTranslationLine(string line, string originalText)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return true;
        }

        string normalizedLine = NormalizeTranslationValidationText(line);
        if (string.IsNullOrWhiteSpace(normalizedLine))
        {
            return true;
        }

        string normalizedOriginal = NormalizeTranslationValidationText(originalText);
        if (!string.IsNullOrWhiteSpace(normalizedOriginal)
            && string.Equals(normalizedLine, normalizedOriginal, StringComparison.Ordinal))
        {
            return true;
        }

        string[] rejectedMarkers =
        [
            "user",
            "assistant",
            "input",
            "output",
            "translatethefollowing",
            "translateinto",
            "translateto",
            "targetlanguageis",
            "thetargetlanguageis",
            "outputonly",
            "markdown",
            "json",
            "__unused_translation_marker__",
            "翻譯してください",
            "翻訳してください",
            "請翻譯",
            "翻譯:",
            "翻訳:",
            "譯文:"
        ];

        foreach (var marker in rejectedMarkers)
        {
            // A word of the original's is no sign of the prompt: "Export as JSON" is translated with JSON in it.
            if (normalizedLine.Contains(marker, StringComparison.OrdinalIgnoreCase)
                && !normalizedOriginal.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeTranslationValidationText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Concat(value.Where(static c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)))
            .Trim()
            .ToLowerInvariant();
    }

    /// <summary>
    /// 翻譯模式：PaddleOCR 掃描全螢幕偵測可翻譯文字區域
    /// </summary>
    private async Task ScanAllTextAsync()
    {
        AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] ScanAllText triggered");

        ShowTopLoadingBar = true;
        IsIndeterminate = true;

        try
        {
            if (!await EnsureTranslationEngineReadyAsync()) return;

            if (_settings == null || _services == null || _translationSession == null)
            {
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] ScanAllText: translation dependencies are NULL");
                return;
            }

            // Ensure OCR resources
            bool ready = await _translationSession.EnsureOcrReadyAsync(_settings.SourceLanguage);
            if (!ready)
            {
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] OCR not ready for scan");
                return;
            }

            AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] ScanAllText: Capturing full screen...");
            // 擷取全螢幕
            var fullScreenRect = new Rect(0, 0, ViewportSize.Width, ViewportSize.Height);
            using var bitmap = await _captureService.CaptureScreenAsync(fullScreenRect, ScreenOffset, VisualScaling, false);
            if (bitmap == null) 
            {
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] ScanAllText: FAILED to capture screen");
                return;
            }
            AppLog.Debug("SnipWindowViewModel.Selection.Translation", $"[TranslationMode] ScanAllText: Captured bitmap {bitmap.Width}x{bitmap.Height}");
            LogTranslationMemoryState("translation-scan-all-capture", bitmap: bitmap);

            // 使用 PaddleOCR 偵測文字區域
            using var ocrEngine = _ocrEngineFactory.Create(_services.AIResources, _services.SettingsService, _services.OcrRuntime);
            var ocrLang = _services.SettingsService.Settings.SourceLanguage;
            await ocrEngine.EnsureLoadedAsync(ocrLang);
            
            var (textBoxes, detectionWidth, detectionHeight) = await DetectWholeScreenTextAsync(ocrEngine, bitmap);

            AppLog.Debug("SnipWindowViewModel.Selection.Translation", $"[TranslationMode] Found {textBoxes.Count} text regions");

            // 將偵測到的文字區域轉換為 UserSelectionRect
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                UserSelections.Clear();

                // 計算工具列區域（用於排除）
                double tbLeft = TranslationToolbarLeft >= 0 ? TranslationToolbarLeft : (ViewportSize.Width - (ToolbarWidth > 0 ? ToolbarWidth : 200)) / 2;
                double tbTop = TranslationToolbarTop;
                double tbWidth = ToolbarWidth > 0 ? ToolbarWidth + 20 : 220;
                double tbHeight = ToolbarHeight > 0 ? ToolbarHeight + 10 : 55;
                var toolbarRect = new Rect(tbLeft, tbTop, tbWidth, tbHeight);

                foreach (var box in textBoxes)
                {
                    // 座標從 bitmap 空間轉換回螢幕邏輯座標
                    double scaleX = ViewportSize.Width / detectionWidth;
                    double scaleY = ViewportSize.Height / detectionHeight;

                    var bounds = new Rect(
                        box.Left * scaleX,
                        box.Top * scaleY,
                        box.Width * scaleX,
                        box.Height * scaleY
                    );

                    // 過濾太小的區域 + 排除工具列範圍
                    if (bounds.Width > 10 && bounds.Height > 5 && !bounds.Intersects(toolbarRect))
                    {
                        UserSelections.Add(new UserSelectionRect { Bounds = bounds });
                    }
                }
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", $"[TranslationMode] Added {UserSelections.Count} valid selections (excluded toolbar area)");
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("Translation.ScanAll", ex);
        }
        finally
        {
            ShowTopLoadingBar = false;
            IsIndeterminate = false;
        }
    }

    /// <summary>
    /// 估算翻譯文字在特定寬度下的高度，作為 HitTest Win32 Region 大小參考
    /// </summary>
    private async Task ScanAllDetectedTranslationParagraphsAsync()
    {
        AppLog.Debug("SnipWindowViewModel.Selection.Translation", "[TranslationMode] ScanAllDetectedTranslationParagraphs triggered");

        ShowTopLoadingBar = true;
        IsIndeterminate = true;

        try
        {
            await EnsureTranslationOcrSearchCandidatesAsync();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                MaterializeAllTranslationOcrCandidates();
                AppLog.Debug("SnipWindowViewModel.Selection.Translation", $"[TranslationMode] Materialized {_translationOcrParagraphCandidates.Count} paragraph candidates");
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("Translation.ScanAllDetectedParagraphs", ex);
        }
        finally
        {
            ShowTopLoadingBar = false;
            IsIndeterminate = false;
        }
    }

    // The box showing a translation its model has not finished, if one is.
    private UserSelectionRect? _partlyTranslated;

    /// <param name="fit">Stands in for fitting the box to its text, which needs fonts a unit test has not got.</param>
    internal void ShowPartialTranslation(UserSelectionRect sel, TranslatedBlock part, Action<UserSelectionRect>? fit = null)
    {
        _partlyTranslated = sel;
        sel.InferredFontSize = part.InferredFontSize;
        sel.TranslatedText = part.TranslatedText;
        sel.IsTranslated = true;
        (fit ?? AutoFitSelectionToText)(sel);
        RefreshInteractionRegion();
    }

    /// <summary>Makes the box what it was before its first part was shown.</summary>
    internal void ClearPartialTranslation()
    {
        if (_partlyTranslated is not { } sel)
        {
            return;
        }

        _partlyTranslated = null;
        sel.TranslatedText = string.Empty;
        sel.IsTranslated = false;
        sel.EstimatedTextHeight = 0;
        sel.IsTextOverflowing = false;
        sel.GrowTo(sel.SourceBounds);
        RefreshInteractionRegion();
    }

    /// <summary>
    /// Fits a box's text to it, and the box to its text where that would be too small to read.
    /// </summary>
    private void AutoFitSelectionToText(UserSelectionRect sel)
    {
        TranslationTextLayoutHelper.Fit(sel, TranslationScreenOf(sel));
    }

    /// <summary>Fits the text to a box the user just resized; the box keeps the size they gave it.</summary>
    internal void FitTextToResizedBox(UserSelectionRect sel)
    {
        TranslationTextLayoutHelper.Fit(sel, TranslationScreenOf(sel), grow: false);
    }

    private void ChangeTranslationTextSize(UserSelectionRect? sel, bool larger)
    {
        if (sel != null)
        {
            TranslationTextLayoutHelper.ChangeFontSize(sel, TranslationScreenOf(sel), larger);
        }
    }

    private Rect TranslationScreenOf(UserSelectionRect sel)
        => TranslationTextLayoutHelper.ScreenOf(
            sel.SourceBounds,
            (AllScreenBounds ?? []).Select(screen => new Rect(screen.X, screen.Y, screen.W, screen.H)),
            ViewportSize);

    private async Task<bool> EnsureTranslationEngineReadyAsync()
    {
        try
        {
            if (_settings == null || _translationSession == null)
            {
                return false;
            }

            var result = await _translationSession.CheckEngineReadyAsync(
                _settings.SourceLanguage,
                _settings.TargetLanguage);
            if (result.IsReady) return true;

            if (result.ErrorKey != null)
            {
                var title = Localization["StatusError"];
                var message = Localization[result.ErrorKey];

                // Prefer the snip-overlay-owned dialog so the topmost overlay doesn't swallow the
                // clicks; fall back to the main-window dialog only if the snip action isn't wired.
                if (ShowOkDialogAction != null)
                {
                    await ShowOkDialogAction(title, message);
                }
                else if (_host.ConfirmAction != null)
                {
                    await _host.ConfirmAction(title, message, true);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Translation.EnsureEngineReady", ex);
        }

        return false;
    }

    /// <summary>
    /// 釘選翻譯結果（支援可選取文字）
    /// </summary>
    private async Task PinTranslationAsync(object? item)
    {
        if (item == null) return;

        await _captureVisibilityCoordinator.HideAndWaitForCaptureAsync(
            HideAction ?? (() => { }));

        try
        {
            await PinTranslationItemCoreAsync(item);
        }
        catch (Exception ex)
        {
            AppLog.Error("Translation.PinTranslation", ex);
        }
        finally
        {
            // 釘選後關閉擷取工作
            CloseAction?.Invoke();
        }
    }

    internal async Task PinPersistentTranslationItemAsync(TranslationResultItem item)
    {
        await PinTranslationItemCoreAsync(item);
    }

    internal System.Collections.Generic.IReadOnlyList<TranslationResultItem> MaterializePersistentTranslationSelections()
    {
        var persistentItems = new System.Collections.Generic.List<TranslationResultItem>();
        for (int i = UserSelections.Count - 1; i >= 0; i--)
        {
            var selection = UserSelections[i];
            if (!selection.IsTranslated
                || string.IsNullOrWhiteSpace(selection.TranslatedText)
                || ReferenceEquals(selection, _partlyTranslated))
            {
                continue;
            }

            persistentItems.Add(TranslationResultItem.FromSelection(selection));
            UserSelections.RemoveAt(i);
        }

        persistentItems.Reverse();
        return persistentItems;
    }

    private async Task PinTranslationItemCoreAsync(object item)
    {
        if (!TryResolveTranslationPinPayload(item, out var bounds, out var text, out var fontSize) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        using var skBitmap = await _captureService.CaptureScreenAsync(bounds, ScreenOffset, VisualScaling, false);
        if (skBitmap == null)
        {
            return;
        }

        if (!FloatingBitmapConversionHelper.TryCreateDetachedBitmapFromSkBitmap(skBitmap, out var avaloniaBitmap, out var conversionError)
            || avaloniaBitmap == null)
        {
            AppLog.Warning("Translation.PinTranslationConversion", conversionError ?? "bitmap conversion failed");
            return;
        }

        OpenPinWindowAction?.Invoke(avaloniaBitmap, bounds, SelectionBorderColor, SelectionBorderThickness, false, false, text, fontSize, null);
    }

    private static bool TryResolveTranslationPinPayload(object item, out Rect bounds, out string? text, out double fontSize)
    {
        bounds = default;
        text = null;
        fontSize = 12.0;

        switch (item)
        {
            case UserSelectionRect sel:
                bounds = sel.Bounds;
                text = sel.TranslatedText;
                fontSize = sel.DisplayFontSize > 0 ? sel.DisplayFontSize : sel.InferredFontSize;
                return true;
            case TranslationResultItem result:
                bounds = result.Bounds;
                text = result.TranslatedText;
                fontSize = result.DisplayFontSize > 0 ? result.DisplayFontSize : result.InferredFontSize;
                return true;
            case TranslatedBlock block:
                bounds = block.Bounds;
                text = block.TranslatedText;
                fontSize = block.InferredFontSize;
                return true;
            default:
                return false;
        }
    }

    private async Task PinAllTranslationsAsync()
    {
        try
        {
            var translatedSelections = UserSelections
                .AsValueEnumerable()
                .Where(sel => sel.Bounds.Width > 0
                    && sel.Bounds.Height > 0
                    && !string.IsNullOrWhiteSpace(sel.TranslatedText))
                .ToList();

            var translatedBlocks = TranslatedBlocks
                .AsValueEnumerable()
                .Where(block => block.Bounds.Width > 0
                    && block.Bounds.Height > 0
                    && !string.IsNullOrWhiteSpace(block.TranslatedText))
                .ToList();

            if (translatedSelections.Count == 0 && translatedBlocks.Count == 0)
            {
                return;
            }

            Rect captureBounds = default;
            bool hasBounds = false;

            void Include(Rect bounds)
            {
                if (bounds.Width <= 0 || bounds.Height <= 0) return;
                captureBounds = hasBounds ? captureBounds.Union(bounds) : bounds;
                hasBounds = true;
            }

            foreach (var selection in translatedSelections)
            {
                Include(selection.Bounds);
            }

            foreach (var block in translatedBlocks)
            {
                Include(block.Bounds);
            }

            if (!hasBounds) return;

            await _captureVisibilityCoordinator.HideAndWaitForCaptureAsync(
                HideAction ?? (() => { }));

            try
            {
                using var skBitmap = await _captureService.CaptureScreenWithAnnotationsAsync(
                    captureBounds,
                    ScreenOffset,
                    VisualScaling,
                    Annotations,
                    translatedSelections,
                    translatedBlocks,
                    _settings?.ShowSnipCursor ?? false);

                var avaloniaBitmap = new Avalonia.Media.Imaging.WriteableBitmap(
                    new Avalonia.PixelSize(skBitmap.Width, skBitmap.Height),
                    new Avalonia.Vector(96, 96),
                    Avalonia.Platform.PixelFormat.Bgra8888,
                    Avalonia.Platform.AlphaFormat.Premul);

                using var lockedOut = avaloniaBitmap.Lock();
                unsafe
                {
                    Buffer.MemoryCopy(
                        (void*)skBitmap.GetPixels(),
                        (void*)lockedOut.Address,
                        lockedOut.RowBytes * lockedOut.Size.Height,
                        skBitmap.RowBytes * skBitmap.Height);
                }

                OpenPinWindowAction?.Invoke(
                    avaloniaBitmap,
                    captureBounds,
                    SelectionBorderColor,
                    SelectionBorderThickness,
                    false,
                    false,
                    null,
                    12.0,
                    null);
            }
            finally
            {
                CloseAction?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Translation.PinAllTranslations", ex);
        }
    }

    private static string BuildCombinedBlockText(System.Collections.Generic.IReadOnlyList<TranslatedBlock> blocks, Func<TranslatedBlock, string?> selector)
    {
        var builder = new System.Text.StringBuilder();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < blocks.Count; i++)
        {
            string? value = selector(blocks[i]);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            string dedupeKey = NormalizeCombinedBlockTextValue(value);
            if (dedupeKey.Length == 0 || !seen.Add(dedupeKey))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(value);
        }

        return builder.ToString();
    }

    private static string NormalizeCombinedBlockTextValue(string value)
    {
        return string.Concat(value.Where(static c => !char.IsWhiteSpace(c))).Trim();
    }

    private static int CountWrappedLines(string text, double usableWidth, Func<string, double> estimateTextWidth, out int explicitLineCount)
    {
        explicitLineCount = 0;
        int totalLines = 0;
        int lineStart = 0;

        while (lineStart <= text.Length)
        {
            int newlineIndex = text.IndexOf('\n', lineStart);
            string line;
            if (newlineIndex < 0)
            {
                line = text[lineStart..];
                lineStart = text.Length + 1;
            }
            else
            {
                line = text.Substring(lineStart, newlineIndex - lineStart);
                lineStart = newlineIndex + 1;
            }

            explicitLineCount++;
            double lineWidth = estimateTextWidth(line);
            totalLines += Math.Max(1, (int)Math.Ceiling(lineWidth / usableWidth));
        }

        return totalLines;
    }

    /// <summary>
    /// The text boxes of a grab of the whole screen, found in a copy at most
    /// <see cref="TranslationSearchCaptureMaxLongSide"/> px long, and the width and height of the copy they are measured
    /// in. All of it on the pool: the copy was made on the UI thread, which it kept for about 33 ms on a 1920x1080 or a
    /// 4K screen and 18 ms on two screens side by side (it costs by the copy's size; Ryzen 5 7535HS,
    /// <c>SnipWindowViewModelTranslationBitmapTests</c>).
    /// </summary>
    private static Task<(List<SKRectI> Boxes, int Width, int Height)> DetectWholeScreenTextAsync(
        GimmeCapture.Services.Core.Interfaces.IOCREngine engine, SKBitmap screen) => Task.Run(() =>
    {
        using SKBitmap? resized =
            CreateOptimizedTranslationBitmap(screen, 1, TranslationSearchCaptureMaxLongSide, out _);
        SKBitmap detection = resized ?? screen;
        return (engine.DetectText(detection), detection.Width, detection.Height);
    });

    internal static SKBitmap? CreateOptimizedTranslationBitmap(
        SKBitmap sourceBitmap,
        double baseScale,
        int maxLongSide,
        out double effectiveScale)
    {
        effectiveScale = baseScale;
        int longestSide = Math.Max(sourceBitmap.Width, sourceBitmap.Height);
        if (longestSide <= maxLongSide)
        {
            return null;
        }

        double ratio = (double)maxLongSide / longestSide;
        int targetWidth = Math.Max(1, (int)Math.Round(sourceBitmap.Width * ratio));
        int targetHeight = Math.Max(1, (int)Math.Round(sourceBitmap.Height * ratio));
        var resized = sourceBitmap.Resize(
            new SKImageInfo(targetWidth, targetHeight, sourceBitmap.ColorType, sourceBitmap.AlphaType),
            new SKSamplingOptions(SKCubicResampler.Mitchell));

        if (resized == null)
        {
            return null;
        }

        effectiveScale = baseScale * ratio;
        return resized;
    }

    // Lets go of OCR; the translation model stays loaded for the next press, here or in the next overlay. Nothing large
    // is freed here any more, so no working-set trim is asked for here: the model's and OCR's idle unloads each request
    // one once they free their memory.
    private void ReleaseTranslationHeavyResources(string phase)
    {
        if (_translationSession is TranslationSessionService concreteSession)
        {
            concreteSession.ReleaseHeavyResources();
            TranslationMemoryDiagnostics.Log(
                phase,
                ocrLoaded: concreteSession.IsOcrLoaded,
                ocrLanguage: concreteSession.LoadedOcrLanguage,
                llamaLoaded: concreteSession.IsLlamaLoaded);
            return;
        }

        TranslationMemoryDiagnostics.Log(phase);
    }

    private void LogTranslationMemoryState(string phase, int? selectionCount = null, Rect? selectionBounds = null, SKBitmap? bitmap = null)
    {
        if (_translationSession is TranslationSessionService concreteSession)
        {
            TranslationMemoryDiagnostics.Log(
                phase,
                ocrLoaded: concreteSession.IsOcrLoaded,
                ocrLanguage: concreteSession.LoadedOcrLanguage,
                llamaLoaded: concreteSession.IsLlamaLoaded,
                selectionCount: selectionCount,
                bitmap: bitmap,
                logicalBounds: selectionBounds);
            return;
        }

        TranslationMemoryDiagnostics.Log(
            phase,
            selectionCount: selectionCount,
            bitmap: bitmap,
            logicalBounds: selectionBounds);
    }
}
