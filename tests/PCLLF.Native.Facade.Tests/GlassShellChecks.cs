// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

// The genuine compiled Main view in an owned offscreen WPF window. FormMain startup and DWM
// are deliberately covered by their separate integration/material checks.
internal static class GlassShellChecks
{
    internal static void SystemWallpaperPoll(FixtureEnvironment environment)
    {
        var schedule = new PCL.GlassSystemWallpaper.PollSchedule();
        var viewport = new Rect(10, 20, 640, 480);
        int polls = 0;
        for (int second = 0; second < 60; second++) {
            if (schedule.TryStart(viewport, second * 1000)) polls++;
        }
        Native.Check(polls == 12, "A stationary fallback should perform 12 reads in 60 one-second ticks, including when no picture was found.");
        viewport.Offset(5, 0);
        Native.Check(schedule.TryStart(viewport, 59001) && !schedule.TryStart(viewport, 59002) &&
            schedule.TryStart(viewport, 59003, force: true), "Movement and forced refresh should bypass the idle polling interval.");

        var reader = new PCL.GlassSystemWallpaper();
        string path = Path.Combine(environment.Root, "system-wallpaper.bmp");
        var snapshot = new PCL.GlassSystemWallpaper.Snapshot(path, viewport, viewport, PCL.GlassSystemWallpaper.WallpaperPosition.Fill, Colors.Black);
        void WriteImage(int width) {
            var bitmap = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgra32, null, new byte[width * 4], width * 4);
            var encoder = new BmpBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        WriteImage(1);
        var first = reader.GetImage(snapshot);
        Native.Check(first is not null && ReferenceEquals(reader.GetImage(snapshot), first), "An unchanged wallpaper should reuse the decoded bitmap.");
        WriteImage(8);
        Native.Check(reader.GetImage(snapshot)?.PixelSize.Width == 8, "Polling must discover replacement wallpaper at the same path.");
        environment.AssertNoForbiddenIo();
    }

