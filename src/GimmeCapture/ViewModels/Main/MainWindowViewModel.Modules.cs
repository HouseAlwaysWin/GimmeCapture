using ReactiveUI;
using ReactiveUI.Reactive;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Reactive.Linq;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Linq;
using GimmeCapture.Models;
using GimmeCapture.Services.Core;

namespace GimmeCapture.ViewModels.Main;

public partial class MainWindowViewModel
{
    private bool _modulesInitialized;

    public void EnsureModulesInitialized()
    {
        if (_modulesInitialized)
        {
            return;
        }

        InitializeModules();
        _modulesInitialized = true;
    }

    private void InitializeModules()
    {
        Modules.Clear();
        
        // ONNX Runtime & U2Net Module (Renamed from AI Core)
        var aiCore = new ModuleItem("ONNX Runtime & U2Net", "ModuleAICoreDescription")
        {
            IsInstalled = _moduleInstallCoordinator.IsAICoreInstalled(),
            License = AIModelCatalog.LicenseOf("AICore"),
            InstallCommand = ReactiveCommand.CreateFromTask(() => InstallModuleAsync("AICore")),
            CancelCommand = ReactiveCommand.CreateFromTask(() => CancelModuleAsync("AICore")),
            RemoveCommand = ReactiveCommand.CreateFromTask(() => RemoveModuleAsync("AICore"))
        };
        
        _moduleInstallCoordinator.ObserveStatus("AICore")
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(snapshot =>
            {
                aiCore.QueueStatus = snapshot.Status;
                aiCore.IsPending = snapshot.Status == ResourceQueueStatus.Pending;
                aiCore.IsProcessing = snapshot.Status == ResourceQueueStatus.Running;
                aiCore.HasError = snapshot.Status == ResourceQueueStatus.Failed;
                aiCore.Progress = snapshot.Progress;
                if (snapshot.Status == ResourceQueueStatus.Failed) aiCore.ErrorMessage = snapshot.ErrorMessage ?? _moduleInstallCoordinator.LastErrorMessage;
                if (snapshot.Status == ResourceQueueStatus.Completed) aiCore.IsInstalled = _moduleInstallCoordinator.IsAICoreInstalled();
            });

        // SAM2 Model Module
        var sam2 = new ModuleItem("SAM2 Model", "ModuleSAM2Description")
        {
            HasVariants = true,
            Variants = _moduleInstallCoordinator.GetSam2Variants(),
            SelectedVariant = _settingsService.Settings.SelectedSAM2Variant.ToString(),

            IsInstalled = _moduleInstallCoordinator.IsSam2Installed(_settingsService.Settings.SelectedSAM2Variant),
            License = AIModelCatalog.LicenseOf("SAM2"),
            InstallCommand = ReactiveCommand.CreateFromTask(() => InstallModuleAsync("SAM2")),
            CancelCommand = ReactiveCommand.CreateFromTask(() => CancelModuleAsync("SAM2")),
            RemoveCommand = ReactiveCommand.CreateFromTask(() => RemoveModuleAsync("SAM2"))
        };

        sam2.WhenAnyValue(x => x.SelectedVariant)
            .Where(_ => !_isDataLoading)
            .Select(v => Observable.FromAsync(() => ApplySam2VariantAsync(sam2, v), RxSchedulers.MainThreadScheduler))
            .Concat()
            .SubscribeLoggingErrors("Modules.SAM2Variant");

        // PaddleOCR v5 Module
        var ocr = new ModuleItem("PaddleOCR v5", "ModuleOCRDescription")
        {
            License = AIModelCatalog.LicenseOf("OCR"),
            InstallCommand = ReactiveCommand.CreateFromTask(() => InstallModuleAsync("OCR")),
            CancelCommand = ReactiveCommand.CreateFromTask(() => CancelModuleAsync("OCR")),
            RemoveCommand = ReactiveCommand.CreateFromTask(() => RemoveModuleAsync("OCR"))
        };
        ShowOcrLanguagesInstalled(ocr);

        _moduleInstallCoordinator.ObserveStatus("OCR")
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(snapshot =>
            {
                ocr.QueueStatus = snapshot.Status;
                ocr.IsPending = snapshot.Status == ResourceQueueStatus.Pending;
                ocr.IsProcessing = snapshot.Status == ResourceQueueStatus.Running;
                ocr.HasError = snapshot.Status == ResourceQueueStatus.Failed;
                ocr.Progress = snapshot.Progress;
                if (snapshot.Status == ResourceQueueStatus.Failed) ocr.ErrorMessage = snapshot.ErrorMessage ?? _moduleInstallCoordinator.LastErrorMessage;
                if (snapshot.Status == ResourceQueueStatus.Completed) ShowOcrLanguagesInstalled(ocr);
            });

        _moduleInstallCoordinator.ObserveStatus("SAM2")
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(snapshot =>
            {
                sam2.QueueStatus = snapshot.Status;
                sam2.IsPending = snapshot.Status == ResourceQueueStatus.Pending;
                sam2.IsProcessing = snapshot.Status == ResourceQueueStatus.Running;
                sam2.HasError = snapshot.Status == ResourceQueueStatus.Failed;
                sam2.Progress = snapshot.Progress;
                if (snapshot.Status == ResourceQueueStatus.Failed) sam2.ErrorMessage = snapshot.ErrorMessage ?? _moduleInstallCoordinator.LastErrorMessage;
                if (snapshot.Status == ResourceQueueStatus.Completed) sam2.IsInstalled = _moduleInstallCoordinator.IsSam2Installed(_settingsService.Settings.SelectedSAM2Variant);
            });

        // Llama model module (preset GGUF downloads)
        var llama = new ModuleItem("Llama Models", "ModuleLlamaModelsDescription")
        {
            HasVariants = true,
            Variants = _moduleInstallCoordinator.GetDownloadableLlamaVariants(),
            SelectedVariant = _settingsService.Settings.LlamaModelId,
            IsInstalled = _moduleInstallCoordinator.IsLlamaInstalled(_settingsService.Settings.LlamaModelId),
            License = AIModelCatalog.LicenseOf("LlamaModels", _settingsService.Settings.LlamaModelId),
            InstallCommand = ReactiveCommand.CreateFromTask(() => InstallModuleAsync("LlamaModels")),
            CancelCommand = ReactiveCommand.CreateFromTask(() => CancelModuleAsync("LlamaModels")),
            RemoveCommand = ReactiveCommand.CreateFromTask(() => RemoveModuleAsync("LlamaModels"))
        };

        if (llama.Variants != null && llama.Variants.Count > 0 && string.IsNullOrWhiteSpace(llama.SelectedVariant))
        {
            llama.SelectedVariant = llama.Variants[0];
        }

        llama.WhenAnyValue(x => x.SelectedVariant)
            .Subscribe(modelId => llama.License = AIModelCatalog.LicenseOf("LlamaModels", modelId));

        llama.WhenAnyValue(x => x.SelectedVariant)
            .Where(_ => !_isDataLoading)
            .Select(modelId => Observable.FromAsync(() => ApplyLlamaVariantAsync(llama, modelId), RxSchedulers.MainThreadScheduler))
            .Concat()
            .SubscribeLoggingErrors("Modules.LlamaVariant");

        _moduleInstallCoordinator.ObserveDownloadProgress()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(state => {
                if (aiCore.IsProcessing) aiCore.SetDownloadProgress(state.Progress, state.Stage);
                if (sam2.IsProcessing) sam2.SetDownloadProgress(state.Progress, state.Stage);
                if (ocr.IsProcessing) ocr.SetDownloadProgress(state.Progress, state.Stage);
                if (llama.IsProcessing) llama.SetDownloadProgress(state.Progress, state.Stage);
            });

        aiCore.UpdateDescription();
        sam2.UpdateDescription();
        ocr.UpdateDescription();
        llama.UpdateDescription();

        Modules.Add(aiCore);
        Modules.Add(sam2);
        Modules.Add(ocr);
        Modules.Add(llama);

        _moduleInstallCoordinator.ObserveStatus("LlamaModels")
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(snapshot =>
            {
                llama.QueueStatus = snapshot.Status;
                llama.IsPending = snapshot.Status == ResourceQueueStatus.Pending;
                llama.IsProcessing = snapshot.Status == ResourceQueueStatus.Running;
                llama.HasError = snapshot.Status == ResourceQueueStatus.Failed;
                llama.Progress = snapshot.Progress;
                if (snapshot.Status == ResourceQueueStatus.Failed) llama.ErrorMessage = snapshot.ErrorMessage ?? _moduleInstallCoordinator.LastErrorMessage;
                if (snapshot.Status == ResourceQueueStatus.Completed)
                {
                    if (!string.IsNullOrWhiteSpace(llama.SelectedVariant))
                    {
                        _settingsService.Settings.LlamaModelId = llama.SelectedVariant;
                        LlamaModelId = llama.SelectedVariant;
                    }

                    RefreshLlamaModelCatalog();
                    llama.IsInstalled = _moduleInstallCoordinator.IsLlamaInstalled(llama.SelectedVariant);
                }
            });
    }

