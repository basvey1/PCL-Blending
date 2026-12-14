// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.IO.Compression;
using Expression = System.Linq.Expressions.Expression;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLCS.Network;

namespace PCLLF.Native.Facade.Tests;

internal static class ModDownloadDependencyChecks {
    private static ResourceProject Project(string id, ResourcePlatforms platform = ResourcePlatforms.Modrinth) => new(new JObject {
        ["Platform"] = (int)platform, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = id, ["Slug"] = id,
        ["RawName"] = "Fixture " + id, ["Description"] = "fixture", ["Website"] = "https://example.invalid/" + id,
        ["LastUpdate"] = DateTime.UtcNow, ["DownloadCount"] = 0, ["Tags"] = new JArray(),
        ["LogoUrl"] = ModBase.PathImage + (id == "root" ? "Blocks/Fabric.png" : "Blocks/Grass.png")
    });
    private static ResourceVersion Version(string project, string id, params ModDownloadDependencyReference[] dependencies) => new() {
        Id = id, ProjectId = project, Display = id, ResourceType = ResourceTypes.Mod, ModLoaders = ModLoaders.Fabric,
        GameVersions = new() { "1.20.1" }, ExactGameVersions = new() { "1.20.1" }, FileName = project + ".jar",
        DownloadUrls = new() { "https://example.invalid/" + id }, ReleaseType = ResourceVersion.ReleaseTypes.Release,
        ReleaseDate = DateTime.UnixEpoch, RequiredDependencyReferences = dependencies.ToList()
    };
    internal static void Run(FixtureEnvironment environment) {
        Parsing(); Planning(); NativeFlow(environment); environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS download dependencies: platform declarations, compatible version planning, confirmation and cancel, opt-in automatic installation, unresolved review, and switch-off primary-only download.");
    }
    private static void Parsing() {
        var json = new JObject { ["id"] = "root-v", ["project_id"] = "root", ["name"] = "root", ["version_number"] = "1",
            ["date_published"] = "2026-01-01T00:00:00Z", ["version_type"] = "release", ["downloads"] = 1,
            ["game_versions"] = new JArray("1.20.1"), ["loaders"] = new JArray("fabric"),
            ["files"] = new JArray(new JObject { ["filename"] = "extra.jar", ["url"] = "https://example.invalid/extra", ["size"] = 1, ["hashes"] = new JObject() },
                new JObject { ["primary"] = true, ["filename"] = "primary.jar", ["url"] = "https://example.invalid/primary", ["size"] = 2, ["hashes"] = new JObject { ["sha1"] = new string('a', 40) } }),
            ["dependencies"] = new JArray(new JObject { ["project_id"] = "P7dR8mSH", ["dependency_type"] = "required" },
                new JObject { ["project_id"] = null, ["version_id"] = "exact", ["dependency_type"] = "required" },
                new JObject { ["project_id"] = "optional", ["dependency_type"] = "optional" },
                new JObject { ["project_id"] = "embedded", ["dependency_type"] = "embedded" }) };
        var version = ResourceVersion.FromPlatformJson(json, ResourceTypes.Mod);
        Native.Check(version.FileName == "primary.jar" && version.RequiredDependencyReferences!.Count == 2 &&
            version.RequiredDependencyReferences[0].ProjectId == "P7dR8mSH" && version.RequiredDependencyReferences[1].VersionId == "exact",
            "Platform parser dropped Fabric API, version-only references, primary file selection or required-only filtering.");
        var cached = ResourceVersion.FromCacheJson(version.ToCacheJson());
        Native.Check(cached.RequiredDependencyReferences is null, "An old/cache model falsely claims complete dependency declarations.");
    }
    private static void Planning() {
        var root = Version("root", "root-v", new ModDownloadDependencyReference("a", null), new ModDownloadDependencyReference("b", null));
        var a = Version("a", "a-v", new ModDownloadDependencyReference("shared", null));
        var b = Version("b", "b-v", new ModDownloadDependencyReference("shared", null));
        var shared = Version("shared", "shared-v", new ModDownloadDependencyReference("a", null));
        var available = new Dictionary<string, ResourceVersion[]> { ["a"] = new[] { a }, ["b"] = new[] { b }, ["shared"] = new[] { shared } };
        var resolver = new ModDownloadDependencyResolver<ResourceVersion> {
            Project = (_, id, _) => Project(id), Versions = (_, id, _) => available[id],
            ExactVersion = (_, _, id, _) => available.Values.SelectMany(value => value).Single(value => value.Id == id)
        };
        var plan = resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default);
        Native.Check(plan.CanInstall && plan.Dependencies.Select(value => value.ProjectId).SequenceEqual(new[] { "shared", "a", "b" }),
            "Transitive/shared/cyclic requirements did not produce one dependency-first proposal.");
        var wrongGame = Version("a", "wrong-game"); wrongGame.GameVersions = wrongGame.ExactGameVersions = new() { "1.21.1" };
        var wrongLoader = Version("a", "wrong-loader"); wrongLoader.ModLoaders = ModLoaders.Forge;
        var beta = Version("a", "new-beta"); beta.ReleaseType = ResourceVersion.ReleaseTypes.Beta; beta.ReleaseDate = DateTime.UtcNow;
        available["a"] = new[] { wrongGame, wrongLoader, beta, a };
        root.RequiredDependencyReferences = new() { new ModDownloadDependencyReference("a", null) };
        plan = resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default);
        Native.Check(plan.CanInstall && plan.Dependencies.Single(value => value.ProjectId == "a").Version == a, "Resolver selected an incompatible or beta version ahead of a compatible release.");
        resolver.Installed = (version, _) => version == beta;
        plan = resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default);
        Native.Check(plan.Dependencies.Single(value => value.ProjectId == "a").Installed && plan.Dependencies.Single(value => value.ProjectId == "a").Version == beta,
            "A byte-verified installed compatible version was replaced merely because it was not the preferred release.");
        resolver.Installed = (_, _) => false;
        root.RequiredDependencyReferences = new() { new(null, "a-v") };
        Native.Check(resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default).CanInstall, "Version-only pinned dependency was not resolved to its project.");
        root.RequiredDependencyReferences = new() { new("a", "wrong-game") };
        Native.Check(!resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default).CanInstall, "An incompatible pinned version fell back to a different file.");
        root.RequiredDependencyReferences = new() { new("a", "a-v"), new("a", "new-beta") };
        Native.Check(!resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default).CanInstall, "Conflicting exact versions were silently combined.");
        var laterPin = Version("b", "b-pinned", new ModDownloadDependencyReference("a", "a-v"));
        available["b"] = new[] { laterPin }; available["a"] = new[] { a, beta };
        a.RequiredDependencyReferences = new();
        root.RequiredDependencyReferences = new() { new("a", null), new("b", null) };
        a.ReleaseDate = DateTime.UnixEpoch; beta.ReleaseType = ResourceVersion.ReleaseTypes.Release;
        plan = resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default);
        Native.Check(plan.CanInstall && plan.Dependencies.Single(value => value.ProjectId == "a").Version == a,
            "A later exact requirement did not refine the earlier project-level selection.");
        var stale = Version("a", "stale"); stale.RequiredDependencyReferences = null;
        var refreshed = Version("a", "stale"); refreshed.GameVersions = refreshed.ExactGameVersions = new() { "1.21.1" };
        available["a"] = new[] { stale }; root.RequiredDependencyReferences = new() { new("a", null) };
        resolver.ExactVersion = (_, _, _, _) => refreshed;
        Native.Check(!resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, default).CanInstall,
            "Refreshing old cache metadata bypassed the final compatibility check.");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { resolver.Resolve(Project("root"), root, "1.20.1", ModLoaders.Fabric, canceled.Token); throw new Exception("Pre-canceled planning succeeded."); }
        catch (OperationCanceledException) { }
    }
    private static void NativeFlow(FixtureEnvironment environment) {
        string root = Path.Combine(environment.Data, "download-dependencies"), mods = Path.Combine(root, "mods"), cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(mods);
        byte[] Jar(string id, string? incompatible = null) {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) {
                var metadata = new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = "1.0.0", ["name"] = id };
                if (incompatible is not null) metadata["breaks"] = new JObject { [incompatible] = "*" };
                writer.Write(metadata.ToString());
            }
            return bytes.ToArray();
        }
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("TestWorld/level.dat").Open())) writer.Write("world");
        using var server = new Server(new() { ["/resource.zip"] = archive.ToArray(), ["/root.jar"] = Jar("fixture_root"), ["/lib.jar"] = Jar("fixture_lib"),
            ["/second.jar"] = Jar("fixture_second") });
        // The dedicated child retains this complete transport context while the
        // three genuine foreground manager loops await their parent-owned end.
        var transport = (LegacyNetworkHost<ModNet.NetFile, ModNet.LoaderDownload, ModNet.NetManagerClass, ModLoader.LoaderBase>)Native.Field(typeof(ModNet), "NativeHost").GetValue(null)!;
        transport.TempFolder = () => Path.Combine(root, "network-temp") + Path.DirectorySeparatorChar;
        transport.RequestTempFolder = () => Path.Combine(root, "network-work-" + Guid.NewGuid().ToString("N")) + Path.DirectorySeparatorChar;
        transport.AppData = () => Path.Combine(root, "app-data") + Path.DirectorySeparatorChar;
        transport.MinecraftFolders = () => new[] { Path.Combine(root, "minecraft") + Path.DirectorySeparatorChar };
        transport.SignCdn = url => url.StartsWith(server.Url + "/", StringComparison.Ordinal) ? url : throw new IOException("Dependency transport escaped its owned HTTP server.");
        var sign = transport.SignHeaders;
        transport.SignHeaders = (string url, ref HttpRequestMessage request, bool browser, bool credentials) => {
            Native.Check(url.StartsWith(server.Url + "/", StringComparison.Ordinal), "Dependency request escaped owned HTTP.");
            sign(url, ref request, browser, credentials);
            Native.Check(!request.Headers.Contains("Authorization") && !request.Headers.Contains("x-api-key"), "Dependency loopback carried credentials.");
        };
        var primary = Version("root", "root-v", new ModDownloadDependencyReference("lib", null)); var dependency = Version("lib", "lib-v");
        void Download(ResourceVersion version, string path) { version.DownloadUrls = new() { server.Url + path }; version.Hash = Convert.ToHexString(SHA1.HashData(server.Files[path])); version.Size = server.Files[path].Length; }
        Download(primary, "/root.jar"); Download(dependency, "/lib.jar");
        Type host = Native.Type("PCL.ModDownloadDependencies"), installer = Native.Type("PCL.ModDownloadInstaller");
        var fields = new[] { "ReadProject", "ReadVersions", "ReadVersion", "Select" }.Select(name => Native.Field(host, name)).Append(Native.Field(installer, "DownloadCache")).ToArray();
        var originals = fields.Select(field => field.GetValue(null)).ToArray();
        object? oldSwitch = Settings.Get("ToolDownloadModDependencies");
        const string skipConfirmation = "ToolDownloadModDependenciesSkipConfirmation";
        object? oldSkipConfirmation = Settings.Get(skipConfirmation);
        object? oldFull = Settings.Get(ModDownloadCompatibility.SettingKey);
        ModMinecraft.McInstance Instance(string folder) {
            var owner = BackupResourceChecks.Instance(folder);
            owner.IsLoaded = true;
            owner.Version = new McVersion("1.20.1", true);
            owner.Version.ModLoaderVersions[ModLoaders.Fabric] = "0.16.1";
            return owner;
        }
        void Install(ModMinecraft.McInstance owner, ResourceVersion file, bool cancel = false) {
            ModDownloadInstaller.PrepareAndStart(Project("root"), file, "root.jar", ResourceDownloadReason.Standalone, owner,
                (view, full) => {
                    bool done = false;
                    view.CompleteDialog = () => done = true;
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    if (cancel) return;
                    Native.Check(full == view.SkipCompatibility(), "Check dialog exposed the wrong skip action.");
                    VisualAssetChecks.Pump(() => done, "Mod check did not complete", 10000);
                    Native.Check(view.Failure is null, "Mod check failed: " + view.Failure);
                });
        }
        int reads = 0;
        try {
            Settings.Set(ModDownloadCompatibility.SettingKey, true);
            Settings.Set(skipConfirmation, false);
            fields[0].SetValue(null, new Func<ResourcePlatforms, string, CancellationToken, ResourceProjectModelData>((_, id, _) => { reads++; return Project(id); }));
            fields[1].SetValue(null, new Func<ResourcePlatforms, string, CancellationToken, IReadOnlyList<ResourceVersion>>((_, _, _) => new[] { dependency }));
            fields[2].SetValue(null, new Func<ResourcePlatforms, string, string, CancellationToken, ResourceVersion>((_, _, _, _) => throw new Exception("Unexpected exact metadata request.")));
            fields[4].SetValue(null, new Func<string>(() => cache));
            var plan = (ModDownloadDependencyPlan<ResourceVersion>)Native.Call(host, "Prepare", null, Project("root"), primary, Path.Combine(mods, "root.jar"), null, CancellationToken.None)!;
            Native.Check(plan.CanInstall && plan.Dependencies.Single().Version == dependency, "Actual Main preparation did not resolve the required version.");
            CacheIcon((ResourceProject)plan.PrimaryProject!, "root", new byte[] { 0, 0, 255, 255 });
            CacheIcon((ResourceProject)plan.Dependencies.Single().Project!, "lib", new byte[] { 255, 0, 0, 255 });
            var panel = (StackPanel)Native.Call(host, "CreateView", null, plan)!;
            var cards = ((StackPanel)panel.Children.OfType<ScrollViewer>().Single().Content).Children.OfType<Border>().ToArray();
            Native.Check(cards.Length == 2 && cards.All(card => card.BorderThickness.Left > 0 && card.CornerRadius.TopLeft > 0),
                "The selected mod and required dependency are not displayed in bordered cards.");
            var icons = cards.Select(card => ((Grid)card.Child).Children.OfType<Image>().Single()).ToArray();
            var iconWindow = new Window { Content = panel, Width = 600, Height = 480, Left = -30000, Top = -30000,
                ShowActivated = false, ShowInTaskbar = false };
            try {
                iconWindow.Show();
                VisualAssetChecks.Pump(() => IconColor(icons[0], 2) && IconColor(icons[1], 0),
                    "Download cards did not load each mod's own cached project icon.", 10000);
            } finally {
                iconWindow.Content = null;
                iconWindow.Close();
            }
            var prompt = panel.Children.OfType<CheckBox>().Single();
            prompt.IsChecked = false; prompt.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Native.Check(!Settings.Get<bool>("ToolDownloadModDependencies"), "Native modal prompt switch did not persist.");
            prompt.IsChecked = true; prompt.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Native.Check(Settings.Get<bool>("ToolDownloadModDependencies"), "Native modal prompt switch could not be re-enabled.");
            if (Environment.GetEnvironmentVariable("PCLLF_DEPENDENCY_PREVIEW_DIR") is { Length: > 0 } preview) {
                Directory.CreateDirectory(preview); panel.Measure(new Size(490, 500)); panel.Arrange(new Rect(0, 0, 490, panel.DesiredSize.Height)); panel.UpdateLayout();
                var image = new RenderTargetBitmap(490, (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32); image.Render(panel);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(Path.Combine(preview, "dependency-content.png")); png.Save(file);
                var modal = Native.Dialog(new ModMain.MyMsgBoxConverter { Title = "下载 Mod 与必需前置", Text = "此模组需要以下前置。确认后会补齐缺失项，已安装的前置会保留。",
                    Button1 = "安装并补全", Button2 = "取消", Button3 = "仅下载此模组", ContentFactory = () => (FrameworkElement)Native.Call(host, "CreateView", null, plan)! });
                Native.Check(modal.Width == 590, "Dependency modal did not retain its bounded native width.");
                modal.Opacity = 1; modal.RenderTransform = Transform.Identity;
                var backdrop = new Border { Background = Brushes.WhiteSmoke, Child = modal };
                backdrop.Measure(new Size(800, 600)); backdrop.Arrange(new Rect(new Point(), backdrop.DesiredSize)); backdrop.UpdateLayout();
                var complete = new RenderTargetBitmap((int)Math.Ceiling(backdrop.ActualWidth), (int)Math.Ceiling(backdrop.ActualHeight), 96, 96, PixelFormats.Pbgra32); complete.Render(backdrop);
                var completePng = new PngBitmapEncoder(); completePng.Frames.Add(BitmapFrame.Create(complete));
                using var completeFile = File.Create(Path.Combine(preview, "dependency-dialog.png")); completePng.Save(completeFile);
            }
            var invoke = fields[3].FieldType.GetMethod("Invoke")!;
            var parameter = Expression.Parameter(typeof(ModDownloadDependencyPlan<ResourceVersion>));
            int confirmations = 0;
            Action<ModDownloadDependencyPlan<ResourceVersion>> observe = _ => confirmations++;
            fields[3].SetValue(null, Expression.Lambda(fields[3].FieldType, Expression.Block(
                Expression.Invoke(Expression.Constant(observe), parameter),
                Expression.Constant(Enum.Parse(invoke.ReturnType, "Cancel"), invoke.ReturnType)), parameter).Compile());
            var selected = Instance(root);
            Install(selected, primary, cancel: true);
            VisualAssetChecks.Drain();
            Native.Check(confirmations == 0 && server.Requests == 0 && !Directory.Exists(cache), "Canceled check submitted work.");
            Install(selected, primary);
            Native.Check(!Directory.EnumerateFileSystemEntries(mods).Any() && !Directory.Exists(cache) && server.Requests == 0, "Canceling the actual proposal downloaded or installed files.");
            File.WriteAllBytes(Path.Combine(mods, "lib.jar"), server.Files["/lib.jar"]);
            Install(selected, primary);
            Native.Check(confirmations == 2 && server.Requests == 0 && !Directory.Exists(cache), "A download with all required dependencies installed bypassed confirmation.");
            File.Delete(Path.Combine(mods, "lib.jar"));
            var independent = Version("root", "independent-v");
            Install(selected, independent);
            Native.Check(confirmations == 3 && server.Requests == 0 && !Directory.Exists(cache), "A version with no required dependencies bypassed the download summary.");
            GlassChecks(selected, primary);
            File.WriteAllBytes(Path.Combine(mods, "lib.jar.disabled"), server.Files["/lib.jar"]);
            File.WriteAllBytes(Path.Combine(mods, "unrelated.jar"), Jar("fixture_other"));
            var loader = (ModLoader.LoaderBase)Native.Call(installer, "StartPrepared", null, Project("root"), primary, Path.Combine(mods, "root.jar"), ResourceDownloadReason.Standalone, null, plan)!;
            try {
                Native.Check(loader.State != ModBase.LoadState.Waiting || !ModLoader.LoaderTaskbar.Contains(loader),
                    "A waiting Mod download could be retired before the first request.");
                VisualAssetChecks.Pump(() => Volatile.Read(ref server.Requests) > 0 && ModLoader.LoaderTaskbar.Contains(loader),
                    "The first in-flight Mod download never appeared in the task list.", 10000);
                Native.Check(loader.State == ModBase.LoadState.Loading &&
                    ModLoader.LoaderTaskbar.ToArray().Count(item => ReferenceEquals(item, loader)) == 1,
                    "In-flight Mod download should appear exactly once.");
            } finally { server.FirstResponse.TrySetResult(); }
            VisualAssetChecks.Pump(() => loader.State.ToString() is "Finished" or "Failed" or "Aborted", "Actual dependency download did not terminate.", 25000);
            Native.Check(loader.State.ToString() == "Finished", "Actual dependency download failed: " + loader.Error);
            VisualAssetChecks.Pump(() => Directory.Exists(cache) && !Directory.EnumerateFileSystemEntries(cache).Any(), "Download staging did not drain.", 5000);
            Native.Check(File.ReadAllBytes(Path.Combine(mods, "root.jar")).SequenceEqual(server.Files["/root.jar"]) &&
                File.ReadAllBytes(Path.Combine(mods, "lib.jar")).SequenceEqual(server.Files["/lib.jar"]) && !File.Exists(Path.Combine(mods, "lib.jar.disabled")) &&
                File.Exists(Path.Combine(mods, "unrelated.jar")), "Confirmed dependency installation lost bytes, kept the required library disabled or altered unrelated mods.");
            plan = (ModDownloadDependencyPlan<ResourceVersion>)Native.Call(host, "Prepare", null, Project("root"), primary, Path.Combine(mods, "root.jar"), null, CancellationToken.None)!;
            Native.Check(plan.Dependencies.Single().Installed, "A verified enabled renamed/installed dependency was not recognized.");

            var manager = ModNet.NetManager;
            VisualAssetChecks.Pump(() => manager.FileRemain == 0 && manager.Tasks.IsEmpty && manager.Speed == 0,
                "download manager to finish draining", 8000);
            var stamp = Native.Field(manager.GetType().BaseType!, "RefreshStatLast");
            VisualAssetChecks.Observe(220);
            object? idle = stamp.GetValue(manager);
            VisualAssetChecks.Observe(320);
            Native.Check(Equals(stamp.GetValue(manager), idle), "Idle download statistics were still polling.");

            Settings.Set(skipConfirmation, true);
            string automatic = Path.Combine(root, "automatic");
            Directory.CreateDirectory(automatic);
            string autoMain = Path.Combine(automatic, "mods", "root.jar"), autoLib = Path.Combine(automatic, "mods", "lib.jar");
            Install(Instance(automatic), primary);
            VisualAssetChecks.Pump(() => File.Exists(autoMain) && File.Exists(autoLib) && !Directory.EnumerateFileSystemEntries(cache).Any(),
                "Opt-in automatic installation did not download the Mod and its required dependency.", 20000);
            Native.Check(confirmations == 3 && File.ReadAllBytes(autoMain).SequenceEqual(server.Files["/root.jar"]) &&
                File.ReadAllBytes(autoLib).SequenceEqual(server.Files["/lib.jar"]), "Opt-in installation prompted or installed incorrect files.");
            VisualAssetChecks.Pump(() => !Equals(stamp.GetValue(manager), idle), "download statistics to resume");
            Console.WriteLine("PASS download manager parked after drain and woke for the next two-file download.");

            string unresolved = Path.Combine(root, "unresolved");
            Directory.CreateDirectory(unresolved);
            fields[1].SetValue(null, new Func<ResourcePlatforms, string, CancellationToken, IReadOnlyList<ResourceVersion>>((_, _, _) => Array.Empty<ResourceVersion>()));
            int beforeUnresolved = server.Requests;
            Install(Instance(unresolved), primary);
            Native.Check(confirmations == 4 && server.Requests == beforeUnresolved && !Directory.Exists(Path.Combine(unresolved, "mods")),
                "Opt-in silently proceeded with an unresolved dependency.");

            string batch = Path.Combine(root, "favorites-batch");
            Directory.CreateDirectory(batch);
            var second = Version("second", "second-v", new ModDownloadDependencyReference("lib", null));
            Download(second, "/second.jar");
            var toInstall = new[] {
                new ModDownloadInstaller.PreparedFile(Project("lib"), dependency, Path.Combine(batch, "lib.jar"), true),
                new ModDownloadInstaller.PreparedFile(Project("root"), primary, Path.Combine(batch, "root.jar"), false),
                new ModDownloadInstaller.PreparedFile(Project("second"), second, Path.Combine(batch, "second.jar"), false)
            };
            int beforeBatch = server.Requests;
            var batchLoader = ModDownloadInstaller.StartPreparedFiles("收藏批量下载夹具", toInstall, [],
                ResourceDownloadReason.Standalone, null, "1.20.1", ModLoaders.Fabric);
            VisualAssetChecks.Pump(() => batchLoader.State.ToString() is "Finished" or "Failed" or "Aborted",
                "The actual prepared favorites batch did not terminate.", 25000);
            Native.Check(batchLoader.State.ToString() == "Finished" && server.Requests - beforeBatch == 3 &&
                toInstall.All(file => File.ReadAllBytes(file.Target).SequenceEqual(server.Files["/" + Path.GetFileName(file.Target)])),
                "The prepared favorites batch did not download two selected mods and their shared prerequisite into one instance.");
            VisualAssetChecks.Pump(() => !Directory.EnumerateFileSystemEntries(cache).Any(), "Favorites batch staging did not drain.", 5000);
            Console.WriteLine("PASS favorite batch download: two mods and one shared prerequisite through the genuine native download and install loaders.");

            string reviewFolder = Path.Combine(root, "post-download-review"); Directory.CreateDirectory(reviewFolder);
            string protectedFile = Path.Combine(reviewFolder, "existing.jar");
            byte[] installedMod = Jar("existing_mod", "fixture_root");
            File.WriteAllBytes(protectedFile, installedMod);
            var reviewItems = new[] {
                new ModDownloadInstaller.PreparedFile(Project("root"), primary, Path.Combine(reviewFolder, "root.jar"), false),
                new ModDownloadInstaller.PreparedFile(Project("second"), second, Path.Combine(reviewFolder, "second.jar"), false)
            };
            var review = ModDownloadInstaller.StartPreparedFiles("下载后兼容性复核夹具", reviewItems, [],
                ResourceDownloadReason.Standalone, null, "1.20.1", ModLoaders.Fabric, (staged, token) => {
                    var context = new ModDependencyInspector.InspectionContext { MinecraftVersion = "1.20.1", LoaderKnown = true };
                    context.LoaderVersions["fabricloader"] = "0.16.9";
                    var check = new ModDownloadCompatibility(reviewFolder, ModDependencyInspector.InspectForImpact(reviewFolder, context, token), token);
                    Native.Check(staged.All(file => File.Exists(file.Payload)) && reviewItems.All(file => !File.Exists(file.Target)),
                        "Compatibility ran before downloading all payloads or after modifying the instance.");
                    var conflict = check.FindConflict(reviewItems, check.ReadDownloaded(staged, token), token, downloaded: true);
                    Native.Check(conflict?.Files.Single().Project.Id == "root", "Staged declarations failed to identify the blocked Mod.");
                    return reviewItems.Select(file => file.Target).Except(conflict!.Files.Select(file => file.Target)).ToHashSet();
                });
            VisualAssetChecks.Pump(() => review.State.ToString() is "Finished" or "Failed" or "Aborted", "Staged conflict review did not terminate.", 25000);
            Native.Check(review.State.ToString() == "Finished" && !File.Exists(reviewItems[0].Target) && File.Exists(reviewItems[1].Target) &&
                File.ReadAllBytes(protectedFile).SequenceEqual(installedMod), "The install loader did not respect staged compatibility filtering: " + review.Error);
            VisualAssetChecks.Pump(() => !Directory.EnumerateFileSystemEntries(cache).Any(), "Staged conflict review did not drain.", 5000);
            Console.WriteLine("PASS staged download review: skipped the conflicting Mod and installed the unaffected Mod.");

            string off = Path.Combine(root, "off"); Directory.CreateDirectory(off); int before = reads;
            Settings.Set("ToolDownloadModDependencies", false);
            Settings.Set(ModDownloadCompatibility.SettingKey, false);
            Install(Instance(off), primary);
            VisualAssetChecks.Pump(() => File.Exists(Path.Combine(off, "mods", "root.jar")) && !Directory.EnumerateFileSystemEntries(cache).Any(), "Switch-off primary download did not complete.", 20000);
            Native.Check(reads == before && !File.Exists(Path.Combine(off, "mods", "lib.jar")), "Disabling download dependency checks still resolved or installed dependencies.");

            Settings.Set("ToolDownloadModDependencies", true);
            Settings.Set(ModDownloadCompatibility.SettingKey, true);
            string copy = Path.Combine(root, "manual-copy.jar");
            var wrongLoader = Version("root", "manual", new ModDownloadDependencyReference("lib", null));
            wrongLoader.ModLoaders = ModLoaders.Forge;
            Download(wrongLoader, "/root.jar");
            using var page = new GlassResourceDetailPage(null!, [Project("root"), new List<string>(), "1.20.1",
                ModLoaders.Fabric, ResourceTypes.Mod, selected]);
            page.Open(loadData: false);
            object detail = Native.Get(page, "_detail")!;
            var hostActions = (ResourceDetailDownloadHost<ModLoader.LoaderBase, ModNet.NetFile, ResourceVersion, ModMinecraft.McInstance>)
                Native.Get(detail, "download")!;
            int prompts = 0, installs = 0;
            hostActions.CachedFolders = new ResourceDownloadFolderHistory();
            hostActions.SelectedInstance = () => selected;
            hostActions.SaveFile = (_, _, _, _) => { prompts++; return copy; };
            hostActions.InstallMod = (_, _, _, _, _) => installs++;
            Native.Call(detail.GetType(), "DownloadResource", detail, wrongLoader, true);
            VisualAssetChecks.Pump(() => File.Exists(copy) && manager.FileRemain == 0 && manager.Tasks.IsEmpty,
                "Save As did not complete the plain file download.", 15000);
            Native.Check(prompts == 1 && installs == 0 && before == reads && !File.Exists(Path.Combine(root, "lib.jar")) &&
                File.ReadAllBytes(copy).SequenceEqual(server.Files["/root.jar"]), "Save As invoked the installer, resolved dependencies or changed bytes.");
            Console.WriteLine("PASS selected-instance download with skipped review and prerequisites, cancellation, and plain Save As with mismatched loader.");
            CheckResourceDownloads(detail, selected, server.Url + "/resource.zip", server.Files["/resource.zip"]);
        } finally {
            foreach (var pending in ModLoader.LoaderTaskbar.ToArray())
                if (pending.State.ToString() is "Waiting" or "Loading") pending.Cancel();
            VisualAssetChecks.Pump(() => !Directory.Exists(cache) || !Directory.EnumerateFileSystemEntries(cache).Any(), "Owned download cleanup did not drain.", 10000);
            for (int index = 0; index < fields.Length; index++) fields[index].SetValue(null, originals[index]);
            Settings.Set("ToolDownloadModDependencies", oldSwitch);
            Settings.Set(skipConfirmation, oldSkipConfirmation);
            Settings.Set(ModDownloadCompatibility.SettingKey, oldFull);
        }

        // The glass shell shows the check and its findings in one dialog. Answers are given through the view's own buttons.
        GlassModDownloadCheckView Glass(ModMinecraft.McInstance owner, ResourceVersion file, int answer, Action<GlassModDownloadCheckView> inspect) {
            GlassModDownloadCheckView? check = null;
            ModDownloadInstaller.PrepareAndStart(Project("root"), file, "root.jar", ResourceDownloadReason.Standalone, owner, (view, full) => {
                check = new GlassModDownloadCheckView(view, full, Project("root"), file, owner);
                bool done = false;
                check.CompleteDialog = () => done = true;
                Native.Check(check.ConfirmText == "跳过兼容性检测" && check.CanConfirm && check.CancelText == "取消下载",
                    "The glass check did not start with its skip and cancel buttons.");
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                VisualAssetChecks.Pump(() => done || check.IsReviewing, "The glass Mod check did not finish", 10000);
                inspect(check);
                check.Resolve(answer);
            });
            return check!;
        }

        void GlassChecks(ModMinecraft.McInstance owner, ResourceVersion file) {
            var hook = fields[3].GetValue(null);
            int presets = 0;
            try {
                // A preset choice (here a Cancel hook) closes the dialog by itself, without a second prompt.
                fields[3].SetValue(null, new Func<ModDownloadDependencyPlan<ResourceVersion>, ModDependencyDownloadChoice>(_ => {
                    presets++;
                    return ModDependencyDownloadChoice.Cancel;
                }));
                Glass(owner, file, 1, check => Native.Check(!check.IsReviewing, "A preset choice still waited in the glass dialog."));
                Native.Check(presets == 1 && server.Requests == 0 && !Directory.Exists(cache),
                    "The glass dialog did not apply the preset choice exactly once.");

                fields[3].SetValue(null, null);
                Glass(owner, file, 2, check => Native.Check(check.IsReviewing && check.ConfirmText == "安装并补全" && check.ThirdText == "仅下载此模组" &&
                    check.CancelText == "取消" && check.CanConfirm, "The glass dialog did not offer the prerequisite choices after the check."));
                Native.Check(server.Requests == 0 && !Directory.Exists(cache) && !Directory.EnumerateFileSystemEntries(mods).Any(),
                    "Canceling the glass review downloaded or installed files.");

                var forge = Version("root", "forge-v");
                forge.ModLoaders = ModLoaders.Forge;
                Glass(owner, forge, 2, check => Native.Check(check.IsReviewing && check.ConfirmText.Length == 0 && !check.CanConfirm &&
                    check.CancelText == "关闭", "A failed check was not reported inside the glass dialog."));
                Native.Check(server.Requests == 0 && !Directory.Exists(cache), "A failed glass check submitted work.");
            } finally { fields[3].SetValue(null, hook); }
            Console.WriteLine("PASS glass Mod download: one dialog for the check, prerequisite choices and failures; preset choices close it.");
        }

        void CacheIcon(ResourceProject project, string name, byte[] pixel) {
            project.LogoUrl = server.Url + "/" + name + ".png";
            string path = (string)Native.Call(Native.Type("PCL.ResourceThumbnails"), "CachedPath", null, project)!;
            Native.Check(Path.GetFullPath(path).StartsWith(Path.GetFullPath(environment.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "Thumbnail cache escaped the owned test profile.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixel, pixel.Length)));
            using var file = File.Create(path);
            encoder.Save(file);
        }

        static bool IconColor(Image icon, int channel) {
            if (icon.Source is not BitmapSource { PixelWidth: 1, PixelHeight: 1 } bitmap) return false;
            var pixel = new byte[4];
            new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(pixel, pixel.Length, 0);
            return pixel[channel] == 255 && pixel[2 - channel] == 0;
        }
    }
    private static void CheckResourceDownloads(object detail, ModMinecraft.McInstance owner, string url, byte[] zip) {
        var actions = (ResourceDetailDownloadHost<ModLoader.LoaderBase, ModNet.NetFile, ResourceVersion, ModMinecraft.McInstance>)
            Native.Get(detail, "download")!;
        string root = owner.PathIndie, saves = Path.Combine(root, "saves");
        string world = Path.Combine(saves, "Map"), other = Path.Combine(saves, "Other");
        int picked = 0, saved = 0, refreshed = 0, warnings = 0;
        string manual = "", hint = "";
        actions.SelectedInstance = () => null; // The instance in the page arguments must remain pinned.
        actions.TranslateSetting = () => -1;
        actions.RefreshCurrentResources = () => refreshed++;
        actions.SaveFile = (_, _, _, _) => { saved++; return manual; };
        actions.ChooseWorld = names => { picked++; return Array.IndexOf(names, "Other"); };
        actions.ConfirmCompatibility = _ => { warnings++; return false; };
        actions.Hint = (text, _) => hint = text;
        bool Downloaded(string path) => File.Exists(path) && ModNet.NetManager.FileRemain == 0 &&
            ModNet.NetManager.Tasks.IsEmpty && File.ReadAllBytes(path).SequenceEqual(zip);
        foreach (var type in new[] { ResourceTypes.Map, ResourceTypes.ResourcePack, ResourceTypes.Shader, ResourceTypes.DataPack }) {
            var file = Version("resource", type.ToString());
            file.FileName = type + ".zip"; file.ResourceType = type; file.ModLoaders = ModLoaders.None;
            file.DownloadUrls = [url]; file.Hash = Convert.ToHexString(SHA1.HashData(zip)); file.Size = zip.Length;
            Native.Set(detail, "TargetResourceType", type);
            var rows = new StackPanel { Tag = new List<ResourceVersion> { file } };
            Native.Call(detail.GetType(), "InitializeStackResourceVersions", detail, rows);
            var row = rows.Children.OfType<GlassResourceVersionRow>().Single();
            row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            var save = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "另存为");
            void Install() => ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            manual = Path.Combine(root, "manual-" + file.FileName);
            int before = refreshed;
            file.ExactGameVersions = ["1.12.2"];
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => Downloaded(manual), $"Save As {type}", 10000);
            Native.Check(before == refreshed && warnings == 0 && picked == 0 && (type != ResourceTypes.Map || !Directory.Exists(world)),
                $"Save As {type} invoked installation or compatibility checks.");
            file.ExactGameVersions = ["1.20.1"];
            string destination = type switch {
                ResourceTypes.Map => Path.Combine(saves, MapDownloadFiles.DownloadFolderName, file.FileName),
                ResourceTypes.DataPack => Path.Combine(world, "datapacks", file.FileName),
                ResourceTypes.Shader => Path.Combine(root, "shaderpacks", file.FileName),
                _ => Path.Combine(root, "resourcepacks", file.FileName)
            };
            Install();
            VisualAssetChecks.Pump(() => refreshed > before && Downloaded(destination), $"Direct {type} installation", 10000);
            Native.Check(picked == 0 && File.ReadAllText(Path.Combine(world, "level.dat")) == "world",
                "Map was not installed or the single world was not selected automatically.");
            if (type == ResourceTypes.DataPack) {
                Directory.CreateDirectory(other);
                File.WriteAllText(Path.Combine(other, "level.dat"), "other");
                Install();
                VisualAssetChecks.Pump(() => Downloaded(Path.Combine(other, "datapacks", file.FileName)), "pick a world for the data pack", 10000);
                Native.Check(picked == 1, "Multiple worlds did not prompt exactly once.");
                actions.Worlds = _ => [];
                hint = "";
                Install();
                VisualAssetChecks.Pump(() => hint.Contains("没有存档"), "no world hint", 5000);
            }
            if (type == ResourceTypes.ResourcePack) {
                File.WriteAllText(destination, "preserve");
                Install();
                VisualAssetChecks.Pump(() => Downloaded(Path.Combine(root, "resourcepacks", "ResourcePack (2).zip")), "existing file protection", 10000);
                Native.Check(File.ReadAllText(destination) == "preserve", "Direct download overwrote a local file.");
            }
        }
        Native.Check(saved == 4 && warnings == 0, "Unexpected file picker or warning on a compatible direct download.");
        Console.WriteLine("PASS direct and Save As rows for maps, shaders, resource and data packs, with zero, one and multiple worlds.");
    }

    private sealed class Server : IDisposable {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stopping = new();
        private readonly Task worker;
        internal readonly Dictionary<string, byte[]> Files;
        internal readonly string Url;
        internal int Requests;
        internal readonly TaskCompletionSource FirstResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Server(Dictionary<string, byte[]> files) {
            Files = files; listener.Start(); Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
            worker = Task.Run(async () => {
                try { while (!stopping.IsCancellationRequested) {
                    using var client = await listener.AcceptTcpClientAsync(stopping.Token);
                    using var stream = client.GetStream(); var request = new StringBuilder(); byte[] buffer = new byte[1024];
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal)) {
                        int read = await stream.ReadAsync(buffer, stopping.Token); if (read == 0) break;
                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }
                    string path = request.ToString().Split(' ')[1].Split('?')[0]; Interlocked.Increment(ref Requests);
                    await FirstResponse.Task.WaitAsync(stopping.Token);
                    byte[] bytes = Files[path];
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n"), stopping.Token);
                    await stream.WriteAsync(bytes, stopping.Token);
                } } catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
                catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
            });
        }
        public void Dispose() { stopping.Cancel(); listener.Stop(); Native.Check(worker.Wait(5000), "Fixture HTTP server did not drain."); stopping.Dispose(); }
    }
}
