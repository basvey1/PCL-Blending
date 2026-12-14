extern alias classic;
using System.Runtime.CompilerServices;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellInstanceSelectionChecks {
    internal static void Run(FixtureEnvironment environment) {
        string folder = Path.Combine(environment.Data, "shell-selected-instance");
        foreach (string name in new[] { "1.20.1", "1.21.1" }) {
            string instance = Path.Combine(folder, "versions", name);
            Directory.CreateDirectory(Path.Combine(instance, "PCL"));
            File.WriteAllText(Path.Combine(instance, name + ".json"),
                $$"""{"id":"{{name}}","type":"release","mainClass":"fixture.Main","libraries":[]}""");
            File.WriteAllText(Path.Combine(instance, "PCL", "Setup.ini"), $"VersionVanillaName:{name}\n");
        }

        var runtime = LauncherApplicationServices.SelectionOwner.Runtime;
        string? previousFolder = runtime.FolderCache;
        bool previousPackMode = Settings.Get<bool>("LivingModpackMode");
        string ini = Path.Combine(folder, "PCL.ini");
        try {
            Native.Cache("LivingModpackMode", false);
            runtime.FolderCache = folder + Path.DirectorySeparatorChar;
            var classicPage = RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.PageLaunchLeft));
            var classicHost = Native.Call(classicPage.GetType(), "CreateHost", classicPage)!;
            var readClassic = (Func<string, string>)Native.Get(classicHost, "ReadIniVersion")!;
            ModBase.WriteIni(ini, "Version", "1.20.1");
            Native.Check(LauncherStartupSelection.Resolve(checkStartupPack: false)?.Name == "1.20.1" &&
                readClassic(ini) == "1.20.1", "Both startup entry points should open the first selected instance.");

            classic::PCL.ModBase.WriteIni(ini, "Version", "1.21.1");
            Native.Check(LauncherStartupSelection.Resolve(checkStartupPack: false)?.Name == "1.21.1",
                "The modern launcher restored its old selection after writing a different instance from classic.");

            ModBase.WriteIni(ini, "Version", "1.20.1");
            Native.Check(readClassic(ini) == "1.20.1", "Classic restored an old selection after a modern change.");
            environment.AssertNoForbiddenIo();
        } finally {
            runtime.FolderCache = previousFolder;
            Native.Cache("LivingModpackMode", previousPackMode);
            ModBase.IniClearCache(ini);
            classic::PCL.ModBase.IniClearCache(ini);
        }
    }
}
