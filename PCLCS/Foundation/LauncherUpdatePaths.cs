// SPDX-License-Identifier: MPL-2.0
using System;
using System.IO;

namespace PCLCS {
    // Compiled into both the launcher and the standalone .NET Framework update bridge.
    internal static class LauncherUpdatePaths {
        internal const string DataDirectoryName = "PCL";
        internal const string PortableDirectoryName = "PCL-LF";
        internal const string CurrentStagingName = "LF_Updates";
        internal const string LegacyStagingName = "Updates";

        internal static bool IsStagingFolder(string path) {
            var parent = Path.GetFileName(Path.GetDirectoryName(path));
            var name = Path.GetFileName(path);
            var comparer = StringComparer.OrdinalIgnoreCase;
            if (comparer.Equals(parent, DataDirectoryName))
                return comparer.Equals(name, CurrentStagingName) || comparer.Equals(name, LegacyStagingName);
            return comparer.Equals(parent, PortableDirectoryName) && comparer.Equals(name, LegacyStagingName);
        }
    }
}
