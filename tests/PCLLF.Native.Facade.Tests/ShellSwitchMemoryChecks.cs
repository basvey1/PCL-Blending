extern alias classic;
extern alias classicPresentation;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using Classic = classic::PCLLF.Classic.ClassicFrontend;
using ClassicWindow = classic::PCL.FormMain;
using ClassicFrost = classicPresentation::PCLLF.Presentation.Controls.ClassicFrost;
using ClassicView = classicPresentation::PCLLF.Presentation.Windowing.LegacyMainWindowView;
using ClassicHost = classicPresentation::PCLLF.Presentation.Windowing.LegacyMainWindowHost<
    classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData>;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellSwitchMemoryChecks {
    internal static void Run(FixtureEnvironment environment) {
        const int cycles = 8;
        var retired = new List<WeakReference>(cycles * 2);
        for (int pass = 0; pass < cycles; pass++) {
            retired.Add(CheckModernMotion());
            retired.Add(CheckClassicRelease(checkFarewell: pass == 0));
        }
        VisualAssetChecks.Drain();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        VisualAssetChecks.Drain();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        int retained = retired.Count(reference => reference.IsAlive);
        Native.Check(retained == 0, $"{retained} detached shell fixtures remained reachable after repeated switches: " +
            string.Join(", ", retired.Select((reference, i) => reference.Target is { } item ? $"{item.GetType().Name} pass {i/2}" : null)
                .Where(name => name is not null)));
        Console.WriteLine($"PASS shell switch release: {cycles} cycles, no retained fixture windows/views.");
        environment.AssertNoForbiddenIo();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CheckModernMotion() {
        var view = new GlassLauncherView();
        try {
            var body = (FrameworkElement)view.FindName("BodyFrame");
            var root = (Grid)view.FindName("ShellRoot");
            var surface = (Border)view.FindName("MainSurface");
            int originalLayers = root.Children.Count;
            Transform original = body.RenderTransform;
            view.PrepareShellSwitchEnter();
            Native.Check(surface.Opacity == 0 && body.Opacity == 0, "The prepared workbench still paints a window fill.");
            var scale = body.RenderTransform;
            var depth = (double[])Native.Get(view, "_depth")!;
            for (int i = 1; i <= 20; i++) {
                Array.Fill(depth, i / 20d);
                Native.Call(typeof(GlassLauncherView), "ApplyDepth", view);
                if (i == 8)
                    Native.Check(body.Opacity is > .1 and < .9 && root.Children.Count == originalLayers,
                        "The workbench should crossfade without painting a black overlay.");
            }
            Native.Check(scale is ScaleTransform && ReferenceEquals(body.RenderTransform, scale),
                "The workbench replaced its scale on every animation frame.");
            view.ResetShellSwitch();
            Native.Check(ReferenceEquals(body.RenderTransform, original) && surface.Opacity == 1 && body.Opacity == 1,
                "Resetting switch motion did not restore the original transform and opacity.");
            return new WeakReference(view);
        } finally { view.Dispose(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CheckClassicRelease(bool checkFarewell) {
        var application = Application.Current;
        var resources = application.Resources;
        var previousMainWindow = application.MainWindow;
        var previous = classic::PCL.ModMain.FrmMain;
        var previousLeft = classic::PCL.ModMain.FrmLaunchLeft;
        var previousRight = classic::PCL.ModMain.FrmLaunchRight;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            Action<ClassicHost> configure = host => {
                host.ThemeRefresh = _ => { };
                host.ApplyPackVisibility = _ => { };
                host.IsAdmin = () => false;
                host.PackEnabled = () => false;
                host.StartFolderLoader = () => { };
                host.RefreshHidden = () => { };
                host.RefreshBackground = (_, _) => { };
                host.ThemeRefreshMain = () => { };
                host.StartAnimationLoop = () => { };
                host.StartMainTimer = () => { };
                host.JavaInitialize = () => { };
                host.StartClientList = () => { };
            };
            var window = (ClassicWindow)Activator.CreateInstance(typeof(ClassicWindow), Native.Flags, null, [configure, true], null)!;
            var background = (Panel)window.FindName("ImgBack");
            var video = Native.Property(typeof(ClassicWindow).Assembly.GetType("PCL.GlassVideoWallpaper", true)!, "Brush");
            var brush = new ImageBrush(new DrawingImage());
            video.SetValue(null, brush);
            background.Background = brush;
            try {
                var panel = (Grid)window.FindName("PanForm");
                int originalLayers = panel.Children.Count;
                Classic.PrepareSwitchEnter(window);
                var frame = (FrameworkElement)window.FindName("BorderForm");
                Native.Check(frame.Opacity == 0 && panel.Children.Count == originalLayers,
                    "The classic frame should fade directly without a black overlay.");
                Transform scale = frame.RenderTransform;
                Classic.PrepareSwitchEnter(window);
                Native.Check(ReferenceEquals(frame.RenderTransform, scale), "The classic switch replaced its frame transform.");
                if (checkFarewell && SystemParameters.ClientAreaAnimation) CheckClassicFarewell(window, background);
            } finally { Classic.CloseForSwitch(window); }
            Native.Check(video.GetValue(null) is null && background.Background is null,
                "Closing the classic frontend retained an outgoing wallpaper brush.");
            return new WeakReference(window);
        } finally {
            application.Resources = resources;
            application.MainWindow = previousMainWindow;
            classic::PCL.ModMain.FrmMain = previous;
            classic::PCL.ModMain.FrmLaunchLeft = previousLeft;
            classic::PCL.ModMain.FrmLaunchRight = previousRight;
        }
    }

    private static void CheckClassicFarewell(ClassicWindow window, Panel background) {
        // Render the real frame and wallpaper without the launch pages starting instance loaders.
        ((Border)window.FindName("PanMainLeft")).Child = null;
        ((Border)window.FindName("PanMainRight")).Child = null;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Left = window.Top = -30000;
        window.Width = Math.Max(window.MinWidth, 900);
        window.Height = Math.Max(window.MinHeight, 560);
        window.Show();
        VisualAssetChecks.Pump(() => window.IsLoaded, "the classic close fixture to load");
        CheckClassicFrostMotion(window);
        if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 }) {
            var drawing = new DrawingGroup();
            using (var context = drawing.Open()) {
                context.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue, Colors.Moccasin, 30), null, new Rect(0, 0, 980, 560));
                for (int i = 0; i < 8; i++) context.DrawRoundedRectangle(Brushes.AliceBlue, null,
                    new Rect(24 + i * 125, 22 + (i % 3) * 82, 54, 300), 18, 18);
            }
            background.Background = new ImageBrush(new DrawingImage(drawing));
            ((Grid)window.FindName("PanTitle")).Background = new LinearGradientBrush(Colors.SteelBlue, Colors.RoyalBlue, 0);
        }
        CheckLaunchLogWindow(window);
        var frame = (Grid)window.FindName("PanBack");
        var view = (ClassicView)Native.Call(typeof(ClassicWindow), "CreateWindowView", window)!;
        var motion = classic::PCL.Settings.Entries["UiSkipWindowAnimations"].ValueCache;
        bool cached = motion.TryGetValue("", out var savedMotion);
        try {
            motion[""] = true;
            int exits = 0;
            Native.Check(view.PlayClose!(() => exits++) && exits == 1 && Native.Get(window, "_farewell") is null,
                "Classic skip-close must finish immediately without starting either close animation.");
        } finally {
            if (cached) motion[""] = savedMotion!;
            else motion.TryRemove("", out _);
        }
        bool completed = false;
        Native.Check(view.PlayClose!(() => {
            Native.Check(frame.Opacity == 0 && background.Background is not null,
                "The classic wallpaper tree was still visible when the close callback ran.");
            completed = true;
        }), "The loaded classic window could not play the close animation.");
        object? animation = Native.Get(window, "_farewell");
        Native.Check(view.PlayClose!(() => throw new InvalidOperationException("Classic close scheduled a second completion.")) &&
            animation is not null && ReferenceEquals(Native.Get(window, "_farewell"), animation),
            "A second close request replaced the classic frost dissolve.");
        VisualAssetChecks.Pump(() => frame.OpacityMask is not null, "the classic frame dissolve mask");
        VisualAssetChecks.Pump(() => completed, "the classic close animation to finish");
        Console.WriteLine("PASS classic closing mask and final wallpaper hide.");
    }

    internal static void CheckLaunchLogWindow(Window launcher) {
        var type = launcher.GetType().Assembly.GetType("PCL.MinecraftLaunchLogWindow", true)!;
        var window = (Window)Activator.CreateInstance(type, Native.Flags, null, [launcher, "Fixture"], null)!;
        var output = (ListBox)Native.Get(window, "_output")!;
        var log = (PCLCS.MinecraftLaunchLog)Native.Get(window, "_log")!;
        var shownText = type.GetProperty("DisplayedText", Native.Flags)!;
        string Shown() => (string)shownText.GetValue(window)!;
        ScrollViewer Scroller() => Descendants(output).OfType<ScrollViewer>().First();
        Native.Check(!window.ShowActivated && window.Owner is null, "The log would activate or stay above the launcher.");
        window.ShowInTaskbar = false;
        try {
            var work = new Int32Rect(-31000, -31000, 2100, 1300);
            var dpi = VisualTreeHelper.GetDpi(launcher);
            var launcherHandle = new System.Windows.Interop.WindowInteropHelper(launcher).Handle;
            var anchor = (nint)Native.Call(type, "BehindLauncher", null, launcherHandle)!;
            Native.Call(type, "ShowBehindLauncher", window, launcherHandle, work, dpi);
            var logHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            nint Next(nint handle) => (nint)Native.Call(type, "GetWindow", null, handle, 2u)!;
            Native.Check(!window.IsActive && (launcher.Topmost || Next(anchor) == logHandle),
                $"Log placement active={window.IsActive} main={launcherHandle} anchor={anchor} log={logHandle} next={Next(launcherHandle)} afterLog={Next(logHandle)} afterAnchor={Next(anchor)}.");
            var bounds = (Int32Rect)Native.Call(type, "LogBounds", null, new Int32Rect(-1920, 30, 1920, 1040), new DpiScale(1.25, 1.25))!;
            Native.Check(bounds.X + bounds.Width == -20 && bounds.Y + bounds.Height == 1050, "Log ignored the launcher monitor work area or DPI.");
            var export = (FrameworkElement)Native.Get(window, "_exportButton")!;
            Native.Check(export.IsVisible && export.IsEnabled, "Early launch output must be exportable before Java starts.");
            log.Write("--accessToken fixture-secret");
            log.Write("fixture-stdout");
            log.Write("[12:34:56] [Render thread/WARN]: fixture-warning");
            VisualAssetChecks.Pump(() => Shown().Contains("fixture-warning"), "the independent Minecraft log window to flush");
            Native.Check(output.ActualWidth > 200 && output.ActualHeight > 100 &&
                !Shown().Contains("fixture-secret") && window.Title.Contains("Fixture"), "Unusable or unfiltered launch output.");
            // Each part of a game line takes its own colour: the time, the thread, the level and the message differ.
            window.UpdateLayout();
            // The prefix (time, thread, level) and the message are separate columns, so wrapping never runs under the time.
            var warning = Descendants(output).OfType<Grid>().Where(row => row.GetType().Name == "LaunchLogLineView")
                .Select(row => row.Children.OfType<TextBlock>().SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Run>()).ToList())
                .FirstOrDefault(runs => string.Concat(runs.Select(run => run.Text)).Contains("fixture-warning"));
            Native.Check(warning is not null && warning.Select(run => ((SolidColorBrush)run.Foreground).Color).Distinct().Count() >= 3,
                "The game line was not split into coloured parts.");
            // Hit-test actual text, including the coloured, separately laid-out timestamp and message.
            object Position(string part, int column) {
                var run = Descendants(output).OfType<TextBlock>().SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Run>())
                    .First(r => r.Text.Contains(part));
                var pointer = run.ContentStart.GetPositionAtOffset(run.Text.IndexOf(part, StringComparison.Ordinal) + column)!;
                var bounds = pointer.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                Point p = ((TextBlock)run.Parent).TranslatePoint(new Point(bounds.X + .1, bounds.Y + bounds.Height / 2), output);
                return Native.Call(type, "PositionAt", window, p)!;
            }
            string Copy(bool selection) => (string)Native.Call(type, "CopyText", window, selection)!;
            var start = Position("fixture-stdout", 8);
            var end = Position("fixture-warning", 7);
            Native.Call(type, "SelectRange", window, end, start);
            Native.Check(Copy(true) == "stdout" + Environment.NewLine + "[12:34:56] [Render thread/WARN]: fixture" &&
                Copy(false).Contains("fixture-warning") && !Copy(false).Contains("fixture-secret"),
                $"Reverse multi-line selection or full-log copy failed: [{Copy(true)}]");
            window.UpdateLayout();
            Native.Call(type, "SelectRange", window, Position("12:34", 1), Position("12:34", 4));
            Native.Check(Copy(true) == "2:3", "A partial selection inside the prefix lost character offsets.");
            // Filtering by kind keeps the warning and hides the plain output.
            var setKinds = type.GetMethod("SetShownKinds", Native.Flags)!;
            var kindType = type.Assembly.GetType("PCL.LaunchLogKind", true)!;
            setKinds.Invoke(window, [Enum.Parse(kindType, "Warn")]);
            Native.Check(Copy(true) == "" && Copy(false).Contains("fixture-stdout"), "Filtering lost hidden lines from toolbar copy.");
            Native.Check(Shown().Contains("fixture-warning") && !Shown().Contains("fixture-stdout"), "The kind filter did not filter the log.");
            setKinds.Invoke(window, [Enum.Parse(kindType, "All")]);
            Native.Check(Shown().Contains("fixture-stdout"), "Showing all kinds again lost lines.");
            var root = (Grid)window.Content;
            var wrap = (FrameworkElement)Native.Get(window, launcher is ClassicWindow ? "_wrapCheck" : "_wrapSwitch")!;
            Native.Check(wrap.TranslatePoint(default, root).Y > ((FrameworkElement)Native.Get(window, "_stopButton")!).TranslatePoint(default, root).Y,
                "Wrap was not moved to the filter row.");
            if (launcher is ClassicWindow) {
                var backdrop = ClassicFrost.GetBackdrop(root);
                Native.Check(backdrop is not null && ReferenceEquals(backdrop.Background, ((Panel)launcher.FindName("ImgBack")).Background),
                    "The classic log lost its wallpaper.");
                if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast) {
                    var frame = (Grid)Native.Get(window, "_entranceHost")!;
                    var overlay = frame.Children.OfType<Grid>().Single(child => Panel.GetZIndex(child) == 100);
                    var greeting = overlay.Children.OfType<StackPanel>().Single(panel =>
                        System.Windows.Automation.AutomationProperties.GetName(panel) == "欢迎使用 PCL-LF");
                    var openingFrost = Descendants(overlay).OfType<ClassicFrost>().Single();
                    Native.Check(ReferenceEquals(ClassicFrost.GetBackdrop(openingFrost), backdrop) &&
                        openingFrost.ActualWidth == backdrop!.ActualWidth && openingFrost.ActualHeight == backdrop.ActualHeight &&
                        openingFrost.TranslatePoint(default, backdrop).Y == 0 && Grid.GetRow(greeting) == 0 &&
                        greeting.TranslatePoint(default, frame).Y + greeting.ActualHeight <= 48,
                        "Classic welcome text or entrance frost crossed the title bar boundary.");
                    if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 } directory) {
                        VisualAssetChecks.Observe(570);
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(directory, "classic-splash.png"));
                        VisualAssetChecks.Pump(() => !frame.Children.Contains(overlay), "classic greeting and frost to leave");
                        Native.Check(output.IsVisible && !openingFrost.IsLoaded, "Classic log retained its entrance overlay.");
                    }
                }
            } else {
                var view = ((PCL.FormMain)launcher).GlassView;
                var wallpaper = (Image)Native.Get(window, "_wallpaper")!;
                var frame = (Grid)Native.Get(window, "_bodyFrame")!;
                var header = (GlassSurface)Native.Get(window, "_header")!;
                var rail = (GlassSurface)view.FindName("NavigationSurface");
                var card = Descendants(root).OfType<GlassSurface>().Single(surface => surface.IsAncestorOf(output));
                var centre = wallpaper.TranslatePoint(new Point(wallpaper.ActualWidth / 2, wallpaper.ActualHeight / 2), frame);
                Native.Check(ReferenceEquals(wallpaper.Source, ((Image)view.FindName("WallpaperImage")).Source) &&
                    wallpaper.Stretch == Stretch.UniformToFill && Math.Abs(centre.X - frame.ActualWidth / 2) < 1 &&
                    Math.Abs(centre.Y - frame.ActualHeight / 2) < 1, "Log wallpaper is not centred on the body.");
                Native.Check(window.AllowsTransparency && GlassMaterial.GetDesktopBackdropEnabled(window) &&
                    header.WallpaperSource is null && header.TintOpacity == rail.TintOpacity &&
                    ReferenceEquals(header.Background, rail.Background), "Log chrome lost the desktop or the live rail tint.");
                Native.Check(GlassMaterial.GetMinimumBackdropOpacity(card) >= .7 && GlassMaterial.GetOpacityMultiplier(card) == 1,
                    "Log contrast was lost or the launcher density was applied twice.");
                if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation && !view.PerformanceMode) {
                    var splash = root.Children.OfType<Grid>().Single(element => Panel.GetZIndex(element) == 100);
                    Native.Check(splash.Children[0] is GlassSurface frost && Grid.GetRow(frost) == Grid.GetRow(frame) &&
                        splash.Children.OfType<StackPanel>().Any(panel => System.Windows.Automation.AutomationProperties.GetName(panel) == "欢迎使用 PCL-LF") &&
                        frost.BlurRadius > 0 && GlassMaterial.GetMinimumBackdropOpacity(frost) >= .85 &&
                        ReferenceEquals(frost.Background, view.FindResource("GlassSplashBrush")), "The launch logo lost its neutral frost.");
                }
                if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 } directory) {
                    void Save(string stage) {
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        var ink = (SolidColorBrush)root.FindResource("GlassTextBrush");
                        VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(directory, stage + (ink.Color.R > 128 ? "-dark.png" : "-light.png")));
                    }
                    VisualAssetChecks.Observe(540);
                    Save("splash");
                    VisualAssetChecks.Observe(1500);
                    Save("log");
                }
            }
            for (int i = 0; i < 3000; i++) log.Write("line " + i);
            VisualAssetChecks.Pump(() => Shown().Contains("line 2999"), "the latest output after a burst");
            Native.Check(Shown().Contains("已略过") && !Shown().Contains("line 1000"), "The pending log was unbounded.");
            if (launcher is not ClassicWindow) {
                var follow = Descendants(root).OfType<CheckBox>().Single(box =>
                    System.Windows.Automation.AutomationProperties.GetName(box) == "自动滚动");
                var host = Native.Get(Native.Field(typeof(PCL.Settings), "Backend").GetValue(null)!, "host")!;
                var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
                Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) => {
                    if (key != "LaunchLogAutoScroll") write(path, key, value);
                }));
                try {
                    Native.Check(follow.IsChecked == true, "Automatic scrolling should start enabled.");
                    bool AtTail() => Scroller().ScrollableHeight > 0 && Scroller().VerticalOffset >= Scroller().ScrollableHeight - .5;
                    VisualAssetChecks.Pump(AtTail, "following the end of a log burst");
                    follow.IsChecked = false;
                    double before = Scroller().VerticalOffset;
                    for (int i = 0; i < 40; i++) log.Write("paused " + i);
                    VisualAssetChecks.Pump(() => Shown().Contains("paused 39"), "appending with auto-scroll off");
                    VisualAssetChecks.Drain();
                    Native.Check(!AtTail() && Math.Abs(Scroller().VerticalOffset - before) < 1,
                        $"Auto-scroll moved the log while disabled: {before} -> {Scroller().VerticalOffset} of {Scroller().ScrollableHeight}.");
                    follow.IsChecked = true;
                    VisualAssetChecks.Pump(AtTail, "resuming automatic scrolling");
                    log.Write("animated-tail");
                    VisualAssetChecks.Pump(() => Descendants(output).OfType<Grid>().Any(row =>
                        row.GetType().Name == "LaunchLogLineView" && row.Children.OfType<TextBlock>().Any(t => t.Text == "animated-tail") &&
                        (!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation || row.RenderTransform is TransformGroup)),
                        "a newly realised line with its depth transform");
                } finally { Native.Set(host, "WriteRegistry", write); }
            }
            Native.Call(type, "SetWrap", window, true, false);
            var viewport = Descendants(output).OfType<ScrollContentPresenter>().First();
            void CheckLastLine(string stage) {
                VisualAssetChecks.Observe(230);
                var last = output.ItemContainerGenerator.ContainerFromIndex(output.Items.Count - 1) as ListBoxItem;
                double edge = last?.TranslatePoint(new Point(0, last.ActualHeight), viewport).Y ?? double.NaN;
                Native.Check(edge > 0 && edge <= viewport.ActualHeight + 2,
                    $"Wrapped tail missing after {stage}: bottom={edge}, height={viewport.ActualHeight}, scroll={Scroller().VerticalOffset}/{Scroller().ScrollableHeight}.");
            }
            for (int i = 0; i < 3; i++) {
                for (int row = 0; row < 12; row++) log.Write($"[12:34:56] [Render thread/INFO]: {new string('宽', 100 + row * 18)} {i}-{row}-tail");
                VisualAssetChecks.Pump(() => Shown().Contains($"{i}-11-tail"), "appending wrapped lines");
                CheckLastLine($"batch {i}");
            }
            window.Width = 735;
            window.Height = 418;
            window.UpdateLayout();
            CheckLastLine("narrowing the window");
            log.Write(new string('x', 3600) + " long-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("long-tail"), "appending a line taller than the viewport");
            CheckLastLine("one oversized line");
            for (int row = 0; row < 200; row++) log.Write($"burst {new string('W', row + 95)} {row}-wrapped-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("199-wrapped-tail"), "a wrapped burst");
            CheckLastLine("rebuilding the visible list");
            Scroller().ScrollToVerticalOffset(Scroller().VerticalOffset - 135);
            VisualAssetChecks.Pump(() => Scroller().ScrollableHeight - Scroller().VerticalOffset > 40 &&
                !(bool)Native.Get(window, "_atTail")!, "manual scroll suspending follow despite virtualized height changes");
            log.Write("reading-above-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("reading-above-tail"), "appending while reading above the wrapped tail");
            VisualAssetChecks.Observe(150);
            Native.Check(Scroller().VerticalOffset < Scroller().ScrollableHeight - 40, "Wrapped output pulled a reader back to the tail.");
            Scroller().ScrollToBottom();
            VisualAssetChecks.Observe(160);
            log.Write("resumed-wrapped-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("resumed-wrapped-tail"), "resumed wrapped scrolling");
            CheckLastLine("manual return to bottom");
            Console.WriteLine("PASS wrapped auto-scroll: consecutive batches, narrow layout and oversized last line.");
            Scroller().ScrollToHome();
            VisualAssetChecks.Drain();
            log.Write("new-while-reading");
            VisualAssetChecks.Pump(() => Shown().Contains("new-while-reading"), "appending below a manually scrolled position");
            Native.Check(Scroller().VerticalOffset < 1, "Appending output moved the user away from older lines.");
            var sampleType = type.Assembly.GetType("PCL.GameResourceSample", true)!;
            var stateType = type.Assembly.GetType("PCL.GameProcessState", true)!;
            void Sample(string state) => Native.Call(type, "OnSample", window, Activator.CreateInstance(sampleType, Native.Flags, null,
                [Enum.Parse(stateType, state), null, null, null, null], null)!);
            var game = System.IO.Directory.CreateTempSubdirectory("PCLLF-game-log-");
            var logs = game.CreateSubdirectory("logs");
            try {
                Native.Call(log.GetType(), "WatchStarted", log, game.FullName);
                Sample("Running");
                window.UpdateLayout();
                var exportPosition = export.TranslatePoint(default, root);
                Native.Check(export.IsVisible && export.IsEnabled && export.ActualWidth > 0,
                    "Cannot capture a running game's stack.");
                Sample("Exited");
                Native.Check(export.IsVisible && export.IsEnabled, "A relay process gap disabled export.");
                Native.Call(log.GetType(), "WatchFinished", log);
                Sample("Exited");
                window.UpdateLayout();
                Native.Check(export.IsVisible && export.IsEnabled && export.TranslatePoint(default, root) == exportPosition &&
                    exportPosition.Y < wrap.TranslatePoint(default, root).Y, "Stack export moved or disappeared on exit.");
                if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 } exitDirectory) {
                    window.Width = 980;
                    window.Height = 620;
                    window.UpdateLayout();
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(exitDirectory, launcher is ClassicWindow ? "classic-exit.png" : "modern-exit.png"));
                }
                logs.Delete();
                string zip = System.IO.Path.Combine(game.FullName, "run.zip");
                try {
                    var result = log.ExportStackAsync(zip).GetAwaiter().GetResult();
                    Native.Check(result.Success, result.Message);
                    using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
                    using var reader = new StreamReader(archive.GetEntry("运行输出.log")!.Open());
                    string text = reader.ReadToEnd();
                    Native.Check(text.Contains("fixture-stdout") && text.Contains("new-while-reading") &&
                        !text.Contains("fixture-secret") && archive.GetEntry("JVM线程栈.txt") is null,
                        "Export lost earlier lines, exposed a token or fabricated a thread dump.");
                } finally { File.Delete(zip); }
                Console.WriteLine("PASS stack export before launch, while running and after exit.");
            } finally {
                if (System.IO.Directory.Exists(logs.FullName)) logs.Delete();
                game.Delete();
            }
            if (launcher is ClassicWindow) {
                string line = new string('x', 480);
                for (int burst = 0; burst < 2; burst++) {
                    for (int i = 0; i < 460; i++) log.Write(line);
                    string last = "large-burst-" + burst;
                    log.Write(last);
                    VisualAssetChecks.Pump(() => Shown().Contains(last), "trimming the log document", 12000);
                }
                Native.Check(Shown().Length < 384 * 1024 && !Shown().Contains("new-while-reading"),
                    "The visible log retained its entire history.");
            }
        } finally {
            var entrance = Native.Get(window, "_entranceDone") as System.Windows.Threading.DispatcherTimer;
            window.Close();
            Native.Check(entrance?.IsEnabled != true, "Closing the log left the opening timer active.");
        }
        log.Write("after-close");
        Native.Check(!log.HasOutput && launcher.IsLoaded, "Closing the log left a running consumer or closed its launcher.");
        Console.WriteLine($"PASS {(launcher is ClassicWindow ? "classic" : "modern")} launch log window, wallpaper, colours, redaction, bounded burst and close.");

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent) {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject nested in Descendants(child)) yield return nested;
            }
        }
    }

    private static void CheckClassicFrostMotion(ClassicWindow window) {
        var page = (Border)window.FindName("PanMainRight");
        var space = (Grid)window.FindName("PanForm");
        var frost = new ClassicFrost { Width = 160, Height = 100, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(32, 50, 0, 0) };
        page.Child = frost;
        try {
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            var slice = (Border)frost.Children[0];
            var brush = (VisualBrush)slice.Background;
            Native.Check(brush.Visual == window.FindName("ImgBack") && slice.IsVisible && slice.ActualWidth > 0,
                "The switch fixture did not paint a classic wallpaper sample.");
            var type = typeof(ClassicWindow).Assembly.GetType("PCL.ClassicShellFade", true)!;
            var transition = Native.Call(type, "For", null, window)!;
            var depth = (double[])Native.Get(transition, "_depth")!;
            double drift = 0;
            foreach (double progress in new[] { .15, .4, .78, 1.02, 1, .67, .23, 0 }) {
                Array.Fill(depth, progress);
                Native.Call(type, "Apply", transition);
                // Render transforms advance without a layout pass between consecutive frames.
                Rect placed = slice.TransformToVisual(space).TransformBounds(new Rect(slice.RenderSize));
                drift = Math.Max(drift, Math.Max((placed.TopLeft - brush.Viewbox.TopLeft).Length,
                    (placed.BottomRight - brush.Viewbox.BottomRight).Length));
            }
            Console.WriteLine($"Classic switch maximum wallpaper sample drift: {drift:F3} DIP.");
            Native.Check(drift < .1, "Classic frost sampled an earlier position during the shell switch.");
        } finally {
            page.Child = null;
            Classic.ResetSwitch(window);
            window.UpdateLayout();
        }
    }
}