    internal static void LowOpacityForegroundContrast(FixtureEnvironment environment)
    {
        var view = new GlassLauncherView { Width = 980, Height = 560 };
        using var settings = new PCL.GlassPersonalizationPage(() => { }, () => { }, () => new("未设置", false), () => view.WallpaperColors);
        var viewport = new Canvas { Children = { view } };
        var window = new Window { Content = viewport, Width = 980, Height = 560, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        int previousAnimationControl = PCL.ModAnimation.AniControlEnabled;
        try {
            // Sample the settled palettes. Separate motion tests exercise the color transition itself.
            PCL.ModAnimation.AniControlEnabled = checked(previousAnimationControl + 1);
            var icon = Image();
            view.SetState(State(icon, home: false, pageTitle: "设置"));
            view.SetSidebar([new GlassSidebarItem { Label = "个性化", IsSelected = true }]);
            view.SetPageContent(settings);
            settings.Open();
            window.Show();
            Flush(window);
            var probes = new (string Name, FrameworkElement Element, double Minimum)[] {
                ("page heading", Part<TextBlock>(view, "PageTitleText"), 4.5),
                ("setting label", Descendants(settings).OfType<TextBlock>().First(text => text.IsVisible && text.Text == "外观主题"), 4.5),
                ("setting caption", Descendants(settings).OfType<TextBlock>().First(text => text.IsVisible && text.Text == "启动器使用浅色或深色界面。"), 4.5),
                ("selected sidebar label", Descendants(Part<FrameworkElement>(view, "SideRail")).OfType<TextBlock>().First(text => text.Text == "个性化"), 4.5),
                ("rail logo", Part<FrameworkElement>(view, "AppLogoImage"), 3),
                ("rail icon", Descendants(Part<Button>(view, "NavSettings")).OfType<System.Windows.Shapes.Path>().First(), 3),
                ("window control", Part<FrameworkElement>(view, "ThemeToggleGlyph"), 3)
            };
            foreach (var (useDarkText, desktop) in new[] { (true, Brushes.Black), (false, Brushes.White) }) {
                viewport.Background = desktop;
                var wallpaper = new DrawingImage(new GeometryDrawing(desktop, null, new RectangleGeometry(new Rect(0, 0, 980, 560))));
                foreach (string material in new[] { "desktop", "alpha fallback", "system wallpaper" }) {
                    GlassMaterial.SetAlphaFallback(view, material == "alpha fallback");
                    view.SetSystemWallpaperFallback(material == "system wallpaper" ? wallpaper : null);
                    view.SetDesktopBackdropActive(material == "desktop");
                    foreach (double opacity in new[] { 0d, .15 }) {
                        GlassMaterial.SetOpacityMultiplier(view, opacity);
                        view.SetState(State(icon, home: false, useDarkText: useDarkText, pageTitle: "设置"));
                        settings.RefreshPalette();
                        Flush(window);
                        if (SystemParameters.HighContrast) continue;
                        if (material == "desktop" && opacity == 0 && GlassMaterial.AllowsTransparency(view))
                        {
                            var body = Bounds(Part<FrameworkElement>(view, "ApplicationBackdrop"), view);
                            var rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
                            var control = Bounds(Part<FrameworkElement>(view, "WindowControlsChrome"), view);
                            var backdropOnly = Capture(view);
                            foreach (Point point in new[] {
                                new Point(body.Right - 17, body.Top + 100),
                                new Point(rail.Left + 8, rail.Top + rail.Height * .6),
                                new Point(control.Left + control.Width / 2, control.Top + 3)
                            })
                            {
                                byte[] pixel = new byte[4];
                                backdropOnly.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
                                byte maximum = useDarkText ? (byte)159 : (byte)189;
                                Native.Check(pixel[3] > 0 && pixel[3] <= maximum,
                                    $"The 0% backdrop tint is too dense at {point}: alpha {pixel[3]}, dark ink={useDarkText}.");
                            }
                        }
                        var image = Capture(viewport);
                        var originalOpacity = probes.Select(probe => probe.Element.Opacity).ToArray();
                        foreach (var probe in probes) probe.Element.SetCurrentValue(UIElement.OpacityProperty, 0d);
                        Flush(window);
                        var backdrop = Capture(viewport);
                        for (int index = 0; index < probes.Length; index++)
                            probes[index].Element.SetCurrentValue(UIElement.OpacityProperty, originalOpacity[index]);
                        double smallestTextContrast = double.PositiveInfinity;
                        foreach (var (name, element, minimum) in probes) {
                            double contrast = Contrast(image, backdrop, Bounds(element, viewport));
                            Native.Check(contrast >= minimum,
                                $"{material} at {opacity:P0}, dark ink={useDarkText}, {name}: {contrast:0.00}:1.");
                            if (minimum == 4.5) smallestTextContrast = Math.Min(smallestTextContrast, contrast);
                        }
                        Console.WriteLine($"Low-opacity {material}, {opacity:P0}, dark ink={useDarkText}: text contrast >= {smallestTextContrast:0.00}:1.");
                    }
                }
            }
            view.SetRailExpanded(true, immediate: true);
            var railText = Part<TextBlock>(view, "NavSettingsText");
            foreach (var (darkText, desktop, color) in new[] { (true, Brushes.Black, "#0033FF"), (false, Brushes.White, "#CBFF00") })
            {
                viewport.Background = desktop;
                view.SetSystemWallpaperFallback(null);
                view.SetDesktopBackdropActive(true);
                GlassMaterial.SetAlphaFallback(view, false);
                view.SetWallpaper(new DrawingImage(new GeometryDrawing(desktop, null, new RectangleGeometry(new Rect(0, 0, 980, 560)))));
                view.SetSidebarPalette(color, 100);
                double minimum = double.PositiveInfinity;
                foreach (double opacity in new[] { 0d, .15, .85, 1d })
                {
                    GlassMaterial.SetOpacityMultiplier(view, opacity);
                    view.SetState(State(icon, home: false, useDarkText: darkText, pageTitle: "设置"));
                    Flush(window);
                    var painted = Capture(viewport);
                    double visible = railText.Opacity;
                    railText.SetCurrentValue(UIElement.OpacityProperty, 0d);
                    Flush(window);
                    var bare = Capture(viewport);
                    railText.SetCurrentValue(UIElement.OpacityProperty, visible);
                    double contrast = Contrast(painted, bare, Bounds(railText, viewport));
                    Native.Check(contrast >= 4.5, $"Strong sidebar tint at {opacity:P0}, dark ink={darkText}: {contrast:F2}:1.");
                    minimum = Math.Min(minimum, contrast);
                }
                view.SetDesktopBackdropActive(false);
                var rail = Part<GlassSurface>(view, "NavigationSurface");
                var tint = ((SolidColorBrush)rail.Background).Color;
                if (!SystemParameters.HighContrast)
                    Native.Check(GlassMaterial.GetFallbackColor(rail) == Color.FromRgb(tint.R, tint.G, tint.B),
                        "The opaque navigation rail did not receive its chosen tint.");
                Console.WriteLine($"Strong sidebar tint, dark ink={darkText}: text contrast >= {minimum:F2}:1.");
            }
        }
        finally {
            try { window.Close(); VisualAssetChecks.Drain(); }
            finally { PCL.ModAnimation.AniControlEnabled = previousAnimationControl; }
        }
        environment.AssertNoForbiddenIo();

        static RenderTargetBitmap Capture(Visual visual)
        {
            var bitmap = new RenderTargetBitmap(980, 560, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }

    }

    internal static double Contrast(RenderTargetBitmap image, RenderTargetBitmap backdrop, Rect bounds)
    {
        Rect crop = Rect.Intersect(bounds, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
        var area = new Int32Rect((int)crop.X, (int)crop.Y, (int)crop.Width, (int)crop.Height);
        int stride = area.Width * 4;
        var painted = new byte[area.Height * stride];
        var plain = new byte[painted.Length];
        image.CopyPixels(area, painted, stride, 0);
        backdrop.CopyPixels(area, plain, stride, 0);
        double[] ratios = new double[painted.Length / 4];
        for (int pixel = 0; pixel < ratios.Length; pixel++) {
            double ink = Luminance(painted, pixel * 4), paper = Luminance(plain, pixel * 4);
            ratios[pixel] = (Math.Max(ink, paper) + .05) / (Math.Min(ink, paper) + .05);
        }
        Array.Sort(ratios);
        return ratios[^5]; // Require legible strokes, not an isolated antialias pixel.

        static double Luminance(byte[] pixels, int at) =>
            .2126 * Linear(pixels[at + 2]) + .7152 * Linear(pixels[at + 1]) + .0722 * Linear(pixels[at]);

        static double Linear(byte channel)
        {
            double s = channel / 255d;
            return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
        }
    }

    internal static void Run(FixtureEnvironment environment) => Run(environment, startupOnly: false);

    internal static void StartupRail(FixtureEnvironment environment) => Run(environment, startupOnly: true);

    private static void Run(FixtureEnvironment environment, bool startupOnly)
    {
        VisualAssetChecks.VerifyChild(environment);
        Native.Check(typeof(GlassLauncherView).Assembly == Native.Main && Application.Current.Dispatcher.CheckAccess(),
            "Glass shell checks require the actual Main view on its real WPF Dispatcher.");
        Application app = Application.Current;
        Window? previousMain = app.MainWindow;
        ShutdownMode previousMode = app.ShutdownMode;
        int previousWindowCount = app.Windows.Count;
        Window? window = null;
        GlassLauncherView? view = null;
        try
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // Window measures content against Win32's monitor/DPI max-track size. The component's
            // intended viewport must remain exact even on a smaller hosted service desktop.
            view = new GlassLauncherView { Width = 1120, Height = 720 };
            var viewport = new Canvas { ClipToBounds = false };
            viewport.Children.Add(view);
            DrawingImage icon = Image();
            view.SetState(State(icon));
            view.SetWallpaper(Image());
            window = new Window
            {
                Width = 1120,
                Height = 720,
                Content = viewport,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -30000,
                Top = -30000,
            };
            if (startupOnly) {
                // The initial instance can be ready before WPF has even created the window handle.
                view.SetWallpaper(null!);
                view.BeginSplash(skipIntro: true);
                view.CompleteSplash();
                Native.Check(view.HoldsBackdrop, "Early readiness removed the requested loading scene before Show.");
            }
            window.Show();
            if (startupOnly) CheckLoadingFrame(view, cold: true);
            VisualAssetChecks.Pump(() => view.IsLoaded && Math.Abs(view.ActualWidth - 1120) < 1 && Math.Abs(view.ActualHeight - 720) < 1,
                "Actual glass shell did not load at its exact component viewport.");
            Flush(window);
            Console.WriteLine($"Glass shell component viewport: {view.ActualWidth}x{view.ActualHeight} DIP; native host: {window.ActualWidth}x{window.ActualHeight} DIP.");
            if (startupOnly)
            {
                StartupSplash(window, view, icon);
                return;
            }
            ConstrainedHost(window, view);

            WorkbenchFrame(view);
            LeftwardRailExpansion(window, view, icon);
            RailMaterialIsolation(window, view, icon);
            DesktopMaterial(window, view, icon);
            FarewellBackdrop(window, view);
            SystemWallpaperFallback(window, view);
            MusicPlaylistFrost(window, view, icon);
            AudioVisualization();
            PopupMaterialAtWindowEdge(window);
            ExtendedWallpaperSample(window, view);
            VideoNavigationCadence();
            WallpaperOutputSizing(environment.Data);
            VideoFrameContinuity(window);
            BrandVector(window, view, icon);
            AvatarPixelGrid(window, view, icon);
            Layout(window, view, 1120, 720);
            CheckboxSnapshots(view, icon);
            Layout(window, view, 810, 470);
            ContextTitlesAndCaption(window, view, icon);
            TaskSidebarWater(window, view, icon);
            Events(view, icon);
            Expansion(view, icon);
            Portals(window, view, icon);
            ContentHost(view, icon);
            GlassMotionChecks.Run(window, view, icon);
            StartupSplash(window, view, icon);
            SwitchFrameColor(window, view, icon);
            environment.AssertNoForbiddenIo();
        }
        finally
        {
            view?.Dispose();
            if (window != null)
            {
                window.Content = null;
                window.Close();
            }
            VisualAssetChecks.Drain();
            app.MainWindow = previousMain;
            app.ShutdownMode = previousMode;
        }
        Native.Check(app.Windows.Count == previousWindowCount, "Glass shell checks left an owned window open.");
        Console.WriteLine("PASS glass shell: genuine WPF workbench, two rounded surfaces and transparent gap, internal wallpaper, crisp layered pixel avatar, vertical navigation, three-pane single-instance launch pane, default/minimum layout and targets, events, snapshots/toggles, reversible options and accessible panels.");
    }

    private static void SwitchFrameColor(Window window, GlassLauncherView view, ImageSource icon)
    {
        if (SystemParameters.HighContrast) return;
        view.SetState(State(icon, useDarkText: true));
        view.SetWallpaper(null!);
        Flush(window);
        view.PrepareShellSwitchEnter();
        try {
            var body = Part<FrameworkElement>(view, "BodyFrame");
            var depth = (double[])Native.Get(view, "_depth")!;
            Array.Fill(depth, .35);
            Native.Call(typeof(GlassLauncherView), "ApplyDepth", view);
            Flush(window);
            Point point = body.TranslatePoint(new Point(body.ActualWidth * .8, body.ActualHeight * .65), view);
            var frame = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            frame.Render(view);
            var pixel = new byte[4];
            frame.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            Native.Check(pixel[3] > 0 && pixel[2] > pixel[3] * .65,
                $"The light workbench turned black while switching: BGRA {string.Join(",", pixel)}.");
            Console.WriteLine($"PASS rendered switch frame: BGRA {string.Join(",", pixel)}.");
        } finally {
            view.ResetShellSwitch();
            Flush(window);
        }
    }

    private static void VideoFrameContinuity(Window window)
    {
        var preferences = typeof(GlassSurface).Assembly.GetType("PCLLF.Wpf.Glass.GlassSystemPreferences", throwOnError: true)!;
        if (SystemParameters.HighContrast || !(bool)Native.Property(preferences, "TransparencyEnabled").GetValue(null)!) return;
        var viewport = (Canvas)window.Content;
        var drawing = new GeometryDrawing(Brushes.Red, null, new RectangleGeometry(new Rect(0, 0, 160, 90)));
        var host = new Image { Source = new DrawingImage(drawing), Width = 400, Height = 300, Stretch = Stretch.UniformToFill };
        BitmapSource? presented = null;
        int publications = 0;
        using var sampler = new VideoWallpaperSampler(window.Dispatcher, source => {
            if (source is BitmapSource frame) { presented = frame; publications++; }
        });
        viewport.Children.Add(host);
        try {
            sampler.SetHost(host);
            sampler.SetPaused(false);
            byte[] pixel = new byte[4];
            bool PixelMatches(byte blue, byte red) {
                if (presented is not { } frame) return false;
                frame.CopyPixels(new Int32Rect(frame.PixelWidth / 2, frame.PixelHeight / 2, 1, 1), pixel, 4, 0);
                return pixel[0] == blue && pixel[2] == red && pixel[3] == 255;
            }
            VisualAssetChecks.Pump(() => PixelMatches(0, 255), "first video wallpaper sample");
            drawing.Brush = Brushes.Transparent;
            host.Width += 15;
            VisualAssetChecks.Observe(160);
            Native.Check(PixelMatches(0, 255), "An empty video readback replaced the last good frame.");
            drawing.Brush = Brushes.Blue;
            VisualAssetChecks.Pump(() => PixelMatches(255, 0), "video wallpaper recovery after an empty sample");
            Native.Check(publications == 1 && presented!.PixelWidth == 160 && presented.PixelHeight == 90,
                "A viewport resize recreated or recropped the shared video frame.");
        } finally { viewport.Children.Remove(host); }
    }

    private static void VideoNavigationCadence()
    {
        var prepare = typeof(VideoWallpaperPlayback).GetMethod("ShouldPrepareFrame",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<bool, long, long?, bool>>();
        foreach (int fps in new[] { 24, 25, 30, 60, 120 })
        {
            long? previous = null;
            int prepared = 0;
            for (int frame = 0; frame < fps; frame++)
            {
                long timestamp = (long)frame * TimeSpan.TicksPerSecond / fps;
                Native.Check(prepare(false, timestamp, previous), "Idle video must keep the source cadence.");
                if (!prepare(true, timestamp, previous)) continue;
                previous = timestamp;
                prepared++;
            }
            Native.Check(prepared == Math.Min(fps, 30), $"Unexpected frame count during navigation at {fps} fps: {prepared}.");
        }
    }

    private static void WallpaperOutputSizing(string folder)
    {
        var reader = typeof(VideoWallpaperPlayback).Assembly.GetType("PCLLF.Wpf.Glass.MediaFoundationVideoReader", true)!;
        var choose = reader.GetMethod("SelectOutputSize",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .CreateDelegate<Func<int, int, Size, (int, int)>>();
        Native.Check(choose(3840, 2160, new Size(1120, 720)) == (1280, 720),
            "A windowed UHD video must decode enough pixels to cover the viewport.");
        Native.Check(choose(3840, 2160, new Size(3840, 2160)) == (1920, 1080) &&
            choose(640, 360, new Size(1120, 720)) == (640, 360),
            "Video sizing must keep the existing maximum and avoid upscaling small inputs.");
        Native.Check(choose(1080, 1920, new Size(350, 580)) == (350, 622),
            "Portrait video sizing must preserve its aspect ratio and cover the selected viewport.");

        const int width = 96, height = 3072;
        string path = Path.Combine(folder, "portrait-wallpaper.png");
        var pixels = Enumerable.Repeat((byte)128, width * height * 4).ToArray();
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (FileStream file = File.Create(path)) png.Save(file);
        BitmapSource bounded = WallpaperImageDecoder.TryDecode(path, 1920)
            ?? throw new InvalidOperationException("A supported tall PNG was rejected.");
        BitmapSource fallback = WallpaperImageDecoder.DecodeFallback(path, 1920);
        Native.Check(bounded.PixelWidth == 60 && bounded.PixelHeight == 1920 && bounded.IsFrozen &&
            fallback.PixelWidth == 60 && fallback.PixelHeight == 1920 && fallback.IsFrozen,
            "Both wallpaper decode paths must bound the longest side.");
        var sample = new byte[4];
        fallback.CopyPixels(new Int32Rect(10, 10, 1, 1), sample, 4, 0);
        Native.Check(sample[3] == 128, "Scaling the fallback image lost its transparency.");
    }

    private static void CheckLoadingLogo(GlassLauncherView view, bool cold = false)
    {
        var logo = Part<Image>(view, "SplashLogo");
        var scale = (ScaleTransform)logo.RenderTransform;
        VisualAssetChecks.Pump(() => logo.IsVisible && logo.Opacity is > .32 and < .95 &&
            scale.ScaleX is > .6 and < 1 && scale.ScaleY == scale.ScaleX, "logo scale and fade during direct loading");
        Native.Check(view.IsSplashLoading && Part<FrameworkElement>(view, "WindowControlsSurface").Opacity == 1 &&
            Part<FrameworkElement>(view, "NavigationSurface").RenderTransform.Value.IsIdentity,
            "The loading logo animated the window controls or moved the rail.");
        Console.WriteLine($"PASS loading logo mid-frame: scale={scale.ScaleX:F2}, opacity={logo.Opacity:F2}, performance={view.PerformanceMode}.");
        if (cold && Environment.GetEnvironmentVariable("PCLLF_LOADER_PREVIEW") is { Length: > 0 } file) {
            var frame = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            frame.Render(view);
            VisualAssetChecks.Save(frame, Path.ChangeExtension(file, "fade.png"));
        }
    }

    private static void CheckLoadingFrame(GlassLauncherView view, bool cold = false)
    {
        var loader = Part<BlockCurveLoader>(view, "SplashLoader");
        if (!view.PerformanceMode) CheckLoadingLogo(view, cold);
        var logo = Part<Image>(view, "SplashLogo");
        VisualAssetChecks.Pump(() => view.IsSplashLoading && (double)Native.Get(view, "_splashTideShown")! > .32 &&
            ((ScaleTransform)logo.RenderTransform).ScaleX == 1, "the settled loading logo with the rail filling");
        var title = Part<TextBlock>(view, "SplashTitle");
        Native.Check(logo.IsVisible && logo.Source is not null && logo.Opacity == 1 &&
            ((ScaleTransform)logo.RenderTransform).ScaleX == 1 && title.IsVisible && title.Opacity == 1 &&
            Part<TextBlock>(view, "SplashStage").IsVisible && Native.Get(view, "_splashTide") is FrameworkElement { IsVisible: true } &&
            view.IsSplashLoading && loader.IsVisible && loader.IsActive &&
            Part<FrameworkElement>(view, "WorkspaceContentLayer").Opacity == 0, "Startup hid the loader before presenting it.");
        var frame = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        frame.Render(view);
        Point origin = loader.TranslatePoint(default, view);
        int width = (int)loader.ActualWidth, height = (int)loader.ActualHeight;
        var pixels = new byte[width * height * 4];
        frame.CopyPixels(new Int32Rect((int)origin.X, (int)origin.Y, width, height), pixels, width * 4, 0);
        var ink = pixels.Where((_, index) => index % 4 == 1).ToArray();
        Native.Check(ink.Max() - ink.Min() > 40, "The loader produced no visible contrast in the composed window.");
        if (Environment.GetEnvironmentVariable("PCLLF_LOADER_PREVIEW") is { Length: > 0 } file) {
            string preview = cold ? file : Path.ChangeExtension(file, view.PerformanceMode ? "performance.png" : "reentry.png");
            VisualAssetChecks.Save(frame, preview);
        }
        var workspace = Part<FrameworkElement>(view, "WorkspaceContentLayer");
        var scale = (ScaleTransform)logo.RenderTransform;
        bool enlarged = false, overlapping = false;
        void CheckExit(object? sender, EventArgs args) {
            if (!view.IsSplashing || view.IsSplashLoading || !logo.IsVisible) return;
            enlarged |= scale.ScaleX > 1.1 && scale.ScaleX == scale.ScaleY && logo.Opacity is > .35 and < .95;
            if (overlapping || scale.ScaleX <= 1.3 || logo.Opacity is <= 0 or >= .35 || workspace.Opacity is <= 0 or >= 1) return;
            overlapping = true;
            Console.WriteLine($"PASS logo exit overlap: scale={scale.ScaleX:F2}, logo={logo.Opacity:F2}, workspace={workspace.Opacity:F2}, performance={view.PerformanceMode}.");
            if (Environment.GetEnvironmentVariable("PCLLF_LOADER_PREVIEW") is { Length: > 0 } path && (cold || view.PerformanceMode)) {
                var exit = new RenderTargetBitmap(frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                exit.Render(view);
                VisualAssetChecks.Save(exit, Path.ChangeExtension(path, cold ? "exit.png" : "performance-exit.png"));
            }
        }
        CompositionTarget.Rendering += CheckExit;
        try { VisualAssetChecks.Pump(() => !view.IsSplashing, "loading-to-workspace crossfade", 4000); }
        finally { CompositionTarget.Rendering -= CheckExit; }
        Native.Check(enlarged && overlapping && workspace.Opacity == 1 && workspace.IsHitTestVisible,
            "The loading logo did not enlarge and fade into the workspace.");
        Native.Check(!loader.IsActive && Native.Get(view, "_splashTide") is null, "The loading scene remained after startup.");
        Console.WriteLine("PASS skip-intro rendered the original logo, title, progress rail and loader before the ready workspace.");
    }

    private static void StartupSplash(Window window, GlassLauncherView view, ImageSource icon)
    {
        if (!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation) return;
        double originalAllowance = view.LeftExpansionAllowance;
        view.SetState(State(icon, reduceMotion: false, useDarkText: false));
        view.SetWallpaper(null!);
        view.SetDesktopBackdropActive(false);
        view.SetRailExpanded(false, immediate: true);
        view.SetLeftExpansionAllowance(0);
        Flush(window);

        Type preload = Native.Type("PCL.GlassStartupPreload");
        var slot = Native.Field(preload, "_interfaceShown");
        object? previous = slot.GetValue(null);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        slot.SetValue(null, ready);
        EventHandler shown = (_, _) => Native.Call(preload, "MarkInterfaceShown", null);
        view.SplashFinished += shown;
        Task<bool> prompt = Task.Run(() => (bool)Native.Call(preload, "WaitForInterface", null)!);
        bool depthBeforeReveal = false, crossfadeFrame = false, accountCrossfadeFrame = false;
        FrameworkElement brand = Part<FrameworkElement>(view, "SplashLogo");
        var scale = (ScaleTransform)brand.RenderTransform;
        FrameworkElement workspace = Part<FrameworkElement>(view, "WorkspaceContentLayer");
        Grid? avatar = null;
        BlockCurveLoader? accountLoader = null;
        EventHandler sampleHandoff = (_, _) =>
        {
            if (!view.IsSplashing) return;
            depthBeforeReveal |= scale.ScaleX > 1.10 && brand.Opacity is > .05 and < .98 && workspace.Opacity <= .01;
            crossfadeFrame |= scale.ScaleX > 1.25 && brand.Opacity < .35 && workspace.Opacity is > 0 and < 1;
            accountCrossfadeFrame |= avatar is { Opacity: > .05 and < .95 } &&
                accountLoader is { IsActive: true, IsVisible: true, Opacity: > .05 and < .95 } &&
                Math.Abs(avatar.Opacity + accountLoader.Opacity - 1) < .001;
        };
        CompositionTarget.Rendering += sampleHandoff;
        try
        {
            view.BeginSplash();
            // FormMain updates its monitor work area after the splash view has loaded.
            view.SetLeftExpansionAllowance(116);
            Flush(window);
            Native.Check(view.IsSplashing && Part<FrameworkElement>(view, "ApplicationBackdrop").Opacity == 0 &&
                Part<FrameworkElement>(view, "WorkspaceContentLayer").Opacity == 0,
                "The workspace covered the startup splash's backdrop.");
            Native.Check(!prompt.Wait(100) && !(bool)Native.Call(preload, "WaitForInterface", null)!,
                "An automatic prompt passed the startup gate while the loading page was visible.");
            VisualAssetChecks.Pump(() => view.IsSplashLoading, "startup loader reaches the dark fallback surface", 7000);
            var navigationSelection = Part<Border>(view, "NavSelection");
            // Startup often applies a new account/instance snapshot and updates selection before revealing the buttons.
            Native.Call(typeof(GlassLauncherView), "SetSelectedNavigation", view, true);
            var launchButton = Part<Button>(view, "NavLaunch");
            Native.Check(EffectiveOpacity(navigationSelection) <= .001 && EffectiveOpacity(launchButton) <= .001,
                "A navigation selection refresh painted a rounded highlight over the startup rail's hidden buttons.");
            avatar = Part<Grid>(view, "AccountAvatarContent");
            accountLoader = Part<BlockCurveLoader>(view, "SplashAccountLoader");
            Native.Check(accountLoader.IsActive && accountLoader.IsVisible && EffectiveOpacity(accountLoader) > .98 &&
                EffectiveOpacity(avatar) <= .001,
                "The account card did not show just the loading icon while startup was pending.");
            var loadingFrame = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            loadingFrame.Render(view);
            var outside = new byte[4];
            loadingFrame.CopyPixels(new Int32Rect(58, (int)view.ActualHeight / 2, 1, 1), outside, 4, 0);
            Native.Check(outside[3] == 0,
                $"The startup fallback painted the space to the left of the rail (BGRA {string.Join(",", outside)}).");
            var body = Part<FrameworkElement>(view, "BodyFrame");
            Point bodyCenter = body.TranslatePoint(new Point(body.ActualWidth / 2, body.ActualHeight / 2), view);
            var inside = new byte[4];
            loadingFrame.CopyPixels(new Int32Rect((int)bodyCenter.X, (int)bodyCenter.Y, 1, 1), inside, 4, 0);
            Native.Check(inside[3] > 0, "Removing the window fill also removed the splash panel.");
            var splash = Part<GlassSurface>(view, "SplashGlass");
            var railSurface = Part<GlassSurface>(view, "NavigationSurface");
            var title = Part<TextBlock>(view, "SplashTitle");
            Color SplashColor() => ((SolidColorBrush)splash.Background).Color;
            void SetTheme(bool light) => view.SetState(State(icon, reduceMotion: false, useDarkText: light));
            void CheckTheme(bool light)
            {
                Color expected = SystemParameters.HighContrast ? SystemColors.WindowColor
                    : light ? Color.FromArgb(0xC8, 0xF4, 0xF5, 0xF8) : Color.FromArgb(0xB8, 0x14, 0x14, 0x16);
                VisualAssetChecks.Pump(() => SplashColor() == expected && !splash.Background.HasAnimatedProperties,
                    "settle the loading theme");
                Native.Check(view.IsSplashLoading && ((SolidColorBrush)railSurface.Background).Color == expected,
                    "The loading panel and rail settled on different palettes.");
            }
            bool paletteCanAnimate = (bool)Native.Property(Native.Type("PCL.ThemeTransition"), "CanBlendPalette").GetValue(null)!;
            Color originalColor = SplashColor();
            SetTheme(true);
            if (paletteCanAnimate)
            {
                var brush = (SolidColorBrush)splash.Background;
                Native.Check(brush.HasAnimatedProperties && title.Foreground.HasAnimatedProperties &&
                    SplashColor() == originalColor && ReferenceEquals(railSurface.Background, brush),
                    "The visible loading panel, title and rail did not begin a coordinated theme fade.");
                VisualAssetChecks.Pump(() => SplashColor().R is > 20 and < 244, "intermediate loading theme color");
                Color displayed = SplashColor();
                SetTheme(false);
                Native.Check(ReferenceEquals(splash.Background, brush) && SplashColor() == displayed,
                    "Reversing the loading theme fade jumped away from the displayed color.");
            }
            else { CheckTheme(true); SetTheme(false); }
            CheckTheme(false);
            SetTheme(true);
            CheckTheme(true);
            Native.Check(view.AccountAvatarSource == icon && avatar.Opacity == 0 && accountLoader.IsActive,
                "Refreshing the account state exposed its avatar before the startup handoff.");
            view.SplashProgress = 1;
            view.CompleteSplash();
            VisualAssetChecks.Pump(() => !view.IsSplashing, "complete startup splash", 12000);
            Native.Check(depthBeforeReveal && crossfadeFrame,
                "Startup skipped the spring-driven logo depth or the overlapping workspace reveal.");
            Native.Check(prompt.Wait(2000) && prompt.Result && Part<FrameworkElement>(view, "SplashLayer").Visibility == Visibility.Collapsed &&
                Part<FrameworkElement>(view, "ApplicationBackdrop").Opacity == 1 && Part<FrameworkElement>(view, "WorkspaceContentLayer").Opacity == 1,
                "Startup did not restore the workspace before releasing its automatic prompts.");
            Native.Check(ReferenceEquals(Part<Grid>(view, "ShellRoot").Background, view.FindResource("GlassWindowBrush")),
                "The first main page did not restore its themed surface fill.");
            Native.Check(ReferenceEquals(Part<GlassSurface>(view, "NavigationSurface").Background, view.FindResource("GlassChromeBrush")),
                "The finished splash did not restore the normal rail palette.");
            Native.Check(accountCrossfadeFrame && avatar.Opacity == 1 && accountLoader.Opacity == 0 &&
                !accountLoader.IsActive && accountLoader.Visibility == Visibility.Collapsed,
                "The account loader did not crossfade to the avatar and stop when startup finished.");
            VisualAssetChecks.Pump(() => EffectiveOpacity(navigationSelection) > .98 && EffectiveOpacity(launchButton) > .98,
                "reveal the launch selection with its navigation button");
            Console.WriteLine("PASS startup rail selection and account loader crossfade.");
            view.BeginSplash(skipIntro: true);
            Native.Check(!view.PerformanceMode && view.IsSplashLoading && brand.IsVisible && brand.Opacity == 0 &&
                Part<BlockCurveLoader>(view, "SplashLoader").IsActive && PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation,
                "Skipping startup must keep the loader and leave routine motion enabled.");
            view.CompleteSplash();
            CheckLoadingFrame(view);
            Native.Check(!view.IsSplashing && workspace.Opacity == 1 && !Part<BlockCurveLoader>(view, "SplashLoader").IsActive,
                "Skipping startup left the workspace covered.");
            try {
                PCLLF.Wpf.Motion.MotionPreferences.Suppressed = true;
                view.SetPerformanceMode(true);
                view.SetState(State(icon, reduceMotion: true, useDarkText: true));
                GlassMaterial.SetOpacityMultiplier(view, .405);
                view.SetWallpaper(icon);
                var side = Part<GlassSurface>(view, "SecondarySurface");
                double alpha = ((SolidColorBrush)side.Background).Color.A / 255d * side.TintOpacity * GlassMaterial.GetOpacityMultiplier(side);
                Native.Check(alpha > .55 && alpha < 1, "Light performance mode lost its readable semi-transparent sidebar.");
                view.BeginSplash();
                Native.Check(view.IsSplashLoading && !PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation &&
                    brand.IsVisible && brand.Opacity == 0 && Part<FrameworkElement>(view, "SplashTitle").IsVisible &&
                    Part<BlockCurveLoader>(view, "SplashLoader").IsActive && view.Opacity == 1,
                    "Performance mode did not limit startup to the loader.");
                view.SplashProgress = .5;
                CheckLoadingLogo(view);
                VisualAssetChecks.Observe(1050);
                Native.Check(view.IsSplashLoading && Part<BlockCurveLoader>(view, "SplashLoader").IsActive,
                    "The minimum interval ended startup before readiness.");
                view.SplashProgress = 1;
                view.CompleteSplash();
                CheckLoadingFrame(view);
                Native.Check(!view.IsSplashing && !Part<BlockCurveLoader>(view, "SplashLoader").IsActive,
                    "Performance mode did not finish the loading transition.");
                Console.WriteLine("PASS performance mode starts at the regular loading stage with light sidebar contrast.");
            } finally {
                PCLLF.Wpf.Motion.MotionPreferences.Suppressed = false;
                view.ClearValue(GlassMaterial.OpacityMultiplierProperty);
                view.SetPerformanceMode(false);
                view.SetWallpaper(null!);
            }
        }
        finally
        {
            CompositionTarget.Rendering -= sampleHandoff;
            ready.TrySetResult(false);
            view.SplashFinished -= shown;
            slot.SetValue(null, previous);
            view.SetLeftExpansionAllowance(originalAllowance);
        }

        double EffectiveOpacity(UIElement part)
        {
            double opacity = 1;
            for (DependencyObject? visual = part; visual is UIElement element && !ReferenceEquals(visual, view);
                 visual = VisualTreeHelper.GetParent(visual))
                opacity *= element.Opacity;
            return opacity;
        }
    }

    private static GlassLauncherViewState State(ImageSource image, bool reduceMotion = true, bool dependency = true,
        bool autoFill = true, bool launching = false, bool options = true, bool home = true, bool back = false, bool useDarkText = true,
        int? navigation = null, bool resourceList = false, string? pageTitle = null) => new()
    {
        IsHome = home,
        SelectedNavigationId = navigation ?? (home ? 0 : 3),
        CanGoBack = back,
        PageTitle = pageTitle ?? (back ? "实例设置" : string.Empty),
        IsResourceList = resourceList,
        AccountName = "Fixture player · 用于布局验证的较长账户名称",
        AccountAvatar = image,
        HasInstance = true,
        InstanceName = "Minecraft 1.21.11 · Fabric · 用于布局验证的较长实例名称",
        InstanceDescription = "Minecraft 1.21.11 · Fabric",
        InstanceIcon = image,
        CanLaunch = true,
        IsLaunching = launching,
        LaunchOptionsAvailable = options,
        LaunchStatus = launching ? "正在准备游戏文件" : string.Empty,
        LaunchProgress = launching ? 0.45 : null,
        DependencyCheckEnabled = dependency,
        AutoFillEnabled = autoFill,
        RecentWorldAvailable = true,
        RecentWorldName = "用于布局验证的较长世界名称",
        RecentWorldDetail = "11/15 · Minecraft 1.21.11 · Fabric",
        RecentWorldIcon = image,
        UseDarkText = useDarkText,
        ReduceMotion = reduceMotion,
    };

    private static DrawingImage Image()
    {
        var group = new DrawingGroup();
        using (DrawingContext drawing = group.Open())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(71, 111, 129)), null, new Rect(0, 0, 96, 96));
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(180, 207, 177)), null, new Rect(0, 52, 96, 44));
            drawing.DrawEllipse(Brushes.WhiteSmoke, null, new Point(25, 25), 9, 9);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static void AvatarPixelGrid(Window window, GlassLauncherView view, ImageSource restoreIcon)
    {
        BitmapSource face = AvatarLayer(false), hat = AvatarLayer(true);
        var avatar = (DrawingImage)Native.Static("PCL.GlassShellRuntime", "ComposeAccountAvatar", face, hat)!;
        var drawing = (DrawingGroup)avatar.Drawing;
        Native.Check(drawing.Children.Count == 2 && drawing.Children.Cast<ImageDrawing>().All(layer => layer.Rect == new Rect(0, 0, 32, 32)),
            "Face and transparent hat must share the same full 32-DIP grid.");
        view.SetState(State(avatar)); Flush(window);
        Image image = Part<Image>(view, "AccountAvatarImage");
        Native.Check(image.ActualWidth == 32 && image.ActualHeight == 32 && image.SnapsToDevicePixels && image.UseLayoutRounding &&
            RenderOptions.GetBitmapScalingMode(image) == BitmapScalingMode.NearestNeighbor,
            "The actual footer avatar lost its 32-DIP pixel-aligned nearest-neighbor presentation.");
        uint[] palette = { 0xFF000000, 0xFFFFFFFF, 0xFFFF00FF, 0xFF00FFFF };
        foreach (double scale in new[] { 1d, 1.25d, 1.5d, 1.75d })
        {
            Native.Check(AvatarPixels(image, scale)[3] == 0, "The rounded account avatar painted its outside corner.");
            // Test the complete pixel grid independently of antialiasing at the rounded clip.
            var roundedClip = image.Clip;
            byte[] pixels;
            try {
                image.Clip = null;
                image.UpdateLayout();
                pixels = AvatarPixels(image, scale);
            } finally {
                image.Clip = roundedClip;
                image.UpdateLayout();
            }
            int size = (int)(32 * scale), block = size / 8;
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                int sx = x / block, sy = y / block;
                uint expected = sx == 0 && sy == 0 ? palette[2] : sx == 7 && sy == 7 ? palette[3] : palette[(sx + sy) % 2];
                Native.Check(AvatarColor(pixels, (y * size + x) * 4) == expected,
                    $"Avatar face/hat pixels blurred or shifted at {scale * 100:0}% ({size}px), pixel {x},{y}.");
            }
            // Same drawing under the previous smooth image policy must introduce colors
            // absent from the 8x8 sources; this prevents a metadata-only regression check.
            var smooth = new Image { Source = avatar, Width = 32, Height = 32, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(smooth, BitmapScalingMode.LowQuality);
            smooth.Measure(new Size(32, 32)); smooth.Arrange(new Rect(0, 0, 32, 32));
            byte[] blended = AvatarPixels(smooth, scale);
            Native.Check(Enumerable.Range(0, size * size).Any(pixel => !palette.Contains(AvatarColor(blended, pixel * 4))),
                "The old smooth-scaling control did not distinguish pixel-art interpolation at " + scale);
        }

    }

    private static BitmapSource AvatarLayer(bool hat)
    {
        var pixels = new byte[8 * 8 * 4];
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
        {
            int at = (y * 8 + x) * 4;
            if (hat)
            {
                if (x == 0 && y == 0) { pixels[at] = 255; pixels[at + 2] = 255; pixels[at + 3] = 255; }
                else if (x == 7 && y == 7) { pixels[at] = 255; pixels[at + 1] = 255; pixels[at + 3] = 255; }
            }
            else
            {
                byte value = (x + y) % 2 == 0 ? (byte)0 : (byte)255;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = value; pixels[at + 3] = 255;
            }
        }
        var image = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Pbgra32, null, pixels, 8 * 4);
        image.Freeze(); return image;
    }
    private static byte[] AvatarPixels(Image image, double scale)
    {
        int size = (int)(32 * scale);
        var bitmap = new RenderTargetBitmap(size, size, 96 * scale, 96 * scale, PixelFormats.Pbgra32); bitmap.Render(image);
        var pixels = new byte[size * size * 4]; bitmap.CopyPixels(pixels, size * 4, 0); return pixels;
    }
    private static uint AvatarColor(byte[] pixels, int at) => (uint)pixels[at] | (uint)pixels[at + 1] << 8 | (uint)pixels[at + 2] << 16 | (uint)pixels[at + 3] << 24;

    private static void BrandVector(Window window, GlassLauncherView view, ImageSource icon)
    {
        Image logo = Part<Image>(view, "AppLogoImage");
        Native.Check(logo.Source is DrawingImage, "The new application logo did not load its supplied vector resource.");
        double Brightness()
        {
            byte[] pixels = AvatarPixels(logo, 1);
            long alpha = 0, color = 0;
            for (int at = 0; at < pixels.Length; at += 4) {
                alpha += pixels[at + 3];
                color += pixels[at] + pixels[at + 1] + pixels[at + 2];
            }
            Native.Check(alpha > 3000, "The new vector logo is empty or has no resolved foreground.");
            return color * 255d / (3 * alpha);
        }
        view.SetState(State(icon)); Flush(window);
        double darkInk = Brightness();
        view.SetState(State(icon, useDarkText: false)); Flush(window);
        double lightInk = Brightness();
        Native.Check(darkInk < 100 && lightInk > 180, "The monochrome application logo did not follow light/dark theme foreground colors.");
        view.SetState(State(icon)); Flush(window);
    }

    private static void WorkbenchFrame(GlassLauncherView view)
    {
        Rect frame = Bounds(Part<FrameworkElement>(view, "MainSurface"), view);
        var regions = view.GetSurfaceRegions();
        Rect rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
        Rect secondary = Bounds(Part<FrameworkElement>(view, "SecondarySurface"), view);
        Rect header = Bounds(Part<FrameworkElement>(view, "Header"), view);
        Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
        Rect controls = Bounds(Part<FrameworkElement>(view, "WindowControlsSurface"), view);
        Rect card = Bounds(Part<FrameworkElement>(view, "AccountCardSurface"), view);
        Native.Check(regions.Count == 4 && Same(regions[0].Bounds, rail) && Same(regions[1].Bounds, body) && Same(regions[2].Bounds, controls) &&
            Same(regions[GlassLauncherView.AccountRegionIndex].Bounds, card) && regions.All(region => region.CornerRadius == 12),
            "Painted surfaces and window shapes must share the exact rail/body/controls/account-card bounds and rounded corners.");
        // The account is a separate square surface under the rail, divided from it by the body's 12px gap.
        Native.Check(Math.Abs(card.Width - 64) < 1 && Math.Abs(card.Height - 64) < 1 && Math.Abs(card.Left - rail.Left) < .2 &&
            Math.Abs(card.Right - rail.Right) < .2 && Math.Abs(card.Top - rail.Bottom - 12) < .2,
            $"The collapsed account card is not a separate 64px square under the rail. rail={rail}; card={card}.");
        Rect logo = Bounds(Part<FrameworkElement>(view, "AppLogoImage"), view);
        Rect account = Bounds(Part<FrameworkElement>(view, "AccountButton"), view);
        DpiScale dpi = VisualTreeHelper.GetDpi(view);
        Native.Check(Contains(frame, rail) && Contains(frame, secondary) && Contains(frame, header) &&
            Math.Abs(rail.Width - 64) < 1 && rail.Left < 2 && secondary.Left > rail.Right && header.Left >= secondary.Right - .05,
            $"The 64px icon rail, vertical secondary pane and right content are not separate inside the single frame. frame={frame}; rail={rail}; secondary={secondary}; header={header}.");
        Native.Check(Math.Abs(body.Left - rail.Right - 12) < .2 && Math.Abs(rail.Top - body.Top) < .2 &&
            Math.Abs((rail.Top - 10) * dpi.DpiScaleY) <= 1.01 && Math.Abs((view.ActualWidth - body.Right - 10) * dpi.DpiScaleX) <= 1.01 &&
            Contains(frame, body) && Contains(frame, controls) && controls.Top < 1 &&
            Math.Abs(controls.Right - view.ActualWidth) < .2 && !Rect.Intersect(controls, body).IsEmpty &&
            logo.Width == 32 && logo.Top < 64 &&
            // The workspace keeps the same 10px inset at the bottom (the bottom-right music dock stands proud of it).
            Math.Abs((view.ActualHeight - body.Bottom - 10) * dpi.DpiScaleY) <= 1.01 && Math.Abs(card.Bottom - body.Bottom) < .2 &&
            account.Bottom > frame.Bottom - 26 && account.Top > frame.Bottom - 74 &&
            view.FindName("WallpaperButton") is null,
            $"The 12px transparent gap, 10px staggered controls capsule, 10px bottom inset, top app logo or bottom login avatar is misplaced, or a floating wallpaper entry returned (it belongs to settings). frame={frame}; rail={rail}; body={body}; controls={controls}; logo={logo}; account={account}.");
        double[] avatarInsets = { (account.Left - card.Left) * dpi.DpiScaleX, (card.Right - account.Right) * dpi.DpiScaleX, (card.Bottom - account.Bottom) * dpi.DpiScaleY };
        double[] logoInsets = { (logo.Left - rail.Left) * dpi.DpiScaleX, (rail.Right - logo.Right) * dpi.DpiScaleX, (logo.Top - rail.Top) * dpi.DpiScaleY };
        Native.Check(avatarInsets.Max() - avatarInsets.Min() <= 1.01 && logoInsets.Max() - logoInsets.Min() <= 1.01,
            "Rail avatar/logo outer padding differs by more than one device pixel: avatar=" + string.Join(",", avatarInsets) + "; logo=" + string.Join(",", logoInsets));
        foreach (string name in new[] { "NavigationHeaderEndcap", "AccountSurface" }) {
            Rect endcap = Bounds(Part<FrameworkElement>(view, name), view);
            Native.Check(Math.Abs(endcap.Width * dpi.DpiScaleX - endcap.Height * dpi.DpiScaleY) <= 1.01,
                "Rail endcap must stay square after layout/DPI rounding: " + name);
        }
        double last = 0;
        double railCenterX = rail.Left + rail.Width / 2;
        foreach (string id in new[] { "NavLaunch", "NavDownload", "NavFavorites", "NavSettings", "NavOther" })
        {
            Button navButton = Part<Button>(view, id);
            Rect target = Bounds(navButton, view);
            Native.Check(Contains(rail, target) && target.Top >= last - .05, "Primary icons are not ordered vertically: " + id);
            var glyph = Descendants(navButton).OfType<System.Windows.Shapes.Path>().Single();
            Rect glyphBounds = glyph.TransformToAncestor(view).TransformBounds(glyph.RenderedGeometry.Bounds);
            double glyphCenterX = glyphBounds.Left + glyphBounds.Width / 2;
            double glyphCenterY = glyphBounds.Top + glyphBounds.Height / 2;
            double buttonCenterY = target.Top + target.Height / 2;
            Native.Check(Math.Abs(glyphCenterX - railCenterX) <= 1.6 && Math.Abs(glyphCenterY - buttonCenterY) <= 1.6,
                $"Collapsed rail icon glyph is off-center for {id}: glyphCenter=({glyphCenterX:0.##},{glyphCenterY:0.##}), expected=({railCenterX:0.##},{buttonCenterY:0.##}).");
            last = target.Bottom;
        }
        Button railToggle = Part<Button>(view, "RailToggleButton");
        Rect toggleTarget = Bounds(railToggle, view);
        var toggleGlyph = Descendants(railToggle).OfType<System.Windows.Shapes.Path>().Single();
        Rect toggleGlyphBounds = toggleGlyph.TransformToAncestor(view).TransformBounds(toggleGlyph.RenderedGeometry.Bounds);
        Native.Check(Math.Abs((toggleGlyphBounds.Left + toggleGlyphBounds.Width / 2) - railCenterX) <= 1.6 &&
            Math.Abs((toggleGlyphBounds.Top + toggleGlyphBounds.Height / 2) - (toggleTarget.Top + toggleTarget.Height / 2)) <= 1.6,
            "Collapsed rail toggle chevron is off-center in the 64-DIP rail.");
        var panel = (Border)Part<FrameworkElement>(view, "PrimaryCard");
        Native.Check(panel.BorderThickness == new Thickness(0) && panel.Background is SolidColorBrush transparent && transparent.Color.A == 0 &&
            ((SolidColorBrush)view.Resources["GlassWindowBrush"]).Color.A == 255,
            "The launch composition regained a heavy enclosing card or lost its opaque application base.");
        CheckChromeTargets(view);
    }

    private static void LeftwardRailExpansion(Window window, GlassLauncherView view, ImageSource icon)
    {
        double allowance = GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom;
        Button toggle = Part<Button>(view, "RailToggleButton");
        try
        {
            view.Width = 1120 + allowance; window.Width = 1120 + allowance;
            view.SetLeftExpansionAllowance(allowance);
            VisualAssetChecks.Pump(() => Math.Abs(view.ActualWidth - (1120 + allowance)) < 1, "Leftward rail allowance viewport");
            Flush(window);
            Target(toggle, 1120);
            NoOverlap(Bounds(Part<Button>(view, "NavOther"), view), Bounds(toggle, view), "Rail toggle overlaps the last navigation button.");
            NoOverlap(Bounds(toggle, view), Bounds(Part<Button>(view, "AccountButton"), view), "Rail toggle overlaps the account avatar button.");
            Rect collapsedRail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
            Rect collapsedBody = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
            Native.Check(!view.IsRailExpanded && Math.Abs(collapsedRail.Width - GlassLauncherView.RailCollapsedWidth) < .2 &&
                Part<TextBlock>(view, "NavLaunchText").Visibility == Visibility.Collapsed &&
                ToolTipService.GetIsEnabled(Part<Button>(view, "NavSettings")),
                "Collapsed rail already showed labels, disabled icon tooltips, or deviated from 64 DIP.");
            Click(toggle);
            Flush(window);
            Rect expandedRail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
            Rect expandedBody = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
            Native.Check(view.IsRailExpanded &&
                !ToolTipService.GetIsEnabled(Part<Button>(view, "NavSettings")) &&
                Math.Abs(expandedBody.Left - collapsedBody.Left) < .1 &&
                Math.Abs(expandedBody.Width - collapsedBody.Width) < .1 &&
                Math.Abs(expandedRail.Right - collapsedRail.Right) < .1 &&
                Math.Abs(collapsedRail.Left - expandedRail.Left - GlassLauncherView.RailExpandDelta) < .2 &&
                Math.Abs(expandedRail.Width - GlassLauncherView.RailExpandedWidth) < .2,
                $"Rail did not expand strictly leftward while keeping BodyFrame fixed. collapsedRail={collapsedRail}; expandedRail={expandedRail}; collapsedBody={collapsedBody}; expandedBody={expandedBody}.");
            Native.Check(Part<TextBlock>(view, "RailBrandText").Text == "PCL-LF", "Expanded rail brand wordmark did not display PCL-LF.");
            foreach (string labelName in new[] { "RailBrandText", "NavLaunchText", "NavDownloadText", "NavFavoritesText", "NavSettingsText", "NavOtherText", "RailToggleText" })
            {
                var label = Part<TextBlock>(view, labelName);
                Native.Check(label.Visibility == Visibility.Visible && label.Opacity > .99 && Contains(expandedRail, Bounds(label, view)),
                    "Expanded rail label missing or outside rail bounds: " + labelName);
            }
            // Expanded, the separate account card opens with the rail: as wide, still under it, and tall enough for the profile.
            Rect accountCard = Bounds(Part<FrameworkElement>(view, "AccountCardSurface"), view);
            var accountName = Part<TextBlock>(view, "AccountNameText");
            Native.Check(Math.Abs(accountCard.Width - expandedRail.Width) < .2 && Math.Abs(accountCard.Left - expandedRail.Left) < .2 &&
                accountCard.Height > 100 && accountCard.Top >= expandedRail.Bottom + 11.8 && accountName.Visibility == Visibility.Visible &&
                accountName.Opacity > .99 && Contains(accountCard, Bounds(accountName, view)),
                $"The account card did not open with the expanded rail. rail={expandedRail}; card={accountCard}.");
            Click(toggle);
            Flush(window);
            Rect retractedRail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
            Native.Check(!view.IsRailExpanded && Same(retractedRail, collapsedRail), "Retracting rail did not return to exact 64 DIP bounds.");
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
            {
                view.SetState(State(icon, reduceMotion: false, home: false, navigation: 3));
                Native.Check(Part<FrameworkElement>(view, "SecondarySurface").CacheMode is null,
                    "SecondarySurface attached a BitmapCache during page flip, which freezes shifted wallpaper coordinates.");
                view.SetState(State(icon, reduceMotion: false));
                Native.Check(Part<FrameworkElement>(view, "SecondarySurface").CacheMode is null,
                    "SecondarySurface attached a BitmapCache when flipping back to Home.");
                Click(toggle);
                VisualAssetChecks.Pump(() => view.IsRailAnimating && Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view).Width > 80, "Rail iOS spring expansion start");
                Click(toggle);
                VisualAssetChecks.Pump(() => !view.IsRailAnimating && !view.IsRailExpanded, "Rail iOS spring mid-flight reversal settle");
                Flush(window);
                Native.Check(Same(Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view), collapsedRail),
                    "Mid-flight reversed iOS spring did not settle back on collapsed rail bounds.");
            }
        }
        finally
        {
            view.SetState(State(icon));
            view.SetRailExpanded(false, true);
            view.SetLeftExpansionAllowance(0);
            view.Width = 1120; window.Width = 1120;
            VisualAssetChecks.Pump(() => Math.Abs(view.ActualWidth - 1120) < 1, "Restore 1120 viewport");
            Flush(window);
        }
    }

    private sealed class RailLayoutProbe : FrameworkElement
    {
        public int Measures, Arranges;
        protected override Size MeasureOverride(Size availableSize) { Measures++; return new Size(); }
        protected override Size ArrangeOverride(Size finalSize) { Arranges++; return finalSize; }
    }

    internal static void RailLayout(FixtureEnvironment environment)
    {
        VisualAssetChecks.VerifyChild(environment);
        var view = new GlassLauncherView { Width = 1100, Height = 650 };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = -30000, Top = -30000,
            ShowInTaskbar = false, ShowActivated = false };
        try {
            double allowance = GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom;
            view.SetLeftExpansionAllowance(allowance);
            view.SetState(State(Image()));
            view.SetWallpaper(Image());
            var rail = Part<Grid>(view, "NavigationRailContent");
            var probe = new RailLayoutProbe { IsHitTestVisible = false };
            rail.Children.Add(probe);
            window.Show();
            Flush(window);
            Rect initial = view.GetSurfaceRegions()[0].Bounds;
            var apply = Native.Method(typeof(GlassLauncherView), "ApplyRailExpansion");
            probe.Measures = probe.Arranges = 0;
            int updates = 0;
            view.RegionsChanged += (_, _) => updates++;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int direction = 0; direction < 2; direction++) {
                Native.Set(view, "_railExpanded", direction == 0);
                for (int frame = 1; frame <= 20; frame++) {
                    double progress = direction == 0 ? frame / 20d : 1 - frame / 20d;
                    apply.Invoke(view, [progress]);
                    window.UpdateLayout();
                    Rect visible = view.GetSurfaceRegions()[0].Bounds;
                    Native.Check(Math.Abs(visible.Width - (64 + 104 * progress)) <= 1 && Math.Abs(visible.Right - initial.Right) <= 1,
                        "Rail presentation did not keep its right edge and intermediate spring width.");
                    var blur = view.GetDesktopBackdropRegions()[0].Bounds;
                    Native.Check(Same(visible, blur), "The desktop frost diverged from the visible rail.");
                    var button = Part<Button>(view, "NavLaunch");
                    var buttonBounds = Bounds(button, view);
                    static bool InButton(IInputElement? hit, Button target) {
                        for (var item = hit as DependencyObject; item is Visual; item = VisualTreeHelper.GetParent(item))
                            if (ReferenceEquals(item, target)) return true;
                        return false;
                    }
                    double y = buttonBounds.Y + buttonBounds.Height / 2;
                    Native.Check(InButton(view.InputHitTest(new Point(visible.X + 28, y)), button) &&
                        !InButton(view.InputHitTest(new Point(visible.X - 3, y)), button) &&
                        !InButton(view.InputHitTest(new Point(visible.Right + 3, y)), button),
                        "A clipped rail button did not follow its painted position.");
                }
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"Rail layout probe, 40 expansion/collapse frames: Measure={probe.Measures}, Arrange={probe.Arranges}, region updates={updates}, UI thread allocated={bytes} bytes");
            Native.Check(updates == 40, "Each sampled rail frame should publish exactly one final set of regions.");
            Native.Check(probe.Measures <= 4 && probe.Arranges <= 4, "The rail content was laid out throughout its animation.");
        } finally {
            view.Dispose();
            window.Close();
        }
        environment.AssertNoForbiddenIo();
    }

    internal static void CheckChromeTargets(GlassLauncherView view, bool includeWindowOverlays = false)
    {
        Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
        Rect controls = Bounds(Part<FrameworkElement>(view, "WindowControlsSurface"), view);
        Button theme = Part<Button>(view, "ThemeToggleButton"), minimize = Part<Button>(view, "MinimizeButton"), close = Part<Button>(view, "CloseButton");
        Rect themeBounds = Bounds(theme, view), minimum = Bounds(minimize, view), closing = Bounds(close, view);
        DpiScale dpi = VisualTreeHelper.GetDpi(view);
        double leftInset = (themeBounds.Left - controls.Left) * dpi.DpiScaleX;
        double topInset = (closing.Top - controls.Top) * dpi.DpiScaleY;
        double rightInset = (controls.Right - closing.Right) * dpi.DpiScaleX;
        double bottomInset = (controls.Bottom - closing.Bottom) * dpi.DpiScaleY;
        Native.Check(Contains(controls, themeBounds) && Contains(controls, minimum) && Contains(controls, closing) &&
            closing.Top < body.Top && closing.Right > body.Right && minimum.Left < body.Right && closing.Bottom > body.Top &&
            Math.Abs(leftInset - 6 * dpi.DpiScaleX) <= 1.01 &&
            Math.Abs(rightInset - 6 * dpi.DpiScaleX) <= 1.01 &&
            Math.Abs(topInset - 6 * dpi.DpiScaleY) <= 1.01 &&
            Math.Abs(bottomInset - 6 * dpi.DpiScaleY) <= 1.01 &&
            Math.Abs((minimum.Top - closing.Top) * dpi.DpiScaleY) <= 1.01 &&
            Math.Abs((minimum.Top - themeBounds.Top) * dpi.DpiScaleY) <= 1.01 &&
            Math.Abs((minimum.Left - themeBounds.Right - 4) * dpi.DpiScaleX) <= 1.01 &&
            Math.Abs((closing.Left - minimum.Right - 4) * dpi.DpiScaleX) <= 1.01,
            $"Staggered caption padding/spacing differs after layout rounding at DPI {dpi.DpiScaleX}/{dpi.DpiScaleY}: left={leftInset}, top={topInset}, right={rightInset}, bottom={bottomInset}.");
        NoOverlap(minimum, closing, "Minimize and close hit rectangles overlap.");
        var title = Part<TextBlock>(view, "PageTitleText");
        if (!string.IsNullOrEmpty(title.Text))
        {
            NoOverlap(Bounds(title, view), themeBounds, "A page title extends underneath the theme action.");
            NoOverlap(Bounds(title, view), minimum, "A page title extends underneath the minimize action.");
            NoOverlap(Bounds(title, view), closing, "A page title extends underneath the close action.");
        }
        foreach (Button button in new[] { theme, minimize, close })
        {
            Target(button, (int)view.ActualWidth);
            Rect bounds = Bounds(button, view);
            foreach (Point point in new[] { new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2),
                new Point(bounds.Left + 8, bounds.Top + 8), new Point(bounds.Right - 8, bounds.Bottom - 8) })
            {
                IInputElement? hit = includeWindowOverlays
                    ? Window.GetWindow(view).InputHitTest(view.TranslatePoint(point, Window.GetWindow(view)))
                    : view.InputHitTest(point);
                Native.Check(hit is DependencyObject element && IsWithin(element, button),
                    "An overlay or title intercepts the actual caption target: " + button.Name + " at " + point);
            }
        }
    }

    private static void TaskSidebarWater(Window window, GlassLauncherView view, ImageSource image)
    {
        view.SetState(State(image, home: false, navigation: 6));
        var metrics = new Grid();
        view.SetSidebarCustom(metrics);
        view.SetSidebar(Array.Empty<GlassSidebarItem>());
        try
        {
            Flush(window);
            Native.Call(typeof(GlassLauncherView), "SetSidebarProgress", view, .25d);
            var tide = (Grid)Native.Get(view, "_sidebarTide")!;
            VisualAssetChecks.Pump(() => tide.IsVisible && tide.ActualHeight > 0 && tide.Opacity > .99, "task sidebar water appears");
            var surface = Part<GlassSurface>(view, "SecondarySurface");
            Native.Check(((Grid)surface.Child).Children[0] == tide && !tide.IsHitTestVisible && metrics.IsVisible &&
                tide.Clip is RectangleGeometry rounded && rounded.RadiusX == surface.CornerRadius.TopLeft,
                "Task water did not run behind the interactive statistics within the rounded sidebar.");
            var water = (StreamGeometry)Native.Get(tide, "_waterGeometry")!;
            double previous = water.Bounds.Top;
            Native.Call(typeof(GlassLauncherView), "SetSidebarProgress", view, .75d);
            VisualAssetChecks.Pump(() => water.Bounds.Top < previous - tide.ActualHeight * .4, "task sidebar water rises with total progress");
            Native.Call(typeof(GlassLauncherView), "SetSidebarProgress", view, [null]);
            VisualAssetChecks.Pump(() => tide.Visibility == Visibility.Hidden, "task sidebar water fades at completion");
            Native.Check(!(bool)Native.Get(tide, "_rendering")!, "The completed task's water still renders frames.");
        }
        finally
        {
            view.SetSidebarCustom(null!);
            view.SetState(State(image));
            Flush(window);
        }
    }

    private static void ContextTitlesAndCaption(Window window, GlassLauncherView view, ImageSource image)
    {
        foreach (var (page, title, resource) in new[] { (7, "实例管理", false), (5, "选择实例", false), (1, "资源中心", true), (3, "设置", false) })
        {
            view.SetState(State(image, home: false, back: true, navigation: page, resourceList: resource,
                pageTitle: "用于检查截断和标题按钮边界的较长页面标题 · 版本设置 - Fabulously Optimized"));
            view.SetSidebar(new[] { new GlassSidebarItem { Label = "上下文检查", IsSelected = true } });
            Flush(window);
            Native.Check(Part<TextBlock>(view, "SecondaryTitleText").Text == title,
                "A contextual page was labeled as home: page=" + page);
            Native.Check(Part<RowDefinition>(view, "PageHeaderRow").ActualHeight == 88 &&
                Part<FrameworkElement>(view, "PageHeading").Margin.Top == 40,
                "Non-home page headings lost their shared 88-DIP header and 40-DIP top inset.");
            NoOverlap(Bounds(Part<TextBlock>(view, "SecondaryTitleText"), view), Bounds(Part<FrameworkElement>(view, "SideRail"), view),
                "The secondary heading overlaps the contextual click rows.");
            CheckChromeTargets(view);
        }
        view.SetSidebar(Array.Empty<GlassSidebarItem>());
        view.SetState(State(image));
        var workspaceType = Native.Type("PCL.GlassAccountWorkspace");
        var constructor = workspaceType.GetConstructor(Native.Flags, null, [typeof(GlassLauncherView)], null)!;
        using var workspace = (IDisposable)constructor.Invoke([view]);
        var scene = (Grid)Native.Property(workspaceType, "Scene").GetValue(workspace)!;
        var side = (FrameworkElement)Native.Property(workspaceType, "Side").GetValue(workspace)!;
        // Scene hosts the account page first and the skin library page after it.
        var titleGroup = (Grid)((Grid)scene.Children[0]).Children[0];
        var frost = (GlassSurface)titleGroup.Children[0];
        var accountTitle = (TextBlock)titleGroup.Children[1];
        view.SetAccountWorkspace(side, scene);
        try {
            view.SetAccountWorkspaceOpen(true, immediate: true);
            Flush(window);
            var pageFrost = Part<GlassSurface>(view, "PageTitleBacking");
            Native.Check(accountTitle.Text == "切换账号" && frost.IsVisible && ReferenceEquals(frost.Style, pageFrost.Style) &&
                ReferenceEquals(frost.WallpaperSource, view.FindName("WallpaperImage") is Image wallpaper ? wallpaper.Source : null) &&
                frost.WallpaperSource is not null && Contains(Bounds(frost, view), Bounds(accountTitle, view)),
                "The account-switch heading lost the shared frosted material directly behind its text.");
            var deck = (Grid)Native.Get(workspace, "_deck")!;
            var cards = (List<FrameworkElement>)Native.Get(workspace, "_cards")!;
            var front = (GlassSurface)Native.Call(workspaceType, "DeckCard", workspace, new TextBlock { Text = "当前账号" }, "当前账号")!;
            var rearContent = new Border { Background = Brushes.Yellow, Width = 156, Height = 100,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var back = (GlassSurface)Native.Call(workspaceType, "DeckCard", workspace, rearContent, "添加正版账号")!;
            cards.Add(front); deck.Children.Add(front);
            cards.Add(back); deck.Children.Add(back);
            Native.Call(workspaceType, "LayoutDeck", workspace);
            foreach (bool darkText in new[] { false, true }) {
                view.SetState(State(image, useDarkText: darkText));
                foreach (bool hasWallpaper in new[] { false, true }) {
                    view.SetWallpaper(hasWallpaper ? image : null!);
                    view.SetDesktopBackdropActive(!hasWallpaper);
                    Flush(window);
                    Rect overlap = Rect.Intersect(Bounds(front, view), Bounds(rearContent, view));
                    Native.Check(overlap.Width > 20 && overlap.Height > 20, "The test must put rear account content beneath the front card.");
                    var pixel = new Int32Rect((int)(overlap.Left + overlap.Width / 2), (int)(overlap.Top + overlap.Height / 2), 1, 1);
                    byte[] SampleOverlap() {
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(view);
                        var color = new byte[4];
                        bitmap.CopyPixels(pixel, color, 4, 0);
                        return color;
                    }
                    byte[] withRearContent = SampleOverlap();
                    rearContent.Visibility = Visibility.Hidden;
                    Flush(window);
                    Native.Check(withRearContent.SequenceEqual(SampleOverlap()), $"Rear content bled through the active account card, wallpaper={hasWallpaper}, dark text={darkText}.");
                    rearContent.Visibility = Visibility.Visible;
                    Native.Check(front.Child is Grid { Effect: null } && back.Child is Grid { Effect: null },
                        "Account-card content must keep the same sharp rendering in both background modes.");
                }
            }
            CheckAccountArc(window, view, workspace, deck, cards, image);
        } finally {
            view.SetWallpaper(image);
            view.SetDesktopBackdropActive(false);
            view.SetState(State(image));
            view.SetAccountWorkspace(null!, null!);
            Flush(window);
        }
    }

    private static void CheckAccountArc(Window window, GlassLauncherView view, object workspace, Grid deck,
        List<FrameworkElement> cards, ImageSource image)
    {
        var previous = (Button)Native.Get(workspace, "_previousCard")!;
        var next = (Button)Native.Get(workspace, "_nextCard")!;
        var dots = (StackPanel)Native.Get(workspace, "_dots")!;
        var motion = (SpringMotion)Native.Get(workspace, "_deckMotion")!;
        double originalWidth = view.Width, originalHeight = view.Height;
        view.SetDesktopBackdropActive(false);
        view.SetWallpaper(image);
        view.SetState(State(image, useDarkText: false));
        cards.Clear();
        deck.Children.Clear();
        for (int i = 0; i < 9; i++)
        {
            string name = "Player" + (i + 1);
            bool microsoft = i == 3;
            var card = (FrameworkElement)Native.Call(workspace.GetType(), "AccountCard", workspace, name, name,
                microsoft ? "正版账号" : "离线账号", microsoft, microsoft ? image : null,
                (Action)(() => { }), (Action)(() => { }), microsoft, null, true, null, "00000000000000000000000000000123")!;
            deck.Children.Add(card);
            cards.Add(card);
            dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Brushes.White, Margin = new Thickness(3, 0, 3, 0) });
        }
        Native.Set(workspace, "_front", 4);
        motion.Snap(4);
        static Point Mid(Rect rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        static StackPanel Profile(FrameworkElement card) => (StackPanel)((Grid)((Grid)card.Tag).Children[0]).Tag;
        void CheckGeometry()
        {
            var size = cards[4].RenderSize;
            double maxOffset = 0;
            foreach (var card in cards)
            {
                Rect face = Bounds(card, view);
                Rect portrait = Bounds((FrameworkElement)Profile(card).Children[0], view);
                // One layout size; depth only scales the face uniformly, never past full size.
                Native.Check(card.RenderSize == size && face.Height <= size.Height + .001 &&
                    Math.Abs(face.Width / face.Height - size.Width / size.Height) < .001,
                    $"Account cards must share one size and scale uniformly: {face.Size} vs {size}.");
                // Portrait, name, kind and action form one group centred in the card.
                Rect action = Bounds((FrameworkElement)Profile(card).Children[3], view);
                Rect group = Rect.Union(portrait, action);
                double offset = (Mid(group) - Mid(face)).Length;
                Native.Check(portrait.Width > 0 && offset < .5 && Math.Abs(Mid(portrait).X - Mid(face).X) < .01 &&
                    Math.Abs(Mid(action).X - Mid(face).X) < .5 && action.Width < face.Width * .7,
                    $"Account card layout: portrait {portrait}, action {action} in {face}.");
                maxOffset = Math.Max(maxOffset, offset);
            }
            Console.WriteLine($"Account carousel: {cards.Count} cards at {size}, max group offset {maxOffset:F3} DIP.");
        }
        foreach (var (width, height) in new[] { (810, 470), (1120, 720), (1400, 800) })
        {
            view.Width = width; view.Height = height;
            Flush(window);
            CheckGeometry();
            var center = Bounds(cards[4], view);
            var left = Bounds(previous, view);
            var right = Bounds(next, view);
            var pager = Bounds(dots, view);
            Native.Check(left.Width >= 39 && right.Width >= 39 && Math.Abs(Mid(left).Y - Mid(center).Y) < 2 &&
                Math.Abs(Mid(right).Y - Mid(center).Y) < 2 && pager.Bottom < center.Top &&
                Math.Abs(Mid(pager).X - Mid(center).X) < 2, "Account navigation lost its side arrows or top indicator.");
            foreach (var item in cards)
            {
                Rect face = Bounds(item, view);
                Native.Check(face.Left > left.Right && face.Right < right.Left, "An account card covered a navigation arrow.");
                Native.Check(((Grid)item.Tag).IsHitTestVisible == (item == cards[4]), "Rear account controls were actionable.");
            }
            Native.Check(Bounds((FrameworkElement)Profile(cards[4]).Children[3], view).Bottom < center.Bottom - 22,
                "The account action overlapped the UUID footer.");
            if (width < 1120) continue;
            double previousStrip = center.Width;
            Rect inner = center;
            for (int i = 1; i <= 4; i++)
            {
                Rect a = Bounds(cards[4 - i], view), b = Bounds(cards[4 + i], view);
                double strip = b.Right - inner.Right;
                // Each layer recedes: smaller, vertically within the one before it, and
                // showing a narrower strip beyond it on both sides.
                Native.Check(Math.Abs(Mid(a).X + Mid(b).X - 2 * Mid(center).X) < 2 &&
                    Math.Abs(a.Height - b.Height) < .5 && b.Height < inner.Height - 1 &&
                    b.Top >= inner.Top && b.Bottom <= inner.Bottom &&
                    strip > 0 && strip < previousStrip && b.Left < inner.Right,
                    "Cards must recede symmetrically along the arc and stack tighter toward both ends.");
                if (i == 1 && width >= 1400) Native.Check(strip >= center.Width * .5,
                    "The nearest accounts no longer expose enough of their faces.");
                if (i == 1)
                {
                    foreach (int neighbor in new[] { 3, 5 })
                        NoOverlap(center, Bounds((FrameworkElement)Profile(cards[neighbor]).Children[0], view),
                            "The front card covered a neighbouring portrait.");
                    // Each nearest neighbour shows its UUID on the edge the front card leaves exposed.
                    static TextBlock Uuid(FrameworkElement card) => ((Grid)((Grid)card.Tag).Children[0]).Children
                        .OfType<Decorator>().Select(footer => footer.Child).OfType<TextBlock>().Single(text => text.Text.StartsWith("UUID"));
                    Rect front = Bounds(Uuid(cards[4]), view), before = Bounds(Uuid(cards[3]), view), after = Bounds(Uuid(cards[5]), view);
                    Native.Check(front.Left < center.Left + 24 && before.Right <= center.Left && after.Left >= center.Right &&
                        new[] { 3, 4, 5 }.All(index => ((FrameworkElement)Uuid(cards[index]).Parent).Opacity > .99),
                        $"UUID footers must show on the front and nearest cards: {before} | {front} | {after}.");
                }
                previousStrip = strip;
                inner = b;
            }
        }
        motion.Snap(4.5);
        Flush(window);
        CheckGeometry();
        motion.Snap(4);
        next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, next));
        VisualAssetChecks.Pump(() => Panel.GetZIndex(cards[5]) > Panel.GetZIndex(cards[4]), "switch to next account card");
        previous.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, previous));
        VisualAssetChecks.Pump(() => Panel.GetZIndex(cards[4]) > Panel.GetZIndex(cards[5]), "switch to previous account card");
        view.Width = originalWidth; view.Height = originalHeight;
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current is not null;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static void Layout(Window window, GlassLauncherView view, int width, int height)
    {
        view.Width = width; view.Height = height; window.Width = width; window.Height = height;
        VisualAssetChecks.Pump(() => Math.Abs(view.ActualWidth - width) < 1 && Math.Abs(view.ActualHeight - height) < 1, "Reference-shell viewport");
        Flush(window); WorkbenchFrame(view);
        Rect frame = Bounds(Part<FrameworkElement>(view, "MainSurface"), view);
        Rect pane = Bounds(Part<FrameworkElement>(view, "SecondarySurface"), view);
        Rect profile = Bounds(Part<FrameworkElement>(view, "PrimaryCard"), view);
        Rect icon = Bounds(Part<FrameworkElement>(view, "InstanceImage"), view);
        Rect title = Bounds(Part<FrameworkElement>(view, "InstanceNameText"), view);
        Rect launch = Bounds(Part<FrameworkElement>(view, "LaunchButton"), view);
        Rect recentWorld = Bounds(Part<FrameworkElement>(view, "RecentWorldCard"), view);
        Rect choose = Bounds(Button(view, "选择实例"), view);
        Rect manage = Bounds(Part<Button>(view, "InstanceSettingsButton"), view);
        Native.Check(Contains(pane, profile) && Contains(pane, launch) && Contains(pane, icon) && Contains(pane, recentWorld) &&
            recentWorld.Left >= pane.Left + 11.5 && recentWorld.Right <= pane.Right - 11.5 &&
            icon.Width == 64 && icon.Height == 64 && icon.Bottom <= title.Top + .05 && title.Bottom <= launch.Top + .05 &&
            launch.Bottom <= choose.Top + .05 && Math.Abs(launch.Width - (width < 960 ? 180 : 190)) < 1 &&
            Math.Abs(launch.Height - 48) < 1,
            $"The game icon/name/start/recent-world hierarchy overflowed or left the home pane at {width}: pane={pane}, recentWorld={recentWorld}.");
        Native.Check(Contains(pane, choose) && Contains(pane, manage) && choose.Right < manage.Left &&
            Contains(pane, Bounds(Part<Button>(view, "ExpandButton"), view)) &&
            Bounds(Part<Button>(view, "ExpandButton"), view).Bottom < icon.Top,
            "The home header plus/footer selection-management actions do not match their pane positions.");
        Native.Check(!Descendants(Part<FrameworkElement>(view, "HomePanel")).OfType<Button>().Any(button => button.IsVisible && button.IsHitTestVisible),
            "The default right home area retained active central launch/account controls.");
        foreach (string id in new[] { "LaunchButton", "ExpandButton", "InstanceSettingsButton", "AccountButton", "NavLaunch", "NavDownload", "NavFavorites", "NavSettings", "NavOther" }) Target(Part<Button>(view, id), width);
        foreach (string name in new[] { "选择实例", "最小化窗口", "关闭窗口" }) Target(Button(view, name), width);
        Click(Part<Button>(view, "ExpandButton"));
        VisualAssetChecks.Pump(() => Part<FrameworkElement>(view, "AuxiliaryCards").IsHitTestVisible, "Startup options");
        Flush(window);
        launch = Bounds(Part<FrameworkElement>(view, "LaunchButton"), view);
        Rect options = Bounds(Part<FrameworkElement>(view, "AuxiliaryCards"), view);
        Native.Check(Contains(frame, options) && options.Left >= pane.Left - 1 && options.Right <= pane.Right + 1 && options.Top < 140,
            "Header plus did not reveal options near the top inside the home pane: " + options + " pane " + pane + " frame " + frame);
        NoOverlap(launch, options, $"Startup options cover the primary launch action at {width}: {launch} vs {options}.");
        Rect movedProfile = Bounds(Part<FrameworkElement>(view, "PrimaryCard"), view);
        NoOverlap(movedProfile, options, $"Startup options cover the instance at {width}: {movedProfile} vs {options}.");
        NoOverlap(Bounds(Part<FrameworkElement>(view, "DependencyCard"), view), Bounds(Part<FrameworkElement>(view, "RecentWorldCard"), view), "Startup cards overlap.");
        Click(Part<Button>(view, "ExpandButton"));
        VisualAssetChecks.Pump(() => Part<FrameworkElement>(view, "AuxiliaryCards").Visibility == Visibility.Hidden, "Close startup options");
        InternalWallpaperAndContext(window, view, width);
    }

    private static void RailMaterialIsolation(Window window, GlassLauncherView view, ImageSource icon)
    {
        double density = GlassMaterial.GetOpacityMultiplier(view);
        var failures = new List<string>();
        ImageSource Pattern(bool invert) {
            var drawing = new DrawingGroup();
            using (DrawingContext context = drawing.Open()) {
                context.DrawRectangle(invert ? Brushes.White : Brushes.Black, null, new Rect(0, 0, 560, 720));
                context.DrawRectangle(invert ? Brushes.Black : Brushes.White, null, new Rect(560, 0, 560, 720));
            }
            drawing.Freeze(); var image = new DrawingImage(drawing); image.Freeze(); return image;
        }
        byte[] Pixel(Point point) {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view); byte[] pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0); return pixel;
        }
        try {
            foreach (bool darkText in new[] { false, true }) {
                view.SetState(State(icon, useDarkText: darkText)); view.SetWallpaper(null!);
                GlassMaterial.SetOpacityMultiplier(view, .85); view.SetDesktopBackdropActive(true); Flush(window);
                Rect rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
                Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
                Rect controls = Bounds(Part<FrameworkElement>(view, "WindowControlsSurface"), view);
                Point railPoint = new(rail.Left + rail.Width / 2, rail.Top + rail.Height * .65);
                Point bodyPoint = new(body.Right - 64, body.Bottom - 100);
                Point controlsOverhangPoint = new(controls.Right - 4, controls.Top + controls.Height / 2);
                Point bodyCornerOutsideArc = new(body.Right - 2, body.Top + 2);
                byte[] railPixel = Pixel(railPoint), bodyPixel = Pixel(bodyPoint), overhangPixel = Pixel(controlsOverhangPoint);
                Rect account = Bounds(Part<FrameworkElement>(view, "AccountCardSurface"), view);
                var desktopRegions = view.GetDesktopBackdropRegions();
                Native.Check(desktopRegions.Count == 4 && Same(desktopRegions[GlassLauncherView.AccountRegionIndex].Bounds, account),
                    "The default material must cover the rail, workspace, caption controls and account card.");
                bool transparent = (bool)Native.Property(typeof(GlassSurface), "CanUseTransparency").GetValue(Part<GlassSurface>(view, "ApplicationBackdrop"))!;
                if (transparent && railPixel[3] > bodyPixel[3] + 1)
                    failures.Add($"rail is more opaque than the body (darkText={darkText}, alpha={railPixel[3]}/{bodyPixel[3]})");
                if (transparent && overhangPixel[3] >= 250)
                    failures.Add($"controls overhang lost translucent desktop material (darkText={darkText}, alpha={overhangPixel[3]}/{bodyPixel[3]})");
                var wallpaper = Part<Image>(view, "WallpaperImage");
                view.SetWallpaper(Pattern(false)); wallpaper.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 40 }; Flush(window);
                byte[] firstRail = Pixel(railPoint), firstBody = Pixel(bodyPoint), firstOverhang = Pixel(controlsOverhangPoint), firstCorner = Pixel(bodyCornerOutsideArc);
                var viewport = Part<Grid>(view, "WallpaperViewport");
                if (!viewport.ClipToBounds || !Contains(body, Bounds(viewport, view))) failures.Add("the wallpaper clip viewport extends outside the main panel");
                var backdropRegions = view.GetDesktopBackdropRegions();
                Native.Check(GlassMaterial.GetWallpaperSource(Part<GlassSurface>(view, "NavigationSurface")) is null &&
                    GlassMaterial.GetDesktopBackdropEnabled(Part<GlassSurface>(view, "NavigationSurface")) && !GlassMaterial.GetDesktopBackdropEnabled(Part<FrameworkElement>(view, "BodyFrame")) &&
                    backdropRegions.Count == 3 && Same(backdropRegions[0].Bounds, rail) && Same(backdropRegions[1].Bounds, controls) &&
                    Same(backdropRegions[2].Bounds, account),
                    "Wallpaper mode disabled rail/controls Acrylic or kept native sampling under the wallpaper panel.");
                view.SetWallpaper(Pattern(true)); Flush(window);
                byte[] secondRail = Pixel(railPoint), secondBody = Pixel(bodyPoint), secondOverhang = Pixel(controlsOverhangPoint), secondCorner = Pixel(bodyCornerOutsideArc);
                if (Enumerable.Range(0, 4).Any(channel => Math.Abs(firstRail[channel] - secondRail[channel]) > 3))
                    failures.Add("a wallpaper pattern/blur is visible through the detached rail");
                double backdropOpacity = GlassMaterial.GetMinimumBackdropOpacity(Part<GlassSurface>(view, "WindowControlsChrome"));
                int visibleDifference = Math.Max(2, (int)Math.Ceiling(8 * (1 - backdropOpacity)));
                int cornerDifference = Enumerable.Range(0, 3).Max(channel => Math.Abs(firstCorner[channel] - secondCorner[channel]));
                if (!SystemParameters.HighContrast && transparent && cornerDifference < visibleDifference)
                    failures.Add($"window controls frost lost the wallpaper sample at BodyFrame's top-right edge (pixel difference {cornerDifference}).");
                Point unmaskedBodyCornerBelowControls = new(body.Right - 1, controls.Bottom + 14);
                byte[] belowControlsRightEdge = Pixel(new Point(body.Right + 2, controls.Bottom + 14));
                if (belowControlsRightEdge[3] != 0)
                    failures.Add("body wallpaper leaked into the staggered right inset below WindowControlsSurface");
                _ = unmaskedBodyCornerBelowControls;
                if (!SystemParameters.HighContrast && Enumerable.Range(0, 3).All(channel => Math.Abs(firstBody[channel] - secondBody[channel]) < 40))
                    failures.Add("the main panel lost its actual wallpaper while isolating the rail");
                if (!darkText && !SystemParameters.HighContrast && transparent) {
                    var uniformGreyDrawing = new DrawingGroup();
                    using (DrawingContext ctx = uniformGreyDrawing.Open())
                        ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(197, 197, 197)), null, new Rect(0, 0, 1120, 720));
                    uniformGreyDrawing.Freeze();
                    var uniformGrey = new DrawingImage(uniformGreyDrawing);
                    uniformGrey.Freeze();
                    wallpaper.Effect = null;
                    view.SetWallpaper(uniformGrey); Flush(window);
                    byte[] controlsCenterBody = Pixel(new Point(controls.Left + 18, controls.Bottom - 8));
                    byte[] controlsNearBodyEdge = Pixel(new Point(body.Right - 4, body.Top + 18));
                    byte[] controlsJustOutsideBody = Pixel(new Point(body.Right + 2, body.Top + 18));
                    static double CompositeOverDesktop(byte[] pbgra, byte desktopChannel) => pbgra[2] + (255 - pbgra[3]) / 255d * desktopChannel;
                    double centerOnLavender = CompositeOverDesktop(controlsCenterBody, 225);
                    double insideEdgeOnLavender = CompositeOverDesktop(controlsNearBodyEdge, 225);
                    double outsideEdgeOnLavender = CompositeOverDesktop(controlsJustOutsideBody, 225);
                    if (insideEdgeOnLavender < centerOnLavender - 6 || Math.Abs(outsideEdgeOnLavender - insideEdgeOnLavender) > 16)
                        failures.Add($"window controls frost darkened or stepped sharply across BodyFrame edge (center={centerOnLavender:0.#}, insideEdge={insideEdgeOnLavender:0.#}, outsideEdge={outsideEdgeOnLavender:0.#})");
                    Rect sec = Bounds(Part<FrameworkElement>(view, "SecondarySurface"), view);
                    byte[] secTop = Pixel(new Point(sec.Left + sec.Width / 2, sec.Top + 6));
                    byte[] secMid = Pixel(new Point(sec.Left + sec.Width / 2, sec.Top + sec.Height / 2));
                    if (Math.Abs(secTop[0] - secMid[0]) > 4)
                        failures.Add($"WallpaperBlurCache darkened near top edge (top={secTop[0]}, mid={secMid[0]})");
                }
                view.SetWallpaper(Pattern(true)); wallpaper.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 40 }; Flush(window);
                double previousOpacity = wallpaper.Opacity;
                wallpaper.Opacity = 0; Flush(window);
                byte[] zeroOpacityBody = Pixel(bodyPoint);
                wallpaper.Opacity = previousOpacity;
                if (zeroOpacityBody[3] != 255)
                    failures.Add($"zero-opacity wallpaper exposed the desktop (darkText={darkText}, alpha={zeroOpacityBody[3]})");
                wallpaper.Effect = null;
            }
            Native.Check(failures.Count == 0, "Independent surface materials: " + string.Join("; ", failures));
        }
        finally {
            var wallpaper = Part<Image>(view, "WallpaperImage");
            wallpaper.Opacity = 1; wallpaper.Effect = null; view.SetDesktopBackdropActive(false);
            GlassMaterial.SetOpacityMultiplier(view, density); view.SetState(State(icon)); view.SetWallpaper(Image()); Flush(window);
        }
    }

    private static void DesktopMaterial(Window window, GlassLauncherView view, ImageSource icon)
    {
        double density = GlassMaterial.GetOpacityMultiplier(view);
        try {
            view.SetState(State(icon, useDarkText: false)); view.SetWallpaper(null!);
            GlassMaterial.SetOpacityMultiplier(view, .85); view.SetDesktopBackdropActive(true); Flush(window);
            var backdrop = Part<GlassSurface>(view, "ApplicationBackdrop");
            var ambient = (Grid)Native.Get(view, "_ambient")!;
            Native.Check(ambient.Visibility == Visibility.Collapsed, "Decorative lighting overlaid the active desktop material.");
            Native.Check(GlassMaterial.GetDesktopBackdropEnabled(backdrop) && GlassMaterial.GetDesktopBackdropEnabled(Part<GlassSurface>(view, "NavigationSurface")),
                "The main surface still blocks the desktop material inherited by its navigation rail.");
            Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
            Rect rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
            byte[] Sample(Point point) {
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view); byte[] pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0); return pixel;
            }
            Point empty = new(body.Right - 64, body.Bottom - 100);
            byte[] tint = Sample(empty);
            bool enabled = (bool)Native.Property(typeof(GlassSurface), "CanUseTransparency").GetValue(backdrop)!;
            Native.Check(enabled ? tint[3] is >= 215 and <= 219 : tint[3] == 255,
                "The main backdrop ignores its 85% opacity or lost the solid accessibility fallback: " + tint[3]);
            Native.Check(Math.Abs(tint[0] - tint[1]) <= 1 && Math.Abs(tint[1] - tint[2]) <= 1,
                "The dark material regained a blue background tint.");
            Native.Check(Sample(new Point((rail.Right + body.Left) / 2, view.ActualHeight / 2))[3] == 0,
                "Desktop material filled the transparent gap between the detached surfaces.");
            Native.Check(view.Opacity == 1 && Part<Button>(view, "LaunchButton").Opacity == 1 && ((SolidColorBrush)view.Resources["GlassTextBrush"]).Color.A == 255,
                "Background translucency faded the foreground content.");
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !SystemParameters.HighContrast && enabled) {
                GlassMaterial.SetDesktopBackdropEnabled(window, true);
                try {
                    using var liveBackdrop = GlassWindowBackdrop.Attach(window, new GlassBackdropOptions {
                        UseDarkTheme = true, ManageWindowRegion = false, RegionsForClientSize = view.GetDesktopBackdropRegions
                    });
                    liveBackdrop.SetRegions(view.GetDesktopBackdropRegions());
                    if (liveBackdrop.Status == GlassBackdropStatus.EnergySaver) {
                        Native.Check(liveBackdrop.NativeBackdropHandle == 0 && !liveBackdrop.HasDesktopBackdrop,
                            "Native backdrop was active while Windows energy saver was on.");
                    } else {
                        VisualAssetChecks.Pump(() => liveBackdrop.HasDesktopBackdrop || liveBackdrop.Status == GlassBackdropStatus.Failed,
                            "the Windows 11 desktop blur effect to finish loading");
                        Native.Check(liveBackdrop.HasDesktopBackdrop && liveBackdrop.NativeBackdropHandle != 0,
                            "Live Windows 11 host-backdrop composition did not activate: " + liveBackdrop.DiagnosticMessage);
                        object host = Native.Get(liveBackdrop, "_compositionHost")!;
                        object comp = Native.Get(host, "_composition")!;
                        bool blurred = (bool)Native.Property(host.GetType(), "HasBlurredEffectBrush").GetValue(host)!;
                        string diag = (string)Native.Property(comp.GetType(), "BlurDiagnostic").GetValue(comp)!;
                        Native.Check(blurred, "Desktop host-backdrop brush did not compile its Direct2D GaussianBlur effect factory: " + diag);
                        CheckWindowBackdropRecovery(window, liveBackdrop);
                        view.SetWallpaper(Image()); Flush(window);
                        liveBackdrop.SetRegions(view.GetDesktopBackdropRegions());
                        ResizeDesktopBackdrop(window, view, liveBackdrop, icon);
                    }
                } finally {
                    view.SetWallpaper(null!); Flush(window);
                    GlassMaterial.SetDesktopBackdropEnabled(window, false);
                }
            }
            view.SetDesktopBackdropActive(false); Flush(window);
            Native.Check(Sample(empty)[3] == 255, "Losing the native backdrop left an unsupported transparent main surface.");
            Native.Check(SystemParameters.HighContrast || ambient.Visibility == Visibility.Visible,
                "The solid default background lost its decorative lighting after the desktop material closed.");
            if (GlassMaterial.AllowsTransparency(view)) {
                GlassMaterial.SetAlphaFallback(view, true);
                foreach (double level in new[] { 0d, .5, 1d }) {
                    GlassMaterial.SetOpacityMultiplier(view, level);
                    view.SetDesktopBackdropActive(false); Flush(window);
                    int alpha = Sample(empty)[3];
                    double effectiveOpacity = Math.Max(level, GlassMaterial.GetMinimumBackdropOpacity(backdrop));
                    Native.Check(Math.Abs(alpha - effectiveOpacity * 255) <= 2,
                        $"Default background without native blur at {level:P0}: rendered alpha {alpha}.");
                }
            }
        }
        finally {
            view.ClearValue(GlassMaterial.AlphaFallbackProperty);
            view.SetDesktopBackdropActive(false); GlassMaterial.SetOpacityMultiplier(view, density);
            view.SetState(State(icon)); view.SetWallpaper(Image()); Flush(window);
        }
    }

    private static void FarewellBackdrop(Window window, GlassLauncherView view)
    {
        if (!MotionPreferences.AllowsAnimation) return;
        view.SetWallpaper(null!);
        Flush(window);
        bool forceEmpty = false;
        bool desktopEnabled = GlassMaterial.GetDesktopBackdropEnabled(window);
        GlassMaterial.SetDesktopBackdropEnabled(window, true);
        using var backdrop = GlassWindowBackdrop.Attach(window, new GlassBackdropOptions {
            ManageWindowRegion = false, EnableExperimentalWin10Backdrop = true,
            RegionsForClientSize = size => forceEmpty ? [] : view.GetDesktopBackdropRegions(size)
        });
        void UpdateRegions(object? sender, EventArgs args) => backdrop.SetRegions(view.GetDesktopBackdropRegions());
        view.RegionsChanged += UpdateRegions;
        try {
            UpdateRegions(null, EventArgs.Empty);
            VisualAssetChecks.Pump(() => backdrop.Status != GlassBackdropStatus.Recovering,
                "the native close fixture's desktop backdrop");
            var initial = view.GetDesktopBackdropRegions();
            Native.Check(initial.Count >= 3, "The close fixture has no starting backdrop.");
            if (backdrop.HasDesktopBackdrop) {
                // Native window notifications can precede the WPF region update.
                nint handle = backdrop.NativeBackdropHandle;
                Native.Check(handle != 0 && IsWindowVisible(handle), "The close fixture did not show the native frost.");
                forceEmpty = true;
                backdrop.SetPresence(.99);
                Native.Check(!IsWindowVisible(handle), "An empty frame reused stale native frost regions.");
                forceEmpty = false;
                backdrop.SetPresence(1);
            }
            bool completed = false;
            Native.Check(view.BeginFarewell(() => {
                Native.Check(view.GetDesktopBackdropRegions().Count == 0 && view.SurfaceClip.Bounds.IsEmpty,
                    "The window closed before its frosted surfaces disappeared.");
                Native.Check(backdrop.NativeBackdropHandle == 0 || !IsWindowVisible(backdrop.NativeBackdropHandle),
                    "The native frosted companion was still visible when closing completed.");
                completed = true;
            }), "The loaded workbench could not play the close animation.");
            void Advance(double controls, double body, double rail) {
                ((SpringMotion)Native.Get(view, "_byeControls")!).Snap(controls);
                ((SpringMotion)Native.Get(view, "_byeBody")!).Snap(body);
                ((SpringMotion)Native.Get(view, "_byeRail")!).Snap(rail);
                Native.Call(typeof(GlassLauncherView), "ApplyFarewell", view);
            }
            Advance(.7, .7, .65);
            var frame = view.GetDesktopBackdropRegions();
            var body = Part<FrameworkElement>(view, "BodyFrame");
            var bodyOpacity = Part<FrameworkElement>(view, "BodyContentRoot").Opacity;
            var rail = Part<FrameworkElement>(view, "NavigationSurface");
            var railClip = (RectangleGeometry)rail.Clip;
            var controls = Part<FrameworkElement>(view, "WindowControlsSurface");
            Native.Check(frame.Count >= 3 && frame[1].Bounds.Width < initial[1].Bounds.Width &&
                Same(frame[1].Bounds, body.TransformToAncestor(view).TransformBounds(body.Clip.Bounds)) &&
                Math.Abs(frame[1].Opacity - bodyOpacity) < .001 && bodyOpacity < .99,
                "The closing body did not shrink and fade its frost with the WPF surface.");
            Native.Check(Same(frame[0].Bounds, rail.TransformToAncestor(view).TransformBounds(railClip.Rect)) &&
                Math.Abs(frame[0].CornerRadius - railClip.RadiusX * ((ScaleTransform)rail.RenderTransform).ScaleX) < .001 &&
                Math.Abs(frame[0].Opacity - rail.Opacity) < .001,
                "The closing rail's frost detached from its scaled shape.");
            Native.Check(Same(frame[2].Bounds, Bounds(controls, view)) &&
                Math.Abs(frame[2].Opacity - controls.Opacity) < .001 &&
                frame[2].CornerRadius < initial[2].CornerRadius,
                "The window buttons kept their original frosted geometry while closing.");
            Advance(1, 1, .99);
            Native.Check(view.GetDesktopBackdropRegions().Count == 1 && !completed,
                "The side rail should remain the last visible surface during close.");
            Advance(1, 1, 1);
            VisualAssetChecks.Pump(() => completed, "the workbench close animation to finish");
            Console.WriteLine($"PASS close frost geometry, fade and final hide ({backdrop.Backend}).");
        }
        finally {
            view.RegionsChanged -= UpdateRegions;
            view.CancelFarewell();
            GlassMaterial.SetDesktopBackdropEnabled(window, desktopEnabled);
            view.SetWallpaper(Image());
            Flush(window);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    private static void SystemWallpaperFallback(Window window, GlassLauncherView view)
    {
        foreach (GlassBackdropStatus status in Enum.GetValues<GlassBackdropStatus>()) {
            bool terminalFailure = status is GlassBackdropStatus.UnsupportedPlatform or
                GlassBackdropStatus.LayeredWindowUnsupported or GlassBackdropStatus.Failed;
            Native.Check(!PCL.GlassShellIntegration.ShouldUseSystemWallpaperFallback(false, status) &&
                PCL.GlassShellIntegration.ShouldUseSystemWallpaperFallback(true, status) == terminalFailure,
                $"Unexpected Win10 wallpaper-fallback policy for {status}.");
        }
        var backdrop = Part<GlassSurface>(view, "ApplicationBackdrop");
        var rail = Part<GlassSurface>(view, "NavigationSurface");
        var controls = Part<GlassSurface>(view, "WindowControlsChrome");
        var image = Part<Image>(view, "WallpaperImage");
        var prior = image.Source;
        var system = Image();
        var custom = Image();
        try {
            view.SetWallpaper(null!);
            view.SetSystemWallpaperFallback(system);
            Flush(window);
            Native.Check(image.Source is null && ReferenceEquals(view.ActiveWallpaperHost, view),
                "System wallpaper was loaded as the user's own wallpaper or anchored to the wrong viewport.");
            Native.Check(new[] { backdrop, rail, controls }.All(surface => surface.PaintsWallpaper &&
                ReferenceEquals(surface.WallpaperSource, system) && ReferenceEquals(surface.WallpaperHost, view) && surface.BlurRadius > 0),
                "The Win10 fallback did not reuse the shared wallpaper for all three rounded surfaces.");
            if (backdrop.IsTransparencyActive) {
                Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
                Rect side = Bounds(rail, view);
                var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var gap = new byte[4];
                bitmap.CopyPixels(new Int32Rect((int)((side.Right + body.Left) / 2), (int)view.ActualHeight / 2, 1, 1), gap, 4, 0);
                Native.Check(gap[3] <= 1, "The system wallpaper fallback painted over the transparent gap.");
            }
            view.SetWallpaper(custom);
            Native.Check(ReferenceEquals(image.Source, custom) && ReferenceEquals(view.ActiveWallpaperMaterial, custom) &&
                !backdrop.PaintsWallpaper && ReferenceEquals(rail.WallpaperSource, system),
                "System wallpaper replaced a selected launcher wallpaper.");
            view.SetSystemWallpaperFallback(null);
            Native.Check(ReferenceEquals(view.ActiveWallpaperMaterial, custom) && rail.WallpaperSource is null && !controls.PaintsWallpaper,
                "Native backdrop recovery could not clear the temporary wallpaper material.");
        } finally {
            view.SetSystemWallpaperFallback(null);
            view.SetWallpaper(prior!);
            Flush(window);
        }
    }

    private static void CheckWindowBackdropRecovery(Window window, GlassWindowBackdrop backdrop)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        object initialHost = Native.Get(backdrop, "_compositionHost")!;
        int generation = backdrop.CompositionGeneration;
        var sessionDisplay = new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
        var acDc = new Guid("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
        var saver = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            ? new Guid("550e8400-e29b-41d4-a716-446655440000")
            : new Guid("e00958c0-c213-4ace-ac77-fecced2eeea5");
        nint notification = Marshal.AllocHGlobal(24);
        try {
            void SendSetting(Guid setting, int value) {
                Marshal.StructureToPtr(setting, notification, false);
                Marshal.WriteInt32(notification, 16, sizeof(uint));
                Marshal.WriteInt32(notification, 20, value);
                SendMessage(hwnd, 0x0218, 0x8013, notification);
            }

            SendMessage(hwnd, 0x007E, 32, 0); // WM_DISPLAYCHANGE.
            Native.Check(ReferenceEquals(Native.Get(backdrop, "_compositionHost"), initialHost), "A native hook rebuilt the backdrop synchronously.");
            window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => {
                SendMessage(hwnd, 0x0218, 0x12, 0); // PBT_APMRESUMEAUTOMATIC.
                SendSetting(sessionDisplay, 0);
                SendSetting(sessionDisplay, 1);
            }));
            VisualAssetChecks.Pump(() => backdrop.HasDesktopBackdrop && backdrop.CompositionGeneration > generation,
                "the combined display topology, resume and display wake recovery");
            string recovered = backdrop.DiagnosticMessage;
            Native.Check(backdrop.CompositionGeneration == generation + 1 && backdrop.LastHResult == 0 &&
                recovered.Contains("DisplayTopology") && recovered.Contains("SystemResume") && recovered.Contains("DisplayWake"),
                "Display and resume notifications did not coalesce into one successful host replacement: " + recovered);
            Native.Check((nint)Native.Property(initialHost.GetType(), "Handle").GetValue(initialHost)! == 0,
                "The old composition HWND survived recovery.");

            generation = backdrop.CompositionGeneration;
            SendMessage(hwnd, 0x0218, 0x0A, 0); // Generic status broadcast with the real, unchanged AC/DC state.
            Task settled = Task.Delay(300);
            VisualAssetChecks.Pump(() => settled.IsCompleted, "an unchanged power-status broadcast to settle");
            Native.Check(backdrop.CompositionGeneration == generation, "An unchanged power status unnecessarily recreated the host.");

            object state = Native.Get(backdrop, "_systemState")!;
            int originalPower = (int)Native.Get(state, "_powerSource")!;
            int newPower = originalPower == 0 ? 1 : 0;
            SendSetting(acDc, newPower);
            VisualAssetChecks.Pump(() => backdrop.HasDesktopBackdrop && backdrop.CompositionGeneration > generation,
                "the AC/DC source-change recovery");
            Native.Check(backdrop.DiagnosticMessage.Contains("PowerSource") &&
                backdrop.DiagnosticMessage.Contains(newPower == 0 ? "power=AC" : "power=battery"),
                "Recovery omitted the changed power source: " + backdrop.DiagnosticMessage);
            if (originalPower >= 0) SendSetting(acDc, originalPower);

            SendSetting(saver, 1);
            VisualAssetChecks.Pump(() => backdrop.Status == GlassBackdropStatus.EnergySaver,
                "the Windows energy saver fallback");
            Native.Check(backdrop.NativeBackdropHandle == 0 && !backdrop.HasDesktopBackdrop && backdrop.DiagnosticMessage.Contains("energySaver=on"),
                "Energy saver left a native acrylic window active: " + backdrop.DiagnosticMessage);
            SendSetting(saver, 0);
            VisualAssetChecks.Pump(() => backdrop.HasDesktopBackdrop, "desktop acrylic to resume after energy saver ends");
            Native.Check(backdrop.DiagnosticMessage.Contains("energySaver=off") && backdrop.LastHResult == 0,
                "Energy saver recovery did not report resumed acrylic: " + backdrop.DiagnosticMessage);
        } finally { Marshal.FreeHGlobal(notification); }
    }

    private static void CheckBackdropRecovery(nint window, Func<object?> readHost, int message, nint reason, nint data = 0)
    {
        object previous = readHost() ?? throw new InvalidOperationException("The recovery fixture has no native host.");
        SendMessage(window, message, reason, data);
        SendMessage(window, message, reason, data);
        Native.Check(ReferenceEquals(readHost(), previous), "The native hook rebuilt the backdrop synchronously.");
        VisualAssetChecks.Pump(() => readHost() is { } current && !ReferenceEquals(current, previous),
            $"native backdrop host is rebuilt after message 0x{message:X4}");
        Native.Check((nint)Native.Property(previous.GetType(), "Handle").GetValue(previous)! == 0,
            "The old composition window survived the replacement.");
    }

    private static void ResizeDesktopBackdrop(Window window, GlassLauncherView view, GlassWindowBackdrop backdrop, ImageSource icon)
    {
        nint main = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        nint material = backdrop.NativeBackdropHandle;
        var resizeFlags = new List<uint>();
        var resizeSizes = new List<Size>();
        SubclassProc observe = (hwnd, message, wParam, lParam, _, _) =>
        {
            if (message == 0x0047 && lParam != 0)
            {
                var position = Marshal.PtrToStructure<WindowPosition>(lParam);
                if ((position.Flags & 0x0001) == 0) {
                    resizeFlags.Add(position.Flags);
                    resizeSizes.Add(new Size(position.Width, position.Height));
                }
            }
            return DefSubclassProc(hwnd, message, wParam, lParam);
        };
        double width = window.Width, height = window.Height, viewWidth = view.Width, viewHeight = view.Height;
        double allowance = view.LeftExpansionAllowance;
        object host = Native.Get(backdrop, "_compositionHost")!;
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        Native.Check(SetWindowSubclass(material, observe, 1, 0), "Could not observe the owned backdrop HWND.");
        try
        {
            view.SetLeftExpansionAllowance(GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom);
            Flush(window);
            backdrop.SetRegions(view.GetDesktopBackdropRegions());
            void CheckLeftEdge()
            {
                double left = view.PointToScreen(view.GetDesktopBackdropRegions()[0].Bounds.TopLeft).X;
                Native.Check(GetWindowRect(material, out ClientRect frame) && Math.Abs(frame.Left - left) <= 1,
                    "The native blur companion extends into the rail's transparent expansion space.");
            }
            CheckLeftEdge();
            view.SetState(State(icon, reduceMotion: false, useDarkText: false));
            void CheckRailMotion(bool expanded, double[] steps)
            {
                view.SetRailExpanded(expanded);
                if (view.IsRailAnimating)
                {
                    backdrop.SetRegions(view.GetDesktopBackdropRegions(), reserveLeftInset: true);
                    double clientLeft = view.PointToScreen(new Point()).X;
                    Native.Check(GetWindowRect(material, out ClientRect animationBounds) && Math.Abs(animationBounds.Left - clientLeft) <= 1,
                        "The native backdrop did not reserve the left inset before the first animated frame.");
                    Rect initialRail = view.GetDesktopBackdropRegions()[0].Bounds;
                    var applyExpansion = Native.Method(typeof(GlassLauncherView), "ApplyRailExpansion");
                    foreach (double progress in steps)
                    {
                        applyExpansion.Invoke(view, [progress]);
                        window.UpdateLayout();
                        var regions = view.GetDesktopBackdropRegions();
                        backdrop.SetRegions(regions, reserveLeftInset: true);
                        Rect rail = regions[0].Bounds;
                        Rect nativeRail = ((GlassWindowRegion[])Native.Get(host, "_regions")!)[0].Bounds;
                        Native.Check(Math.Abs(rail.Width - initialRail.Width) > 1 && Math.Abs(nativeRail.Left - rail.Left) < .1 &&
                            Math.Abs(nativeRail.Width - rail.Width) < .1,
                            $"The native blur clip did not follow rail motion at {progress}: arranged={rail}, native={nativeRail}.");
                        Native.Check(GetWindowRect(material, out ClientRect frame) && frame.Left == animationBounds.Left && frame.Right == animationBounds.Right,
                            "The native backdrop changed window bounds during rail motion.");
                    }
                }
                view.SetRailExpanded(expanded, immediate: true);
                Flush(window);
                backdrop.SetRegions(view.GetDesktopBackdropRegions());
                CheckLeftEdge();
            }
            CheckRailMotion(true, [.25, .70, 1.05]);
            CheckRailMotion(false, [.75, .40, .10]);
            // Exercise the actual spring, including both idle endpoints, using the
            // workbench's persistent left inset. Changing the HWND size can flash.
            if (MotionPreferences.AllowsAnimation) {
                void FollowRail(object? sender, EventArgs args) =>
                    backdrop.SetRegions(view.GetDesktopBackdropRegions(), reserveLeftInset: true);
                FollowRail(null, EventArgs.Empty);
                Native.Check(GetWindowRect(material, out ClientRect resting), "Missing resting backdrop bounds.");
                resizeFlags.Clear();
                resizeSizes.Clear();
                view.RegionsChanged += FollowRail;
                try {
                    foreach (bool expand in new[] { true, false }) {
                        view.SetRailExpanded(expand);
                        VisualAssetChecks.Pump(() => !view.IsRailAnimating, "finish the live rail spring");
                        Flush(window);
                        Native.Check(GetClientRect(main, out ClientRect client), "Failed to read actual client bounds.");
                        var painted = view.GetDesktopBackdropRegions(new Size(client.Right / dpi.DpiScaleX, client.Bottom / dpi.DpiScaleY));
                        var applied = (GlassWindowRegion[])Native.Get(host, "_regions")!;
                        Native.Check(GetWindowRect(material, out ClientRect current) && current.Left == resting.Left &&
                            current.Right == resting.Right && resizeFlags.Count == 0 && Same(painted[0].Bounds, applied[0].Bounds) &&
                            Same(painted[2].Bounds, applied[2].Bounds),
                            $"Rail expand={expand}, host={resting.Left}..{resting.Right} -> {current.Left}..{current.Right}, resizes={string.Join(" -> ", resizeSizes)}, " +
                            $"rail={painted[0].Bounds} vs {applied[0].Bounds}, card={painted[2].Bounds} vs {applied[2].Bounds}.");
                    }
                    Console.WriteLine("PASS live rail expansion and collapse: zero native backdrop resizes.");
                } finally {
                    view.RegionsChanged -= FollowRail;
                    backdrop.SetRegions(view.GetDesktopBackdropRegions());
                }
            }
            foreach (int delta in new[] { -100, 0 })
            {
                resizeFlags.Clear();
                window.Width = width + delta; window.Height = height + delta;
                Flush(window);
                Native.Check(GetClientRect(main, out ClientRect primary), "Could not read the resized client area.");
                int inset = (int)Math.Floor(view.GetDesktopBackdropRegions()[0].Bounds.Left * dpi.DpiScaleX);
                // The companion is cropped to the surfaces, which keep a 10px inset above the window's bottom edge.
                double bottomInset = (view.ActualHeight - view.GetDesktopBackdropRegions().Max(region => region.Bounds.Bottom)) * dpi.DpiScaleY;
                Native.Check(GetClientRect(material, out ClientRect companion) &&
                    Math.Abs(primary.Right - (inset + companion.Right)) <= 1 && Math.Abs(primary.Bottom - bottomInset - companion.Bottom) <= 1,
                    "The cropped frosted companion did not follow the resized launcher.");
                CheckLeftEdge();
                Native.Check(resizeFlags.Count != 0 && resizeFlags.All(flags => (flags & 0x0008) == 0),
                    "A native backdrop resize suppressed repainting the exposed area.");
                // The fixed component viewport still represents the old layout here.
                var arranged = view.GetDesktopBackdropRegions();
                var actual = (GlassWindowRegion[])Native.Get(host, "_regions")!;
                double widthDelta = primary.Right / dpi.DpiScaleX - view.ActualWidth;
                double heightDelta = primary.Bottom / dpi.DpiScaleY - view.ActualHeight;
                Native.Check(actual.Length == 3 && Math.Abs(actual[2].Bounds.Bottom - (arranged[2].Bounds.Bottom + heightDelta)) < 1 &&
                    Math.Abs(actual[0].Bounds.Bottom - (arranged[0].Bounds.Bottom + heightDelta)) < 1 &&
                    Math.Abs(actual[1].Bounds.Right - (arranged[1].Bounds.Right + widthDelta)) < 1,
                    "The wallpaper-mode rail or caption frost kept its old composition clip while the window resized.");
                view.Width = viewWidth + delta; view.Height = viewHeight + delta;
                Flush(window);
                backdrop.SetRegions(view.GetDesktopBackdropRegions());
            }
        }
        finally
        {
            RemoveWindowSubclass(material, observe, 1);
            view.SetRailExpanded(false, true); view.SetLeftExpansionAllowance(allowance);
            window.Width = width; window.Height = height; view.Width = viewWidth; view.Height = viewHeight;
            Flush(window);
            GC.KeepAlive(observe);
        }
    }

    private static void PopupMaterialAtWindowEdge(Window window)
    {
        var canvas = (Canvas)window.Content;
        var wallpaper = new DrawingImage(new GeometryDrawing(Brushes.Teal, null, new RectangleGeometry(new Rect(0, 0, 800, 200))));
        wallpaper.Freeze();
        var image = new Image { Source = wallpaper, Stretch = Stretch.UniformToFill };
        var viewport = new Grid { Width = 260, Height = 180, ClipToBounds = true, Children = { image } };
        Canvas.SetLeft(viewport, 60); Canvas.SetTop(viewport, 40);
        canvas.Children.Add(viewport);
        try {
            Flush(window);
            var card = new GlassSurface { Width = 120, Height = 72, CornerRadius = new CornerRadius(10), BlurRadius = 24 };
            var popup = new Grid { Children = { card } };
            var context = new Border { Child = popup };
            GlassMaterial.SetWallpaperSource(context, wallpaper);
            GlassMaterial.SetWallpaperHost(context, image);
            GlassPopupBackdrop.SetEnable(popup, true);
            GlassPopupBackdrop.SetCornerRadius(popup, 10);
            DpiScale dpi = VisualTreeHelper.GetDpi(window);
            Point inside = viewport.PointToScreen(new Point(22, 20));
            using var source = new HwndSource(new HwndSourceParameters("Owned popup material fixture") {
                WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080, UsesPerPixelOpacity = true,
                PositionX = (int)inside.X, PositionY = (int)inside.Y,
                Width = (int)Math.Ceiling(120 * dpi.DpiScaleX), Height = (int)Math.Ceiling(72 * dpi.DpiScaleY)
            });
            source.RootVisual = context;
            CheckInside();

            // The source Image is wider than its clip. Crossing that clip must discard its extended texture.
            Point crosses = viewport.PointToScreen(new Point(218, 30));
            Move(crosses);
            VisualAssetChecks.Pump(() => GlassMaterial.GetWallpaperSource(card) is null && GlassMaterial.GetWallpaperHost(card) is null,
                "popup crossing the wallpaper viewport switches its material");
            Native.Check(!GlassMaterial.GetIsEnabled(card) || GlassMaterial.GetDesktopBackdropEnabled(card),
                "A popup reaching beyond the launcher still advertised its wallpaper backdrop.");
            if (card.IsTransparencyActive) {
                var leaseProperty = (DependencyProperty)Native.Field(typeof(GlassPopupBackdrop), "LeaseProperty").GetValue(null)!;
                object lease = popup.GetValue(leaseProperty);
                CheckBackdropRecovery(source.Handle, () => Native.Get(lease, "_host"), 0x007E, 32);
                object material = Native.Get(lease, "_host")!;
                nint handle = (nint)Native.Property(material.GetType(), "Handle").GetValue(material)!;
                Native.Check(GetWindowRect(handle, out ClientRect frame) && Math.Abs(frame.Left - crosses.X) <= 1 && Math.Abs(frame.Top - crosses.Y) <= 1,
                    "The native popup material did not follow its actual screen location.");
            }

            Move(inside);
            CheckInside();

            void Move(Point point) {
                Native.Check(SetWindowPos(source.Handle, 0, (int)point.X, (int)point.Y, 0, 0, 0x0015),
                    "Could not move the owned popup fixture.");
                VisualAssetChecks.Drain();
            }
            void CheckInside() {
                VisualAssetChecks.Pump(() => GlassMaterial.GetWallpaperHost(card) is Border proxy && !ReferenceEquals(proxy, image),
                    "popup over the launcher aligns its wallpaper sample");
                var host = GlassMaterial.GetWallpaperHost(card)!;
                Point actual = host.PointToScreen(new Point()), expected = image.PointToScreen(new Point());
                Native.Check(ReferenceEquals(card.WallpaperSource, wallpaper) && !GlassMaterial.GetDesktopBackdropEnabled(card) &&
                    Math.Abs(actual.X - expected.X) <= 1 && Math.Abs(actual.Y - expected.Y) <= 1 &&
                    GlassMaterial.GetWallpaperStretch(host) == Stretch.Fill,
                    "The popup wallpaper was cropped or offset independently of its owning window.");
            }
        } finally {
            canvas.Children.Remove(viewport);
            Flush(window);
        }
    }

    private static void AudioVisualization()
    {
        var tap = new PCLLF.Presentation.Shell.MusicSampleTap();
        float[] input = Enumerable.Repeat(.5f, 32).ToArray(), read = new float[16];
        void Write() => Native.Call(tap.GetType(), "Write", tap, 0, input, 0, input.Length, 1); // generation 0: a fresh tap
        Write();
        Native.Check(!tap.Snapshot(read, 0), "The disabled spectrum tap took audio samples.");
        tap.CaptureEnabled = true;
        Write();
        Native.Check(tap.Snapshot(read, 0) && read.All(value => value == .5f), "The enabled spectrum tap lost the audio samples.");
        tap.CaptureEnabled = false;
        tap.CaptureEnabled = true;
        Native.Check(!tap.Snapshot(read, 0), "Turning visualization back on reused stale samples.");

        const int width = 200, height = 140;
        Type type = Native.Type("PCL.GlassAudioVisualizer");
        var spectrum = (FrameworkElement)Activator.CreateInstance(type)!;
        spectrum.Measure(new Size(width, height)); spectrum.Arrange(new Rect(0, 0, width, height));
        Native.Set(spectrum, "_levels", Enumerable.Repeat(.7d, 10).ToArray());
        Native.Set(spectrum, "_presence", 1d);
        object? line = Native.Enum("PCL.GlassAudioVisualizer+SpectrumStyle", "Line");
        int bars = DrawnColumns();
        Native.Call(type, "Update", spectrum, true, false, line);
        int curve = DrawnColumns();
        Native.Call(type, "Update", spectrum, false, false, line);
        Native.Check(bars is > 60 and < 140 && curve > 190 && spectrum.Visibility == Visibility.Collapsed,
            $"The audio visualization did not render distinct bars and line styles ({bars}, {curve}) or collapse on disable.");

        int DrawnColumns()
        {
            spectrum.InvalidateVisual();
            spectrum.Arrange(new Rect(0, 0, width, height));
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(spectrum);
            var pixels = new byte[width * height * 4];
            target.CopyPixels(pixels, width * 4, 0);
            return Enumerable.Range(0, width).Count(x => Enumerable.Range(0, height).Any(y => pixels[(y * width + x) * 4 + 3] > 8));
        }
    }

    private static void MusicPlaylistFrost(Window window, GlassLauncherView view, ImageSource icon)
    {
        Type playerType = Native.Type("PCL.GlassMusicPlayer");
        object player = Activator.CreateInstance(playerType, Native.Flags, null, [view], null)!;
        var card = (FrameworkElement)Native.Property(playerType, "Card").GetValue(player)!;
        var bar = (FrameworkElement)Native.Property(playerType, "Bar").GetValue(player)!;
        var disc = Descendants(bar).OfType<Grid>().Single(element => AutomationProperties.GetName(element) == "选择曲目");
        var note = disc.Children.OfType<System.Windows.Shapes.Path>().Single(element => element.Stretch == Stretch.Uniform);
        Native.Check(note.RenderTransform is not RotateTransform, "The player's note still tilts when playback stops mid-rotation.");
        var dock = view.MusicDock;
        var dockBrush = (VisualBrush)Native.Get(Native.Get(dock, "_frost")!, "_body")!;
        var listBrush = (VisualBrush)Native.Get(Native.Get(card, "_frost")!, "_body")!;
        var ring = (System.Windows.Shapes.Path)Native.Get(player, "_ring")!;
        object runtime = Native.Field(typeof(PCL.ModMusic), "Native").GetValue(null)!;
        var progress = Native.Property(runtime.GetType(), "Progress");
        object? originalProgress = progress.GetValue(runtime);
        var tracks = PCL.ModMusic.MusicAllList;
        double left = window.Left, top = window.Top;
        try {
            view.SetState(State(icon));
            view.SetWallpaper(Image());
            view.SetDesktopBackdropActive(true);
            view.SetMusicDock(bar);
            PCL.ModMusic.MusicAllList = ["owned-track.mp3"];
            progress.SetValue(runtime, .25);
            Native.Set(player, "_ready", true);
            Native.Call(playerType, "Refresh", player, true);
            Flush(window);
            Native.Call(playerType, "SetCard", player, true, false);
            var motion = (PCLLF.Wpf.Motion.SpringMotion)Native.Get(player, "_cardMotion")!;
            VisualAssetChecks.Pump(() => !motion.IsRunning && card.IsVisible && card.Opacity > .99 && card.ActualHeight > 0,
                "in-window playlist opens and settles");
            var dockChrome = (GlassSurface)Native.Property(dock.GetType(), "Chrome").GetValue(dock)!;
            var listChrome = (GlassSurface)Native.Property(card.GetType(), "Chrome").GetValue(card)!;
            Native.Check(ReferenceEquals(PresentationSource.FromVisual(card), PresentationSource.FromVisual(view)) &&
                Math.Abs(card.ActualWidth - dock.ActualWidth) < 1 && view.GetSurfaceRegions().Count == 6 &&
                listChrome.TintOpacity == dockChrome.TintOpacity && listChrome.CornerRadius == dockChrome.CornerRadius,
                "The playlist is not an aligned surface with the same chrome inside the main window.");
            if (dockChrome.IsTransparencyActive) CheckPlaylistScene(window, view, card);
            CheckToastPlacement(window, view, dock, card);

            Point beforeList = card.PointToScreen(new Point()), beforeDock = dock.PointToScreen(new Point());
            window.Left += 40; window.Top += 26; Flush(window);
            Vector listMove = card.PointToScreen(new Point()) - beforeList, dockMove = dock.PointToScreen(new Point()) - beforeDock;
            Native.Check(card.IsVisible && listMove.Length > 5 && (listMove - dockMove).Length <= 1,
                "Moving the main HWND detached the playlist from its dock.");
            card.Opacity = .42;
            Native.Call(typeof(GlassLauncherView), "RefreshMusicDockRegions", view);
            Native.Check(Math.Abs(view.GetDesktopBackdropRegions()[^1].Opacity - .42) < .001,
                "The playlist fade did not reach the native backdrop region.");
            var bodyPresentation = Part<FrameworkElement>(view, "BodyPresentation");
            if (listChrome.IsTransparencyActive)
                Native.Check(bodyPresentation.Clip is null && bodyPresentation.OpacityMask is DrawingBrush,
                    "The sharp page did not fade behind the playlist during its transition.");

            Geometry ringBefore = ring.Data;
            Native.Call(playerType, "Refresh", player, true);
            Native.Check(ringBefore is not null && ReferenceEquals(ringBefore, ring.Data), "A stationary ring rebuilt its geometry.");
            progress.SetValue(runtime, .75);
            Native.Call(playerType, "Refresh", player, false);
            Native.Check(ReferenceEquals(ringBefore, ring.Data), "Music details ran during a page transition.");
            Native.Property(playerType, "OnHome").SetValue(player, false);
            Native.Call(playerType, "Refresh", player, true);
            VisualAssetChecks.Pump(() => !dock.IsVisible && !card.IsVisible, "leaving home hides the player and playlist");
            Native.Check(bodyPresentation.Clip is null && bodyPresentation.OpacityMask is null, "Closing the playlist left a cutout in the page.");
            Native.Check(ReferenceEquals(ringBefore, ring.Data) && dockBrush.Visual is null && listBrush.Visual is null,
                "The hidden player still repainted the ring or retained a live backdrop sample.");
        } finally {
            window.Left = left; window.Top = top;
            PCL.ModMusic.MusicAllList = tracks;
            progress.SetValue(runtime, originalProgress);
            Native.Call(playerType, "CloseCard", player, true);
            if (card.Parent is Panel panel) panel.Children.Remove(card);
            view.SetMusicDockVisible(false);
            view.SetMusicDock(null!);
            view.SetDesktopBackdropActive(false);
            view.SetWallpaper(Image());
            Flush(window);
        }
    }

    private static void CheckToastPlacement(Window window, GlassLauncherView view, FrameworkElement dock, FrameworkElement playlist)
    {
        Type hostType = Native.Type("PCL.GlassToastHost");
        var toast = (FrameworkElement)Activator.CreateInstance(hostType, Native.Flags, null, [], null)!;
        object info = Enum.Parse(Native.Type("PCL.GlassToastKind"), "Info");
        var overlay = new Grid { Width = view.ActualWidth, Height = view.ActualHeight };
        var viewport = (Canvas)window.Content;
        overlay.Children.Add(toast); viewport.Children.Add(overlay);
        try {
            Native.Call(hostType, "Show", toast, "正在加载主页……", info);
            Flush(window);
            Rect dockBounds = OverlayBounds(dock), listBounds = OverlayBounds(playlist);
            Rect taken = (Rect)Native.Call(typeof(GlassLauncherView), "MusicOverlayBounds", view, overlay)!;
            Native.Check(taken.Contains(dockBounds) && taken.Contains(listBounds), "The dock and song list must both reserve space for toasts.");

            Place(Rect.Empty);
            double restingBottom = Bounds(toast, overlay).Bottom;
            Place(dockBounds);
            Native.Check(Bounds(toast, overlay).Bottom <= dockBounds.Top - 10, "An open dock is covered by its toast.");
            Place(taken);
            Native.Check(Bounds(toast, overlay).Bottom <= listBounds.Top - 10, "The open playlist is covered by its toast.");
            Place(new Rect(taken.Left, 16, taken.Width, taken.Bottom - 16));
            Rect beside = Bounds(toast, overlay);
            Native.Check(beside.Left >= 0 && beside.Right <= taken.Left - 10 && beside.Bottom <= overlay.ActualHeight,
                "A tall player and playlist pushed the toast out of view rather than beside them.");
            Place(Rect.Empty);
            Native.Check(Math.Abs(restingBottom - Bounds(toast, overlay).Bottom) < .5, "Closing the player did not restore the usual toast anchor.");
        } finally {
            ((IDisposable)toast).Dispose(); viewport.Children.Remove(overlay);
        }

        void Place(Rect obstacles) {
            Native.Call(hostType, "AvoidOverlays", toast, overlay.RenderSize, obstacles);
            Flush(window);
        }

        Rect OverlayBounds(FrameworkElement element) => element.TransformToVisual(overlay).TransformBounds(new Rect(element.RenderSize));
    }

    private static void CheckPlaylistScene(Window window, GlassLauncherView view, FrameworkElement card)
    {
        var body = Part<Grid>(view, "BodyContentRoot");
        var markers = new Canvas { IsHitTestVisible = false };
        Panel.SetZIndex(markers, 100);
        Point origin = card.TranslatePoint(new Point(), body);
        int width = (int)card.ActualWidth - 16;
        var pattern = new DrawingGroup();
        for (int x = 0; x < width; x += 4) {
            Brush color = x % 8 == 0 ? Brushes.Black : x < width / 2 ? Brushes.Red : Brushes.Lime;
            pattern.Children.Add(new GeometryDrawing(color, null, new RectangleGeometry(new Rect(x, 0, 4, card.ActualHeight))));
        }
        var swatch = new Border { Width = width, Height = card.ActualHeight, Background = new DrawingBrush(pattern) };
        Canvas.SetLeft(swatch, origin.X); Canvas.SetTop(swatch, origin.Y); markers.Children.Add(swatch);
        var chrome = (GlassSurface)Native.Property(card.GetType(), "Chrome").GetValue(card)!;
        double contentOpacity = chrome.Child.Opacity;
        try {
            chrome.Child.Opacity = 0;
            body.Children.Add(markers);
            card.Opacity = 0;
            Native.Call(typeof(GlassLauncherView), "RefreshMusicDockRegions", view);
            Flush(window);
            var sharp = Sample();
            card.Opacity = 1;
            Native.Call(typeof(GlassLauncherView), "RefreshMusicDockRegions", view);
            Flush(window);
            var frosted = Sample();
            Native.Check(sharp.Contrast > 140 && frosted.Contrast < sharp.Contrast / 3 &&
                frosted.Red > 15 && frosted.Green > 15,
                $"Playlist must blur the actual page: stripe contrast {sharp.Contrast}->{frosted.Contrast}, red/green signals {frosted.Red}/{frosted.Green}.");
            Console.WriteLine($"Playlist rendered over page content: stripe contrast {sharp.Contrast}->{frosted.Contrast}, red/green signals {frosted.Red}/{frosted.Green}.");
        } finally {
            card.Opacity = 1; chrome.Child.Opacity = contentOpacity; body.Children.Remove(markers); Flush(window);
        }

        (int Contrast, int Red, int Green) Sample() {
            int w = (int)Math.Ceiling(view.ActualWidth), h = (int)Math.Ceiling(view.ActualHeight);
            var raster = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            raster.Render(view);
            var row = new byte[width * 4];
            Point at = card.TranslatePoint(new Point(0, card.ActualHeight / 2), view);
            raster.CopyPixels(new Int32Rect((int)at.X, (int)at.Y, width, 1), row, row.Length, 0);
            var left = Enumerable.Range(width / 4 - 12, 24).Select(x => (int)row[x * 4 + 2]).ToArray();
            int red = (int)Enumerable.Range(width / 4 - 12, 24).Average(x => row[x * 4 + 2] - row[x * 4 + 1]);
            int green = (int)Enumerable.Range(3 * width / 4 - 12, 24).Average(x => row[x * 4 + 1] - row[x * 4 + 2]);
            if (card.Opacity == 1) {
                var frame = Part<Border>(view, "BodyFrame");
                int edge = (int)Math.Round(Bounds(frame, view).Right);
                var seam = new byte[14 * 4];
                raster.CopyPixels(new Int32Rect(edge - 7, (int)at.Y, 14, 1), seam, seam.Length, 0);
                var alpha = Enumerable.Range(0, 14).Select(i => (int)seam[i * 4 + 3]).ToArray();
                int maxStep = alpha.Zip(alpha.Skip(1), (a, b) => Math.Abs(a - b)).Max();
                Native.Check(maxStep <= 16 && alpha[0] - alpha[^1] >= 10,
                    "Sharp body edge through the playlist, alpha samples: " + string.Join(",", alpha));
                Console.WriteLine("Playlist across the window edge: " + string.Join(",", alpha));
            }
            return (left.Max() - left.Min(), red, green);
        }
    }

    private static void ExtendedWallpaperSample(Window window, GlassLauncherView view)
    {
        if (SystemParameters.HighContrast) return;
        var preferences = typeof(GlassSurface).Assembly.GetType("PCLLF.Wpf.Glass.GlassSystemPreferences", throwOnError: true)!;
        var transparency = Native.Property(preferences, "TransparencyEnabled");
        var prior = transparency.GetValue(null);
        var previousImage = Part<Image>(view, "WallpaperImage").Source;
        var viewport = (Canvas)window.Content;
        var host = new Border { Width = 80, Height = 64 };
        Canvas.SetLeft(host, 80);
        var wallpaper = new DrawingImage(new GeometryDrawing(Brushes.Teal, null, new RectangleGeometry(new Rect(0, 0, 80, 64))));
        wallpaper.Freeze();
        var surface = new GlassSurface { Width = 120, Height = 64, Background = Brushes.Transparent, BlurRadius = 16, HighlightOpacity = 0 };
        GlassMaterial.SetWallpaperSource(surface, wallpaper);
        GlassMaterial.SetWallpaperHost(surface, host);
        try {
            // Simulate Windows transparency being off in the test process only.
            transparency.SetValue(null, false);
            view.SetWallpaper(wallpaper);
            var sidebar = Part<GlassSurface>(view, "SecondarySurface");
            Native.Check(sidebar.IsTransparencyActive && sidebar.PaintsWallpaper && sidebar.BlurRadius > 0 &&
                !Part<GlassSurface>(view, "NavigationSurface").IsTransparencyActive,
                "The modern sidebar must sample the wallpaper independently of the detached desktop rail.");
            view.SetWallpaper(null!);
            Native.Check(!sidebar.IsTransparencyActive, "Clearing the wallpaper re-enabled disabled desktop effects.");
            viewport.Children.Add(host); viewport.Children.Add(surface);
            Flush(window);
            Native.Check(surface.IsTransparencyActive && !GlassMaterial.AllowsTransparency(host),
                "Turning off desktop effects must preserve local wallpaper frost without enabling desktop glass.");
            byte[] Sample(int x) {
                var bitmap = new RenderTargetBitmap(120, 64, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                byte[] pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect(x, 32, 1, 1), pixel, 4, 0);
                return pixel;
            }
            byte[] inside = Sample(105), outside = Sample(16);
            Native.Check(Math.Abs(inside[2] - outside[2]) > 50, "The fixture did not cross the wallpaper boundary.");
            surface.ExtendWallpaper = true;
            Flush(window);
            Native.Check(Sample(16).Zip(inside).All(channel => Math.Abs(channel.First - channel.Second) < 5),
                "A wallpaper-sampling popup changed to a solid color past the launcher panel boundary.");
            GlassMaterial.SetIsEnabled(surface, false);
            Native.Check(!surface.IsTransparencyActive, "Explicit material opt-out must still win over wallpaper frost.");
        } finally {
            transparency.SetValue(null, prior);
            view.SetWallpaper(previousImage!);
            viewport.Children.Remove(surface); viewport.Children.Remove(host);
            Flush(window);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition { public nint Handle, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out ClientRect bounds);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out ClientRect bounds);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);

    private static void ConstrainedHost(Window window, GlassLauncherView view)
    {
        // Exercise the same Window.GetWindowMinMax measure/arrange clamp locally on large displays.
        // The actual FormMain/monitor sizing contract remains in glass-window integration checks.
        window.MaxWidth = 960;
        window.MaxHeight = 600;
        Flush(window);
        Native.Check(window.ActualWidth <= 961 && window.ActualHeight <= 601 && view.IsLoaded &&
            Math.Abs(view.ActualWidth - 1120) < 1 && Math.Abs(view.ActualHeight - 720) < 1,
            "A constrained native host changed the exact loaded component viewport.");
        window.MaxWidth = double.PositiveInfinity;
        window.MaxHeight = double.PositiveInfinity;
        Flush(window);
    }

    private static void InternalWallpaperAndContext(Window window, GlassLauncherView view, int width)
    {
        view.SetWallpaper(null!);
        Flush(window);
        var opaque = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        opaque.Render(view);
        byte[] pixel = new byte[4];
        opaque.CopyPixels(new Int32Rect((int)view.ActualWidth / 2, (int)view.ActualHeight / 2, 1, 1), pixel, 4, 0);
        Native.Check(pixel[3] == 255, "The wallpaper-free application exposed the Windows desktop at " + width);
        CheckSurfacePixels(view, opaque, "solid background");
        ImageSource wallpaper = Image();
        view.SetWallpaper(wallpaper);
        Flush(window);
        var image = Part<Image>(view, "WallpaperImage");
        var clip = view.SurfaceClip as GeometryGroup;
        var regions = view.GetSurfaceRegions();
        Native.Check(ReferenceEquals(image.Source, wallpaper) && image.IsVisible && !image.IsHitTestVisible &&
            clip != null && clip.Children.Count == 4 && clip.Children.Cast<RectangleGeometry>().Select((shape, index) =>
                Same(shape.Rect, regions[index].Bounds) && shape.RadiusX == regions[index].CornerRadius && shape.RadiusY == regions[index].CornerRadius).All(value => value) &&
            image.Clip is null && Part<Border>(view, "MainSurface").Clip is null &&
            ReferenceEquals(Part<Border>(view, "MainSurface").OpacityMask, view.SurfaceOpacityMask),
            "The custom wallpaper clip must match all four rounded surfaces and preserve their transparent gaps.");
        var wallpaperPixels = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        wallpaperPixels.Render(view);
        CheckSurfacePixels(view, wallpaperPixels, "launcher wallpaper");
        view.SetState(State(wallpaper, home: false));
        view.SetSidebar(new[] { new GlassSidebarItem { Label = "上下文选项", IsSelected = true } });
        Flush(window);
        Rect row = Bounds(Part<FrameworkElement>(view, "SideRail"), view);
        Rect header = Bounds(Part<FrameworkElement>(view, "Header"), view);
        Rect frame = Bounds(Part<FrameworkElement>(view, "MainSurface"), view);
        Rect pane = Bounds(Part<FrameworkElement>(view, "SecondarySurface"), view);
        Native.Check(Contains(pane, row) && row.Height > row.Width && row.Left < header.Left,
            "Context navigation is not the shared vertical secondary pane at " + width);
        Native.Check(view.GetSurfaceRegions().Count == 4, "Context navigation changed the four workspace window shapes.");
        view.SetSidebar(Array.Empty<GlassSidebarItem>());
        view.SetState(State(wallpaper));
        Flush(window);
    }

    internal static void CheckSurfacePixels(GlassLauncherView view, RenderTargetBitmap bitmap, string mode)
    {
        Rect rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"), view);
        Rect body = Bounds(Part<FrameworkElement>(view, "BodyFrame"), view);
        Rect controls = Bounds(Part<FrameworkElement>(view, "WindowControlsSurface"), view);
        byte Alpha(Point point) {
            byte[] value = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), value, 4, 0);
            return value[3];
        }
        Point gap = new((rail.Right + body.Left) / 2, view.ActualHeight / 2);
        Point topStep = new((body.Left + controls.Left) / 2, body.Top / 2);
        Point rightStep = new((body.Right + controls.Right) / 2, (controls.Bottom + body.Bottom) / 2);
        foreach (Point outside in new[] { gap, topStep, rightStep })
            Native.Check(Alpha(outside) == 0 && !view.SurfaceClip.FillContains(outside),
                "The transparent gap or staggered inset is still painted or hit-shaped in " + mode + ": " + outside);
        for (int y = 0; y < 12; y++)
        for (int x = 0; x < 12; x++)
            Native.Check(Alpha(new Point(rail.Left + x, rail.Top + y)) == Alpha(new Point(body.Left + x, body.Top + y)),
                "Equal outer radii have different antialias coverage in " + mode);
        var surfaceChecks = new[] {
            (Bounds: rail, Corners: new[] { (true, true), (false, true), (true, false), (false, false) }),
            (Bounds: body, Corners: new[] { (true, true), (true, false), (false, false) }),
            (Bounds: controls, Corners: new[] { (true, true), (false, true), (false, false) })
        };
        foreach (var (surface, corners) in surfaceChecks) {
            Native.Check(Alpha(new Point(surface.Left + surface.Width / 2, surface.Top + surface.Height / 2)) == 255,
                "A workspace surface lost its opaque launcher-owned base in " + mode);
            foreach (var (left, top) in corners) {
                Point extreme = new(left ? surface.Left : surface.Right - 1, top ? surface.Top : surface.Bottom - 1);
                Native.Check(Alpha(extreme) == 0, "A rounded surface retained a painted square corner in " + mode + ": " + extreme);
                int partial = 0;
                for (int y = 0; y < 12; y++)
                for (int x = 0; x < 12; x++) {
                    Point point = new(left ? surface.Left + x : surface.Right - 1 - x, top ? surface.Top + y : surface.Bottom - 1 - y);
                    if (Alpha(point) is > 0 and < 255) partial++;
                }
                Native.Check(partial >= 4, "A workspace corner lost its antialiased alpha coverage in " + mode);
            }
        }
        Native.Check(Alpha(new Point(body.Right - 1, body.Top)) == 255 && Alpha(new Point(controls.Left, controls.Bottom - 1)) == 255,
            "The staggered controls capsule and main panel overlap lost opaque coverage in " + mode);
    }



    private static void CheckboxSnapshots(GlassLauncherView view, ImageSource image)
    {
        var dependency = new List<bool>(); var autoFill = new List<bool>();
        view.DependencyCheckChanged += dependency.Add;
        view.AutoFillChanged += autoFill.Add;
        try
        {
            view.SetState(State(image, dependency: false, autoFill: true));
            view.SetState(State(image, dependency: true, autoFill: false));
            Native.Check(dependency.Count == 0 && autoFill.Count == 0, "Applying a state snapshot emitted user setting callbacks.");
            Native.Check(ReferenceEquals(Part<Image>(view, "InstanceImage").Source, image) &&
                ReferenceEquals(Part<Image>(view, "AccountAvatarImage").Source, image) &&
                ReferenceEquals(Part<Image>(view, "RecentWorldImage").Source, image), "The view replaced supplied actual images.");
            Click(Part<Button>(view, "ExpandButton"));
            VisualAssetChecks.Drain();
            var autoFillCheckbox = Part<CheckBox>(view, "AutoFillCheckBox");
            Toggle(Part<CheckBox>(view, "DependencyCheckBox"));
            Native.Check(!autoFillCheckbox.IsVisible, "Disabling launch dependency checks left the auto-fill control visible.");
            view.SetState(State(image, dependency: true, autoFill: false));
            VisualAssetChecks.Drain();
            Toggle(autoFillCheckbox);
            Native.Check(dependency.SequenceEqual(new[] { false }) && autoFill.SequenceEqual(new[] { true }),
                "Actual checkbox automation did not forward the toggled values exactly once.");
            view.SetState(State(image, dependency: true, autoFill: false));
            Native.Check(dependency.Count == 1 && autoFill.Count == 1, "A later snapshot fed setting callbacks back into the owner.");
            Click(Part<Button>(view, "ExpandButton"));
        }
        finally
        {
            view.DependencyCheckChanged -= dependency.Add;
            view.AutoFillChanged -= autoFill.Add;
        }
    }

    private static void Events(GlassLauncherView view, ImageSource image)
    {
        var calls = new Dictionary<string, int>();
        void Add(string key) => calls[key] = calls.GetValueOrDefault(key) + 1;
        view.StartRequested += (_, _) => Add("start");
        view.CancelRequested += (_, _) => Add("cancel");
        view.SelectInstanceRequested += (_, _) => Add("select");
        view.InstanceSettingsRequested += (_, _) => Add("settings");
        view.MinimizeRequested += (_, _) => Add("minimize");
        view.CloseRequested += (_, _) => Add("close");
        view.RecentWorldRequested += (_, _) => Add("world");
        view.BackRequested += (_, _) => Add("back");
        var navigation = new List<int>(); view.NavigationRequested += navigation.Add;
        view.SetState(State(image));
        Click(Part<Button>(view, "LaunchButton"));
        Click(Button(view, "选择实例"));
        Click(Part<Button>(view, "InstanceSettingsButton"));
        Click(Button(view, "最小化窗口"));
        Click(Button(view, "关闭窗口"));
        foreach (string name in new[] { "NavDownload", "NavFavorites", "NavSettings", "NavOther", "NavLaunch" }) Click(Part<Button>(view, name));
        Native.Check(navigation.SequenceEqual(new[] { 1, 10, 3, 4, 0 }), "Top navigation emitted altered legacy page identities.");
        Click(Part<Button>(view, "ExpandButton"));
        Click(Part<Button>(view, "RecentWorldButton"));
        Click(Part<Button>(view, "ExpandButton"));
        view.SetState(State(image, launching: true));
        var launchButton = Part<Button>(view, "LaunchButton");
        var fill = (LinearGradientBrush)launchButton.Background;
        Native.Call(typeof(GlassLauncherView), "UpdateLaunchProgress", view, .73, "正在检查资源文件");
        Native.Check(ReferenceEquals(fill, launchButton.Background) && fill.GradientStops[1].Offset == .73 &&
            fill.GradientStops[2].Offset == .73 && Part<TextBlock>(view, "LaunchStatusText").Text == "正在检查资源文件",
            "Updating launch progress rebuilt the button fill or lost the current step.");
        Click(launchButton);
        view.SetState(State(image, back: true)); Click(Button(view, "返回上一页"));
        Native.Call(typeof(GlassLauncherView), "UpdateLaunchProgress", view, .9, "迟到的进度");
        Native.Check(!ReferenceEquals(fill, launchButton.Background) && Part<TextBlock>(view, "LaunchStatusText").Text != "迟到的进度",
            "A queued launch refresh overwrote the page after cancellation.");
        foreach (string name in new[] { "start", "cancel", "select", "settings", "minimize", "close", "world", "back" })
            Native.Check(calls.GetValueOrDefault(name) == 1, "Actual shell action was lost or duplicated: " + name);
        view.SetState(State(image));
        view.NavigationRequested -= navigation.Add;
    }

    private static void Expansion(GlassLauncherView view, ImageSource image)
    {
        view.SetState(State(image, reduceMotion: false));
        Button plus = Part<Button>(view, "ExpandButton");
        FrameworkElement cards = Part<FrameworkElement>(view, "AuxiliaryCards");
        Click(plus);
        VisualAssetChecks.Observe(30);
        for (int index = 0; index < 4; index++)
        {
            Native.Check(plus.IsEnabled && plus.IsHitTestVisible, "Expansion locked input while a spring was running.");
            Click(plus);
            VisualAssetChecks.Observe(15);
        }
        VisualAssetChecks.Pump(() => cards.IsHitTestVisible && cards.Opacity > 0.999,
            "Rapid reversal did not finish in the user's final expanded state.");
        Native.Check(AutomationProperties.GetName(plus) == "收起启动选项", "Expansion accessibility state differs from its final action.");
        view.SetState(State(image, options: false));
        Native.Check(cards.Visibility == Visibility.Hidden && !plus.IsEnabled && plus.Visibility == Visibility.Hidden,
            "Busy state left launch option cards or their trigger available.");
        view.SetState(State(image));
        Native.Check(cards.IsHitTestVisible && cards.Opacity == 1 && plus.Visibility == Visibility.Visible,
            "Restoring availability discarded the user's expanded choice.");
        double originalWidth = view.Width;
        foreach (var (destination, reduceMotion) in new[] { (PCL.FormMain.PageType.Favorites, false), (PCL.FormMain.PageType.InstanceSetup, true) })
        {
            var state = State(image, home: false, navigation: (int)destination, reduceMotion: reduceMotion);
            int invoked = 0;
            const string row = "目标侧栏操作";
            view.SetState(state);
            view.SetSidebar(new[] { new GlassSidebarItem { Label = row, Invoked = () => invoked++ } });
            VisualAssetChecks.Pump(() => Part<FrameworkElement>(view, "PrimaryCard").Visibility == Visibility.Hidden &&
                Part<FrameworkElement>(view, "SideRail").IsHitTestVisible, "Destination sidebar did not replace the home sidebar.");
            foreach (double width in new[] { originalWidth + 24, originalWidth })
            {
                view.Width = width;
                view.SetState(state);
                view.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(cards.Visibility == Visibility.Hidden && cards.Opacity == 0 && !cards.IsHitTestVisible,
                    "Expanded home launch checks covered the destination sidebar after navigation and resize.");
            }
            Click(Button(view, row));
            Native.Check(invoked == 1, "Destination sidebar could not be used after leaving expanded home launch checks.");
            view.SetState(State(image, reduceMotion: reduceMotion));
            view.SetSidebar(Array.Empty<GlassSidebarItem>());
            VisualAssetChecks.Pump(() => cards.IsHitTestVisible && cards.Opacity > .999,
                "Returning to the home sidebar discarded the expanded choice.");
        }
        Click(plus);
        Native.Check(cards.Visibility == Visibility.Hidden && cards.Opacity == 0,
            "Reduced motion did not close auxiliary cards immediately.");
    }

    private static void Portals(Window window, GlassLauncherView view, ImageSource image)
    {
        view.SetState(State(image, home: false));
        var accountContent = new TextBox { Text = "Fixture account", MinWidth = 160, Height = 36 };
        int accountRequests = 0, refreshes = 0, opened = 0, menus = 0;
        view.AccountRequested += (_, _) => accountRequests++;
        view.SetAccountContent(accountContent);
        // The contextual sidebar carries everything the removed "all page options" portal used to: captions, command rows,
        // row accessories and context menus.
        view.SetSidebar(new[] {
            new GlassSidebarItem { Label = "社区资源", IsHeader = true },
            new GlassSidebarItem { Label = "模组", IsSelected = true, Invoked = () => opened++, ContextRequested = _ => menus++,
                Actions = new[] { new GlassSidebarAction { ToolTip = "刷新", IconData = "M0,0 H10 V10 H0 Z", Invoked = () => refreshes++ } } },
            new GlassSidebarItem { Label = "添加已有文件夹", IsCommand = true, Invoked = () => opened++ },
        });
        Flush(window);
        Native.Check(view.FindName("NavigationMenuButton") is null && view.FindName("NavigationPopover") is null,
            "The redundant all-page-options portal returned beside the sidebar.");
        var sidebar = Part<StackPanel>(view, "SidebarPanel");
        Native.Check(sidebar.Children.Count == 3 && sidebar.Children[0] is TextBlock { Text: "社区资源" } caption && caption.FontSize < 13,
            "Sidebar category captions are missing or not rendered as small headers.");
        Click(Button(view, "模组"));
        Click(Button(view, "模组：刷新"));
        Click(Button(view, "添加已有文件夹"));
        Native.Check(opened == 2 && refreshes == 1, "Sidebar rows or their accessories did not reach the original actions.");
        Button account = Part<Button>(view, "AccountButton");
        FrameworkElement accountPopover = Part<FrameworkElement>(view, "AccountPopover");
        Click(account);
        Native.Check(accountRequests == 1 && accountPopover.IsVisible, "Account action did not open the actual portal.");
        Native.Check(ReferenceEquals(Part<ContentControl>(view, "AccountContent").Content, accountContent), "Account content was copied or replaced.");
        Escape(accountContent);
        Native.Check(accountPopover.Visibility == Visibility.Collapsed && ReferenceEquals(FocusManager.GetFocusedElement(window), account),
            "Escape did not dismiss the account portal and restore logical focus to its trigger.");
        AccountWorkspaceDrag(window, view);
        view.SetAccountContent(null!); view.SetSidebar(Array.Empty<GlassSidebarItem>());
        view.SetState(State(image));
        Flush(window);
        WorkbenchFrame(view);
    }

    private static void AccountWorkspaceDrag(Window window, GlassLauncherView view)
    {
        var sideTitle = new TextBlock { Text = "游戏账号" };
        var sceneTitle = new TextBlock { Text = "切换账号" };
        var action = new Button { Content = "使用账号" };
        var input = new TextBox { Text = "离线账号" };
        var deckCard = new Border { Background = Brushes.Transparent, Child = new TextBlock { Text = "已保存账号" } };
        view.SetAccountWorkspace(sideTitle, new StackPanel { Children = { sceneTitle, deckCard, action, input } });
        view.SetAccountWorkspaceOpen(true, immediate: true);
        Flush(window);
        int drags = 0;
        EventHandler dragged = (_, _) => drags++;
        view.DragRequested += dragged;
        try
        {
            static void Press(UIElement element) => element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
            Press(sideTitle); Press(sceneTitle);
            Native.Check(drags == 2, "Account workspace headings do not relay window drag requests.");
            var protection = (DependencyProperty)Native.Field(typeof(GlassLauncherView), "PreventWindowDragProperty").GetValue(null)!;
            deckCard.SetValue(protection, true);
            Press(deckCard); Press(action); Press(input);
            Native.Check(drags == 2, "Window dragging intercepted account cards or their interactive controls.");
        }
        finally
        {
            view.DragRequested -= dragged;
            view.SetAccountWorkspace(null!, null!);
            Flush(window);
        }
    }

    private static void ContentHost(GlassLauncherView view, ImageSource image)
    {
        var page = new Grid();
        var originalRightContainer = new ContentControl { Content = page };
        view.SetPageContent(originalRightContainer);
        view.SetState(State(image));
        Flush(Window.GetWindow(view));
        // Home shows the original right page's homepage content (cards) and lets it take input.
        Native.Check(originalRightContainer.IsLoaded && page.IsLoaded && view.PageContentHost.Visibility == Visibility.Visible &&
            view.PageContentHost.IsHitTestVisible,
            "Home did not materialize and show the original right page's homepage content.");
        view.SetState(State(image, home: false));
        Native.Check(ReferenceEquals(view.PageContentHost.Content, originalRightContainer) && view.PageContentHost.IsVisible &&
            !Part<FrameworkElement>(view, "HomePanel").IsVisible, "The main content slot did not host the supplied actual page.");
        view.SetState(State(image));
        Native.Check(view.PageContentHost.IsVisible && Part<FrameworkElement>(view, "HomePanel").IsVisible,
            "Returning home did not restore the current-instance shell next to its homepage content.");
        Native.Check(page.IsLoaded && originalRightContainer.IsLoaded, "Returning home unloaded the backend's actual original right page.");
        view.SetPageContent(null!);
    }

    private static T Part<T>(GlassLauncherView view, string name) where T : class =>
        view.FindName(name) as T ?? throw new InvalidOperationException("Actual glass shell control missing: " + name);

    private static double Radius(GlassLauncherView view, string key) => ((CornerRadius)view.Resources[key]).TopLeft;

    private static Button Button(GlassLauncherView view, string name) => Descendants(view).OfType<Button>()
        .Single(button => AutomationProperties.GetName(button) == name);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (DependencyObject child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    private static void Click(Button button)
    {
        Native.Check(button.IsEnabled && button.IsVisible && button.IsHitTestVisible,
            "Cannot activate an unavailable real shell action: " + AutomationProperties.GetName(button));
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
        var invoke = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider ?? throw new InvalidOperationException("Actual button has no Invoke automation pattern.");
        invoke.Invoke();
        VisualAssetChecks.Drain();
    }

    private static void Toggle(CheckBox checkbox)
    {
        Native.Check(checkbox.IsEnabled && checkbox.IsVisible, "Cannot toggle an unavailable real checkbox.");
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(checkbox) ?? new CheckBoxAutomationPeer(checkbox);
        var toggle = peer.GetPattern(PatternInterface.Toggle) as IToggleProvider ?? throw new InvalidOperationException("Actual checkbox has no Toggle automation pattern.");
        toggle.Toggle();
        VisualAssetChecks.Drain();
    }

    private static void Escape(UIElement source)
    {
        PresentationSource presentation = PresentationSource.FromVisual(source) ?? throw new InvalidOperationException("Escape requires an actual hosted presentation source.");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, presentation, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(args);
        VisualAssetChecks.Drain();
        Native.Check(args.Handled, "The actual portal did not consume Escape.");
    }

    private static void Target(Button button, int width)
    {
        Native.Check(button.ActualWidth >= 35.9 && button.ActualHeight >= 35.9,
            "A visible hit target is smaller than 36px at " + width + ": " + AutomationProperties.GetName(button));
        Native.Check(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)), "A shell action lacks its accessibility name.");
    }

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static bool Same(Rect first, Rect second) => Math.Abs(first.X - second.X) < 0.1 && Math.Abs(first.Y - second.Y) < 0.1 &&
        Math.Abs(first.Width - second.Width) < 0.1 && Math.Abs(first.Height - second.Height) < 0.1;

    private static bool Contains(Rect outer, Rect inner) => !outer.IsEmpty && !inner.IsEmpty &&
        inner.Left >= outer.Left - 0.05 && inner.Top >= outer.Top - 0.05 &&
        inner.Right <= outer.Right + 0.05 && inner.Bottom <= outer.Bottom + 0.05;

    private static void NoOverlap(Rect first, Rect second, string reason)
    {
        Rect intersection = Rect.Intersect(first, second);
        Native.Check(intersection.IsEmpty || intersection.Width * intersection.Height < 0.1, reason);
    }

    private static void Flush(Window window)
    {
        window.UpdateLayout();
        VisualAssetChecks.Drain();
        window.UpdateLayout();
    }
}