    // A variant pick saves the settings, one pick at a time and in order (the Concat above). With an async Subscribe a
    // second pick started saving while the first still was, so the first could be the one left on disk, and a failure
    // escaped to the dispatcher, which ends the process. FromAsync needs the scheduler to start the next pick on the UI
    // thread; without one, Rx starts it on the thread pool.
    private async Task ApplySam2VariantAsync(ModuleItem sam2, string variantName)
    {
        if (!Enum.TryParse<SAM2Variant>(variantName, out var variant))
        {
            return;
        }

        try
        {
            _settingsService.Settings.SelectedSAM2Variant = variant;
            await SaveSettingsAsync();
            sam2.IsInstalled = _moduleInstallCoordinator.IsSam2Installed(variant);
        }
        catch (Exception ex)
        {
            // Handled here: a failure reaching the subscription would end it, and later picks would not be saved.
            AppLog.Warning("Modules.SAM2Variant", ex);
        }
    }

    private async Task ApplyLlamaVariantAsync(ModuleItem llama, string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        try
        {
            _settingsService.Settings.LlamaModelId = modelId;
            // The save writes this view model's own copy (the Translation tab's model) over the settings, so it has to
            // carry the pick too, as the install path does; otherwise the pick was undone by its own save.
            LlamaModelId = modelId;
            await SaveSettingsAsync();
            llama.IsInstalled = _moduleInstallCoordinator.IsLlamaInstalled(modelId);
        }
        catch (Exception ex)
        {
            AppLog.Warning("Modules.LlamaVariant", ex);
        }
    }

