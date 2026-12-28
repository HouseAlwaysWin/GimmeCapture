using GimmeCapture.Services.Core.Infrastructure;
using ReactiveUI;
using ReactiveUI.Reactive;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;

namespace GimmeCapture.ViewModels.Main;

public partial class MainWindowViewModel
{
    private bool _hasLoadedReleases;
    private bool _isLoadingReleases;
    public bool IsLoadingReleases
    {
        get => _isLoadingReleases;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingReleases, value);
    }

    private string _releaseLoadError = string.Empty;
    public string ReleaseLoadError
    {
        get => _releaseLoadError;
        private set => this.RaiseAndSetIfChanged(ref _releaseLoadError, value);
    }

    private ReleaseInfo? _selectedRelease;
    public ReleaseInfo? SelectedRelease
    {
        get => _selectedRelease;
        set
        {
            if (_selectedRelease == value)
            {
                return;
            }

            this.RaiseAndSetIfChanged(ref _selectedRelease, value);
            this.RaisePropertyChanged(nameof(CanInstallSelectedRelease));
            this.RaisePropertyChanged(nameof(SelectedReleasePublishedText));
            this.RaisePropertyChanged(nameof(SelectedReleaseDisplayName));
        }
    }

    public ObservableCollection<ReleaseInfo> AvailableReleases { get; } = new();
    public bool HasReleaseLoadError => !string.IsNullOrWhiteSpace(ReleaseLoadError);
    public string CurrentVersionLabel => $"v{AppVersion.TrimStart('v')}";
    public string SelectedReleaseDisplayName => SelectedRelease?.TagName ?? CurrentVersionLabel;
    public string SelectedReleasePublishedText =>
        SelectedRelease?.PublishedAt is DateTimeOffset publishedAt
            ? publishedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "-";
    public bool CanInstallSelectedRelease =>
        SelectedRelease != null
        && !string.Equals(SelectedRelease.NormalizedVersion, AppVersion.TrimStart('v'), StringComparison.OrdinalIgnoreCase)
        && SelectedRelease.GetPreferredZipAsset() != null
        && !UpdateService.IsDownloading;
    public string UpdateDownloadStageText => Localization[UpdateService.DownloadStage switch
    {
        ArtifactDownloadStage.Verifying => "DownloadStageVerifying",
        ArtifactDownloadStage.Completed => "DownloadStageCompleted",
        ArtifactDownloadStage.Cancelled => "DownloadStageCancelled",
        ArtifactDownloadStage.Failed => "DownloadStageFailed",
        _ => "DownloadStageDownloading"
    }];
    public bool HasUpdateDownloadError =>
        UpdateService.DownloadStage == ArtifactDownloadStage.Failed
        && !string.IsNullOrWhiteSpace(UpdateService.LastErrorMessage);

    private void InitializeAboutCommands()
    {
        RefreshReleaseCatalogCommand = ReactiveCommand.CreateFromTask(() => LoadAvailableReleasesAsync(true));
        InstallSelectedReleaseCommand = ReactiveCommand.CreateFromTask(InstallSelectedReleaseAsync);
        CopyDiagnosticsCommand = ReactiveCommand.CreateFromTask(CopyDiagnosticsAsync);
        OpenLicensesCommand = ReactiveCommand.Create(AppLicenses.Open);
        // Through the property, when pressed: named here, the update service, and the shared HTTP client with it, was
        // built as the view model was, at every start (SubscribeToUpdateDownloadState).
        CancelUpdateDownloadCommand = ReactiveCommand.Create(() => UpdateService.CancelDownload());
    }

    /// <summary>Whether this is the Store edition; tests set their own.</summary>
    internal Func<bool> IsStoreEditionProvider { get; set; } = static () => StorePackage.IsCurrent;

    /// <summary>The app finds and installs its own updates: not in the Store edition, which the Store updates.</summary>
    public bool UpdatesItself => !IsStoreEditionProvider();

    /// <summary>
    /// The About tab's download state, from the update service once something has made it: nothing can change that
    /// state before then. Subscribed with the service rather than as the view model is built, which made the service
    /// at every start and loaded the HTTP stack and the crypto library (5 MB of files) for it.
    /// </summary>
    private IDisposable SubscribeToUpdateDownloadState(UpdateService updateService) =>
        updateService.WhenAnyValue(x => x.DownloadStage, x => x.IsDownloading)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(UpdateDownloadStageText));
                this.RaisePropertyChanged(nameof(HasUpdateDownloadError));
                this.RaisePropertyChanged(nameof(CanInstallSelectedRelease));
            });

    private async Task CopyDiagnosticsAsync()
    {
        EnsureModulesInitialized();
        var moduleDiagnostics = Modules.Select(module => new ModuleDiagnostic(
            module.Name,
            module.StatusText));
        string renderer = Environment.GetEnvironmentVariable("AVALONIA_RENDERER") is { Length: > 0 } configuredRenderer
            ? $"Avalonia/Skia ({configuredRenderer})"
            : "Avalonia/Skia (backend auto)";
        string diagnostics = DiagnosticInfoService.Build(CurrentVersionLabel, moduleDiagnostics, renderer);

        await _clipboardService.CopyTextAsync(diagnostics);
        SetStatus("DiagnosticsCopied");
    }

    public async Task LoadAvailableReleasesAsync(bool forceRefresh = false)
    {
        if (!UpdatesItself || (_hasLoadedReleases && !forceRefresh))
        {
            return;
        }

        try
        {
            IsLoadingReleases = true;
            ReleaseLoadError = string.Empty;
            this.RaisePropertyChanged(nameof(HasReleaseLoadError));

            UpdateService service = await GetUpdateServiceAsync();
            var releases = await Task.Run(service.GetAvailableReleasesAsync);
            AvailableReleases.Clear();
            foreach (var release in releases)
            {
                AvailableReleases.Add(release);
            }

            _hasLoadedReleases = true;
            SelectedRelease = FindMatchingCurrentRelease() ?? (AvailableReleases.Count > 0 ? AvailableReleases[0] : null);
        }
        catch (Exception ex)
        {
            ReleaseLoadError = ex.Message;
            this.RaisePropertyChanged(nameof(HasReleaseLoadError));
        }
        finally
        {
            IsLoadingReleases = false;
        }
    }

    private async Task InstallSelectedReleaseAsync()
    {
        if (!CanInstallSelectedRelease || SelectedRelease == null)
        {
            return;
        }

        var zipPath = await UpdateService.DownloadUpdateAsync(SelectedRelease);
        if (string.IsNullOrEmpty(zipPath))
        {
            SetStatus("StatusError");
            return;
        }

        var readyMessage = string.Format(
            Localization["InstallSelectedVersionReady"],
            SelectedRelease.TagName);

        bool? readyResult = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var mainWindow = _windowManager.GetMainWindow();
            if (mainWindow == null || ShowUpdateDialogAction == null)
            {
                return false;
            }

            if (mainWindow.WindowState == Avalonia.Controls.WindowState.Minimized)
            {
                mainWindow.WindowState = Avalonia.Controls.WindowState.Normal;
            }

            mainWindow.Activate();
            mainWindow.Show();
            return await ShowUpdateDialogAction(readyMessage, true);
        });

        if (readyResult == true)
        {
            UpdateService.ApplyUpdate(zipPath, SelectedRelease.NormalizedVersion);
        }
    }

    private ReleaseInfo? FindMatchingCurrentRelease()
    {
        foreach (var release in AvailableReleases)
        {
            if (string.Equals(release.NormalizedVersion, AppVersion.TrimStart('v'), StringComparison.OrdinalIgnoreCase))
            {
                return release;
            }
        }

        return null;
    }
}
