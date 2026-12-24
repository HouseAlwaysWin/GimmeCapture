using Avalonia;
using Avalonia.Threading;
using GimmeCapture.Models;
using ReactiveUI;
using ReactiveUI.Reactive;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.Services.Core.AI;
using GimmeCapture.Services.Core;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.Core.Interaction;
using GimmeCapture.Services.Core.Rendering;
using GimmeCapture.Services.OCR;
using GimmeCapture.Services.Platforms.Avalonia;

namespace GimmeCapture.ViewModels.Main;

public partial class SnipWindowViewModel
{
    private readonly HoverRectangleAnimationController _hoverAnimationController = new(TimeSpan.FromMilliseconds(120), dashSpeed: -20.0);
    private readonly DispatcherTimer _hoverAnimationTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private IReadOnlyList<WindowCandidate> _windowCandidates = [];
    private WindowCandidate? _currentHoverCandidate;
    private OcrCandidate? _currentHoverOcrCandidate;
    private IReadOnlyList<Rect> _ocrRawRects = [];
    private IReadOnlyList<OcrCandidate> _ocrLineCandidates = [];
    private IReadOnlyList<OcrCandidate> _ocrParagraphCandidates = [];
    // The frozen still the stored OCR results were detected on; null when they came from the live screen or there are
    // none. Compared by reference only, never read: a still never changes, so its results stay right for it.
    private SkiaSharp.SKBitmap? _ocrResultsStill;
    private IReadOnlyList<Rect> _translationOcrRawRects = [];
    private IReadOnlyList<OcrCandidate> _translationOcrLineCandidates = [];
    private IReadOnlyList<OcrCandidate> _translationOcrParagraphCandidates = [];
    private OcrCandidate? _currentHoverTranslationOcrCandidate;
    private Rect _translationOcrCacheViewportRect;
    private PixelPoint _translationOcrCacheScreenOffset;
    private double _translationOcrCacheVisualScaling = -1;
    private bool _translationOcrCacheValid;
    private bool _isTranslationOcrSearchActive;
    private bool _isTranslationOcrScanRunning;
    private string? _currentHoverKey;
    private DateTime _lastHoverAnimationTickUtc;

    private Rect _hoverTargetRect;
    public Rect HoverTargetRect
    {
        get => _hoverTargetRect;
        private set => this.RaiseAndSetIfChanged(ref _hoverTargetRect, value);
    }

    /// <summary>
    /// Screenshot/recording AI candidate boxes, plus OCR raw rect debug overlay in translation mode.
    /// </summary>
    public bool IsAiScanCandidateLayerVisible =>
        _settings?.ShowAIScanBox == true &&
        ((CurrentState == SnipState.Detecting && CurrentMode != SnipMode.Translation && OffersTextCandidates)
         || (CurrentMode == SnipMode.Translation && ShowOcrResult));

    /// <summary>
    /// Whether the overlay offers the text the OCR scan finds (its lines and paragraphs) to pick. A scrolling capture
    /// does not: it picks the area that scrolls, a window or a pane. There a text line under the pointer won the hover
    /// over the chat around it, so a click started the capture on that one line, and each opening loaded the detector
    /// (~0.2 s) and read both screens (~0.4 s) for boxes nobody wanted.
    /// </summary>
    internal bool OffersTextCandidates => AutoActionMode != SnipAutoAction.ScrollingCapture;

    /// <summary>
    /// Win32 window/control snap candidate boxes. Always false in translation mode.
    /// </summary>
    public bool IsWindowSnapCandidateLayerVisible =>
        CurrentState == SnipState.Detecting && CurrentMode != SnipMode.Translation;

    // The candidate boxes the overlay outlines (CandidateBoxesLayer), each list replaced whole: one change for a scan's
    // hundred boxes, where adding them one at a time to a collection had each bring its own container in.
    private IReadOnlyList<Rect> _windowRects = [];
    private IReadOnlyList<Rect> _aiScanRects = [];
    private IReadOnlyList<Rect> _translationOcrSearchRects = [];

    public IReadOnlyList<Rect> WindowRects
    {
        get => _windowRects;
        private set => this.RaiseAndSetIfChanged(ref _windowRects, value);
    }

    public IReadOnlyList<Rect> AIScanRects
    {
        get => _aiScanRects;
        private set => this.RaiseAndSetIfChanged(ref _aiScanRects, value);
    }

    public IReadOnlyList<Rect> TranslationOcrSearchRects
    {
        get => _translationOcrSearchRects;
        private set => this.RaiseAndSetIfChanged(ref _translationOcrSearchRects, value);
    }

    // Test seam: Translate mode's search boxes as a search would have left them on screen.
    internal void ShowTranslationOcrSearchRectsForTest(IReadOnlyList<Rect> rects) => TranslationOcrSearchRects = rects;
    private readonly IWindowDetectionService _detectionService;

    private Rect _animatedHoverRect;
    public Rect AnimatedHoverRect
    {
        get => _animatedHoverRect;
        private set
        {
            this.RaiseAndSetIfChanged(ref _animatedHoverRect, value);
            this.RaisePropertyChanged(nameof(IsHoverPreviewVisible));
        }
    }

    private double _hoverDashOffset;
    public double HoverDashOffset
    {
        get => _hoverDashOffset;
        private set => this.RaiseAndSetIfChanged(ref _hoverDashOffset, value);
    }

    /// <summary>
    /// Whether this run draws on the processor (software rendering), as <c>SnipWindowFactory</c> passes on: the hover
    /// outline is then paced for it (<see cref="HoverRectangleAnimationController.Economical"/>).
    /// </summary>
    internal bool IsSoftwareRendered
    {
        get => _hoverAnimationController.Economical;
        set => _hoverAnimationController.Economical = value;
    }

