using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.ViewModels.Main;
using GimmeCapture.Views.Main;

namespace GimmeCapture.Tests;

/// <summary>
/// The overlay's keyboard routing (<c>SnipWindow.HandleGlobalKeyboardEvent</c>) while another app has the keyboard, as
/// during a recording: F1 and F3 switched the overlay's mode under a running recording, and the recorded app never saw
/// them. The commands' own check is <c>SnipWindowViewModelRecordingKeysTests</c>. Opt-in (OVERLAY_KEYS_PROBE=1): it sets
/// up a headless Avalonia application, which a process can do only once.
/// </summary>
public sealed class OverlayRecordingKeysTests
{
    private static readonly Rect Region = new(40, 30, 640, 360);

    [OptInFact("OVERLAY_KEYS_PROBE=1")]
    public void TheModeKeys_WhileRecording_GoToTheRecordedApp()
    {
        AppBuilder.Configure<GimmeCapture.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        var settings = new Mock<ISnipOverlaySettings>();
        settings.SetupGet(s => s.RecordingSettings).Returns(new RecordingSettingsViewModel());
        var service = new RecordingService(new FFmpegDownloaderService());
        using var vm = new SnipWindowViewModel(
            Colors.Red, 2.0, new Mock<IScreenCaptureService>().Object, recService: service, settings: settings.Object);
        var window = new SnipWindow { DataContext = vm };
        bool closed = false;
        vm.CloseAction = () => closed = true;
        vm.CurrentMode = SnipMode.Recording;
        vm.CurrentState = SnipState.Selected;
        vm.SelectionRect = Region;
        SetState(service, RecordingState.Recording);

        foreach (var (key, code) in new[] { ("F3", 0x72), ("F1", 0x70) })
        {
            bool kept = Press(window, key, code);

            Assert.True(vm.CurrentMode == SnipMode.Recording, $"{key} switched the overlay to {vm.CurrentMode}.");
            Assert.Equal(SnipState.Selected, vm.CurrentState);
            Assert.Equal(Region, vm.SelectionRect);
            Assert.False(kept, $"{key} never reached the recorded app.");
        }

        // Esc is kept and does nothing during a recording, as before.
        Assert.True(Press(window, "Escape", 0x1B));
        Assert.False(closed);
        Assert.Equal(SnipMode.Recording, vm.CurrentMode);

        // Without a recording the key still switches.
        SetState(service, RecordingState.Idle);
        Assert.True(Press(window, "F3", 0x72));
        Assert.Equal(SnipMode.Translation, vm.CurrentMode);
    }

    private static bool Press(SnipWindow window, string key, int code)
    {
        var kept = (bool)typeof(SnipWindow)
            .GetMethod("HandleGlobalKeyboardEvent", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [key, code, true])!;
        Dispatcher.UIThread.RunJobs();
        return kept;
    }

    private static void SetState(RecordingService service, RecordingState state)
    {
        typeof(RecordingService).GetProperty(nameof(RecordingService.State))!.SetValue(service, state);
        Dispatcher.UIThread.RunJobs();
    }
}
