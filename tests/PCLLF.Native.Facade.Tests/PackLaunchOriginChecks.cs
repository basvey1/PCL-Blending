using System.Collections;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

// Real Main reports, launch ports and WPF view; no planner or graph implementation
// is copied. Only fixture files are created, and no network or game is started.
internal static class PackLaunchOriginChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string root = Path.Combine(environment.Root, "pack-launch-origin");
        Directory.CreateDirectory(root);
        Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
        string version = Path.Combine(root, "version"), game = Path.Combine(root, "isolated-game"), mods = Path.Combine(game, "mods");
        Directory.CreateDirectory(mods);
        string owner = Jar(mods, "author.jar", "author", "1.0.0", new JObject { ["missing_api"] = ">=1" });
        JObject manifest = Manifest(new JObject {
            ["mods/author.jar"] = new JObject { ["hash"] = Digest(owner), ["identity"] = "modrinth:author-project", ["fileIdentity"] = "modrinth:original-version" },
            ["mods/author-missing.jar"] = new JObject { ["hash"] = "sha1:" + new string('a', 40) }
        });
        WriteManifest(version, manifest);
        PackDependencyOrigin origin = ReadOrigin(version, game);
        Native.Check(origin.IsPack && origin.Complete && origin.NeedsAttention && origin.Files.Any(file => file.Role == PackDependencyFileRole.AuthorMissing),
            "PACK-LAUNCH-01: a missing author file must remain an integrity concern in a complete baseline.");
        Native.Check(Native.Full(origin.VersionFolder) != Native.Full(origin.GameRoot), "PACK-LAUNCH-01-path: fixture did not separate version and actual game directories.");

        object context = Activator.CreateInstance(Native.Type("PCL.ModDependencyInspector+InspectionContext"), true)!;
        Native.Set(context, "MinecraftVersion", "1.20.1"); Native.Set(context, "JavaVersion", "17"); Native.Set(context, "LoaderKnown", true);
        ((IDictionary)Native.Get(context, "LoaderVersions")!).Add("fabricloader", "0.16.14");
        object report = ReadReport(mods, context, origin);
        LegacyLaunchDependencyReport port = ReportPort(mods, report);
        Native.Check(((IList)Native.Get(report, "Issues")!).Count > 0 && !port.HasErrors && !port.NeedsAttention,
            "PACK-LAUNCH-02: the raw graph lost its problem or the author baseline interrupted launch.");
        LegacyLaunchDependencyPlan originalPlan = port.BuildActivation(CancellationToken.None);
        Native.Check(originalPlan.ItemsCount == 0 && originalPlan.EnablesCount == 0,
            "PACK-LAUNCH-03: the original author problem entered a launch repair plan.");

        // Legacy provenance alone should not interrupt launch or permit repairs.
        string completeOwner = Jar(mods, "author.jar", "author", "1.0.0", new JObject());
        manifest["files"]!["mods/author.jar"]!["hash"] = Digest(completeOwner);
        manifest["schema"] = 1; manifest.Remove("complete");
        WriteManifest(version, manifest);
        object legacyReport = ReadReport(mods, context, ReadOrigin(version, game));
        LegacyLaunchDependencyReport legacyPort = ReportPort(mods, legacyReport);
        Native.Check(!legacyPort.HasErrors && !legacyPort.NeedsAttention,
            "PACK-LAUNCH-04: incomplete provenance by itself should not interrupt launch.");
        LegacyLaunchDependencyPlan restricted = legacyPort.BuildAutoFill(CancellationToken.None);
        Native.Check(restricted.ItemsCount == 0 && restricted.EnablesCount == 0,
            "PACK-LAUNCH-04-plan: a legacy origin entered an automatic download or activation plan.");

        // This is the same bridge used by McLaunchDependencyCheck after choice 1.
        // A plan carries no implicit author-replacement consent before invocation.
        object plan = Activator.CreateInstance(Native.Type("PCL.ModDependencyAutoFill+Plan"), true)!;
        Native.Set(plan, "Root", mods); Native.Set(plan, "Report", legacyReport);
        object item = Activator.CreateInstance(Native.Type("PCL.ModDependencyAutoFill+Item"), true)!;
        object candidate = Activator.CreateInstance(typeof(ResourceVersion), true)!;
        Native.Set(candidate, "Display", "2.0.0-test"); Native.Set(candidate, "FileName", "author-2.jar");
        Native.Set(item, "Name", "Author library"); Native.Set(item, "Version", candidate);
        Native.Set(item, "Replacement", new DependencyReplacementData { Source = owner, BeforeHash = Digest(owner), AuthorRelative = "mods/author.jar", ProjectIdentity = "modrinth:author-project" });
        ((IList)Native.Get(plan, "Items")!).Add(item);
        Native.Check(!(bool)Native.Static("PCL.ModDependencyInspector", "CanOfferLaunchRepair", report, port.Source, plan)!,
            "An original baseline error would prevent author replacement, so launch must not offer that repair.");
        LegacyLaunchDependencyPlan replacement = (LegacyLaunchDependencyPlan)Native.Static("PCL.ModLaunch", "DependencyPlan", plan)!;
        Native.Check(!(bool)Native.Get(plan, "AuthorReplacementConfirmed")! && replacement.ActionText.Contains("替换", StringComparison.Ordinal),
            "PACK-LAUNCH-05: a newly presented author candidate was already confirmed or had an ordinary-add caption.");
        FrameworkElement replacementView = View(legacyReport, plan);
        string replacementText = Text(replacementView);
        Native.Check(replacementText.Contains("需确认的作者模组版本替换", StringComparison.Ordinal) && replacementText.Contains("2.0.0-test", StringComparison.Ordinal) &&
            replacementText.Contains("原作者基线保留", StringComparison.Ordinal), "PACK-LAUNCH-05-view: the genuine view hid the replacement version or baseline consequence.");
        replacement.ConfirmAuthorReplacement!.Invoke();
        Native.Check((bool)Native.Get(plan, "AuthorReplacementConfirmed")!, "PACK-LAUNCH-05-confirm: explicit launch confirmation did not reach the actual plan.");
        Render(replacementView, Path.Combine(root, "replacement.png"));
        Native.Check(JObject.Parse(File.ReadAllText(Path.Combine(version, "PCL", "ModpackOrigin.json")))["schema"]!.Value<int>() == 1 &&
            !Directory.Exists(Path.Combine(version, "PCL", "PackUpdateBackups")), "PACK-LAUNCH-readonly: constructing the origin report/view changed the baseline or started a file transaction.");
        ContextReadsRealVersionDirectory(Path.Combine(root, "context"));
        GenuineChanges(Path.Combine(root, "changes"), context);
        Console.WriteLine("PASS pack launch provenance: original findings stay silent, later additions, upgrades and disabled providers appear in the actual launch report and WPF view.");
    }

    private static void ContextReadsRealVersionDirectory(string root)
    {
        string folder = Path.Combine(root, "versions", "fixture");
        Directory.CreateDirectory(Path.Combine(folder, "PCL"));
        File.WriteAllText(Path.Combine(folder, "fixture.json"), new JObject {
            ["id"] = "fixture", ["clientVersion"] = "1.20.1", ["type"] = "release", ["mainClass"] = "fixture.Main",
            ["libraries"] = new JArray(), ["arguments"] = new JObject { ["game"] = new JArray(), ["jvm"] = new JArray() }
        }.ToString());
        File.WriteAllText(Path.Combine(folder, "PCL", "Setup.ini"), "VersionArgumentIndieV2:True\r\n");
        File.WriteAllText(Path.Combine(folder, "PCL", "config.json"), "{\"VersionArgumentIndieV2\":true}");
        ModMinecraft.McInstance instance = new(folder); FileTaskScope.CacheInstance(instance); instance.Load();
        Native.Check(instance.State != ModMinecraft.McInstance.McInstanceState.Error, "PACK-LAUNCH-06-instance: the actual instance fixture is invalid.");
        string mods = Path.Combine(instance.PathIndie, "mods");
        Directory.CreateDirectory(mods);
        string author = Jar(mods, "original.jar", "original", "1.0.0", new JObject { ["original_gap"] = "*" });
        JObject manifest = Manifest(new JObject { ["mods/original.jar"] = new JObject { ["hash"] = Digest(author) } });
        WriteManifest(instance.PathVersion, manifest);
        LegacyLaunchDependencyContext context = (LegacyLaunchDependencyContext)Native.Static("PCL.ModLaunch", "DependencyContext", instance, "17", mods)!;
        LegacyLaunchDependencyReport checkedReport = context.Inspect(CancellationToken.None);
        Native.Check((bool)Native.Get(Native.Get(checkedReport.Source, "Context")!, "IgnoreJavaRequirements")!, "Launch context still checks Java as a mod requirement.");
        Native.Check(!(bool)Native.Get(checkedReport.Source, "OnlineAttempted")!, "An untouched author pack triggered a platform lookup.");
        PackDependencyOrigin origin = (PackDependencyOrigin)Native.Get(checkedReport.Source, "PackOrigin")!;
        Native.Check(origin.IsPack && origin.Complete && !checkedReport.NeedsAttention && !checkedReport.HasErrors &&
            Native.Full(origin.VersionFolder) == Native.Full(instance.PathVersion) && Native.Full(origin.GameRoot) == Native.Full(instance.PathIndie),
            "PACK-LAUNCH-06: the actual context ignored the version origin or inspected another instance's game folder.");
        LegacyLaunchDependencyPlan plan = checkedReport.BuildAutoFill(CancellationToken.None);
        Native.Check(plan.ItemsCount == 0 && plan.EnablesCount == 0,
            "PACK-LAUNCH-06-plan: an untouched pack triggered an automatic repair plan.");
    }

    private static void GenuineChanges(string root, object context)
    {
        string version = Path.Combine(root, "version"), game = Path.Combine(root, "game"), mods = Path.Combine(game, "mods");
        Directory.CreateDirectory(mods);
        string original = Jar(mods, "original-gap.jar", "original_gap_mod", "1.0.0", new JObject { ["original_gap_api"] = "*" });
        string provider = Jar(mods, "provider.jar", "pack_provider", "1.1.0", new JObject());
        string consumer = Jar(mods, "consumer.jar", "pack_consumer", "1.0.0", new JObject { ["pack_provider"] = ">=1.0.0 <2.0.0" });
        string optional = Jar(mods, "optional.jar.disabled", "optional", "1.0.0", new JObject());
        string optionalUser = Jar(mods, "legacy-optional-user.jar", "legacy_optional_user", "1.0.0", new JObject { ["optional"] = "*" });
        WriteManifest(version, Manifest(new JObject {
            ["mods/original-gap.jar"] = new JObject { ["hash"] = Digest(original) },
            ["mods/provider.jar"] = new JObject { ["hash"] = Digest(provider), ["identity"] = "modrinth:pack-provider-project", ["fileIdentity"] = "modrinth:pack-provider-version" },
            ["mods/consumer.jar"] = new JObject { ["hash"] = Digest(consumer) },
            ["mods/optional.jar.disabled"] = new JObject { ["hash"] = Digest(optional) },
            ["mods/legacy-optional-user.jar"] = new JObject { ["hash"] = Digest(optionalUser) }
        }));

        LegacyLaunchDependencyReport Inspect() => ReportPort(mods, ReadReport(mods, context, ReadOrigin(version, game)));
        Native.Check(!Inspect().NeedsAttention, "An authored disabled mod or the original missing declaration paused launch.");
        string extra = Jar(mods, "extra.jar", "extra_mod", "1.0.0", new JObject { ["later_added_api"] = "*" });
        LegacyLaunchDependencyReport addition = Inspect();
        Native.Check(addition.NeedsAttention && addition.HasErrors,
            "A newly added mod's missing dependency did not reach the launch gate.");
        string additionText = Text(View(addition.Source, null));
        Native.Check(additionText.Contains("later_added_api", StringComparison.Ordinal) &&
            !additionText.Contains("original_gap_api", StringComparison.Ordinal) && !additionText.Contains("legacy_optional_user", StringComparison.Ordinal),
            "The actual launch dialog omitted the new issue or leaked an original issue after a mod was added.");
        File.Delete(extra);

        File.Move(provider, provider + ".disabled");
        LegacyLaunchDependencyReport disabled = Inspect();
        string disabledText = Text(View(disabled.Source, null));
        Native.Check(disabled.NeedsAttention && disabled.HasErrors &&
            disabledText.Contains("pack_consumer", StringComparison.Ordinal) && disabledText.Contains("pack_provider", StringComparison.Ordinal) &&
            !disabledText.Contains("original_gap_api", StringComparison.Ordinal) && !disabledText.Contains("legacy_optional_user", StringComparison.Ordinal),
            "Disabling an author provider failed to expose its unchanged consumer's new issue or leaked the original issues.");
        Render(View(disabled.Source, null), Path.Combine(root, "disabled-provider.png"));

        object onlineReport = ReadReport(mods, context, ReadOrigin(version, game));
        AddPlatformRequirements(onlineReport, consumer, provider + ".disabled");
        string onlineText = Text(View(ReportPort(mods, onlineReport).Source, null));
        Native.Check(onlineText.Contains("platform_provider", StringComparison.Ordinal) &&
            !onlineText.Contains("platform_baseline_gap", StringComparison.Ordinal),
            "The dialog did not distinguish a platform requirement broken by disabling a provider from an unchanged platform declaration.");
        File.Move(provider + ".disabled", provider);
        Native.Check(!Inspect().NeedsAttention, "Restoring the original combination left a launch warning.");

        var historyRoot = Native.Property(Native.Type("PCL.EnvironmentHistory"), "TestRoot");
        object? savedHistoryRoot = historyRoot.GetValue(null);
        try {
            historyRoot.SetValue(null, Path.Combine(root, "history"));
            string store = (string)Native.Static("PCL.EnvironmentHistory", "Store", version)!;
            string archive = Path.Combine(store, "objects", Digest(provider)["sha1:".Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            File.Copy(provider, archive);
            Jar(mods, "provider.jar", "pack_provider", "2.0.0", new JObject());
            LegacyLaunchDependencyReport upgrade = Inspect();
            string upgradeText = Text(View(upgrade.Source, null));
            Native.Check(upgrade.HasErrors && upgrade.NeedsAttention && upgradeText.Contains("pack_consumer", StringComparison.Ordinal) &&
                upgradeText.Contains("pack_provider", StringComparison.Ordinal) && !upgradeText.Contains("original_gap_api", StringComparison.Ordinal),
                "Upgrading the author provider did not report the newly incompatible constraint.");
        }
        finally { historyRoot.SetValue(null, savedHistoryRoot); }

        object ordinary = ReadReport(mods, context, ReadOrigin(version, game));
        Native.Set(ordinary, "PackOrigin", null);
        Native.Check(Text(View(ReportPort(mods, ordinary).Source, null)).Contains("original_gap_api", StringComparison.Ordinal),
            "Filtering the pack launch suppressed ordinary instance findings.");
    }

    private static void AddPlatformRequirements(object report, string consumer, string disabledProvider)
    {
        object New(string name) => Activator.CreateInstance(Native.Type("PCL.ModDependencyInspector+" + name), true)!;
        object family = New("OnlineProjectInfo");
        Native.Set(family, "Platform", "Modrinth");
        Native.Set(family, "VersionId", "pack-consumer-version");
        Native.Set(family, "IsExact", true);
        AddRequirement("pack-provider-project", "pack-provider-version", "platform_provider", disabledProvider);
        AddRequirement("baseline-gap-project", "", "platform_baseline_gap", null);
        object file = New("OnlineFileInfo");
        Native.Set(file, "FullPath", consumer);
        Native.Set(file, "Enabled", true);
        Native.Set(file, "IsSupplementTarget", true);
        ((IList)Native.Get(file, "Matches")!).Add(family);
        ((IList)Native.Get(report, "OnlineFiles")!).Add(file);

        void AddRequirement(string project, string version, string display, string? provider)
        {
            object dependency = New("OnlineDependency");
            Native.Set(dependency, "Platform", "Modrinth");
            Native.Set(dependency, "ProjectId", project);
            Native.Set(dependency, "VersionId", version);
            Native.Set(dependency, "ProjectName", display);
            Native.Set(dependency, "Kind", "required");
            if (provider is not null) {
                ((IList)Native.Get(dependency, "ProjectPaths")!).Add(provider);
                ((IList)Native.Get(dependency, "MatchedPaths")!).Add(provider);
            }
            ((IList)Native.Get(family, "Dependencies")!).Add(dependency);
        }
    }

    private static object ReadReport(string mods, object context, PackDependencyOrigin origin)
    {
        object report = Native.Static("PCL.ModDependencyInspector", "ScanRaw", mods, context, CancellationToken.None, true)!;
        Native.Set(report, "PackOrigin", origin);
        return report;
    }

    private static LegacyLaunchDependencyReport ReportPort(string mods, object report) =>
        (LegacyLaunchDependencyReport)Native.Static("PCL.ModLaunch", "DependencyReport", mods, report, CancellationToken.None)!;
    private static FrameworkElement View(object report, object? plan)
    {
        Type type = Native.Type("PCL.GlassModDependencyCheckView");
        return (FrameworkElement)Activator.CreateInstance(type, Native.Flags, null, new object?[] { "启动前模组检查", report, plan }, null)!;
    }
    private static string Text(FrameworkElement root)
    {
        // ScrollViewer applies its template during layout. Looking only at the
        // unmeasured visual tree would omit the actual confirmation groups.
        root.Measure(new Size(740, 500)); root.Arrange(new Rect(0, 0, 740, 500)); root.UpdateLayout();
        return string.Join("\n", Descendants(root).OfType<TextBlock>().Select(block => block.Text)
            .Concat(Descendants(root).OfType<TextBlock>().Select(hint => hint.Text)));
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (DependencyObject child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static void Render(FrameworkElement view, string file)
    {
        view.Measure(new Size(740, 500)); view.Arrange(new Rect(0, 0, 740, 500)); view.UpdateLayout();
        RenderTargetBitmap image = new(740, 500, 96, 96, PixelFormats.Pbgra32); image.Render(view);
        PngBitmapEncoder png = new(); png.Frames.Add(BitmapFrame.Create(image));
        using FileStream output = File.Create(file); png.Save(output);
    }
    private static JObject Manifest(JObject files) => new() {
        ["schema"] = 2, ["complete"] = true, ["name"] = "Fixture pack", ["version"] = "1", ["minecraft"] = "1.20.1",
        ["loaders"] = new JObject { ["Fabric"] = "0.16.14" }, ["files"] = files
    };
    private static void WriteManifest(string version, JObject manifest)
    {
        Directory.CreateDirectory(Path.Combine(version, "PCL"));
        File.WriteAllText(Path.Combine(version, "PCL", "ModpackOrigin.json"), manifest.ToString());
    }
    private static PackDependencyOrigin ReadOrigin(string version, string game) => PackDependencyOrigin.Read(version, game, false,
        path => (JObject?)Native.Static("PCL.ModpackUpdate", "ReadManifest", path),
        (path, algorithm, token) => (string?)Native.Static("PCL.ModpackUpdate", "DigestForInspection", path, algorithm, token));
    private static string Digest(string path) => "sha1:" + Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static string Jar(string mods, string name, string id, string version, JObject dependencies)
    {
        string path = Path.Combine(mods, name);
        using FileStream output = File.Create(path); using ZipArchive archive = new(output, ZipArchiveMode.Create);
        using StreamWriter writer = new(archive.CreateEntry("fabric.mod.json").Open(), new UTF8Encoding(false));
        writer.Write(new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = version, ["name"] = id, ["depends"] = dependencies }.ToString());
        return path;
    }
}
