using System.Diagnostics;
using System.Reactive.Concurrency;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.Services.Core.AI;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Services.Platforms.Desktop;
using GimmeCapture.ViewModels.Floating;
using GimmeCapture.ViewModels.Main;
using GimmeCapture.Views.Floating;
using GimmeCapture.Views.Main;
using ReactiveUI.Reactive;
using SkiaSharp;

namespace GimmeCapture.Tests;

/// <summary>
/// Draws the Microsoft Store screenshots (docs/store/ms-store-listing.md, section 6): the app's own windows, in English,
/// over a made-up desktop, so nothing of anyone's screen is in them. 1920x1080, as a screen at 150%. Opt-in
/// (STORE_SCREENSHOTS_DIR names the folder scripts/draw-store-scene.py filled, and gets the pictures): it sets up a headless Avalonia application, which a process can do only once.
/// </summary>
public sealed class StoreScreenshotTests
{
    private const string FolderVariable = "STORE_SCREENSHOTS_DIR";
    private const int PixelWidth = 1920;
    private const int PixelHeight = 1080;
    private const double Scale = 1.5;

    private readonly string _folder = Environment.GetEnvironmentVariable(FolderVariable) ?? string.Empty;

    [OptInFact(FolderVariable)]
    public void DrawThem()
    {
        AppBuilder.Configure<GimmeCapture.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        IScheduler testScheduler = RxSchedulers.MainThreadScheduler;
        RxSchedulers.MainThreadScheduler = AvaloniaMainThreadScheduler.Instance;
        try
        {
            var main = new MainWindowViewModel();
            PumpUntil(() => main.InitialSettingsLoadTask.IsCompleted, "the settings");
            main.SelectedLanguageOption = main.AvailableLanguages.First(l => l.Value == Language.English);
            Pump(500);

            DrawSnip(main);
            DrawPins(main);
            DrawEditor();
            DrawSettings(main);
        }
        finally
        {
            RxSchedulers.MainThreadScheduler = testScheduler;
        }
    }

    private void DrawSnip(MainWindowViewModel main)
    {
        var vm = new SnipWindowViewModel(
            main.BorderColor, main.BorderThickness, Mock.Of<IScreenCaptureService>(), host: main, settings: main);
        var window = new SnipWindow { DataContext = vm, Width = PixelWidth / Scale, Height = PixelHeight / Scale };
        window.Show();
        window.SetRenderScaling(Scale);
        Pump(500);
        vm.ActiveScreenBounds = new Rect(0, 0, PixelWidth / Scale, PixelHeight / Scale);
        vm.InitializeTranslationToolbarPosition();
        // The page's lower half: its chart and its list.
        vm.SelectionRect = new Rect(148, 394, 730, 200);
        vm.CurrentState = SnipState.Selected;
        vm.Annotations.Add(Mark(AnnotationType.Rectangle, new Point(262, 80), new Point(294, 175)));
        vm.Annotations.Add(Mark(AnnotationType.Arrow, new Point(350, 40), new Point(298, 82)));
        vm.Annotations.Add(Mark(AnnotationType.Highlighter, new Point(441, 67), new Point(632, 67)));
        Pump(1500);
        Save("01-snip.png", "desktop.png", (window, new Point(0, 0)));
        window.Close();
        Pump(200);
    }

    private static Annotation Mark(AnnotationType type, Point from, Point to) => new()
    {
        Type = type,
        StartPoint = from,
        EndPoint = to,
        Color = type == AnnotationType.Highlighter ? Colors.Yellow : Colors.Red,
        Thickness = type == AnnotationType.Highlighter ? 14 : 3,
    };

