// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceDetailLoaderFilterChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        CheckModern(environment);
        CheckClassic();
        CheckDownloadProgress();
        CheckModernVersionActions();
        CheckModernDeepScrollWallpaper();
        environment.AssertNoForbiddenIo();
    }

    private static void CheckModernVersionActions() {
        var root = new Grid();
        root.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var resources = new GlassPageResources(root);
        resources.ApplyPalette();
        var row = new GlassResourceVersionRow(resources);
        root.Children.Add(row);
        var version = File<ResourceVersion>("PackFile", "1.21.1", ModLoaders.Fabric);
        row.Configure(version, "Fixture modpack", ModBase.PathImage + "ReleaseTypes/Release.png");
        int installed = 0, saved = 0;
        row.Handle = (_, _) => installed++;
        row.ShowSave((sender, _) => {
            Native.Check(sender is Button { Parent: GlassResourceVersionRow parent } &&
                ReferenceEquals(parent.Tag, version), "Save action lost the version row expected by the downloader.");
            saved++;
        });
        Native.Check(row.Children.Count == 1, "An unvisited version row constructed its save button.");
        double saveSlot = row.ColumnDefinitions[1].Width.Value;
        void Hover(bool over) {
            row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) {
                RoutedEvent = over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
            });
        }
        Hover(true);
        var save = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "另存为");
        Native.Check(save.Visibility == Visibility.Visible && save.Content is System.Windows.Shapes.Path &&
            ReferenceEquals(row.Background, row.TryFindResource("GlassPresentationHoverBand")),
            "Modpack version hover must use the shared band and show the compact save action.");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(saved == 1 && installed == 1, "Install and save actions did not stay independent.");
        Hover(false);
        Native.Check(save.Visibility == Visibility.Hidden && row.Background == Brushes.Transparent &&
            row.ColumnDefinitions[1].Width.Value == saveSlot, "Leaving the row changed its layout or left hover chrome visible.");
        var ordinary = new GlassResourceVersionRow(resources);
        root.Children.Add(ordinary);
        ordinary.Configure(version, "Fixture resource", ModBase.PathImage + "ReleaseTypes/Release.png");
        Native.Check(ReferenceEquals(((Image)Native.Get(row, "_logo")!).Source, ((Image)Native.Get(ordinary, "_logo")!).Source),
            "Matching release icons were decoded separately for identical version rows.");
    }

    private static void CheckModernDeepScrollWallpaper()
    {
        object[] arguments = Arguments(new ResourceProject(ProjectMetadata()));
        arguments[2] = "";
        arguments[3] = ModLoaders.None;
        using var page = new GlassResourceDetailPage(null!, arguments);
        const int width = 840, height = 560;
        var colors = new DrawingVisual();
        using (DrawingContext drawing = colors.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Crimson, null, new Rect(0, 0, width / 2, height));
            drawing.DrawRectangle(Brushes.DeepSkyBlue, null, new Rect(width / 2, 0, width / 2, height));
        }
        var wallpaper = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        wallpaper.Render(colors);
        wallpaper.Freeze();
        var image = new Image { Source = wallpaper, Stretch = Stretch.Fill };
        var root = new Grid { Width = width, Height = height, Children = { image, page } };
        if (!GlassMaterial.AllowsTransparency(root)) return;
        GlassMaterial.SetWallpaperSource(root, wallpaper);
        GlassMaterial.SetWallpaperHost(root, image);
        var window = new Window {
            Width = width, Height = height, Left = -26000, Top = -26000, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Content = root
        };
        try {
            page.Open(loadData: false);
            var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
            loader.Output = (from minor in Enumerable.Range(8, 14)
                             from patch in Enumerable.Range(1, 6)
                             let version = $"1.{minor}.{patch}"
                             select File<ResourceVersion>(version, version, ModLoaders.Forge | ModLoaders.Fabric)).ToList();
            object controller = Native.Get(page, "_detail")!;
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var panel = (Panel)Native.Get(page, "_groups")!;
            var cards = panel.Children.OfType<GlassResourceVersionCard>().ToArray();
            Native.Check(cards.Length >= 120, "The deep-scroll fixture did not create a long resource version list.");
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Rect?[] previousSamples = cards.Select(BrushViewport).ToArray();

            foreach (int index in new[] { 0, 16, 42, 85, 120, cards.Length - 5, 42, 0 })
            {
                var surface = (GlassSurface)cards[index].Content;
                double position = surface.TranslatePoint(new Point(), root).Y + page.Scroll.VerticalOffset;
                double offset = Math.Clamp(position - 175, 0, page.Scroll.ScrollableHeight);
                page.Scroll.ScrollToVerticalOffset(offset);
                VisualAssetChecks.Pump(() => Math.Abs(page.Scroll.VerticalOffset - offset) < 1.1, "scroll resource details to " + cards[index].Title);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                double center = surface.TranslatePoint(new Point(0, surface.ActualHeight / 2), root).Y;
                var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                rendered.Render(root);
                Rect?[] currentSamples = cards.Select(BrushViewport).ToArray();
                int updates = currentSamples.Where((sample, i) => sample != previousSamples[i]).Count();
                int visibleCards = cards.Count(card => {
                    double top = card.TranslatePoint(new Point(), root).Y;
                    return top < height && top + card.ActualHeight > 0;
                });
                Native.Check(updates <= visibleCards, $"Scrolling updated {updates} wallpaper samples for {visibleCards} visible version cards.");
                previousSamples = currentSamples;
                var left = new byte[4];
                var right = new byte[4];
                rendered.CopyPixels(new Int32Rect(width * 3 / 8, (int)center, 1, 1), left, 4, 0);
                rendered.CopyPixels(new Int32Rect(width * 5 / 8, (int)center, 1, 1), right, 4, 0);
                Native.Check(left[2] > right[2] + 24 && right[0] > left[0] + 24,
                    $"The resource detail card lost its frost sample at offset {offset:F0} ({cards[index].Title}). " +
                    $"Red {left[2]}/{right[2]}, blue {left[0]}/{right[0]}.");
                var transition = new byte[16];
                rendered.CopyPixels(new Int32Rect(width / 2 - 2, (int)center, 4, 1), transition, 16, 0);
                Native.Check(Math.Abs(transition[2] - transition[14]) < 36,
                    $"The resource detail card showed a sharp wallpaper edge after scrolling to {cards[index].Title}.");
            }
            Console.WriteLine($"PASS wallpaper frost through {cards.Length} download detail cards at eight down/up scroll positions.");
        } finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }

        static Rect? BrushViewport(GlassResourceVersionCard card) {
            object material = Native.Get(card.Content, "_material")!;
            object plane = Native.Get(material, "_wallpaper")!;
            return (Native.Get(plane, "_brush") as ImageBrush)?.Viewport;
        }
    }

    private static void CheckDownloadProgress()
    {
        var version = Files<ResourceVersion>()[0];
        Native.Check(ModDownloadInstaller.MatchesEnvironment(version, "1.21.1", ModLoaders.Forge) &&
            !ModDownloadInstaller.MatchesEnvironment(version, "1.20.1", ModLoaders.Forge) &&
            !ModDownloadInstaller.MatchesEnvironment(version, "1.21.1", ModLoaders.NeoForge),
            "Basic compatibility must require both Minecraft and loader matches, including multi-loader files.");
        try {
            ModDownloadInstaller.ModTarget("mods", "../outside.jar");
            throw new InvalidOperationException("Direct download accepted a path outside mods.");
        } catch (IOException) { }

        int runs = 0;
        var view = new ModDownloadProgressView("Fixture", true, true, panel => {
            runs++;
            return Task.CompletedTask;
        });
        Native.Check(view.Children[0] is BlockCurveLoader { IsActive: true } && !view.Children.OfType<ProgressBar>().Any(),
            "Modern Mod checks must reuse the workspace loading icon.");
        var request = new ModMain.MyMsgBoxConverter { Title = "正在检测 Mod", Text = "",
            Button1 = "跳过兼容性检测", Button2 = "取消下载", ContentFactory = () => view };
        using var dialog = Native.Dialog(request);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Native.Call(dialog.GetType(), "Invoke", dialog, 1);
        Native.Check(runs == 0 && !request.IsExited && view.Compatibility.IsCancellationRequested &&
            !view.Cancellation.IsCancellationRequested, "Skip dismissed prerequisite checks or blocked the first render.");
        VisualAssetChecks.Pump(() => request.IsExited, "automatic download check dialog completion");
        Native.Check(runs == 1 && view.Completed && view.Failure is null, "Skip must finish required checks exactly once.");
        view.Detach();

        var canceled = new ModDownloadProgressView("Canceled", false, true, _ => { runs++; return Task.CompletedTask; });
        canceled.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        canceled.Detach();
        VisualAssetChecks.Drain();
        Native.Check(!canceled.Completed && canceled.Cancellation.IsCancellationRequested && runs == 1,
            "A dismissed check started late or submitted a download.");
    }

    private static void CheckModern(FixtureEnvironment environment)
    {
        using var page = new GlassResourceDetailPage(null!, Arguments(new ResourceProject(ProjectMetadata())));
        page.Open(loadData: false);
        var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
        loader.Output = Files<ResourceVersion>();
        object controller = Native.Get(page, "_detail")!;
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        var versions = (Panel)Native.Get(page, "_filtration")!;
        var loaders = (Panel)Native.Get(page, "_loaderFiltration")!;
        var results = (Panel)Native.Get(page, "_groups")!;
        Check(versions, loaders, results,
            panel => panel.Children.OfType<RadioButton>().Single(button => button.IsChecked == true).Content.ToString()!,
            (panel, text) => {
                var button = panel.Children.OfType<RadioButton>().Single(candidate => Equals(candidate.Content, text));
                button.IsChecked = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            },
            panel => panel.Children.OfType<GlassResourceVersionCard>().Select(card => card.Title).ToArray());
        loader.Output.RemoveAll(file => file.Id == "older");
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        CheckSingleVersion(versions, loaders, (FrameworkElement)Native.Get(page, "_filterCard")!);
        var downloads = (ResourceDetailDownloadHost<ModLoader.LoaderBase, ModNet.NetFile, ResourceVersion, ModMinecraft.McInstance>)
            Native.Get(controller, "download")!;
        var selected = BackupResourceChecks.Instance(Path.Combine(environment.Data, "versions", "selected"));
        var target = BackupResourceChecks.Instance(Path.Combine(environment.Data, "versions", "target"));
        var rows = new StackPanel { Tag = Files<ResourceVersion>() };
        Native.Call(controller.GetType(), "InitializeStackResourceVersions", controller, rows);
        var row = rows.Children.OfType<GlassResourceVersionRow>().First();
        int picked = 0, blocked = 0, submitted = 0;
        var installs = new List<ModMinecraft.McInstance?>();
        downloads.SelectedInstance = () => selected;
        downloads.InstallMod = (_, _, leaf, _, instance) => {
            Native.Check(Path.GetFileName(leaf) == leaf && leaf.EndsWith(".jar"), "Expected a safe Mod leaf.");
            installs.Add(instance);
        };
        downloads.CachedFolders = new ResourceDownloadFolderHistory();
        string destination = Path.Combine(selected.PathIndie, "mods", "nested", "test.jar");
        downloads.SaveFile = (_, _, _, _) => { picked++; return destination; };
        downloads.Hint = (_, kind) => { if (kind == 1) blocked++; };
        downloads.NetFile = (_, _, _, _, _) => { submitted++; throw new InvalidOperationException(); };
        void Install() => ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Install();
        Native.Set(controller, "DownloadTargetInstance", target);
        Install();
        Native.Check(picked == 0 && installs.SequenceEqual([selected, target]), "Click did not directly use the selected or explicit instance.");
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
        var save = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "另存为");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        destination = Path.Combine(target.PathIndie, "MODS", "test.jar");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(picked == 2 && blocked == 2 && installs.Count == 2 && submitted == 0 &&
            !ResourceDownloadFolderHistory.IsModDestination(Path.Combine(selected.PathIndie, "mods-old", "test.jar"),
                Path.Combine(selected.PathIndie, "mods")), "Save As did not enforce the mods directory boundary.");
    }

    private static void CheckClassic()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        var originalWindow = classic::PCL.ModMain.FrmMain;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var window = (classic::PCL.FormMain)RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.FormMain));
            window.PageCurrent = new classic::PCL.FormMain.PageStackData {
                Page = classic::PCL.FormMain.PageType.ResourceDetail,
                Additional = Arguments(new classic::PCL.ResourceProject(ProjectMetadata()))
            };
            classic::PCL.ModMain.FrmMain = window;
            var page = new classic::PCL.PageDownloadResourceDetail();
            var translate = (FrameworkElement)page.FindName("BtnIntroTranslate");
            var actions = (WrapPanel)translate.Parent;
            var notes = actions.Children.OfType<classic::PCL.MyButton>().Single(button => button.Text == "资源备注");
            foreach (int width in new[] { 850, 640 }) {
                actions.Measure(new Size(width, double.PositiveInfinity));
                actions.Arrange(new Rect(0, 0, width, actions.DesiredSize.Height));
                var end = translate.TranslatePoint(new Point(translate.ActualWidth, translate.ActualHeight), actions);
                var start = notes.TranslatePoint(new Point(), actions);
                Native.Check(width == 850 ? start.X - end.X >= 19 : start.Y - end.Y >= 7,
                    $"Translate and note actions are too close at width {width}.");
            }
            var loader = (classic::PCL.ModLoader.LoaderTask<int, List<classic::PCL.ResourceVersion>>)Native.Get(page, "ResourceFileLoader")!;
            loader.Output = Files<classic::PCL.ResourceVersion>();
            object controller = Native.Property(page.GetType(), "Service").GetValue(page)!;
            Native.Call(controller.GetType(), "LoadPageArguments", controller);
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var loaders = (Panel)page.FindName("PanLoaderFilter");
            Check(page.PanFilter, loaders, page.PanResults,
                panel => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Checked).Text,
                (panel, text) => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Text == text).PerformClick(),
                panel => panel.Children.OfType<classic::PCL.MyCard>().Select(card => card.Title).ToArray());
            loader.Output.RemoveAll(file => file.Id == "older");
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            CheckSingleVersion(page.PanFilter, loaders, page.CardFilter);
            foreach (var type in new[] { ResourceTypes.Mod, ResourceTypes.Map, ResourceTypes.DataPack, ResourceTypes.Shader, ResourceTypes.ResourcePack, ResourceTypes.ModPack }) {
                var file = Files<classic::PCL.ResourceVersion>()[0];
                file.ResourceType = type;
                var rows = new StackPanel { Tag = new List<classic::PCL.ResourceVersion> { file } };
                Native.Set(controller, "TargetResourceType", type);
                Native.Call(controller.GetType(), "InitializeStackResourceVersions", controller, rows);
                var row = rows.Children.OfType<classic::PCL.MyVirtualizingElement<classic::PCL.MyListItem>>().First().Init();
                Native.Check(row.Buttons.Single().ToolTip?.ToString() == "另存为", $"Classic {type} row lost Save As.");
            }
            var progress = new classic::PCL.ModDownloadProgressView("Fixture", true, true, _ => Task.CompletedTask);
            Native.Check(progress.Children[0] is classic::PCL.MyLoading { ShowProgress: false } && !progress.Children.OfType<ProgressBar>().Any(),
                "Classic Mod checks must reuse the classic loading icon.");
            var request = new classic::PCL.ModMain.MyMsgBoxConverter { Title = "正在检测 Mod", Text = "",
                Button1 = "跳过兼容性检测", Button2 = "取消下载", ContentFactory = () => progress };
            var dialog = new classic::PCL.MyMsgText(request);
            dialog.Btn1_Click();
            Native.Check(!request.IsExited && progress.CompleteDialog is not null && progress.Compatibility.IsCancellationRequested &&
                !progress.Cancellation.IsCancellationRequested, "Classic Skip must keep the prerequisite dialog active.");
            progress.Detach();
        }
        finally {
            classic::PCL.ModMain.FrmMain = originalWindow;
            application.Resources = originalResources;
        }
    }

    private static void CheckSingleVersion(Panel versions, Panel loaders, FrameworkElement card)
    {
        Native.Check(versions.Visibility == Visibility.Collapsed && loaders.Visibility == Visibility.Visible &&
            card.Visibility == Visibility.Visible && loaders.Children.Count == 4,
            "A mod with one Minecraft version must still offer loader filtering.");
    }

    private static void Check(Panel versions, Panel loaders, Panel results,
        Func<Panel, string> selected, Action<Panel, string> choose, Func<Panel, string[]> titles)
    {
        Native.Check(loaders.Visibility == Visibility.Visible && loaders.Children.Count == 4 &&
            selected(versions) == "1.21.1" && selected(loaders) == "Fabric", "The details page did not preselect the target version and loader.");
        Native.Check(titles(results).SequenceEqual(["Fabric 1.21.1（所选版本）"]), "The loaded version groups did not respect the initial loader.");
        choose(loaders, "Forge");
        Native.Check(selected(versions) == "1.21.1" && selected(loaders) == "Forge" &&
            titles(results).SequenceEqual(["Forge 1.21.1"]), "A multi-loader file appeared under a different loader or lost the selected Minecraft version.");
        choose(versions, "1.20.1");
        Native.Check(selected(loaders) == "Forge" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Changing Minecraft version cleared or bypassed the loader selection.");
        choose(loaders, "NeoForge");
        Native.Check(results.Children.Count == 0, "An unavailable loader/version combination retained unrelated versions.");
        choose(loaders, "全部加载器");
        Native.Check(selected(versions) == "1.20.1" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Clearing the loader also cleared the Minecraft version filter.");
    }

    private static object[] Arguments(ResourceProjectModelData project) =>
        [project, new List<string>(), "1.21.1", ModLoaders.Fabric, ResourceTypes.Mod, null!];

    private static JObject ProjectMetadata() => new() {
        ["Id"] = "fixture-loader-detail", ["Platform"] = (int)ResourcePlatforms.Modrinth,
        ["Types"] = (int)ResourceTypes.Mod, ["RawName"] = "Loader filter fixture",
        ["Slug"] = "fixture-loader-detail", ["LastUpdate"] = new DateTime(2026, 11, 20), ["DownloadCount"] = 0,
        ["Description"] = "Offline fixture", ["Website"] = "https://example.invalid/fixture",
        ["ModLoaders"] = (int)(ModLoaders.Fabric | ModLoaders.NeoForge | ModLoaders.Forge),
        ["Tags"] = new JArray()
    };

    private static List<TVersion> Files<TVersion>() where TVersion : ResourceVersionModelData, new() =>
        [File<TVersion>("both", "1.21.1", ModLoaders.Forge | ModLoaders.Fabric), File<TVersion>("older", "1.20.1", ModLoaders.Forge),
            File<TVersion>("neo", "1.21.1", ModLoaders.NeoForge)];

    private static TVersion File<TVersion>(string id, string version, ModLoaders loaders) where TVersion : ResourceVersionModelData, new() =>
        new() { Id = id, FileName = id + ".jar", Display = id, GameVersions = [version], ModLoaders = loaders,
            ResourceType = ResourceTypes.Mod, ReleaseTypeCode = (int)ResourceReleaseTypes.Release, ReleaseDate = new DateTime(2026, 11, 20) };
}
