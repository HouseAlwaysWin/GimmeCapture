using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.Core.Interaction;
using GimmeCapture.ViewModels;
using GimmeCapture.ViewModels.Main;
using SkiaSharp;

namespace GimmeCapture.Tests.ViewModels;

public class SnipWindowViewModelTests
{
    [Fact]
    public void HandleRightClick_WhenSelecting_ResetsToDetectingAndEmptyRect()
    {
        var vm = new SnipWindowViewModel();
        vm.CurrentState = SnipState.Selecting;
        vm.SelectionRect = new Rect(10, 10, 100, 100);
        bool closed = false;
        vm.CloseAction = () => closed = true;

        vm.HandleRightClick();

        Assert.Equal(SnipState.Detecting, vm.CurrentState);
        Assert.Equal(new Rect(0, 0, 0, 0), vm.SelectionRect);
        Assert.False(closed, "Window should not close when resetting selection.");
    }

    [Fact]
    public void HandleRightClick_WhenSelected_ResetsToDetectingAndEmptyRect()
    {
        var vm = new SnipWindowViewModel();
        vm.CurrentState = SnipState.Selected;
        vm.SelectionRect = new Rect(10, 10, 100, 100);
        bool closed = false;
        vm.CloseAction = () => closed = true;

        vm.HandleRightClick();

        Assert.Equal(SnipState.Detecting, vm.CurrentState);
        Assert.Equal(new Rect(0, 0, 0, 0), vm.SelectionRect);
        Assert.False(closed, "Window should not close when resetting selection.");
    }

    [Fact]
    public void HandleRightClick_WhenDetecting_ClosesWindow()
    {
        var vm = new SnipWindowViewModel();
        vm.CurrentState = SnipState.Detecting;
        bool closed = false;
        vm.CloseAction = () => closed = true;

        vm.HandleRightClick();

        Assert.True(closed, "Window should close when right-clicking in Detecting state.");
    }

    // Half a translation reads like a whole one, so a translation stopped halfway leaves nothing behind.
    [Fact]
    public void APartOfATranslation_IsShown_ButNeitherKeptNorPinned()
    {
        var vm = new SnipWindowViewModel();
        var drawn = new Rect(100, 100, 400, 60);
        var box = new UserSelectionRect { Bounds = drawn };
        vm.UserSelections.Add(box);

        vm.ShowPartialTranslation(
            box,
            new TranslatedBlock { TranslatedText = "half a", InferredFontSize = 20 },
            fit: static sel => sel.GrowTo(sel.Bounds.WithHeight(90)));

        Assert.True(box.IsTranslated);
        Assert.Equal("half a", box.TranslatedText);
        Assert.Empty(vm.MaterializePersistentTranslationSelections());
        Assert.Same(box, Assert.Single(vm.UserSelections));

        vm.ClearPartialTranslation();

        Assert.False(box.IsTranslated);
        Assert.Equal(string.Empty, box.TranslatedText);
        Assert.Equal(drawn, box.Bounds);
    }

    [Fact]
    public void RefreshWindowRects_KeepsTopLevelVisualsWhileHoverTargetsChildCandidate()
    {
        var topLevel = new WindowCandidate(new Rect(0, 0, 300, 200), new IntPtr(1), IntPtr.Zero, new IntPtr(1), 0, WindowCandidateKind.TopLevel);
        var child = new WindowCandidate(new Rect(40, 40, 120, 80), new IntPtr(2), new IntPtr(1), new IntPtr(1), 1, WindowCandidateKind.ChildControl);
        var detection = new FakeWindowDetectionService([topLevel, child]);
        var capture = new Mock<IScreenCaptureService>(MockBehavior.Strict);
        var vm = new SnipWindowViewModel(
            Colors.Red,
            2.0,
            captureService: capture.Object,
            detectionService: detection);
        vm.ScreenOffset = default;
        vm.VisualScaling = 1;

        vm.RefreshWindowRects();
        vm.UpdateWindowHover(new Point(60, 60));

        Assert.Single(vm.WindowRects);
        Assert.Equal(topLevel.Bounds, new Rect(vm.WindowRects[0].X, vm.WindowRects[0].Y, vm.WindowRects[0].Width, vm.WindowRects[0].Height));
        Assert.Equal(child.Bounds, vm.HoverTargetRect);
        Assert.Equal(child.Bounds, vm.AnimatedHoverRect);
        Assert.True(vm.IsHoverPreviewVisible);

        vm.Dispose();
    }

    [Fact]
    public void EnteringSelectedState_ClearsTranslatedBlocks()
    {
        var vm = new SnipWindowViewModel();
        vm.TranslatedBlocks.Add(new TranslatedBlock
        {
            OriginalText = "before",
            TranslatedText = "after",
            Bounds = new Rect(0, 0, 10, 10)
        });

        vm.CurrentState = SnipState.Selected;

        Assert.Empty(vm.TranslatedBlocks);
    }

    [Fact]
    public async Task EnteringSelectedState_AppliesDefaultHideSnipToolbarSetting()
    {
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask; // let the async settings load settle before setting the flag
        mainVm.DefaultHideSnipToolbar = true;
        using var vm = new SnipWindowViewModel(Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, host: mainVm, settings: mainVm);

        Assert.True(vm.ShowToolbar);

        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.CurrentState = SnipState.Selecting;
        vm.CurrentState = SnipState.Selected;

        Assert.False(vm.ShowToolbar);
        Assert.False(vm.IsToolbarShownOnScreen);
        Assert.True(vm.ToolbarLeft < -10000);
    }

