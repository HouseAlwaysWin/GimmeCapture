using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GimmeCapture.Services.Core.Infrastructure;
using GimmeCapture.ViewModels.Main;

namespace GimmeCapture.Tests;

public sealed class StorePackageTests
{
    private static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private static readonly XNamespace Desktop = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";

    [Fact]
    public void ABuildThatIsNotInstalledFromThePackage_IsNotTheStoreEdition()
    {
        Assert.False(StorePackage.IsCurrent);
        Assert.Null(StorePackage.DataDirectory);
        Assert.Null(StorePackage.ShellTarget);
        string[] args = ["--startup"];
        Assert.Same(args, StorePackage.PrepareProcess(args));
    }

    // A program started from a packaged terminal or editor can carry that one's identity.
    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\App_1.78.0.0_x64__abc\GimmeCapture.exe", true)]
    [InlineData(@"c:\program files\windowsapps\app_1.78.0.0_x64__abc\GimmeCapture.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\App_1.78.0.0_x64__abcd\GimmeCapture.exe", false)]
    [InlineData(@"D:\GimmeCapture\GimmeCapture.exe", false)]
    [InlineData(null, false)]
    public void OnlyAnExeInsideThePackage_IsThePackages(string? exe, bool inside) =>
        Assert.Equal(inside, StorePackage.IsInside(exe, @"C:\Program Files\WindowsApps\App_1.78.0.0_x64__abc"));

    // The clean-ups under instances\ leave alone what is not named like a key.
    [Fact]
    public void TheStoreEditionsKey_IsNamedLikeAnyInstalls() =>
        Assert.True(AppStoragePaths.IsInstallInstanceKey(StorePackage.InstanceKey));

    [Fact]
    public void TheManifest_NamesTheApplicationAndTheStartupTaskTheCodeAsksFor()
    {
        var manifest = XDocument.Load(Path.Combine(RepositoryRoot(), "packaging", "msix", "AppxManifest.xml"));

        var application = Assert.Single(manifest.Descendants(Foundation + "Application"));
        Assert.Equal(StorePackage.ApplicationId, application.Attribute("Id")!.Value);
        Assert.Equal("GimmeCapture.exe", application.Attribute("Executable")!.Value);

        var task = Assert.Single(manifest.Descendants(Desktop + "StartupTask"));
        Assert.Equal(StorePackage.StartupTaskId, task.Attribute("TaskId")!.Value);
        Assert.Equal("false", task.Attribute("Enabled")!.Value); // off until the user turns it on
    }

    [Fact]
    public async Task TheStoreEdition_NeitherShowsNorFetchesTheAppsOwnUpdates()
    {
        var viewModel = new MainWindowViewModel(MainWindowViewModel.CreateDesignDependencies());
        await viewModel.InitialSettingsLoadTask;
        Assert.True(viewModel.UpdatesItself);

        viewModel.IsStoreEditionProvider = static () => true;
        string status = viewModel.StatusText;
        await viewModel.CheckForUpdates();
        await viewModel.LoadAvailableReleasesAsync(forceRefresh: true);

        Assert.False(viewModel.UpdatesItself);
        Assert.Equal(status, viewModel.StatusText);
        Assert.Empty(viewModel.AvailableReleases);
        Assert.False(viewModel.HasReleaseLoadError);
    }

    private static string RepositoryRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}
