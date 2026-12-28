using System;
using System.IO;
using System.Linq;
using System.Text;

namespace GimmeCapture.Services.Core.Infrastructure;

internal static class AppStoragePaths
{
    // Set only by the test assembly, which points every path here at a temporary folder for the whole run.
    private static string? _rootDirectoryOverride;

    private static string RootDirectory =>
        _rootDirectoryOverride
        ?? StorePackage.DataDirectory
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GimmeCapture");

    public static string GetRootDirectory()
    {
        return RootDirectory;
    }

    /// <summary>Points every path here at <paramref name="rootDirectory"/> instead of the user's data folder. Tests
    /// only: code under test that reaches for the real folder would otherwise read and write the developer's own.</summary>
    internal static void UseRootDirectoryForTests(string rootDirectory)
    {
        _rootDirectoryOverride = rootDirectory;
    }

    public static string GetLegacyConfigPath()
    {
        return Path.Combine(RootDirectory, "config.json");
    }

    public static string GetInstallInstanceDirectory(string appDirectory)
    {
        return Path.Combine(RootDirectory, "instances", GetInstallInstanceKey(appDirectory));
    }

    public static string GetVersionedDataDirectory(string appDirectory, string appVersion)
    {
        return Path.Combine(
            GetInstallInstanceDirectory(appDirectory),
            "versions",
            NormalizeSegment(appVersion));
    }

    public static string GetVersionedConfigPath(string appDirectory, string appVersion)
    {
        return Path.Combine(GetVersionedDataDirectory(appDirectory, appVersion), "config.json");
    }

    /// <summary>The config written last among the versions of one install, or null when none has one yet.</summary>
    internal static string? FindLatestVersionedConfigPath(string instanceDirectory)
    {
        var versions = new DirectoryInfo(Path.Combine(instanceDirectory, "versions"));
        return !versions.Exists
            ? null
            : versions.EnumerateDirectories()
                .Select(version => new FileInfo(Path.Combine(version.FullName, "config.json")))
                .Where(config => config.Exists)
                .MaxBy(config => config.LastWriteTimeUtc)
                ?.FullName;
    }

    public static string GetPendingUpdateStatePath(string appDirectory)
    {
        return Path.Combine(RootDirectory, "instances", GetInstallInstanceKey(appDirectory), "pending-update.json");
    }

    public static string GetFailedVerificationReportPath(string appDirectory)
    {
        return Path.Combine(RootDirectory, "instances", GetInstallInstanceKey(appDirectory), "pending-update.failed.txt");
    }

    public static string GetLegacyPendingUpdateStatePath()
    {
        return Path.Combine(RootDirectory, "pending-update.json");
    }

    public static string GetLegacyFailedVerificationReportPath()
    {
        return Path.Combine(RootDirectory, "pending-update.failed.txt");
    }

    public static string GetSharedAIResourcesDirectory(string appDirectory)
    {
        return Path.Combine(GetInstallInstanceDirectory(appDirectory), "shared", "AI");
    }

    public static bool TryMapVersionScopedAIResourcesDirectory(string aiResourcesDirectory, out string sharedDirectory)
    {
        sharedDirectory = string.Empty;

        if (string.IsNullOrWhiteSpace(aiResourcesDirectory))
        {
            return false;
        }

        try
        {
            string normalizedPath = Path.GetFullPath(aiResourcesDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var aiDir = new DirectoryInfo(normalizedPath);
            if (!string.Equals(aiDir.Name, "AI", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var versionDir = aiDir.Parent;
            var versionsDir = versionDir?.Parent;
            var instanceDir = versionsDir?.Parent;
            var instancesDir = instanceDir?.Parent;

            if (versionDir == null
                || versionsDir == null
                || instanceDir == null
                || instancesDir == null
                || !string.Equals(versionsDir.Name, "versions", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(instancesDir.Name, "instances", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            sharedDirectory = Path.Combine(instanceDir.FullName, "shared", "AI");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Stable short key for one installed copy of the app (hash of its install directory).
    /// Also scopes the single-instance mutex so two different installs can still run side by side.</summary>
    internal static string GetInstallInstanceKey(string appDirectory)
    {
        if (StorePackage.IsCurrent)
        {
            return StorePackage.InstanceKey;
        }

        string normalized = Path.GetFullPath(appDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();

        // Not .NET's SHA256, whose assembly no other part of a start needs (Sha256Digest).
        byte[] bytes = Sha256Digest.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes[..8]).ToLowerInvariant();
    }

    /// <summary>Whether a folder under instances\ is named like <see cref="GetInstallInstanceKey"/>'s keys. What
    /// clean-ups there touch; anything else under that folder is left alone.</summary>
    internal static bool IsInstallInstanceKey(string name) =>
        name.Length == 16 && name.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string NormalizeSegment(string value)
    {
        string normalized = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim().TrimStart('v');
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            normalized = normalized.Replace(invalid, '_');
        }

        return normalized.Replace(' ', '_');
    }
}
