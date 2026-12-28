using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// The Microsoft Store edition: the same build as the GitHub one, installed from an MSIX package (packaging/msix,
/// scripts/build-msix.ps1). Everything that differs asks <see cref="IsCurrent"/>:
/// the Store updates it, so the app's own updates are off and not shown; sign-in goes through the package's startup task,
/// as a Run value written from a package stays private to it; running as administrator is not offered, as elevating a
/// package needs a capability the Store has to approve; and its data has one place, below.
/// </summary>
internal static class StorePackage
{
    /// <summary>The startup task and the application in packaging/msix/AppxManifest.xml.</summary>
    internal const string StartupTaskId = "GimmeCaptureStartup";
    internal const string ApplicationId = "GimmeCapture";

    /// <summary>
    /// The instance key of every version of the package. The key is otherwise made from the install folder, which a
    /// package has a new one of with each update: the settings and the downloaded models would stay behind.
    /// </summary>
    internal const string InstanceKey = "0000000000005702";

    private static readonly Lazy<string?> FamilyName = new(ReadFamilyName);

    internal static bool IsCurrent => FamilyName.Value != null;

    /// <summary>
    /// The package's own data folder, by its real path. Under %LOCALAPPDATA%\GimmeCapture, Windows would keep a package's
    /// new files somewhere else and show them there to the package alone: a history picture dragged into another program,
    /// or a folder opened in Explorer, would not be found. Windows removes it with the app.
    /// </summary>
    internal static string? DataDirectory => FamilyName.Value is { } family ? FolderOf(family, "LocalState") : null;

    internal static string FolderOf(string familyName, string folder) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", familyName, folder);

    /// <summary>What the shell starts this app by; its exe cannot be started by path.</summary>
    internal static string? ShellTarget =>
        FamilyName.Value is { } family ? $@"shell:AppsFolder\{family}!{ApplicationId}" : null;

    /// <summary>
    /// First thing in Main: the temporary files too go to a folder other programs can read (a pin copied as a file is
    /// pasted from there), and a sign-in start gets the argument the Run value passes, as a startup task passes none.
    /// </summary>
    internal static string[] PrepareProcess(string[] args)
    {
        if (FamilyName.Value is not { } family)
        {
            return args;
        }

        try
        {
            string temp = FolderOf(family, "TempState");
            Directory.CreateDirectory(temp);
            Environment.SetEnvironmentVariable("TMP", temp);
            Environment.SetEnvironmentVariable("TEMP", temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The usual folder stays; the log is not up yet.
        }

#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && Platforms.Windows.StoreStartupRegistrationService.StartedAtSignIn())
        {
            return [.. args, StartupService.RunArgumentForTrayStartup];
        }
#endif
        return args;
    }

    private static string? ReadFamilyName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        // A program started by a packaged one can carry that one's identity (a terminal's or an editor's), so the exe
        // has to be in the package as well.
        string? folder = Read(GetCurrentPackagePath);
        return folder != null && IsInside(Environment.ProcessPath, folder) ? Read(GetCurrentPackageFamilyName) : null;
    }

    internal static bool IsInside(string? path, string folder) =>
        path != null && path.StartsWith(folder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    private delegate int PackageQuery(ref int length, StringBuilder? value);

    private static string? Read(PackageQuery query)
    {
        const int insufficientBuffer = 122;
        int length = 0;
        if (query(ref length, null) != insufficientBuffer) // APPMODEL_ERROR_NO_PACKAGE outside one
        {
            return null;
        }

        var value = new StringBuilder(length);
        return query(ref length, value) == 0 ? value.ToString() : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref int packageFamilyNameLength, StringBuilder? packageFamilyName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackagePath(ref int pathLength, StringBuilder? path);
}
