using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

// The licences of what the app ships ask for their text to come with it. Until 2026-12-23 no release held one: the
// texts were neither collected nor packed. They are written by scripts/collect-licenses.py, so what these hold is that
// the files still describe what the app is built from, and that they reach the output.
public sealed class LicenseFilesTests
{
    private static string Licenses(string file) => File.ReadAllText(Path.Combine(RepositoryFiles.Root, "licenses", file));

    [Fact]
    public void EveryNuGetPackage_IsInPackagesTxt_AtTheVersionInUse()
    {
        using var stream = File.OpenRead(Path.Combine(RepositoryFiles.AppSource, "packages.lock.json"));
        using var lockFile = JsonDocument.Parse(stream);
        string[] packages = lockFile.RootElement.GetProperty("dependencies").EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject())
            .Where(package => package.Value.GetProperty("type").GetString() != "Project")
            .Select(package => $"{package.Name} {package.Value.GetProperty("resolved").GetString()}")
            .Distinct().ToArray();
        string text = Licenses("packages.txt");

        Assert.NotEmpty(packages);
        string[] missing = packages.Where(package => !text.Contains($"\n{package} (", StringComparison.Ordinal)).ToArray();
        Assert.True(missing.Length == 0,
            $"Run 'python scripts/collect-licenses.py packages'; not in licenses/packages.txt: {string.Join(", ", missing)}");
    }

    [Fact]
    public void FfmpegTxt_IsOfTheBuildTheAppBundles()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryFiles.Root, "scripts", "ensure-ffmpeg-libs.ps1"));
        string build = Regex.Match(script, @"/(ffmpeg-n[\d.]+-\d{8})-win64-gpl-shared\.zip").Groups[1].Value;

        Assert.NotEmpty(build);
        Assert.True(Licenses("ffmpeg.txt").Contains($"Build {build}", StringComparison.Ordinal),
            $"FFmpeg is now {build}: set FFMPEG_* in scripts/collect-licenses.py and run it with 'ffmpeg'.");
    }

    [Theory]
    [InlineData("GimmeCapture.txt", "GNU GENERAL PUBLIC LICENSE")]
    [InlineData("THIRD-PARTY-NOTICES.txt", "Third-Party Notices")]
    [InlineData("ffmpeg.txt", "GNU LESSER GENERAL PUBLIC LICENSE")]
    [InlineData("packages.txt", "AvaloniaUI")]
    [InlineData("fonts.txt", "SIL OPEN FONT LICENSE")]
    public void TheTexts_ReachTheAppsOutput(string file, string content) =>
        Assert.Contains(content, File.ReadAllText(Path.Combine(AppLicenses.FolderPath, file)), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void WithoutTheFolder_TheButtonOpensTheNoticesOnGitHub()
    {
        Assert.Equal(AppLicenses.FolderPath, AppLicenses.Location(AppLicenses.FolderPath));
        Assert.StartsWith("https://github.com/", AppLicenses.Location(Path.Combine(AppLicenses.FolderPath, "gone")), StringComparison.Ordinal);
    }
}
