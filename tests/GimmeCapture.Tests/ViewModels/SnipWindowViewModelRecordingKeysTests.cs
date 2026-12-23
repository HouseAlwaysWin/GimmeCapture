using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.ViewModels.Main;
using ReactiveUI.Reactive;
using SkiaSharp;

namespace GimmeCapture.Tests.ViewModels;

/// <summary>
/// The overlay's mode keys during a recording. F3 pressed then put the overlay into translation mode, over the whole
/// screen and with the recording running on: nothing there stops a recording, Esc does nothing during one, and the
/// buttons that lead back are off, so the app looked hung. The keys run their commands with <c>Execute()</c>, which does
/// not ask the command's <c>canExecute</c>.
/// </summary>
public sealed class SnipWindowViewModelRecordingKeysTests
{
    private static readonly Rect Region = new(40, 30, 640, 360);

    public static TheoryData<string> ModeSwitches => new()
    {
        nameof(SnipWindowViewModel.SwitchToTranslateCommand),
        nameof(SnipWindowViewModel.SwitchToSnipCommand),
        nameof(SnipWindowViewModel.SetTranslationModeCommand),
        nameof(SnipWindowViewModel.HandleScreenshotModeHotkeyCommand),
        nameof(SnipWindowViewModel.ToggleModeCommand),
    };

    [Theory]
    [MemberData(nameof(ModeSwitches))]
    public void AModeKey_WhileRecording_LeavesTheRecordingItsOverlay(string command)
    {
        using var vm = RecordOverlay(RecordingState.Recording);

        Run(vm, command);

        AssertStillTheRecordingsOverlay(vm);
    }

    [Theory]
    [MemberData(nameof(ModeSwitches))]
    public void AModeKey_WhilePaused_LeavesTheRecordingItsOverlay(string command)
    {
        using var vm = RecordOverlay(RecordingState.Paused);

        Run(vm, command);

        AssertStillTheRecordingsOverlay(vm);
    }

    // From the press that starts a recording until it runs: the countdown, then the 0.25 s or so its start takes.
    [Theory]
    [MemberData(nameof(ModeSwitches))]
    public void AModeKey_WhileARecordingStarts_LeavesItItsOverlay(string command)
    {
        using var vm = RecordOverlay(RecordingState.Idle);
        SetField(vm, "_recordStartInFlight", true);

        Run(vm, command);

        AssertStillTheRecordingsOverlay(vm);
    }

    [Theory]
    [InlineData(nameof(SnipWindowViewModel.SwitchToTranslateCommand), SnipMode.Translation)]
    [InlineData(nameof(SnipWindowViewModel.SwitchToSnipCommand), SnipMode.Screenshot)]
    [InlineData(nameof(SnipWindowViewModel.SetTranslationModeCommand), SnipMode.Translation)]
    [InlineData(nameof(SnipWindowViewModel.HandleScreenshotModeHotkeyCommand), SnipMode.Screenshot)]
    [InlineData(nameof(SnipWindowViewModel.ToggleModeCommand), SnipMode.Screenshot)]
    public void AModeKey_BeforeARecording_StillSwitches(string command, SnipMode expected)
    {
        using var vm = RecordOverlay(RecordingState.Idle);

        Run(vm, command);

        Assert.Equal(expected, vm.CurrentMode);
    }

    // Copying text closes the overlay once it is done, and closing the overlay ends the recording.
    [Fact]
    public async Task TheTextCopyKey_WhileRecording_DoesNotEndTheRecording()
    {
        var ocr = new Mock<IQuickOcrService>();
        ocr.Setup(o => o.RecognizeAsync(
                It.IsAny<SKBitmap>(), It.IsAny<OCRLanguage>(), It.IsAny<OcrTextLayout>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuickOcrResult(QuickOcrStatus.Success, "text"));
        using var vm = RecordOverlay(RecordingState.Recording, ocr.Object);
        bool closed = false;
        vm.CloseAction = () => closed = true;

        await vm.RunQuickOcrTextCopyForTestAsync();

        Assert.False(closed, "The overlay closed under the recording.");
        AssertStillTheRecordingsOverlay(vm);
    }

    private static void AssertStillTheRecordingsOverlay(SnipWindowViewModel vm)
    {
        Assert.Equal(SnipMode.Recording, vm.CurrentMode);
        Assert.Equal(SnipState.Selected, vm.CurrentState);
        Assert.Equal(Region, vm.SelectionRect);
    }

    // As the keyboard hook and the global hotkeys run them.
    private static void Run(SnipWindowViewModel vm, string command) =>
        ((ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit>)typeof(SnipWindowViewModel)
            .GetProperty(command)!.GetValue(vm)!).Execute().Subscribe();

    // An overlay in Record mode over Region, whose recording is in `state`.
    private static SnipWindowViewModel RecordOverlay(RecordingState state, IQuickOcrService? ocr = null)
    {
        var capture = new Mock<IScreenCaptureService>();
        capture
            .Setup(c => c.CaptureScreenAsync(It.IsAny<Rect>(), It.IsAny<PixelPoint>(), It.IsAny<double>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new SKBitmap(1, 1));
        var settings = new Mock<ISnipOverlaySettings>();
        settings.SetupGet(s => s.RecordingSettings).Returns(new RecordingSettingsViewModel());

        var service = new RecordingService(new FFmpegDownloaderService());
        var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, capture.Object, recService: service, settings: settings.Object, quickOcrService: ocr)
        {
            CurrentMode = SnipMode.Recording,
            SelectionRect = Region,
        };
        vm.CurrentState = SnipState.Selected;
        vm.SelectionRect = Region;
        typeof(RecordingService).GetProperty(nameof(RecordingService.State))!.SetValue(service, state);
        Assert.Equal(state, vm.RecState);
        return vm;
    }

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
}
