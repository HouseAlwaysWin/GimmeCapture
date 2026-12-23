using Avalonia;
using GimmeCapture.Models;
using GimmeCapture.Services.Core.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using GimmeCapture.Services.Abstractions;
using SkiaSharp;
using GimmeCapture.Services.Platforms.Avalonia;
using GimmeCapture.ViewModels.Floating;

namespace GimmeCapture.ViewModels.Main;

public partial class SnipWindowViewModel
{
    private CancellationTokenSource? _quickOcrCts;
    private int _quickOcrRunning;

    private async Task ExecuteTextCopyAsync()
    {
        // Its end closes the overlay, and that would end a recording: the text copy hotkey reaches this during one too.
        if (_quickOcrService == null || _settings == null || !CanSwitchMode
            || SelectionRect.Width <= 0 || SelectionRect.Height <= 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _quickOcrRunning, 1, 0) != 0)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _quickOcrCts = cts;

        try
        {
            _isLocalProcessing = true;
            ShowProcessingOverlay = true;
            IsIndeterminate = true;
            ProcessingText = Localization["QuickOcrProcessing"];

            // Only a LIVE commit hides the overlay to grab clean pixels; a frozen one crops the still in place and
            // leaves the overlay up (see OverlaySurface.CommitCoreAsync). Read before the commit, because that is
            // the state the commit will act on.
            bool overlayWillBeHidden = !Surface.IsFrozen;

            using var bitmap = await Surface.CommitPlainAsync(cts.Token);

            // The standalone "recognizing…" spinner stands in for the in-overlay one ONLY while the overlay is
            // hidden — it hosts ShowProcessingOverlay, so hiding it takes that spinner away and the multi-second
            // recognition would look like a freeze. While frozen the overlay is still up and already showing its
            // own spinner, so this would be a second one on screen. Shown AFTER the capture either way, so it is
            // never grabbed into the OCR image; OCR runs on a background thread so the spinner stays animated.
            if (overlayWillBeHidden)
            {
                ShowProcessingWindowAction?.Invoke();
            }

            var result = await _quickOcrService.RecognizeAsync(
                bitmap,
                _settings.SourceLanguage,
                _settings.OcrTextLayout,
                cts.Token);

            switch (result.Status)
            {
                case QuickOcrStatus.Success:
                    bool copied = await _captureService.CopyToClipboardAsync(result.Text);
                    string statusKey = copied ? "QuickOcrCopied" : "QuickOcrCopyFailed";
                    if (copied && _settings.SaveOcrTextToFile)
                    {
                        // Best-effort side channel: also persist the text as a .txt in the save directory
                        // (same fallback as screenshot auto-save when no directory is configured).
                        var exportDir = _settings.SaveDirectory;
                        if (string.IsNullOrEmpty(exportDir))
                        {
                            exportDir = System.IO.Path.Combine(
                                System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyPictures),
                                "GimmeCapture");
                        }

                        string? exportedPath = await OcrTextExportService.WriteAsync(
                            result.Text, exportDir, _settings.FileNameTemplate);
                        statusKey = exportedPath != null ? "QuickOcrSavedToFile" : "QuickOcrSaveFailed";
                    }
                    _host.SetOcrStatus(statusKey, result.Language);
                    break;
                case QuickOcrStatus.ModuleMissing:
                    _host.SetStatus("QuickOcrModuleMissing");
                    _host.RequestOpenModulesAction?.Invoke();
                    break;
                case QuickOcrStatus.NoText:
                    _host.SetOcrStatus("QuickOcrNoText", result.Language);
                    break;
                default:
                    _host.SetStatus("QuickOcrFailed");
                    break;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Expected when the snip window is closed while OCR is still running.
        }
        finally
        {
            if (ReferenceEquals(_quickOcrCts, cts))
            {
                _quickOcrCts = null;
            }

            Volatile.Write(ref _quickOcrRunning, 0);
            _isLocalProcessing = false;
            ShowProcessingOverlay = false;
            HideProcessingWindowAction?.Invoke();
            CloseAction?.Invoke();
        }
    }

    // Test hook: drives the private Quick-OCR text-copy flow directly (the production trigger posts it to the
    // dispatcher), so the processing-spinner ordering/teardown invariants can be unit-tested without a UI thread.
    internal Task RunQuickOcrTextCopyForTestAsync() => ExecuteTextCopyAsync();


    private async Task ExecuteCopyAsync()
    {
        // If recording is processing, ignore copy command to prevent overwriting with screenshot
        if (_isProcessingRecording) return;

        // If recording is active or we are in recording mode with a valid path, use CopyRecording
        if (CurrentMode == SnipMode.Recording)
        {
            var lastPath = _recordingService?.LastRecordingPath;
            bool hasVideo = !string.IsNullOrEmpty(lastPath) && System.IO.File.Exists(lastPath);

            if (RecState == RecordingState.Recording || RecState == RecordingState.Paused || hasVideo)
            {
                await CopyRecording();
                return;
            }
        }

        if (SelectionRect.Width > 0 && SelectionRect.Height > 0)
        {
            await RunCaptureActionAsync(CaptureMode.Copy, ExecuteCopyCaptureAsync);
        }
    }

    /// <summary>
    /// Toolbar "freeze screen" button: toggles THIS overlay's freeze state live, with immediate effect — unlike the
    /// FreezeScreenOnScreenshot setting, which only decides the initial state of the NEXT capture. The surface owns
    /// the mode gate, the grab, the ownership transfer and the fall-back-to-live when the still can't be shown;
    /// all that is left here is re-running the Win32 region logic so the overlay becomes opaque (or see-through).
    /// NOTE: freezing here happens AFTER the overlay is already up, so it can't recover a shell "light dismiss"
    /// popup (tray flyout / Start menu) the overlay already closed — that still needs the setting ON so the still
    /// predates the overlay. This button freezes/holds whatever is currently on screen.
    /// </summary>
    internal async Task ToggleFreezeFrameLiveAsync()
    {
        if (Surface.IsFrozen)
        {
            Surface.ReturnToLive();
        }
        else
        {
            await Surface.FreezeAsync(Geometry);
        }

        RefreshInteractionRegion();
        await RetakeDrawingSnapshotAsync();
    }

    /// <summary>
    /// How long the post-commit work in <see cref="RunCaptureCommitAsync"/> may run before the stand-in spinner
    /// appears. Long enough that an ordinary fast copy/save never flashes a window on screen, short enough that
    /// nobody can paste inside it.
    /// </summary>
    private TimeSpan _standaloneSpinnerDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Test seam: pins the anti-flash delay so a test asserts on the branch it means to, instead of racing a
    /// wall-clock timer on a loaded machine. Zero to make the stand-in appear at once, or a long delay to prove
    /// it never appears. Production never calls this.
    /// </summary>
    internal void UseStandaloneSpinnerDelayForTest(TimeSpan delay) => _standaloneSpinnerDelay = delay;

    /// <summary>
    /// The shared capture ritual: spinner up, commit the selection, hand the bitmap to <paramref name="consume"/>,
    /// then tear down and close. Copy / Save / Pin used to each re-implement these five beats, and whichever one
    /// drifted silently bypassed freeze-frame — so the ritual being a single entry point is the point, not a
    /// line-count saving.
    /// </summary>
    /// <param name="statusKey">Localization key for the processing spinner, or null for no spinner (Pin).</param>
    private async Task RunCaptureCommitAsync(string? statusKey, Func<SKBitmap, Task> consume)
    {
        bool showsSpinner = statusKey != null;
        var spinnerCts = new CancellationTokenSource();
        Task? standaloneSpinner = null;

        try
        {
            if (showsSpinner)
            {
                _isLocalProcessing = true;
                ShowProcessingOverlay = true;
                IsIndeterminate = true;
                ProcessingText = Localization[statusKey!] ?? "Processing...";
            }

            // Only a LIVE commit hides the overlay to grab clean pixels; a frozen one crops the still in place and
            // leaves the overlay — and the spinner it hosts — on screen. Read before the commit, because that is
            // the state the commit will act on.
            bool overlayWillBeHidden = !Surface.IsFrozen;

            // The spinner is safe to raise BEFORE the commit: on the live path the surface hides the overlay
            // before grabbing, and on the frozen path the pixels come from a still, so it can't be captured either.
            using var bitmap = await Surface.CommitAsync();

            // A live commit took the overlay off screen and the in-overlay spinner with it, so nothing marks the
            // work that follows. That matters because the clipboard still holds its PREVIOUS content until the
            // write lands, and the write can take seconds while another app holds the clipboard open — a user
            // looking at a cleared screen assumes the copy is done and pastes the previous capture. Stand a
            // separate always-on-top spinner in for the hidden one, after a delay so a fast copy never flashes it.
            // Raised AFTER the capture either way, so it is never grabbed into the image.
            if (showsSpinner && overlayWillBeHidden)
            {
                standaloneSpinner = ShowStandaloneSpinnerAfterDelayAsync(spinnerCts.Token);
            }

            await consume(bitmap);
        }
        finally
        {
            if (standaloneSpinner != null)
            {
                // Cancel first, then let the delay task settle, so a spinner cannot be raised after this teardown.
                spinnerCts.Cancel();
                try
                {
                    await standaloneSpinner;
                }
                catch (OperationCanceledException)
                {
                    // Expected: consume() finished before the delay elapsed.
                }

                HideProcessingWindowAction?.Invoke();
            }

            spinnerCts.Dispose();
            PersistTranslatedSelectionsAfterCaptureIfNeeded();
            if (showsSpinner)
            {
                _isLocalProcessing = false;
                ShowProcessingOverlay = false;
            }
            CloseAction?.Invoke();
        }
    }

    /// <summary>Longest edge of the copy-confirmation thumbnail, in pixels.</summary>
    private const int ClipboardPreviewMaxEdge = 160;

    private Func<SKBitmap, Avalonia.Media.Imaging.Bitmap?> _clipboardPreviewFactory = TryCreateClipboardPreview;

    /// <summary>
    /// Test seam: building the thumbnail needs an Avalonia render platform, which the ViewModel tests do not
    /// stand up (same reason as <see cref="Rendering.OverlaySurface.UseHeadlessBackdropForTest"/>). Lets a test
    /// assert WHEN a preview is asked for without needing one to exist. Production never calls this.
    /// </summary>
    internal void UseClipboardPreviewFactoryForTest(Func<SKBitmap, Avalonia.Media.Imaging.Bitmap?> factory) =>
        _clipboardPreviewFactory = factory;

    /// <summary>
    /// A small detached copy of what was just written to the clipboard, for the confirmation toast. Detached
    /// because the capture bitmap is disposed as soon as the capture ritual returns, and downscaled because this
    /// is a 56px thumbnail that may outlive several more captures. Null (and only that) if it cannot be built —
    /// a missing thumbnail must never cost the user the confirmation itself.
    /// </summary>
    private static Avalonia.Media.Imaging.Bitmap? TryCreateClipboardPreview(SKBitmap source)
    {
        try
        {
            if (source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            int longestEdge = Math.Max(source.Width, source.Height);
            double scale = Math.Min(1.0, (double)ClipboardPreviewMaxEdge / longestEdge);
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));

            using var scaled = source.Resize(
                new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear));
            if (scaled == null)
            {
                return null;
            }

            return FloatingBitmapConversionHelper.TryCreateDetachedBitmapFromSkBitmap(
                scaled, out var preview, out _)
                ? preview
                : null;
        }
        catch (Exception ex)
        {
            AppLog.Warning("SnipCapture.ClipboardPreview", ex);
            return null;
        }
    }

    private async Task ShowStandaloneSpinnerAfterDelayAsync(CancellationToken ct)
    {
        await Task.Delay(_standaloneSpinnerDelay, ct);

        // The delay can complete just as the work finishes; don't raise a spinner the teardown has already
        // decided against. (Even if it slipped through, the finally hides it — this only avoids the flash.)
        ct.ThrowIfCancellationRequested();
        ShowProcessingWindowAction?.Invoke();
    }

    // "Copying to clipboard…" rather than a generic "Processing…": the clipboard keeps its PREVIOUS content until
    // the write lands, so the spinner's job is to say what is unfinished, not just that something is.
    private Task ExecuteCopyCaptureAsync() => RunCaptureCommitAsync("StatusCopyingToClipboard", async bitmap =>
    {
        // One PNG for the clipboard and the history copy, with the fast settings, off the UI thread. The clipboard
        // encoded one at full compression and the history another, and the overlay stayed up for both: 342 + 350 ms
        // on a 1920x1080 desktop, against 73 ms now, for a PNG 17% larger (SnipCopyProbeTests).
        byte[]? png = await Task.Run(() => EncodeCopyPng(bitmap));

        // A clipboard write that loses the race for the clipboard leaves the PREVIOUS content in place, so
        // reporting an unconditional "copied" here is what made the next paste silently yield the previous
        // capture. Report what actually happened; the capture is still persisted to history either way.
        bool copied = png != null && await _captureService.CopyPngToClipboardAsync(png);

        // The confirmation carries a thumbnail of what landed, so the answer to "what am I about to paste?" is
        // on screen instead of something you have to paste to find out. Built here because the ritual disposes
        // `bitmap` on the way out — the thumbnail is detached, and SetCopyStatus owns it from this point.
        _host.SetCopyStatus(copied, copied ? _clipboardPreviewFactory(bitmap) : null);

        // Copies are clipboard-only by default; when history is on, persist a managed copy so it
        // shows up in the history panel (and is cleaned up on remove/prune). Not waited for: nothing on screen
        // depends on it, so the overlay closes once the clipboard has the picture.
        if (png != null && _settings != null && _settings.EnableHistory && CopyHistory is { } keep)
        {
            keep(png).Forget("CaptureHistory.AddCopy");
        }
    });

    private static byte[]? EncodeCopyPng(SKBitmap bitmap)
    {
        if (FloatingBitmapConversionHelper.TryEncodeSkBitmap(
                bitmap, SKEncodedImageFormat.Png, 100, out var png, out var error, fastPng: true))
        {
            return png;
        }

        AppLog.Warning("SnipCapture.CopyEncode", error ?? "The capture could not be encoded.");
        return null;
    }

    private Func<byte[], Task>? _copyHistoryForTest;

    /// <summary>
    /// Test seam: where a copy's PNG goes when history is on, which without the app's services (the ViewModel tests
    /// have none) is nowhere. Production never calls this.
    /// </summary>
    internal void UseCopyHistoryForTest(Func<byte[], Task> keep) => _copyHistoryForTest = keep;

    private Func<byte[], Task>? CopyHistory => _copyHistoryForTest
        ?? (_services is { } services ? png => KeepCopyInHistoryAsync(services.CaptureHistory, png) : null);

    /// <summary>Writes a copy's PNG, as the clipboard got it, into the history's own folder and adds it there.</summary>
    internal static async Task KeepCopyInHistoryAsync(CaptureHistoryService history, byte[] png)
    {
        string copyPath = await Task.Run(() =>
        {
            string path = history.CreateManagedCapturePath("png");
            System.IO.File.WriteAllBytes(path, png);
            return path;
        });
        await history.AddImageAsync(copyPath, CaptureHistorySource.PlainCopy);
    }

    // Test hook: drives the private copy-capture flow directly (the production trigger is a ReactiveCommand), so
    // the shared commit ritual can be unit-tested without a UI thread — specifically that a frozen commit reads
    // the still instead of hiding the overlay and grabbing live.
    internal Task RunCopyCaptureForTestAsync() => ExecuteCopyCaptureAsync();

    private async Task ExecuteSaveAsync()
    {
        // If recording is active, stop recording instead of saving screenshot
        if (RecState == RecordingState.Recording || RecState == RecordingState.Paused)
        {
            await StopRecording();
            return;
        }

        if (SelectionRect.Width > 0 && SelectionRect.Height > 0)
        {
            Task? write = null;
            await RunCaptureCommitAsync("StatusSaving", async bitmap =>
            {
                string? path = await ChooseSavePathAsync();
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }

                // The overlay closes as soon as the file has a name, and the file is written after: its encode, a PNG at
                // full compression (0.35 s for a 1920x1080 screen), held a frozen overlay up. The write gets a copy of the
                // picture, as the overlay's close disposes the one it hands out.
                SKBitmap? picture = bitmap.Copy();
                if (picture == null)
                {
                    await WriteSavedCaptureAsync(bitmap, path);
                    return;
                }

                write = WriteSavedCaptureAsync(picture, path, disposePicture: true);
            });

            if (write != null)
            {
                await write;
            }
        }
    }

    // Where a Save writes: the save folder under a generated name with AutoSave on, otherwise the file the user picks
    // (null when they cancel), and the Pictures folder when there is no one to ask.
    private async Task<string?> ChooseSavePathAsync()
    {
        if (_settings != null && _settings.AutoSave)
        {
            var dir = _settings.SaveDirectory;
            if (string.IsNullOrEmpty(dir))
            {
                dir = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyPictures), "GimmeCapture");
            }
            FileLocationService.EnsureDirectory(dir, "SnipCapture.EnsureSaveDirectory");

            return System.IO.Path.Combine(dir, CaptureFileNameService.BuildFileName("png", _settings.FileNameTemplate));
        }

        if (PickSaveFileAction != null)
        {
            return await PickSaveFileAction.Invoke();
        }

        var fileName = CaptureFileNameService.BuildFileName("png", _settings?.FileNameTemplate);
        return System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyPictures), fileName);
    }

    // Writes a Save's file, then says so, adds it to the history and shows it in its folder.
    private async Task WriteSavedCaptureAsync(SKBitmap picture, string path, bool disposePicture = false)
    {
        try
        {
            await _captureService.SaveToFileAsync(picture, path);
        }
        finally
        {
            if (disposePicture)
            {
                picture.Dispose();
            }
        }

        _host.SetStatus("StatusSaved");
        AppLog.Debug("SnipWindowViewModel.Capture", $"Saved to {path}");
        _services?.CaptureHistory.AddImageAsync(path).Forget("CaptureHistory.AddImage");
        if (_settings?.RevealAfterSave ?? true)
        {
            FileLocationService.RevealInFileExplorer(path);
        }
    }

    // Test hook: drives the private Save flow directly, as RunCopyCaptureForTestAsync does the copy's.
    internal Task RunSaveCaptureForTestAsync() => ExecuteSaveAsync();

    private async Task ExecutePinAsync(bool runAI = false, bool initialInteractive = false)
    {
        // During manual scrolling capture the Pin key (F6) finishes the session instead of pinning.
        if (_manualScrollActive)
        {
            FinishManualScrollCapture(cancelled: false);
            return;
        }

        AppLog.Debug("SnipWindowViewModel.Capture", $"[SnipWindowViewModel] Pin() called. runAI={runAI}, SelectionRect={SelectionRect}");
        // Guard: If AI is disabled globally, prevent running it
        if (runAI && (_settings == null || !_settings.EnableAI))
        {
            runAI = false;
        }

        // Recording mode owns its own recording path. Do not consume a stale
        // LastRecordingPath left by a previously closed SnipWindow.
        if (CurrentMode == SnipMode.Recording)
        {
            bool hasCurrentRecording = !string.IsNullOrEmpty(_currentRecordingPath)
                                       && System.IO.File.Exists(_currentRecordingPath);

            switch (ResolveRecordingPinAction(RecState, CurrentState, hasCurrentRecording))
            {
                case RecordingPinAction.StartRecording:
                    await StartRecording();
                    break;
                case RecordingPinAction.PinRecording:
                    await PinRecording();
                    break;
            }

            return;
        }

        if (SelectionRect.Width > 0 && SelectionRect.Height > 0)
        {
            await RunCaptureActionAsync(
                CaptureMode.Pin,
                () => ExecutePinCaptureAsync(runAI, initialInteractive));
        }
    }

    // Pin passes no status key: it opens a floating window immediately and never showed a processing spinner.
    private Task ExecutePinCaptureAsync(bool runAI, bool initialInteractive) =>
        RunCaptureCommitAsync(null, async skBitmap =>
        {
            var avaloniaBitmap = _pinBitmapFactory(skBitmap);
            OpenPinWindowAction?.Invoke(avaloniaBitmap, SelectionRect, SelectionBorderColor, SelectionBorderThickness, runAI, initialInteractive, null, 12.0, null);

            // Opening the pin and closing this overlay were one UI job, about 85 ms on a published build, so the pin
            // was not drawn and no key was handled until the overlay's teardown had finished too. Let the pin's
            // layout and first frame run first; the close in RunCaptureCommitAsync is then a job of its own.
            if (WaitForRenderAction != null)
            {
                await WaitForRenderAction();
            }
        });

    private Func<SKBitmap, Avalonia.Media.Imaging.Bitmap> _pinBitmapFactory = ToAvaloniaBitmap;

    /// <summary>
    /// Test seam, for the same reason as <see cref="UseClipboardPreviewFactoryForTest"/>: the pin's Avalonia bitmap
    /// needs a render platform the ViewModel tests do not stand up. Production never calls this.
    /// </summary>
    internal void UsePinBitmapFactoryForTest(Func<SKBitmap, Avalonia.Media.Imaging.Bitmap> factory) =>
        _pinBitmapFactory = factory;

    // Test hook: drives the private pin-capture flow directly, like RunCopyCaptureForTestAsync.
    internal Task RunPinCaptureForTestAsync() => ExecutePinCaptureAsync(runAI: false, initialInteractive: false);

    /// <summary>Copies a physical-pixel SKBitmap into an Avalonia bitmap without a PNG stream roundtrip.
    /// The caller keeps ownership of <paramref name="skBitmap"/>.</summary>
    private static Avalonia.Media.Imaging.WriteableBitmap ToAvaloniaBitmap(SKBitmap skBitmap)
    {
        var avaloniaBitmap = new Avalonia.Media.Imaging.WriteableBitmap(
            new Avalonia.PixelSize(skBitmap.Width, skBitmap.Height),
            new Avalonia.Vector(96, 96),
            Avalonia.Platform.PixelFormat.Bgra8888,
            Avalonia.Platform.AlphaFormat.Premul);

        using (var lockedOut = avaloniaBitmap.Lock())
        {
            unsafe
            {
                Buffer.MemoryCopy(
                    (void*)skBitmap.GetPixels(),
                    (void*)lockedOut.Address,
                    lockedOut.RowBytes * lockedOut.Size.Height,
                    skBitmap.RowBytes * skBitmap.Height);
            }
        }

        return avaloniaBitmap;
    }

    private Task ExecuteScrollingCapture()
    {
        if (CurrentMode == SnipMode.Recording || CurrentMode == SnipMode.Translation)
        {
            return Task.CompletedTask;
        }

        if (SelectionRect.Width > 0 && SelectionRect.Height > 0)
        {
            // Manual scrolling capture: user scrolls the target by hand, F6 finishes.
            return StartManualScrollCaptureAsync();
        }

        return Task.CompletedTask;
    }

    // Converts a stitched physical-pixel SKBitmap into an Avalonia bitmap and opens it as a
    // pinned floating window (sizing/fit-to-screen handled inside OpenPinWindowAction).
    // The caller owns and disposes the source SKBitmap.
    internal void OpenStitchedPin(SKBitmap skBitmap)
    {
        if (skBitmap == null || skBitmap.Width <= 0 || skBitmap.Height <= 0)
        {
            return;
        }

        var avaloniaBitmap = ToAvaloniaBitmap(skBitmap);

        // The stitched bitmap is in physical pixels; present it at logical size so DPI matches. The pin
        // window (viewport) matches the original selection, and the full-height stitch scrolls inside it —
        // so the viewport rect is the selection and the scrollable content is the whole stitched image.
        double scaling = VisualScaling <= 0 ? 1.0 : VisualScaling;
        var viewportRect = new Rect(
            SelectionRect.X,
            SelectionRect.Y,
            SelectionRect.Width,
            SelectionRect.Height);
        var contentSize = new Avalonia.Size(skBitmap.Width / scaling, skBitmap.Height / scaling);

        OpenPinWindowAction?.Invoke(
            avaloniaBitmap, viewportRect, SelectionBorderColor, SelectionBorderThickness, false, false, null, 12.0, contentSize);
    }

    private async Task RunCaptureActionAsync(CaptureMode mode, Func<Task> captureAsync)
    {
        // An overlay opened without a host captures at once (NullSnipWindowHost).
        var result = await _host.RunCaptureActionAsync(mode, captureAsync);
        if (result != CaptureLaunchResult.Launched)
        {
            ShowAction?.Invoke();
            FocusWindowAction?.Invoke();
        }
    }

    private void PersistTranslatedSelectionsAfterCaptureIfNeeded()
    {
        if (CurrentMode != SnipMode.Translation)
        {
            return;
        }

        PersistTranslationSelectionsAction?.Invoke();
    }

    private IReadOnlyList<UserSelectionRect> GetTranslationSelectionsForCapture()
    {
        var detachedSelections = TranslationResultLayer?.GetCaptureSelectionSnapshots(
            ScreenOffset,
            VisualScaling) ?? System.Array.Empty<UserSelectionRect>();

        if (detachedSelections.Count == 0)
        {
            return UserSelections;
        }

        return UserSelections.Concat(detachedSelections).ToList();
    }
}
