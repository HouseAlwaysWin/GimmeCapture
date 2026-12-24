using System;
using System.Linq;
using GimmeCapture.Services.Core.AI;
using GimmeCapture.ViewModels.Main;

namespace GimmeCapture.Tests.ViewModels;

public sealed class ModuleLicenseTests
{
    [Fact]
    public void EveryModule_ShowsItsLicence()
    {
        var viewModel = new MainWindowViewModel(MainWindowViewModel.CreateDesignDependencies());
        viewModel.EnsureModulesInitialized();

        Assert.NotEmpty(viewModel.Modules);
        Assert.All(viewModel.Modules, module =>
        {
            Assert.True(module.HasLicense);
            Assert.NotEmpty(module.License.Name);
            Assert.StartsWith("https://", module.License.Url, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EveryPresetToDownload_HasItsLicence() =>
        Assert.All(new AIModelCatalog().GetDownloadableLlamaModelPresets(), preset =>
        {
            Assert.StartsWith("https://", preset.License.Url, StringComparison.Ordinal);
            Assert.Equal(preset.License, AIModelCatalog.LicenseOf("LlamaModels", preset.Id));
        });
}