    private void ShowOcrLanguagesInstalled(ModuleItem ocr)
    {
        var (installed, total) = _moduleInstallCoordinator.CountOcrLanguagesInstalled();
        ocr.SetInstalledParts(installed, total);
    }

    public async Task InstallModuleAsync(string type)
    {
        foreach (var m in Modules)
        {
            if ((m.Name == "ONNX Runtime & U2Net" && type == "AICore") ||
                (m.Name == "SAM2 Model" && type == "SAM2") ||
                (m.Name == "PaddleOCR v5" && type == "OCR") ||
                (m.Name == "Llama Models" && type == "LlamaModels"))
            {
                m.HasError = false;
                m.ErrorMessage = "";
            }
        }

        var selectedId = Modules.AsValueEnumerable()
            .FirstOrDefault(m => m.Name == "Llama Models")?.SelectedVariant;
        if (string.IsNullOrWhiteSpace(selectedId))
        {
            selectedId = _settingsService.Settings.LlamaModelId;
        }

        if (!await AgreesToTermsAsync(AIModelCatalog.LicenseOf(type, selectedId)))
        {
            return;
        }

        await _moduleInstallCoordinator.InstallAsync(type, selectedId);
    }

    // The licences agreed to in this run, so a retry or a second model under the same terms does not ask again.
    private readonly HashSet<string> _termsAgreedTo = new();

    /// <summary>
    /// Asks before a download whose licence takes agreeing to. With no window to ask in, the answer is no.
    /// </summary>
    internal async Task<bool> AgreesToTermsAsync(AIModelLicense license)
    {
        if (!license.AskFirst || _termsAgreedTo.Contains(license.Url))
        {
            return true;
        }

        bool agrees = AgreeToTermsAction is { } ask
            && await ask(license.Name, string.Format(Localization["ModelTermsPrompt"], license.Name), license.Url);
        if (agrees)
        {
            _termsAgreedTo.Add(license.Url);
        }

        return agrees;
    }

