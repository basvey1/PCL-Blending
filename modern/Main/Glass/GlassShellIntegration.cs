// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using MeloongCore;
using MeloongCore.Wpf;
using PCLLF.Presentation.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>Hosts the launcher workspace and connects it to application services.</summary>
internal sealed partial class GlassShellIntegration : IDisposable {
    private readonly FormMain _owner;
    private readonly Grid _root = new();
    private readonly Grid _contentLayer = new();
    private readonly Border _modalScrim = new() { Background = Brushes.Black, Opacity = 0, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly Canvas _resizeLayer = new();
    private readonly FrameworkElement[] _resizeParts = new FrameworkElement[8];
    private readonly DispatcherTimer _refreshTimer;
    private (string Path, Task<BitmapSource> Decode, long RetryAfter)? _wallpaperImage;
    private readonly GlassSidebarPalette _sidebarPalette = new();
    private int _wallpaperChoice;
    private GlassSystemWallpaper? _systemWallpaper;
    private GlassSystemWallpaper.PollSchedule _systemWallpaperPoll;
    private (GlassSystemWallpaper.Snapshot Snapshot, GlassSystemWallpaper.WallpaperImage Image, Rect Viewport)? _systemWallpaperFrame;
    private bool _systemWallpaperReadPending;
    private GlassShellRuntime? _runtime;
    private ImageSource? _wallpaperSource;
    private long _nextWallpaperRefresh;
    private string _wallpaperOptions = "";
    private string _navigationSignature = "";
    private (FormMain.PageType Route, FormMain.PageSubType Selection, int Options)? _staticSidebar;
    private ModMinecraft.McInstance? _sidebarInstance;
    private bool _attached, _disposed, _refreshing;
    private GlassAccountWorkspace? _accountWorkspace;
    private readonly List<GlassFloatingAction> _extraButtons = new();
    private GlassFloatingAction? _taskButton, _backButton, _shutdownButton, _giveUpButton;
    private GlassWindowRegionClip? _windowRegion;
    private GlassToastHost? _toasts;
    private StackPanel? _extraActions;
    private GlassWindowBackdrop? _backdrop;
    private GlassModalEffects? _modalEffects;
    private FrameworkElement? _modalView;
    private Grid? _modalLayer;
    private GlassMessageDialog? _directMessage;
    private object? _lastActiveModal;
    private (Rect Body, Rect Controls, bool HasControls)? _lastModalClipKey;
    private bool _refreshingModal;
    private bool _windowResizing;
    private static readonly bool IsWindows10 = OperatingSystem.IsWindowsVersionAtLeast(10) &&
        !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    private bool _startupPreload;
    private GlassOnboardingFlow? _onboarding;
    internal bool OnboardingActive => _onboarding?.IsRunning == true;
    private double _lastOpacityMultiplier = double.NaN;
    private bool? _lastDarkTheme;
    private (int Radius, bool Video)? _appliedWallpaperBlur;
    private int _wallpaperOpacity = -1;
    internal const double LeftOverhangAllowance = GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom;
    private Rect _lastWorkArea = Rect.Empty;
    private Size _preferredMinimum;
    private DispatcherOperation? _workAreaCheck;
    private bool CanRenderWindow => _owner.IsVisible && _owner.WindowState != WindowState.Minimized;
    internal bool HasLeftExpansionOverhang => View.LeftExpansionAllowance > 0;
    internal GlassLauncherView View { get; } = new();
    internal bool OwnsPage(FormMain.PageStackData target, FormMain.PageSubType subPage) {
        var page = target.Page;
        return page is FormMain.PageType.Launch or FormMain.PageType.TaskManager or FormMain.PageType.Link or FormMain.PageType.ResourceDetail or FormMain.PageType.InstanceSelect ||
            IsBrowserRoute(page, subPage) || IsLocalResourceRoute(page, subPage) || IsJavaRoute(page, subPage, target.Additional) || IsWorkspaceRoute(page, subPage) ||
            page == FormMain.PageType.HelpDetail && target.Additional is object[] { Length: > 0 } args && args[0] is ModMain.HelpEntry ||
            page == FormMain.PageType.Other && subPage is FormMain.PageSubType.OtherHelp or FormMain.PageSubType.OtherAbout or FormMain.PageSubType.OtherSchematics or FormMain.PageSubType.OtherLogs ||
            page == FormMain.PageType.Setup && subPage is FormMain.PageSubType.SetupUpdate or FormMain.PageSubType.SetupUI;
    }
    internal void RequestPageRefresh() => QueuePageRefresh();
    private int _launchProgressQueued;
    internal void RequestLaunchProgress() {
        if (System.Threading.Interlocked.Exchange(ref _launchProgressQueued, 1) != 0) return;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            System.Threading.Interlocked.Exchange(ref _launchProgressQueued, 0);
            if (_disposed || !CanRenderWindow || _windowResizing || View.IsClosing || View.IsSwitchingShell) return;
            try { _runtime?.RefreshLaunchProgress(); }
            catch (Exception error) { Logger.Warn(error, "刷新启动进度失败"); }
        }));
    }
    internal void CloseMultiplayer() => _terracottaPage?.Dispose();
    internal void CheckLauncherUpdates() => UpdatePage.CheckNow();
    internal void ResetPersonalization() => PersonalizationPage.Reset();
    internal void InvalidateHomepageSettings() => _homePage?.Loader.InvalidateSettings();
    internal void RefreshHomepage() => HomePage.Loader.ForceRefresh();
    internal void ClearLaunchLog() => HomePage.ClearLaunchLog();
    internal void AppendLaunchLog(string text) => HomePage.AppendLaunchLog(text);
    internal void RefreshRecentWorlds() => _runtime?.RequestRecentWorldRefresh();
    internal bool HandleHomepageException(Exception error) =>
        _directPage?.Page == FormMain.PageType.Launch && _homePage?.Loader.HandleDispatcherException(error) == true;
    internal bool CanRefreshDirectPage => _owner.IsDirectHomepage ||
        _directPage?.Page == _owner.PageCurrent.Page &&
        (_activeResourceBrowser is not null || _activeResourceDetail is not null || _activeLocalResources is not null ||
            _helpDetail is not null || _directPage?.Page == FormMain.PageType.InstanceSelect ||
            _directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp or FormMain.PageSubType.OtherSchematics or FormMain.PageSubType.OtherLogs) ||
            _activeJava is GlassJavaManagementPage or GlassInstanceJavaPage || _activeWorkspacePage is IRefreshable);
    internal bool TryRefreshDirectPage() {
        if (!CanRefreshDirectPage) return false;
        if (_owner.IsDirectHomepage) RefreshHomepage();
        else if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.Reload(force: true);
        else if (_activeLocalResources is { } local) local.Refresh();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics)) _schematicManager?.Refresh();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp)) _help?.Reload();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherLogs)) _logs?.Reload();
        else if (_helpDetail is not null) _helpDetail.Reload();
        else if (_activeJava is GlassJavaManagementPage) ModJava.ManuallySearchJava();
        else if (_activeJava is GlassInstanceJavaPage instance) instance.Reload();
        else if (_activeWorkspacePage is IRefreshable workspace) workspace.Refresh();
        else if (_activeResourceBrowser is { } browser) browser.Reload();
        else _activeResourceDetail?.Reload();
        return true;
    }
    internal bool CloseSchematicPreview() => _owner.PageCurrent.Page == _directPage?.Page &&
        (_activeLocalResources?.CloseSchematicPreview() == true ||
         _directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics) && _schematicManager?.ClosePreview() == true);
    internal bool HasDirectMessage => _directMessage is not null;
    internal bool IsMultiplayerBusy => _terracottaPage is { } lobby && !lobby.Controller.CanChangeComponent;
    internal void RefreshPersonalization() => _personalizationPage?.Refresh();
    internal bool CanPresentMessage => _modalLayer is not null && !_disposed;

    internal GlassShellIntegration(FormMain owner) {
        _owner = owner;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += OnRefreshTick;
        // Background music starts only once the startup splash is over (released in the refresh below).
        if (!owner.IsShellReplacement) ModMusic.MusicHoldStart();
    }

    internal void Attach() {
        if (_attached) return;
        _attached = true;
        // Only cold product startup prepares the selected video before the window is shown.
        _startupPreload = !_owner.IsShellReplacement &&
            System.Reflection.Assembly.GetEntryAssembly() == typeof(GlassShellIntegration).Assembly && _owner.GlassPreviewState is null;
        if (_startupPreload && !_owner.IsLoaded) PreloadSelectedVideoWallpaper();
        _contentLayer.Children.Add(View);
        _root.Children.Add(_contentLayer);
        Panel.SetZIndex(_modalScrim, 25); _root.Children.Add(_modalScrim);
        View.SetSurfaceMaskHost(_root);
        View.SetSidebarPalette(Settings.Get<string>(GlassSidebarPalette.SettingKey), Settings.Get<int>(GlassSidebarPalette.StrengthKey));
        GlassCommandChrome.SetToolTipScrollTracking(_root, true);
        _owner.Content = new Grid { Children = { _root, _resizeLayer } };
        _windowRegion = GlassWindowRegionClip.Attach(_owner);
        GlassMaterial.SetIsEnabled(_root, true);
        // Before anything animates: the startup splash and the shell switch already follow it.
        ApplyPerformanceMode(Settings.Get<bool>(PerformanceModeKey));
        _toasts = new GlassToastHost();
        _toasts.SizeChanged += OnToastObstacleSizeChanged;
        Panel.SetZIndex(_toasts, 20); _contentLayer.Children.Add(_toasts);
        InitializeModalLayer();
        {
            var actions = _extraActions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, GlassLauncherView.FloatingActionRightInset, ExtraBaseLift),
                RenderTransform = _extraLiftOffset };
            actions.SizeChanged += OnToastObstacleSizeChanged;
            GlassFloatingAction Add(string name, string title, string icon, Func<bool> show, Action click, Action? alternate = null, bool stacked = true) {
                var action = new GlassFloatingAction(name, title, icon, !ModTheme.IsDarkTheme, show, click, alternate);
                action.SetBackdrop(View.BodyFrame);
                _extraButtons.Add(action);
                if (stacked) actions.Children.Add(action.View);
                return action;
            }
            _backButton = Add("BackToTop", "返回顶部", GlassFloatingAction.BackToTopIcon,
                () => ProjectedBackShowCheck() == true, _owner.BackToTop);
            _taskButton = Add("TasksButton", "任务管理", ModBase.Logo.IconButtonList,
                () => _owner.PageCurrent.Page != FormMain.PageType.TaskManager && ModNet.HasDownloadingTask(),
                () => _owner.PageChange(FormMain.PageType.TaskManager));
            _taskButton.TotalProgress = () => {
                if (ModLoader.LoaderTaskbar.Count == 0) return null;
                double total = 0;
                int count = 0;
                foreach (var task in ModLoader.LoaderTaskbar.ToList()) {
                    if (!task.Show) continue;
                    total += task.Progress;
                    count++;
                }
                return count == 0 ? null : Math.Clamp(total / count, 0, 1);
            };
            Add("DeferredUpdateButton", "查看可用更新", ModBase.Logo.IconButtonRefresh,
                () => !string.IsNullOrEmpty(ModLauncherUpdate.DeferredUpdateTag()), ModLauncherUpdate.ReopenDeferredUpdate);
            _giveUpButton = Add("GiveUpButton", "投降", "M3,2 H5 V23 H3 Z M7,3 L21,5 V16 L7,13 Z",
                _owner.BtnExtraApril_ShowCheck, _owner.AprilGiveup);
            _shutdownButton = Add("ShutdownGameButton", "关闭 Minecraft", "M10.6,0 H13.4 V12 H10.6 Z M6,3 A11,11 0 1 0 18,3 L16.5,5.5 A8,8 0 1 1 7.5,5.5 Z",
                _owner.BtnExtraShutdown_ShowCheck, _owner.BtnExtraShutdown_Click);
            _musicButton = Add("MusicButton", "展开播放器", ModBase.Logo.IconMusic,
                () => _music is { IsMinimised: true, IsReady: true }, () => _music?.SetMinimised(false), ModMusic.MusicControlNext, stacked: false);
            var round = _musicButton.View;
            round.HorizontalAlignment = HorizontalAlignment.Right;
            round.VerticalAlignment = VerticalAlignment.Bottom;
            round.Margin = new Thickness(0, round.Margin.Top, GlassLauncherView.FloatingActionRightInset, ExtraBaseLift + round.Margin.Bottom);
            round.SizeChanged += OnToastObstacleSizeChanged;
            Panel.SetZIndex(round, 12);
            _contentLayer.Children.Add(round);
            // Overlay the page without changing its width as the floating buttons come and go.
            Panel.SetZIndex(actions, 12); _contentLayer.Children.Add(actions);
            // The bar docks in the window's bottom-right corner (the window controls' twin); its track list card opens
            // right above it, matching its width.
            // Spectrum in the body's backdrop: over the wallpaper, under the panes (their frosted glass blurs it).
            if (View.FindName("BodyBackdropLayer") is Panel backdropLayer) { _visualizer = new GlassAudioVisualizer(); backdropLayer.Children.Add(_visualizer); }
            _music = new GlassMusicPlayer(View);
            View.SetMusicDock(_music.Bar);
            View.MusicDock.SizeChanged += OnMusicOverlaySizeChanged;
            _music.Card.SizeChanged += OnMusicOverlaySizeChanged;
            _music.MinimisedChanged += (_, _) => {
                RefreshMusicButtonProgress();
                _musicButton.RefreshVisibility();
                QueueExtraLift();
            };
            _music.CardChanged += (_, _) => QueueExtraLift();
            // A click anywhere outside the player closes its one-shot parts (track list; the dock away from home).
            _owner.PreviewMouseDown += OnMusicOutsideClick;
        }

        Cursor[] cursors = [Cursors.SizeNS, Cursors.SizeWE, Cursors.SizeNESW, Cursors.SizeNWSE,
            Cursors.SizeWE, Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.SizeNS];
        for (int index = 0; index < _resizeParts.Length; index++) {
            var grip = new System.Windows.Shapes.Rectangle {
                Fill = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)), Cursor = cursors[index]
            };
            _resizeParts[index] = grip;
            _resizeLayer.Children.Add(grip);
        }
        _runtime = new GlassShellRuntime(_owner, View, QueuePageRefresh);
        _runtime.AccountRequested += OnAccountRequested;
        View.ThemeToggleRequested += OnThemeToggle;
        View.MinimizeRequested += OnMinimize;
        View.CloseRequested += OnClose;
        View.DragRequested += OnDrag;
        View.RegionsChanged += OnRegionsChanged;
        View.WorkspaceSurface.MouseWheel += OnWorkspaceGutterWheel;
        View.SplashFinished += (_, _) => OnStartupInterfaceShown();
        View.FarewellOverlayFade += OnFarewellOverlayFade;
        // From the splash's first frame the blur is shown through its shapes (each carries its own fade).
        View.SplashStarted += (_, _) => _backdropPresence?.Snap(1);
        _preferredMinimum = new Size(_owner.MinWidth, _owner.MinHeight);
        _owner.StateChanged += OnWindowStateChanged;
        _owner.IsVisibleChanged += OnWindowVisibilityChanged;
        _owner.LocationChanged += OnWindowLocationChanged;
        _owner.DpiChanged += OnWindowDpiChanged;
        if (_startupPreload)
        {
            GlassStartupPreload.Begin();
            // The first-run guide (when it has something to show) holds the splash for its pages.
            _onboarding = GlassOnboardingFlow.Create(_owner, View);
            View.BeginSplash(skipIntro: Settings.Get<bool>("UiSkipWindowAnimations"));
        }
        _owner.Loaded += OnLoaded;
        _owner.SizeChanged += OnSizeChanged;
        _owner.Closed += OnClosed;
        _owner.Activated += OnActivated;
        // Loaded chooses desktop Acrylic or launcher wallpaper after the real HWND and layout exist.
        if (_owner.IsLoaded) OnLoaded(_owner, new RoutedEventArgs());
    }

    private void InitializeModalLayer() {
        var layer = _modalLayer = new Grid();
        SyncModalTint();
        _modalView = layer;
        Panel.SetZIndex(layer, 30);
        _root.Children.Add(layer);
        _modalEffects = new GlassModalEffects(_root, _contentLayer, View.FindName("BodyFrame") as FrameworkElement ?? _contentLayer,
            _modalScrim, layer, View.FindName("ModalVideoFrost") as Border, View.FindName("CrashBodySnapshot") as Image) { UseWorkspaceMaterial = true };
        _modalEffects.Companion = (progress, blurRadius) => {
            View.SetMusicDockVeil(progress, blurRadius);
            if (progress > .01) _music?.CloseCard();
        };
        layer.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnModalAction), true);
    }

    // The overlay is a sibling of the workspace, so it cannot inherit resources defined on the view.
    private void SyncModalTint() {
        if (_modalLayer is null) return;
        if (View.TryFindResource("GlassPanelTintBrush") is SolidColorBrush tint)
            _modalLayer.Resources["GlassPanelTintBrush"] = tint;
        else _modalLayer.Resources.Remove("GlassPanelTintBrush");
    }
    internal static void EnsureContentPortal(UIElement content, ContentControl target) {
        if (ReferenceEquals(target.Content, content)) return;
        Detach(content);
        target.Content = content;
    }
    private static void Detach(UIElement element) {
        // ContentControls/Viewboxes can insert a template/container visual. Remove from the real logical owner first.
        if (element is FrameworkElement logicalElement) {
            switch (logicalElement.Parent) {
                case Panel logicalPanel: logicalPanel.Children.Remove(element); return;
                case Decorator logicalDecorator when logicalDecorator.Child == element: logicalDecorator.Child = null; return;
                case ContentControl logicalControl when logicalControl.Content == element: logicalControl.Content = null; return;
                case ContentPresenter logicalPresenter when logicalPresenter.Content == element: logicalPresenter.Content = null; return;
            }
        }
        DependencyObject? parent = VisualTreeHelper.GetParent(element);
        switch (parent) {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator when decorator.Child == element: decorator.Child = null; break;
            case ContentPresenter presenter when presenter.Content == element: presenter.Content = null; break;
            case ContentControl control when control.Content == element: control.Content = null; break;
            default:
                if (element is FrameworkElement { Parent: ContentControl logical } && logical.Content == element) logical.Content = null;
                break;
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs args) {
        // Window-wide opacity would tint the native backing HWND and recreate layered-window artifacts.
        _owner.Opacity = 1;
        UpdateWorkArea();
        if (_backdrop is null && _owner.GlassPreviewState is null) {
            GlassMaterial.SetDesktopBackdropEnabled(_owner, true);
            _backdrop = GlassWindowBackdrop.Attach(_owner, new GlassBackdropOptions {
                UseDarkTheme = ModTheme.IsDarkTheme,
                ManageWindowRegion = false,
                EnableExperimentalWin10Backdrop = true,
                DarkFallbackColor = Color.FromRgb(24, 24, 24),
                RegionsForClientSize = View.GetDesktopBackdropRegions
            });
            _backdrop.StatusChanged += OnBackdropChanged;
            _backdrop.DiagnosticChanged += OnBackdropDiagnosticChanged;
            // Keep the native host hidden before the first splash shape has been positioned.
            if (View.HoldsBackdrop) _backdrop.SetPresence(0);
            if (_performance) _backdrop.SetPresence(0);
            _backdropPresence = new PCLLF.Wpf.Motion.SpringMotion(View, _backdrop.Presence, value => _backdrop?.SetPresence(_performance ? 0 : value),
                new PCLLF.Wpf.Motion.SpringParameters(.45, 1));
            OnBackdropChanged(_backdrop, EventArgs.Empty);
            OnBackdropDiagnosticChanged(_backdrop, EventArgs.Empty);
        }
        UpdateVideoWallpaperActivity();
        Refresh();
        if (_startupPreload && !View.IsSplashing && !View.HoldsBackdrop) OnStartupInterfaceShown();
        if (CanRenderWindow) _refreshTimer.Start();
    }

    private void OnStartupInterfaceShown() {
        RevealBackdrop();
        if (!_startupPreload) return;
        // The guide's tour and greeting come first; the automatic dialogs wait until it is over.
        if (_onboarding is { IsRunning: true } guide) {
            guide.Finished += ReleaseStartupDialogs;
            guide.OnInterfaceShown();
            return;
        }
        ReleaseStartupDialogs();
    }

    internal void ShowClassicSwitchIntroduction() {
        if (_disposed || _onboarding is not null) return;
        _onboarding = GlassOnboardingFlow.Create(_owner, View);
        _onboarding?.OnInterfaceShown();
    }

    private void ReleaseStartupDialogs() {
        // Render the unobstructed workspace before the background threads enqueue their dialogs.
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
            if (!_disposed) GlassStartupPreload.MarkInterfaceShown();
        }));
    }
    private void OnRefreshTick(object? sender, EventArgs args) {
        if (View.IsSwitchingShell || View.IsClosing) return;
        Refresh();
        // Navigation, settings and launch notifications still refresh immediately. Only slow idle polling.
        bool active = View.IsSplashing || View.HoldsBackdrop || View.IsTransitioning || View.IsAccountWorkspaceOpen ||
            _directPage?.Page is FormMain.PageType.Link or FormMain.PageType.TaskManager ||
            _runtime is not null && LauncherApplicationServices.IsLaunchActive() || ModLoader.LoaderTaskbar.Count != 0 ||
            ModMusic.MusicState == ModMusic.MusicStates.Play;
        var interval = TimeSpan.FromMilliseconds(active ? 200 : _owner.IsActive ? 500 : 1000);
        if (_refreshTimer.Interval != interval) _refreshTimer.Interval = interval;
    }
    internal void Refresh(bool forcePreferences = false) {
        if (_disposed || !_attached || !_owner.IsLoaded || _refreshing || ((!CanRenderWindow || _windowResizing) && !forcePreferences)) return;
        _refreshing = true;
        try {
            _owner.Opacity = 1;
            bool previousPerformance = _performance;
            ApplyPerformanceMode(Settings.Get<bool>(PerformanceModeKey));
            double opacityMultiplier = Math.Clamp(Settings.Get<int>("UiPanelOpacity") / 1000d, 0, 1);
            if (_lastOpacityMultiplier != opacityMultiplier) {
                _lastOpacityMultiplier = opacityMultiplier;
                GlassMaterial.SetOpacityMultiplier(_root, opacityMultiplier);
            }
            bool darkTheme = ModTheme.IsDarkTheme;
            bool paletteChanged = previousPerformance != _performance || _lastDarkTheme.HasValue && _lastDarkTheme != darkTheme;
            if (_lastDarkTheme != darkTheme) {
                _lastDarkTheme = darkTheme;
                _backdrop?.SetDarkTheme(darkTheme);
            }
            // Every plain tooltip in the shell and its pages is a frosted pane matching the theme.
            if (_toolTipDark != darkTheme) {
                _toolTipDark = darkTheme;
                // Tooltips opened by ToolTipService have no logical parent, so they resolve implicit styles from the
                // application, not from this shell: replace the application-wide tooltip style while the shell is active.
                Style tipStyle = GlassCommandChrome.ToolTipStyle(!darkTheme);
                _root.Resources[typeof(ToolTip)] = tipStyle;
                if (Application.Current is { } app) {
                    if (_appToolTipResources is null) {
                        _appToolTipResources = app.Resources;
                        _hadOriginalAppToolTip = app.Resources.Contains(typeof(ToolTip));
                        if (_hadOriginalAppToolTip) _originalAppToolTip = app.Resources[typeof(ToolTip)];
                    }
                    app.Resources[typeof(ToolTip)] = tipStyle;
                }
            }
            if (_owner.GlassPreviewState is not null) View.SetState(_owner.GlassPreviewState());
            else if (_runtime is not null) { _runtime.UseDarkText = !darkTheme; _runtime.Refresh(); }
            RefreshWallpaper(forcePreferences);
            // A new wallpaper or rail colour changes the slight tint of the body's panels: the pages repaint like on a
            // theme change.
            if (View.PanelTintRevision != _panelTintRevision) {
                _panelTintRevision = View.PanelTintRevision;
                SyncModalTint();
                paletteChanged = true;
            }
            RefreshNavigation();
            bool pageChanged = ShowDirectPage((_owner.PageCurrent.Page, _owner.PageCurrentSub));
            RefreshHeaderVisibility();
            bool pagePending = View.IsAwaitingSection;
            bool motionBusy = View.IsTransitioning || PCLLF.Wpf.Motion.SmoothScroll.IsScrolling ||
                ActiveBackToTopScroll?.IsMouseCaptureWithin == true;
            bool crashReportOpen = GlassModalEffects.IsCrashReport(_lastActiveModal);
            GlassVideoWallpaper.SetNavigationActive(pagePending || motionBusy);
            if (paletteChanged) {
                _activeResourceBrowser?.Refresh();
                _activeResourceDetail?.Refresh();
                if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.RefreshPalette();
                _activeLocalResources?.PaletteChanged();
                _schematicManager?.RefreshPalette();
                _about?.RefreshPalette();
                _help?.RefreshPalette();
                _helpDetail?.RefreshPalette();
                _activeJava?.ApplyPalette();
                RefreshWorkspacePalette();
                if (_directPage?.Page == FormMain.PageType.Launch) _homePage?.RefreshAppearance();
                if (_directPage?.Page == FormMain.PageType.TaskManager) _taskManager?.RefreshPalette();
                if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.RefreshPalette();
                if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.RefreshPalette();
                if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.RefreshPalette();
                _directMessage?.RefreshPalette();
            }
            RefreshModalState();
            if (View.IsAccountWorkspaceOpen) _accountWorkspace?.Refresh();
            foreach (var action in _extraButtons) {
                action.SetBackdropSuspended(pageChanged || pagePending || motionBusy);
                action.RefreshAppearance(!darkTheme, false);
                action.RefreshVisibility();
                action.RefreshProgress();
            }
            if (_music is not null) {
                // The player arrives once loading is over (never over the splash); so does the music.
                bool ready = !View.IsSplashing && !View.HoldsBackdrop;
                if (ready && !_music.Ready) ModMusic.MusicReleaseStart();
                _music.Ready = ready;
                _music.OnHome = _owner.GlassPageCode == (int)FormMain.PageType.Launch;
                _music.Refresh(updateDetails: !crashReportOpen && !pageChanged && !motionBusy);
                _musicButton?.SetIcon(ModMusic.MusicState == ModMusic.MusicStates.Pause ? ModBase.Logo.IconPlay : ModBase.Logo.IconMusic);
                RefreshMusicButtonProgress();
                RefreshAudioVisualization();
                if (!motionBusy) UpdateExtraLift();
            }
            if (!pageChanged && !crashReportOpen && !motionBusy) {
                RefreshJava();
                _activeResourceBrowser?.Refresh();
                _activeResourceDetail?.Refresh();
                if (_directPage?.Page == FormMain.PageType.Launch) _homePage?.RefreshAppearance();
                if (_directPage?.Page == FormMain.PageType.TaskManager) RefreshTaskManager();
                if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.Refresh();
                if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.Refresh();
                if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.Refresh();
            }
            RefreshToasts();
            if (View.IsSplashing) {
                // Restoring a valid selection skips the full instance list scan. Wait for the launch page's
                // initial selection and its page; updates and custom homepage content can arrive later.
                bool selectionReady = _owner.GlassInitialSelectionComplete;
                bool workspaceReady = _directPage is not null;
                bool foldersReady = ModMinecraft.McFolderListLoader.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Waiting);
                bool ready = selectionReady && workspaceReady;
                View.SplashProgress = ready ? 1 : (foldersReady ? .25 : 0) + (selectionReady ? .50 : 0) + (workspaceReady ? .25 : 0);
                View.SplashStageText = !selectionReady
                    ? foldersReady ? "正在读取本地游戏实例" : "正在查找游戏文件夹"
                    : GlassStartupPreload.CheckingForUpdate ? "正在检查启动器更新" : "正在进入主界面";
                if (ready) View.CompleteSplash();
                if (View.IsSplashLoading) GlassStartupPreload.Step();
            }
            if (forcePreferences) RefreshRegions();
        } catch (Exception error) {
            // Keep the shell alive during a page's transient replacement; original operation failures retain their own feedback.
            Logger.Warn(error, "刷新玻璃界面状态失败");
        } finally { _refreshing = false; }
    }
    // The page actually displayed: sub-page switches (e.g. 模组 → 资源包) assign PageRight first and place the page
    // into PanMainRight ~130 ms later, so following PageRight alone would animate the old content and then pop.
    private GlassHomePage HomePage => _homePage ??= new GlassHomePage();
    private GlassHomePage? _homePage;
    private GlassTaskManagerPage TaskManager => _taskManager ??= new GlassTaskManagerPage(LauncherApplicationServices.TaskManager);
    private GlassTaskManagerPage? _taskManager;
    private GlassTerracottaPage TerracottaPage => _terracottaPage ??= new GlassTerracottaPage(_owner, QueuePageRefresh);
    private GlassTerracottaPage? _terracottaPage;
    private GlassLauncherUpdatePage UpdatePage => _updatePage ??= new GlassLauncherUpdatePage();
    private GlassLauncherUpdatePage? _updatePage;
    private GlassPersonalizationPage PersonalizationPage => _personalizationPage ??= new GlassPersonalizationPage(
        ChooseWallpaper, ClearWallpaper, ReadWallpaperStatus, () => View.WallpaperColors);
    private GlassPersonalizationPage? _personalizationPage;
    private (FormMain.PageType Page, FormMain.PageSubType SubPage)? _directPage;

    private bool ShowDirectPage((FormMain.PageType Page, FormMain.PageSubType SubPage) route) {
        GlassWorkspacePage? workspacePage = IsWorkspaceRoute(route.Page, route.SubPage) ? GetWorkspacePage(route.Page, route.SubPage) : null;
        bool sameTarget = route.Page switch {
            FormMain.PageType.ResourceDetail => ReferenceEquals(_resourceDetailRoute, _owner.PageCurrent),
            FormMain.PageType.HelpDetail => ReferenceEquals(_helpDetailRoute, _owner.PageCurrent) || _activeJava is GlassJavaDownloadPage &&
                IsJavaRoute(route.Page, route.SubPage),
            _ => workspacePage is null || ReferenceEquals(_activeWorkspacePage, workspacePage)
        };
        if (_directPage == route && sameTarget) {
            if (route.Page == FormMain.PageType.Download && _owner.TakeResourceSearchTarget(route.SubPage) is { } target)
                _activeResourceBrowser?.Open(ResourceBrowserCatalog.Find(route.SubPage), target);
            if (route.Page == FormMain.PageType.Download && _activeWorkspacePage is PageDownloadInstall install)
                install.TrySelectWaitingVersion();
            if (View.IsAwaitingPageContent && View.PageContentHost.Content is UIElement current)
                View.SetPageContent(current);
            return false;
        }
        LeaveDirectPage();
        PruneResourceDetails();
        _directPage = route;
        if (route.Page == FormMain.PageType.Launch) {
            if (_owner.GlassPreviewState is null) HomePage.Open();
            View.SetPageContent(HomePage);
            _runtime?.RequestRecentWorldRefresh();
        } else if (route.Page == FormMain.PageType.TaskManager) {
            TaskManager.Open();
            View.SetPageContent(TaskManager);
            View.SetSidebarProgress(TaskManager.Metrics.HasActiveTasks ? TaskManager.Metrics.Progress : null);
        } else if (route.Page == FormMain.PageType.Link) {
            TerracottaPage.Open();
            View.SetPageContent(TerracottaPage);
        } else if (IsBrowserRoute(route.Page, route.SubPage)) {
            OpenResourceBrowser(route.Page, route.SubPage);
        } else if (route.Page == FormMain.PageType.ResourceDetail) {
            OpenResourceDetail();
        } else if (route.Page == FormMain.PageType.InstanceSelect) {
            OpenInstanceSelection();
        } else if (IsLocalResourceRoute(route.Page, route.SubPage)) {
            OpenLocalResources(route.SubPage);
        } else if (IsJavaRoute(route.Page, route.SubPage)) {
            OpenJava(route.Page);
        } else if (workspacePage is not null) {
            _activeWorkspacePage = workspacePage;
            RefreshWorkspacePalette();
            View.SetPageContent(workspacePage);
        } else if (route.Page is FormMain.PageType.Other or FormMain.PageType.HelpDetail) {
            OpenMorePage(route.Page, route.SubPage);
        } else if (route.SubPage == FormMain.PageSubType.SetupUpdate) {
            UpdatePage.Open();
            View.SetPageContent(UpdatePage);
        } else {
            PersonalizationPage.Open();
            View.SetPageContent(PersonalizationPage);
        }
        _owner.RefreshBackToTop();
        return true;
    }

    private void LeaveDirectPage() {
        if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.Leave();
        _activeLocalResources?.Leave();
        _activeLocalResources = null;
        _activeWorkspacePage = null;
        if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp)) _help?.Leave();
        if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics)) _schematicManager?.Leave();
        _helpDetail = null;
        _helpDetailRoute = null;
        LeaveJava();
        _activeResourceBrowser?.Leave();
        _activeResourceBrowser = null;
        _activeResourceDetail?.Leave();
        _activeResourceDetail = null;
        _resourceDetailRoute = null;
        if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.Leave();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.Leave();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.Leave();
        _directPage = null;
    }

    private void RefreshTaskManager() {
        if (_owner.GlassPageCode != (int)FormMain.PageType.TaskManager) return;
        TaskManager.Refresh();
        View.SetSidebarProgress(TaskManager.Metrics.HasActiveTasks ? TaskManager.Metrics.Progress : null);
        if (!TaskManager.HasItems) _owner.PageBack();
    }

    private ScrollViewer? ActiveBackToTopScroll => _activeJava?.Scroll ?? ActiveWorkspaceScroll ?? (_directPage switch {
        (FormMain.PageType.Launch, _) => _homePage?.Scroll,
        (FormMain.PageType.TaskManager, _) => _taskManager?.Scroll,
        (FormMain.PageType.Link, _) => _terracottaPage?.Scroll,
        (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate) => _updatePage?.Scroll,
        (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI) => _personalizationPage?.Scroll,
        (FormMain.PageType.Download or FormMain.PageType.Favorites, _) => _activeResourceBrowser?.Scroll,
        (FormMain.PageType.ResourceDetail, _) => _activeResourceDetail?.Scroll,
        (FormMain.PageType.InstanceSelect, _) => _instanceSelection?.Scroll,
        (FormMain.PageType.InstanceSetup, _) => _activeLocalResources?.ActiveScroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp) => _help?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherAbout) => _about?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics) => _schematicManager?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherLogs) => _logs?.Scroll,
        (FormMain.PageType.HelpDetail, _) => _helpDetail?.Scroll,
        _ => null
    });

    internal bool? ProjectedBackShowCheck() =>
        ActiveBackToTopScroll is { } scroll ? scroll.IsVisible && scroll.VerticalOffset > 1 : null;

    internal void TryScrollProjectedPageToTop() => ActiveBackToTopScroll?.ScrollToTop();

    private void OnWorkspaceGutterWheel(object sender, MouseWheelEventArgs args)
    {
        if (!ReferenceEquals(args.OriginalSource, sender) || Keyboard.Modifiers != ModifierKeys.None ||
            ActiveBackToTopScroll is not { IsVisible: true, ScrollableHeight: > 0 } scroll ||
            !View.WorkspaceSurface.IsAncestorOf(scroll)) return;
        var wheel = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta) {
            RoutedEvent = UIElement.PreviewMouseWheelEvent
        };
        scroll.RaiseEvent(wheel);
        if (!wheel.Handled) {
            wheel.RoutedEvent = UIElement.MouseWheelEvent;
            scroll.RaiseEvent(wheel);
        }
        args.Handled = wheel.Handled;
    }

    internal UIElement ResizeGrip(int index) => _resizeParts[index];

    internal void BeginNavigation() {
        GlassVideoWallpaper.SetNavigationActive(true);
        if (!View.IsSplashing && !View.HoldsBackdrop) View.BeginPageExit();
        QueuePageRefresh();
    }

    private void RefreshNavigation() {
        // A detail page (resource/help detail) keeps the sidebar of the page it was opened from.
        FormMain.PageType? origin = _owner.GlassContextOrigin;
        FormMain.PageType route = origin ?? _owner.PageCurrent.Page;
        bool settings = route == FormMain.PageType.Setup;
        bool resources = route is FormMain.PageType.Download or FormMain.PageType.Favorites;
        bool folders = route == FormMain.PageType.InstanceSelect;
        bool instance = route == FormMain.PageType.InstanceSetup;
        bool more = route == FormMain.PageType.Other;
        bool taskPage = _owner.PageCurrent.Page == FormMain.PageType.TaskManager;
        View.SetSidebarCustom(taskPage ? TaskManager.Sidebar : null);
        if (!taskPage) View.SetSidebarProgress(null);
        (FormMain.PageType, FormMain.PageSubType, int)? staticSidebar = route switch {
            FormMain.PageType.Launch => (route, default, 0),
            FormMain.PageType.Setup => (route, _owner.GlassSettingsSubPage, ModModpackMode.Enabled ? 1 : 0),
            FormMain.PageType.Download => (route, _owner.GlassDownloadsSubPage, 0),
            FormMain.PageType.Favorites => (route, _owner.GlassFavoritesSubPage, 0),
            FormMain.PageType.Other => (route, _owner.GlassMoreSubPage,
                (FormMain.ShowMorePage(FormMain.PageSubType.OtherHelp) ? 1 : 0) |
                (FormMain.ShowMorePage(FormMain.PageSubType.OtherAbout) ? 2 : 0) |
                (FormMain.ShowMorePage(FormMain.PageSubType.OtherTest) ? 4 : 0)),
            _ => null
        };
        // Static menus only change with navigation, pack mode or hidden-page settings.
        if (staticSidebar.HasValue && staticSidebar == _staticSidebar) return;
        IReadOnlyList<GlassSidebarItem> items = settings ? GlassSettingsSidebar.Build(_owner) :
            resources ? ResourceSidebar(route) :
            folders ? GameFolderSidebar() :
            instance ? _owner.GlassInstanceNavigation.Sidebar() :
            more ? MoreSidebar() :
            _owner.GlassPageCode == (int)FormMain.PageType.Link ? TerracottaPage.SidebarItems() :
            Array.Empty<GlassSidebarItem>();
        var sidebarInstance = instance ? LauncherInstanceContext.Instance : null;
        string signature = route + ":" + string.Join("|", items.Select(item =>
            item.Label + ":" + item.ToolTip + ":" + item.IsSelected + ":" + item.IsEnabled + ":" + item.IsHeader + ":" + item.Actions.Count));
        if (!ReferenceEquals(_sidebarInstance, sidebarInstance) || signature != _navigationSignature) {
            View.SetSidebar(items);
            _sidebarInstance = sidebarInstance;
            _navigationSignature = signature;
        }
        _staticSidebar = staticSidebar;
    }

    private static readonly (string Name, FormMain.PageType Route)[] HeaderRoutes = [
            ("NavDownload", FormMain.PageType.Download), ("NavFavorites", FormMain.PageType.Favorites),
            ("NavSettings", FormMain.PageType.Setup), ("NavOther", FormMain.PageType.Other), ("NavLink", FormMain.PageType.Link)
    ];
    private bool _headerRowsInitialized;
    private void RefreshHeaderVisibility() {
        bool changed = !_headerRowsInitialized;
        foreach (var (name, route) in HeaderRoutes) {
            if (View.FindName(name) is not FrameworkElement button) continue;
            var visibility = ModModpackMode.BlocksPage(route) ? Visibility.Collapsed : Visibility.Visible;
            if (button.Visibility == visibility) continue;
            button.Visibility = visibility;
            changed = true;
        }
        if (changed) View.UpdateNavigationRows();
        _headerRowsInitialized = true;
    }
    private void OnAccountRequested(object? sender, EventArgs args) {
        if (_accountWorkspace is null) {
            _accountWorkspace = new GlassAccountWorkspace(View);
            View.SetAccountWorkspace(_accountWorkspace.Side, _accountWorkspace.Scene);
        }
        if (View.IsAccountWorkspaceOpen) return;
        _accountWorkspace.Open();
    }
    internal void OpenExternalLogin(string address) {
        OnAccountRequested(this, EventArgs.Empty);
        if (!_accountWorkspace!.TryOpenDraggedSite(address)) {
            ModMain.Hint("请等当前外置登录操作结束后再添加验证服务器。", ModMain.HintType.Red);
            return;
        }
        View.SetAccountWorkspaceOpen(true);
    }
    internal void StartFromHome() {
        if (_owner.GlassInitialSelectionComplete) _runtime?.StartFromHome();
    }

    private void OnThemeToggle(object? sender, EventArgs args) => FormMain.ToggleLauncherColorMode();

    internal bool TryRefreshTheme(bool dark, Action apply)
    {
        if (!_attached || _disposed || ModTheme.IsDarkTheme == dark) return false;
        apply();
        Refresh(forcePreferences: true);
        return true;
    }

    private void OnMinimize(object? sender, EventArgs args) => _owner.WindowState = WindowState.Minimized;
    // Fades every layer the shell put above the interface (dialog, scrim, toasts, floating buttons) while closing.
    private void OnFarewellOverlayFade(double fade) {
        double opacity = 1 - Math.Clamp(fade, 0, 1);
        Brush? mask = opacity >= .999 ? null : new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * opacity), 0, 0, 0));
        foreach (UIElement layer in _root.Children.OfType<UIElement>().Concat(_contentLayer.Children.OfType<UIElement>())) {
            if (ReferenceEquals(layer, View) || ReferenceEquals(layer, _contentLayer)) continue;
            if (mask is null) layer.ClearValue(UIElement.OpacityMaskProperty); else layer.OpacityMask = mask;
        }
    }

    private void OnClose(object? sender, EventArgs args) {
        if (!View.IsClosing) _owner.EndProgram(true);
    }
    private void OnDrag(object? sender, EventArgs args) {
        if (Mouse.LeftButton != MouseButtonState.Pressed) return;
        try { _owner.DragMove(); }
        catch (InvalidOperationException) { }
    }
    internal static string ReadSelectedWallpaper() => Settings.Get<int>("UiBackgroundMode") == 0
        ? Settings.Get<string>("UiGlassWallpaperPath") ?? ""
        : "";

    private void PreloadSelectedVideoWallpaper() {
        try {
            string path = ReadSelectedWallpaper();
            if (!GlassVideoWallpaper.IsVideo(path)) return;
            GlassVideoWallpaper.SetPaused(true);
            _ = ReadWallpaper(path);
        }
        catch (Exception error) { Logger.Warn(error, "预读启动器视频壁纸失败"); }
    }

    private void SetWallpaperSelection(string path) {
        Settings.Set("UiGlassWallpaperPath", path);
        if (path.Length > 0) Settings.Set("UiBackgroundMode", 0);
        LauncherAppearanceSettings.BackgroundRefresh(false, false);
        RefreshWallpaper(true);
    }

    private void ClearWallpaper() {
        _wallpaperChoice++;
        SetWallpaperSelection("");
    }

    private GlassWallpaperStatus ReadWallpaperStatus() {
        string path = ReadSelectedWallpaper();
        if (string.IsNullOrWhiteSpace(path)) return new("未设置，使用默认背景", false);
        string file = Path.GetFileName(path);
        return new(File.Exists(path) ? file : "找不到文件 · " + file, true);
    }
    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject {
        for (DependencyObject? item = element; item is not null; item = LogicalTreeHelper.GetParent(item) ?? (item is Visual ? VisualTreeHelper.GetParent(item) : null))
            if (item is T match) return match;
        return null;
    }
    private async void ChooseWallpaper() {
        var picker = new OpenFileDialog { Title = "选择启动器壁纸", Filter = "图片或视频|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.mp4;*.webm;*.wmv;*.mov;*.m4v;*.avi;*.mkv|图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp|视频|*.mp4;*.webm;*.wmv;*.mov;*.m4v;*.avi;*.mkv|所有文件|*.*", CheckFileExists = true };
        if (picker.ShowDialog(_owner) != true) return;
        int choice = ++_wallpaperChoice;
        string path = picker.FileName;
        try {
            if (GlassVideoWallpaper.IsVideo(path)) _ = ReadWallpaper(path);
            else {
                var decode = Task.Run(() => DecodeWallpaperImage(path));
                await decode;
                if (_disposed || choice != _wallpaperChoice) return;
                _wallpaperImage = (path, decode, long.MaxValue);
            }
            SetWallpaperSelection(path);
        } catch (Exception error) {
            if (!_disposed && choice == _wallpaperChoice) Logger.Error(error, "无法读取选择的壁纸", LogBehavior.Toast);
        }
    }
    private ImageSource? ReadWallpaper(string path) {
        if (GlassVideoWallpaper.IsVideo(path))
            return GlassVideoWallpaper.Create(path, useSynchronizedFrames: true, viewportPixels: VideoViewportPixels()).ImageSource;
        bool retry = false;
        if (_wallpaperImage is { } cached && string.Equals(cached.Path, path, StringComparison.OrdinalIgnoreCase)) {
            if (cached.Decode.IsCompletedSuccessfully) return cached.Decode.Result;
            if (Environment.TickCount64 < cached.RetryAfter) return null;
            retry = true;
        }
        var decode = Task.Run(() => DecodeWallpaperImage(path));
        _wallpaperImage = (path, decode, long.MaxValue);
        _ = RefreshAfterWallpaperDecode(decode, retry);
        return null;
    }
    private static BitmapSource DecodeWallpaperImage(string path) =>
        WallpaperImageDecoder.TryDecode(path, 1920) ?? WallpaperImageDecoder.DecodeFallback(path, 1920);

    private async Task RefreshAfterWallpaperDecode(Task<BitmapSource> decode, bool retry) {
        Exception? failure = null;
        try { await decode.ConfigureAwait(false); }
        catch (Exception error) { failure = error; }
        if (_owner.Dispatcher.HasShutdownStarted) return;
        _ = _owner.Dispatcher.InvokeAsync(() => {
            if (_disposed || _wallpaperImage is not { } cached || cached.Decode != decode) return;
            if (failure is not null) {
                // Let a temporarily locked or incomplete image recover without continuously decoding a broken file.
                _wallpaperImage = (cached.Path, decode, Environment.TickCount64 + (retry ? 10000 : 2000));
                if (!retry) Logger.Warn(failure, "读取启动器壁纸失败，将自动重试");
                return;
            }
            RefreshWallpaper(force: true);
        }, DispatcherPriority.Background);
    }
    private Size VideoViewportPixels() {
        var viewport = View.FindName("WallpaperViewport") as FrameworkElement;
        var dpi = VisualTreeHelper.GetDpi(_owner);
        // The preload runs before WPF lays out the window. Use its saved size then, with enough room for a small resize.
        double width = viewport?.ActualWidth > 0 ? viewport.ActualWidth : Settings.Get<int>("WindowWidth");
        double height = viewport?.ActualHeight > 0 ? viewport.ActualHeight : Settings.Get<int>("WindowHeight");
        return new Size(RoundVideoDimension(width * dpi.DpiScaleX), RoundVideoDimension(height * dpi.DpiScaleY));
    }
    private static double RoundVideoDimension(double pixels) => Math.Ceiling(Math.Max(128, pixels) / 128) * 128;
    internal void RefreshWallpaper(bool force = false) {
        if (_disposed || !_attached || !_owner.IsLoaded) return;
        if (!force && Environment.TickCount64 < _nextWallpaperRefresh) return;
        _nextWallpaperRefresh = Environment.TickCount64 + 1000;
        RefreshSystemWallpaper(force);
        string path = ReadSelectedWallpaper();
        bool hasSelection = !string.IsNullOrWhiteSpace(path);
        bool exists = File.Exists(path);
        bool selectedVideo = exists && GlassVideoWallpaper.IsVideo(path);
        if (!exists || selectedVideo) _wallpaperImage = null;
        var wallpaper = View.FindName("WallpaperImage") as Image;
        var wallpaperViewport = View.FindName("WallpaperViewport") as FrameworkElement;
        int fit = Settings.Get<int>("UiBackgroundSuit");
        int opacity = Settings.Get<int>("UiBackgroundOpacity");
        int blur = Settings.Get<int>("UiBackgroundBlur");
        double width = Math.Max(1, wallpaperViewport?.ActualWidth > 0 ? wallpaperViewport.ActualWidth : wallpaper?.ActualWidth > 0 ? wallpaper.ActualWidth : View.ActualWidth);
        double height = Math.Max(1, wallpaperViewport?.ActualHeight > 0 ? wallpaperViewport.ActualHeight : wallpaper?.ActualHeight > 0 ? wallpaper.ActualHeight : View.ActualHeight);
        ImageSource? source = null;
        if (exists) {
            try { source = ReadWallpaper(path); }
            catch (Exception error) { Logger.Warn(error, "读取启动器壁纸失败"); }
        }
        // Retain the last visible source while the selection is unavailable or decoding.
        // The regular fit, opacity and blur code below still applies to the visible source.
        if (hasSelection && source is null) source = _wallpaperSource;
        else if (!selectedVideo) GlassVideoWallpaper.Stop();
        bool video = source is not null && ReferenceEquals(source, GlassVideoWallpaper.Source);
        IReadOnlyList<Color> sidebarColors = _sidebarPalette.Read(source, video);
        if (video) GlassVideoWallpaper.SetFrostViewport(width, height, fit == 3, Math.Clamp(blur, 0, 40));
        // Video always fills (cover) directly: composing it into a drawing would freeze it on one frame.
        bool directStretch = source is not null && (video || fit is 2 or 3 || fit == 0 && !(source.Width < width / 2 && source.Height < height / 2));
        string options = directStretch
            ? FormattableString.Invariant($"{fit}:{blur}:direct")
            : FormattableString.Invariant($"{fit}:{blur}:{width:0.###}:{height:0.###}");
        bool sameSource = ReferenceEquals(source, _wallpaperSource);
        if (sameSource && options == _wallpaperOptions) {
            View.SetWallpaperColors(sidebarColors);
            if (_wallpaperOpacity != opacity) {
                _wallpaperOpacity = opacity;
                if (wallpaper is not null) wallpaper.Opacity = Math.Clamp(opacity / 1000d, 0, 1);
            }
            return;
        }
        _wallpaperSource = source;
        _wallpaperOptions = options;
        _wallpaperOpacity = opacity;
        ImageSource? displayed = source is null ? null : directStretch ? source : ComposeWallpaper(source, new Size(width, height), fit);
        if (wallpaper is not null) {
            wallpaper.Stretch = directStretch ? (fit == 3 ? Stretch.Fill : Stretch.UniformToFill) : Stretch.Fill;
            wallpaper.Opacity = Math.Clamp(opacity / 1000d, 0, 1);
            int clampedBlur = source is null ? 0 : Math.Clamp(blur, 0, 40);
            if (_appliedWallpaperBlur != (clampedBlur, video)) {
                _appliedWallpaperBlur = (clampedBlur, video);
                wallpaper.Effect = clampedBlur <= 0 ? null : new BlurEffect { Radius = clampedBlur, RenderingBias = RenderingBias.Performance };
                wallpaper.CacheMode = clampedBlur <= 0 ? null : new BitmapCache { EnableClearType = false, RenderAtScale = video ? 0.35 : clampedBlur >= 12 ? 0.5 : 1 };
            }
        }
        // Fit and blur edits take effect on the next frame without clearing the existing video material.
        if (!video || !sameSource) {
            ImageSource? material = video ? GlassVideoWallpaper.FrostedSource : displayed;
            View.SetWallpaperDisplay(displayed, material, sidebarColors);
            _modalEffects?.SetVideoBackdrop(video ? wallpaper : null, video ? material : null);
        } else View.SetWallpaperColors(sidebarColors);
        UpdateAmbientWallpaper();
        // Wallpaper owns only the main panel; the detached rail keeps desktop Acrylic.
        UpdateBackdropState();
        RefreshRegions();
    }
    private void OnBackdropChanged(object? sender, EventArgs args) {
        if (_disposed) return;
        UpdateBackdropState();
        RefreshSystemWallpaper();
    }
    private void OnBackdropDiagnosticChanged(object? sender, EventArgs args) {
        if (!_disposed && sender is GlassWindowBackdrop backdrop)
            Logger.Info($"背景材质：{backdrop.Status}; {backdrop.DiagnosticMessage}");
    }
    private void UpdateBackdropState() {
        bool active = !_performance && _backdrop?.HasDesktopBackdrop == true;
        bool alphaFallback = !_performance && !IsWindows10 && _backdrop?.Status is GlassBackdropStatus.UnsupportedPlatform or
            GlassBackdropStatus.LayeredWindowUnsupported or GlassBackdropStatus.Recovering or GlassBackdropStatus.Failed;
        GlassMaterial.SetAlphaFallback(_root, alphaFallback);
        GlassMaterial.SetDesktopBackdropEnabled(_root, active);
        View.SetDesktopBackdropActive(active);
    }

    internal static bool ShouldUseSystemWallpaperFallback(bool isWindows10, GlassBackdropStatus status) => isWindows10 &&
        status is GlassBackdropStatus.UnsupportedPlatform or GlassBackdropStatus.LayeredWindowUnsupported or GlassBackdropStatus.Failed;

    private bool WantsSystemWallpaper => !_performance && _backdrop is { } backdrop && (ShouldUseSystemWallpaperFallback(IsWindows10, backdrop.Status) ||
        IsWindows10 && backdrop.Status == GlassBackdropStatus.Recovering && _systemWallpaperFrame is not null);

    private Rect SystemWallpaperViewport() => new(View.PointToScreen(new Point()), View.PointToScreen(new Point(View.ActualWidth, View.ActualHeight)));

    private void RefreshSystemWallpaper(bool force = false) {
        if (!WantsSystemWallpaper) {
            _systemWallpaper = null;
            _systemWallpaperPoll = default;
            ClearSystemWallpaper();
            return;
        }
        if (_systemWallpaperReadPending || !CanRenderWindow || _windowResizing || View.ActualWidth <= 0 || View.ActualHeight <= 0 ||
            PresentationSource.FromVisual(View) is null) return;
        if (!_systemWallpaperPoll.TryStart(SystemWallpaperViewport(), Environment.TickCount64, force)) return;
        nint handle = new WindowInteropHelper(_owner).Handle;
        if (GlassSystemWallpaper.GetMonitor(handle) is not { } monitor) { ClearSystemWallpaper(); return; }
        _systemWallpaperReadPending = true;
        _ = ReadSystemWallpaperAsync(_systemWallpaper ??= new(), handle, monitor);
    }

    private async Task ReadSystemWallpaperAsync(GlassSystemWallpaper reader, nint handle, GlassSystemWallpaper.Monitor monitor) {
        var result = await Task.Run(() => {
            var snapshot = GlassSystemWallpaper.Read(monitor);
            return (Snapshot: snapshot, Image: snapshot is { Path.Length: > 0 } value ? reader.GetImage(value) : null);
        }).ConfigureAwait(false);
        if (_owner.Dispatcher.HasShutdownStarted) return;
        await _owner.Dispatcher.InvokeAsync(() => {
            _systemWallpaperReadPending = false;
            if (_disposed || !ReferenceEquals(reader, _systemWallpaper) || !WantsSystemWallpaper || !CanRenderWindow || _windowResizing ||
                PresentationSource.FromVisual(View) is null || GlassSystemWallpaper.GetMonitor(handle) != monitor) return;
            if (result.Snapshot is not { } snapshot || result.Image is not { } image) {
                _systemWallpaper = null;
                ClearSystemWallpaper();
                return;
            }
            var viewport = SystemWallpaperViewport();
            if (viewport.IsEmpty || _systemWallpaperFrame == (snapshot, image, viewport)) return;
            if (GlassSystemWallpaper.Compose(snapshot, image, viewport) is not { } wallpaper) { ClearSystemWallpaper(); return; }
            if (_systemWallpaperFrame is null) Logger.Info("桌面磨砂不可用，已使用系统壁纸磨砂。");
            _systemWallpaperFrame = (snapshot, image, viewport);
            View.SetSystemWallpaperFallback(wallpaper);
            UpdateAmbientWallpaper();
        }, DispatcherPriority.Background);
    }

    private void ClearSystemWallpaper() {
        if (_systemWallpaperFrame is null) return;
        _systemWallpaperFrame = null;
        View.SetSystemWallpaperFallback(null);
        UpdateAmbientWallpaper();
    }

    private void UpdateAmbientWallpaper() {
        GlassMaterial.SetWallpaperSource(_root, View.ActiveWallpaperMaterial);
        GlassMaterial.SetWallpaperHost(_root, View.ActiveWallpaperHost);
    }
    private static DrawingImage ComposeWallpaper(ImageSource source, Size viewport, int fit) {
        if (fit == 0) fit = source.Width < viewport.Width / 2 && source.Height < viewport.Height / 2 ? 4 : 2;
        var image = new ImageBrush(source) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
        if (fit == 1) image.Stretch = Stretch.None;
        else if (fit == 3) image.Stretch = Stretch.Fill;
        else if (fit == 4) {
            image.Stretch = Stretch.None; image.TileMode = TileMode.Tile;
            image.ViewportUnits = BrushMappingMode.Absolute;
            image.Viewport = new Rect(0, 0, Math.Max(1, source.Width), Math.Max(1, source.Height));
        }
        image.AlignmentX = fit is 5 or 7 or 9 ? AlignmentX.Left : fit is 6 or 8 or 10 ? AlignmentX.Right : AlignmentX.Center;
        image.AlignmentY = fit is 5 or 6 or 11 ? AlignmentY.Top : fit is 7 or 8 or 12 ? AlignmentY.Bottom : AlignmentY.Center;
        var group = new DrawingGroup();
        using (DrawingContext context = group.Open()) context.DrawRectangle(image, null, new Rect(viewport));
        var result = new DrawingImage(group);
        if (result.CanFreeze) result.Freeze();
        return result;
    }
    private void OnRegionsChanged(object? sender, EventArgs args) {
        RefreshRegions();
        if (!View.IsClosing) UpdateToastPlacement();
    }

    private void UpdateVideoWallpaperActivity() {
        GlassVideoWallpaper.SetPaused(!CanRenderWindow);
    }

    private void RefreshAudioVisualization() {
        if (_visualizer is null || _music is null) return;
        // Performance mode switches the spectrum off; it cannot be turned on until the mode ends.
        bool enabled = Settings.Get<bool>("UiMusicVisualizerEnabled") && !_performance;
        if (enabled) RefreshVisualizerColor();
        var style = Settings.Get<int>("UiMusicVisualizerStyle") == (int)GlassAudioVisualizer.SpectrumStyle.Line
            ? GlassAudioVisualizer.SpectrumStyle.Line : GlassAudioVisualizer.SpectrumStyle.Bars;
        bool playing = CanRenderWindow && !GlassModalEffects.IsCrashReport(_lastActiveModal) &&
            _music.IsReady && _music.OnHome && ModMusic.MusicState == ModMusic.MusicStates.Play;
        _visualizer.Update(enabled && CanRenderWindow, playing, style);
    }

    private PCLLF.Wpf.Motion.SpringMotion? _backdropPresence;
    private bool _revealQueued;
    private int _panelTintRevision;

    // ---------- Performance mode ----------

    internal const string PerformanceModeKey = "UiPerformanceMode";
    private bool _performance, _performanceApplied;

    /// <summary>
    /// Performance mode keeps startup motion but suppresses routine effects, video playback and the audio spectrum.
    /// </summary>
    private void ApplyPerformanceMode(bool enabled) {
        if (_performanceApplied && _performance == enabled) return;
        bool first = !_performanceApplied;
        _performanceApplied = true;
        _performance = enabled;
        PCLLF.Wpf.Motion.MotionPreferences.Suppressed = enabled;
        GlassPerformance.Enabled = enabled;
        View.SetPerformanceMode(enabled);
        GlassVideoWallpaper.SetFrozen(enabled);
        _backdrop?.SetPresence(enabled ? 0 : _backdropPresence?.Value ?? _backdrop.Presence);
        UpdateBackdropState();
        RefreshSystemWallpaper();
        UpdateAmbientWallpaper();
        RefreshAudioVisualization();
        RefreshRegions();
        if (!first || enabled) Logger.Info($"性能模式：{(enabled ? "已开启" : "已关闭")}");
    }

    // The spectrum's colour: the wallpaper's (toned), the theme's text colour, or one the player chose.
    private (string Choice, IReadOnlyList<Color> Colors, bool Dark)? _visualizerColorKey;
    private void RefreshVisualizerColor() {
        if (_visualizer is null) return;
        string choice = Settings.Get<string>(GlassVisualizerPalette.SettingKey) ?? GlassSidebarPalette.FollowWallpaper;
        IReadOnlyList<Color> colors = View.WallpaperColors;
        bool dark = ModTheme.IsDarkTheme;
        if (_visualizerColorKey is { } key && key.Choice == choice && ReferenceEquals(key.Colors, colors) && key.Dark == dark) return;
        _visualizerColorKey = (choice, colors, dark);
        if (GlassVisualizerPalette.Resolve(choice, colors, dark) is Color color) {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _visualizer.Foreground = brush;
        } else _visualizer.SetResourceReference(GlassAudioVisualizer.ForegroundProperty, "GlassTextBrush");
    }

    // Minimizing hides the native blur at once; restoring brings the interface back first and fades the blur in after
    // it (Windows would otherwise show the separate backdrop window before WPF has redrawn the content).
    private void OnWindowLocationChanged(object? sender, EventArgs args) => QueueWorkAreaCheck();
    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs args) => QueueWorkAreaCheck();

    private void QueueWorkAreaCheck()
    {
        if (_disposed || !_owner.IsLoaded || !CanRenderWindow || _owner.GlassPreviewState is not null ||
            _workAreaCheck?.Status == DispatcherOperationStatus.Pending) return;
        _workAreaCheck = _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _workAreaCheck = null;
            UpdateWorkArea();
        }));
    }

    internal static (Size MinSize, double RailAllowance) FitWorkArea(Size preferred, Size available)
    {
        double allowance = available.Width >= preferred.Width + LeftOverhangAllowance ? LeftOverhangAllowance : 0;
        double minWidth = allowance > 0 ? preferred.Width + allowance : Math.Min(preferred.Width, 810);
        return (new Size(Math.Min(minWidth, available.Width), Math.Min(preferred.Height, available.Height)), allowance);
    }

    private void UpdateWorkArea()
    {
        if (_disposed || _windowResizing || !CanRenderWindow || _owner.GlassPreviewState is not null ||
            !WindowResizer.TryGetMonitorLayout(_owner, out Rect work, out Rect bounds) || work == _lastWorkArea) return;
        _lastWorkArea = work;
        var (minimum, allowance) = FitWorkArea(_preferredMinimum, work.Size);
        double delta = allowance - View.LeftExpansionAllowance;
        bool wasSaveable = _owner.IsSizeSaveable;
        _owner.IsSizeSaveable = false;
        try
        {
            View.SetRailExpansionAvailable(allowance > 0);
            View.SetLeftExpansionAllowance(allowance);
            _owner.MinWidth = minimum.Width;
            _owner.MinHeight = minimum.Height;
            if (_owner.WindowState != WindowState.Normal) return;
            double width = Math.Clamp(bounds.Width + delta, minimum.Width, work.Width);
            double height = Math.Clamp(bounds.Height, minimum.Height, work.Height);
            double left = Math.Clamp(bounds.Left - delta, work.Left, Math.Max(work.Left, work.Right - width));
            double top = Math.Clamp(bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
            _owner.Width = width;
            _owner.Height = height;
            _owner.Left += left - bounds.Left;
            _owner.Top += top - bounds.Top;
        }
        finally { _owner.IsSizeSaveable = wasSaveable; }
    }

    private void OnWindowStateChanged(object? sender, EventArgs args) => UpdateWindowActivity();
    private void OnWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateWindowActivity();

    private void UpdateWindowActivity()
    {
        if (_disposed) return;
        bool visible = CanRenderWindow;
        UpdateVideoWallpaperActivity();
        RefreshAudioVisualization();
        if (!visible)
        {
            _music?.CloseCard(immediate: true);
            _refreshTimer.Stop();
            _backdropPresence?.Snap(0);
            return;
        }
        QueueWorkAreaCheck();
        if (_owner.IsLoaded && !_refreshTimer.IsEnabled) { Refresh(); _refreshTimer.Start(); }
        if (!View.HoldsBackdrop) RevealBackdrop();
    }

    // Waits for two rendered frames of the interface, then fades the native blur in.
    private void RevealBackdrop() {
        if (_backdrop is null || _backdropPresence is null || _revealQueued) return;
        _revealQueued = true;
        int frames = 0;
        EventHandler? onFrame = null;
        onFrame = (_, _) => {
            if (++frames < 2) return;
            System.Windows.Media.CompositionTarget.Rendering -= onFrame;
            _revealQueued = false;
            if (_disposed || View.HoldsBackdrop || _owner.WindowState == WindowState.Minimized) return;
            _backdropPresence.Retarget(1, !PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation);
        };
        System.Windows.Media.CompositionTarget.Rendering += onFrame;
    }
    private void RefreshRegions() {
        if (View.ActualWidth <= 0 || View.ActualHeight <= 0) return;
        // Sample the WPF transforms once for both hosts. Keep the composition HWND at
        // the same left edge across rest and motion. Only the painted clips expand.
        var surfaces = View.GetSurfaceRegions();
        bool reserveRail = View.LeftExpansionAllowance > 0 && !View.IsClosing && !View.IsSplashing;
        _backdrop?.SetRegions(View.GetDesktopBackdropRegions(View.RenderSize, surfaces), reserveLeftInset: reserveRail);
        if (View.IsClosing) return;
        var hitRegions = new List<GlassWindowRegion>(surfaces.Count + _resizeParts.Length);
        foreach (var surface in View.GetWindowHitRegions(surfaces))
            hitRegions.Add(surface with { CornerRadius = 0 });
        _resizeLayer.Visibility = surfaces.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (surfaces.Count < 2) {
            _windowRegion?.SetRegions(hitRegions);
            return;
        }
        Rect rail = surfaces[0].Bounds, body = surfaces[1].Bounds;
        Rect controls = surfaces.Count > 2 ? surfaces[2].Bounds : Rect.Empty;
        // The account card under the rail shares its left edge: the grips run along both, down to the window's foot.
        if (surfaces.Count > GlassLauncherView.AccountRegionIndex) rail.Union(surfaces[GlassLauncherView.AccountRegionIndex].Bounds);
        UpdateResizeGrips(rail, body, controls, hitRegions);
        _windowRegion?.SetRegions(hitRegions);
    }
    private void UpdateResizeGrips(Rect rail, Rect body, Rect controls, List<GlassWindowRegion> hitRegions) {
        if (_resizeParts[0] is null) return;
        const double corner = 12, edge = 8, controlsCorner = 6;
        double outerRight = Math.Max(body.Right, View.ActualWidth);
        double outerBottom = Math.Max(body.Bottom, View.ActualHeight);
        double rightEdgeTop = Math.Max(body.Top + corner, controls.IsEmpty ? body.Top : controls.Bottom);
        double topEdgeRight = controls.IsEmpty ? body.Right - corner : Math.Min(body.Right - corner, controls.Left - 4);
        ReadOnlySpan<Rect> bounds = [
            new(body.Left + corner, body.Bottom - edge, Math.Max(0, body.Width - 2 * corner), outerBottom - body.Bottom + edge),
            new(rail.Left, rail.Top + 36, edge, Math.Max(0, rail.Height - 72)),
            new(rail.Left, rail.Bottom - corner, corner, corner),
            new(rail.Left, rail.Top, corner, corner),
            new(body.Right - edge, rightEdgeTop, outerRight - body.Right + edge, Math.Max(0, body.Bottom - corner - rightEdgeTop)),
            new(body.Right - corner, body.Bottom - corner, outerRight - body.Right + corner, outerBottom - body.Bottom + corner),
            !controls.IsEmpty
                ? new(controls.Right - controlsCorner, controls.Top, controlsCorner, controlsCorner)
                : new(body.Right - corner, body.Top, corner, corner),
            new(body.Left + corner, body.Top, Math.Max(0, topEdgeRight - (body.Left + corner)), edge)
        ];
        for (int index = 0; index < bounds.Length; index++) {
            Rect box = bounds[index]; FrameworkElement grip = _resizeParts[index];
            if (Canvas.GetLeft(grip) != box.Left) Canvas.SetLeft(grip, box.Left);
            if (Canvas.GetTop(grip) != box.Top) Canvas.SetTop(grip, box.Top);
            if (grip.Width != box.Width) grip.Width = box.Width;
            if (grip.Height != box.Height) grip.Height = box.Height;
            // The three left grips are already covered by the animation envelope.
            if (index is >= 1 and <= 3 && View.IsRailAnimating && View.LeftExpansionAllowance > 0) continue;
            if (box.Width > 0 && box.Height > 0) hitRegions.Add(new GlassWindowRegion(box, 0));
        }
    }
    private void RefreshToasts() {
        if (_toasts is null) return;
        _toasts.SetTheme(ModTheme.IsDarkTheme);
        _toasts.Refresh();
        UpdateToastPlacement();
    }
    internal bool ShowHint(string text, ModMain.HintType type) {
        if (_toasts is null || _disposed) return false;
        _toasts.SetTheme(ModTheme.IsDarkTheme);
        _toasts.Show(text, type switch {
            ModMain.HintType.Green => GlassToastKind.Success,
            ModMain.HintType.Red => GlassToastKind.Error,
            _ => GlassToastKind.Info
        });
        UpdateToastPlacement();
        return true;
    }

    internal bool DismissHints() {
        if (_toasts is null || _disposed) return false;
        _toasts.DismissAll();
        return true;
    }
    private void OnToastObstacleSizeChanged(object sender, SizeChangedEventArgs args) => UpdateToastPlacement();
    private void UpdateToastPlacement() {
        if (_disposed || _toasts is null || _toasts.Children.Count == 0 || !_contentLayer.IsLoaded || !View.IsLoaded ||
            _contentLayer.ActualWidth <= 0 || _contentLayer.ActualHeight <= 0) return;
        Rect obstacles = View.MusicOverlayBounds(_contentLayer);
        Include(_extraActions);
        Include(_musicButton?.View);
        _toasts.AvoidOverlays(_contentLayer.RenderSize, obstacles);

        void Include(FrameworkElement? overlay) {
            if (overlay is { IsVisible: true, ActualWidth: > 1, ActualHeight: > 1 } && _contentLayer.IsAncestorOf(overlay))
                obstacles.Union(overlay.TransformToAncestor(_contentLayer).TransformBounds(new Rect(overlay.RenderSize)));
        }
    }
    internal void SetMaterialDensity(double opacity) {
        GlassMaterial.SetOpacityMultiplier(_root, Math.Clamp(opacity, 0, 1));
    }
    internal void SetWindowResizing(bool resizing) {
        if (_disposed || _windowResizing == resizing) return;
        _windowResizing = resizing;
        _modalEffects?.SetWindowResizing(resizing);
        UpdateVideoWallpaperActivity();
        GlassMaterial.SetDeferWallpaperBlur(_root, resizing);
        if (!resizing) {
            // Apply a different monitor's work area once, after the pointer releases the grip.
            QueueWorkAreaCheck();
            _nextWallpaperRefresh = 0;
            _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (_disposed || _windowResizing) return;
                Refresh();
                _modalEffects?.RefreshSnapshot();
            }));
        }
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs args) {
        RefreshRegions();
        if (_windowResizing) return;
        _nextWallpaperRefresh = 0;
        _modalEffects?.RefreshSnapshot();
    }
    private void OnActivated(object? sender, EventArgs args) {
        if (_refreshTimer.Interval > TimeSpan.FromMilliseconds(200)) {
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(200);
            QueuePageRefresh();
        }
        RefreshRegions();
    }
    private void OnClosed(object? sender, EventArgs args) => Dispose();
    // React to the displayed page changing right away instead of waiting for the next 200 ms tick.
    private bool _pageRefreshQueued;
    private bool? _toolTipDark;
    private ResourceDictionary? _appToolTipResources;
    private bool _hadOriginalAppToolTip;
    private object? _originalAppToolTip;
    private void QueuePageRefresh() {
        if (_pageRefreshQueued || _disposed) return;
        _pageRefreshQueued = true;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { _pageRefreshQueued = false; Refresh(); }));
    }
    private void OnModalAction(object sender, RoutedEventArgs args) => RefreshModalState();
    internal bool TryPresentMessage(ModMain.MyMsgBoxConverter request) {
        GlassMessageDialog? dialog = null;
        try {
            if (_modalLayer is null || _disposed) throw new OperationCanceledException("窗口已关闭。");
            if (request.Type == ModMain.MyMsgBoxType.Select && request.Content is not IReadOnlyList<DialogChoice>)
                throw new InvalidOperationException("选择弹窗需要使用选项数据。");
            dialog = new GlassMessageDialog(request, () => {
                if (Mouse.LeftButton == MouseButtonState.Pressed) _owner.DragMove();
            }, RemoveDirectMessage);
            _directMessage = dialog;
            _modalLayer.Children.Add(dialog);
            RefreshModalState();
            dialog.LogPresented();
        } catch (Exception error) {
            request.Dismiss(request.Type == ModMain.MyMsgBoxType.Login ? error : null);
            if (dialog is not null) {
                if (ReferenceEquals(_directMessage, dialog)) _directMessage = null;
                dialog.Dispose();
                _modalLayer?.Children.Remove(dialog);
            }
            Logger.Error(error, "打开弹窗失败", LogBehavior.Toast);
        }
        return true;
    }

    private void RemoveDirectMessage(GlassMessageDialog dialog) {
        if (!ReferenceEquals(_directMessage, dialog)) return;
        _directMessage = null;
        dialog.Dispose();
        _modalLayer?.Children.Remove(dialog);
        RefreshModalState();
        if (dialog.IsDeviceLogin) _owner.ShowWindowToTop();
    }

    internal bool HandleDirectMessageKey(Key key) {
        if (_directMessage is not { } dialog) return false;
        dialog.HandleKey(key);
        return true;
    }

    private void RefreshModalState() {
        if (_disposed || _refreshingModal || _modalEffects is null) return;
        if (_directMessage is null && !_modalEffects.HasActiveMessage) return;
        _refreshingModal = true;
        try {
            object? active = GlassModalState.IsOpen(_directMessage) ? _directMessage : null;
            bool crash = GlassModalEffects.IsCrashReport(active);
            _resizeLayer.IsHitTestVisible = active is null;
            _lastActiveModal = active;
            if (active is not null) {
                AlignModalToBody();
            } else {
                _lastModalClipKey = null;
            }
            _modalEffects.SetMessage(active);
            RefreshCrashBanner(crash);
        } finally { _refreshingModal = false; }
    }

    // The game-crash dialog ("Minecraft 出现错误") gets the playful crash banner above it, between the scrim and the
    // dialog; the dialog moves down to make room. It leaves with the dialog.
    private const double CrashBannerRoom = 190;
    private GlassCrashBanner? _crashBanner;
    private GlassMusicPlayer? _music;
    private GlassFloatingAction? _musicButton;
    private string _musicProgressTrack = "";

    private void RefreshMusicButtonProgress()
    {
        if (_musicButton is not { } button) return;
        string track = _music is { IsMinimised: true, IsReady: true } ? ModMusic.MusicCurrentPath : "";
        double position = ModMusic.MusicProgress;
        double? progress = track.Length > 0 && ModMusic.MusicDuration > TimeSpan.Zero && double.IsFinite(position)
            ? Math.Clamp(position, 0, 1) : null;
        bool playing = progress is not null && ModMusic.MusicState == ModMusic.MusicStates.Play;
        bool reset = !StringComparer.OrdinalIgnoreCase.Equals(track, _musicProgressTrack) || !playing;
        _musicProgressTrack = track;
        button.SetProgress(progress, reset, playing);
    }

    internal void RefreshTaskAction(bool pulse) {
        if (_taskButton is not { } action) return;
        action.RefreshVisibility();
        action.RefreshProgress();
        if (pulse && action.IsShown) action.Ripple();
    }
    internal void RefreshBackToTop() => _backButton?.RefreshVisibility();
    internal void RefreshShutdownAction() => _shutdownButton?.RefreshVisibility();
    internal bool CanGiveUp => _giveUpButton?.IsShown == true;
    internal void PulseGiveUp() => _giveUpButton?.Ripple();
    private GlassAudioVisualizer? _visualizer;
    private PCLLF.Wpf.Motion.SpringMotion? _extraLift;
    private readonly TranslateTransform _extraLiftOffset = new();
    private double _extraLiftTarget = ExtraBaseLift;
    private bool _extraLiftQueued;
    private const double ExtraBaseLift = 38, ExtraGap = 12;

    private void OnMusicOverlaySizeChanged(object sender, SizeChangedEventArgs args) => QueueExtraLift();

    private void QueueExtraLift()
    {
        if (_extraLiftQueued || _disposed) return;
        _extraLiftQueued = true;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            _extraLiftQueued = false;
            UpdateExtraLift();
        }));
    }

    /// <summary>
    /// Keeps the action stack above the player or its track list. The round music button has a fixed slot so
    /// its own appearance animation cannot change the stack's layout.
    /// </summary>
    private void UpdateExtraLift()
    {
        if (_disposed || _extraActions is not { Parent: FrameworkElement layer } actions || _music is null) return;
        double target = ExtraBaseLift;
        if (_musicButton is { IsShown: true } musicButton)
            target = musicButton.View.Height + musicButton.View.Margin.Top + musicButton.View.Margin.Bottom;
        else if (_music.IsDocked && layer.ActualHeight > 0 && View.ActualHeight > 0)
        {
            try
            {
                double obstacleTop = View.TransformToVisual(layer).Transform(new Point(0, View.ActualHeight - View.MusicDock.ActualHeight)).Y;
                if (_music.IsCardOpen && _music.Card.ActualHeight > 0) obstacleTop -= GlassLauncherView.MusicPlaylistGap + _music.Card.ActualHeight;
                target = Math.Max(ExtraBaseLift, layer.ActualHeight - obstacleTop + ExtraGap);
            }
            catch (InvalidOperationException) { }
        }
        if (Math.Abs(target - _extraLiftTarget) < .5) return;
        _extraLiftTarget = target;
        _extraLift ??= new PCLLF.Wpf.Motion.SpringMotion(actions, ExtraBaseLift, value =>
        {
            _extraLiftOffset.Y = ExtraBaseLift - value;
            UpdateToastPlacement();
        }, new PCLLF.Wpf.Motion.SpringParameters(.42, .84)) { MaxFrameSeconds = 1 / 30d };
        _extraLift.Retarget(target);
    }

    private void OnMusicOutsideClick(object sender, MouseButtonEventArgs args)
    {
        if (_music is null || args.OriginalSource is not DependencyObject source) return;
        if (Within(source, View.MusicDock) || Within(source, _music.Card) || _musicButton is { } round && Within(source, round.View)) return;
        _music.Dismiss();

        static bool Within(DependencyObject node, DependencyObject container)
        {
            for (DependencyObject? current = node; current is not null;
                 current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (ReferenceEquals(current, container)) return true;
            return false;
        }
    }

    private void RefreshCrashBanner(bool crash) {
        if (crash && _crashBanner is null) {
            _crashBanner = new GlassCrashBanner { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 720, Height = CrashBannerRoom - 26 };
            Panel.SetZIndex(_crashBanner, 28);
            _root.Children.Add(_crashBanner);
            _lastModalClipKey = null;
            AlignModalToBody();
            _crashBanner.Play();
        } else if (!crash && _crashBanner is { } banner) {
            _crashBanner = null;
            banner.Dismiss(() => _root.Children.Remove(banner));
            AlignModalToBody();
        }
    }
    // Dialog and scrim occupy the main body only, so neither crosses the transparent gap beside the icon rail.
    private void AlignModalToBody() {
        if (View.FindName("BodyFrame") is not FrameworkElement body || !body.IsLoaded || _modalView is null) return;
        Rect bounds;
        try { bounds = body.TransformToAncestor(_root).TransformBounds(new Rect(body.RenderSize)); }
        catch (InvalidOperationException) { return; }
        var margin = new Thickness(bounds.Left, bounds.Top, Math.Max(0, _root.ActualWidth - bounds.Right), Math.Max(0, _root.ActualHeight - bounds.Bottom));
        if (_modalScrim.Margin != margin) _modalScrim.Margin = margin;
        Thickness dialogMargin = margin;
        if (_crashBanner is not null) {
            double bannerHeight = _crashBanner.Height, gap = 10;
            double bannerRoom = bannerHeight + gap + 12;
            // Reserve the banner's space independently of the card's measured size. A long report
            // otherwise alternates between filling the current inset and forcing a different one.
            dialogMargin = new Thickness(margin.Left, margin.Top + bannerRoom, margin.Right, margin.Bottom);
            double cardHeight = DialogCardHeight();
            double cardTop = bannerRoom + Math.Max(0, (bounds.Height - bannerRoom - cardHeight) / 2);
            double bannerTop = bounds.Top + cardTop - bannerHeight - gap;
            var bannerMargin = new Thickness(margin.Left + 32, bannerTop, margin.Right + 32, 0);
            if (_crashBanner.Margin != bannerMargin) _crashBanner.Margin = bannerMargin;
        }
        if (_modalView.Margin != dialogMargin) _modalView.Margin = dialogMargin;
        if (_modalScrim.CornerRadius != new CornerRadius(12)) _modalScrim.CornerRadius = new CornerRadius(12);
        if (View.FindName("WindowControlsSurface") is FrameworkElement controls && controls.ActualWidth > 0 && controls.ActualHeight > 0) {
            Rect localBody = new(0, 0, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height));
            Rect controlsInBody = controls.TransformToAncestor(_root).TransformBounds(new Rect(controls.RenderSize));
            controlsInBody.Offset(-bounds.Left, -bounds.Top);
            if (_lastModalClipKey is { HasControls: true } cached && SameRect(cached.Body, localBody) && SameRect(cached.Controls, controlsInBody)) return;
            _lastModalClipKey = (localBody, controlsInBody, true);
            var cut = Geometry.Combine(
                new RectangleGeometry(localBody, 12, 12),
                new RectangleGeometry(controlsInBody, 12, 12), GeometryCombineMode.Exclude, null, .03, ToleranceType.Absolute);
            cut.Freeze();
            _modalScrim.Clip = cut;
        } else {
            if (_lastModalClipKey is { HasControls: false }) return;
            _lastModalClipKey = (Rect.Empty, Rect.Empty, false);
            _modalScrim.Clip = null;
        }
    }
    // Height of the dialog card inside the modal projection (its frosted sheet), 0 before it has been laid out.
    private double DialogCardHeight() {
        if (_modalView is null) return 0;
        var pending = new Queue<DependencyObject>();
        pending.Enqueue(_modalView);
        while (pending.Count > 0) {
            DependencyObject item = pending.Dequeue();
            if (item is GlassSurface { ActualHeight: > 0 } card && !ReferenceEquals(item, _modalView)) return card.ActualHeight;
            int count = VisualTreeHelper.GetChildrenCount(item);
            for (int index = 0; index < count; index++) pending.Enqueue(VisualTreeHelper.GetChild(item, index));
        }
        return 0;
    }
    private static bool SameRect(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.05 && Math.Abs(a.Y - b.Y) < 0.05 &&
        Math.Abs(a.Width - b.Width) < 0.05 && Math.Abs(a.Height - b.Height) < 0.05;
    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _onboarding?.Dispose();
        _wallpaperImage = null;
        _systemWallpaper = null;
        ClearSystemWallpaper();
        GlassCommandChrome.SetToolTipScrollTracking(_root, false);
        _visualizer?.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
        _music?.CloseCard(immediate: true);
        _owner.PreviewMouseDown -= OnMusicOutsideClick;
        _modalView?.RemoveHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnModalAction));
        _modalEffects?.Dispose();
        if (_backdrop is not null) {
            _backdrop.StatusChanged -= OnBackdropChanged;
            _backdrop.DiagnosticChanged -= OnBackdropDiagnosticChanged;
            _backdrop.Dispose();
        }
        _windowRegion?.Dispose();
        _refreshTimer.Stop(); _refreshTimer.Tick -= OnRefreshTick;
        if (_appToolTipResources is { } resources) {
            if (_hadOriginalAppToolTip) resources[typeof(ToolTip)] = _originalAppToolTip;
            else resources.Remove(typeof(ToolTip));
        }
        _homePage?.Dispose();
        foreach (GlassResourceBrowserPage browser in _downloadBrowsers.Values) browser.Dispose();
        _favoritesBrowser?.Dispose();
        foreach (GlassResourceDetailPage details in _resourceDetails.Values) details.Dispose();
        _instanceSelection?.Dispose();
        foreach (GlassLocalResourcesPage page in _localResources.Values) page.Dispose();
        _help?.Dispose();
        _schematicManager?.Dispose();
        _javaCatalogue?.Dispose();
        _instanceJava?.Leave();
        CloseMultiplayer();
        _updatePage?.Dispose();
        _personalizationPage?.Dispose();
        _directMessage?.Dispose();
        _directMessage = null;
        _accountWorkspace?.Dispose();
        foreach (var action in _extraButtons) action.Dispose();
        _extraButtons.Clear();
        _extraLift?.Dispose();
        if (_extraActions is { } actions) actions.SizeChanged -= OnToastObstacleSizeChanged;
        if (_musicButton is { } musicButton) musicButton.View.SizeChanged -= OnToastObstacleSizeChanged;
        if (_music is { } music) music.Card.SizeChanged -= OnMusicOverlaySizeChanged;
        View.MusicDock.SizeChanged -= OnMusicOverlaySizeChanged;
        if (_toasts is { } toasts) { toasts.SizeChanged -= OnToastObstacleSizeChanged; toasts.Dispose(); }
        _runtime?.Dispose();
        if (_runtime is not null) _runtime.AccountRequested -= OnAccountRequested;
        View.ThemeToggleRequested -= OnThemeToggle;
        View.MinimizeRequested -= OnMinimize; View.CloseRequested -= OnClose;
        View.DragRequested -= OnDrag;
        View.RegionsChanged -= OnRegionsChanged;
        View.WorkspaceSurface.MouseWheel -= OnWorkspaceGutterWheel;
        _owner.StateChanged -= OnWindowStateChanged;
        _owner.IsVisibleChanged -= OnWindowVisibilityChanged;
        _owner.LocationChanged -= OnWindowLocationChanged;
        _owner.DpiChanged -= OnWindowDpiChanged;
        if (_workAreaCheck?.Status == DispatcherOperationStatus.Pending) _workAreaCheck.Abort();
        _workAreaCheck = null;
        GlassVideoWallpaper.Stop();
        GlassVideoWallpaper.SetFrozen(false);
        // Performance mode belongs to this workbench window; the next one applies the setting again when it attaches.
        if (_performance) { PCLLF.Wpf.Motion.MotionPreferences.Suppressed = false; GlassPerformance.Enabled = false; }
        if (_startupPreload) GlassStartupPreload.Cancel();
        _backdropPresence?.Dispose();
        View.Dispose();
        _owner.Loaded -= OnLoaded; _owner.SizeChanged -= OnSizeChanged;
        _owner.Closed -= OnClosed; _owner.Activated -= OnActivated;
    }
}