    public bool IsHoverPreviewVisible =>
        CurrentMode != SnipMode.Translation
        && CurrentState == SnipState.Detecting
        && !IsDrawingMode
        && RecState == RecordingState.Idle
        && AnimatedHoverRect.Width > 0
        && AnimatedHoverRect.Height > 0;

    public bool IsTranslationOcrSearchActive
    {
        get => _isTranslationOcrSearchActive;
        private set => this.RaiseAndSetIfChanged(ref _isTranslationOcrSearchActive, value);
    }

    private void InitializeWindowSnapHoverAnimation()
    {
        _hoverAnimationTimer.Tick += (_, _) => AdvanceWindowSnapHoverAnimation();
    }

    /// <summary>
     /// Clears screenshot/recording AI candidate boxes and hover preview. Not used in translation mode.
     /// </summary>
    private void ClearAiScanOverlayState()
    {
        AIScanRects = [];
        _ocrRawRects = [];
        _ocrLineCandidates = [];
        _ocrParagraphCandidates = [];
        _ocrResultsStill = null;
        DismissWindowSnapHoverPreview(preserveTargetRect: false);
        _scanCts?.Cancel();
    }

    private void ClearTranslationOcrSearchOverlay()
    {
        TranslationOcrSearchRects = [];
        _currentHoverTranslationOcrCandidate = null;
        IsTranslationOcrSearchActive = false;
    }

    private void InvalidateTranslationOcrSearchCache()
    {
        _translationOcrCacheValid = false;
        _translationOcrRawRects = [];
        _translationOcrLineCandidates = [];
        _translationOcrParagraphCandidates = [];
        _currentHoverTranslationOcrCandidate = null;
        TranslationOcrSearchRects = [];
    }

    private void RefreshTranslationOcrSearchRects()
    {
        TranslationOcrSearchRects = !IsTranslationOcrSearchActive || CurrentMode != SnipMode.Translation
            ? []
            : _translationOcrLineCandidates.AsValueEnumerable().Select(candidate => candidate.Bounds).ToArray();
    }

    private bool IsTranslationOcrCacheCurrent()
    {
        if (!_translationOcrCacheValid)
        {
            return false;
        }

        return _translationOcrCacheViewportRect == new Rect(0, 0, ViewportSize.Width, ViewportSize.Height)
            && _translationOcrCacheScreenOffset == ScreenOffset
            && Math.Abs(_translationOcrCacheVisualScaling - VisualScaling) < 0.0001;
    }

