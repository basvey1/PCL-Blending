extern alias classic;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLCS.Startup;
using PCLLF.Presentation.Controls;
using PCLLF.Presentation.Foundation;
using PCLLF.Presentation.Windowing;
using Application = System.Windows.Application;
using MainHost = PCLLF.Presentation.Windowing.LegacyMainWindowHost<PCL.FormMain.PageStackData, PCL.ModMinecraft.McInstance, PCL.ModAnimation.AniData>;

namespace PCLLF.Native.Facade.Tests;

// Genuine Main BAML, typed title events, resource rows, matcher callbacks and routing.
// These are hosted component checks, separate from the genuine product cold entry.
internal static partial class ModFavoriteChecks {
    private static int Pending => (int)Native.Property(Native.Type("PCL.ResourceFavorites"), "PendingCount").GetValue(null)!;

    internal static void CrossShell(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        var modern = typeof(ResourceFavorites);
        var classic = typeof(classic::PCL.PageFavorites).Assembly.GetType("PCL.ResourceFavorites", throwOnError: true)!;
        var classicStore = (ResourceFavoriteStore)Native.Property(classic, "Store").GetValue(null)!;
        Native.Check(ReferenceEquals(scope.Store, classicStore), "The two frontend assemblies use different favorite snapshots.");

        var project = Project("AcrossShells");
        var classicToggle = Native.Method(classic, "Toggle");
        var classicProject = Activator.CreateInstance(classicToggle.GetParameters()[0].ParameterType, project.ToJson())!;
        bool ClassicHasFavorite() => (bool)Native.Method(classic, "IsFavorite").Invoke(null, [classicProject])!;
        void AssertIdle() => Wait(() => Pending == 0 && (int)Native.Property(classic, "PendingCount").GetValue(null)! == 0);

        var modernRow = new Border();
        var classicRow = new Border();
        int modernEvents = 0, classicEvents = 0;
        Native.Method(modern, "Observe").Invoke(null, [modernRow, (EventHandler<EventArgs>)((_, _) => modernEvents++)]);
        Native.Method(classic, "Observe").Invoke(null, [classicRow, (EventHandler<EventArgs>)((_, _) => classicEvents++)]);
        scope.Observe(modernRow);
        scope.Observe(classicRow);
        int before = classicEvents;

        Directory.CreateDirectory(Path.GetDirectoryName(scope.File)!);
        using (var held = new FileStream(scope.File + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
            ResourceFavorites.Toggle(project);
            Native.Check((bool)Native.Method(classic, "IsBusy").Invoke(null, [classicProject])!,
                "The classic row did not see the pending modern favorite.");
            classicToggle.Invoke(null, [classicProject, null]);
            Native.Check(Pending == 1, "Switching frontends admitted a duplicate toggle.");
        }
        AssertIdle();
        Native.Check(ClassicHasFavorite() && classicEvents > before && classicStore.Snapshot.Count == 1,
            "The classic frontend missed a favorite added by modern.");

        before = modernEvents;
        classicToggle.Invoke(null, [classicProject, null]);
        AssertIdle();
        Native.Check(!ResourceFavorites.IsFavorite(project) && modernEvents > before && scope.Store.Snapshot.Count == 0,
            "The modern frontend missed a favorite removed by classic.");

        var external = new ResourceFavoriteStore(scope.File);
        Native.Check(external.TryToggle(ResourceFavorite.FromMetadata(project.ToJson(), DateTime.UtcNow), out bool saved, out _) && saved,
            "The external writer fixture could not update favorites.");
        before = modernEvents;
        Native.Check(classicStore.Reload() && ResourceFavorites.IsFavorite(project) && modernEvents > before,
            "Reloading favorites from classic did not publish the new snapshot to modern.");
        environment.AssertNoForbiddenIo();
    }

    internal static void Run(FixtureEnvironment environment) {
        using Scope scope = new(environment);
        LocalRows(scope);
        ResourceRows(scope);
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS native resource favorites: original PageResource search/result/paging BAML, default online-controller host contract, native search/Enter/reset/source/tag/exact-version/loader/category combinations and last-item pagination; zero remote request callbacks and an unstarted favorites search loader; project identity, online/detail/local stars, cache metadata, writer heartbeat/failure/corruption and minimum-window/theme policies. Hosted component, not product cold entry.");
    }

    internal static void Batch(FixtureEnvironment environment) {
        BatchCompatibleFiles();
        BatchSelectionPaging();
        BatchPickerDuringScan(environment);
        BatchInstalledCompatibility(environment);
        ReadOnlyDeclarationRanges();
        DownloadCompatibilityControls();
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS favorite batch selection across pages and exact compatible release selection.");
    }

    private static void BatchPickerDuringScan(FixtureEnvironment environment) {
        var previous = ModMinecraft.McInstanceListLoader;
        var instances = ModMinecraft.McInstanceList;
        var selection = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
        var selected = selection.GetValue(null);
        var resources = Application.Current.Resources;
        var current = BackupResourceChecks.Instance(Path.Combine(environment.Data, "picker", "current"));
        var other = BackupResourceChecks.Instance(Path.Combine(environment.Data, "picker", "other"));
        foreach (var item in new[] { current, other }) {
            item.IsLoaded = true;
            item.Version = new McVersion("1.21.1", true);
            item.Version.ModLoaderVersions[ModLoaders.Fabric] = "0.16.1";
        }
        var scan = new ModLoader.LoaderTask<string, int>("Held instance scan", _ => throw new Exception("Restarted the instance scan"));
        GlassFavoriteBatchView? picker = null;
        try {
            selection.SetValue(null, current);
            ModMinecraft.McInstanceList = new() { [ModMinecraft.McInstanceCardType.API] = [current, other, other] };
            ModMinecraft.McInstanceListLoader = scan;
            scan.State = ModBase.LoadState.Loading;
            var entry = ResourceFavorite.FromMetadata(Project("BatchPicker").ToJson(), DateTime.UtcNow);
            picker = new GlassFavoriteBatchView([entry], ResourceTypes.Mod);
            var panel = (Grid)Native.Get(picker, "_pickPage")!;
            var list = (StackPanel)Native.Get(picker, "_instances")!;
            Native.Check(!picker.CanConfirm && panel.Children[0] is StackPanel loading &&
                loading.Children[0] is PCLLF.Wpf.Glass.BlockCurveLoader, "Missing loading icon before the instance scan.");
            var watch = Stopwatch.StartNew();
            picker.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            VisualAssetChecks.Pump(() => picker.CanConfirm, "current target selectable during instance scan", 3500);
            long modernMs = watch.ElapsedMilliseconds;
            Native.Check(scan.State == ModBase.LoadState.Loading && list.Children.Count == 1 &&
                ReferenceEquals(Native.Get(picker, "_target"), current), "Picker waited for or restarted the full list.");
            scan.State = ModBase.LoadState.Finished;
            VisualAssetChecks.Pump(() => list.Children.Count == 2, "append instances", 3500);
            Native.Check(ReferenceEquals(Native.Get(picker, "_target"), current), "Late results displaced the selection.");
            picker.Close();
            var canceled = new GlassFavoriteBatchView([entry], ResourceTypes.Mod);
            canceled.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            canceled.Close();
            VisualAssetChecks.Drain();
            Native.Check(!canceled.CanConfirm, "Canceled instance scan reopened the picker.");
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var classicPicker = new classic::PCL.ClassicFavoriteTargetView(ResourceTypes.Mod, null, null);
            Native.Check(!classicPicker.CanConfirm && classicPicker.Children[0] is classic::PCL.MyLoading,
                "Classic batch download did not show the loading state.");
            classicPicker.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            classicPicker.Stop();
            VisualAssetChecks.Drain();
            Native.Check(!classicPicker.CanConfirm, "Classic picker ran after cancellation.");
            var oldLoader = classic::PCL.ModMinecraft.McInstanceListLoader;
            var classicScan = new classic::PCL.ModLoader.LoaderTask<string, int>("Held classic scan", _ => throw new Exception("Restarted the classic instance scan"));
            var preferred = new classic::PCL.ModMinecraft.McInstance(current.PathVersion) { IsLoaded = true, Version = current.Version };
            var first = new classic::PCL.ClassicFavoriteTargetView(ResourceTypes.Mod, preferred, null);
            try {
                classic::PCL.ModMinecraft.McInstanceListLoader = classicScan;
                classicScan.State = classic::PCL.ModBase.LoadState.Loading;
                watch.Restart();
                first.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                VisualAssetChecks.Pump(() => first.CanConfirm, "classic current target selectable during instance scan", 3500);
                Native.Check(ReferenceEquals(first.Selected, preferred) && classicScan.State == classic::PCL.ModBase.LoadState.Loading,
                    "Classic picker waited on a held scan or lost the preferred target.");
                Console.WriteLine($"DIAG held scan, Loaded to current target ready: modern {modernMs} ms, classic {watch.ElapsedMilliseconds} ms.");
            } finally {
                first.Stop();
                classicScan.State = classic::PCL.ModBase.LoadState.Finished;
                classic::PCL.ModMinecraft.McInstanceListLoader = oldLoader;
            }
            Console.WriteLine("PASS current instance selectable before held scan completes, deduplication and both shell loading states.");
        } finally {
            picker?.Close();
            Application.Current.Resources = resources;
            ModMinecraft.McInstanceListLoader = previous;
            ModMinecraft.McInstanceList = instances;
            selection.SetValue(null, selected);
        }
    }

    private static void DownloadCompatibilityControls() {
        const string key = "ToolDownloadModCompatibility";
        object previous = Settings.Get(key);
        var resources = Application.Current.Resources;
        try {
            var modern = new PageSetupSystem();
            modern.ShowSection(FormMain.PageSubType.SetupDownload);
            var modernCheck = (CheckBox)modern.FindName("CheckModDownloadCompatibility");
            Native.Check(SettingService.GetKey(modernCheck) == key, "The workbench switch uses a different setting.");
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var classicPage = new classic::PCL.PageSetupSystem();
            classicPage.ShowSection(classic::PCL.FormMain.PageSubType.SetupDownload);
            var classicCheck = (classic::PCL.MyCheckBox)classicPage.FindName("CheckModDownloadCompatibility");
            Native.Check(classic::PCL.SettingService.GetKey(classicCheck) == key, "The classic switch uses a different setting.");
            Application.Current.Resources = resources;
            foreach (bool enabled in new[] { false, true }) {
                Settings.Set(key, enabled);
                SettingService.RefreshSettings(modernCheck);
                Native.Check(modernCheck.IsChecked == enabled && ModDownloadCompatibility.Enabled == enabled,
                    "The download compatibility preference did not reach the switch and the download path.");
            }
        } finally {
            Application.Current.Resources = resources;
            Settings.Set(key, previous);
        }
    }

    private static void BatchInstalledCompatibility(FixtureEnvironment environment) {
        string mods = Path.Combine(environment.Data, "favorite-compatibility", "mods");
        Directory.CreateDirectory(mods);
        var context = new ModDependencyInspector.InspectionContext { MinecraftVersion = "1.21.1", LoaderKnown = true };
        context.LoaderVersions["fabricloader"] = "0.16.10";
        Write("renamed.jar", "local_addon", breaks: new JObject { ["blocked"] = "*" });
        Write("disabled.jar.disabled", "disabled_addon");
        Write("old.jar", "older_mod");
        Write("base.jar", "base_lib");
        Write("base-user.jar", "base_user", depends: new JObject { ["base_lib"] = "<2.0.0" });
        Write("preexisting.jar", "preexisting", depends: new JObject { ["already_missing"] = "*" });

        var blocked = Selection("blocked");
        var reverse = Selection("reverse");
        var disabled = Selection("can_install");
        var permittedUpdate = Selection("older_mod");
        var incompatibleUpdate = Selection("base_lib");
        var pair = Selection("first_in_pair");
        var later = Selection("second_in_pair");
        var library = Selection("unsafe_lib");
        var dependent = Selection("needs_lib");
        var dependencyPlan = new ModDownloadDependencyPlan<ResourceVersion>();
        dependencyPlan.Dependencies.Add(new() { Project = library.Project, Version = library.Version, ProjectId = library.Project.Id! });
        dependent = dependent with { Plan = dependencyPlan };

        var accepted = new List<FavoriteModBatch.ModSelection> { blocked, reverse, disabled, permittedUpdate, incompatibleUpdate, pair, later, dependent };
        var check = new ModDownloadCompatibility(mods, ModDependencyInspector.InspectForImpact(mods, context), default);
        var declarations = new Dictionary<string, ModDependencyInspector.InspectionReport?>(StringComparer.Ordinal);
        Add(blocked);
        Add(reverse, breaks: new JObject { ["local_addon"] = "*" });
        Add(disabled, breaks: new JObject { ["disabled_addon"] = "*" });
        Add(permittedUpdate, "2.0.0");
        Add(incompatibleUpdate, "2.0.0");
        Add(pair);
        Add(later, breaks: new JObject { ["first_in_pair"] = "*" });
        Add(library, breaks: new JObject { ["local_addon"] = "*" });
        Add(dependent, depends: new JObject { ["unsafe_lib"] = "*" });

        var skips = FavoriteModBatch.RemoveConflicts(accepted, check, declarations, mods, default, allowMissingForNew: false);
        Native.Check(accepted.Select(item => item.Project.Id).SequenceEqual(new[] { "can_install", "older_mod", "first_in_pair" }),
            "Batch accepted a conflict, blocked an unrelated project, or failed to model a same-ID replacement.");
        Native.Check(skips.All(skip => skip.Conflict) &&
            skips.Select(skip => skip.Project.Id).ToHashSet().SetEquals(new[] { "blocked", "reverse", "base_lib", "second_in_pair", "needs_lib" }) &&
            skips.Single(skip => skip.Project.Id == "needs_lib").Reason.Contains("unsafe_lib", StringComparison.Ordinal),
            "A newly introduced conflict lacked its affected favorite or prerequisite reason.");
        Native.Check(FavoriteModBatch.DownloadsFor(accepted, mods, out _).Length == 3 && Directory.GetFiles(mods).Length == 6,
            "Batch still planned the skipped prerequisites or touched the instance during review.");

        object oldPreference = Settings.Get(ModDownloadCompatibility.SettingKey);
        try {
            Settings.Set(ModDownloadCompatibility.SettingKey, false);
            var withoutCheck = new FavoriteBatchPreview {
                Target = new ModMinecraft.McInstance(Path.GetDirectoryName(mods)), Type = ResourceTypes.Mod,
                Game = "1.21.1", Loaders = ModLoaders.Fabric, Folder = mods
            };
            FavoriteModBatch.ApplyCompatibility(withoutCheck, [blocked, disabled], checkDependencies: false, default,
                () => throw new InvalidOperationException("Disabled compatibility still entered the local graph check."));
            Native.Check(withoutCheck.Mods.Select(item => item.Project.Id).SequenceEqual(new[] { "blocked", "can_install" }) &&
                withoutCheck.Skipped.Count == 0 && withoutCheck.CompatibilityNote is null && withoutCheck.VerifyMods is null,
                "Turning off Mod compatibility still filtered local conflicts or queued post-download verification.");
        } finally { Settings.Set(ModDownloadCompatibility.SettingKey, oldPreference); }

        var late = Selection("unverified");
        var remaining = new List<FavoriteModBatch.ModSelection> { late, disabled };
        var proposed = FavoriteModBatch.DownloadsFor(remaining, mods, out _);
        declarations[late.Key] = null;
        Native.Check(check.FindConflict(proposed, declarations, default) is null, "An unavailable range was falsely reported as a known conflict.");
        string staged = Path.Combine(environment.Data, "previewed-file.jar");
        System.IO.File.WriteAllBytes(staged, Archive("unverified", "1.0.0", breaks: new JObject { ["local_addon"] = "*" }));
        var report = check.ReadDownloaded([new(proposed[0], staged)], default);
        declarations[late.Key] = report[late.Key];
        Native.Check(check.FindConflict(proposed, declarations, default, downloaded: true) is { } after &&
            after.Files.Single().Project.Id == "unverified", "Staged review failed to catch a conflict absent from the remote declaration preview.");
        Console.WriteLine("PASS favorite compatibility: enabled local Mods, bidirectional conflicts, upgrades, disabled files, batch peers and staged fallback.");

        FavoriteModBatch.ModSelection Selection(string id) => new(Project(id), new ResourceVersion {
            Id = id + "-version", ProjectId = id, FileName = id + ".jar"
        }, null);

        void Write(string name, string id, JObject? depends = null, JObject? breaks = null) =>
            System.IO.File.WriteAllBytes(Path.Combine(mods, name), Archive(id, "1.0.0", depends, breaks));

        void Add(FavoriteModBatch.ModSelection item, string version = "1.0.0", JObject? depends = null, JObject? breaks = null) {
            using var stream = new MemoryStream(Archive(item.Project.Id!, version, depends, breaks));
            declarations.Add(item.Key, ModDependencyInspector.ReadArchiveDeclarations(stream, Path.Combine(mods, item.Version.FileName!), context, default));
        }
    }

    private static byte[] Archive(string id, string version, JObject? depends = null, JObject? breaks = null, bool payload = false) {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true)) {
            using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) {
                var metadata = new JObject { ["schemaVersion"] = 1, ["id"] = id, ["name"] = id, ["version"] = version };
                if (depends is not null) metadata["depends"] = depends;
                if (breaks is not null) metadata["breaks"] = breaks;
                writer.Write(metadata.ToString());
            }
            if (payload) {
                using var unused = zip.CreateEntry("assets/fixture/payload.dat", CompressionLevel.NoCompression).Open();
                unused.Write(new byte[512 * 1024]);
            }
        }
        return bytes.ToArray();
    }

    private static void ReadOnlyDeclarationRanges() {
        byte[] bytes = Archive("range_mod", "1.0.0", payload: true);
        CheckRanges(bytes, delayed: false);
        CheckRanges(bytes, delayed: true);
    }

    private static void CheckRanges(byte[] bytes, bool delayed) {
        using var handler = new ArchiveRanges(bytes, delayed);
        using var client = new HttpClient(handler);
        var constructor = typeof(ModArchiveRangeStream).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            [typeof(HttpClient), typeof(string), typeof(long), typeof(CancellationToken)], null)!;
        using var stream = (Stream)constructor.Invoke([client, "https://cdn.modrinth.com/data/range_mod.jar", (long)bytes.Length, CancellationToken.None]);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var reader = new StreamReader(archive.GetEntry("fabric.mod.json")!.Open());
        Native.Check(reader.ReadToEnd().Contains("range_mod", StringComparison.Ordinal) && handler.Requests >= 2 &&
            handler.BytesRead <= 3 * 32 * 1024, $"Reading Mod metadata fetched {handler.BytesRead} bytes including unrelated payload.");
    }

    private sealed class DelayedRange(byte[] data, int offset, int count) : MemoryStream(data, offset, count, false) {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) {
            // HTTP headers can arrive before the body, and the first read can be short.
            await Task.Delay(10, token).ConfigureAwait(false);
            return Read(buffer.Span[..Math.Min(buffer.Length, 8192)]);
        }
    }

    private sealed class ArchiveRanges(byte[] archive, bool delayed) : HttpMessageHandler {
        internal int Requests, BytesRead;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var range = request.Headers.Range!.Ranges.Single();
            int start = (int)range.From!.Value, end = (int)range.To!.Value;
            Native.Check(Requests == 0 || request.Headers.IfMatch.Single().Tag == "\"unchanged\"", "Subsequent range did not pin the archive validator.");
            Requests++;
            BytesRead += end - start + 1;
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) {
                Content = delayed ? new StreamContent(new DelayedRange(archive, start, end - start + 1))
                    : new ByteArrayContent(archive, start, end - start + 1)
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"unchanged\"");
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, archive.Length);
            return Task.FromResult(response);
        }
    }

    private static void BatchCompatibleFiles() {
        const string game = "1.21.1", projectId = "ModBatch1";
        var identity = new ResourceFavoriteIdentity(ResourcePlatforms.Modrinth, projectId);
        var newest = VersionFor("latest.jar", 2);
        var older = VersionFor("older.jar", 1);
        var beta = VersionFor("beta.jar", 3);
        beta.ReleaseType = ResourceVersion.ReleaseTypes.Beta;

        var wrongGame = VersionFor("wrong-game.jar", 4);
        wrongGame.ExactGameVersions = ["1.21.2"]; // The display/normalized game list still contains 1.21.1.
        var wrongLoader = VersionFor("wrong-loader.jar", 4);
        wrongLoader.ModLoaders = ModLoaders.Forge;
        var wrongProject = VersionFor("wrong-project.jar", 4);
        wrongProject.ProjectId = "OtherMod";
        var wrongType = VersionFor("wrong-type.jar", 4);
        wrongType.ResourceType = ResourceTypes.ResourcePack;
        var unsafeName = VersionFor("../outside.jar", 4);
        var wrongExtension = VersionFor("resource.zip", 4);
        var unavailable = VersionFor("unavailable.jar", 4);
        unavailable.DownloadUrls = null;
        var missingUrls = VersionFor("no-urls.jar", 4);
        missingUrls.DownloadUrls = [];
        var noVersionId = VersionFor("no-id.jar", 4);
        noVersionId.Id = "";
        ResourceVersion[] incompatible = [wrongGame, wrongLoader, wrongProject, wrongType, unsafeName, wrongExtension, unavailable, missingUrls, noVersionId];

        ResourceVersion? SelectFile(params ResourceVersion[] files) => FavoriteModBatch.CompatibleFile(files, identity, game, ModLoaders.Fabric);
        Native.Check(SelectFile(incompatible) is null, "Batch downloads admitted a wrong game, loader, project, resource type, unsafe path or unavailable file.");
        Native.Check(ReferenceEquals(SelectFile([.. incompatible, older, beta, newest]), newest),
            "The batch picker did not prefer the newest compatible release over a newer beta.");
        Native.Check(ReferenceEquals(SelectFile(beta), beta), "A compatible beta should remain available when the project has no matching release.");
        var cached = VersionFor("cached.jar", 1);
        cached.ExactGameVersions = null;
        Native.Check(ReferenceEquals(SelectFile(cached), cached), "A cached version without a separate exact list could not use its declared game versions.");

        ResourceVersion VersionFor(string name, int day) => new() {
            Id = name,
            FileName = name, DownloadUrls = ["https://cdn.modrinth.com/data/" + projectId + "/version/file.jar"],
            ResourceType = ResourceTypes.Mod, ModLoaders = ModLoaders.Fabric, ProjectId = projectId,
            GameVersions = [game], ExactGameVersions = [game], ReleaseType = ResourceVersion.ReleaseTypes.Release,
            ReleaseDate = new DateTime(2026, 1, day)
        };
    }

    private static void BatchSelectionPaging() {
        using var page = new GlassResourceBrowserPage(null!, null);
        var entries = Enumerable.Range(0, 43).Select(index => ResourceFavorite.FromMetadata(
            Project("Batch" + index, type: index == 0 ? ResourceTypes.Shader : ResourceTypes.Mod).ToJson(), DateTime.UtcNow)).ToArray();
        Native.Set(page, "_active", true);
        Native.Set(page, "_category", (ResourceTypes?)ResourceTypes.Mod);
        Native.Set(page, "_favoritesPerPage", 40);
        Native.Set(page, "_favorites", entries);
        var type = typeof(GlassResourceBrowserPage);
        Native.Call(type, "PresentFavorites", page);
        Button Action(string field) => (Button)Native.Get(page, field)!;
        void Press(string field) => Action(field).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var selected = (HashSet<ResourceFavoriteIdentity>)Native.Get(page, "_selectedFavorites")!;
        Native.Check(Action("_selectFavoritePage").IsEnabled && !Action("_downloadFavorites").IsEnabled,
            "The favorites batch selection was unavailable or a batch action was enabled without a selection.");
        Press("_selectFavoritePage");
        Native.Check(selected.Count == 39 && !selected.Contains(entries[0].Identity) && !selected.Contains(entries[40].Identity),
            "Selecting a favorites page included a shader or a Mod off the current page.");
        Native.Call(type, "ChangePage", page, 1);
        Press("_selectFavoritePage");
        Native.Check(selected.Count == 42 && Action("_downloadFavorites").IsEnabled && Action("_removeFavorites").IsEnabled,
            "Switching pages lost selected favorites or failed to enable the batch actions.");
        Press("_clearFavoriteSelection");
        Native.Check(selected.Count == 0 && !Action("_downloadFavorites").IsEnabled && !Action("_removeFavorites").IsEnabled,
            "Clearing the selection left a batch action enabled.");
    }

    private static void LocalRows(Scope s) {
        string firstRoot = Path.Combine(s.Root, "instance-a");
        s.Legacy = Path.Combine(firstRoot, "PCL", "Setup.ini"); Directory.CreateDirectory(Path.GetDirectoryName(s.Legacy)!);
        File.WriteAllText(s.Legacy, "UiModFavorite:Alpha.jar|Beta.jar\r\nKeep:保留\r\n"); s.LegacyBytes = File.ReadAllBytes(s.Legacy);
        var owner = new ModMinecraft.McInstance(firstRoot); LauncherInstanceContext.Instance = owner;
        Native.Check(owner.Config.ContextStamp.Kind == MmcConfigurationContextKind.Unmanaged, "The ordinary favorite fixture must exist before its provider attaches.");
        LocalResourceFile a = s.Mod("Alpha-v1.jar"), b = s.Mod("Alpha-v2.jar.disabled"), unknown = s.Mod("Unknown.jar");
        a.Project = Project("AbCd1234"); b.Project = Project("AbCd1234");
        var page = new PageInstanceMod(); ModMain.FrmInstanceMod = page;
        object controller = Native.Get(page, "Native")!, host = Native.Get(controller, "host")!;
        Native.Set(host, "Output", new Func<List<LocalResourceFile>>(() => new() { a, b, unknown }));
        Native.Set(host, "Instance", new Func<ModMinecraft.McInstance?>(() => null)); // Unrelated dependency inspection has its own family.
        Native.Call(controller.GetType(), "LoadUI", controller);
        Native.Check(page.ModItems.Count == 3 && page.FindName("BtnFilterFavorite") is null && Part<Panel>(page, "PanFilter").Children.Count == 5, "Original local filters or the new duplicate filter/rows changed");
        Native.Call(controller.GetType(),"FilterChanged",controller,4);
        Native.Check(Part<ItemsControl>(page,"PanList").Items.Count==2,"Exact same-project duplicates were not grouped in the native page.");
        Native.Call(controller.GetType(),"FilterChanged",controller,0);
        GlassLocalModRow first = page.ModItems[a.StorageKey], second = page.ModItems[b.StorageKey], unmapped = page.ModItems[unknown.StorageKey];
        foreach (GlassLocalModRow row in page.ModItems.Values) { row.Refresh(); s.Observe(row); }
        s.LocalStar = LocalFavorite(first); s.OtherStar = LocalFavorite(second);
        Native.Check(s.LocalStar.Visibility == Visibility.Visible && LocalFavorite(unmapped).Visibility == Visibility.Collapsed, "Unmatched local mod exposes favorites");
        CheckLocalActionLayout(first, unmapped);
        Click(LocalFavorite(unmapped)); Native.Check(!File.Exists(s.File), "Unmatched file became a project favorite");
        int serial = Serial(); s.EmptyIcon = LocalIcon(s.LocalStar); Click(s.LocalStar);
        Native.Check(s.Store.Snapshot.Count == 1 && LocalIcon(s.LocalStar) != s.EmptyIcon && LocalIcon(s.OtherStar) == LocalIcon(s.LocalStar), "Different local files/versions created separate favorites");
        SaveLocalActionProof(first, "local-mod-favorite-saved.png");
        var snapshot = s.Store.Snapshot;
        for (int i = 0; i < 5000; i++) Native.Check(s.Store.Contains(snapshot[0].Identity) && ReferenceEquals(snapshot, s.Store.Snapshot), "Read reparsed the store");
        string secondRoot = Path.Combine(s.Root, "instance-b"); Directory.CreateDirectory(secondRoot);
        LauncherInstanceContext.Instance = new ModMinecraft.McInstance(secondRoot); second.Refresh();
        Native.Check(LocalIcon(s.OtherStar) == LocalIcon(s.LocalStar), "Favorites were instance-scoped"); LauncherInstanceContext.Instance = owner;
        unknown.Project = RichProject("Other123", ResourcePlatforms.Modrinth, "Local cache fixture", "fixture", Array.Empty<string>(), ModLoaders.None);
        unknown.ProjectVersion = Version("LocalFileVersion"); unknown.ProjectVersion.GameVersions = new List<string> { "1.20.1" };
        Wait(() => LocalFavorite(unmapped).Visibility == Visibility.Visible);
        Native.Check(Grid.GetColumn(LocalFavorite(unmapped)) == 3, "A late platform match failed to reserve its independent favorite action.");
        Click(LocalFavorite(unmapped));
        var localMetadata = s.Store.Snapshot.Single(entry => entry.Identity.ProjectId == "Other123");
        Native.Check(localMetadata.KnownGameVersions.SequenceEqual(new[] { "1.20.1" }) && localMetadata.ModLoaders == ModLoaders.Fabric, "Trusted local platform version metadata was not retained as project compatibility");
        Click(LocalFavorite(unmapped));
        Native.Check(Serial() == serial && ReferenceEquals(page.ModItems[a.StorageKey], first), "Favorite/matcher rebuilt local rows");
        var online = new GlassResourceProjectRow(a.Project, new GlassPageResources(page), true, true, null);
        s.Observe(online);
        var star = (Button)Native.Get(online, "_favorite")!;
        Click(star);
        Native.Check(s.Store.Snapshot.Count == 0 && LocalIcon(s.LocalStar) == s.EmptyIcon && LocalIcon(s.OtherStar) == s.EmptyIcon,
            "Native cloud removal did not synchronize both local files.");
        Click(star);
        // Holding the cross-process writer lock must leave the dispatcher responsive.
        using (var held = new FileStream(s.File + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
            SendClick(s.OtherStar); bool heartbeat = false;
            Application.Current.Dispatcher.BeginInvoke(new Action(() => heartbeat = true)); Drain();
            Native.Check(heartbeat && Pending == 1 && !s.OtherStar.IsEnabled && s.Store.Snapshot.Count == 1, "A waiting favorite writer blocked UI/snapshot reads");
            SendClick(s.LocalStar); Native.Check(Pending == 1, "Repeated same-project clicks were admitted");
        }
        Wait(() => Pending == 0); Native.Check(s.Store.Snapshot.Count == 0, "Pending lock save did not finish");
        Click(s.LocalStar);
        second.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); string unloadedIcon = LocalIcon(s.OtherStar);
        Click(s.LocalStar); Native.Check(LocalIcon(s.OtherStar) == unloadedIcon, "An unloaded row still received background favorite callbacks");
        second.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); Native.Check(LocalIcon(s.OtherStar) == s.EmptyIcon, "A reloaded row missed the shared snapshot");
        Click(s.LocalStar);
        int Serial() => (int)Native.Property(controller.GetType(), "ListRebuildSerial").GetValue(controller)!;
    }
    private static Button LocalFavorite(GlassLocalModRow row) => (Button)Native.Get(row, "_favorite")!;
    private static string CanonicalGlyph(string path) => Geometry.Parse(path).ToString();
    private static string LocalIcon(Button button) => ((System.Windows.Shapes.Path)button.Content).Data.ToString();

    private static void CheckLocalActionLayout(GlassLocalModRow row, GlassLocalModRow unknown) {
        Button favorite = LocalFavorite(row);
        var actions = (StackPanel)Native.Get(row, "_actions")!;
        Native.Check(ReferenceEquals(favorite.Parent, row) && favorite.Opacity == 1 && favorite.Width >= 25 &&
            actions.Visibility == Visibility.Collapsed && favorite.Visibility == Visibility.Visible &&
            LocalFavorite(unknown).Visibility == Visibility.Collapsed, "The favorite slot was hidden with hover actions or displayed for an unmatched file.");
        ((TextBlock)Native.Get(row, "_title")!).Text = "A long recognized mod name that must leave room for its project favorite";
        Native.Call(row.GetType(), "RefreshActionVisibility", row, true);
        row.Measure(new Size(640,54)); row.Arrange(new Rect(0,0,640,54)); row.UpdateLayout();
        double favoriteLeft = favorite.TranslatePoint(new Point(), row).X;
        var title = (Button)Native.Get(row, "_body")!;
        Native.Check(title.TranslatePoint(new Point(title.ActualWidth,0), row).X <= favoriteLeft &&
            actions.TranslatePoint(new Point(actions.ActualWidth,0), row).X <= favoriteLeft,
            "The title or native hover toolbar overlaps the favorite action.");
        SaveLocalActionProof(row, "local-mod-favorite-empty.png");
        Native.Call(row.GetType(), "RefreshActionVisibility", row, false);
    }
    private static void SaveLocalActionProof(GlassLocalModRow row, string name) {
        int option = Array.IndexOf(Environment.GetCommandLineArgs(), "--favorites-proof");
        if (option < 0) return;
        string directory = Path.GetFullPath(Environment.GetCommandLineArgs()[option + 1]);
        Directory.CreateDirectory(directory);
        row.Measure(new Size(640,54)); row.Arrange(new Rect(0,0,640,54)); row.UpdateLayout();
        var image = new RenderTargetBitmap(640,54,96,96,PixelFormats.Pbgra32);
        image.Render(row);
        VisualAssetChecks.Save(image, Path.Combine(directory, name));
    }

    private static ResourceProject RichProject(string id, ResourcePlatforms platform, string name, string tag, string[] versions, ModLoaders loader) {
        JObject json = Project(id, platform: platform).ToJson(); json["RawName"] = name; json["Tags"] = new JArray(tag);
        json["KnownGameVersions"] = new JArray(versions); json["ModLoaders"] = (int)loader; return new ResourceProject(json);
    }
    private static void SelectTag(ComboBox combo, string tag) => combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => Convert.ToString(item.Tag, System.Globalization.CultureInfo.InvariantCulture) == tag);
    private sealed class Scope : IDisposable {
        private readonly Dictionary<string, object?> globals;
        private readonly ModMinecraft.McInstance previousInstance = LauncherInstanceContext.Instance;
        private readonly Dictionary<string, ModAnimation.AniGroupEntry> groups = ModAnimation.AniGroups;
        private readonly int suppression = ModAnimation.AniControlEnabled;
        private readonly KeyValuePair<string, List<ResourceVersion>>[] versions;
        private readonly List<DictionaryEntry> projects = new();
        private readonly IDictionary projectCache = (IDictionary)Native.Field(typeof(ResourceProject), "Cache").GetValue(null)!;
        private readonly List<FrameworkElement> observed = new();
        private readonly Dictionary<string, bool> settings = new[] { "LivingModpackMode", "LivingModpackExported", "UiHiddenPageFavorites" }.ToDictionary(key => key, key => Settings.Get<bool>(key));
        private readonly object networkHost;
        private readonly object? request;
        private readonly object searchHost;
        private readonly object? searchRequest;
        private int requests;
        private readonly ResourceVersionListCache<ResourceVersion> versionCache =
            (ResourceVersionListCache<ResourceVersion>)Native.Field(typeof(ResourceVersion), "ProjectFilesCache").GetValue(null)!;
        internal readonly string Root, File;
        internal readonly ResourceFavoriteStore Store;
        internal readonly Dictionary<string, byte[]> ModBytes = new();
        internal Button LocalStar = null!, OtherStar = null!; 
        internal string EmptyIcon = "", Legacy = ""; internal byte[] LegacyBytes = Array.Empty<byte>();
        internal Scope(FixtureEnvironment environment) {
            Root = Path.Combine(environment.Root, "resource-favorites"); Directory.CreateDirectory(Root);
            File = Path.Combine(Paths.Base, "PCL", "ResourceFavorites.json");
            Native.Check(Native.Full(File).StartsWith(Native.Full(environment.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && !System.IO.File.Exists(File), "Refusing non-fixture/pre-existing favorite data");
            Store = (ResourceFavoriteStore)Native.Property(Native.Type("PCL.ResourceFavorites"), "Store").GetValue(null)!;
            Native.Check(Store.Snapshot.Count == 0, "Refusing pre-existing cached favorites");
            globals = new[] { "FrmMain", "FrmInstanceMod" }.ToDictionary(name => name, name => Native.Field(typeof(ModMain), name).GetValue(null));
            versions = versionCache.Snapshot();
            foreach (DictionaryEntry pair in projectCache) projects.Add(pair);
            object pipeline = Native.Field(Native.Type("PCL.ResourceCatalogRuntime"), "Pipeline").GetValue(null)!;
            networkHost = Native.Get(pipeline, "host")!; request = Native.Get(networkHost, "Request");
            Native.Set(networkHost, "Request", new Func<string, System.Net.Http.HttpMethod, string, string, JToken>((_, _, _, _) => {
                Interlocked.Increment(ref requests); throw new InvalidOperationException("Favorite fixture must use cached platform data");
            }));
            object search = Native.Field(typeof(ResourceSearcher), "Engine").GetValue(null)!;
            searchHost = Native.Get(search, "host")!; searchRequest = Native.Get(searchHost, "Request");
            Native.Set(searchHost, "Request", new Func<string, JToken>(_ => { Interlocked.Increment(ref requests); throw new InvalidOperationException("Favorites must never request remote search"); }));
            ModAnimation.AniGroups = new(); ModAnimation.AniControlEnabled = 1;
        }
        internal LocalResourceFile Mod(string name) {
            string path = Path.Combine(Root, name);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) writer.Write("{\"schemaVersion\":1,\"id\":\"fixture\",\"version\":\"1\"}");
            ModBytes[path] = System.IO.File.ReadAllBytes(path); return new LocalResourceFile(path) { Display = name };
        }
        internal void Observe(FrameworkElement row) { row.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); observed.Add(row); }
        public void Dispose() {
            Wait(() => Pending == 0);
            foreach (FrameworkElement row in observed) row.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); Drain();
            Native.Check(requests == 0, "Favorites unexpectedly requested a platform endpoint"); Native.Set(networkHost, "Request", request);
            Native.Set(searchHost, "Request", searchRequest);
            if (System.IO.File.Exists(File)) System.IO.File.Delete(File); Store.Reload();
            versionCache.Clear(); foreach (var pair in versions) versionCache.Store(pair.Key, pair.Value);
            projectCache.Clear(); foreach (DictionaryEntry pair in projects) projectCache[pair.Key] = pair.Value;
            foreach (var pair in globals) Native.Field(typeof(ModMain), pair.Key).SetValue(null, pair.Value);
            LauncherInstanceContext.Instance = previousInstance; foreach (var pair in settings) Native.Cache(pair.Key, pair.Value);
            ModAnimation.AniGroups = groups; ModAnimation.AniControlEnabled = suppression;
        }
    }
    private static ResourceProject Project(string id, ResourceTypes type = ResourceTypes.Mod, ResourcePlatforms platform = ResourcePlatforms.Modrinth) => new(new JObject {
        ["Platform"] = (int)platform, ["Types"] = (int)type, ["Id"] = id, ["Slug"] = "fixture", ["RawName"] = "Fixture " + id,
        ["Description"] = "Offline resource fixture", ["LastUpdate"] = new DateTime(2024, 1, 1), ["DownloadCount"] = 42,
        ["Tags"] = new JArray("fixture"), ["Drops"] = new JArray(210), ["KnownGameVersions"] = new JArray("1.21.1"), ["ModLoaders"] = (int)((type & ResourceTypes.Mod) != 0 ? ModLoaders.Fabric : ModLoaders.None), ["Website"] = "https://example.invalid/project"
    });
    private static ResourceVersion Version(string id) => new() {
        Id = id, Display = id, FileName = id + ".jar", DownloadUrls = new List<string> { "https://example.invalid/" + id },
        GameVersions = new List<string> { "1.21.1" }, ResourceType = ResourceTypes.Mod, ModLoaders = ModLoaders.Fabric,
        ReleaseType = ResourceVersion.ReleaseTypes.Release, ReleaseDate = new DateTime(2024, 1, 1), Version = "1"
    };
    private static T Part<T>(FrameworkElement root, string name) where T : class {
        return root.FindName(name) as T ?? throw new InvalidOperationException("Missing native part " + name);
    }
    private static void SendClick(FrameworkElement element) {
        if (element is Button button) {
            if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
    }
    private static void Click(FrameworkElement element) { SendClick(element); Wait(() => Pending == 0); }
    private static void Drain() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Wait(Func<bool> condition) { var time = Stopwatch.StartNew(); while (!condition()) { if (time.ElapsedMilliseconds > 5000) throw new TimeoutException("Favorite fixture callbacks did not settle"); Drain(); Thread.Sleep(5); } Drain(); }
}
