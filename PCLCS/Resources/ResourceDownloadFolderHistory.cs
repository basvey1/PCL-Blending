// SPDX-License-Identifier: MPL-2.0
using System.Collections.Generic;
using MeloongCore;

namespace PCLCS;

/// <summary>The last manual download folder by resource type in the active launcher session.</summary>
public sealed class ResourceDownloadFolderHistory {
    public static ResourceDownloadFolderHistory LauncherWide { get; } = new();
    private readonly object gate = new();
    private readonly Dictionary<ResourceTypes, string> folders = new();
    private string? selectedInstance;

    public string? Get(ResourceTypes type) {
        lock (gate) return folders.TryGetValue(type, out string? folder) ? folder : null;
    }

    public void Remember(ResourceTypes type, string folder) {
        lock (gate) folders[type] = folder;
    }

    // Save As must not bypass installation checks via a subdirectory or a junction.
    public static bool IsModDestination(string target, string mods) {
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        static bool Within(string path, string root) =>
            PathUtils.IsSame(path, root) || path.StartsWith(Path.TrimEndingDirectorySeparator(root) +
                Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return Within(folder, Path.GetFullPath(mods)) ||
            Within(MmcCanonicalPaths.ForTrustedRoot(folder), MmcCanonicalPaths.ForTrustedRoot(mods));
    }

    public void InstanceSelected(string path) {
        lock (gate) {
            // Both shells can construct a different model for the same instance.
            if (PathUtils.IsSame(selectedInstance, path)) return;
            selectedInstance = path;
            folders.Clear();
        }
    }
}
