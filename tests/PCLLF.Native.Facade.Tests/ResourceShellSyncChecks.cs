// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceShellSyncChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckNotes(environment);
        CheckDownloadFolders(environment);
        environment.AssertNoForbiddenIo();
    }

    private static void CheckNotes(FixtureEnvironment environment) {
        var classicNotes = typeof(classic::PCL.PageFavorites).Assembly.GetType("PCL.ResourceNotes", throwOnError: true)!;
        var classicProjectType = typeof(classic::PCL.PageFavorites).Assembly.GetType("PCL.ResourceProject", throwOnError: true)!;
        var metadata = new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = "NoteSyncFixture",
            ["Slug"] = "note-sync", ["RawName"] = "Note Sync", ["Description"] = "Fixture", ["DownloadCount"] = 0,
            ["LastUpdate"] = new DateTime(2025, 1, 1), ["Tags"] = new JArray()
        };
        var modernProject = new ResourceProject((JObject)metadata.DeepClone());
        var classicProject = Activator.CreateInstance(classicProjectType, (JObject)metadata.DeepClone())!;
        var store = ResourceNoteStore.LauncherWide;
        Native.Check(Native.Full(store.FilePath).StartsWith(Native.Full(environment.Root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "The notes test could access the actual launcher folder.");

        string? ClassicRead() => (string?)Native.Call(classicNotes, "Get", null, classicProject);
        bool ClassicSave(string? text) => (bool)Native.Call(classicNotes, "Set", null, classicProject, text)!;
        var modernView = new Border();
        var classicView = new Border();
        int modernUpdates = 0, classicUpdates = 0;
        ResourceNotes.Observe(modernView, () => modernUpdates++);
        Native.Call(classicNotes, "Observe", null, classicView, new Action(() => classicUpdates++));
        modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        classicView.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        try {
            Native.Check(ResourceNotes.Get(modernProject) is null && ClassicRead() is null, "The fresh fixture already had a note.");
            Native.Check(ResourceNotes.Set(modernProject, "  modern\r\nsave  ") && ClassicRead() == "modern\nsave",
                "The classic cache missed a note created by the modern interface.");
            Native.Check(classicUpdates == 1 && modernUpdates == 1, "A save did not notify both loaded interfaces exactly once.");
            Native.Check(ClassicSave("classic edit") && ResourceNotes.Get(modernProject) == "classic edit",
                "The modern cache missed a note edited by the classic interface.");
            Native.Check(modernUpdates == 2 && classicUpdates == 2, "A classic edit did not notify both loaded interfaces.");
            modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Native.Check(ClassicSave("") && ResourceNotes.Get(modernProject) is null && ClassicRead() is null,
                "Removing a note did not update both interfaces.");
            Native.Check(modernUpdates == 2 && classicUpdates == 3, "An unloaded view still received note events.");

            Native.Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, "NoteSyncFixture", out var identity),
                "The notes fixture has an invalid resource identity.");
            Native.Check(ClassicSave("last good"), "Could not seed a recoverable note snapshot.");
            File.WriteAllText(store.FilePath, "malformed fixture");
            Native.Check(!store.TrySet(identity, "should fail", out _) &&
                ResourceNotes.Get(modernProject) == "last good" && File.ReadAllText(store.FilePath) == "malformed fixture",
                "A failed note save corrupted the file or the in-memory snapshot.");
        } finally {
            modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            classicView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        }
    }

    private static void CheckDownloadFolders(FixtureEnvironment environment) {
        var modernHost = ResourceDownloadOperations.CreateHost();
        var classicHost = Native.Call(typeof(classic::PCL.PageDownloadResourceDetail), "CreateDownloadHost", null)!;
        var history = modernHost.CachedFolders;
        Native.Check(ReferenceEquals(history, Native.Get(classicHost, "CachedFolders")),
            "Download hosts still use separate folder histories.");

        string original = Path.Combine(environment.Root, "versions", "from-instance");
        string other = Path.Combine(environment.Root, "versions", "other-instance");
        string picked = Path.Combine(environment.Root, "manual-folder");
        var modernMinecraft = typeof(ModMinecraft);
        var classicMinecraft = typeof(classic::PCL.ModMinecraft);
        var modernSelection = Native.Property(modernMinecraft, "_McInstanceSelected");
        var classicSelection = Native.Property(classicMinecraft, "_McInstanceSelected");
        var previousModern = modernSelection.GetValue(null);
        var previousClassic = classicSelection.GetValue(null);
        static void ApplyCurrentPath(Type frontend) {
            var host = Native.Call(frontend, "CreateMinecraftHost", null)!;
            ((Action)Native.Get(host, "ClearDownloadFolderCache")!)();
        }

        try {
            modernSelection.SetValue(null, new ModMinecraft.McInstance(original + Path.DirectorySeparatorChar));
            ApplyCurrentPath(modernMinecraft);
            history.Remember(ResourceTypes.Mod, picked);
            history.Remember(ResourceTypes.ResourcePack, picked);
            classicSelection.SetValue(null, new classic::PCL.ModMinecraft.McInstance(original + Path.DirectorySeparatorChar));
            ApplyCurrentPath(classicMinecraft);
            Native.Check(history.Get(ResourceTypes.Mod) == picked && history.Get(ResourceTypes.ResourcePack) == picked,
                "Opening another interface for the same instance discarded its manual download folders.");
            classicSelection.SetValue(null, new classic::PCL.ModMinecraft.McInstance(other + Path.DirectorySeparatorChar));
            ApplyCurrentPath(classicMinecraft);
            Native.Check(history.Get(ResourceTypes.Mod) is null && history.Get(ResourceTypes.ResourcePack) is null,
                "Selecting a different instance did not invalidate the stale default folder.");
        } finally {
            modernSelection.SetValue(null, previousModern);
            classicSelection.SetValue(null, previousClassic);
        }
    }
}
