// SPDX-License-Identifier: MPL-2.0
using System.IO;

namespace PCLCS;

/// <summary>Download cache for LF avatars and textures, separate from the original launcher's images.</summary>
public static class LauncherSkinCache {
    public static string Folder(string tempPath) => Path.Combine(tempPath, "Cache", "SkinLF");
    public static string MicrosoftIndex(string tempPath) => Path.Combine(Folder(tempPath), "IndexMs.ini");
}
