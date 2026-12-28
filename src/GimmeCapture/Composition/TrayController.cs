using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.Views.Main;

namespace GimmeCapture.Composition;

/// <summary>
/// Owns the system tray icon, its native menu, click handling, and localization sync.
/// Extracted verbatim from App.axaml.cs (App Shell / Tray orchestration) — no behavior change.
/// </summary>
public sealed class TrayController
{
    private readonly Application _app;
    private readonly AppBootstrapper _bootstrapper;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;

    // Held so the localization change handler can update them for the tray's lifetime.
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _compressItem;
    private NativeMenuItem? _autoStartItem;
    private NativeMenuItem? _autoUpdateItem;
    private NativeMenuItem? _exitItem;

    public TrayController(Application app, AppBootstrapper bootstrapper, IClassicDesktopStyleApplicationLifetime desktop)
    {
        _app = app;
        _bootstrapper = bootstrapper;
        _desktop = desktop;
    }

    private static string FormatToggleLabel(string label, bool isOn) => isOn ? $"✓ {label}" : $"   {label}";

    public void Install()
    {
        // A duplicate launch signals the single-instance guard instead of starting a second app;
        // surface that as "show the main window", same as clicking the tray icon.
        Program.StartActivationListener(() =>
            Dispatcher.UIThread.Post(ShowMainWindow));
        _bootstrapper.MainWindowReleased += OnMainWindowReleased;

        // What a toast opens, an update found with no main window up among them.
        _bootstrapper.CreateMainViewModel().ShowMainWindowAction = ShowMainWindow;
        StartupTrace.AfterHotkeys("activation");

        try
        {
            var loc = LocalizationService.Instance;
            var assets = Avalonia.Platform.AssetLoader.Open(new Uri("avares://GimmeCapture/Assets/app_icon_64.png"));
            var icon = new WindowIcon(assets);
            StartupTrace.AfterHotkeys("icon");

            var trayIcon = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "GimmeCapture"
            };
            StartupTrace.AfterHotkeys("trayIcon");

            trayIcon.Clicked += (s, e) => ShowMainWindow();

            var menu = new NativeMenu();

            // Show
            _showItem = new NativeMenuItem(loc["TrayShow"] ?? "Show");
            _showItem.Click += (s, e) => ShowMainWindow();
            menu.Items.Add(_showItem);

            // Video editing: a window of its own, reached without the main window
            _compressItem = new NativeMenuItem(loc["CompressWindowTitle"] ?? "Video Editing");
            _compressItem.Click += (s, e) => _bootstrapper.ShowCompressWindow();
            menu.Items.Add(_compressItem);

            // Separator
            menu.Items.Add(new NativeMenuItemSeparator());

            // Auto Start toggle
            _autoStartItem = new NativeMenuItem(
                FormatToggleLabel(loc["RunOnStartup"] ?? "Run On Startup", _bootstrapper.RunOnStartup));
            _autoStartItem.Click += (s, e) =>
            {
                _bootstrapper.RunOnStartup = !_bootstrapper.RunOnStartup;
                _autoStartItem.Header = FormatToggleLabel(loc["RunOnStartup"] ?? "Run On Startup", _bootstrapper.RunOnStartup);
            };
            menu.Items.Add(_autoStartItem);

            // Auto Check Updates toggle
            _autoUpdateItem = new NativeMenuItem(
                FormatToggleLabel(loc["AutoCheckUpdates"] ?? "Auto Check Updates", _bootstrapper.AutoCheckUpdates));
            _autoUpdateItem.Click += (s, e) =>
            {
                _bootstrapper.AutoCheckUpdates = !_bootstrapper.AutoCheckUpdates;
                _autoUpdateItem.Header = FormatToggleLabel(loc["AutoCheckUpdates"] ?? "Auto Check Updates", _bootstrapper.AutoCheckUpdates);
            };
            if (!StorePackage.IsCurrent)
            {
                menu.Items.Add(_autoUpdateItem);
            }

            // Separator
            menu.Items.Add(new NativeMenuItemSeparator());

            // Exit
            _exitItem = new NativeMenuItem(loc["TrayExit"] ?? "Exit");
            _exitItem.Click += (s, e) => _desktop.Shutdown();
            menu.Items.Add(_exitItem);

            trayIcon.Menu = menu;

            loc.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "Item" || e.PropertyName == "Item[]")
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        _showItem.Header = loc["TrayShow"] ?? "Show";
                        _compressItem.Header = loc["CompressWindowTitle"] ?? "Video Editing";
                        _exitItem.Header = loc["TrayExit"] ?? "Exit";
                        _autoStartItem.Header = FormatToggleLabel(loc["RunOnStartup"] ?? "Run On Startup", _bootstrapper.RunOnStartup);
                        _autoUpdateItem.Header = FormatToggleLabel(loc["AutoCheckUpdates"] ?? "Auto Check Updates", _bootstrapper.AutoCheckUpdates);
                    });
                }
            };

            var trayIcons = new TrayIcons();
            trayIcons.Add(trayIcon);

            StartupTrace.AfterHotkeys("menu");
            _app.SetValue(TrayIcon.IconsProperty, trayIcons);
            StartupTrace.AfterHotkeys("trayAttached");
        }
        catch (Exception ex)
        {
            AppLog.Warning("App.TrayIconSetup", ex);
        }
    }

    private void ShowMainWindow()
    {
        // The stall monitor beats once a second in the tray: a probe of its own reads the window's build and show.
        UiThreadStallMonitor.NotifyInput();
        var mainWindow = EnsureMainWindow();
        mainWindow.Show();
        mainWindow.WindowState = WindowState.Normal;
        mainWindow.Activate();
    }

    // The main window was let go of in the tray. The tray host stands in as the lifetime's main window again, as in a launch
    // to the tray: the lifetime would keep the old one, and the clipboard and dialogs need a top level that is shown.
    private void OnMainWindowReleased()
    {
        var host = _bootstrapper.CreateTrayHostWindow();
        _desktop.MainWindow = host;
        if (!host.IsVisible)
        {
            host.Show();
        }
    }

    private MainWindow EnsureMainWindow()
    {
        var mainWindow = _bootstrapper.CreateMainWindow();
        if (_desktop.MainWindow != mainWindow)
        {
            _desktop.MainWindow = mainWindow;
        }

        return mainWindow;
    }
}