    [Fact]
    public async Task EnteringSelectedRecordingState_AppliesDefaultHideRecordToolbarSetting()
    {
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask; // let the async settings load settle before setting the flag
        mainVm.DefaultHideRecordToolbar = true;
        using var vm = new SnipWindowViewModel(Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, host: mainVm, settings: mainVm);

        vm.CurrentMode = SnipMode.Recording;
        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.CurrentState = SnipState.Selecting;
        vm.CurrentState = SnipState.Selected;

        Assert.False(vm.ShowToolbar);
        Assert.False(vm.IsToolbarShownOnScreen);
        Assert.True(vm.ToolbarLeft < -10000);
    }

    [Fact]
    public async Task ShowingDefaultHiddenToolbar_RestoresOnScreenInteraction()
    {
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask; // let the async settings load settle before setting the flag
        mainVm.DefaultHideSnipToolbar = true;
        using var vm = new SnipWindowViewModel(Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.ToolbarWidth = 300;
        vm.ToolbarHeight = 40;
        vm.CurrentState = SnipState.Selecting;
        vm.CurrentState = SnipState.Selected;

        vm.ShowToolbar = true;

        Assert.True(vm.IsToolbarShownOnScreen);
        Assert.True(vm.ToolbarLeft > -10000);
    }

    [Fact]
    public void TheOverlay_HoldsNoMainWindowViewModel()
    {
        // The overlay talks to the window that opened it through ISnipWindowHost, ISnipOverlaySettings and
        // SnipWindowServices. A field, property or constructor parameter of the main view model's type is how the
        // service locator it used to be (212 uses of 110 members) would come back.
        var type = typeof(SnipWindowViewModel);
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic;

        Assert.DoesNotContain(type.GetFields(all), f => f.FieldType == typeof(MainWindowViewModel));
        Assert.DoesNotContain(type.GetProperties(all), p => p.PropertyType == typeof(MainWindowViewModel));
        Assert.DoesNotContain(
            type.GetConstructors(all).SelectMany(c => c.GetParameters()),
            p => p.ParameterType == typeof(MainWindowViewModel));
    }

    [Fact]
    public void EnteringSelectedState_HidesTheToolbar_WhenTheSettingsSaySo_WithNoMainWindowBehindIt()
    {
        // The overlay reads its settings through ISnipOverlaySettings, so a stand-in is all a test needs.
        var settings = OverlaySettings();
        settings.SetupGet(s => s.DefaultHideSnipToolbar).Returns(true);
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, settings: settings.Object);

        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.CurrentState = SnipState.Selecting;
        vm.CurrentState = SnipState.Selected;

        Assert.False(vm.ShowToolbar);
    }

    [Fact]
    public void LanguagesChosenOnTheOverlay_AreWrittenToTheSettings()
    {
        var settings = OverlaySettings();
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, settings: settings.Object);

        vm.SourceLanguage = OCRLanguage.Japanese;
        vm.TargetLanguage = TranslationLanguage.English;

