using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GimmeCapture.Models;
using ReactiveUI;
using ReactiveUI.Reactive;
using System;
using System.Threading.Tasks;
using System.Reactive;
using System.Reactive.Linq;
using GimmeCapture.Services.Core;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.ViewModels.Shared;
using GimmeCapture.Services.Platforms.Avalonia;

namespace GimmeCapture.ViewModels.Main;

internal enum RecordingPinAction
{
    None,
    StartRecording,
    PinRecording
}

public partial class SnipWindowViewModel
{
    private static readonly string[] _modeStatePropertyNames =
    {
        nameof(IsRecordingMode),
        nameof(IsTranslationMode),
        nameof(IsScreenshotMode),
        nameof(HideFrameBorder),
        nameof(HideSelectionDecoration),
        nameof(ModeDisplayName),
        nameof(IsToolbarVisible),
        nameof(IsToolbarShownOnScreen),
        nameof(IsAiScanCandidateLayerVisible),
        nameof(IsWindowSnapCandidateLayerVisible),
        nameof(IsHoverPreviewVisible)
    };

    private static readonly string[] _modeHotkeyPropertyNames =
    {
        nameof(CopyHotkey),
        nameof(UndoHotkey),
        nameof(RedoHotkey),
        nameof(ClearHotkey),
        nameof(SaveHotkey),
        nameof(CloseHotkey),
        nameof(RectangleHotkey),
        nameof(EllipseHotkey),
        nameof(ArrowHotkey),
        nameof(LineHotkey),
        nameof(PenHotkey),
        nameof(TextHotkey),
        nameof(MosaicHotkey),
        nameof(BlurHotkey),
        nameof(FullscreenSelectHotkey),
        nameof(ActiveActionHotkey),
        nameof(ActiveToolbarHotkey),
        nameof(TranslateAllHotkey),
        nameof(TranslatePinHotkey),
        nameof(ScanAllHotkey),
        nameof(ClearAllHotkey),
        nameof(ToggleSelectHotkey),
        nameof(AutoDetectHotkey),
        nameof(SwitchToSnipHotkey),
        nameof(SwitchToRecordHotkey),
        nameof(SwitchToTranslateHotkey)
    };

    private static readonly string[] _modeTooltipPropertyNames =
    {
        nameof(UndoTooltip),
        nameof(RedoTooltip),
        nameof(ClearTooltip),
        nameof(SaveTooltip),
        nameof(CopyTooltip),
        nameof(PinTooltip),
        nameof(ScrollingCaptureTooltip),
        nameof(RectangleTooltip),
        nameof(EllipseTooltip),
        nameof(ArrowTooltip),
        nameof(LineTooltip),
        nameof(PenTooltip),
        nameof(TextTooltip),
        nameof(CalloutTooltip),
        nameof(MosaicTooltip),
        nameof(BlurTooltip),
        nameof(HighlighterTooltip),
        nameof(StepTooltip),
        nameof(BringToFrontTooltip),
        nameof(SendToBackTooltip),
        nameof(FullscreenSelectTooltip),
        nameof(SnipTooltip),
        nameof(RecordTooltip),
        nameof(TranslateTooltip),
        nameof(HideTranslationResultsTooltip),
        nameof(TranslationPinTooltip),
        nameof(TranslateAllTooltip),
        nameof(ScanAllTooltip),
        nameof(ClearAllTooltip),
        nameof(ToggleSelectTooltip),
        nameof(AutoDetectTooltip),
        nameof(ToggleToolbarTooltip)
    };

    public bool IsRecordingMode => CurrentMode == SnipMode.Recording;
    public bool IsTranslationMode => CurrentMode == SnipMode.Translation;
    public bool IsScreenshotMode => CurrentMode == SnipMode.Screenshot;

    /// <summary>
    /// Whether the user may change the overlay's mode now: not from the press that starts a recording, its countdown
    /// included, until that recording is finished. Only Record mode's keys and buttons stop one, and Esc does nothing
    /// during one: F3 pressed while recording left translation mode over the whole screen, and the app looked hung. A
    /// command's <c>canExecute</c> does not see to this, as the keys run their commands with <c>Execute()</c>, which never
    /// asks it.
    /// </summary>
    internal bool CanSwitchMode =>
        RecState == RecordingState.Idle && !_recordStartInFlight && !IsRecordingFinalizing;

    private void SwitchMode(SnipMode mode)
    {
        if (!CanSwitchMode)
        {
            return;
        }

        if (mode == SnipMode.Translation)
        {
            EnterTranslationMode();
            return;
        }

        CurrentMode = mode;
    }