    private async Task EnsureTranslationOcrSearchCandidatesAsync(bool forceRefresh = false)
    {
        if (CurrentMode != SnipMode.Translation || _settings == null || _services == null || _translationSession == null)
        {
            return;
        }

        if (!forceRefresh && IsTranslationOcrCacheCurrent())
        {
            RefreshTranslationOcrSearchRects();
            return;
        }

        if (_isTranslationOcrScanRunning)
        {
            return;
        }

        _isTranslationOcrScanRunning = true;
        ShowTopLoadingBar = true;
        IsIndeterminate = true;

        try
        {
            if (!await EnsureTranslationEngineReadyAsync())
            {
                return;
            }

            bool ready = await _translationSession.EnsureOcrReadyAsync(_settings.SourceLanguage);
            if (!ready)
            {
                return;
            }

            var fullScreenRect = new Rect(0, 0, ViewportSize.Width, ViewportSize.Height);
            // Exclude the overlay from capture ONLY around this full-screen grab, so OCR doesn't pick up its own
            // toolbar / loading bar / existing translation boxes. The overlay is NOT excluded continuously (that
            // grays a Chromium window underneath — see SnipWindow.ApplyRecordingScreenCaptureAffinity); the View
            // wrapper toggles WDA_EXCLUDEFROMCAPTURE per-grab and restores WDA_NONE afterwards.
            Func<Task<SkiaSharp.SKBitmap>> grabFullScreen =
                () => _captureService.CaptureScreenAsync(fullScreenRect, ScreenOffset, VisualScaling, false);
            using var bitmap = RunTranslationOcrGrabExcludedAsync != null
                ? await RunTranslationOcrGrabExcludedAsync(grabFullScreen)
                : await grabFullScreen();
            if (bitmap == null)
            {
                return;
            }

            LogTranslationMemoryState("translation-ocr-search-capture", bitmap: bitmap);

            using var ocrEngine = _ocrEngineFactory.Create(_services.AIResources, _services.SettingsService, _services.OcrRuntime);
            await ocrEngine.EnsureLoadedAsync(_services.SettingsService.Settings.SourceLanguage);
            var (textBoxes, detectionWidth, detectionHeight) = await DetectWholeScreenTextAsync(ocrEngine, bitmap);

            double scaleX = ViewportSize.Width / detectionWidth;
            double scaleY = ViewportSize.Height / detectionHeight;
            var rawLogicalRects = new List<Rect>(textBoxes.Count);
            var toolbarRect = GetTranslationToolbarRect();

            foreach (var box in textBoxes)
            {
                var bounds = new Rect(
                    box.Left * scaleX,
                    box.Top * scaleY,
                    box.Width * scaleX,
                    box.Height * scaleY);

                if (bounds.Width <= 10 || bounds.Height <= 5)
                {
                    continue;
                }

                if (toolbarRect.HasValue && bounds.Intersects(toolbarRect.Value))
                {
                    continue;
                }

                rawLogicalRects.Add(bounds);
            }

            var grouped = OcrCandidateGrouper.Group(rawLogicalRects);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _translationOcrRawRects = grouped.RawRects;
                _translationOcrLineCandidates = grouped.LineCandidates;
                _translationOcrParagraphCandidates = grouped.ParagraphCandidates;
                _translationOcrCacheViewportRect = fullScreenRect;
                _translationOcrCacheScreenOffset = ScreenOffset;
                _translationOcrCacheVisualScaling = VisualScaling;
                _translationOcrCacheValid = true;
                RefreshTranslationOcrSearchRects();
            });
        }
        finally
        {
            _isTranslationOcrScanRunning = false;
            ShowTopLoadingBar = false;
            IsIndeterminate = false;
        }
    }

    private Rect? GetTranslationToolbarRect()
    {
        if (ToolbarWidth <= 0 || ToolbarHeight <= 0)
        {
            return null;
        }

        double tbLeft = TranslationToolbarLeft >= 0
            ? TranslationToolbarLeft
            : (ViewportSize.Width - (ToolbarWidth > 0 ? ToolbarWidth : 200)) / 2;
        double tbTop = TranslationToolbarTop;
        double tbWidth = ToolbarWidth > 0 ? ToolbarWidth + 20 : 220;
        double tbHeight = ToolbarHeight > 0 ? ToolbarHeight + 10 : 55;
        return new Rect(tbLeft, tbTop, tbWidth, tbHeight);
    }

    internal bool TryMaterializeTranslationOcrCandidateAtPoint(Point point)
    {
        if (CurrentMode != SnipMode.Translation || (_translationOcrParagraphCandidates.Count == 0 && _translationOcrLineCandidates.Count == 0))
        {
            return false;
        }

        var candidate = OcrCandidateHitTester.SelectTranslationCandidate(
            point,
            _translationOcrParagraphCandidates,
            _translationOcrLineCandidates,
            _currentHoverTranslationOcrCandidate);
        if (candidate == null)
        {
            _currentHoverTranslationOcrCandidate = null;
            return false;
        }

        _currentHoverTranslationOcrCandidate = candidate;
        return TryMaterializeTranslationOcrCandidate(candidate);
    }

    private bool TryMaterializeTranslationOcrCandidate(OcrCandidate candidate)
    {
        Rect candidateBounds = ResolveTranslationCandidateBounds(candidate);

        foreach (var existing in UserSelections)
        {
            if (existing.IsAudioPanel)
            {
                continue;
            }

            if (Math.Abs(existing.Bounds.X - candidateBounds.X) < 0.5
                && Math.Abs(existing.Bounds.Y - candidateBounds.Y) < 0.5
                && Math.Abs(existing.Bounds.Width - candidateBounds.Width) < 0.5
                && Math.Abs(existing.Bounds.Height - candidateBounds.Height) < 0.5)
            {
                return false;
            }
        }

        UserSelections.Add(new UserSelectionRect { Bounds = candidateBounds });
        RefreshInteractionRegion();
        return true;
    }

    private Rect ResolveTranslationCandidateBounds(OcrCandidate candidate)
    {
        if (candidate.Kind != OcrCandidateKind.Line)
        {
            return candidate.Bounds;
        }

        var siblingLines = _translationOcrLineCandidates.AsValueEnumerable()
            .Where(line => line.GroupId == candidate.GroupId)
            .OrderBy(line => line.Bounds.Y)
            .ToList();

        int selectedIndex = siblingLines.FindIndex(line => line.IsSameIdentity(candidate));
        if (selectedIndex < 0)
        {
            return candidate.Bounds;
        }

        Rect combinedBounds = siblingLines[selectedIndex].Bounds;

        for (int i = selectedIndex - 1; i >= 0; i--)
        {
            if (!CanJoinLocalTranslationCluster(siblingLines[i], combinedBounds))
            {
                break;
            }

            combinedBounds = combinedBounds.Union(siblingLines[i].Bounds);
        }

        for (int i = selectedIndex + 1; i < siblingLines.Count; i++)
        {
            if (!CanJoinLocalTranslationCluster(siblingLines[i], combinedBounds))
            {
                break;
            }

            combinedBounds = combinedBounds.Union(siblingLines[i].Bounds);
        }

        return combinedBounds;
    }

    private static bool CanJoinLocalTranslationCluster(OcrCandidate candidate, Rect currentBounds)
    {
        double verticalGap = candidate.Bounds.Top >= currentBounds.Bottom
            ? candidate.Bounds.Top - currentBounds.Bottom
            : currentBounds.Top >= candidate.Bounds.Bottom
                ? currentBounds.Top - candidate.Bounds.Bottom
                : 0;

        double maxHeight = Math.Max(candidate.Bounds.Height, currentBounds.Height);
        if (verticalGap > Math.Max(maxHeight * 0.55, 10.0))
        {
            return false;
        }

        double overlapWidth = Math.Max(
            0,
            Math.Min(candidate.Bounds.Right, currentBounds.Right) - Math.Max(candidate.Bounds.Left, currentBounds.Left));
        double minWidth = Math.Min(candidate.Bounds.Width, currentBounds.Width);
        if (minWidth <= 0)
        {
            return false;
        }

        return (overlapWidth / minWidth) >= 0.5;
    }

    private void MaterializeAllTranslationOcrCandidates()
    {
        if (_translationOcrParagraphCandidates.Count == 0)
        {
            return;
        }

        UserSelections.Clear();

        foreach (var candidate in _translationOcrParagraphCandidates)
        {
            UserSelections.Add(new UserSelectionRect { Bounds = candidate.Bounds });
        }

        if (CurrentTranslationTool == TranslationTool.Audio)
        {
            EnsureAudioTranslationBox();
        }

        RefreshInteractionRegion();
    }

    public async Task EnterTranslationOcrSearchAsync()
    {
        if (CurrentMode != SnipMode.Translation)
        {
            return;
        }

        // Ctrl key-repeat and the Avalonia/Win32 keyboard paths may report the same
        // press more than once. Re-entering used to clear the overlay and force a
        // new scan each time, which appeared as continuous flickering.
        if (IsTranslationOcrSearchActive)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[TranslationOCR] Ignored duplicate OCR search entry.");
            return;
        }

        InvalidateTranslationOcrSearchCache();
        IsTranslationOcrSearchActive = true;
        RefreshTranslationOcrSearchRects();
        await EnsureTranslationOcrSearchCandidatesAsync(forceRefresh: true);
    }

    public void ExitTranslationOcrSearch()
    {
        ClearTranslationOcrSearchOverlay();
        InvalidateTranslationOcrSearchCache();
    }

    public void RefreshWindowRects(IntPtr? excludeHWnd = null)
    {
        // Remember the overlay's own handle so the record capture-scope picker can exclude it.
        if (excludeHWnd is { } self && self != IntPtr.Zero)
        {
            _selfWindowHandle = self;
        }

        if (CurrentMode == SnipMode.Translation)
        {
            return;
        }

        var globalCandidates = _detectionService.GetVisibleWindowCandidates(excludeHWnd);
        _windowCandidates = globalCandidates.AsValueEnumerable()
            .Select(candidate => ToLocalCandidate(candidate))
            .ToList();

        WindowRects = _windowCandidates.AsValueEnumerable()
            .Where(candidate => candidate.Kind == WindowCandidateKind.TopLevel)
            .Select(candidate => candidate.Bounds)
            .ToArray();

        DismissWindowSnapHoverPreview(preserveTargetRect: false);
    }

    public void UpdateWindowHover(Point mousePos)
    {
        if (CurrentState != SnipState.Detecting || CurrentMode == SnipMode.Translation || IsDrawingMode || RecState != RecordingState.Idle)
        {
            DismissWindowSnapHoverPreview(preserveTargetRect: false);
            return;
        }

        // Paced for the processor, the outline's dashes flow only while the pointer moves.
        _hoverAnimationController.PointerMoved();

        var windowCandidate = _detectionService.GetCandidateAtPoint(mousePos, _windowCandidates, _currentHoverCandidate);
        var ocrCandidate = OffersTextCandidates
            ? OcrCandidateHitTester.SelectCandidate(mousePos, _ocrParagraphCandidates, _ocrLineCandidates, _currentHoverOcrCandidate)
            : null;
        var selected = SelectBestHoverCandidate(windowCandidate, ocrCandidate);
        if (selected == null)
        {
            _currentHoverCandidate = null;
            _currentHoverOcrCandidate = null;
            HoverTargetRect = default;
            DismissWindowSnapHoverPreview(preserveTargetRect: false);
            return;
        }

        HoverTargetRect = selected.Bounds;

        bool targetChanged = !string.Equals(_currentHoverKey, selected.Key, StringComparison.Ordinal);
        _currentHoverKey = selected.Key;
        _currentHoverCandidate = selected.WindowCandidate;
        _currentHoverOcrCandidate = selected.OcrCandidate;

        if (targetChanged)
        {
            _hoverAnimationController.SetTarget(selected.Bounds);
            ApplyWindowSnapHoverAnimationState();
        }

        EnsureWindowSnapHoverTimerRunning();
    }

    private void AdvanceWindowSnapHoverAnimation()
    {
        if (!_hoverAnimationTimer.IsEnabled)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (_lastHoverAnimationTickUtc == default)
        {
            _lastHoverAnimationTickUtc = now;
            return;
        }

        var elapsed = now - _lastHoverAnimationTickUtc;
        _lastHoverAnimationTickUtc = now;
        _hoverAnimationController.Advance(elapsed);
        ApplyWindowSnapHoverAnimationState();

        if (!ShouldKeepWindowSnapHoverTimerRunning())
        {
            _hoverAnimationTimer.Stop();
        }
        else
        {
            SetHoverTimerInterval();
        }
    }

    private void EnsureWindowSnapHoverTimerRunning()
    {
        if (!ShouldKeepWindowSnapHoverTimerRunning())
        {
            return;
        }

        SetHoverTimerInterval();
        if (!_hoverAnimationTimer.IsEnabled)
        {
            _lastHoverAnimationTickUtc = DateTime.UtcNow;
            _hoverAnimationTimer.Start();
        }
        else if (_lastHoverAnimationTickUtc == default)
        {
            _lastHoverAnimationTickUtc = DateTime.UtcNow;
        }
    }

    // Set only when it changes, which is when an outline paced for the processor starts or finishes a move.
    private void SetHoverTimerInterval()
    {
        TimeSpan interval = _hoverAnimationController.TickInterval;
        if (_hoverAnimationTimer.Interval != interval)
        {
            _hoverAnimationTimer.Interval = interval;
        }
    }

    private bool ShouldKeepWindowSnapHoverTimerRunning()
    {
        return _hoverAnimationController.NeedsTicks
            && CurrentState == SnipState.Detecting
            && CurrentMode != SnipMode.Translation
            && !IsDrawingMode
            && RecState == RecordingState.Idle;
    }

    private void ApplyWindowSnapHoverAnimationState()
    {
        AnimatedHoverRect = _hoverAnimationController.IsVisible ? _hoverAnimationController.CurrentRect : default;
        HoverDashOffset = _hoverAnimationController.DashOffset;
    }

    private void DismissWindowSnapHoverPreview(bool preserveTargetRect)
    {
        _hoverAnimationTimer.Stop();
        _hoverAnimationController.Hide();
        _lastHoverAnimationTickUtc = default;
        AnimatedHoverRect = default;
        HoverDashOffset = 0;

        if (!preserveTargetRect)
        {
            HoverTargetRect = default;
            _currentHoverCandidate = null;
            _currentHoverOcrCandidate = null;
            _currentHoverKey = null;
        }
    }

    private HoverSelection? SelectBestHoverCandidate(WindowCandidate? windowCandidate, OcrCandidate? ocrCandidate)
    {
        if (windowCandidate == null && ocrCandidate == null)
        {
            return null;
        }

        if (ocrCandidate == null)
        {
            return HoverSelection.FromWindow(windowCandidate!);
        }

        if (windowCandidate == null)
        {
            return HoverSelection.FromOcr(ocrCandidate);
        }

        if (ShouldPreferOcrCandidate(ocrCandidate, windowCandidate))
        {
            return HoverSelection.FromOcr(ocrCandidate);
        }

        return HoverSelection.FromWindow(windowCandidate);
    }

    private static bool ShouldPreferOcrCandidate(OcrCandidate ocrCandidate, WindowCandidate windowCandidate)
    {
        if (ocrCandidate.Kind == OcrCandidateKind.Line)
        {
            return true;
        }

        return ocrCandidate.Area < (windowCandidate.Area * 0.75);
    }

    private void RefreshProjectedOcrRects()
    {
        AIScanRects = _settings?.ShowAIScanBox != true
            ? []
            : ShowOcrResult
                ? _ocrRawRects.AsValueEnumerable().ToArray()
                : _ocrParagraphCandidates.AsValueEnumerable().Select(candidate => candidate.Bounds).ToArray();
    }

    private sealed class HoverSelection
    {
        private HoverSelection(Rect bounds, string key, WindowCandidate? windowCandidate, OcrCandidate? ocrCandidate)
        {
            Bounds = bounds;
            Key = key;
            WindowCandidate = windowCandidate;
            OcrCandidate = ocrCandidate;
        }

        public Rect Bounds { get; }
        public string Key { get; }
        public WindowCandidate? WindowCandidate { get; }
        public OcrCandidate? OcrCandidate { get; }

        public static HoverSelection FromWindow(WindowCandidate candidate)
            => new(candidate.Bounds, $"W:{candidate.Hwnd}:{candidate.Kind}:{candidate.ZOrder}", candidate, null);

        public static HoverSelection FromOcr(OcrCandidate candidate)
            => new(candidate.Bounds, $"O:{candidate.Kind}:{candidate.GroupId}:{candidate.Bounds.X:F1}:{candidate.Bounds.Y:F1}", null, candidate);
    }

    private WindowCandidate ToLocalCandidate(WindowCandidate candidate)
    {
        Rect bounds = candidate.Bounds;
        Rect localBounds = new(
            (bounds.X - ScreenOffset.X) / VisualScaling,
            (bounds.Y - ScreenOffset.Y) / VisualScaling,
            bounds.Width / VisualScaling,
            bounds.Height / VisualScaling);

        return new WindowCandidate(
            localBounds,
            candidate.Hwnd,
            candidate.ParentHwnd,
            candidate.RootHwnd,
            candidate.ZOrder,
            candidate.Kind);
    }

    private System.Threading.CancellationTokenSource? _scanCts;

    private async Task RunOCRScanAsync()
    {
        AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] RunOCRScanAsync started");

        if (RecState != RecordingState.Idle)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", $"[AI Scan][OCR] Abort: RecState is {RecState}");
            return;
        }

        if (_settings == null || !_settings.EnableAI)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Abort: EnableAI is false or there are no settings");
            AppLog.Information("Snip.OCRAutoScan: skipped — master EnableAI is off (Settings > AI).");
            return;
        }

        if (!_settings.EnableAIScan)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Abort: EnableAIScan is false");
            AppLog.Information("Snip.OCRAutoScan: skipped — EnableAIScan (OCR selection detection) is off.");
            return;
        }

        if (CurrentMode == SnipMode.Translation)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Abort: Translation mode");
            return;
        }

        if (!OffersTextCandidates)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Abort: a scrolling capture picks a window, not text");
            return;
        }

        if (_aiScanSessionService == null)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Abort: AI scan session service is null");
            AppLog.Information("Snip.OCRAutoScan: skipped — AI scan session service is null (service not wired).");
            return;
        }

        // A frozen still never changes, so the boxes stored for it are still right: show them again rather than detect
        // them all over. Every return to Detecting on a frozen overlay (Esc after a selection, a right-click) copied the
        // 8 MB still on the UI thread and ran detection again for the same boxes.
        using (var current = Surface.LeaseFrozenStill())
        {
            if (current != null && ReferenceEquals(current.Still, _ocrResultsStill))
            {
                AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] Showing the boxes already found on this frozen still");
                RefreshProjectedOcrRects();
                return;
            }
        }

        var scanCts = new System.Threading.CancellationTokenSource();
        var previousScanCts = System.Threading.Interlocked.Exchange(ref _scanCts, scanCts);
        previousScanCts?.Cancel();
        previousScanCts?.Dispose(); // superseded source: cancel AND dispose (the owning task handles the cancellation)
        var token = scanCts.Token;

        ShowTopLoadingBar = true;

        try
        {
            if (CurrentState == SnipState.Detecting)
                ProcessingText = Localization["StatusAIScanning"] ?? "AI Scanning...";

            var progress = new Progress<AIScanStage>(_ =>
            {
                if (CurrentState == SnipState.Detecting)
                {
                    ProcessingText = Localization["StatusAIScanning"] ?? "AI Scanning...";
                }
            });

            using var frozenLease = Surface.LeaseFrozenStill();
            var result = await _aiScanSessionService.RunScanAsync(CreateAIScanSessionRequest(frozenLease), progress, token);
            if (!result.IsReady)
            {
                AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] OCR resources are not ready");
                // Most common reason OCR "does nothing" with no visible error: the OCR model module is not
                // installed (or a download failed/was cancelled). Log it to the file sink so it is
                // diagnosable without a debugger; the user installs it from the Modules tab.
                AppLog.Information($"Snip.OCRAutoScan: OCR model not ready ({result.NotReadyStatusKey ?? "unknown"}) — install the OCR model from the Modules tab.");
                return;
            }

            ApplyOcrScanResult(result, token, frozenLease?.Still);
        }
        catch (OperationCanceledException)
        {
            AppLog.Debug("SnipWindowViewModel.Selection.AIScan", "[AI Scan][OCR] CANCELLED");
        }
        catch (Exception ex)
        {
            AppLog.Error("Snip.RunOCRScan", ex);
        }
        finally
        {
            ShowTopLoadingBar = false;
            System.Threading.Interlocked.CompareExchange(ref _scanCts, null, scanCts);
            scanCts.Dispose();
        }
    }

    private AIScanSessionRequest CreateAIScanSessionRequest(FrozenFrameLease? lease)
    {
        return new AIScanSessionRequest(
            new Rect(0, 0, ViewportSize.Width, ViewportSize.Height),
            ScreenOffset,
            VisualScaling,
            _services?.SettingsService.Settings.SourceLanguage ?? OCRLanguage.TraditionalChinese,
            // Freeze-frame: OCR the frozen still (the overlay is opaque, so a live grab would capture our own
            // frozen image + chrome). Null in the normal live path.
            PreCapturedFrame: CopyFrozenFrameForScan(lease),
            // Two screens read as one capture were detected at a third of their pixels: each is read on its own.
            Screens: ScreensForScan());
    }

    // The screens the overlay spans, in its own coordinates.
    private List<Rect>? ScreensForScan()
    {
        if (AllScreenBounds is not { Count: > 0 } screens)
        {
            return null;
        }

        var rects = new List<Rect>(screens.Count);
        foreach (var screen in screens)
        {
            rects.Add(new Rect(screen.X, screen.Y, screen.W, screen.H));
        }

        return rects;
    }

    /// <summary>
    /// A private copy of the frozen still for the scan to OWN — <c>PreCapturedFrame</c> transfers ownership and
    /// the service disposes it on every path.
    ///
    /// Two different lifetimes are at stake and the lease and the copy each cover one. The lease keeps the
    /// surface's still alive while <c>Copy()</c> reads it, so returning to live cannot free the source mid-copy.
    /// The copy then outlives the overlay itself: a scan keeps running after Esc closes the window and the surface
    /// disposes its backdrop, so handing the scan the original meant its continuation read a freed SKBitmap and
    /// faulted the process. A null lease (live overlay) or a failed copy falls the service back to a live grab.
    /// </summary>
    private static SkiaSharp.SKBitmap? CopyFrozenFrameForScan(FrozenFrameLease? lease)
    {
        if (lease == null)
        {
            return null;
        }

        var copy = lease.Still.Copy();
        if (copy == null)
        {
            AppLog.Warning("Snip.OCRAutoScan", "Could not copy the frozen frame for the scan; falling back to a live grab.");
        }

        return copy;
    }

    // still: the frozen still the scan read, which the stored results then belong to; null for the live screen.
    private void ApplyOcrScanResult(AIScanSessionResult result, System.Threading.CancellationToken token, SkiaSharp.SKBitmap? still)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested) return;
            StoreOcrScanResult(result, still);
        });
    }

    /// <summary>
    /// Stores a scan's boxes and shows them, when the state still has a use for them. UI thread.
    /// <paramref name="still"/> is the frozen still they were found on, null for the live screen.
    /// </summary>
    internal void StoreOcrScanResult(AIScanSessionResult result, SkiaSharp.SKBitmap? still)
    {
        // Store results in the SAME states the candidate overlay is willing to SHOW them
        // (see IsAiScanCandidateLayerVisible): Detecting, or the resting manual-draw state after an
        // Esc-clear (Selecting with no active drag). Previously this accepted ONLY Detecting, so a scan
        // whose slow async OCR finished after the state had moved to resting-Selecting — exactly the
        // Esc-cancel rescan — had its result silently discarded here. That is why OCR "did nothing"
        // after select-then-Esc even though the scan itself ran (the store gate and the render gate
        // were asymmetric).
        bool stateAllowsOcr = CurrentState == SnipState.Detecting
            || (CurrentState == SnipState.Selecting && !HasSelectionArea);
        if (!stateAllowsOcr || _settings?.EnableAI != true || CurrentMode == SnipMode.Translation) return;

        _ocrRawRects = result.RawDetectedRects.AsValueEnumerable().ToList();
        _ocrParagraphCandidates = result.Candidates.AsValueEnumerable()
            .Where(candidate => candidate.Kind == OcrCandidateKind.Paragraph)
            .ToList();
        _ocrLineCandidates = result.Candidates.AsValueEnumerable()
            .Where(candidate => candidate.Kind == OcrCandidateKind.Line)
            .ToList();
        _ocrResultsStill = still;
        RefreshProjectedOcrRects();
    }

    private Rect _activeScreenBounds = new Rect(0,0,1920,1080); // Default
    public Rect ActiveScreenBounds
    {
        get => _activeScreenBounds;
        set
        {
            this.RaiseAndSetIfChanged(ref _activeScreenBounds, value);
            this.RaisePropertyChanged(nameof(ToolbarMaxWidth));
            if (CurrentMode == SnipMode.Translation && !IsToolbarManuallyPositioned)
            {
                InitializeTranslationToolbarPosition();
            }
        }
    }

    private ObservableCollection<ScreenBoundsViewModel> _allScreenBounds = new();
    public ObservableCollection<ScreenBoundsViewModel> AllScreenBounds
    {
        get => _allScreenBounds;
        set => this.RaiseAndSetIfChanged(ref _allScreenBounds, value);
    }

    // Command Declarations (Partial)
    public ReactiveCommand<Unit, Unit> ToggleAIScanBoxCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> TranslateAllSelectionsCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ScanAllTextCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ClearAllSelectionsCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleTranslationSelectCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleAutoDetectCommand { get; set; } = null!;
    public ReactiveCommand<UserSelectionRect, Unit> RemoveUserSelectionCommand { get; set; } = null!;
    public ReactiveCommand<UserSelectionRect, Unit> LargerTranslationTextCommand { get; set; } = null!;
    public ReactiveCommand<UserSelectionRect, Unit> SmallerTranslationTextCommand { get; set; } = null!;
    public ReactiveCommand<TranslationTool, Unit> SelectTranslationToolCommand { get; set; } = null!;
    public ReactiveCommand<object?, Unit> CopyTranslationTextCommand { get; set; } = null!;
    public ReactiveCommand<object?, Unit> PinTranslationCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> PinTranslationResultsCommand { get; set; } = null!;

    /// <summary>
    /// Whether the OCR auto-scan should run in the current "ready to select" state: AI scan enabled, not in
    /// translation mode or a scrolling capture, and at least one screen is known. Shared by the state controller (which
    /// scans on entering Detecting) and the Esc-clear path (which returns to the manual draw state).
    /// </summary>
    internal bool ShouldTriggerAutoScan() =>
        EnableAIScan && CurrentMode != SnipMode.Translation && OffersTextCandidates && AllScreenBounds?.Count > 0;

    // The overlay was switched into or out of a scrolling capture while open (a capture hotkey pressed with it up): the
    // text boxes found so far hide or show again. Into one, a scan still running stops and a text box the pointer rests
    // on is let go, so a click picks the window under it; out of one, the snip hotkey's re-entry scans again.
    private void OnTextCandidatesOfferedChanged()
    {
        this.RaisePropertyChanged(nameof(IsAiScanCandidateLayerVisible));
        if (OffersTextCandidates)
        {
            return;
        }

        _scanCts?.Cancel();
        if (_currentHoverOcrCandidate != null)
        {
            DismissWindowSnapHoverPreview(preserveTargetRect: false);
        }
    }

    /// <summary>
    /// Runs the OCR auto-scan for "just entered / re-entered the draw-ready overlay" — both the window-open path
    /// (SnipWindow.OnOpened) and the reused-overlay re-activation path (snip hotkey pressed while the overlay is
    /// still up, where OnOpened does NOT run again). Calls RunOCRScanAsync DIRECTLY so it is not subject to the
    /// ReactiveCommand isExecuting gate that used to silently drop this trigger, and logs the reason whenever it
    /// is intentionally skipped — so a "OCR does nothing on entry" report is diagnosable from the log file
    /// (%LOCALAPPDATA%\GimmeCapture\...\logs) instead of needing an attached debugger.
    /// Reads _settings.ShowAIScanBox (the source of truth used by IsAiScanCandidateLayerVisible /
    /// RefreshProjectedOcrRects) rather than the local mirror, to avoid a first-frame binding race.
    /// </summary>
    public void RequestOcrAutoScanOnEntry(string reason)
    {
        if (CurrentMode == SnipMode.Translation)
        {
            AppLog.Information($"Snip.OcrAutoScanOnEntry[{reason}]: skipped — translation mode.");
            return;
        }
        if (_settings?.ShowAIScanBox != true)
        {
            AppLog.Information($"Snip.OcrAutoScanOnEntry[{reason}]: skipped — scan box (ShowAIScanBox) is off.");
            return;
        }
        bool stateAllowsOcr = CurrentState == SnipState.Detecting
            || (CurrentState == SnipState.Selecting && !HasSelectionArea);
        if (!stateAllowsOcr)
        {
            AppLog.Information($"Snip.OcrAutoScanOnEntry[{reason}]: skipped — state is {CurrentState} (needs Detecting or empty Selecting).");
            return;
        }
        RunOCRScanAsync().Forget($"Snip.OcrAutoScanOnEntry.{reason}");
    }

    /// <summary>
    /// Starts the OCR detector loading as the overlay opens, when the open-time scan (<see cref="RequestOcrAutoScanOnEntry"/>)
    /// is going to run: that scan starts only once the overlay has shown, and a detector unloaded while idle used to load
    /// only then.
    /// </summary>
    public void PrepareOcrAutoScan()
    {
        if (!WillScanOnEntry() || _aiScanSessionService is not { } scanService)
        {
            return;
        }

        // Wholly off the UI thread, which is still building the overlay: the model check reads the disk, and the first
        // prepare of a run spent 7-8 ms on its caller before it yielded.
        var language = _services?.SettingsService.Settings.SourceLanguage ?? OCRLanguage.TraditionalChinese;
        Task.Run(() => scanService.PrepareScanAsync(language)).Forget("Snip.OcrPrepare");
    }

    // Whether the open-time scan is going to run: what RequestOcrAutoScanOnEntry and RunOCRScanAsync check, short of
    // the state the overlay opens in.
    internal bool WillScanOnEntry() =>
        CurrentMode != SnipMode.Translation
        && OffersTextCandidates
        && RecState == RecordingState.Idle
        && _settings is { EnableAI: true, EnableAIScan: true, ShowAIScanBox: true }
        && _aiScanSessionService != null;

    private void InitializeSelectionCommands()
    {
        ToggleAIScanBoxCommand = ReactiveCommand.Create(() => { ShowAIScanBox = !ShowAIScanBox; return Unit.Default; });
        ToggleAIScanBoxCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.ToggleAIScanBox", ex));


        var canExecuteInTranslation = this.WhenAnyValue(
            x => x.CurrentMode,
            x => x.IsInputFocused,
            (mode, textFocus) => mode == SnipMode.Translation && !textFocus);

        TranslateAllSelectionsCommand = ReactiveCommand.Create(
            () => TranslateAllSelectionsAsync().Forget("Translation.TranslateAllSelections"),
            canExecuteInTranslation);
        TranslateAllSelectionsCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.TranslateAll", ex));

        ScanAllTextCommand = ReactiveCommand.CreateFromTask(ScanAllDetectedTranslationParagraphsAsync, canExecuteInTranslation);
        ScanAllTextCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.ScanAll", ex));

        ClearAllSelectionsCommand = ReactiveCommand.Create(() =>
        {
            UserSelections.Clear();
            InvalidateTranslationOcrSearchCache();
            TranslationResultLayer?.ClearAll();
            if (CurrentTranslationTool == TranslationTool.Audio)
            {
                EnsureAudioTranslationBox();
            }
            RefreshInteractionRegion();
        }, canExecuteInTranslation);
        ClearAllSelectionsCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.ClearAll", ex));

        ToggleTranslationSelectCommand = ReactiveCommand.Create(() => { IsTranslationSelectionActive = !IsTranslationSelectionActive; }, canExecuteInTranslation);
        ToggleTranslationSelectCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.ToggleSelect", ex));

        ToggleAutoDetectCommand = ReactiveCommand.Create(() => { IsGlobalAutoDetectEnabled = !IsGlobalAutoDetectEnabled; }, canExecuteInTranslation);
        ToggleAutoDetectCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.ToggleAutoDetect", ex));
        
        SelectTranslationToolCommand = ReactiveCommand.Create<TranslationTool>(tool => 
        {
            CurrentTranslationTool = tool;
        });
        SelectTranslationToolCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.SelectTool", ex));

        RemoveUserSelectionCommand = ReactiveCommand.Create<UserSelectionRect>(item =>
        {
            if (item == null) return;
            if (CurrentTranslationTool == TranslationTool.Audio && item.IsAudioPanel) return;
            UserSelections.Remove(item);
        });
        RemoveUserSelectionCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.RemoveSelection", ex));

        LargerTranslationTextCommand = ReactiveCommand.Create<UserSelectionRect>(
            item => ChangeTranslationTextSize(item, larger: true));
        LargerTranslationTextCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.LargerTranslationText", ex));
        SmallerTranslationTextCommand = ReactiveCommand.Create<UserSelectionRect>(
            item => ChangeTranslationTextSize(item, larger: false));
        SmallerTranslationTextCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.SmallerTranslationText", ex));

        CopyTranslationTextCommand = ReactiveCommand.CreateFromTask<object?>(async item =>
        {
            var textToCopy = item switch
            {
                UserSelectionRect selection => !string.IsNullOrWhiteSpace(selection.TranslatedText)
                    ? selection.TranslatedText
                    : selection.OriginalText,
                TranslationResultItem result => !string.IsNullOrWhiteSpace(result.TranslatedText)
                    ? result.TranslatedText
                    : result.OriginalText,
                TranslatedBlock block => !string.IsNullOrWhiteSpace(block.TranslatedText)
                    ? block.TranslatedText
                    : block.OriginalText,
                string rawText => rawText,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(textToCopy))
            {
                // A lost race for the clipboard leaves the previous content in place — say so instead of
                // reporting a copy that never landed.
                bool copied = await _captureService.CopyToClipboardAsync(textToCopy);
                _host.SetStatus(copied ? "StatusCopied" : "StatusCopyFailed");
            }
        });
        CopyTranslationTextCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.CopyTranslation", ex));

        PinTranslationCommand = ReactiveCommand.CreateFromTask<object?>(PinTranslationAsync);
        PinTranslationCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.PinTranslation", ex));
        PinTranslationResultsCommand = ReactiveCommand.CreateFromTask(PinAllTranslationsAsync, canExecuteInTranslation);
        PinTranslationResultsCommand.ThrownExceptions.Subscribe(ex => AppLog.Error("Snip.PinAllTranslation", ex));

        // Keep native interaction regions and audio helper state in sync with selection edits.
        UserSelections.CollectionChanged += (s, e) =>
        {
            if (e.NewItems != null)
            {
                foreach (UserSelectionRect item in e.NewItems)
                {
                    item.WhenAnyValue(x => x.Bounds, x => x.IsTranslated)
                        .Subscribe(_ => RefreshInteractionRegion());
                }
            }

            // Keep one persistent audio panel while in Audio mode.
            if (CurrentTranslationTool == TranslationTool.Audio && !UserSelections.AsValueEnumerable().Any(x => x.IsAudioPanel))
            {
                EnsureAudioTranslationBox();
            }

            RefreshInteractionRegion();
        };
    }
}