        settings.VerifySet(s => s.SourceLanguage = OCRLanguage.Japanese);
        settings.VerifySet(s => s.TargetLanguage = TranslationLanguage.English);
    }

    [Fact]
    public async Task AnOverlayThatWillScanOnOpening_StartsLoadingItsDetector()
    {
        var settings = OcrScanSettings();
        var scan = new Mock<IAIScanSessionService>();
        var prepared = new TaskCompletionSource();
        scan.Setup(s => s.PrepareScanAsync(It.IsAny<OCRLanguage>()))
            .Callback(() => prepared.SetResult())
            .Returns(Task.CompletedTask);
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, aiScanSessionService: scan.Object, settings: settings.Object);

        vm.PrepareOcrAutoScan();

        await prepared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scan.Verify(s => s.PrepareScanAsync(OCRLanguage.TraditionalChinese), Times.Once);
    }

    [Theory]
    [InlineData("translation")]
    [InlineData("AI off")]
    [InlineData("OCR scan off")]
    [InlineData("scan box hidden")]
    [InlineData("scrolling capture")]
    public void NoDetectorIsLoadedEarly_WhenTheOverlayWillNotScanOnOpening(string reason)
    {
        var settings = OcrScanSettings();
        switch (reason)
        {
            case "AI off": settings.SetupGet(s => s.EnableAI).Returns(false); break;
            case "OCR scan off": settings.SetupGet(s => s.EnableAIScan).Returns(false); break;
            case "scan box hidden": settings.SetupGet(s => s.ShowAIScanBox).Returns(false); break;
        }

        var scan = new Mock<IAIScanSessionService>();
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, aiScanSessionService: scan.Object, settings: settings.Object);
        if (reason == "translation")
        {
            vm.CurrentMode = SnipMode.Translation;
        }
        else if (reason == "scrolling capture")
        {
            vm.AutoActionMode = SnipAutoAction.ScrollingCapture; // as SnipWindowFactory sets it before the prepare
        }

        Assert.False(vm.WillScanOnEntry());
        vm.PrepareOcrAutoScan();
        scan.Verify(s => s.PrepareScanAsync(It.IsAny<OCRLanguage>()), Times.Never);
    }

    // A scrolling capture picks the area that scrolls, so its overlay reads no text: on 2026-11-08 each one opened
    // loaded the detector (~0.2 s) and read both screens (~0.4 s) for boxes nobody wanted.
    [Fact]
    public void AScrollingCaptureOverlay_NeverScansForText()
    {
        var (vm, scan) = OverlayScanningForText();
        using (vm)
        {
            vm.AutoActionMode = SnipAutoAction.ScrollingCapture;

            vm.RequestOcrAutoScanOnEntry("Open");
            vm.CurrentState = SnipState.Selecting;
            vm.HandleRightClick(); // back to the ready state, which scans in a snip
            vm.ShowAIScanBox = true;

            Assert.Equal(SnipState.Detecting, vm.CurrentState);
            Assert.Equal(0, ScanCount(scan));
        }
    }

    // In a snip a text line under the pointer wins the hover over the window around it. A scrolling capture wants the
    // window (a chat, say): with the line winning, a click there started the capture on that one line.
    [Fact]
    public void AScrollingCapture_PicksTheWindowUnderThePointer_NotATextLine()
    {
        var window = new WindowCandidate(new Rect(0, 0, 300, 200), new IntPtr(1), IntPtr.Zero, new IntPtr(1), 0, WindowCandidateKind.TopLevel);
        var line = new Rect(20, 20, 120, 16);
        using var vm = new SnipWindowViewModel(
            Colors.Red,
            2.0,
            new Mock<IScreenCaptureService>().Object,
            detectionService: new FakeWindowDetectionService([window]),
            aiScanSessionService: new Mock<IAIScanSessionService>().Object,
            settings: OcrScanSettings().Object);
        vm.ScreenOffset = default;
        vm.VisualScaling = 1;
        vm.RefreshWindowRects();
        vm.StoreOcrScanResult(new([line], [new OcrCandidate(line, OcrCandidateKind.Line, groupId: 0)]), still: null);

        vm.UpdateWindowHover(new Point(60, 28));
        Assert.Equal(line, vm.HoverTargetRect);
        Assert.True(vm.IsAiScanCandidateLayerVisible);

        // The scrolling capture's hotkey pressed with the snip overlay open.
        vm.AutoActionMode = SnipAutoAction.ScrollingCapture;
        Assert.Equal(default(Rect), vm.HoverTargetRect); // the line let go before the pointer moves again
        vm.UpdateWindowHover(new Point(61, 28));

        Assert.Equal(window.Bounds, vm.HoverTargetRect);
        Assert.False(vm.IsAiScanCandidateLayerVisible);

        // And back to a snip: the boxes found before show again and the line wins once more.
        vm.AutoActionMode = SnipAutoAction.None;
        vm.UpdateWindowHover(new Point(60, 28));

        Assert.Equal(line, vm.HoverTargetRect);
        Assert.True(vm.IsAiScanCandidateLayerVisible);
    }

    [Fact]
    public void EscAfterASelection_ScansForTextOnce()
    {
        // Returning to the ready state starts a scan, and Esc used to start a second one of the same picture right
        // behind it: the log showed two detections of each still, 61-69 ms apart.
        var (vm, scan) = OverlayScanningForText();
        using (vm)
        {
            SelectABox(vm);
            int before = ScanCount(scan);

            vm.DismissOrClose();

            Assert.Equal(SnipState.Detecting, vm.CurrentState);
            Assert.Equal(before + 1, ScanCount(scan));
        }
    }

    [Fact]
    public void EscOnAFrozenStill_ShowsTheBoxesAlreadyFoundOnIt_WithoutScanningAgain()
    {
        var (vm, scan) = OverlayScanningForText();
        using (vm)
        {
            vm.Surface.UseHeadlessBackdropForTest();
            vm.Surface.FreezeFromPreOverlayGrab(new SKBitmap(64, 48), grabScaling: 1.0);
            vm.StoreOcrScanResult(OneParagraph(), FrozenStill(vm));
            SelectABox(vm);
            int before = ScanCount(scan);

            vm.DismissOrClose();

            Assert.Equal(before, ScanCount(scan));
            var shown = Assert.Single(vm.AIScanRects);
            Assert.Equal((1d, 2d, 30d, 10d), (shown.X, shown.Y, shown.Width, shown.Height));
        }
    }

    // The overlay draws a scan's boxes from one list (CandidateBoxesLayer): a hundred of them arrive as one change, where
    // adding them one at a time to a collection had each bring a container and a Border of its own into the overlay.
    [Fact]
    public void AScansBoxes_ReachTheOverlayInOneChange()
    {
        var (vm, _) = OverlayScanningForText();
        using (vm)
        {
            vm.Surface.UseHeadlessBackdropForTest();
            vm.Surface.FreezeFromPreOverlayGrab(new SKBitmap(64, 48), grabScaling: 1.0);
            var paragraphs = Enumerable.Range(0, 100).Select(i => new Rect(i, 2 * i, 30, 10)).ToArray();
            int changes = 0;
            vm.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(vm.AIScanRects) ? 1 : 0;

            vm.StoreOcrScanResult(
                new(paragraphs, paragraphs.Select(r => new OcrCandidate(r, OcrCandidateKind.Paragraph, groupId: 0)).ToArray()),
                FrozenStill(vm));

            Assert.Equal(1, changes);
            Assert.Equal(paragraphs, vm.AIScanRects);
        }
    }

    [Fact]
    public void ANewStill_OrTheLiveScreen_IsScannedAfresh()
    {
        var (vm, scan) = OverlayScanningForText();
        using (vm)
        {
            vm.Surface.UseHeadlessBackdropForTest();
            vm.Surface.FreezeFromPreOverlayGrab(new SKBitmap(64, 48), grabScaling: 1.0);
            vm.StoreOcrScanResult(OneParagraph(), FrozenStill(vm));

            vm.Surface.FreezeFromPreOverlayGrab(new SKBitmap(64, 48), grabScaling: 1.0);
            SelectABox(vm);
            int before = ScanCount(scan);
            vm.DismissOrClose();
            Assert.Equal(before + 1, ScanCount(scan));

            vm.Surface.ReturnToLive();
            SelectABox(vm);
            before = ScanCount(scan);
            vm.DismissOrClose();
            Assert.Equal(before + 1, ScanCount(scan));
        }
    }

    // An overlay that scans for text whenever it returns to the ready state, as the app's do, on a scan service that
    // finds nothing and only counts the scans it is asked for.
    private static (SnipWindowViewModel Vm, Mock<IAIScanSessionService> Scan) OverlayScanningForText()
    {
        var scan = new Mock<IAIScanSessionService>();
        scan.Setup(s => s.RunScanAsync(It.IsAny<AIScanSessionRequest>(), It.IsAny<IProgress<AIScanStage>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AIScanSessionResult([], []));
        var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, aiScanSessionService: scan.Object, settings: OcrScanSettings().Object);
        vm.EnableAIScan = true;
        vm.AllScreenBounds.Add(new ScreenBoundsViewModel());
        return (vm, scan);
    }

    // Draws a box, which Esc then clears.
    private static void SelectABox(SnipWindowViewModel vm)
    {
        vm.CurrentState = SnipState.Selecting;
        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.CurrentState = SnipState.Selected;
    }

    private static int ScanCount(Mock<IAIScanSessionService> scan) =>
        scan.Invocations.Count(i => i.Method.Name == nameof(IAIScanSessionService.RunScanAsync));

    private static AIScanSessionResult OneParagraph() =>
        new([new Rect(1, 2, 30, 10)], [new OcrCandidate(new Rect(1, 2, 30, 10), OcrCandidateKind.Paragraph, groupId: 0)]);

    private static SKBitmap FrozenStill(SnipWindowViewModel vm)
    {
        using var lease = vm.Surface.LeaseFrozenStill();
        return lease!.Still;
    }

    // Settings under which an overlay scans for text as it opens.
    private static Mock<ISnipOverlaySettings> OcrScanSettings()
    {
        var settings = OverlaySettings();
        settings.SetupGet(s => s.EnableAI).Returns(true);
        settings.SetupGet(s => s.EnableAIScan).Returns(true);
        settings.SetupGet(s => s.ShowAIScanBox).Returns(true);
        return settings;
    }

    // A settings stand-in whose recording settings exist, as the main window's always do.
    private static Mock<ISnipOverlaySettings> OverlaySettings()
    {
        var settings = new Mock<ISnipOverlaySettings>();
        settings.SetupGet(s => s.RecordingSettings).Returns(new RecordingSettingsViewModel());
        return settings;
    }

    [Fact]
    public async Task OverlayHotkeys_AreTheOnesTheMainWindowsSettingsHold()
    {
        // The overlay reads its own hotkeys from the settings model that the main window's hotkey settings write,
        // so a key changed there is the key an open overlay shows and answers to, in each mode.
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object,
            host: mainVm, services: ServicesOf(mainVm), settings: mainVm);

        mainVm.Snip_Copy = "Ctrl+Shift+C";
        mainVm.Record_Copy = "Ctrl+Alt+C";
        mainVm.Translate_Close = "Q";

        Assert.Equal("Ctrl+Shift+C", vm.CopyHotkey);
        vm.CurrentMode = SnipMode.Recording;
        Assert.Equal("Ctrl+Alt+C", vm.CopyHotkey);
        vm.CurrentMode = SnipMode.Translation;
        Assert.Equal("Q", vm.CloseHotkey);
    }

    // The services the factory hands an overlay opened from this main window.
    private static SnipWindowServices ServicesOf(MainWindowViewModel mainVm) => new(
        mainVm.HotkeyService,
        mainVm.HotkeyRouterService,
        mainVm.AppSettingsService,
        mainVm.CaptureHistory,
        mainVm.AIResourceService,
        mainVm.OcrRuntimeService,
        mainVm.TranslationResultLayer,
        mainVm.SAM2RuntimeService,
        mainVm.BackgroundRemoval,
        mainVm.ResourceQueue,
        () => mainVm.FfmpegDownloader);

    [Fact]
    public void ResolveAutoActionMode_Normal_ReturnsNone()
    {
        // A plain screenshot has no auto-action (the old auto-pin-on-normal branch was removed when lock-selection
        // was consolidated into freeze-frame).
        var action = SnipWindowViewModel.ResolveAutoActionMode(CaptureMode.Normal);

        Assert.Equal(SnipAutoAction.None, action);
    }

    [Fact]
    public void SelectedSnapshotLock_OnlyLocksSelectedScreenshotState()
    {
        using var vm = new SnipWindowViewModel();

        vm.LockSelectedScreenshotSelection = true;
        vm.SelectionRect = new Rect(10, 10, 120, 80);
        vm.CurrentMode = SnipMode.Screenshot;
        vm.CurrentState = SnipState.Selected;

        Assert.True(vm.IsSelectionSnapshotLocked);

        vm.CurrentMode = SnipMode.Recording;

        Assert.False(vm.IsSelectionSnapshotLocked);
    }

    [Theory]
    [InlineData(CaptureMode.Copy, SnipAutoAction.Copy)]
    [InlineData(CaptureMode.Pin, SnipAutoAction.Pin)]
    [InlineData(CaptureMode.Record, SnipAutoAction.EnterRecordMode)]
    [InlineData(CaptureMode.Translate, SnipAutoAction.None)]
    [InlineData(CaptureMode.TextCopy, SnipAutoAction.TextCopy)]
    public void ResolveAutoActionMode_PreservesExplicitCaptureModes(CaptureMode mode, SnipAutoAction expectedAction)
    {
        var action = SnipWindowViewModel.ResolveAutoActionMode(mode);

        Assert.Equal(expectedAction, action);
    }

    [Fact]
    public void AudioMeter_ShouldRunOnlyInRecordingMode()
    {
        var vm = new SnipWindowViewModel();
        Assert.False(vm.IsAudioMeterRunningForTesting);

        vm.CurrentMode = SnipMode.Recording;
        Assert.True(vm.IsAudioMeterRunningForTesting);

        vm.CurrentMode = SnipMode.Translation;
        Assert.False(vm.IsAudioMeterRunningForTesting);

        vm.CurrentMode = SnipMode.Screenshot;
        Assert.False(vm.IsAudioMeterRunningForTesting);

        // Closing the overlay mid-recording stops it too.
        vm.CurrentMode = SnipMode.Recording;
        vm.Dispose();
        Assert.False(vm.IsAudioMeterRunningForTesting);
    }

    [Fact]
    public void AnAudioLevelThatDidNotChange_RaisesNothing()
    {
        // The meter's 120 ms beat raised all four of each level's properties every time, 47 changes a second in silence.
        using var vm = new SnipWindowViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.OutputAudioLevel = 0;
        vm.InputAudioLevel = 0;
        Assert.Empty(raised);

        vm.OutputAudioLevel = 0.5;
        Assert.Equal(
            [nameof(vm.OutputAudioLevel), nameof(vm.OutputAudioDbText), nameof(vm.IsOutputAudioActive), nameof(vm.OutputAudioStateText)],
            raised);
        raised.Clear();
        vm.OutputAudioLevel = 0.5;
        Assert.Empty(raised);
    }

    [Theory]
    [InlineData(RecordingState.Idle, SnipState.Selected, false, (int)RecordingPinAction.StartRecording)]
    [InlineData(RecordingState.Idle, SnipState.Selected, true, (int)RecordingPinAction.StartRecording)]
    [InlineData(RecordingState.Recording, SnipState.Selected, false, (int)RecordingPinAction.PinRecording)]
    [InlineData(RecordingState.Paused, SnipState.Selected, false, (int)RecordingPinAction.PinRecording)]
    [InlineData(RecordingState.Idle, SnipState.Detecting, true, (int)RecordingPinAction.PinRecording)]
    [InlineData(RecordingState.Idle, SnipState.Detecting, false, (int)RecordingPinAction.None)]
    public void ResolveRecordingPinAction_PrioritizesNewSelectedRecording(
        RecordingState recordingState,
        SnipState currentState,
        bool hasCurrentRecording,
        int expected)
    {
        Assert.Equal(
            (RecordingPinAction)expected,
            SnipWindowViewModel.ResolveRecordingPinAction(
                recordingState,
                currentState,
                hasCurrentRecording));
    }

    [Fact]
    public void SelectionChanges_RefreshInteractionRegionWithoutScreenMask()
    {
        var vm = new SnipWindowViewModel();
        try
        {
            int initialRevision = vm.InteractionRegionRevision;

            vm.SelectionRect = new Rect(20, 30, 200, 100);

            Assert.True(vm.InteractionRegionRevision > initialRevision);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task EnterTranslationOcrSearch_WhenAlreadyActive_DoesNotClearVisibleCandidates()
    {
        var vm = new SnipWindowViewModel();
        try
        {
            vm.CurrentMode = SnipMode.Translation;
            await vm.EnterTranslationOcrSearchAsync();
            vm.ShowTranslationOcrSearchRectsForTest([new Rect(10, 20, 100, 30)]);

            await vm.EnterTranslationOcrSearchAsync();

            Assert.Single(vm.TranslationOcrSearchRects);
            Assert.True(vm.IsTranslationOcrSearchActive);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ToggleFreezeFrameLive_WhenLive_GrabsWholeDesktopWithViewportGeometry()
    {
        // The toolbar's live freeze button grabs the WHOLE desktop (viewport rect at ScreenOffset/VisualScaling),
        // exactly like the OCR full-screen grab and the factory's pre-overlay freeze — so the frozen still lines up
        // with the selection math (which crops SelectionRect × scaling out of it).
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenAsync(It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(4, 4));
        var vm = new SnipWindowViewModel(Colors.Red, 2.0, capture.Object);
        try
        {
            vm.ViewportSize = new Size(800, 600);
            vm.ScreenOffset = new PixelPoint(0, 0);
            vm.VisualScaling = 1.0;

            await vm.ToggleFreezeFrameLiveAsync();

            capture.Verify(
                c => c.CaptureScreenAsync(new Rect(0, 0, 800, 600), new PixelPoint(0, 0), 1.0, false),
                Times.Once);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ToggleFreezeFrameLive_InRecordingMode_IsNoOp()
    {
        // Recording (like translation / scrolling) is inherently live — the button is hidden there and the command
        // must not grab or freeze if it is ever invoked (e.g. by a stray hotkey) in those modes.
        var capture = new Mock<IScreenCaptureService>();
        var vm = new SnipWindowViewModel(Colors.Red, 2.0, capture.Object);
        try
        {
            vm.CurrentMode = SnipMode.Recording;
            vm.ViewportSize = new Size(800, 600);

            await vm.ToggleFreezeFrameLiveAsync();

            Assert.False(vm.Surface.IsFrozen);
            capture.Verify(
                c => c.CaptureScreenAsync(It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(), It.IsAny<bool>()),
                Times.Never);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task CaptureCommit_WhenFrozen_ReadsTheStillAndNeitherHidesNorGrabsLive()
    {
        // Every capture action commits through the surface; none may reach for the visibility coordinator or a
        // live grab itself. A path that did (Upload, since removed) dropped the frozen overlay in freeze-frame
        // mode and captured whatever was on screen right then — the tray flyout or dropdown the still had been
        // taken for was long gone. Copy stands in for the shared ritual here.
        var capture = new Mock<IScreenCaptureService>();
        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false; // keep the commit clipboard-only; history would write a file

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.Surface.UseHeadlessBackdropForTest();
        vm.Surface.FreezeFromPreOverlayGrab(new SkiaSharp.SKBitmap(800, 600), 1.0);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        await vm.RunCopyCaptureForTestAsync();

        Assert.True(vm.Surface.IsFrozen);
        coordinator.Verify(
            c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()),
            Times.Never);
        capture.Verify(
            c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact]
    public async Task PinCapture_ClosesTheOverlayOnlyAfterThePinHasHadItsRenderTurn()
    {
        // Opening the pin and closing the overlay were one UI job, so the pin was not drawn, nor a key handled,
        // until the overlay's teardown had run as well. The close now waits for the view's render turn.
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, host: mainVm, settings: mainVm);
        vm.Surface.UseHeadlessBackdropForTest();
        vm.Surface.FreezeFromPreOverlayGrab(new SkiaSharp.SKBitmap(800, 600), 1.0);
        vm.SelectionRect = new Rect(10, 10, 40, 30);
        vm.UsePinBitmapFactoryForTest(_ => null!);

        var steps = new List<string>();
        var renderTurn = new TaskCompletionSource();
        vm.OpenPinWindowAction = (_, _, _, _, _, _, _, _, _) => steps.Add("pin");
        vm.WaitForRenderAction = () =>
        {
            steps.Add("render turn");
            return renderTurn.Task;
        };
        vm.CloseAction = () => steps.Add("close");

        Task pin = vm.RunPinCaptureForTestAsync();
        Assert.Equal(new[] { "pin", "render turn" }, steps);

        renderTurn.SetResult();
        await pin;
        Assert.Equal(new[] { "pin", "render turn", "close" }, steps);
    }

    [Fact]
    public async Task SaveCapture_ClosesTheFrozenOverlayBeforeItsFileIsWritten()
    {
        // The overlay stayed up through the Save's encode, a PNG at full compression (0.35 s for a 1920x1080 screen).
        // It now closes once the file has a name, and the write works on a picture of its own, which the overlay's
        // close does not dispose.
        var steps = new List<string>();
        var writeMayFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool pictureAliveWhenWritten = false;
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.SaveToFileAsync(It.IsAny<SKBitmap>(), "capture.png"))
            .Returns(async (SKBitmap picture, string _) =>
            {
                steps.Add("write");
                await writeMayFinish.Task;
                pictureAliveWhenWritten = picture.Handle != IntPtr.Zero && picture.Width > 0;
            });

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.AutoSave = false;
        mainVm.RevealAfterSave = false; // a test must not open a folder on screen

        using var vm = new SnipWindowViewModel(Colors.Red, 2.0, capture.Object, host: mainVm, settings: mainVm);
        vm.Surface.UseHeadlessBackdropForTest();
        vm.Surface.FreezeFromPreOverlayGrab(new SKBitmap(800, 600), 1.0);
        vm.SelectionRect = new Rect(10, 10, 40, 30);
        vm.PickSaveFileAction = () => Task.FromResult<string?>("capture.png");
        vm.CloseAction = () => steps.Add("close");

        Task save = vm.RunSaveCaptureForTestAsync();
        await WaitUntilAsync(() => steps.Contains("close"), TimeSpan.FromSeconds(20));

        Assert.Equal(new[] { "write", "close" }, steps);
        Assert.False(save.IsCompleted);

        writeMayFinish.SetResult();
        await save;

        Assert.True(pictureAliveWhenWritten);
        Assert.Equal(LocalizationService.Instance["StatusSaved"], mainVm.StatusText);
    }

    [Theory]
    [InlineData(true, "StatusCopied")]
    [InlineData(false, "StatusCopyFailed")]
    public async Task CopyCapture_ReportsWhetherTheClipboardWriteActuallyLanded(bool writeLanded, string expectedStatusKey)
    {
        // A clipboard write that loses the race for the clipboard (a clipboard manager / Win+V history / RDP
        // clipboard sync holding it open longer than the retry budget) leaves the PREVIOUS content in place. The
        // copy used to report "copied" regardless, so the next paste silently produced the previous capture with
        // nothing on screen saying otherwise. The status must follow the write's actual outcome.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(40, 30));
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .ReturnsAsync(writeLanded);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false; // keep the commit clipboard-only; history would write a file

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        await vm.RunCopyCaptureForTestAsync();

        Assert.Equal(LocalizationService.Instance[expectedStatusKey], mainVm.StatusText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyCapture_TellsItsHostWhetherTheWriteLanded_WithNoMainWindowBehindIt(bool writeLanded)
    {
        // The overlay reports through ISnipWindowHost, so a host stand-in is all a test needs to see what it says.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(40, 30));
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .ReturnsAsync(writeLanded);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var host = new Mock<ISnipWindowHost>();
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: host.Object);
        vm.UseClipboardPreviewFactoryForTest(_ => null);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        await vm.RunCopyCaptureForTestAsync();

        host.Verify(h => h.SetCopyStatus(writeLanded, null), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyCapture_AsksForAPreviewOfWhatLanded_OnlyWhenTheWriteSucceeded(bool writeLanded)
    {
        // "Copied!" never says WHICH image is on the clipboard, so the confirmation carries a thumbnail of what
        // was written. On a FAILED write the clipboard still holds its previous content — a thumbnail of the
        // image that did not land would assert exactly the wrong thing, so none is requested.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(400, 300));
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .ReturnsAsync(writeLanded);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false;

        int previewToasts = 0, plainToasts = 0;
        mainVm.ShowPreviewToastAction = (_, _, _) => previewToasts++;
        mainVm.ShowToastAction = (_, _) => plainToasts++;

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 400, 300);

        // The real thumbnail needs a render platform this test class does not stand up, so record the request
        // and hand back nothing — which doubles as the "thumbnail unavailable" case asserted below.
        var previewedSizes = new List<(int Width, int Height)>();
        vm.UseClipboardPreviewFactoryForTest(source =>
        {
            previewedSizes.Add((source.Width, source.Height));
            return null;
        });

        await vm.RunCopyCaptureForTestAsync();

        if (writeLanded)
        {
            // Asked exactly once, and for the image that was actually written — not a stale one.
            Assert.Equal([(400, 300)], previewedSizes);
        }
        else
        {
            Assert.Empty(previewedSizes);
        }

        // Either way the user is still told: a thumbnail that cannot be built must cost the preview, never the
        // confirmation itself.
        Assert.Equal(0, previewToasts);
        Assert.Equal(1, plainToasts);
        Assert.Equal(
            LocalizationService.Instance[writeLanded ? "StatusCopied" : "StatusCopyFailed"],
            mainVm.StatusText);
    }

    [Fact]
    public async Task CopyCapture_WhenTheClipboardWriteIsSlow_KeepsAStandInSpinnerUpUntilItLands()
    {
        // A live commit hides the overlay to grab clean pixels, taking the in-overlay spinner with it — so a
        // clipboard write that stalls behind another app holding the clipboard ran with a completely clear
        // screen. The clipboard still holds its PREVIOUS content for that whole window, so "looks finished"
        // meant "paste the previous capture". A stand-in spinner must be up while the write is in flight, and
        // gone once it lands.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(40, 30));

        var writeLanded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .Returns(writeLanded.Task);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false; // keep the commit clipboard-only; history would write a file

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        vm.UseStandaloneSpinnerDelayForTest(TimeSpan.Zero); // assert on the branch, not on a wall-clock timer

        int shown = 0, hidden = 0;
        vm.ShowProcessingWindowAction = () => shown++;
        vm.HideProcessingWindowAction = () => hidden++;

        var copy = vm.RunCopyCaptureForTestAsync();

        // The write is still in flight: the stand-in must come up and stay up.
        await WaitUntilAsync(() => Volatile.Read(ref shown) > 0, TimeSpan.FromSeconds(20));
        Assert.Equal(0, hidden);

        writeLanded.SetResult(true);
        await copy;

        Assert.Equal(1, shown);
        Assert.Equal(1, hidden);
        Assert.Equal(LocalizationService.Instance["StatusCopied"], mainVm.StatusText);
    }

    [Fact]
    public async Task CopyCapture_WhenTheClipboardWriteIsFast_NeverFlashesTheStandInSpinner()
    {
        // The stand-in exists for stalled writes; an ordinary instant copy must not pop a window on screen.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(40, 30));
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .ReturnsAsync(true);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false;

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        // A delay that cannot elapse within the test: if the stand-in still appeared, the anti-flash gate is gone.
        vm.UseStandaloneSpinnerDelayForTest(TimeSpan.FromMinutes(5));

        int shown = 0;
        vm.ShowProcessingWindowAction = () => shown++;

        await vm.RunCopyCaptureForTestAsync();

        Assert.Equal(0, shown);
    }

    [Fact]
    public async Task CopyCapture_WhenFrozen_UsesTheOverlaySpinnerRatherThanAStandIn()
    {
        // A frozen commit crops the still in place and leaves the overlay — and the spinner it hosts — on screen.
        // The stand-in exists only to replace a spinner the live path hid; raising it here would put a second
        // spinner on top of the first.
        var capture = new Mock<IScreenCaptureService>();
        var writeLanded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .Returns(writeLanded.Task);

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false;

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.Surface.UseHeadlessBackdropForTest();
        vm.Surface.FreezeFromPreOverlayGrab(new SkiaSharp.SKBitmap(800, 600), 1.0);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        // Zero delay, so a stand-in would appear immediately if the frozen branch did not gate it.
        vm.UseStandaloneSpinnerDelayForTest(TimeSpan.Zero);

        int shown = 0;
        vm.ShowProcessingWindowAction = () => shown++;

        var copy = vm.RunCopyCaptureForTestAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200)); // give a stand-in every chance to appear
        writeLanded.SetResult(true);
        await copy;

        Assert.Equal(0, shown);
        Assert.False(vm.ShowProcessingOverlay); // the overlay spinner is torn down at the end, as before
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyCapture_KeepsTheClipboardsOwnPng_InTheHistory(bool historyOn)
    {
        // The clipboard and the history each encoded the capture at full compression, and the overlay stayed up for
        // both. One PNG of the captured picture now goes to the clipboard and, with history on, to the history.
        var (snip, capture) = await CreateLiveCopyAsync(historyOn);
        using var vm = snip;
        byte[]? copied = null;
        capture
            .Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()))
            .Callback<byte[]>(png => copied = png)
            .ReturnsAsync(true);
        var kept = new List<byte[]>();
        vm.UseCopyHistoryForTest(png =>
        {
            kept.Add(png);
            return Task.CompletedTask;
        });

        await vm.RunCopyCaptureForTestAsync();

        Assert.NotNull(copied);
        using (var decoded = SKBitmap.Decode(copied))
        {
            Assert.Equal((40, 30), (decoded.Width, decoded.Height));
            Assert.Equal(SKColors.CornflowerBlue, decoded.GetPixel(20, 15));
        }

        if (historyOn)
        {
            Assert.Same(copied, Assert.Single(kept));
        }
        else
        {
            Assert.Empty(kept);
        }
    }

    [Fact]
    public async Task CopyCapture_ClosesOnceTheClipboardHasIt_WithoutWaitingForTheHistory()
    {
        // Nothing on screen depends on the history's copy, so a frozen overlay no longer stays up while it is
        // written, nor a live one's stand-in spinner.
        var (snip, capture) = await CreateLiveCopyAsync(historyOn: true);
        using var vm = snip;
        capture.Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>())).ReturnsAsync(true);
        var historyWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UseCopyHistoryForTest(_ => historyWritten.Task);
        int closed = 0;
        vm.CloseAction = () => closed++;

        await vm.RunCopyCaptureForTestAsync();

        Assert.Equal(1, closed);
        Assert.False(historyWritten.Task.IsCompleted);
        historyWritten.SetResult();
    }

    [Fact]
    public async Task KeepCopyInHistory_WritesThePngItWasGiven_AsAPlainCopy()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "GimmeCapture.Tests", nameof(SnipWindowViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var history = new CaptureHistoryService(new AppSettingsService(dir), rootDirectoryOverride: dir);
            using var picture = new SKBitmap(40, 30);
            picture.Erase(SKColors.CornflowerBlue);
            using var encoded = picture.Encode(SKEncodedImageFormat.Png, 100);
            byte[] png = encoded.ToArray();

            await SnipWindowViewModel.KeepCopyInHistoryAsync(history, png);

            var item = Assert.Single(await history.GetItemsAsync());
            Assert.Equal(CaptureHistorySource.PlainCopy, item.Source);
            Assert.Equal(png, File.ReadAllBytes(item.FilePath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>A live overlay whose commit grabs a 40x30 CornflowerBlue picture, the main view model as its host.</summary>
    private static async Task<(SnipWindowViewModel Vm, Mock<IScreenCaptureService> Capture)>
        CreateLiveCopyAsync(bool historyOn)
    {
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(() =>
            {
                var grabbed = new SKBitmap(40, 30);
                grabbed.Erase(SKColors.CornflowerBlue);
                return grabbed;
            });

        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = historyOn;

        var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.UseClipboardPreviewFactoryForTest(_ => null);
        vm.SelectionRect = new Rect(10, 10, 40, 30);
        return (vm, capture);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met before the timeout elapsed.");
            }

            await Task.Delay(25);
        }
    }

    [Fact]
    public void SwitchingMode_DropsTheFrozenStill()
    {
        // Freeze is screenshot-only, but the gate used to be enforced only at the freeze entrances — so a
        // frozen overlay switched to Recording kept painting a stale still and stayed opaque with no
        // pass-through hole.
        var capture = new Mock<IScreenCaptureService>();
        using var vm = new SnipWindowViewModel(Colors.Red, 2.0, capture.Object);
        vm.Surface.UseHeadlessBackdropForTest();
        vm.Surface.FreezeFromPreOverlayGrab(new SkiaSharp.SKBitmap(800, 600), 1.0);
        Assert.True(vm.Surface.IsFrozen);

        vm.CurrentMode = SnipMode.Recording;

        Assert.False(vm.Surface.IsFrozen);
        Assert.False(vm.Surface.WantsOpaqueFullHitTest);
    }

    [Fact]
    public async Task CaptureCommit_WhenLive_HidesTheOverlayAndGrabsLive()
    {
        // The live path: hide the overlay, wait for it to be off-screen, then grab.
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()))
            .ReturnsAsync(new SkiaSharp.SKBitmap(40, 30));
        var coordinator = new Mock<ICaptureVisibilityCoordinator>();
        coordinator
            .Setup(c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var mainVm = new MainWindowViewModel();
        await mainVm.InitialSettingsLoadTask;
        mainVm.EnableHistory = false; // keep the commit clipboard-only; history would write a file

        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, captureVisibilityCoordinator: coordinator.Object, host: mainVm, settings: mainVm);
        vm.SelectionRect = new Rect(10, 10, 40, 30);

        await vm.RunCopyCaptureForTestAsync();

        Assert.False(vm.Surface.IsFrozen);
        coordinator.Verify(
            c => c.HideAndWaitForCaptureAsync(It.IsAny<Action>(), It.IsAny<CancellationToken>()),
            Times.Once);
        capture.Verify(
            c => c.CaptureScreenWithAnnotationsAsync(
                It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(),
                It.IsAny<IEnumerable<Annotation>>(), It.IsAny<IEnumerable<UserSelectionRect>>(),
                It.IsAny<IEnumerable<TranslatedBlock>>(), It.IsAny<bool>()),
            Times.Once);
    }

    private sealed class FakeWindowDetectionService : IWindowDetectionService
    {
        private readonly IReadOnlyList<WindowCandidate> _candidates;

        public FakeWindowDetectionService(IReadOnlyList<WindowCandidate> candidates)
        {
            _candidates = candidates;
        }

        public IReadOnlyList<WindowCandidate> GetVisibleWindowCandidates(IntPtr? excludeHWnd = null) => _candidates;

        public WindowCandidate? GetCandidateAtPoint(Point point, IReadOnlyList<WindowCandidate> candidates, WindowCandidate? previousCandidate = null)
            => WindowCandidateHitTester.GetCandidateAtPoint(point, candidates, previousCandidate);

        public IReadOnlyList<RecordableWindow> GetRecordableWindows(IntPtr? excludeHWnd = null) => [];
    }

    [Fact]
    public void Dispose_StopsTheTranslateAutoDetectLoop()
    {
        // Closing a translate overlay is not a mode switch, and a mode switch used to be the only thing that stopped
        // this loop: it kept capturing, running OCR and translating every 1.5 s after the overlay was gone.
        var vm = new SnipWindowViewModel();
        vm.StartAutoDetectLoop();
        Assert.True(vm.IsAutoDetectLoopRunning);

        vm.Dispose();

        Assert.False(vm.IsAutoDetectLoopRunning);
    }
}
