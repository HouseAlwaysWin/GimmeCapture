using GimmeCapture.Services.Core.AI;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

public class LlamaModelCatalogTests : IDisposable
{
    private readonly string _baseDir;
    private readonly AppSettingsService _settings;
    private readonly AIResourceService _sut;

    public LlamaModelCatalogTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "GimmeCapture.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);

        _settings = new AppSettingsService(_baseDir);
        _settings.Settings.AIResourcesDirectory = Path.Combine(_baseDir, "AI");
        _settings.Settings.LlamaModelId = AIModelCatalog.DefaultLlamaModelId;

        var pathService = new AIPathService(_settings);
        var downloader = new AIModelDownloader();
        _sut = new AIResourceService(_settings, pathService, downloader);
    }

    [Fact]
    public void DownloadablePresets_ShouldContainCuratedModels()
    {
        var presets = _sut.GetDownloadableLlamaModelPresets();
        var ids = presets.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(["hy-mt3-1.8b"], ids);
        Assert.All(presets, preset =>
        {
            Assert.True(preset.IsSelectable);
            Assert.True(preset.IsDownloadable);
            Assert.NotNull(preset.Artifact);
        });
    }

    [Fact]
    public void GetLlmModelsDir_ShouldReturnDirectory_WhenCustomPathIsFile()
    {
        var customFile = Path.Combine(_baseDir, "custom", "my-model.gguf");
        Directory.CreateDirectory(Path.GetDirectoryName(customFile)!);
        File.WriteAllText(customFile, "dummy");
        _settings.Settings.LlamaCustomModelPath = customFile;

        var dir = _sut.GetLlmModelsDir();

        Assert.Equal(Path.GetDirectoryName(customFile), dir);
    }

    [Fact]
    public void GetInstalledLlamaModelPresets_ShouldOnlyReturnExistingFiles()
    {
        Assert.Empty(_sut.GetInstalledLlamaModelPresets());

        var modelPath = _sut.GetLlamaModelPathById(AIModelCatalog.DefaultLlamaModelId);
        Directory.CreateDirectory(Path.GetDirectoryName(modelPath)!);
        File.WriteAllText(modelPath, "dummy");

        Assert.Equal(AIModelCatalog.DefaultLlamaModelId, Assert.Single(_sut.GetInstalledLlamaModelPresets()).Id);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}

