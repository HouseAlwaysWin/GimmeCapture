using System;
using System.Diagnostics;
using System.IO;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// The licence texts that come with the app: its own, those of the components in it (scripts/collect-licenses.py), and
/// THIRD-PARTY-NOTICES, which says what each is for. On Linux they are also beside the one file the tarball holds.
/// </summary>
public static class AppLicenses
{
    private const string NoticesUrl = "https://github.com/HouseAlwaysWin/GimmeCapture/blob/main/THIRD-PARTY-NOTICES.md";

    public static string FolderPath => Path.Combine(AppContext.BaseDirectory, "licenses");

    /// <summary>What opening the licences opens: the folder, or the page on GitHub when somebody removed the folder.</summary>
    public static string Location(string folder) => Directory.Exists(folder) ? folder : NoticesUrl;

    public static void Open() => OpenInShell(Location(FolderPath), "About.OpenLicenses");

    /// <summary>Opens a folder or an address with whatever the system opens it with.</summary>
    public static void OpenInShell(string target, string operation)
    {
        try
        {
            using var started = Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warning(operation, ex);
        }
    }
}