    private async Task CancelModuleAsync(string type)
    {
        if (ConfirmAction != null)
        {
            var result = await ConfirmAction(
                Localization["UpdateCheckTitle"], 
                Localization["ConfirmCancelDownload"],
                false);

            if (result)
            {
                _moduleInstallCoordinator.Cancel(type);
            }
        }
    }

    private async Task RemoveModuleAsync(string type)
    {
        try 
        {
            var result = await (ConfirmAction?.Invoke(
                Localization["TabModules"], 
                Localization["ConfirmRemoveModule"],
                false) ?? Task.FromResult(false));

            if (!result) return;

            var selectedId = Modules.AsValueEnumerable()
                .FirstOrDefault(m => m.Name == "Llama Models")?.SelectedVariant;
            // Removal first unloads the module's models, which waits for an inference still running on them (up to
            // 30 s), then deletes folders of hundreds of MB. This command runs on the UI thread, where both froze the
            // whole app; the command stays disabled until it finishes.
            bool removed = await Task.Run(() => _moduleInstallCoordinator.Remove(type, selectedId));

            foreach (var m in Modules)
            {
                if (m.Name == "ONNX Runtime & U2Net") m.IsInstalled = _moduleInstallCoordinator.IsAICoreInstalled();
                if (m.Name == "SAM2 Model") m.IsInstalled = _moduleInstallCoordinator.IsSam2Installed(_settingsService.Settings.SelectedSAM2Variant);
                if (m.Name == "PaddleOCR v5") ShowOcrLanguagesInstalled(m);
                if (m.Name == "Llama Models") m.IsInstalled = _moduleInstallCoordinator.IsLlamaInstalled(m.SelectedVariant);
            }

            // A failed removal (a file still in use, say) used to leave the module quietly installed with no word why.
            if (!removed && ConfirmAction != null)
            {
                await ConfirmAction(
                    Localization["TabModules"],
                    string.Format(Localization["ModuleRemoveFailed"], _moduleInstallCoordinator.LastErrorMessage),
                    true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Modules.Remove.{type}", ex);
        }
    }

    public class ModuleItem : ViewModelBase
    {
        public string Name { get; }
        public string DescriptionKey { get; }
        
        private string _description = "";
        public string Description
        {
            get => _description;
            set => this.RaiseAndSetIfChanged(ref _description, value);
        }
        
        private string _statusText = "";
        public string StatusText
        {
            get => _statusText;
            set => this.RaiseAndSetIfChanged(ref _statusText, value);
        }

        private bool _isInstalled;
        public bool IsInstalled
        {
            get => _isInstalled;
            set 
            {
                this.RaiseAndSetIfChanged(ref _isInstalled, value);
                UpdateDescription();
            }
        }

        private bool _isProcessing;
        public bool IsProcessing
        {
            get => _isProcessing;
            set 
            {
                this.RaiseAndSetIfChanged(ref _isProcessing, value);
                UpdateDescription();
            }
        }

        private bool _isPending;
        public bool IsPending
        {
            get => _isPending;
            set 
            {
                this.RaiseAndSetIfChanged(ref _isPending, value);
                UpdateDescription();
            }
        }

        private double _progress;
        public double Progress
        {
            get => _progress;
            set => this.RaiseAndSetIfChanged(ref _progress, value);
        }

        private ArtifactDownloadStage _downloadStage;
        public ArtifactDownloadStage DownloadStage
        {
            get => _downloadStage;
            private set
            {
                this.RaiseAndSetIfChanged(ref _downloadStage, value);
                UpdateDescription();
            }
        }

        private ResourceQueueStatus? _queueStatus;
        public ResourceQueueStatus? QueueStatus
        {
            get => _queueStatus;
            set
            {
                this.RaiseAndSetIfChanged(ref _queueStatus, value);
                UpdateDescription();
            }
        }

        private bool _hasError;
        public bool HasError
        {
            get => _hasError;
            set
            {
                this.RaiseAndSetIfChanged(ref _hasError, value);
                UpdateDescription();
            }
        }

        private string _errorMessage = "";
        public string ErrorMessage
        {
            get => _errorMessage;
            set => this.RaiseAndSetIfChanged(ref _errorMessage, value);
        }

        public bool HasVariants { get; init; } = false;
        public ObservableCollection<string>? Variants { get; init; }

        private string _selectedVariant = "";
        public string SelectedVariant
        {
            get => _selectedVariant;
            set => this.RaiseAndSetIfChanged(ref _selectedVariant, value);
        }

        private AIModelLicense _license;

        /// <summary>
        /// The licence of what the module downloads, which for the translation models depends on the one picked; its link
        /// is hidden for a module without one.
        /// </summary>
        public AIModelLicense License
        {
            get => _license;
            set
            {
                this.RaiseAndSetIfChanged(ref _license, value);
                this.RaisePropertyChanged(nameof(HasLicense));
                UpdateDescription();
            }
        }

        public bool HasLicense => !string.IsNullOrEmpty(License.Url);
        public ICommand OpenLicenseCommand { get; }

        private string _licenseText = "";
        public string LicenseText
        {
            get => _licenseText;
            private set => this.RaiseAndSetIfChanged(ref _licenseText, value);
        }

        public ICommand InstallCommand { get; init; } = null!;
        public ICommand CancelCommand { get; set; } = null!;
        public ICommand RemoveCommand { get; init; } = null!;

        // Of a module installed in parts (OCR's languages), how many parts are on disk, of how many. 0 of 0 for the rest.
        private int _partsInstalled;
        private int _partCount;

        /// <summary>
        /// For a module installed in parts, such as OCR's languages: it counts as installed only with every part, and
        /// short of that its badge says how many it has ("Installed 2/5"), not "Not Installed".
        /// </summary>
        public void SetInstalledParts(int installed, int total)
        {
            _partsInstalled = installed;
            _partCount = total;
            IsInstalled = total > 0 && installed >= total;
        }

        private ICommand _mainActionCommand = null!;
        public ICommand MainActionCommand
        {
            get => _mainActionCommand;
            set => this.RaiseAndSetIfChanged(ref _mainActionCommand, value);
        }

        private string _actionButtonText = "";
        public string ActionButtonText
        {
            get => _actionButtonText;
            set => this.RaiseAndSetIfChanged(ref _actionButtonText, value);
        }

        /// <param name="localization">The UI strings; the app's own when null (a test hands in a stand-in).</param>
        public ModuleItem(
            string name,
            string descriptionKey,
            GimmeCapture.Services.Abstractions.ILocalizationService? localization = null)
            : base(localization)
        {
            Name = name;
            DescriptionKey = descriptionKey;
            OpenLicenseCommand = ReactiveCommand.Create(() => AppLicenses.OpenInShell(License.Url, "Modules.OpenLicense"));
            
            Localization.WhenAnyValue(x => x.CurrentLanguage)
                .Subscribe(_ => UpdateDescription());
            UpdateDescription();
        }

        public void SetDownloadProgress(double progress, ArtifactDownloadStage stage)
        {
            Progress = progress;
            DownloadStage = stage;
        }
        
        public void UpdateDescription()
        {
            Description = Localization[DescriptionKey];
            LicenseText = string.Format(Localization["ModuleLicense"], License.Name);

            if (IsPending)
            {
                StatusText = Localization["Pending"];
            }
            else if (IsProcessing)
            {
                StatusText = Localization[
                    DownloadStage == ArtifactDownloadStage.Verifying
                        ? "DownloadStageVerifying"
                        : DownloadStage == ArtifactDownloadStage.Completed
                            ? "DownloadStageCompleted"
                        : "DownloadStageDownloading"];
            }
            else if (QueueStatus == ResourceQueueStatus.Cancelled)
            {
                StatusText = Localization["DownloadStageCancelled"];
            }
            else if (HasError || QueueStatus == ResourceQueueStatus.Failed)
            {
                StatusText = Localization["DownloadStageFailed"];
            }
            else
            {
                StatusText = IsInstalled
                    ? Localization["Installed"]
                    : _partsInstalled > 0
                        ? string.Format(Localization["ModulePartlyInstalled"], _partsInstalled, _partCount)
                        : Localization["NotInstalled"];
            }
            
            if (IsProcessing || IsPending)
            {
                 ActionButtonText = Localization["CancelDownload"];
                 MainActionCommand = CancelCommand;
            }
            else
            {
                ActionButtonText = HasError
                    ? Localization["RetryDownload"]
                    : IsInstalled
                        ? Localization["RemoveModule"]
                        : Localization["InstallModule"];
                MainActionCommand = IsInstalled ? RemoveCommand : InstallCommand;
            }
        }
    }
}
