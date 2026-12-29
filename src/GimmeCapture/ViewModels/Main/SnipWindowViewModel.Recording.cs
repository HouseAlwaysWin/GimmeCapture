using Avalonia;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using ReactiveUI;
using ReactiveUI.Reactive;
using GimmeCapture.Services.Core.Infrastructure;
using System;
using System.Threading.Tasks;

namespace GimmeCapture.ViewModels.Main;

public partial class SnipWindowViewModel
{
    /// <summary>
    /// Logical rect passed to <see cref="RecordingService.StartAsync"/>. Usually equals <see cref="SelectionRect"/> when
    /// <see cref="RecordingUsesWindowsExcludeFromCapture"/> is true (WDA_EXCLUDEFROMCAPTURE). Otherwise may be inset when annotations prevent exclusion.
    /// </summary>
    private Rect? _recordingCaptureLogicalRect;

    /// <summary>
    /// When true, SnipWindow uses Windows exclude-from-capture so FFmpeg records the full <see cref="SelectionRect"/> without overlay chrome (no smaller output size).
    /// False when <see cref="Annotations"/> is non-empty (ink must stay visible to capture) or not on Windows — then <see cref="GetRecordingCaptureRegionExcludingVisibleChrome"/> is used.
    /// </summary>
    private bool _recordingUsesWindowsExcludeFromCapture;
    private bool _recordStartInFlight;
    // Set once when the disk-space guard auto-stops a recording, so the 200ms poll doesn't re-trigger.
    private bool _lowDiskStopTriggered;
    // Set once when the configured max recording length auto-stops a recording (same latch pattern).
    private bool _autoStopLengthTriggered;
    // Stop the recording if free space on the temp drive drops below this (leaves headroom for finalize).
    private const long MinFreeDiskBytes = 500L * 1024 * 1024;
    private DateTime _lastRecordStartAttemptUtc = DateTime.MinValue;

    // Folder holding the per-window files when recording multiple windows to separate files; null otherwise.
    private string? _separateRecordingFolder;

    // Whether this recording went to the temp folder, unsaved, rather than straight into the fixed video folder.
    private bool _recordingToTempFolder;

    // Per-output logical bounds for separate-window recording, captured at START (index-aligned with the output
    // files). Snapshotted because the pin path runs after ClearRecordingSelectionVisuals() empties
    // _recordWindowHandles (via SelectionRect=default), so SeparateOutputBoundsForIndex can no longer look them up.
    private System.Collections.Generic.List<Rect>? _separateOutputLogicalBounds;

    public bool RecordingUsesWindowsExcludeFromCapture => _recordingUsesWindowsExcludeFromCapture;

    /// <summary>
    /// Fallback when WDA cannot be used: crop gdigrab region inside the selection so border/corners are not in the file (output size is smaller than the selection).
    /// </summary>
    private Rect GetRecordingCaptureRegionExcludingVisibleChrome()
    {
        var r = SelectionRect;
        if (_settings == null) return r;

        bool hideDeco = _settings.HideRecordSelectionDecoration;

        const double cornerMarginPad = 1.5;
        const double edgePad = 2.0;

        // The selection border is always shown, so always inset past it so it is not captured.
        double inset = SelectionBorderThickness * 2 + 1;
        if (!hideDeco)
            inset = Math.Max(inset, SelectionIconSize + SelectionBorderThickness + cornerMarginPad + edgePad);

        if (inset <= 0)
            return r;

        const double minRemain = 8.0;
        if (r.Width <= 2 * inset + minRemain || r.Height <= 2 * inset + minRemain)
            return r;

        return new Rect(r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset);
    }

    private void ResetRecordingDurationTracking()
    {
        _recordingAccumulatedDuration = TimeSpan.Zero;
        _recordingActiveStartUtc = DateTime.UtcNow;
        _lastRecordingState = RecordingState.Idle;
        _lowDiskStopTriggered = false;
        _autoStopLengthTriggered = false;
        RecordingDuration = TimeSpan.Zero;
    }

    private void EnsureRecordingTimerStarted()
    {
        if (_recordTimer == null)
        {
            _recordTimer = new Avalonia.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _recordTimer.Tick += (_, _) => UpdateRecordingDurationFromClock();
        }

        if (!_recordTimer.IsEnabled)
        {
            _recordTimer.Start();
        }
    }

