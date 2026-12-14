// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
extern alias classicWpf;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using ClassicAnimation = classic::PCL.ModAnimation;
using ClassicWindowing = classicPresentation::PCLLF.Presentation.Windowing;

namespace PCLLF.Native.Facade.Tests;

internal static class OriginalClassicFrontendChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        var classic = Assembly.Load("PCLLF.Classic");
        Native.Check(classic.GetType("PCL.FormMain")?.BaseType == typeof(Window) &&
            classic.GetType("PCL.FormMain") != typeof(PCL.FormMain), "The classic window must come from the restored frontend.");
        Native.Check(new[] { "PageLoginNide", "PageLoginNideSkin", "PageLoginAuth" }.All(page => classic.GetType("PCL." + page) is null) &&
            classic.GetType("PCL.PageLoginAuthSkin") is not null, "Classic must expose only the current skin-site account panel.");
        foreach (string page in new[] { "FormMain", "Pages/PageLaunch/PageLaunchLeft", "Pages/PageLaunch/PageLaunchRight",
            "Pages/PageSetup/PageSetupUI", "Pages/PageDownload/PageDownloadInstall", "Pages/PageInstance/PageInstanceResources" })
            CheckResource("PCLLF.Classic", page);
        foreach (string view in new[] { "Controls/MyButtonView", "Controls/MyListItemView", "Dialogs/MyMsgTextView" })
            CheckResource("PCLLF.Classic.Presentation", view);
        CheckControlAccess();
        CheckListLogos();
        CheckAccountRules();
        CheckExternalLoginDrop();
        CheckMicrosoftCapePreview();
        CheckHighResolutionCapeSelection(environment);
        CheckJavaVendors();
        CheckLaunchSettings();
        CheckSettingsSections();
        CheckResourceSortMenus();
        CheckFavoritesReentry(environment);
        CheckRetiredHomepagePreset(classic);
        CheckContentShellRouting();
        CheckRecentWorldSelection(environment.Root);
        CheckHomepageTheme();
        environment.AssertNoForbiddenIo();
    }


    private static void CheckMicrosoftCapePreview()
    {
        var type = typeof(classic::PCL.ClassicSkinLibraryView);
        object view = RuntimeHelpers.GetUninitializedObject(type);
        var target = new classic::PCL.SkinLibraryTarget(PCLCS.Applications.AccountProvider.Microsoft, "Fixture", "fixture", "");
        Native.Set(view, "_account", new classic::PCL.SkinLibraryAccount(target, null, false, new(), null));
        Native.Set(view, "_kind", PCLCS.Applications.SkinTextureKind.Cape);
        var uri = new Uri($"https://example.invalid/{Guid.NewGuid():N}.png");
        var texture = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        var cachedTextures = (Dictionary<Uri, BitmapSource>)Native.Field(type, "RemoteCapes").GetValue(null)!;
        cachedTextures.Add(uri, texture);
        try {
            var cape = new classic::PCL.MicrosoftCape("owned", "Fixture cape", false, uri);
            Native.Set(view, "_microsoftCapes", new[] { cape });
            Native.Check(Native.Call(type, "ViewerCape", view) is null,
                "A Microsoft account with no active cape must preview a player without a cape.");
            Native.Set(view, "_selectedCape", "local");
            Native.Set(view, "_capes", new Dictionary<string, BitmapSource> { ["local"] = texture });
            Native.Check(Native.Call(type, "ViewerCape", view) is null,
                "A previous local cape selection must not appear in the Microsoft account preview.");
            Native.Set(view, "_microsoftCapes", new[] { cape with { Active = true } });
            Native.Check(ReferenceEquals(Native.Call(type, "ViewerCape", view), texture),
                "The active Microsoft cape must appear in the preview.");
        }
        finally { cachedTextures.Remove(uri); }
    }

    private static void CheckHighResolutionCapeSelection(FixtureEnvironment environment)
    {
        const int width = 1280, height = 640, stride = width * 4;
        var pixels = new uint[width * height];
        Array.Fill(pixels, 0xffadffffu);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride)));
        using var png = new MemoryStream();
        encoder.Save(png);
        var store = new SkinLibraryStore(Path.Combine(environment.Data, "classic-hd-cape"), _ => { });
        var cape = store.ImportTexture("Classic HD cape", png.ToArray(), SkinTextureKind.Cape);
        var service = (classic::PCL.SkinLibraryApplicationService)Activator.CreateInstance(typeof(classic::PCL.SkinLibraryApplicationService), Native.Flags,
            null, [store], null)!;
        var workerTexture = Task.Run(() => service.LoadPreview(cape.Id, SkinTextureKind.Cape).Texture).GetAwaiter().GetResult();
        Native.Check(workerTexture.IsFrozen, "The Classic preview fixture did not decode a real frozen PNG frame on its worker.");

        var settings = Native.Field(typeof(classic::PCL.Settings), "Backend").GetValue(null)!;
        var settingsHost = (PCLCS.LegacySettingsHost<classic::PCL.ModMinecraft.McInstance>)Native.Get(settings, "host")!;
        var readRegistry = settingsHost.ReadRegistry;
        var provider = classic::PCL.Settings.Entries["LoginType"].ValueCache;
        bool hadProvider = provider.TryGetValue("", out object? priorProvider);
        var application = Application.Current;
        var previousResources = application.Resources;
        using CancellationTokenSource tileWork = new();
        tileWork.Cancel(); // The worker-decoded texture is already in the preview cache.
        classic::PCL.ClassicSkinLibraryView? view = null;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            settingsHost.ReadRegistry = (folder, key, fallback) => key == PCLCS.LfRegistryStorage.LoginTypeName ? "5" : readRegistry(folder, key, fallback);
            view = new classic::PCL.ClassicSkinLibraryView(true, () => null!);
            Native.Set(view, "_library", service);
            Native.Set(view, "_entries", new[] { cape });
            Native.Set(view, "_work", tileWork);
            var cache = (Dictionary<string, BitmapSource>)Native.Get(view, "_capes")!;
            cache.Add(cape.Id, workerTexture);
            Native.Call(typeof(classic::PCL.ClassicSkinLibraryView), "BuildTiles", view, tileWork.Token);
            var grid = (WrapPanel)Native.Get(view, "_grid")!;
            var tile = grid.Children.OfType<Border>().Single();
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Native.Check(Equals(Native.Get(view, "_selectedCape"), cape.Id) && ((TextBlock)Native.Get(view, "_name")!).Text == cape.Name,
                "Clicking the Classic cape tile did not update the selection and preview name.");
            var viewer = Native.Get(view, "_viewer")!;
            var scene = (Model3DGroup)((ModelVisual3D)Native.Get(viewer, "_visual")!).Content;
            var swing = (AxisAngleRotation3D)Native.Get(viewer, "_capeSwing")!;
            var capePart = scene.Children.OfType<Model3DGroup>().Single(part => part.Transform is RotateTransform3D rotation && ReferenceEquals(rotation.Rotation, swing));
            var material = (DiffuseMaterial)capePart.Children.OfType<GeometryModel3D>().Single().Material;
            var bitmap = (BitmapSource)((ImageBrush)material.Brush).ImageSource;
            var sample = new byte[4];
            bitmap.CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), sample, 4, 0);
            Native.Check(material.IsFrozen && bitmap.PixelWidth == width && bitmap.PixelHeight == height && sample.SequenceEqual(new byte[] { 255, 255, 173, 255 }),
                "The Classic 3D cape lost its frozen material, resolution or pixels.");
            Console.WriteLine("PASS classic cape selection: clicked tile, worker-decoded HD texture, and rendered 3D cape material.");
        }
        finally {
            view?.Leave();
            settingsHost.ReadRegistry = readRegistry;
            if (hadProvider) provider[""] = priorProvider!; else provider.TryRemove("", out _);
            application.Resources = previousResources;
        }
    }

    private static void CheckLaunchSettings()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var page = new classic::PCL.PageSetupLaunch();
            Native.Check(classic::PCL.SettingService.GetKey(page.CheckLaunchLog) == "LaunchShowLog",
                "The classic settings page did not use the shared log preference.");
            var cards = page.PanMain.Children.OfType<classic::PCL.MyCard>().Select(card => card.Title).ToArray();
            Native.Check(!cards.Contains("离线皮肤"), "Classic launch settings must not expose the old global skin editor.");
            Native.Check(cards.Contains("内存分配") && cards.Contains("高级选项"),
                "The classic launch page must retain the cards beside the old skin editor.");
            var appearance = new classic::PCL.PageSetupUI();
            appearance.CardSwitch.Visibility = Visibility.Visible;
            Native.Check(appearance.CardSwitch.Parent is Border { Visibility: Visibility.Collapsed } &&
                classic::PCL.SettingService.GetKey(appearance.CheckHiddenFunctionHidden) == "UiHiddenFunctionHidden",
                "Refreshing visibility exposed the hidden settings card or lost its bindings.");
            Native.Check(!Native.Entries.Contains("UiLauncherLogo") && !Native.Entries.Contains("GlassUiLauncherLogo") &&
                !PCLCS.ShellScopedSettings.IsScoped("UiLauncherLogo"), "The retired logo splash setting is still registered.");
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckSettingsSections()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try
        {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var sidebar = new classic::PCL.PageSetupLeft();
            var items = (Panel)sidebar.FindName("PanItem");
            Native.Check(items.Children.OfType<TextBlock>().Select(label => label.Text).SequenceEqual(new[] { "游戏", "资源与存档", "启动器" }),
                "The classic settings sidebar lost its section headings.");
            var labels = items.Children.OfType<classic::PCL.MyListItem>().Select(item => item.Title).ToArray();
            Native.Check(labels.Contains("下载与资源") && labels.Contains("备份与还原") && labels.Contains("通用"),
                "The classic settings sidebar lost a launcher settings section.");

            var downloads = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupDownload);
            var backups = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupBackup);
            var general = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupSystem);
            Native.Check(new[] { downloads, backups, general }.Distinct().Count() == 3,
                "Classic navigation reused one visual element across its settings sections.");
            static bool Shown(FrameworkElement page, string name) =>
                page.FindName(name) is FrameworkElement { Visibility: Visibility.Visible };
            Native.Check(Shown(downloads, "CardDownloadSettings") && Shown(downloads, "CardCommunity") && !Shown(downloads, "CardBackupSettings") &&
                Shown(backups, "CardBackupSettings") && !Shown(backups, "CardDownloadSettings") &&
                Shown(general, "CardAccessibility") && Shown(general, "CardLauncherSettings") && !Shown(general, "CardCommunity"),
                "Classic route selection did not expose only its own settings cards.");
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckResourceSortMenus()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var mods = new classic::PCL.PageInstanceMod();
            var sidebar = new classic::PCL.PageInstanceLeft();
            var modEntry = (classic::PCL.MyListItem)sidebar.FindName("ItemMod");
            Native.Check(mods.FindName("BtnManageRefresh") is null &&
                modEntry.Buttons.Any(button => Equals(button.Tag, "3") && Equals(button.ToolTip, "刷新")),
                "Classic mod management must keep its sidebar refresh action without the duplicate toolbar button.");
            foreach (var (page, time) in new (FrameworkElement Page, string Time)[] {
                (new classic::PCL.PageInstanceResources(), "最后游玩"),
                (new classic::PCL.PageInstanceResources(classic::PCL.InstanceResourceKind.ResourcePacks), "添加时间"),
                (mods, "添加时间")
            }) {
                var button = (classic::PCL.MyIconTextButton)page.FindName("BtnSort");
                var items = button.ContextMenu?.Items.OfType<MenuItem>().ToArray() ?? [];
                Native.Check(items.Select(item => item.Header).SequenceEqual(new[] {
                    time + " · 最近在前", time + " · 最早在前", "文件名 · A → Z", "文件名 · Z → A"
                }), "The classic sort button must show both date and file-name directions.");
                items[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, items[3]));
                Native.Check(button.Text == "文件名 · Z→A", "Classic reverse file-name selection did not reach the page controller.");
                items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, items[1]));
                Native.Check(button.Text == time + " · 正序", "Classic time selection did not restore the page's correct sort.");
            }
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckFavoritesReentry(FixtureEnvironment environment)
    {
        var store = ResourceFavoriteStore.LauncherWide;
        string fixtureRoot = Native.Full(environment.Root) + Path.DirectorySeparatorChar;
        Native.Check(Native.Full((string)Native.Get(store, "path")!).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase) &&
            Native.Full(ResourceNoteStore.LauncherWide.FilePath).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase),
            "Refusing to open the classic favorites page outside the owned profile.");
        string fixtureId = "Classic" + Guid.NewGuid().ToString("N");
        var favorite = ResourceFavorite.FromMetadata(new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = fixtureId,
            ["RawName"] = "Classic return fixture", ["LastUpdate"] = DateTime.UnixEpoch, ["DownloadCount"] = 0, ["Tags"] = new JArray()
        }, DateTime.UtcNow);
        Native.Check(store.TryToggle(favorite, out bool added, out _) && added, "Could not seed a favorite in the owned profile.");
        var mapMetadata = favorite.ProjectJson;
        mapMetadata["Types"] = (int)ResourceTypes.Map;
        mapMetadata["Id"] = fixtureId + "Map";
        var map = ResourceFavorite.FromMetadata(mapMetadata, DateTime.UtcNow);
        Native.Check(store.TryToggle(map, out added, out _) && added, "Could not seed a second favorite category in the owned profile.");

        var application = Application.Current;
        var resources = application.Resources;
        var groups = ClassicAnimation.AniGroups;
        var lastTick = Native.Field(typeof(ClassicAnimation), "AniLastTick");
        object? previousTick = lastTick.GetValue(null);
        var animationSetting = classic::PCL.Settings.Entries["SystemDebugAnim"].ValueCache;
        bool hadAnimationSetting = animationSetting.TryGetValue("", out object? previousAnimationSetting);
        try {
            Native.Check(!ClassicAnimation.AniRunning, "The classic favorites fixture cannot drive a live animation thread.");
            application.Resources = new classic::PCL.ClassicApplicationResources();
            ClassicAnimation.AniGroups = new();
            animationSetting[""] = 9;
            var page = new classic::PCL.PageFavorites();
            var list = (classic::PCL.PageResource)page.FindName("Content");
            var panel = (FrameworkElement)page.Child;
            var results = (FrameworkElement)list.FindName("CardProjects");
            var pager = (FrameworkElement)list.FindName("CardPages");
            var favorites = (Panel)list.FindName("PanProjects");
            var bar = list.FavoriteSelectionBar;
            list.ChooseFavoriteCategory(ResourceTypes.Mod);

            void FinishAnimation(string name) {
                for (int frame = 0; frame < 32 && ClassicAnimation.AniIsRun(name); frame++) {
                    lastTick.SetValue(null, classic::PCL.ModBase.GetTimeMs());
                    ClassicAnimation.AniTimer(50);
                }
                Native.Check(!ClassicAnimation.AniIsRun(name), "The classic favorites transition did not finish.");
            }
            void FinishPageAnimation() => FinishAnimation("PageRight PageChange " + page.PageUuid);

            page.PageOnEnter();
            FinishPageAnimation();
            Native.Check(favorites.Children.Count > 0 && bar.Visibility == Visibility.Collapsed,
                "The fixture did not start with a populated favorites page and no selection.");
            var firstRow = favorites.Children[0];
            foreach (bool selected in new[] { true, false }) {
                Native.Call(typeof(classic::PCL.PageResource), "ToggleFavorite", list, favorite.Identity, selected);
                page.PageOnExit();
                FinishPageAnimation();
                Native.Check(results.Opacity < .01 && pager.Opacity < .01,
                    "Leaving the classic favorites page did not fade out its results and pager.");

                // The loader completion is posted to the dispatcher. Enter first, while refresh is pending.
                page.Refresh();
                page.PageOnEnter();
                var controls = page.GetAllAnimControls(panel).ToArray();
                Native.Check(controls.Contains(results) && controls.Contains(pager) && !controls.Contains(bar),
                    "The refresh hid classic favorites from the enter animation or included the floating card in it.");
                FinishPageAnimation();
                VisualAssetChecks.Pump(() => !(bool)Native.Get(page, "reading")!, "Classic favorites refresh while detached");
                Native.Check(!(bool)Native.Get(list, "FavoriteLoading")! && results.Opacity > .99 && pager.Opacity > .99 && favorites.Children.Count > 0 &&
                    list.FindName("PanContent") is FrameworkElement { Visibility: Visibility.Visible } &&
                    bar.Visibility == (selected ? Visibility.Visible : Visibility.Collapsed),
                    "Returning to classic favorites left the results hidden or changed the selection.");
                list.FavoritesChanged();
                Native.Check(ReferenceEquals(firstRow, favorites.Children[0]), "Returning to unchanged favorites rebuilt its rows.");
            }
            Console.WriteLine("PASS classic favorites reentry: refresh during real page transitions, with and without a floating selection card.");

            var content = (FrameworkElement)list.FindName("PanContent");
            var loading = (FrameworkElement)list.FindName("PanLoad");
            var loader = (classic::PCL.MyLoading)list.FindName("Load");
            var checks = (System.Collections.IDictionary)Native.Get(list, "favoriteChecks")!;
            string categoryAnimation = (string)Native.Get(list, "favoriteCategoryAnimation")!;
            list.AnimateFavoriteCategory(ResourceTypes.ModPack);
            list.AnimateFavoriteCategory(ResourceTypes.Map);
            Native.Check(!content.IsHitTestVisible && ClassicAnimation.AniIsRun(categoryAnimation),
                "Switching favorite categories did not start the local transition.");
            FinishAnimation(categoryAnimation);
            Native.Check(loading.Visibility == Visibility.Visible && content.Visibility == Visibility.Collapsed &&
                loader.State.LoadingState == classic::PCL.MyLoading.MyLoadingState.Run,
                "The favorite category transition skipped its loading card before replacing rows.");
            VisualAssetChecks.Pump(() => loading.Visibility == Visibility.Collapsed, "Classic favorites category render");
            FinishAnimation(categoryAnimation + " Enter");
            Native.Check(content.Visibility == Visibility.Visible && content.Opacity > .99 && content.IsHitTestVisible &&
                checks.Contains(map.Identity) && !checks.Contains(favorite.Identity),
                "Rapid favorite category switches did not show the final category's rows.");

            list.AnimateFavoriteCategory(ResourceTypes.Mod);
            FinishAnimation(categoryAnimation);
            Native.Check(loading.Visibility == Visibility.Visible, "The pending favorite category did not reach its loading phase.");
            page.PageOnExit();
            Native.Check(loading.Visibility == Visibility.Collapsed && !ClassicAnimation.AniIsRun(categoryAnimation + " Enter"),
                "Leaving favorites did not settle its pending category transition.");
            FinishPageAnimation();
            page.PageOnEnter();
            FinishPageAnimation();
            VisualAssetChecks.Pump(() => checks.Contains(favorite.Identity), "Classic favorites category after reentry");
            Native.Check(content.Visibility == Visibility.Visible && content.Opacity > .99 && content.IsHitTestVisible &&
                results.Opacity > .99 && !checks.Contains(map.Identity),
                "Returning during a favorite category switch left the page hidden or restored stale rows.");
            Console.WriteLine("PASS classic favorites category transition: loading card, rapid switches, and return with a pending render.");
        }
        finally {
            ClassicAnimation.AniGroups = groups;
            lastTick.SetValue(null, previousTick);
            if (hadAnimationSetting) animationSetting[""] = previousAnimationSetting!; else animationSetting.TryRemove("", out _);
            application.Resources = resources;
            Native.Check(store.TryRemove([favorite.Identity, map.Identity], out int removed, out _) && removed == 2,
                "Removing the classic reentry fixture favorite failed.");
        }
    }

    private static void CheckRetiredHomepagePreset(Assembly classic)
    {
        foreach (var type in new[] { typeof(PCL.LauncherHomepage), classic.GetType("PCL.LauncherHomepage", throwOnError: true)! }) {
            var current = Native.Call(type, "Preset", null, 0);
            Native.Check(Equals(Native.Call(type, "Preset", null, 1), current), "A saved Echo Cave selection must resolve to the default homepage preset.");
            var news = ((string? Content, string? Url))Native.Call(type, "Preset", null, 2)!;
            Native.Check(news.Url == "https://mcnews.meloong.com", "Retiring the Echo Cave must preserve other saved homepage preset IDs.");
        }
    }

    private static void CheckContentShellRouting()
    {
        var application = Application.Current;
        Window? previous = application.MainWindow;
        var applicationField = Native.Field(typeof(PCL.LauncherShellSession), "_application");
        object? previousApplication = applicationField.GetValue(null);
        var window = new Window();
        bool WorkerUsesClassic() => Task.Run(() => PCL.LauncherEntryPoint.ClassicContentAction is not null)
            .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        try {
            applicationField.SetValue(null, application);
            Native.Call(typeof(PCL.LauncherShellSession), "SetMainWindow", null, window);
            Native.Check(WorkerUsesClassic(),
                "A custom homepage worker could not resolve the active classic host.");
            Native.Call(typeof(PCL.LauncherShellSession), "SetMainWindow", null, [null]);
            Native.Check(!WorkerUsesClassic(),
                "The previous classic host remained active after main-window replacement.");
        }
        finally {
            Native.Call(typeof(PCL.LauncherShellSession), "SetMainWindow", null, previous);
            applicationField.SetValue(null, previousApplication);
            window.Close();
        }
    }

    private sealed record RecentInstance(string VersionPath, string GameFolder);

    private static void CheckRecentWorldSelection(string root)
    {
        var sharedFolder = Path.Combine(root, "classic-worlds");
        var other = new RecentInstance(Path.Combine(sharedFolder, "versions", "other"), sharedFolder);
        var current = new RecentInstance(Path.Combine(sharedFolder, "versions", "current"), sharedFolder);
        var empty = new RecentInstance(Path.Combine(sharedFolder, "versions", "empty"), sharedFolder);
        RecentInstance? selected = current, launched = null;
        string? launchedWorld = null;
        PCLCS.RecentWorldData World(RecentInstance instance, string name) => new() {
            VersionPath = instance.VersionPath, GameFolder = instance.GameFolder, Identifier = name, Name = name, PlayedUtc = DateTime.UtcNow
        };
        var currentWorld = World(current, "current-world");
        var history = new List<PCLCS.RecentWorldData> {
            World(other, "newest-world"), World(current with { GameFolder = Path.Combine(root, "old-folder") }, "old-folder-world"), currentWorld
        };
        var title = new TextBlock();
        var item = new StackPanel { Children = { title } };
        var card = new Border { Child = item, Visibility = Visibility.Collapsed };
        var window = new Window { Content = card, ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        var reads = new Queue<Action>();
        var view = new classicWpf::PCLCS.RecentWorldPageView {
            Root = window, Card = card, Item = item, Transform = new TranslateTransform(),
            PageId = () => "classic-recent-fixture", SetTitle = name => title.Text = name, SetInfo = _ => { }
        };
        var host = new classicWpf::PCLCS.RecentWorldPageHost<RecentInstance, PCLCS.RecentWorldData> {
            SelectedInstance = () => selected, VersionPath = instance => instance.VersionPath, GameFolder = instance => instance.GameFolder,
            SamePath = MeloongCore.PathUtils.IsSame,
            RecoverExitedSessions = () => { }, DiscoverExistingWorlds = _ => { }, HasRunningSessions = () => false,
            Recent = () => history, WorldPath = (folder, name) => Path.Combine(folder!, "saves", name!), LoadImage = (_, _) => null,
            Background = (read, _) => reads.Enqueue(read), Dispatch = publish => publish(),
            HasRunningGame = () => false, LaunchLoading = () => false, AnimationEnabled = () => false, Enabled = () => true,
            ApplyDependencyOptionsState = (_, _, _) => { }, Warn = (error, message) => throw new InvalidOperationException(message, error),
            StartWorld = (instance, name) => { launched = instance; launchedWorld = name; return false; }
        };
        var controller = new classicWpf::PCLCS.RecentWorldPageController<RecentInstance, PCLCS.RecentWorldData, int>(view, host,
            new() { Stop = _ => { }, IsRunning = _ => false });
        item.MouseLeftButtonUp += controller.RecentWorldClick;
        Action QueueRefresh()
        {
            controller.RefreshRecentWorlds();
            return reads.Dequeue();
        }
        void Click() => item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent
        });
        try {
            window.Show();
            QueueRefresh().Invoke();
            Native.Check(card.Visibility == Visibility.Visible && ReferenceEquals(item.Tag, currentWorld) && title.Text == currentWorld.Name,
                "Classic Continue Playing selected a newer record from another instance or game folder.");
            Click();
            Native.Check(ReferenceEquals(launched, current) && launchedWorld == currentWorld.Identifier,
                "Classic Continue Playing did not launch the displayed world using the selected instance.");

            launched = null;
            selected = other;
            Click();
            Native.Check(launched is null, "A stale Continue Playing row launched a different instance.");
            Action oldRead = QueueRefresh();
            Native.Check(item.Tag is null && card.Visibility == Visibility.Collapsed,
                "Changing the selected instance left its previous Continue Playing row visible while reading.");
            selected = current;
            QueueRefresh().Invoke();
            oldRead();
            Native.Check(ReferenceEquals(item.Tag, currentWorld), "A late read replaced the selected instance's Continue Playing row.");
            selected = empty;
            QueueRefresh().Invoke();
            Native.Check(item.Tag is null && card.Visibility == Visibility.Collapsed,
                "An instance without history fell back to another instance's world.");
        } finally {
            controller.ReleaseRecentWorlds();
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckHomepageTheme()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        var classicResources = new ResourceDictionary {
            Source = new Uri("/PCLLF.Classic;component/ApplicationResources.xaml", UriKind.Relative)
        };
        application.Resources = classicResources;
        Window? window = null;
        try {
            PCL.LauncherEntryPoint.ConfigureClassic();
            const string news = """
                <local:MyCard Title="最新预发布版" CanSwap="True" IsSwaped="False">
                    <TextBlock Text="新闻正文" Height="110" Margin="15,40,15,10" Foreground="{StaticResource ColorBrush1}" />
                </local:MyCard>
                """;
            var darkFill = Color.FromRgb(37, 41, 50);
            var darkText = Color.FromRgb(220, 226, 235);
            ApplyPalette(darkFill, darkText);

            var cached = (StackPanel)classic::PCL.LauncherMarkup.ParseFragment(news);
            var downloaded = (StackPanel)classic::PCL.LauncherMarkup.LoadFragment(classic::PCL.LauncherMarkup.PrepareFragment(news));
            window = new Window { Content = new StackPanel { Children = { cached, downloaded } },
                Width = 360, Height = 370, Left = -30000, Top = -30000, WindowStyle = WindowStyle.None,
                ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            CheckCards(darkFill, darkText);

            var lightFill = Colors.White;
            var lightText = Color.FromRgb(52, 61, 74);
            ApplyPalette(lightFill, lightText);
            CheckCards(lightFill, lightText);
            ApplyPalette(darkFill, darkText);
            CheckCards(darkFill, darkText);

            void CheckCards(Color fill, Color text)
            {
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                foreach (var view in new[] { cached, downloaded }) {
                    var card = (PCL.LauncherMarkupCard)view.Children[0];
                    var surface = (GlassSurface)card.Content;
                    var bitmap = new RenderTargetBitmap(230, 110, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(surface);
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(220, 85, 1, 1), pixel, 4, 0);
                    var drawnFill = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
                    var expectedFill = SystemParameters.HighContrast ? SystemColors.WindowColor : fill;
                    Native.Check(drawnFill == expectedFill, $"Classic homepage rendered {drawnFill} instead of {expectedFill}.");
                    Native.Check(((TextBlock)card.Children[0]).Foreground is SolidColorBrush body && body.Color == text &&
                        card.TryFindResource("GlassPresentationText") is SolidColorBrush heading && heading.Color == text,
                        "Classic homepage body text and card headings must follow the same palette.");
                }
            }
        }
        finally {
            window?.Close();
            VisualAssetChecks.Drain();
            application.Resources = originalResources;
        }

        void ApplyPalette(Color fill, Color text)
        {
            classicResources["ColorBrushCard"] = new SolidColorBrush(fill);
            classicResources["ColorBrush1"] = new SolidColorBrush(text);
            classic::PCL.ModTheme.NotifyThemeChanged();
        }
    }

    /// <summary>Classic list rows can show an in-memory image (a skin head, a vendor mark) and switch back to a glyph.</summary>
    private static void CheckListLogos()
    {
        // Arrange
        var row = new classic::PCL.MyListItem { Title = "测试行", Height = 42 };
        var head = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);

        // Act
        row.LogoImage = head;
        bool showsImage = row.PathLogo is System.Windows.Controls.Canvas { Background: System.Windows.Media.ImageBrush brush } && ReferenceEquals(brush.ImageSource, head);
        row.Logo = "M0,0 H10 V10 Z";

        // Assert
        Native.Check(showsImage, "An image logo must be drawn in the list row's logo column.");
        Native.Check(row.LogoImage is null && row.PathLogo is System.Windows.Shapes.Path,
            "Setting a glyph logo must replace an image logo.");
    }

    /// <summary>Offline names follow the original rules: empty or over 16 characters is refused, other characters only warn.</summary>
    private static void CheckAccountRules()
    {
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("  ") is not null, "An empty offline name must be refused.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError(new string('a', 17)) is not null, "An offline name over 16 characters must be refused.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("Steve_01") is null &&
            classic::PCL.ClassicAccountOps.OfflineNameWarning("Steve_01") is null, "A plain offline name must be accepted without a warning.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("玩家") is null &&
            classic::PCL.ClassicAccountOps.OfflineNameWarning("玩家") is not null, "A non-ASCII offline name must be accepted with the 1.18 warning.");
    }

    private static void CheckExternalLoginDrop()
    {
        const string prefix = "authlib-injector:yggdrasil-server:";
        const string server = "https://classic-skin.invalid/api/yggdrasil";
        const string identify = "classic-drag-test";
        const string saved = """
            [{"Server":"https://classic-skin.invalid/api/yggdrasil/","Name":"Fixture Skin Site","Accounts":[{"Username":"fixture-user","Password":"fixture-password"}]}]
            """;
        var app = Application.Current;
        var resources = app.Resources;
        var backend = Native.Field(typeof(classic::PCL.Settings), "Backend").GetValue(null)!;
        var settingsHost = (PCLCS.LegacySettingsHost<classic::PCL.ModMinecraft.McInstance>)Native.Get(backend, "host")!;
        var oldPorts = (settingsHost.Identify, settingsHost.ReadRegistry, settingsHost.WriteRegistry, settingsHost.OpenRegistry, settingsHost.WriteIni);
        var cache = classic::PCL.Settings.Entries["LfSkinSites"].ValueCache;
        string encrypted = PCLCS.LegacySettingsCrypto.Encrypt(saved, "PCL" + identify);
        int writes = 0, reads = 0;
        var pageType = typeof(classic::PCL.ClassicAccountsPage);
        var formType = pageType.GetNestedType("ExternalView", BindingFlags.NonPublic)!;
        var page = RuntimeHelpers.GetUninitializedObject(pageType);
        object? form = null;
        string? hint = null;
        var target = new Grid();
        var host = new ClassicWindowing.LegacyMainWindowHost<classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData> {
            Ui = _ => { },
            UsesGlobalAccounts = true,
            OpenExternalLogin = address => form = Activator.CreateInstance(formType, Native.Flags, null, [page, address], null),
            Hint = (text, _) => hint = text,
            WriteInstanceSetting = (_, _, _) => writes++
        };
        var controller = new ClassicWindowing.LegacyMainWindowController<classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData>(new(), host);
        bool hadCache = cache.TryRemove("", out object? oldCache);
        try {
            app.Resources = new classic::PCL.ClassicApplicationResources();
            settingsHost.Identify = () => identify;
            settingsHost.ReadRegistry = (_, key, fallback) => {
                if (key != "LfSkinSites") return fallback;
                reads++;
                return encrypted;
            };
            settingsHost.WriteRegistry = (_, _, _) => writes++;
            settingsHost.OpenRegistry = (_, _, _) => { writes++; return null; };
            settingsHost.WriteIni = (_, _, _) => writes++;

            var invalid = Drop(prefix + Uri.EscapeDataString("http://classic-skin.invalid/api/yggdrasil"));
            Native.Check(invalid.Handled && form is null && reads == 0 && hint?.Contains("HTTPS", StringComparison.Ordinal) == true,
                "The classic drop accepted an insecure external verification address.");
            var accepted = Drop(prefix + Uri.EscapeDataString(server));
            Native.Check(accepted.Handled && accepted.Effects == DragDropEffects.Copy && form is not null && reads == 1,
                "A browser Unicode Yggdrasil card did not reach the classic external login form.");
            string Field(string name) => ((classic::PCL.MyTextBox)Native.Get(form!, name)!).Text;
            Native.Check(Field("_server") == server && Field("_siteName") == "Fixture Skin Site" && Field("_user") == "" &&
                ((PasswordBox)Native.Get(form!, "_password")!).Password == "" && writes == 0,
                "The classic external login form did not prefill the server safely without reusing credentials or writing settings.");
            Console.WriteLine("PASS classic Yggdrasil card: native drop, existing site name, fresh credentials and no settings writes.");
        }
        finally {
            (settingsHost.Identify, settingsHost.ReadRegistry, settingsHost.WriteRegistry, settingsHost.OpenRegistry, settingsHost.WriteIni) = oldPorts;
            if (hadCache) cache[""] = oldCache!;
            else cache.TryRemove("", out _);
            app.Resources = resources;
        }

        DragEventArgs Drop(string text)
        {
            var data = new DataObject(DataFormats.UnicodeText, text, autoConvert: false);
            var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), Native.Flags, null,
                [data, DragDropKeyStates.None, DragDropEffects.Copy, target, new Point()], null)!;
            args.RoutedEvent = DragDrop.PreviewDropEvent;
            controller.PreviewDrop(target, args);
            return args;
        }
    }

    /// <summary>The classic Java rows reuse the workbench distribution marks and labels.</summary>
    private static void CheckJavaVendors()
    {
        var (name, logo) = classic::PCL.GlassPresentationSession.ClassicJavaVendor("temurin");
        Native.Check(name == "Eclipse Temurin" && logo is not null, "A known distribution must resolve to its name and colour mark.");
        Native.Check(classic::PCL.GlassPresentationSession.ClassicJavaVendor("some-unknown-build").Logo is null,
            "An unknown distribution must fall back to the classic Java glyph (no mark).");
        Native.Check(classic::PCL.GlassPresentationSession.ClassicJavaMajor(new Version(1, 8, 0)) == 8 &&
            classic::PCL.GlassPresentationSession.ClassicJavaMajor(new Version(21, 0, 5)) == 21, "Java majors must read both version schemes.");
    }

    /// <summary>Classic controls are keyboard tab stops with a focus ring and expose UI Automation patterns.</summary>
    private static void CheckControlAccess()
    {
        // Arrange
        var button = new classic::PCL.MyButton { Text = "测试按钮" };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var check = new classic::PCL.MyCheckBox { Text = "测试选项" };
        var radio = new classic::PCL.MyRadioBox { Text = "测试单选" };

        // Act
        AutomationPeer buttonPeer = UIElementAutomationPeer.CreatePeerForElement(button);
        ((IInvokeProvider)buttonPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        var toggle = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(check).GetPattern(PatternInterface.Toggle);
        toggle.Toggle();
        var select = (ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(radio).GetPattern(PatternInterface.SelectionItem);
        select.Select();

        // Assert
        Native.Check(buttonPeer.GetAutomationControlType() == AutomationControlType.Button && buttonPeer.GetName() == "测试按钮",
            "A classic button must expose its text to UI Automation as a button.");
        Native.Check(clicks == 1, "Invoking a classic button through UI Automation must run its click once.");
        Native.Check(check.Checked && toggle.ToggleState == ToggleState.On, "Toggling a classic check box through UI Automation must check it.");
        Native.Check(radio.Checked && select.IsSelected, "Selecting a classic radio box through UI Automation must check it.");
        foreach (FrameworkElement control in new FrameworkElement[] { button, check, radio })
            Native.Check(control.Focusable && KeyboardNavigation.GetIsTabStop(control) && control.FocusVisualStyle is not null,
                $"{control.GetType().Name} must be a keyboard tab stop with a focus ring.");
        Native.Check(button.PanFore.CornerRadius.TopLeft == classicPresentation::PCLLF.Presentation.Controls.ClassicTheme.ControlRadius,
            "The refreshed classic button must use the shared control corner radius.");
    }

    private static void CheckResource(string assembly, string page)
    {
        using var baml = Application.GetResourceStream(new Uri($"/{assembly};component/{page}.xaml", UriKind.Relative))?.Stream;
        Native.Check(baml is { Length: > 0 }, $"Classic WPF component is missing: {assembly}/{page}");
    }
}