    private void SetCurrentMode(SnipMode value)
    {
        var oldMode = _currentMode;
        if (oldMode == value) return;

        DeactivateDrawingInteraction();
        this.RaiseAndSetIfChanged(ref _currentMode, value, nameof(CurrentMode));
        // Freeze-frame is screenshot-only. Without this the still survived a mode switch: the recording overlay
        // kept painting a stale desktop picture and stayed opaque with no pass-through hole.
        SyncSurfaceActivity();
        if (CurrentState == SnipState.Selected)
        {
            ApplyDefaultToolbarVisibilityForMode(value);
        }
        RefreshSelectedSnapshotLock();
        SyncAudioMeterWithMode();

        if (value == SnipMode.Recording)
        {
            // What a run's first recording would load during its start (FFmpeg, the encoder) loads while the user picks
            // what to record, once the overlay is on screen: from a hard disk FFmpeg alone takes seconds, and the
            // overlay's first show must not share the disk with it. Once a run; a no-op after that.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => _recordingService?.WarmUpAsync().Forget("Recording.WarmUp"),
                Avalonia.Threading.DispatcherPriority.Background);
        }

        // Logic from old IsRecordingMode / IsTranslationMode setters
        if (value == SnipMode.Translation)
        {
            // 截圖/錄影的 AI 自動選取與視窗候選框不適用於翻譯模式
            ClearAiScanOverlayState();
            ExitTranslationOcrSearch();

            SelectionRect = new Rect(0, 0, 0, 0);
            StartAutoDetectLoop();
            LogTranslationMemoryState("translation-mode-enter");
        }
        else if (oldMode == SnipMode.Translation)
        {
            PersistTranslationSelectionsAction?.Invoke();
            ExitTranslationOcrSearch();
            InvalidateTranslationOcrSearchCache();
            ResetTranslationToolbarAfterLeavingTranslationMode();
            // 清除多重選取
            UserSelections.Clear();
            // 關閉自動偵測
            IsGlobalAutoDetectEnabled = false;
            
            StopAutoDetectLoop();
            CancelTranslationWarmup();
            ReleaseTranslationHeavyResources(phase: "translation-mode-exit");
        }

        // Common updates
        SelectionBorderColor = _settings?.BorderColor ?? Colors.Yellow;
        if (value == SnipMode.Screenshot || value == SnipMode.Recording)
        {
            LogTranslationMemoryState(value == SnipMode.Screenshot ? "snip-mode-enter" : "record-mode-enter");
        }

        // Notify all related properties
        RaiseProperties(_modeStatePropertyNames);

        // Notify hotkeys and tooltips
        RaiseProperties(_modeHotkeyPropertyNames);
        RaiseProperties(_modeTooltipPropertyNames);

        _selectionStateController.HandleModeTransition(oldMode, value, CurrentState);
        TranslationResultLayer?.RefreshWindowState();