    private void DrawPins(MainWindowViewModel main)
    {
        string settingsFolder = Path.Combine(Path.GetTempPath(), "GimmeCapture.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsFolder);
        try
        {
            var settings = new AppSettingsService(settingsFolder);
            var paths = new AIPathService(settings);
            using var picture = new Bitmap(Path.Combine(_folder, "pin.png"));
            var imageVm = new FloatingImageViewModel(
                picture, picture.PixelSize.Width / Scale, picture.PixelSize.Height / Scale, main.BorderColor, 2.0, false, false,
                Mock.Of<IClipboardService>(), new AIResourceService(settings, paths, new AIModelDownloader()),
                new SAM2RuntimeService(paths), settings, Mock.Of<IBackgroundRemovalService>(), new ResourceQueueService());
            var image = new FloatingImageWindow { DataContext = imageVm };
            image.Show();
            image.SetRenderScaling(Scale);

            var videoVm = new FloatingVideoViewModel(
                Path.Combine(_folder, "balloons.y4m"), 1280, 720, 560, 315, main.BorderColor, 2.0, false, false,
                Mock.Of<IClipboardService>(), settings);
            var video = new FloatingVideoWindow { DataContext = videoVm };
            video.Show();
            video.SetRenderScaling(Scale);
            Pump(3000);
            Save("02-pin.png", "wallpaper.png", (image, new Point(0, 0)), (video, new Point(500, 235)));
            image.Close();
            video.Close();
            Pump(500);
        }
        finally
        {
            try
            {
                Directory.Delete(settingsFolder, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    private void DrawEditor()
    {
        const double Duration = 6;
        var vm = new VideoEditViewModel(
            Path.Combine(_folder, "balloons.y4m"), Duration, 30, 1280, 720,
            VideoEditResult.Empty with
            {
                KeptRuns = [new VideoEditSegment(0, 1.8), new VideoEditSegment(2.6, 4.4, 2.0), new VideoEditSegment(4.4, Duration)],
            },
            _ => { })
        {
            OutputFileName = "balloons-short",
        };
        var window = new VideoEditWindow { DataContext = vm, Width = 1000, Height = 690 };
        window.Show();
        window.SetRenderScaling(Scale);
        PumpUntil(() => !vm.IsPreparing && vm.Frame is WriteableBitmap, "the editor's picture");
        Pump(1500);
        Save("03-editor.png", "wallpaper.png", (window, new Point(140, 15)));
        window.Close();
        Pump(200);
    }

    private void DrawSettings(MainWindowViewModel main)
    {
        var window = new MainWindow(main, null) { Width = 1000, Height = 600 };
        window.Show();
        window.SetRenderScaling(Scale);
        // The hotkeys. Not the General tab: it has an update check here, which the Store's edition leaves out.
        window.FindControl<TabControl>("MainTabControl")!.SelectedIndex = 4;
        Pump(1000);
        Save("04-settings.png", "wallpaper.png", (window, new Point(140, 60)));
        window.Release();
        Pump(200);
    }

    /// <summary>The windows over the desktop picture, each at its place in the screen's logical pixels.</summary>
    private void Save(string name, string desktop, params (Window Window, Point Place)[] windows)
    {
        using var picture = SKBitmap.Decode(Path.Combine(_folder, desktop));
        using var canvas = new SKCanvas(picture);
        foreach (var (window, at) in windows)
        {
            // What is behind the window, as its background: a captured frame has no transparency.
            var place = new SKPointI((int)(at.X * Scale), (int)(at.Y * Scale));
            using var behind = new SKBitmap((int)(window.Bounds.Width * Scale), (int)(window.Bounds.Height * Scale));
            using (var copy = new SKCanvas(behind))
            {
                canvas.Flush();
                copy.DrawBitmap(picture, -place.X, -place.Y);
            }

            using var behindImage = SKImage.FromBitmap(behind);
            using var behindData = behindImage.Encode(SKEncodedImageFormat.Png, 100);
            using var background = new Bitmap(behindData.AsStream());
            if (window.Background is not ISolidColorBrush { Color.A: 255 })
            {
                window.Background = new ImageBrush(background) { Stretch = Stretch.Fill };
                Pump(100);
            }

            // Through the compositor, as on a screen: a RenderTargetBitmap leaves out what is inside a shadowed Border.
            using var drawn = window.CaptureRenderedFrame();
            Assert.NotNull(drawn);
            using var png = new MemoryStream();
            drawn.Save(png, PngBitmapEncoderOptions.Default);
            using var layer = SKBitmap.Decode(png.ToArray());
            canvas.DrawBitmap(layer, place.X, place.Y);
        }

        canvas.Flush();
        using var image = SKImage.FromBitmap(picture);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(_folder, name), data.ToArray());
    }

    private static void PumpUntil(Func<bool> done, string what)
    {
        var giveUp = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(giveUp.Elapsed < TimeSpan.FromSeconds(30), $"Never got {what}.");
            Pump(20);
        }
    }

    // MainLoop rather than RunJobs, which never fires a DispatcherTimer.
    private static void Pump(int milliseconds)
    {
        using var cts = new CancellationTokenSource();
        using var end = new Timer(_ => Dispatcher.UIThread.Post(cts.Cancel), null, milliseconds, Timeout.Infinite);
        Dispatcher.UIThread.MainLoop(cts.Token);
    }
}
