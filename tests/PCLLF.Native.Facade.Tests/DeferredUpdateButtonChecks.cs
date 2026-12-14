extern alias classic;
using System.Collections;
using Newtonsoft.Json.Linq;
using PCLCS;
using ClassicSettings = classic::PCL.Settings;
using ClassicUpdate = classic::PCL.ModLauncherUpdate;
using ModernUpdate = PCL.ModLauncherUpdate;

namespace PCLLF.Native.Facade.Tests;

internal static class DeferredUpdateButtonChecks
{
    internal static void Run(FixtureEnvironment environment) {
        using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
        PCLLF.Native.Facade.Tests.Native.Check(view.FindName("BodyFrame") is System.Windows.Controls.Border,
            "The actual native workbench is missing its body surface.");
        CheckSharedDeferredOffer();
        environment.AssertNoForbiddenIo();
    }

    private static void CheckSharedDeferredOffer() {
        const string ignoredKey = "ToolLauncherUpdateIgnoredTag";
        const string channelKey = "ToolLauncherUpdateChannel";
        const string sourceKey = "ToolLauncherUpdateSource";
        const string ignoredTag = "v90.0.0";
        const string modernTag = "v91.0.0";
        const string classicTag = "v92.0.0";
        IDictionary classicEntries = (IDictionary)Native.Field(typeof(ClassicSettings), "Entries").GetValue(null)!;
        var previousValues = new List<(IDictionary Cache, bool HadValue, object? Previous)>();
        foreach (string key in new[] { ignoredKey, channelKey, sourceKey }) {
            for (int shell = 0; shell < 2; shell++) {
                var entry = shell == 0 ? Native.Entries[key] : classicEntries[key];
                var cache = (IDictionary)Native.Get(entry!, "ValueCache")!;
                SetFixtureValue(cache, key == ignoredKey ? ignoredTag : (object)0);
            }
        }

        try {
            ModernUpdate.ResetDeferredUpdateIndicator();
            var modernCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            var classicCheck = ClassicUpdate.CaptureDeferredUpdateCheck();
            Native.Check(modernCheck == classicCheck, "The two real shells disagree on their deferred-update policy.");
            Native.Check(ModernUpdate.DeferredUpdateTag() == ignoredTag && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "Unchecked state did not fall back to the persisted ignored tag.");

            ClassicUpdate.ClearDeferredUpdate(classicCheck);
            Native.Check(ModernUpdate.DeferredUpdateTag() == "" && ClassicUpdate.DeferredUpdateTag() == "",
                "A fresh checked-no-offer state did not suppress the saved indicator in both shells.");

            var metadata = new JObject { ["tag_name"] = modernTag };
            ModernUpdate.RememberDeferredUpdate(modernCheck, metadata, ModernUpdate.UpdateSource.Cnb);
            metadata["tag_name"] = "changed-after-publication";
            var classicRead = ClassicUpdate.ReadDeferredUpdate();
            Native.Check(ModernUpdate.DeferredUpdateTag() == modernTag && ClassicUpdate.DeferredUpdateTag() == modernTag &&
                classicRead is not null && classicRead.Release["tag_name"]?.ToString() == modernTag &&
                classicRead.Source == (int)ClassicUpdate.UpdateSource.Cnb,
                "Classic lost the release metadata or source deferred by modern.");
            classicRead!.Release["tag_name"] = "changed-after-read";
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Release["tag_name"]?.ToString() == modernTag,
                "Reading an offer allowed one shell to modify the other shell's snapshot.");

            ClassicUpdate.RememberDeferredUpdate(classicCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.DeferredUpdateTag() == classicTag && ModernUpdate.ReadDeferredUpdate() is not null,
                "Modern retained its old offer after classic recorded a newer one.");
            Native.Check(LauncherDeferredUpdateSession.ReadOffer(classicCheck.Policy with { VersionIdentity = "another-build" }) is null,
                "A different build identity reused stale release metadata.");

            SetBoth(sourceKey, (int)ModernUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "A source change reused the old release metadata or overwrote the saved tag.");
            ModernUpdate.RememberDeferredUpdate(modernCheck, new JObject { ["tag_name"] = modernTag }, ModernUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null, "An in-flight result from the old source won after the setting changed.");

            var githubCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            ClassicUpdate.RememberDeferredUpdate(githubCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Source == (int)ModernUpdate.UpdateSource.GitHub, "The preferred source was not retained.");
            SetBoth(channelKey, (int)ModernUpdate.UpdateChannel.StableAndPrerelease);
            Native.Check(ClassicUpdate.ReadDeferredUpdate() is null && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "A channel change retained a checked offer from the prior channel.");

            var previewCheck = ClassicUpdate.CaptureDeferredUpdateCheck();
            ClassicUpdate.ResetDeferredUpdateIndicator();
            ClassicUpdate.RememberDeferredUpdate(previewCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null && ModernUpdate.DeferredUpdateTag() == ignoredTag,
                "A retired check republished its offer after invalidation.");
        }
        finally {
            ModernUpdate.ResetDeferredUpdateIndicator();
            foreach (var (cache, hadValue, previous) in previousValues) {
                if (hadValue) cache[""] = previous;
                else cache.Remove("");
            }
        }

        void SetFixtureValue(IDictionary cache, object value) {
            previousValues.Add((cache, cache.Contains(""), cache[""]));
            cache[""] = value;
        }

        void SetBoth(string key, object value) {
            ((IDictionary)Native.Get(Native.Entries[key]!, "ValueCache")!)[""] = value;
            ((IDictionary)Native.Get(classicEntries[key]!, "ValueCache")!)[""] = value;
        }
    }
}