        // Recording AND Screenshot both keep the toolbar fixed top-center (like Translation) so it's reachable
        // immediately on entry — before drawing a selection — instead of only appearing after a box is dragged.
        if (value == SnipMode.Recording || value == SnipMode.Screenshot)
        {
            PositionFixedTopCenterToolbar();
        }
    }
    
    private bool _isGlobalAutoDetectEnabled;
    public bool IsGlobalAutoDetectEnabled
    {
        get => _isGlobalAutoDetectEnabled;
        set
        {
            this.RaiseAndSetIfChanged(ref _isGlobalAutoDetectEnabled, value);
            // 同步更新所有當前翻譯區塊的偵測狀態
            foreach (var sel in UserSelections)
            {
                if (!sel.IsAudioPanel)
                {
                    sel.IsAutoDetectEnabled = value;
                }
            }
            // 如果開啟，喚醒背景迴圈，或者直接依靠現有的 Loop
            if (value && CurrentMode == SnipMode.Translation)
            {
                StartAutoDetectLoop();
            }
        }
    }

    /// <summary>
    /// SnipToolbar 是否留在視覺樹中。翻譯模式或截圖/錄影已選取時固定為 true，以便「隱藏」時停到螢幕外仍能量測寬高。
    /// </summary>
    // The toolbar is shown immediately on entry in every mode — Translation, Recording AND Snip — including
    // before any selection exists AND during the OCR candidate scan (Detecting), so the user never has to drag a
    // box first to reveal it. Only hidden while a recording is finalizing. (The OCR candidate click is kept
    // working during Detecting by skipping the press-handler's coordinate toolbar-guard there — see
    // SnipWindow.Pointer.cs OnPointerPressed — not by hiding the toolbar.)
    public bool IsToolbarVisible =>
        !IsRecordingFinalizing
        && (CurrentMode == SnipMode.Translation
            || CurrentMode == SnipMode.Recording
            || CurrentMode == SnipMode.Screenshot);

    /// <summary>
    /// 使用者是否「看得到」工具列（未停到螢幕外）；Win32 命中與 Canvas 互動以此為準。
    /// </summary>
    public bool IsToolbarShownOnScreen =>
        ShowToolbar && !IsRecordingFinalizing
        && (CurrentMode == SnipMode.Translation
            || CurrentMode == SnipMode.Recording
            || CurrentMode == SnipMode.Screenshot);

    public string ModeDisplayName => CurrentMode switch
    {
        SnipMode.Translation => Localization["CaptureModeTranslation"] ?? "Translation",
        SnipMode.Recording => Localization["CaptureModeRecord"],
        _ => Localization["CaptureModeNormal"]
    };

    public bool IsRecordingActive => _recordingService?.State == RecordingState.Recording;

    // Current recording format (gif, mp4, webm, etc.)
    public string RecordFormat => _settings?.RecordingSettings.RecordFormat ?? "mp4";

    private TimeSpan _recordingDuration = TimeSpan.Zero;
    public TimeSpan RecordingDuration
    {
        get => _recordingDuration;
        set 
        {
            this.RaiseAndSetIfChanged(ref _recordingDuration, value);
            this.RaisePropertyChanged(nameof(RecordingDurationText));
        }
    }

    public string RecordingDurationText => RecordingDuration.ToString(@"mm\:ss");

    private Avalonia.Threading.DispatcherTimer? _recordTimer;
    private DateTime _recordingActiveStartUtc;
    private TimeSpan _recordingAccumulatedDuration = TimeSpan.Zero;
    private RecordingState _lastRecordingState = RecordingState.Idle;

    private bool _isRecordingFinalizing;
    public bool IsRecordingFinalizing
    {
        get => _isRecordingFinalizing;
        set
        {
            this.RaiseAndSetIfChanged(ref _isRecordingFinalizing, value);
            this.RaisePropertyChanged(nameof(IsToolbarVisible));
            this.RaisePropertyChanged(nameof(IsToolbarShownOnScreen));
            RaiseProperties(nameof(HideFrameBorder), nameof(HideSelectionDecoration));
        }
    }

    // Action Helpers
    public bool HideSelectionDecoration
    {
        get
        {
            // "Hide selection decoration" applies immediately in both modes: when checked, the gothic
            // wings/corners are hidden the moment the region overlay appears and stay hidden through recording.
            // The selection border is always drawn (HideFrameBorder => false), so the captured region stays
            // visible either way — record and snip differ only in which setting they read. (Previously the record
            // variant was gated to the active-recording phase, which made toggling it look like it did nothing.)
            if (CurrentMode == SnipMode.Recording)
            {
                return _settings?.HideRecordSelectionDecoration ?? false;
            }
            return _settings?.HideSnipSelectionDecoration ?? false;
        }
    }

    // The selection-frame border is always shown; the hide-border settings were removed.
    public bool HideFrameBorder => false;

    private SnipAutoAction _autoActionMode = SnipAutoAction.None;
    public SnipAutoAction AutoActionMode
    {
        get => _autoActionMode;
        set
        {
            bool offeredText = OffersTextCandidates;
            this.RaiseAndSetIfChanged(ref _autoActionMode, value);
            if (OffersTextCandidates != offeredText)
            {
                OnTextCandidatesOfferedChanged();
            }

            if (value != SnipAutoAction.None && CurrentState == SnipState.Selected)
            {
                TriggerAutoAction();
            }
        }
    }

    private void TriggerAutoAction()
    {
        if (AutoActionMode == SnipAutoAction.Copy)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Copy().Forget("SnipAutoAction.Copy"));
        }
        else if (AutoActionMode == SnipAutoAction.Pin)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Pin().Forget("SnipAutoAction.Pin"));
        }
        else if (AutoActionMode == SnipAutoAction.EnterRecordMode)
        {
             if (CurrentMode != SnipMode.Recording) CurrentMode = SnipMode.Recording;
             // USER REQUEST: Selection only, record manually or via the record action hotkey.
        }
        else if (AutoActionMode == SnipAutoAction.TextCopy)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => ExecuteTextCopyAsync().Forget("QuickOcr.ExecuteTextCopy"));
        }
        else if (AutoActionMode == SnipAutoAction.ScrollingCapture)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ExecuteScrollingCapture().Forget("SnipAutoAction.ScrollingCapture"));
        }
    }

    public RecordingState RecState => _recordingService?.State ?? RecordingState.Idle;

    private string? _currentRecordingPath;
    private DateTime _lastActiveActionHotkeyUtc = DateTime.MinValue;

    // Commands (Partial declarations not needed if initialized in constructor)
    // But we need to define the properties here to be grouped

    public ReactiveCommand<Unit, Unit> CopyCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> PinCommand { get; set; } = null!;
    // Toolbar "freeze screen" toggle: freezes/unfreezes the CURRENT overlay live, with immediate effect. Distinct
    // from the FreezeScreenOnScreenshot setting, which only decides the initial state of the NEXT capture. See
    // ToggleFreezeFrameLiveAsync. (Replaces the old lock-selection toggle, consolidated into freeze-frame.)
    public ReactiveCommand<Unit, Unit> ToggleFreezeScreenCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ScrollingCaptureCommand { get; set; } = null!;
    public ReactiveCommand<ScrollingCaptureDirection, Unit> SetScrollDirectionCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> CloseCommand { get; set; } = null!;
    // Esc-specific: two-stage dismiss (clear a drawn box first, then close). Kept separate from CloseCommand
    // so the right-click Close menu and after-capture closes still close outright.
    public ReactiveCommand<Unit, Unit> DismissOrCloseCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleModeCommand { get; set; } = null!;
    public ReactiveCommand<bool, Unit> SetCaptureModeCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> SetTranslationModeCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> StartRecordingCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> PauseRecordingCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> StopRecordingCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> CopyRecordingCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> HandleScreenshotModeHotkeyCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> HandleRecordingModeHotkeyCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleSelectionModeCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> HandleActiveActionHotkeyCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> SwitchToSnipCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> SwitchToRecordCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> SwitchToTranslateCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> RemoveBackgroundCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> InteractiveRemovalCommand { get; set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleTopmostCommand { get; set; } = null!;
    private DateTime _lastGlobalHotkeyUtc = DateTime.MinValue;
    private int _lastGlobalHotkeyId = -1;

    public void HandleGlobalHotkey(int id)
    {
        if (_settings == null || _services == null) return;

        // While a manual scrolling-capture session is active: pressing the trigger (Shift+F5)
        // again finishes it, and the temporary global hotkeys registered for the session finish
        // (Pin key) or cancel (Close key). These work even when the target window is focused,
        // unlike the low-level keyboard hook.
        if (_manualScrollActive && (id == HotkeyIds.ScrollingCapture || id == HotkeyIds.ScrollingCaptureFinish))
        {
            FinishManualScrollCapture(cancelled: false);
            return;
        }

        if (_manualScrollActive && id == HotkeyIds.ScrollingCaptureCancel)
        {
            FinishManualScrollCapture(cancelled: true);
            return;
        }

        // Temporary registrations that exist only while an unfocused overlay is up (see
        // SnipWindowViewModel.UnfocusedHotkeys.cs), routed before the main-window hotkey mapping.
        if (TryHandleUnfocusedOverlayHotkey(id))
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (id == _lastGlobalHotkeyId && (now - _lastGlobalHotkeyUtc) < TimeSpan.FromMilliseconds(600))
        {
            return;
        }
        _lastGlobalHotkeyId = id;
        _lastGlobalHotkeyUtc = now;
        
        string pressedHotkey = _services.HotkeyRouter.GetPressedHotkeyText(
            id,
            SnipHotkey,
            RecordHotkey,
            TranslateHotkey,
            TextCopyHotkey);

        AppLog.Debug("SnipWindowViewModel.ModeRouting", $"[SnipWindowViewModel] HandleGlobalHotkey ID={id}, Pressed={pressedHotkey}, ActiveAction={ActiveActionHotkey}, ActiveToolbar={ActiveToolbarHotkey}, Mode={CurrentMode}");

        if (TryHandleModeSwitchHotkey(pressedHotkey)) return;

        var routeAction = _services.HotkeyRouter.ResolveSnipGlobalHotkeyAction(
            id,
            pressedHotkey,
            ActiveActionHotkey,
            ActiveToolbarHotkey);

        switch (routeAction)
        {
            case HotkeyRouterService.SnipGlobalHotkeyAction.ActiveAction:
                AppLog.Debug("SnipWindowViewModel.ModeRouting", "[SnipWindowViewModel] Routed to ActiveAction hotkey.");
                HandleActiveActionHotkeyCommand?.Execute().SubscribeLoggingErrors();
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.ToggleToolbar:
                AppLog.Debug("SnipWindowViewModel.ModeRouting", "[SnipWindowViewModel] Routed to ToggleToolbar hotkey.");
                ToggleToolbarCommand?.Execute().SubscribeLoggingErrors();
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.ScreenshotMode:
                HandleScreenshotModeHotkeyCommand?.Execute().SubscribeLoggingErrors();
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.RecordingMode:
                HandleRecordingModeHotkeyCommand?.Execute().SubscribeLoggingErrors();
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.TranslateMode:
                SetTranslationModeCommand?.Execute().SubscribeLoggingErrors();
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.CopyAutoAction:
                AutoActionMode = SnipAutoAction.Copy;
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.TextCopyAutoAction:
                AutoActionMode = SnipAutoAction.TextCopy;
                break;
            case HotkeyRouterService.SnipGlobalHotkeyAction.ScrollingCaptureAutoAction:
                AutoActionMode = SnipAutoAction.ScrollingCapture;
                break;
        }
    }

    private bool TryHandleModeSwitchHotkey(string pressedHotkey)
    {
        if (string.IsNullOrWhiteSpace(pressedHotkey) || _settings == null || !CanSwitchMode)
            return false;

        switch (CurrentMode)
        {
            case SnipMode.Screenshot:
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, SnipKeys?.SwitchToTranslate))
                    { SwitchToTranslateCommand?.Execute().SubscribeLoggingErrors(); return true; }
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, SnipKeys?.SwitchToRecord))
                    { SwitchToRecordCommand?.Execute().SubscribeLoggingErrors(); return true; }
                break;
            case SnipMode.Recording:
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, RecordKeys?.SwitchToSnip))
                    { SwitchToSnipCommand?.Execute().SubscribeLoggingErrors(); return true; }
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, RecordKeys?.SwitchToTranslate))
                    { SwitchToTranslateCommand?.Execute().SubscribeLoggingErrors(); return true; }
                break;
            case SnipMode.Translation:
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, TranslateKeys?.SwitchToSnip))
                    { SwitchToSnipCommand?.Execute().SubscribeLoggingErrors(); return true; }
                if (StringComparer.OrdinalIgnoreCase.Equals(pressedHotkey, TranslateKeys?.SwitchToRecord))
                    { SwitchToRecordCommand?.Execute().SubscribeLoggingErrors(); return true; }
                break;
        }
        return false;
    }

    public void HandleCaptureModeRequest(CaptureMode mode)
    {
        switch (mode)
        {
            case CaptureMode.Normal:
                LockSelectedScreenshotSelection = false;
                AutoActionMode = ResolveAutoActionMode(mode);
                HandleScreenshotModeHotkeyCommand?.Execute().SubscribeLoggingErrors();
                // Reused overlay: the snip hotkey was pressed while the overlay is still open, so OnOpened does
                // NOT run again and the open-time OCR auto-scan never re-fires. Re-trigger it here so re-entering
                // screenshot mode shows OCR candidates just like a fresh open.
                RequestOcrAutoScanOnEntry("ReenterNormal");
                break;
            case CaptureMode.Record:
                LockSelectedScreenshotSelection = false;
                HandleRecordingModeHotkeyCommand?.Execute().SubscribeLoggingErrors();
                break;
            case CaptureMode.Pin:
                LockSelectedScreenshotSelection = false;
                HandleActiveActionHotkeyCommand?.Execute().SubscribeLoggingErrors();
                break;
            case CaptureMode.Translate:
                LockSelectedScreenshotSelection = false;
                SetTranslationModeCommand?.Execute().SubscribeLoggingErrors();
                break;
            case CaptureMode.Copy:
                LockSelectedScreenshotSelection = false;
                AutoActionMode = SnipAutoAction.Copy;
                break;
            case CaptureMode.TextCopy:
                LockSelectedScreenshotSelection = false;
                AutoActionMode = SnipAutoAction.TextCopy;
                break;
            case CaptureMode.ScrollingCapture:
                LockSelectedScreenshotSelection = false;
                AutoActionMode = SnipAutoAction.ScrollingCapture;
                break;
        }
    }

    internal static SnipAutoAction ResolveAutoActionMode(CaptureMode mode)
    {
        return mode switch
        {
            CaptureMode.Normal => SnipAutoAction.None,
            CaptureMode.Copy => SnipAutoAction.Copy,
            CaptureMode.Pin => SnipAutoAction.Pin,
            CaptureMode.Record => SnipAutoAction.EnterRecordMode,
            CaptureMode.TextCopy => SnipAutoAction.TextCopy,
            CaptureMode.ScrollingCapture => SnipAutoAction.ScrollingCapture,
            _ => SnipAutoAction.None
        };
    }


    // Init Method
    private void InitializeActionCommands()
    {
        var canExecuteHotkeys = CreateCanExecuteHotkeys();

        PinCommand = CreateAsyncCommand(ExecutePinActionAsync, nameof(PinCommand), canExecuteHotkeys);

        ToggleFreezeScreenCommand = CreateAsyncCommand(
            ToggleFreezeFrameLiveAsync, nameof(ToggleFreezeScreenCommand), canExecuteHotkeys);

        CopyCommand = CreateAsyncCommand(
            async () =>
            {
                if (CurrentMode != SnipMode.Recording) await Copy();
                else await CopyRecording();
            },
            nameof(CopyCommand),
            canExecuteHotkeys);

        SaveCommand = CreateAsyncCommand(Save, nameof(SaveCommand), canExecuteHotkeys);


        ScrollingCaptureCommand = CreateAsyncCommand(ExecuteScrollingCapture, nameof(ScrollingCaptureCommand), canExecuteHotkeys);

        SetScrollDirectionCommand = CreateCommand<ScrollingCaptureDirection>(
            direction => ScrollingCaptureDirection = direction,
            nameof(SetScrollDirectionCommand),
            canExecuteHotkeys);

        CloseCommand = CreateCommand(Close, nameof(CloseCommand), canExecuteHotkeys);
        DismissOrCloseCommand = CreateCommand(DismissOrClose, nameof(DismissOrCloseCommand), canExecuteHotkeys);

        ToggleModeCommand = CreateCommand(
            () => SwitchMode(CurrentMode == SnipMode.Recording ? SnipMode.Screenshot : SnipMode.Recording),
            nameof(ToggleModeCommand),
            canExecuteHotkeys);

        SetCaptureModeCommand = CreateCommand<bool>(
            isRecord => SwitchMode(isRecord ? SnipMode.Recording : SnipMode.Screenshot),
            nameof(SetCaptureModeCommand),
            canExecuteHotkeys);

        StartRecordingCommand = CreateAsyncCommand(StartRecording, nameof(StartRecordingCommand));

        var canPauseRecordingHotkey = this.WhenAnyValue(
            x => x.RecState,
            x => x.IsInputFocused,
            (rec, textFocus) => rec != RecordingState.Idle && !textFocus);
        PauseRecordingCommand = CreateAsyncCommand(PauseRecording, nameof(PauseRecordingCommand), canPauseRecordingHotkey);
        StopRecordingCommand = CreateAsyncCommand(StopRecording, nameof(StopRecordingCommand));
        CopyRecordingCommand = CreateAsyncCommand(CopyRecording, nameof(CopyRecordingCommand));

        HandleScreenshotModeHotkeyCommand = CreateCommand(
            () => SwitchMode(SnipMode.Screenshot), nameof(HandleScreenshotModeHotkeyCommand), canExecuteHotkeys);

        // USER REQUEST: F2 always switches/sets Record Mode, never auto-starts recording
        HandleRecordingModeHotkeyCommand = CreateCommand(
            () => SwitchMode(SnipMode.Recording), nameof(HandleRecordingModeHotkeyCommand), canExecuteHotkeys);

        ToggleSelectionModeCommand = CreateCommand(() =>
        {
            if (RecState != RecordingState.Idle || CurrentMode == SnipMode.Translation)
            {
                return;
            }

            DeactivateDrawingInteraction();
            if (CurrentState == SnipState.Selecting || CurrentState == SnipState.Selected)
            {
                CurrentState = SnipState.Detecting;
                SelectionRect = new Rect(0, 0, 0, 0);
                return;
            }

            ShowTopLoadingBar = false;
            CurrentState = SnipState.Selecting;
            SelectionRect = new Rect(0, 0, 0, 0);
        }, nameof(ToggleSelectionModeCommand), canExecuteHotkeys);

        // F6/F8: current-mode action keys for screenshot/record/translation.
        // F1/F2/F3 are reserved for Screenshot/Record/Translate mode switching while selecting.
        HandleActiveActionHotkeyCommand = CreateCommand(HandleActiveActionHotkey, nameof(HandleActiveActionHotkeyCommand), canExecuteHotkeys);

        SetTranslationModeCommand = CreateCommand(ToggleTranslationMode, nameof(SetTranslationModeCommand), canExecuteHotkeys);

        var canSwitchToSnip = CreateCanSwitchToMode(SnipMode.Screenshot);
        SwitchToSnipCommand = CreateCommand(() => SwitchMode(SnipMode.Screenshot), nameof(SwitchToSnipCommand), canSwitchToSnip);

        var canSwitchToRecord = CreateCanSwitchToMode(SnipMode.Recording);
        SwitchToRecordCommand = CreateCommand(() => SwitchMode(SnipMode.Recording), nameof(SwitchToRecordCommand), canSwitchToRecord);

        var canSwitchToTranslate = CreateCanSwitchToMode(SnipMode.Translation);
        SwitchToTranslateCommand = CreateCommand(() => SwitchMode(SnipMode.Translation), nameof(SwitchToTranslateCommand), canSwitchToTranslate);

        var canRemoveBackground = this.WhenAnyValue(
            x => x.CurrentMode, 
            x => x.ShowProcessingOverlay, 
            (mode, isProc) => mode != SnipMode.Recording && !isProc);

        RemoveBackgroundCommand = CreateAsyncCommand(async () =>
        {
            // Pin first, then run AI
            await Pin(true, false);
        }, nameof(RemoveBackgroundCommand), canRemoveBackground);

        InteractiveRemovalCommand = CreateAsyncCommand(async () =>
        {
            // Pin first, then run interactive AI
            await Pin(false, true);
        }, nameof(InteractiveRemovalCommand), canRemoveBackground);

        ToggleTopmostCommand = CreateCommand(() =>
        {
            IsTopmost = !IsTopmost;
            AppLog.Debug("SnipWindowViewModel.ModeRouting", $"[SnipWindow] Topmost toggled to: {IsTopmost}");
            _host.SetStatus(IsTopmost ? "Topmost ON" : "Topmost OFF");
        }, nameof(ToggleTopmostCommand));
        
    }

    private IObservable<bool> CreateCanExecuteHotkeys()
    {
        return this.WhenAnyValue(x => x.IsInputFocused, x => !x);
    }

    private IObservable<bool> CreateCanSwitchToMode(SnipMode targetMode)
    {
        return this.WhenAnyValue(
            x => x.CurrentMode,
            x => x.RecState,
            x => x.IsInputFocused,
            (mode, rec, focus) => mode != targetMode && rec == RecordingState.Idle && !focus);
    }

    private async Task ExecutePinActionAsync()
    {
        if (CurrentMode != SnipMode.Recording)
        {
            await Pin(false);
            return;
        }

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
    }

    internal static RecordingPinAction ResolveRecordingPinAction(
        RecordingState recordingState,
        SnipState currentState,
        bool hasCurrentRecording)
    {
        if (recordingState is RecordingState.Recording or RecordingState.Paused)
        {
            return RecordingPinAction.PinRecording;
        }

        if (recordingState != RecordingState.Idle)
        {
            return RecordingPinAction.None;
        }

        // A selected idle region always represents a new recording request.
        // A finalized path from an older SnipWindow must never take precedence.
        if (currentState == SnipState.Selected)
        {
            return RecordingPinAction.StartRecording;
        }

        return hasCurrentRecording
            ? RecordingPinAction.PinRecording
            : RecordingPinAction.None;
    }

    private void HandleActiveActionHotkey()
    {
        // Guard against duplicate dispatch from low-level/global + window-level key routing.
        // Without this, one key press can start and immediately stop recording, producing a 1-frame file.
        var now = DateTime.UtcNow;
        var cooldown = (CurrentMode == SnipMode.Recording)
            ? TimeSpan.FromMilliseconds(1800)
            : TimeSpan.FromMilliseconds(350);
        if ((now - _lastActiveActionHotkeyUtc) < cooldown)
        {
            return;
        }
        _lastActiveActionHotkeyUtc = now;

        AppLog.Debug("SnipWindowViewModel.ModeRouting", $"[SnipWindowViewModel] HandleActiveActionHotkeyCommand invoked. Mode: {CurrentMode}, RecState: {RecState}");
        if (CurrentMode == SnipMode.Translation)
        {
            AppLog.Debug("SnipWindowViewModel.ModeRouting", "[ActiveAction] Translation: toggle results");
            // 翻譯模式：切換結果顯示
            ShowTranslationResults = !ShowTranslationResults;
            return;
        }

        // 錄影模式（正在錄製/暫停）：停止並釘選
        if (CurrentMode == SnipMode.Recording && RecState != RecordingState.Idle)
        {
            // Ignore accidental immediate second trigger right after recording starts
            // (e.g. duplicate key routing / key-repeat burst).
            if (RecState == RecordingState.Recording &&
                (DateTime.UtcNow - _recordingActiveStartUtc) < TimeSpan.FromMilliseconds(900))
            {
                AppLog.Debug("SnipWindowViewModel.ModeRouting", "[ActiveAction] Recording: ignored immediate stop guard");
                return;
            }

            AppLog.Debug("SnipWindowViewModel.ModeRouting", "[ActiveAction] Recording: stop/pin");
            PinCommand?.Execute().SubscribeLoggingErrors();
            return;
        }

        // 錄影模式（空閒且已選取）：開始錄影
        if (CurrentMode == SnipMode.Recording && CurrentState == SnipState.Selected)
        {
            AppLog.Debug("SnipWindowViewModel.ModeRouting", "[ActiveAction] Recording: start");
            StartRecordingCommand?.Execute().SubscribeLoggingErrors();
            return;
        }

        // 截圖模式或未進入錄影：釘選
        AppLog.Debug("SnipWindowViewModel.ModeRouting", "[SnipWindowViewModel] Invoking PinCommand.");
        PinCommand?.Execute().SubscribeLoggingErrors();
    }

    // 已在翻譯模式，點擊則切換回截圖模式
    private void ToggleTranslationMode() =>
        SwitchMode(CurrentMode == SnipMode.Translation ? SnipMode.Screenshot : SnipMode.Translation);

    private void EnterTranslationMode()
    {
        // 進入翻譯模式並重置選取狀態
        CurrentMode = SnipMode.Translation;
        CurrentState = SnipState.Detecting;
        SelectionRect = default;
        RefreshInteractionRegion();
        InitializeTranslationToolbarPosition();
        LogTranslationMemoryState("translation-enter-command");
    }

    private ReactiveCommand<Unit, Unit> CreateCommand(Action execute, string commandName)
    {
        return ReactiveCommandLifecycleHelper.CreateCommand(
            execute,
            canExecute: null,
            commandName,
            _disposables,
            nameof(SnipWindowViewModel));
    }

    private ReactiveCommand<Unit, Unit> CreateCommand(Action execute, string commandName, IObservable<bool> canExecute)
    {
        return ReactiveCommandLifecycleHelper.CreateCommand(
            execute,
            canExecute,
            commandName,
            _disposables,
            nameof(SnipWindowViewModel));
    }

    private ReactiveCommand<TParam, Unit> CreateCommand<TParam>(Action<TParam> execute, string commandName, IObservable<bool> canExecute)
    {
        return ReactiveCommandLifecycleHelper.CreateCommand(
            execute,
            canExecute,
            commandName,
            _disposables,
            nameof(SnipWindowViewModel));
    }

    private ReactiveCommand<Unit, Unit> CreateAsyncCommand(Func<Task> execute, string commandName)
    {
        return ReactiveCommandLifecycleHelper.CreateAsyncCommand(
            execute,
            canExecute: null,
            commandName,
            _disposables,
            nameof(SnipWindowViewModel));
    }

    private ReactiveCommand<Unit, Unit> CreateAsyncCommand(Func<Task> execute, string commandName, IObservable<bool> canExecute)
    {
        return ReactiveCommandLifecycleHelper.CreateAsyncCommand(
            execute,
            canExecute,
            commandName,
            _disposables,
            nameof(SnipWindowViewModel));
    }

    private async Task StartRecording()
    {
        await ExecuteStartRecordingAsync();
    }

    private async Task PauseRecording()
    {
        await ExecutePauseRecordingAsync();
    }

    private async Task StopRecording()
    {
        await ExecuteStopRecordingAsync();
    }

    private bool _isProcessingRecording = false;

    private async Task CopyRecording()
    {
        await ExecuteCopyRecordingAsync();
    }

    private async Task PinRecording()
    {
        await ExecutePinRecordingAsync();
    }

    private async Task Copy() 
    {
        await ExecuteCopyAsync();
    }

    private async Task Save() 
    {
        await ExecuteSaveAsync();
    }
    
    private async Task Pin(bool runAI = false, bool initialInteractive = false)
    {
        await ExecutePinAsync(runAI, initialInteractive);
    }

    private void Close()
    {
        // During manual scrolling capture the Close key (Esc) cancels the session.
        if (_manualScrollActive)
        {
            FinishManualScrollCapture(cancelled: true);
            return;
        }

        _scanCts?.Cancel();
        CloseAction?.Invoke();
    }

    /// <summary>
    /// The single Esc / dismiss decision for the snip overlay, invoked by BOTH the Esc key-binding
    /// (screenshot / recording modes) and the low-level keyboard hook (translation / unfocused capture), so the
    /// behaviour can't diverge. Two-stage in box-select: a finalized box is cleared first (staying in manual
    /// draw mode) and only a second Esc — with no box — closes the overlay.
    /// </summary>
    public void DismissOrClose()
    {
        if (_manualScrollActive) { FinishManualScrollCapture(cancelled: true); return; }
        if (IsEnteringText) { CancelTextEntryCommand.Execute(Unit.Default).SubscribeLoggingErrors(); return; }
        if (RecState != RecordingState.Idle) { return; }
        if (IsTranslationMode) { Close(); return; }
        if (IsDrawingMode) { IsDrawingMode = false; return; }
        if (ShouldClearBoxToDraw(CurrentState, SelectionRect.Width > 0 && SelectionRect.Height > 0))
        {
            SelectionRect = new Rect(0, 0, 0, 0);
            // Return to the auto-detect (Detecting) ready state — NOT Selecting. Detecting is the full "ready to
            // select" state: hover-to-auto-select a window/OCR region, the AI-scan overlay, AND manual drag; it
            // also hides the selection visual, so no stray wings render at the origin. Entering it starts the OCR
            // scan (SnipSelectionStateController). A second start here, left from when that path could be skipped,
            // ran a second detection of the same picture right behind the first.
            CurrentState = SnipState.Detecting;
            return;
        }
        Close();
    }

    public void HandleRightClick()
    {
        if (RecState != RecordingState.Idle) return;

        // 翻譯模式下右鍵點擊空白處不關閉視窗 (避免與右鍵刪除選取框衝突)
        if (CurrentMode == SnipMode.Translation) return;

        if (CurrentState == SnipState.Selecting || CurrentState == SnipState.Selected)
        {
            CurrentState = SnipState.Detecting;
            SelectionRect = new Rect(0,0,0,0);
        }
        else
        {
            Close();
        }
    }
}
