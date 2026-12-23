using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GimmeCapture.Services.Core.AI;
using GimmeCapture.ViewModels.Main;

namespace GimmeCapture.Tests.ViewModels;

// Gemma's terms bind whoever uses the model, and the app downloaded it without a word of them. It now asks first.
public sealed class ModelTermsTests
{
    private static readonly AIModelLicense Gemma = AIModelCatalog.LicenseOf("LlamaModels");

    [Fact]
    public async Task ADownloadUnderGemmasTerms_AsksFirst_AndOnceAgreedNotAgain()
    {
        var viewModel = new MainWindowViewModel(MainWindowViewModel.CreateDesignDependencies());
        var asked = new List<(string Title, string Url)>();
        bool answer = false;
        viewModel.AgreeToTermsAction = (title, _, url) =>
        {
            asked.Add((title, url));
            return Task.FromResult(answer);
        };

        Assert.False(await viewModel.AgreesToTermsAsync(Gemma));
        answer = true;
        Assert.True(await viewModel.AgreesToTermsAsync(Gemma)); // a no is not remembered
        Assert.True(await viewModel.AgreesToTermsAsync(Gemma)); // a yes is: a retry does not ask again

        Assert.Equal(2, asked.Count);
        Assert.Equal(("Gemma Terms of Use", "https://ai.google.dev/gemma/terms"), asked[0]);
    }

    [Fact]
    public async Task ARefusal_DownloadsNothing()
    {
        var viewModel = new MainWindowViewModel(MainWindowViewModel.CreateDesignDependencies());
        viewModel.EnsureModulesInitialized();
        viewModel.AgreeToTermsAction = (_, _, _) => Task.FromResult(false);

        await viewModel.InstallModuleAsync("LlamaModels");

        var llama = viewModel.Modules.Single(m => m.Name == "Llama Models");
        Assert.False(llama.IsPending || llama.IsProcessing || llama.HasError);
    }

    [Fact]
    public async Task WithNoWindowToAskIn_TheAnswerIsNo_AndALicenceThatNeedsNoYesIsNotAskedAbout()
    {
        var viewModel = new MainWindowViewModel(MainWindowViewModel.CreateDesignDependencies());

        Assert.False(await viewModel.AgreesToTermsAsync(Gemma));
        Assert.True(await viewModel.AgreesToTermsAsync(AIModelCatalog.LicenseOf("OCR")));
    }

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

    // Gemma 4 and other families come under other terms: a preset of one needs a licence of its own in LicenseOf.
    [Fact]
    public void EveryPresetToDownload_IsUnderGemmasTerms() =>
        Assert.All(new AIModelCatalog().GetDownloadableLlamaModelPresets(),
            preset => Assert.Matches("^(gemma-3-|translategemma-)", preset.Id));
}