    private void HandleRecordingStateChanged(RecordingState newState)
    {
        // The selection border/decoration are hidden while recording (HideFrameBorder/HideSelectionDecoration
        // gate on RecState) to avoid the un-clearable capture-excluded DWM ghost — re-evaluate them on every change.
        this.RaisePropertyChanged(nameof(HideFrameBorder));
        this.RaisePropertyChanged(nameof(HideSelectionDecoration));

        if (newState == RecordingState.Idle)
        {
            if (_recordingUsesWindowsExcludeFromCapture)
            {
                _recordingUsesWindowsExcludeFromCapture = false;
                this.RaisePropertyChanged(nameof(RecordingUsesWindowsExcludeFromCapture));
            }
            SyncRecordingScreenCaptureAffinity?.Invoke();
        }

        var nowUtc = DateTime.UtcNow;

        // Close the active recording segment when leaving Recording state.
        if (_lastRecordingState == RecordingState.Recording && newState != RecordingState.Recording)
        {
            var delta = nowUtc - _recordingActiveStartUtc;
            if (delta > TimeSpan.Zero)
            {
                _recordingAccumulatedDuration += delta;
            }
        }

        // Open a new active segment when entering Recording state.
        if (_lastRecordingState != RecordingState.Recording && newState == RecordingState.Recording)
        {
            _recordingActiveStartUtc = nowUtc;
            EnsureRecordingTimerStarted();
        }

        if (newState == RecordingState.Idle && _recordTimer?.IsEnabled == true)
        {
            _recordTimer.Stop();
        }

        _lastRecordingState = newState;
        UpdateRecordingDurationFromClock();
    }

