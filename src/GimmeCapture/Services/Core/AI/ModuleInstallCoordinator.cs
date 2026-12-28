using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Models;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.Services.Core.Infrastructure;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace GimmeCapture.Services.Core.AI;

public sealed class ModuleInstallCoordinator
{
    // The modules' names in the resource queue. A download shows on the Modules tab, and is not started twice, only when
    // whatever starts it uses these.
    public const string AICoreKey = "AICore";
    public const string Sam2Key = "SAM2";

    private readonly AIModelCatalog _modelCatalog;
    private readonly Lazy<AIResourceService> _aiResourceService;
    private readonly Lazy<AIResourceOrchestrator> _orchestrator;
    private readonly IAppSettingsService _settingsService;
    private readonly IResourceQueueService _resourceQueue;

    public ModuleInstallCoordinator(
        AIModelCatalog modelCatalog,
        Lazy<AIResourceService> aiResourceService,
        Lazy<AIResourceOrchestrator> orchestrator,
        IAppSettingsService settingsService,
        IResourceQueueService resourceQueue)
    {
        _modelCatalog = modelCatalog;
        _aiResourceService = aiResourceService;
        _orchestrator = orchestrator;
        _settingsService = settingsService;
        _resourceQueue = resourceQueue;
    }

    private AIResourceService AIResources => _aiResourceService.Value;
    private AIResourceOrchestrator Orchestrator => _orchestrator.Value;

    public ObservableCollection<string> GetSam2Variants()
    {
        return new ObservableCollection<string>(Enum.GetNames(typeof(SAM2Variant)));
    }

    public ObservableCollection<string> GetDownloadableLlamaVariants()
    {
        return new ObservableCollection<string>(
            _modelCatalog.GetDownloadableLlamaModelPresets()
                .AsValueEnumerable()
                .Select(p => p.Id)
                .ToList());
    }

    public bool IsAICoreInstalled() => Orchestrator.IsAICoreReady();

    public bool IsSam2Installed(SAM2Variant variant) => Orchestrator.IsSAM2Ready(variant);

    // Counts the whole language set, not just the current source language: auto-detect compares recognisers
    // against each other, so a green tick earned by having only Chinese installed would be a lie about what
    // OCR can read.
    public (int Installed, int Total) CountOcrLanguagesInstalled() => Orchestrator.CountOcrLanguagesReady();

    public bool IsLlamaInstalled(string modelId) => Orchestrator.IsLlamaPresetInstalled(modelId);

    public string LastErrorMessage => AIResources.LastErrorMessage;

    public double DownloadProgress => AIResources.DownloadProgress;

    public ArtifactDownloadStage DownloadStage => AIResources.DownloadStage;

    public IObservable<ResourceQueueSnapshot> ObserveStatus(string type)
    {
        return _resourceQueue.Observe(type);
    }

    public IObservable<(double Progress, ArtifactDownloadStage Stage)> ObserveDownloadProgress()
    {
        return AIResources.WhenAnyValue(
            x => x.DownloadProgress,
            x => x.DownloadStage,
            (progress, stage) => (progress, stage));
    }

    public async Task InstallAsync(string type, string? llamaModelId = null, CancellationToken cancellationToken = default)
    {
        var task = type switch
        {
            AICoreKey => _resourceQueue.EnqueueAsync(
                AICoreKey,
                (ct, progress) => ExecuteWithProgressAsync(AIResources, token => Orchestrator.EnsureAICoreAsync(token), ct, progress)),
            Sam2Key => _resourceQueue.EnqueueAsync(
                Sam2Key,
                (ct, progress) => ExecuteWithProgressAsync(
                    AIResources,
                    token => Orchestrator.EnsureSAM2Async(_settingsService.Settings.SelectedSAM2Variant, token),
                    ct,
                    progress)),
            "OCR" => _resourceQueue.EnqueueAsync(
                "OCR",
                (ct, progress) => ExecuteWithProgressAsync(AIResources, token => Orchestrator.EnsureAllOcrAsync(token), ct, progress)),
            "LlamaModels" => _resourceQueue.EnqueueAsync(
                "LlamaModels",
                (ct, progress) => ExecuteWithProgressAsync(
                    AIResources,
                    token => Orchestrator.EnsureLlamaModelAsync(llamaModelId ?? string.Empty, token),
                    ct,
                    progress)),
            _ => Task.FromResult(new ResourceQueueResult(type, ResourceQueueStatus.Failed, "Unknown module type."))
        };

        await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Cancel(string type)
    {
        _resourceQueue.Cancel(type);
    }

    /// <summary>Runs one queued download, passing the downloader's progress on to its queue entry.</summary>
    internal static async Task<bool> ExecuteWithProgressAsync(
        AIResourceService resources,
        Func<CancellationToken, Task<bool>> operation,
        CancellationToken cancellationToken,
        IProgress<double> progress)
    {
        using var subscription = resources
            .WhenAnyValue(x => x.DownloadProgress)
            .Subscribe(progress.Report);
        return await operation(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes a module's files. False means the removal failed and <see cref="LastErrorMessage"/> says why. It
    /// blocks — unloading waits for an inference still running on the module's models — so call it off the UI thread.
    /// </summary>
    public bool Remove(string type, string? llamaModelId = null)
    {
        return type switch
        {
            AICoreKey => Orchestrator.RemoveAICoreResources(),
            Sam2Key => Orchestrator.RemoveSAM2Resources(_settingsService.Settings.SelectedSAM2Variant),
            "OCR" => Orchestrator.RemoveOCRResources(),
            "LlamaModels" => string.IsNullOrWhiteSpace(llamaModelId) || Orchestrator.RemoveLlamaModelPreset(llamaModelId),
            _ => true
        };
    }
}
