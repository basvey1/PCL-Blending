// SPDX-License-Identifier: MPL-2.0
using System;
using System.IO;
using MeloongCore;

namespace PCLCS;

/// <summary>LF-owned runtime files. Persistent preferences continue to use the shared PCL paths.</summary>
public static class LauncherRuntimePaths {
    public const string DirectoryName = LauncherUpdatePaths.PortableDirectoryName;
    public const string LogFilePrefix = "LF_log";
    public const string LatestLogName = LogFilePrefix + "1.txt";
    public const string LatestLaunchScriptName = "LF_LatestLaunch.bat";

    public static string PortableFolder(string basePath) => Path.Combine(basePath, DirectoryName);
    public static string RoamingFolder => Path.Combine(Paths.AppData, DirectoryName);
    public static string SystemFolder(string drive) => Path.Combine(drive, "ProgramData", DirectoryName);
    public static string DefaultTempFolder => PathUtils.AddSlashSuffix(Path.Combine(Path.GetTempPath(), DirectoryName));
    public static string DataFolder(string basePath) => Path.Combine(basePath, LauncherUpdatePaths.DataDirectoryName);
    public static string LogFile(string basePath) => Path.Combine(DataFolder(basePath), LatestLogName);
    public static string LatestLaunchScript(string basePath) => Path.Combine(DataFolder(basePath), LatestLaunchScriptName);
    public static string UpdateFolder(string basePath) => Path.Combine(DataFolder(basePath), LauncherUpdatePaths.CurrentStagingName);

    // Updates started by older LF releases must still hand off from their original staging folders.
    public static bool IsUpdateFolder(string path) => LauncherUpdatePaths.IsStagingFolder(path);

    public static string TempFolder(string? sharedPreference) {
        if (string.IsNullOrWhiteSpace(sharedPreference)) return DefaultTempFolder;
        try {
            // The original launcher can empty its configured directory, so use a sibling
            // on the same volume even if the shared preference is the original default.
            string shared = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedPreference));
            string? parent = Path.GetDirectoryName(shared);
            if (parent is null) return DefaultTempFolder;
            return PathUtils.AddSlashSuffix(Path.Combine(parent, Path.GetFileName(shared) + "-" + DirectoryName));
        } catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) {
            return DefaultTempFolder;
        }
    }
}