    private void UpdateRecordingDurationFromClock()
    {
        TimeSpan duration = _recordingAccumulatedDuration;

        if (RecState == RecordingState.Recording)
        {
            var live = DateTime.UtcNow - _recordingActiveStartUtc;
            if (live > TimeSpan.Zero)
            {
                duration += live;
            }

            // Size limit check
            if (_settings != null && _recordingService != null)
            {
                double maxMb = _settings.RecordingSettings.MaxRecordingSizeMB;
                if (maxMb > 0)
                {
                    long currentBytes = _recordingService.GetCurrentRecordingSizeBytes();
                    if (currentBytes > maxMb * 1024 * 1024)
                    {
                        AppLog.Debug("SnipWindowViewModel.Recording", $"Recording size limit reached: {currentBytes / 1024.0 / 1024.0:F2} MB > {maxMb} MB. Pinning...");
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            ExecutePinRecordingAsync().Forget("Recording.ExecutePin"));
                    }
                }

                // Auto-stop at the configured max recorded length (pause time excluded — `duration`
                // accumulates only Recording segments). Latched like the disk guard below.
                int maxSeconds = _settings.RecordingSettings.MaxRecordingSeconds;
                if (maxSeconds > 0 && !_autoStopLengthTriggered && duration >= TimeSpan.FromSeconds(maxSeconds))
                {
                    _autoStopLengthTriggered = true;
                    bool pin = _settings.RecordingSettings.AutoStopAction == RecordingAutoStopAction.Pin;
                    _host.SetStatus("RecordAutoStopReached");
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        (pin ? ExecutePinRecordingAsync() : ExecuteStopRecordingAsync(suppressSaveDialog: true))
                            .Forget("Recording.AutoStopLength"));
                }

                // Disk-space guard: stop and keep what's captured before the drive fills up mid-write.
                if (!_lowDiskStopTriggered && _recordingService.GetTempDriveAvailableBytes() < MinFreeDiskBytes)
                {
                    _lowDiskStopTriggered = true;
                    AppLog.Debug("SnipWindowViewModel.Recording", "Low disk space — stopping recording to preserve the capture.");
                    _host.SetStatus("RecordLowDiskSpace");
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        ExecutePinRecordingAsync().Forget("Recording.LowDiskStop"));
                }
            }
        }

        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        RecordingDuration = duration;
    }

    private async Task ExecuteStartRecordingAsync()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastRecordStartAttemptUtc) < TimeSpan.FromMilliseconds(1200))
        {
            return;
        }
        _lastRecordStartAttemptUtc = now;

        if (_recordStartInFlight)
        {
            return;
        }

        _recordStartInFlight = true;
        try
        {
            if (_recordingService == null || _settings == null || _services == null)
            {
                return;
            }

            // The record toolbar is always visible in record mode (fixed top-center), so guard against
            // starting with nothing chosen: need picked window(s) or a non-empty drawn/monitor region.
            Rect onScreens = RecordingFrameSize.OnScreens(SelectionRect, ViewportSize);
            bool hasTarget = _recordWindowHandles.Count > 0
                || (onScreens.Width >= 2 && onScreens.Height >= 2);
            if (!hasTarget)
            {
                _host.SetStatus("RecordSelectTargetFirst");
                return;
            }

            // Validate before showing the countdown so the user does not wait
            // only to discover that recording cannot start. On the pool: if nothing has loaded FFmpeg yet, this is
            // where ~150 MB of native libraries get loaded.
            if (!await Task.Run(_services.FfmpegDownloader.IsFFmpegAvailable))
            {
                _host.SetStatus("FFmpegNotReady");
                return;
            }

            string format = _settings.RecordingSettings.RecordFormat?.ToLowerInvariant() ?? "mp4";
            if (format == "gif" && !RecordingFormatCapabilities.IsGifAvailable())
            {
                _host.SetStatus("GifUnavailableReason");
                return;
            }

            var launchResult = await _host.RunCaptureActionAsync(
                CaptureMode.Record,
                () => StartRecordingCoreAsync(format));
            if (launchResult != CaptureLaunchResult.Launched)
            {
                ShowAction?.Invoke();
                FocusWindowAction?.Invoke();
            }
        }
        finally
        {
            _recordStartInFlight = false;
        }
    }

    private async Task StartRecordingCoreAsync(string format)
    {
        // Cancel any pending AI scans immediately
        _scanCts?.Cancel();
        _isLocalProcessing = false;
        ShowProcessingOverlay = false;
        ProcessingText = string.Empty;

        if (_recordingService == null || _settings == null || _services == null) return;

        // Use TempFolder setting if available, otherwise local Temp folder in app directory
        string tempDir = _settings.TempDirectory;
        if (string.IsNullOrEmpty(tempDir))
        {
            tempDir = RecordingTempDirectory.For(_services.SettingsService.BaseDataDirectory);
        }

        FileLocationService.EnsureDirectory(tempDir, "SnipRecording.EnsureTempDirectory");

        if (_settings.RecordingSettings.UseFixedRecordPath && !string.IsNullOrEmpty(_settings.RecordingSettings.VideoSaveDirectory))
        {
            // Ensure directory exists
            FileLocationService.EnsureDirectory(_settings.RecordingSettings.VideoSaveDirectory, "SnipRecording.EnsureVideoDirectory");
            string fileName = CaptureFileNameService.BuildFileName(format, _settings.FileNameTemplate);
            _currentRecordingPath = System.IO.Path.Combine(_settings.RecordingSettings.VideoSaveDirectory, fileName);
            _recordingToTempFolder = false;
        }
        else
        {
            // Named so that RecordingTempCleaner can tell it from anything else in a temp folder the user picked.
            _currentRecordingPath = System.IO.Path.Combine(tempDir, RecordingTempDirectory.NewRecordingFileName(format));
            _recordingToTempFolder = true;
        }

        bool useWindowsExcludeFromCapture = OperatingSystem.IsWindows() && Annotations.Count == 0;
        _recordingUsesWindowsExcludeFromCapture = useWindowsExcludeFromCapture;
        this.RaisePropertyChanged(nameof(RecordingUsesWindowsExcludeFromCapture));
        SyncRecordingScreenCaptureAffinity?.Invoke();

        _recordingCaptureLogicalRect = null;
        var region = useWindowsExcludeFromCapture
            ? SelectionRect
            : GetRecordingCaptureRegionExcludingVisibleChrome();

        // A picked window is recorded whole, wherever it is.
        if (_recordWindowHandles.Count == 0)
        {
            region = RecordingFrameSize.OnScreens(region, ViewportSize);
        }

        // Ensure size is even for ffmpeg
        if (region.Width % 2 != 0) region = region.WithWidth(region.Width - 1);
        if (region.Height % 2 != 0) region = region.WithHeight(region.Height - 1);

        ResetRecordingDurationTracking();
        bool enableSystemAudio = _settings.RecordSystemAudio;

        // Windows picked from the capture-scope picker record via WGC (follows the windows): 1 window =
        // single capture, 2+ = composite/separate per RecordMultiWindowMode. Region/monitor pass an empty
        // list and stay on the gdigrab desktop-region path.
        var windowHandles = new System.Collections.Generic.List<IntPtr>(_recordWindowHandles);

        // Separate mode: build one output path per window in a timestamped folder we can reveal afterwards.
        _separateRecordingFolder = null;
        _separateOutputLogicalBounds = null;
        System.Collections.Generic.List<string>? separateOutputFiles = null;
        if (windowHandles.Count >= 2 && RecordMultiWindowMode == MultiWindowMode.Separate)
        {
            separateOutputFiles = BuildSeparateOutputPaths(windowHandles, format);

            // Snapshot each window's logical bounds now, index-aligned with windowHandles/the output files. The
            // pin path needs these to size each pinned window correctly, but by then _recordWindowHandles is
            // cleared, so we can't look them up there — capture them here while the selection is still valid.
            var boundsSnapshot = new System.Collections.Generic.List<Rect>(windowHandles.Count);
            foreach (var hwnd in windowHandles)
            {
                Rect b = SelectionRect;
                foreach (var target in CaptureTargets)
                {
                    if (!target.IsMonitor && target.Hwnd == hwnd)
                    {
                        b = target.LogicalBounds;
                        break;
                    }
                }
                boundsSnapshot.Add(b);
            }
            _separateOutputLogicalBounds = boundsSnapshot;
        }

        if (await _recordingService.StartAsync(region, _currentRecordingPath, format, _settings.ShowRecordCursor, ScreenOffset, VisualScaling, _settings.RecordingSettings.RecordFPS, enableSystemAudio, _settings.RecordingSettings.RecordMicrophone, _settings.RecordingSettings.SelectedMicDeviceId, _settings.RecordingSettings.MicVolume, windowHandle: default, windowHandles: windowHandles, multiWindowMode: RecordMultiWindowMode, separateOutputFiles: separateOutputFiles))
        {
            _recordingCaptureLogicalRect = region;
            EnsureRecordingTimerStarted();
            this.RaisePropertyChanged(nameof(IsMicrophoneEnabled)); // reveal the mic meter for this recording
            // StartAsync resets the mute flags on the service; reflect that on the toolbar toggles for the new session.
            this.RaisePropertyChanged(nameof(IsSystemAudioMuted));
            this.RaisePropertyChanged(nameof(IsMicMuted));
            // Suppressed: on a machine where WGC can't deliver frames the region fallback IS the normal path, so
            // surfacing "… capture unavailable, recording the region instead" on every recording is just noise.
            // (The fallback still works; the limitation is logged.) Real start *failures* are still shown below.
            if (!string.IsNullOrWhiteSpace(_recordingService.LastStartWarning))
            {
                AppLog.Information($"Recording.StartWarning (suppressed in UI): {_recordingService.LastStartWarning}");
            }

            // A requested audio device was unavailable and capture fell back to none — notify the user so the
            // loss isn't silent (recording still proceeds without it).
            if (_recordingService.RequestedMicrophoneUnavailable)
            {
                _host.ShowToast("RecordMicUnavailable");
            }
            if (_recordingService.RequestedSystemAudioUnavailable)
            {
                _host.ShowToast("RecordSystemAudioUnavailable");
            }
        }
        else
        {
            _host.SetStatus(string.IsNullOrWhiteSpace(_recordingService.LastStartError)
                ? "Recording start failed. Please try again."
                : _recordingService.LastStartError);
            _recordingUsesWindowsExcludeFromCapture = false;
            this.RaisePropertyChanged(nameof(RecordingUsesWindowsExcludeFromCapture));
            SyncRecordingScreenCaptureAffinity?.Invoke();
        }
    }

    private async Task ExecutePauseRecordingAsync()
    {
        if (_recordingService == null) return;
        if (RecState == RecordingState.Recording) await _recordingService.PauseAsync();
        else if (RecState == RecordingState.Paused) await _recordingService.ResumeAsync();
    }

    /// <summary>
    /// Clears the on-screen selection visuals left by a recording: the yellow selection-border window region
    /// (drawn while <c>CurrentState == Selected</c> with a non-empty <see cref="SelectionRect"/>) and the
    /// window snap-candidate / AI-scan outlines. Without this the yellow frame stays drawn over the recorded
    /// window after stop/pin if the overlay isn't torn down promptly (dual-monitor repro). Emptying
    /// <see cref="SelectionRect"/> makes the region subscription re-run <c>UpdateWindowRegion</c>, which drops
    /// the border ring. Safe because pin/save sizing uses <c>_recordingCaptureLogicalRect</c>, captured at
    /// record start, not <see cref="SelectionRect"/>. See docs/WGC_HANDOFF.md.
    /// </summary>
    private void ClearRecordingSelectionVisuals()
    {
        AppLog.Information($"Recording.ClearVisuals v2 called: selBefore={SelectionRect} state={CurrentState} recState={RecState}");

        WindowRects = [];
        AIScanRects = [];

        // Empty the selection AND drop out of the Selected/Selecting state. The yellow selection border is a Grid
        // sized to SelectionRect and shown by StateToBoolConverter(CurrentState in {Selecting,Selected}); clearing
        // both guarantees it disappears even if the overlay isn't torn down and even if SelectionRect is re-set.
        SelectionRect = default;
        CurrentState = SnipState.Idle;

        // Belt-and-suspenders: directly collapse the Win32 border region now (the binding that does this is
        // throttled and may be disposed by an immediate Close), so the yellow ring can't linger as a stale frame.
        ForceClearSelectionRegionAction?.Invoke();

        // The yellow frame after recording was a SEPARATE leftover overlay window (a stale snip overlay or a
        // scrolling-capture region outline), not this window's own border — close any such leftovers now.
        CloseStaleOverlayWindowsAction?.Invoke();

        AppLog.Information($"Recording.ClearVisuals v2 done: selAfter={SelectionRect} state={CurrentState}");

        // DIAGNOSTIC: 2s after stop (overlay has closed by then), dump this process's top-level windows so we can
        // see what — if anything — still draws the lingering yellow recording frame (a real window vs a DWM ghost).
        System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(2000).ConfigureAwait(false);
            GimmeCapture.Services.Interop.Win32Helpers.LogTopLevelWindowsOfCurrentProcess("2s-after-stop");
            // Re-run the overlay scan/close on the UI thread now that any late-appearing leftover frame is present.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => CloseStaleOverlayWindowsAction?.Invoke());
        }).Forget("Recording.WinDiag");
    }

    /// <param name="suppressSaveDialog">Unattended stops (length auto-stop) must never pop the save
    /// dialog — a later cancel would delete the capture. The temp file is moved straight into the
    /// video save folder instead.</param>
    private async Task ExecuteStopRecordingAsync(bool suppressSaveDialog = false)
    {
        if (_recordingService == null || _settings == null) return;

        _recordTimer?.Stop();
        // Clear the selection border BEFORE StopAsync: finalize hides the capture-excluded overlay, and hiding it
        // while the yellow border is still drawn leaves that border as a DWM ghost. Clearing it first prevents that.
        ClearRecordingSelectionVisuals();
        await _recordingService.StopAsync();

        // Separate multi-window recording produced N files; save them all and skip the single-file flow.
        if (TryHandleSeparateOutputs(pin: false))
        {
            CloseAction?.Invoke();
            return;
        }

        // Use the actual output path from RecordingService (may have been modified during finalization)
        string? actualOutputPath = await ResolveRecordingFilePathAsync(_recordingService.OutputFilePath ?? _currentRecordingPath);
        string? revealPath = null;

        // No dialog to ask with either when the overlay closed mid-recording, which disposes this view model first.
        // That case revealed the temp file itself as the result, which RecordingTempCleaner deletes once it is a day
        // old, so it is moved into the video folder like an unattended stop.
        bool unattended = suppressSaveDialog || PickSaveFileAction == null;

        // Check if we need to prompt
        if (unattended && !_settings.RecordingSettings.UseFixedRecordPath
            && !string.IsNullOrEmpty(actualOutputPath) && System.IO.File.Exists(actualOutputPath))
        {
            // Unattended finish: move the temp file into the configured video folder (or MyVideos)
            // with a template-generated name — mirrors the dialog branch's move, minus the dialog.
            try
            {
                string dir = _settings.RecordingSettings.VideoSaveDirectory;
                if (string.IsNullOrEmpty(dir))
                {
                    dir = System.IO.Path.Combine(
                        System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyVideos),
                        "GimmeCapture");
                }
                FileLocationService.EnsureDirectory(dir, "SnipRecording.EnsureAutoStopDirectory");
                string ext = System.IO.Path.GetExtension(actualOutputPath).TrimStart('.');
                string fileName = CaptureFileNameService.BuildFileName(ext, _settings.FileNameTemplate);
                string targetPath = System.IO.Path.Combine(dir, fileName);
                await MoveRecordingAsync(actualOutputPath, targetPath);
                revealPath = targetPath;
            }
            catch (Exception ex)
            {
                AppLog.Error("Recording.AutoStopMoveOutput", ex);
                revealPath = actualOutputPath; // keep the capture reachable even if the move failed
            }
        }
        else if (!_settings.RecordingSettings.UseFixedRecordPath && PickSaveFileAction != null)
        {
            var targetPath = await PickSaveFileAction();
            if (!string.IsNullOrEmpty(targetPath))
            {
                if (!string.IsNullOrEmpty(actualOutputPath) && System.IO.File.Exists(actualOutputPath))
                {
                    try
                    {
                        await MoveRecordingAsync(actualOutputPath, targetPath);
                        revealPath = targetPath;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Recording.MoveOutput", ex);
                        // Show the user where the recording still is: left unmentioned in the temp folder, it would
                        // be gone a day later (RecordingTempCleaner).
                        revealPath = actualOutputPath;
                    }
                }
                else
                {
                    AppLog.Debug("SnipWindowViewModel.Recording", $"Recording output not found, save dialog had target but source missing: {actualOutputPath}");
                }
            }
            else
            {
                // User cancelled, delete temp file
                try
                {
                    if (!string.IsNullOrEmpty(actualOutputPath) && System.IO.File.Exists(actualOutputPath))
                    {
                        System.IO.File.Delete(actualOutputPath);
                        AppLog.Debug("SnipWindowViewModel.Recording", $"Deleted cancelled recording: {actualOutputPath}");
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warning("Recording.DeleteCancelled", ex);
                }
            }
        }
        else if (!string.IsNullOrEmpty(actualOutputPath) && System.IO.File.Exists(actualOutputPath))
        {
            revealPath = actualOutputPath;
        }

        if (!string.IsNullOrEmpty(revealPath))
        {
            var baseRect = _recordingCaptureLogicalRect ?? SelectionRect;
            int pw = Math.Max(2, (int)Math.Round(baseRect.Width > 1 ? baseRect.Width : 640.0));
            int ph = Math.Max(2, (int)Math.Round(baseRect.Height > 1 ? baseRect.Height : 360.0));
            _services?.CaptureHistory.AddVideoAsync(revealPath, pw, ph).Forget("CaptureHistory.AddVideo");
            if (_settings?.RevealAfterSave ?? true)
            {
                FileLocationService.RevealInFileExplorer(revealPath);
            }
        }

        CloseAction?.Invoke();
    }

    private Action<string, string> _moveRecordingFile = MoveReplacing;

    /// <summary>
    /// Test seam: stands in for the file move behind a save, so a test can hold the move and see that the thread the
    /// save runs on is not held with it. Production never calls this.
    /// </summary>
    internal void UseRecordingFileMoveForTest(Action<string, string> move) => _moveRecordingFile = move;

    /// <summary>
    /// Moves a finished recording to <paramref name="targetPath"/>, replacing a file already there. On the thread pool:
    /// to another drive a move is a full copy, about 58 MB for each minute of 1080p30, and on the UI thread it froze
    /// the app, its hotkeys included, until the copy was done.
    /// </summary>
    private Task MoveRecordingAsync(string sourcePath, string targetPath)
    {
        Action<string, string> move = _moveRecordingFile;
        return Task.Run(() => move(sourcePath, targetPath));
    }

    private static void MoveReplacing(string sourcePath, string targetPath)
    {
        if (System.IO.File.Exists(targetPath)) System.IO.File.Delete(targetPath);
        System.IO.File.Move(sourcePath, targetPath);
    }

    /// <summary>
    /// If the just-stopped recording produced multiple per-window files (separate mode), handles them all
    /// and returns true so the single-file finish flow is skipped. When <paramref name="pin"/> is set each
    /// file is opened as its own floating pin window; otherwise the files are added to history and their
    /// folder is revealed. (Every file is always added to history.)
    /// </summary>
    private bool TryHandleSeparateOutputs(bool pin)
    {
        if (_recordingService == null)
        {
            return false;
        }

        var outputs = _recordingService.SeparateOutputFiles;
        if (outputs.Count == 0)
        {
            return false;
        }

        bool hideDecoration = _settings?.HideRecordPinDecoration ?? false;
        bool hideBorder = _settings?.HideRecordPinBorder ?? false;

        for (int i = 0; i < outputs.Count; i++)
        {
            string file = outputs[i];
            if (string.IsNullOrEmpty(file) || !System.IO.File.Exists(file))
            {
                continue;
            }

            var bounds = SeparateOutputBoundsForIndex(i);
            var (pw, ph, ow, oh) = RecordingFrameSize.Pin(
                bounds.Width > 1 ? bounds.Width : 640.0, bounds.Height > 1 ? bounds.Height : 360.0, VisualScaling);

            if (pin && OpenPinnedVideoWindowAction != null)
            {
                try
                {
                    // Not a temp recording: the windows' files go to a folder of their own, the one Save reveals.
                    OpenPinnedVideoWindowAction(file, pw, ph, ow, oh, SelectionBorderColor, SelectionBorderThickness, hideDecoration, hideBorder, null);
                }
                catch
                {
                    FileLocationService.RevealInFileExplorer(file);
                }
            }

            _services?.CaptureHistory.AddVideoAsync(file, pw, ph).Forget("CaptureHistory.AddVideo");
        }

        if (!pin && (_settings?.RevealAfterSave ?? true) && !string.IsNullOrEmpty(_separateRecordingFolder))
        {
            FileLocationService.RevealInFileExplorer(_separateRecordingFolder!);
        }

        _recordingService.ClearLastRecording();
        return true;
    }

    /// <summary>Best-effort logical bounds for the i-th separate output (the picked window's bounds, else the selection).</summary>
    private Rect SeparateOutputBoundsForIndex(int index)
    {
        // Prefer the start-time snapshot: by pin time _recordWindowHandles has been cleared (SelectionRect=default
        // in ClearRecordingSelectionVisuals), so the live lookup below would always fall through to the full
        // multi-window bounding box and size every pin to the whole virtual desktop.
        if (_separateOutputLogicalBounds != null && index >= 0 && index < _separateOutputLogicalBounds.Count)
        {
            return _separateOutputLogicalBounds[index];
        }

        if (index >= 0 && index < _recordWindowHandles.Count)
        {
            IntPtr hwnd = _recordWindowHandles[index];
            foreach (var target in CaptureTargets)
            {
                if (!target.IsMonitor && target.Hwnd == hwnd)
                {
                    return target.LogicalBounds;
                }
            }
        }

        return _recordingCaptureLogicalRect ?? SelectionRect;
    }

    private System.Collections.Generic.List<string> BuildSeparateOutputPaths(System.Collections.Generic.List<IntPtr> handles, string format)
    {
        string baseDir = _settings != null && !string.IsNullOrEmpty(_settings.RecordingSettings.VideoSaveDirectory)
            ? _settings.RecordingSettings.VideoSaveDirectory
            : System.IO.Path.Combine(_services?.SettingsService.BaseDataDirectory ?? AppContext.BaseDirectory, "Recordings");

        string folder = System.IO.Path.Combine(baseDir, $"GimmeCapture_Windows_{DateTime.Now:yyyyMMdd_HHmmss}");
        FileLocationService.EnsureDirectory(folder, "SnipRecording.EnsureSeparateDir");
        _separateRecordingFolder = folder;

        var paths = new System.Collections.Generic.List<string>(handles.Count);
        for (int i = 0; i < handles.Count; i++)
        {
            string safe = SanitizeForFileName(WindowTitleForHandle(handles[i]));
            if (safe.Length > 40)
            {
                safe = safe.Substring(0, 40).TrimEnd();
            }

            paths.Add(System.IO.Path.Combine(folder, $"{i + 1:D2}_{safe}.{format}"));
        }

        return paths;
    }

    private string WindowTitleForHandle(IntPtr hwnd)
    {
        foreach (var target in CaptureTargets)
        {
            if (!target.IsMonitor && target.Hwnd == hwnd)
            {
                return target.DisplayName;
            }
        }

        return "window";
    }

    private static string SanitizeForFileName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "window";
        }

        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        string sanitized = sb.ToString().Trim();
        return sanitized.Length == 0 ? "window" : sanitized;
    }

    private async Task ExecuteCopyRecordingAsync()
    {
        if (_isProcessingRecording || _recordingService == null || _settings == null) return;

        _isProcessingRecording = true;
        try
        {
            _recordTimer?.Stop();
            ClearRecordingSelectionVisuals(); // before StopAsync — see ExecuteStopRecordingAsync (prevents border ghost).
            await _recordingService.StopAsync();

            // Separate mode has N files; copying N to the clipboard isn't meaningful, so save + reveal them.
            if (TryHandleSeparateOutputs(pin: false))
            {
                CloseAction?.Invoke();
                return;
            }

            string? actualOutputPath = await ResolveRecordingFilePathAsync(_recordingService.OutputFilePath ?? _currentRecordingPath);

            if (!string.IsNullOrEmpty(actualOutputPath) && System.IO.File.Exists(actualOutputPath))
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        // Full path: a bare "powershell" was resolved through PATH (see PowerShellClipboardCommand).
                        FileName = GimmeCapture.Services.Interop.PowerShellClipboardCommand.ExecutablePath,
                        Arguments = GimmeCapture.Services.Interop.PowerShellClipboardCommand.BuildSetClipboardArguments(actualOutputPath),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    // Waiting up to 2 s for PowerShell used to block the UI thread this command runs on.
                    await Task.Run(() =>
                    {
                        using var process = System.Diagnostics.Process.Start(psi);
                        process?.WaitForExit(2000);
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Warning("Recording.CopyToClipboard", ex);
                }
            }
            else
            {
                AppLog.Debug("SnipWindowViewModel.Recording", $"Video file not found at: {actualOutputPath}");
            }

            CloseAction?.Invoke();
        }
        finally
        {
            _isProcessingRecording = false;
        }
    }

    private async Task ExecutePinRecordingAsync()
    {
        if (ShowProcessingOverlay || _recordingService == null) return;

        bool hasRecordingContext = _recordingService.State != RecordingState.Idle
                                   || !string.IsNullOrEmpty(_currentRecordingPath);

        _isLocalProcessing = true;
        ShowProcessingOverlay = true;
        IsIndeterminate = true;
        ProcessingText = Localization["FinalizingRecording"] ?? "Finalizing...";
        try
        {
            _recordTimer?.Stop();
            ClearRecordingSelectionVisuals(); // before StopAsync — see ExecuteStopRecordingAsync (prevents border ghost).
            // Opt into the GIF audio sidecar: only the pin path uses it, so Save/Copy don't pay for it (finalize
            // runs inside StopAsync, so this must be set first).
            _recordingService.BuildPinAudioSidecar = true;
            await _recordingService.StopAsync();

            // Separate mode: pin each window's file as its own floating window.
            if (TryHandleSeparateOutputs(pin: true))
            {
                CloseAction?.Invoke();
                return;
            }

            if (hasRecordingContext)
            {
                string? recordingPath = await ResolveRecordingFilePathAsync(
                    _recordingService.OutputFilePath ?? _currentRecordingPath);

                AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] OutputFilePath={_recordingService.OutputFilePath}");
                AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] LastRecordingPath={_recordingService.LastRecordingPath}");
                AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] _currentRecordingPath={_currentRecordingPath}");
                AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] Resolved recordingPath={recordingPath}");
                AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] File.Exists={(!string.IsNullOrEmpty(recordingPath) && System.IO.File.Exists(recordingPath))}");
                if (!string.IsNullOrEmpty(recordingPath) && System.IO.File.Exists(recordingPath))
                    AppLog.Debug("SnipWindowViewModel.Recording", $"[Pin] FileSize={new System.IO.FileInfo(recordingPath).Length}");

                if (string.IsNullOrEmpty(recordingPath) || !System.IO.File.Exists(recordingPath))
                {
                    AppLog.Warning("Recording.PinRecording", $"Recording file not found: {recordingPath}");
                    // Still close the snip overlay — otherwise a failed pin leaves the selection on screen with
                    // no way to dismiss it (reported on the dual-monitor repro). See docs/WGC_HANDOFF.md.
                    CloseAction?.Invoke();
                    return;
                }

                // A GIF recording can't hold audio, so pin from the audio-bearing sidecar (when one was produced)
                // instead of the silent .gif — the pin then plays sound and non-gif re-exports keep it. History
                // and reveal below stay on the actual saved output (the .gif).
                string pinSource = !string.IsNullOrEmpty(_recordingService.PinSourceFilePath)
                    && System.IO.File.Exists(_recordingService.PinSourceFilePath)
                    ? _recordingService.PinSourceFilePath!
                    : recordingPath;

                // Decoded at the recording's own pixels and shown pixel for pixel. It was decoded at the region's size
                // in DIPs: at 125% a 1134x624 recording played at 907x499, stretched back up.
                var baseRect = _recordingCaptureLogicalRect ?? SelectionRect;
                var (pixelWidth, pixelHeight, originalWidth, originalHeight) = RecordingFrameSize.Pin(
                    baseRect.Width > 1 ? baseRect.Width : 640.0, baseRect.Height > 1 ? baseRect.Height : 360.0, VisualScaling);
                bool hideDecoration = _settings?.HideRecordPinDecoration ?? false;
                bool hideBorder = _settings?.HideRecordPinBorder ?? false;

                if (OpenPinnedVideoWindowAction != null)
                {
                    try
                    {
                        // A recording in the temp folder is the pin's from here: it deletes the file when it closes,
                        // unless the file itself went to the clipboard. When no pin opens, the file is revealed
                        // instead and stays.
                        OpenPinnedVideoWindowAction(
                            pinSource,
                            pixelWidth,
                            pixelHeight,
                            originalWidth,
                            originalHeight,
                            SelectionBorderColor,
                            SelectionBorderThickness,
                            hideDecoration,
                            hideBorder,
                            _recordingToTempFolder ? new UnsavedRecording(recordingPath, _services?.CaptureHistory) : null);
                    }
                    catch
                    {
                        FileLocationService.RevealInFileExplorer(recordingPath);
                    }
                }
                else
                {
                    FileLocationService.RevealInFileExplorer(recordingPath);
                }

                _services?.CaptureHistory.AddVideoAsync(recordingPath, pixelWidth, pixelHeight).Forget("CaptureHistory.AddVideo");

                _recordingService.ClearLastRecording();
                _currentRecordingPath = null;
                _recordingCaptureLogicalRect = null;
                CloseAction?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Recording.Pin", ex);
        }
        finally
        {
            _isLocalProcessing = false;
            ShowProcessingOverlay = false;
        }
    }

    private async Task<string?> ResolveRecordingFilePathAsync(string? preferredPath)
    {
        if (string.IsNullOrWhiteSpace(preferredPath)) return preferredPath;

        string path = preferredPath;

        for (int i = 0; i < 20; i++)
        {
            if (System.IO.File.Exists(path)) return path;
            await Task.Delay(100);
        }

        // Try common extension fallbacks if final output extension changed.
        string basePath = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(path) ?? string.Empty,
            System.IO.Path.GetFileNameWithoutExtension(path));

        string[] candidates = [".mp4", ".mkv", ".avi", ".webm", ".mov", ".gif"];
        foreach (var ext in candidates)
        {
            var alt = basePath + ext;
            if (System.IO.File.Exists(alt)) return alt;
        }

        // Keep original path for diagnostics if still not found.
        return path;
    }

}
