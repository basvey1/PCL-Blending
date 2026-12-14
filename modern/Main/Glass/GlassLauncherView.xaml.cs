// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using ThemeTransition = PCL.ThemeTransition;
using GlassMusicSurface = PCL.GlassMusicSurface;
using GlassSidebarPalette = PCL.GlassSidebarPalette;

namespace PCLLF.Wpf.Glass;

/// <summary>Native visual shell; all launcher operations are supplied by its owner.</summary>
public partial class GlassLauncherView : UserControl, IDisposable
{
    internal static readonly DependencyProperty PreventWindowDragProperty = DependencyProperty.RegisterAttached(
        "PreventWindowDrag", typeof(bool), typeof(GlassLauncherView), new PropertyMetadata(false));

    public const double RailCollapsedWidth = 64;
    public const double RailExpandedWidth = 168;
    public const double RailExpandDelta = RailExpandedWidth - RailCollapsedWidth;
    public const double RailOvershootHeadroom = 12;

    private readonly SpringMotion _expansionMotion;
    private readonly SpringMotion _railMotion;
    private readonly SpringMotion _railExpandMotion;
    private readonly SpringMotion _navigationMotion;
    private readonly SpringMotion _navSelectionFade;
    private readonly SpringMotion _sidebarSelectionMotion;
    private bool _sidebarSelectionVisible;
    // Sidebar selection: a slightly underdamped spring so the overlay settles softly on the new row.
    private static readonly SpringParameters SelectionSpring = new(.3, .82);
    // Floating left rail expansion: fast iOS-style underdamped spring (response 0.25 s, damping 0.84).
    // iOS-like sheet spring: a 0.4 s response with damping 0.78 gives the rail weight and a small, soft overshoot.
    private static readonly SpringParameters RailExpandSpring = new(.4, .78);
    // Page changes: a soft, slightly underdamped spring so the incoming page rises and settles rather than snapping.
    internal static readonly SpringParameters PageSpring = new(.46, .86);
    // Pages enter from the direction of travel through the navigation order (down the list: from below).
    internal const double PageRise = 22;
    internal const double PageExitTravel = 16;
    internal const double PageExitScale = .94;
    private const double PageExitEnd = .68;
    private const double PageEntryDelay = .34;
    private const double PageEntryFadeEnd = .86;
    internal const double TransitionFrameCap = 1 / 40d;
    // When the section changes, the original pages swap a moment later; titles wait for them so a new title never
    // sits over the previous section's content. The fallback releases them if nothing arrives.
    private bool _titlesPending;
    private DispatcherTimer _titleFallback;
    private double _pageDirection = 1;
    private string _sidebarSignature = string.Empty;
    private int _sidebarSelectedIndex = -1;
    private static readonly int[] NavigationOrder = { 0, 1, 10, 2, 3, 4 };
    private readonly Dictionary<Button, SpringMotion> _navigationHoverMotions = new();
    private readonly SpringMotion _accountMotion;
    private readonly SpringMotion _homeMotion;
    private readonly SpringMotion _pageMotion;
    private readonly SpringMotion _titleMotion;
    private readonly SpringMotion _optionsMotion;
    private GlassLauncherViewState _state = new();
    private bool _stateApplied, _stateSnapMotion;
    private bool _updatingState;
    private bool _expanded;
    private bool _railExpanded;
    private readonly RectangleGeometry _railReveal = new();
    private readonly TextBlock[] _railLabels;
    private readonly (FrameworkElement Element, RectangleGeometry Clip)[] _railButtonClips;
    private double _railVisibleWidth = RailCollapsedWidth;
    private bool _railSliding;
    private bool _railPaintedExpanded;
    private bool _lastRailAnimating;
    private double _leftExpansionAllowance;
    private bool _railExpansionAvailable = true;
    private bool _hasSidebar;
    private bool _accountOpen;
    private bool _layoutPending;
    private bool _disposed;
    private bool _keyboardInteraction;
    private double _homeProgress = 1;
    private PageSlot _currentPage, _alternatePage;
    private PagePose _entryStart, _exitStart;
    private double _entryDelay, _transitionDirection;
    private bool _awaitingPageContent;
    private ImageSource _fallbackInstanceIcon;
    private bool _homeTextShadowEnabled;
    private IReadOnlyList<GlassWindowRegion> _lastRegions = Array.Empty<GlassWindowRegion>();
    private FrameworkElement _surfaceMaskHost;
    private SolidColorBrush _wallpaperBaseBrush, _materialFallbackBrush;
    private bool _blendPalette;
    private readonly RectangleGeometry _bodyContentClip = new();
    private readonly RectangleGeometry _controlsWallpaperClip = new();
    private (Rect Body, Rect Cutout, double BodyRadius, double CutoutRadius, Rect Dock)? _lastBodyClipKey;
    // The body's notch under the window buttons (BodyFrame coordinates); the splash cuts it too, so the buttons' own
    // frosted slice looks the same during the splash and after it (no jump when the normal clip takes over).
    private (Rect Rect, double Radius)? _controlsCutout;
    private (bool DarkText, bool Wallpaper, bool Desktop, bool SystemWallpaper, bool AlphaFallback, bool RailTranslucent, double Density, bool HighContrast, bool IsHome)? _lastPalette;

    public event EventHandler StartRequested;
    public event EventHandler CancelRequested;
    public event EventHandler SelectInstanceRequested;
    public event EventHandler InstanceSettingsRequested;
    public event EventHandler AccountRequested;
    public event EventHandler ThemeToggleRequested;
    public event EventHandler MinimizeRequested;
    private TranslateTransform _aprilPosition;
    private ScaleTransform _aprilScale;
    internal Button AprilLaunchButton => LaunchButton;
    internal TranslateTransform AprilPosition { get { EnsureAprilTransform(); return _aprilPosition; } }
    internal ScaleTransform AprilScale { get { EnsureAprilTransform(); return _aprilScale; } }

    private void EnsureAprilTransform()
    {
        if (_aprilPosition is not null) return;
        _aprilPosition = new TranslateTransform();
        _aprilScale = new ScaleTransform(1, 1);
        LaunchButton.RenderTransformOrigin = new Point(.5, .5);
        LaunchButton.RenderTransform = new TransformGroup { Children = { _aprilScale, _aprilPosition } };
    }

    public event EventHandler CloseRequested;
    public event EventHandler RecentWorldRequested;
    public event EventHandler BackRequested;
    public event EventHandler DragRequested;
    public event EventHandler RegionsChanged;
    public event Action<bool> DependencyCheckChanged;
    public event Action<bool> AutoFillChanged;
    public event Action<bool> ShowLaunchLogChanged;
    public event Action<int> NavigationRequested;
    internal event Action<UIElement> PageContentReleased;

    public ContentControl PageContentHost => _currentPage.Host;
    public bool IsRailExpanded => _railExpanded;
    public bool IsRailAnimating => _railExpandMotion.IsRunning;
    public double LeftExpansionAllowance => _leftExpansionAllowance;
    private const double CompactWorkspaceWidth = 900, StandardWorkspaceWidth = 960;
    private bool IsCompactViewport => ActualWidth - _leftExpansionAllowance < StandardWorkspaceWidth;
    private double WorkspaceWidthProgress => ActualWidth <= 0 ? 1 : Math.Clamp(
        (ActualWidth - _leftExpansionAllowance - CompactWorkspaceWidth) / (StandardWorkspaceWidth - CompactWorkspaceWidth), 0, 1);
    internal const double FloatingActionRightInset = 24;
    private double WorkspaceInset => 16 + 8 * WorkspaceWidthProgress;
    /// <summary>True while a page transition, rail expansion or entrance cascade is playing; owners can defer heavy refreshes.</summary>
    public bool IsTransitioning => _pageMotion.IsRunning || _homeMotion.IsRunning || _railExpandMotion.IsRunning ||
        _sidebarLeaving || _sidebarFlipMotion?.IsRunning == true || _columnMotion?.IsRunning == true ||
        _workspaceMotion?.IsRunning == true || StaggeredEntrance.IsPlaying;
    /// <summary>True between a section change and the arrival of that section's page; the current page should stay as displayed.</summary>
    public bool IsAwaitingSection => _titlesPending;
    internal bool IsAwaitingPageContent => _awaitingPageContent;
    public Geometry SurfaceClip => FrameClip;
    public Brush SurfaceOpacityMask => FrameMask;

    public void SetLeftExpansionAllowance(double allowance)
    {
        double clamped = Math.Max(0, allowance);
        if (Math.Abs(_leftExpansionAllowance - clamped) < .01) return;
        _leftExpansionAllowance = clamped;
        NavigationColumn.Width = clamped > 0 ? new GridLength(RailCollapsedWidth + clamped) : GridLength.Auto;
        ApplyRailExpansion(_railExpandMotion.Value);
        AccountPopover.Margin = new Thickness(84 + clamped, 0, 0, 16);
        UpdateWorkspaceSize();
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    internal void SetRailExpansionAvailable(bool available)
    {
        if (_railExpansionAvailable == available) return;
        _railExpansionAvailable = available;
        RailToggleButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available) SetRailExpanded(false, immediate: true);
    }

    public void SetRailExpanded(bool expanded, bool immediate = false)
    {
        if (expanded && !_railExpansionAvailable) return;
        if (_railExpanded == expanded && !immediate) return;
        _railExpanded = expanded;
        string actionText = expanded ? "收起导航栏" : "展开导航栏";
        RailToggleButton.ToolTip = actionText;
        AutomationProperties.SetName(RailToggleButton, actionText);
        UpdateRailToolTips();
        _railExpandMotion.Retarget(expanded ? 1 : 0, immediate || ShouldSnapMotion);
        NotifyRegionsChanged();
    }

    private void UpdateRailToolTips()
    {
        bool showTips = !_railExpanded;
        foreach (Button button in new[] { NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther, RailToggleButton, AccountButton })
            ToolTipService.SetIsEnabled(button, showTips);
    }

    public void SetSurfaceMaskHost(FrameworkElement host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_surfaceMaskHost != null && !ReferenceEquals(_surfaceMaskHost, host))
        {
            if (_depthActive) _surfaceMaskHost.Opacity = 1;
            _surfaceMaskHost.OpacityMask = null;
            if (_materialFallbackBrush is not null)
            {
                _surfaceMaskHost.ClearValue(GlassMaterial.FallbackBrushProperty);
                _surfaceMaskHost.ClearValue(GlassMaterial.FallbackColorProperty);
            }
        }
        _surfaceMaskHost = host;
        if (_depthActive) host.Opacity = Math.Clamp(_depth[0] / .3, 0, 1);
        host.OpacityMask = FrameMask;
        if (ThemeTransition.PaletteTarget(_materialFallbackBrush) is Color color) SetMaterialFallback(color);
        UpdateWallpaperClip();
    }

    public GlassLauncherView()
    {
        InitializeComponent();
        _railLabels = [RailBrandText, NavLaunchText, NavDownloadText, NavFavoritesText, NavLinkText,
            NavSettingsText, NavOtherText, RailToggleText, AccountNameText];
        foreach (var label in _railLabels) label.RenderTransform = new TranslateTransform();
        // Only what lives inside the rail is laid out at full width and revealed while it slides. The account card is
        // its own surface, always sized to the visible width, so clipping it here would hide the avatar.
        FrameworkElement[] targets = [NavSelectionPresentation, NavLaunch, NavDownload, NavFavorites, NavLink,
            NavSettings, NavOther, RailToggleButton];
        _railButtonClips = targets.Select(element => (element, new RectangleGeometry { RadiusX = 8, RadiusY = 8 })).ToArray();
        InitializeAmbient();
        InitializeAccountCard();
#if !OFFICIAL_RELEASE
        DevelopmentBaseline.Text = "基线版本 " + global::PCL.ModBase.ReleaseBaselineVersion;
        var stamp = typeof(GlassLauncherView).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "PCL.DevelopmentBuildUtc")?.Value;
        if (DateTimeOffset.TryParseExact(stamp, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var built))
            DevelopmentBuildTime.Text = "构建于 " + built.ToLocalTime().ToString("yyyy.MM.dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        DevelopmentMark.Visibility = Visibility.Visible;
#endif
        SecondarySurface.RenderTransform = new TransformGroup { Children = { _secondaryWidthScale, _sidebarFlipOffset, _secondaryShift } };
        SecondaryContent.RenderTransformOrigin = new Point(.5, .42);
        SecondaryContent.RenderTransform = new TransformGroup { Children = { _secondaryContentUnstretch, _sidebarFlipScale } };
        AccountSideSurface.RenderTransform = new TransformGroup { Children = { _secondaryWidthScale, AccountSideTranslation } };
        AccountSideHost.RenderTransform = _accountContentUnstretch;
        MainColumn.RenderTransform = _mainColumnWidthOffset;
        SidebarScroller.Style = (Style)global::PCL.GlassPageResources.GetSharedResources()["GlassPresentationScrollViewer"];
        SidebarScroller.SetResourceReference(Control.ForegroundProperty, "GlassSecondaryTextBrush");
        _surfaceMaskHost = MainSurface;
        _expansionMotion = new SpringMotion(this, 0, ApplyExpansion, MotionTokens.Spatial);
        _railMotion = new SpringMotion(this, 0, ApplyRail, MotionTokens.Spatial);
        _railExpandMotion = new SpringMotion(this, 0, ApplyRailExpansion, RailExpandSpring);
        _navigationMotion = new SpringMotion(this, 0, value => NavigationTranslation.Y = value, MotionTokens.Reveal);
        _navSelectionFade = new SpringMotion(this, 1, value => NavSelection.Opacity = Math.Clamp(value, 0, 1), MotionTokens.Reveal);
        _sidebarSelectionMotion = new SpringMotion(this, 0, value => SidebarSelectionTranslation.Y = value, SelectionSpring);
        // The sidebar list fades out softly at its top and bottom edges while it can scroll, like the page content.
        SideRail.Child = null;
        SideRail.Child = new ScrollEdgeFade(SidebarScroller, 36, 36);
        // Transitions pause rather than skip when the UI thread stalls (page construction, list loading).
        _sidebarSelectionMotion.MaxFrameSeconds = TransitionFrameCap;
        _accountMotion = new SpringMotion(this, 0, ApplyAccountPopover, MotionTokens.Reveal);
        _homeMotion = new SpringMotion(this, 1, ApplyHomeTransition, MotionTokens.Reveal);
        _currentPage = new PageSlot(PageContent);
        _alternatePage = new PageSlot(AlternatePageContent);
        _pageMotion = new SpringMotion(this, 1, ApplyPageTransition, PageSpring) { MaxFrameSeconds = TransitionFrameCap };
        _titleMotion = new SpringMotion(this, 0, ApplyTitleTransition, MotionTokens.Reveal);
        _optionsMotion = new SpringMotion(this, 1, ApplyOptionsAvailability, MotionTokens.Reveal);
        Loaded += OnLoaded;
        // Start the splash in the same pass the view loads (after OnLoaded has the logo), so the first frame the window
        // shows is already the splash; if layout is not ready yet, try again right after it.
        Loaded += (_, _) =>
        {
            StartSplash();
            if (_splashRequested) Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                StartSplash();
                if (_splashRequested) AbortSplash();
            }));
        };
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnViewIsVisibleChanged;
        SizeChanged += OnSizeChanged;
        MainSurface.SizeChanged += OnSurfaceGeometryChanged;
        NavigationSurface.SizeChanged += OnRailSizeChanged;
        AccountCardSurface.SizeChanged += OnRailSizeChanged;
        BodyFrame.SizeChanged += OnSurfaceGeometryChanged;
        BodyContentRoot.SizeChanged += OnSurfaceGeometryChanged;
        AuxiliaryCards.SizeChanged += OnLaunchCardSizeChanged;
        PrimaryCard.SizeChanged += OnLaunchCardSizeChanged;
        WindowControlsSurface.SizeChanged += OnSurfaceGeometryChanged;
        WindowControlsWallpaperFrost.SizeChanged += OnSurfaceGeometryChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnPreviewMouseDown;
        UpdateRailToolTips();
        ApplySidebarLayout();
        SetState(_state);
    }

    public void SetState(GlassLauncherViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        bool snapMotion = state.ReduceMotion || !IsLoaded || _keyboardInteraction;
        if (_stateApplied && _state == state && _stateSnapMotion == snapMotion &&
            DependencyCheckBox.IsChecked == state.DependencyCheckEnabled && AutoFillCheckBox.IsChecked == state.AutoFillEnabled &&
            LaunchLogCheckBox.IsChecked == state.ShowLaunchLog)
        {
            ApplyPalette(state.UseDarkText);
            return;
        }
        bool identityChanged = !_stateApplied || state.AccountName != _state.AccountName || state.AccountMethod != _state.AccountMethod ||
            state.AccountPictureKey != _state.AccountPictureKey || state.AccountUuid != _state.AccountUuid;
        bool avatarChanged = identityChanged || !ReferenceEquals(state.AccountAvatar, _state.AccountAvatar);
        bool launchChanged = !_stateApplied || state.IsLaunching != _state.IsLaunching;
        _stateApplied = true;
        _stateSnapMotion = snapMotion;
        bool optionsAvailabilityChanged = _state.LaunchOptionsAvailable != state.LaunchOptionsAvailable;
        bool homeChanged = _state.IsHome != state.IsHome;
        bool navigationChanged = _state.SelectedNavigationId != state.SelectedNavigationId;
        bool titleChanged = _state.CanGoBack != state.CanGoBack;
        bool layoutDirty = homeChanged || navigationChanged ||
            _state.IsLaunching != state.IsLaunching ||
            _state.HasInstance != state.HasInstance ||
            _state.LaunchOptionsAvailable != state.LaunchOptionsAvailable ||
            _state.RecentWorldAvailable != state.RecentWorldAvailable ||
            _state.ReduceMotion != state.ReduceMotion ||
            string.IsNullOrWhiteSpace(_state.LaunchStatus) != string.IsNullOrWhiteSpace(state.LaunchStatus) ||
            string.IsNullOrWhiteSpace(_state.InstanceDescription) != string.IsNullOrWhiteSpace(state.InstanceDescription);
        if (navigationChanged && _workspaceOpen)
            SetAccountWorkspaceOpen(false);
        if (navigationChanged && !state.IsHome && !_state.IsHome && !ShouldSnapMotion)
            HoldTitles();
        if (navigationChanged)
            _pageDirection = Array.IndexOf(NavigationOrder, state.SelectedNavigationId) >= Array.IndexOf(NavigationOrder, _state.SelectedNavigationId) ? 1 : -1;
        _state = state;
        if (homeChanged && ActualWidth > 0)
        {
            SetSecondaryColumnWidth(SecondaryWidth(state.IsHome || _workspaceOpen), animate: !ShouldSnapMotion);
        }
        _updatingState = true;
        try
        {
            if (homeChanged)
                _homeMotion.Retarget(state.IsHome ? 1 : 0, ShouldSnapMotion);
            bool sidebarChanged = navigationChanged || homeChanged;
            if (sidebarChanged)
                _pendingSidebarRows = _pendingSidebarCustom = _pendingSidebarProgress = null;
            if (sidebarChanged || ShouldSnapMotion && (_sidebarLeaving || _sidebarFlipMotion?.IsRunning == true))
                StartSidebarFlip();
            if (titleChanged) _titleMotion.Retarget(state.CanGoBack ? 1 : 0, ShouldSnapMotion);
            ApplyHomeTransition(_homeMotion.Value);
            ApplyTitleTransition(_titleMotion.Value);
            if (!_titlesPending || state.IsHome) ApplyTitles();
            string accountName = string.IsNullOrWhiteSpace(state.AccountName) ? "未登录" : state.AccountName;
            string method = state.AccountMethod ?? string.Empty;
            if (identityChanged)
            {
                BeginAccountCardShuffle();
                ShowAccountLabel(accountName, method);
                RefreshAccountCardPicture(accountName, state.AccountPictureKey, state.AccountUuid);
                AccountButton.ToolTip = method.Length == 0 ? accountName : accountName + "\n" + method;
                AutomationProperties.SetName(AccountButton, "当前账户：" + accountName + (method.Length == 0 ? "" : "，" + method));
            }
            if (avatarChanged)
            {
                AccountAvatarImage.Source = state.AccountAvatar;
                AccountFallbackGlyph.Visibility = state.AccountAvatar is null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (avatarChanged || launchChanged) ShowHomeIdentity(accountName, method, state.AccountAvatar, state.IsLaunching);

            InstanceImage.Source = state.InstanceIcon ?? GetFallbackInstanceIcon();
            InstanceImage.Visibility = Visibility.Visible;
            InstanceNameText.Text = string.IsNullOrWhiteSpace(state.InstanceName) ? "选择实例" : state.InstanceName;
            InstanceNameText.ToolTip = InstanceNameText.Text;
            InstanceDescriptionText.Text = state.InstanceDescription ?? string.Empty;
            InstanceDescriptionText.Visibility = state.IsLaunching || string.IsNullOrWhiteSpace(state.InstanceDescription) ? Visibility.Collapsed : Visibility.Visible;
            InstanceSettingsButton.IsEnabled = state.HasInstance && !state.IsLaunching;
            SelectInstanceButton.IsEnabled = !state.IsLaunching;
            LaunchButton.IsEnabled = state.IsLaunching || state.CanLaunch;
            LaunchButtonText.Text = state.IsLaunching ? "取消启动" : string.IsNullOrWhiteSpace(state.LaunchText) ? "启动游戏" : state.LaunchText;
            LaunchGlyph.Data = state.IsLaunching ? StopGlyph : (Geometry)Resources["IconPlay"];
            AutomationProperties.SetName(LaunchButton, LaunchButtonText.Text);
            ApplyLaunchProgress();
            ExpandButton.IsEnabled = state.LaunchOptionsAvailable;
            // Recomputed on every state change: it used to update only when option availability animated, so leaving and
            // re-entering the home page could keep the plus non-interactive although it was shown as available.
            ExpandButtonContainer.IsHitTestVisible = state.IsHome && state.LaunchOptionsAvailable;
            if (optionsAvailabilityChanged)
            {
                _expansionMotion.Retarget(_expanded && state.LaunchOptionsAvailable ? 1 : 0, ShouldSnapMotion);
                _optionsMotion.Retarget(state.LaunchOptionsAvailable ? 1 : 0, ShouldSnapMotion);
            }

            ToggleFeedback.SetReduceMotion(DependencyCheckBox, state.ReduceMotion);
            ToggleFeedback.SetReduceMotion(AutoFillCheckBox, state.ReduceMotion);
            ToggleFeedback.SetReduceMotion(LaunchLogCheckBox, state.ReduceMotion);
            DependencyCheckBox.IsChecked = state.DependencyCheckEnabled;
            AutoFillCheckBox.IsChecked = state.AutoFillEnabled;
            LaunchLogCheckBox.IsChecked = state.ShowLaunchLog;
            RecentWorldButton.Visibility = state.RecentWorldAvailable ? Visibility.Visible : Visibility.Collapsed;
            RecentWorldButton.IsEnabled = state.RecentWorldAvailable && state.CanLaunch && !state.IsLaunching;
            // Without a recent world the row simply disappears instead of showing an empty placeholder under the launch button.
            NoRecentWorldText.Visibility = Visibility.Collapsed;
            RecentWorldCard.Visibility = state.RecentWorldAvailable ? Visibility.Visible : Visibility.Collapsed;
            RecentWorldButton.ToolTip = string.IsNullOrWhiteSpace(state.RecentWorldDetail) ? "继续游玩" : state.RecentWorldDetail;
            RecentWorldNameText.Text = state.RecentWorldName ?? string.Empty;
            RecentWorldDetailText.Text = string.IsNullOrWhiteSpace(state.RecentWorldDetail) ? "继续游玩" : "继续游玩 · " + state.RecentWorldDetail;
            RecentWorldImage.Source = state.RecentWorldIcon;
            WorldFallbackGlyph.Visibility = state.RecentWorldIcon is null ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(RecentWorldButton, "继续游玩：" + (state.RecentWorldName ?? string.Empty));
            ApplyPalette(state.UseDarkText);
            WorkspaceHint.Text = "页面选项";
            SetSelectedNavigation(ShouldSnapMotion);
            if (ShouldSnapMotion)
            {
                _expansionMotion.Snap(_expanded && state.LaunchOptionsAvailable ? 1 : 0);
                _railMotion.Snap(_hasSidebar ? 1 : 0);
                _accountMotion.Snap(_accountOpen ? 1 : 0);
                _homeMotion.Snap(state.IsHome ? 1 : 0);
                if (_columnMotion is { IsRunning: true } widthMotion) widthMotion.Snap(_columnTarget);
                _titleMotion.Snap(state.CanGoBack ? 1 : 0);
                _optionsMotion.Snap(state.LaunchOptionsAvailable ? 1 : 0);
                _pageMotion.Snap(1);
            }
        }
        finally
        {
            _updatingState = false;
        }
        if (layoutDirty) ScheduleLayout();
    }

    internal bool ShowsLaunchProgress => _state.IsHome && _state.IsLaunching;

    internal void UpdateLaunchProgress(double? progress, string stage)
    {
        if (!ShowsLaunchProgress || _state.LaunchProgress == progress && _state.LaunchStatus == stage) return;
        bool layoutChanged = string.IsNullOrWhiteSpace(stage) != string.IsNullOrWhiteSpace(_state.LaunchStatus);
        _state = _state with { LaunchProgress = progress, LaunchStatus = stage };
        ApplyLaunchProgress();
        if (layoutChanged) ScheduleLayout();
    }

    private LinearGradientBrush _launchFill;
    private void ApplyLaunchProgress()
    {
        string stage = _state.LaunchStatus ?? string.Empty;
        LaunchStatusText.Text = stage;
        LaunchStatusText.Visibility = _state.IsLaunching && !string.IsNullOrWhiteSpace(stage) ? Visibility.Visible : Visibility.Collapsed;
        if (ShowsLaunchProgress) EnsureLaunchTide();
        _launchTide?.Update(ShowsLaunchProgress, _state.LaunchProgress, string.IsNullOrWhiteSpace(stage) ? "正在启动游戏" : stage);
        LaunchProgressBar.Visibility = Visibility.Collapsed;
        double progress = Math.Clamp(_state.LaunchProgress ?? 0, 0, 1);
        LaunchProgressBar.Value = progress;
        if (!_state.IsLaunching || !_state.LaunchProgress.HasValue || TryFindResource("GlassAccentBrush") is not SolidColorBrush accent)
        {
            LaunchButton.ClearValue(BackgroundProperty);
            return;
        }
        if (_launchFill is null || _launchFill.IsFrozen || _launchFill.GradientStops[0].Color != accent.Color)
        {
            Color dim = Color.FromArgb((byte)(accent.Color.A * .55), accent.Color.R, accent.Color.G, accent.Color.B);
            _launchFill = new LinearGradientBrush(new GradientStopCollection {
                new(accent.Color, 0), new(accent.Color, progress), new(dim, progress), new(dim, 1)
            }, new Point(0, .5), new Point(1, .5));
        }
        _launchFill.GradientStops[1].Offset = _launchFill.GradientStops[2].Offset = progress;
        if (!ReferenceEquals(LaunchButton.Background, _launchFill)) LaunchButton.Background = _launchFill;
    }

    private void ApplyTitles()
    {
        string title = _state.IsHome ? string.Empty : (string.IsNullOrWhiteSpace(_state.PageTitle) ? NavigationTitle(_state.SelectedNavigationId) : _state.PageTitle);
        if (PageTitleText.Text != title) ChangePageTitle(title);
        UpdateHeaderLayout();
    }

    private void ApplySidebarLayout()
    {
        bool home = _shownSidebar.Home;
        SecondaryTitleText.Text = home ? "主页" : NavigationTitle(_shownSidebar.Page);
        SecondaryTitleText.FontSize = home ? 24 : 20;
        // On the home page the player stands in for the title: their head, name and how they sign in.
        HomeIdentity.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SecondaryTitleText.Visibility = home ? Visibility.Hidden : Visibility.Visible;
        Visibility homeVisibility = home ? Visibility.Visible : Visibility.Hidden;
        PrimaryCard.Visibility = SelectInstanceButton.Visibility = InstanceSettingsButton.Visibility = ExpandButtonContainer.Visibility = homeVisibility;
        PrimaryCard.IsHitTestVisible = home;
        SecondaryContent.RowDefinitions[2].Height = new GridLength(home ? 52 : 12);
        ApplyExpansion(_expansionMotion.Value);
        ApplyRail(_railMotion.Value);
        WorkspaceHint.Visibility = home || _hasSidebar ? Visibility.Hidden : Visibility.Visible;
        SideRail.IsHitTestVisible = _hasSidebar && !home;
    }

    // The outgoing title rises and fades out on a ghost copy while the new one rises in from below.
    private TextBlock _titleGhost;
    private readonly TranslateTransform _titleIn = new(), _titleOut = new();
    private SpringMotion _titleSwapMotion;
    private void ChangePageTitle(string title)
    {
        string previous = PageTitleText.Text;
        PageTitleText.Text = title;
        if (ShouldSnapMotion || string.IsNullOrEmpty(previous) && string.IsNullOrEmpty(title)) { _titleSwapMotion?.Snap(1); return; }
        if (_titleGhost is null)
        {
            _titleGhost = new TextBlock { Style = PageTitleText.Style, FontFamily = PageTitleText.FontFamily, FontSize = PageTitleText.FontSize, FontWeight = PageTitleText.FontWeight,
                VerticalAlignment = PageTitleText.VerticalAlignment, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false, RenderTransform = _titleOut };
            Grid.SetColumn(_titleGhost, Grid.GetColumn(PageTitleText));
            ((Panel)PageTitleText.Parent).Children.Add(_titleGhost);
            PageTitleText.RenderTransform = _titleIn;
            _titleSwapMotion = new SpringMotion(this, 1, ApplyTitleSwap, new SpringParameters(.32, .9)) { MaxFrameSeconds = TransitionFrameCap };
        }
        _titleGhost.Text = previous;
        _titleSwapMotion.Snap(0);
        _titleSwapMotion.Retarget(1);
    }
    private void ApplyTitleSwap(double value)
    {
        double outgoing = Math.Clamp(value / .45, 0, 1), incoming = Math.Clamp(value, 0, 1);
        if (_titleGhost != null)
        {
            _titleGhost.Opacity = 1 - outgoing;
            _titleOut.Y = -10 * outgoing;
            // Collapsed (not Hidden) once gone: the ghost shares the title's auto-sized cell, and a hidden ghost would
            // keep the frosted title backing at the previous, longer title's width.
            _titleGhost.Visibility = outgoing >= 1 ? Visibility.Collapsed : Visibility.Visible;
        }
        PageTitleText.Opacity = incoming * incoming * (3 - 2 * incoming);
        _titleIn.Y = 12 * (1 - value);
    }

    private void HoldTitles()
    {
        _titlesPending = true;
        _titleFallback ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Normal, (_, _) => ReleaseTitles(), Dispatcher) { IsEnabled = false };
        _titleFallback.Stop();
        _titleFallback.Start();
    }

    private void ReleaseTitles()
    {
        _titleFallback?.Stop();
        if (!_titlesPending) return;
        _titlesPending = false;
        ApplyTitles();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Geometry> FrozenGlyphCache = new(StringComparer.Ordinal);
    private static readonly Geometry StopGlyph = GetCachedGlyph("M5,5 H19 V19 H5 Z");

    private static Geometry GetCachedGlyph(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        return FrozenGlyphCache.GetOrAdd(data, static raw =>
        {
            try
            {
                Geometry parsed = Geometry.Parse(raw);
                if (parsed.Bounds.IsEmpty) return null;
                if (parsed.CanFreeze) parsed.Freeze();
                return parsed;
            }
            catch (FormatException)
            {
                return null;
            }
        });
    }

    internal void BeginPageExit()
    {
        if (_awaitingPageContent || ShouldSnapMotion || PageContentHost.Content is null) return;
        // Keep the current projection mounted so a return can reverse from the pose already on screen.
        _awaitingPageContent = true;
        _currentPage.SetInputEnabled(false);
        _entryStart = _currentPage.Pose;
        _exitStart = _alternatePage.Pose;
        _transitionDirection = _pageDirection;
        _pageMotion.Snap(0);
        _pageMotion.Retarget(1);
    }

    public void SetPageContent(UIElement content)
    {
        if (content is FrameworkElement page) PCL.GlassPageLayout.Attach(page);
        bool restoring = ReferenceEquals(PageContentHost.Content, content);
        if (restoring && !_awaitingPageContent) return;
        double remainingDelay = _awaitingPageContent ? Math.Max(0, PageEntryDelay - _pageMotion.Value) : PageEntryDelay;
        _awaitingPageContent = false;
        ReleaseTitles();
        bool animate = !ShouldSnapMotion && content is not null;
        bool returning = content is not null && ReferenceEquals(_alternatePage.Host.Content, content);
        // If the replacement arrives mid-transition, keep whichever old page the user can still see.
        if (!restoring && (returning || animate && _currentPage.Host.Content is not null &&
            (_alternatePage.Host.Content is null || _currentPage.Pose.Opacity >= _alternatePage.Pose.Opacity)))
            (_currentPage, _alternatePage) = (_alternatePage, _currentPage);

        if (!restoring && !returning)
        {
            ReleasePage(_currentPage);
            _currentPage.Host.Content = content;
            _currentPage.Apply(animate ? new PagePose(0, MotionTokens.RevealScale, PageRise * _pageDirection) : PagePose.Rest);
        }
        Panel.SetZIndex(_currentPage.Host, 1);
        Panel.SetZIndex(_alternatePage.Host, 0);
        _currentPage.Host.Visibility = content is null ? Visibility.Hidden : Visibility.Visible;
        _currentPage.SetInputEnabled(content is not null);
        _alternatePage.SetInputEnabled(false);
        if (_alternatePage.Host.IsKeyboardFocusWithin && content is not null) _currentPage.Host.Focus();

        _entryStart = _currentPage.Pose;
        _exitStart = _alternatePage.Pose;
        _transitionDirection = _pageDirection;
        _entryDelay = !restoring && !returning && _exitStart.Opacity > MotionTokens.VisibilityThreshold && _alternatePage.Host.Content is not null ? remainingDelay : 0;
        if (!animate) { _pageMotion.Snap(1); return; }
        _pageMotion.Snap(0);
        _pageMotion.Retarget(1);
    }

    private void ReleasePage(PageSlot page)
    {
        if (page.Host.Content is not UIElement content) return;
        page.Host.Content = null;
        page.Host.Visibility = Visibility.Hidden;
        page.SetInputEnabled(false);
        PageContentReleased?.Invoke(content);
    }

    private readonly record struct PagePose(double Opacity, double Scale, double Offset)
    {
        internal static readonly PagePose Rest = new(1, 1, 0);
    }

    private sealed class PageSlot
    {
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _offset = new();
        internal ContentControl Host { get; }
        internal PagePose Pose { get; private set; } = PagePose.Rest;

        internal PageSlot(ContentControl host)
        {
            Host = host;
            host.RenderTransformOrigin = new Point(.5, .42);
            host.RenderTransform = new TransformGroup { Children = { _scale, _offset } };
        }

        internal void Apply(PagePose pose)
        {
            Pose = pose;
            Host.Opacity = pose.Opacity;
            _scale.ScaleX = _scale.ScaleY = pose.Scale;
            _offset.Y = pose.Offset;
        }

        internal void SetInputEnabled(bool enabled)
        {
            Host.IsHitTestVisible = enabled;
            KeyboardNavigation.SetTabNavigation(Host, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
            KeyboardNavigation.SetDirectionalNavigation(Host, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }
    }

    private UIElement _sidebarCustom;
    private global::PCL.GlassTideProgress _sidebarTide;

    internal void SetSidebarProgress(double? progress)
    {
        if (_sidebarLeaving) { _pendingSidebarProgress = () => SetSidebarProgress(progress); return; }
        if (_sidebarTide is null)
        {
            if (!progress.HasValue || SecondarySurface.Child is not Grid card) return;
            _sidebarTide = new global::PCL.GlassTideProgress(SecondarySurface.CornerRadius.TopLeft)
            {
                BackgroundOnly = true,
                Margin = new Thickness(-card.Margin.Left, 0, -card.Margin.Right, 0)
            };
            Grid.SetRowSpan(_sidebarTide, card.RowDefinitions.Count);
            card.Children.Insert(0, _sidebarTide);
        }
        _sidebarTide.Update(progress.HasValue, progress, string.Empty);
    }

    /// <summary>
    /// Page-specific content shown in the sidebar below its rows (for example the task manager's progress and rates).
    /// Pass null to remove it.
    /// </summary>
    public void SetSidebarCustom(UIElement custom)
    {
        if (_sidebarLeaving) { _pendingSidebarCustom = () => SetSidebarCustom(custom); return; }
        if (ReferenceEquals(_sidebarCustom, custom)) return;
        if (_sidebarCustom is not null) SidebarPanel.Children.Remove(_sidebarCustom);
        _sidebarCustom = custom;
        // Custom content is sized to the visible sidebar, so the sidebar itself must not scroll (it would only nudge it).
        SidebarScroller.VerticalScrollBarVisibility = custom is null ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        // Custom content may fill the sidebar: it is at least as tall as the visible area.
        if (custom is FrameworkElement fill && fill.ReadLocalValue(MinHeightProperty) == DependencyProperty.UnsetValue)
            fill.SetBinding(MinHeightProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportHeight)) { Source = SidebarScroller });
        if (custom is not null) SidebarPanel.Children.Add(custom);
        UpdateSidebarAvailability();
    }

    public void SetSidebar(IEnumerable<GlassSidebarItem> items)
    {
        GlassSidebarItem[] list = (items ?? Enumerable.Empty<GlassSidebarItem>()).ToArray();
        if (_sidebarLeaving)
        {
            _pendingSidebarRows = () => ApplySidebarRows(list);
            if (list.Length > 0) ReleaseTitles();
            return;
        }
        ApplySidebarRows(list);
    }

    private void ApplySidebarRows(GlassSidebarItem[] list)
    {
        // Selection within the same rows controls the direction of the right-page transition.
        string signature = string.Join("\u001f", list.Select(item => item.Label));
        int selected = Array.FindIndex(list, item => item.IsSelected);
        bool newSection = signature != _sidebarSignature;
        if (!newSection && selected >= 0 && _sidebarSelectedIndex >= 0 && selected != _sidebarSelectedIndex)
            _pageDirection = selected > _sidebarSelectedIndex ? 1 : -1;
        _sidebarSignature = signature;
        _sidebarSelectedIndex = selected;

        // An empty interim list (the original left page swapping) is not the new section arriving.
        if (newSection && list.Length > 0) ReleaseTitles();
        SidebarPanel.Children.Clear();
        bool first = true;
        foreach (GlassSidebarItem item in list)
        {
            SidebarPanel.Children.Add(item.IsHeader ? SidebarHeader(item, first) : SidebarRow(item));
            first = false;
        }
        if (_sidebarCustom is not null) SidebarPanel.Children.Add(_sidebarCustom);
        UpdateSidebarAvailability();
        ScheduleLayout();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => UpdateSidebarSelection(ShouldSnapMotion)));
    }

    // iOS-style spring for the sidebar flip: response 0.42 s, damping 0.8 (a short, soft settle with a hint of overshoot).
    private static readonly SpringParameters SidebarFlipSpring = new(.42, .8);
    private const double SidebarFlipTravel = 56;
    private readonly ScaleTransform _sidebarFlipScale = new();
    private readonly TranslateTransform _sidebarFlipOffset = new();
    private SpringMotion? _sidebarFlipMotion;
    private (bool Home, int Page) _shownSidebar = (true, 0);
    private (bool Home, int Page) RequestedSidebar => (_state.IsHome, _state.IsHome ? 0 : _state.SelectedNavigationId);
    private bool _sidebarLeaving;
    private DispatcherOperation _sidebarSwap;
    private Action _pendingSidebarRows, _pendingSidebarCustom, _pendingSidebarProgress;
    private double _sidebarFlipOpacity = 1, _secondaryWorkspaceOpacity = 1;

    private void StartSidebarFlip()
    {
        bool immediate = ShouldSnapMotion || !IsVisible || !MotionPreferences.AllowsAnimation;
        if (RequestedSidebar == _shownSidebar)
        {
            if (_sidebarLeaving)
            {
                _sidebarSwap?.Abort();
                _sidebarSwap = null;
                _pendingSidebarRows = _pendingSidebarCustom = _pendingSidebarProgress = null;
                _sidebarLeaving = false;
                UpdateSidebarInput();
                _sidebarFlipMotion?.Retarget(0, immediate);
            }
            else if (immediate) _sidebarFlipMotion?.Snap(0);
            return;
        }
        if (immediate)
        {
            PresentSidebar();
            _sidebarFlipMotion?.Snap(0);
            return;
        }
        if (_sidebarLeaving) return; // The pending replacement follows the latest destination.
        _sidebarLeaving = true;
        UpdateSidebarInput();
        _sidebarFlipMotion ??= new SpringMotion(this, 0, ApplySidebarFlip, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        // An interrupted entrance exits back toward its current edge.
        double direction = Math.Abs(_sidebarFlipMotion.Value) > MotionTokens.VisibilityThreshold ? Math.Sign(_sidebarFlipMotion.Value) : -_pageDirection;
        _sidebarFlipMotion.Retarget(direction);
    }

    private void ApplySidebarFlip(double value)
    {
        double progress = Math.Clamp(value / PageExitEnd, -1, 1);
        double opacity = 1 - SmoothPageFade(Math.Abs(progress));
        _sidebarFlipOffset.Y = PageRise * progress;
        _sidebarFlipScale.ScaleX = _sidebarFlipScale.ScaleY = MotionTokens.RevealScale + (1 - MotionTokens.RevealScale) * opacity;
        _sidebarFlipOpacity = opacity;
        ApplySecondarySurfaceOpacity();
        if (_sidebarLeaving && opacity == 0 && _sidebarSwap is null)
            _sidebarSwap = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                _sidebarSwap = null;
                if (_disposed || !_sidebarLeaving) return;
                PresentSidebar();
                _sidebarFlipMotion!.Snap(PageExitEnd * _pageDirection);
                _sidebarFlipMotion.Retarget(0, ShouldSnapMotion);
            }));
    }

    private void ApplySecondarySurfaceOpacity() => SecondarySurface.Opacity = _sidebarFlipOpacity * _secondaryWorkspaceOpacity;

    private void PresentSidebar()
    {
        _sidebarSwap?.Abort();
        _sidebarSwap = null;
        var pending = (Rows: _pendingSidebarRows, Custom: _pendingSidebarCustom, Progress: _pendingSidebarProgress);
        _pendingSidebarRows = _pendingSidebarCustom = _pendingSidebarProgress = null;
        _sidebarLeaving = false;
        _shownSidebar = RequestedSidebar;
        ApplySidebarLayout();
        pending.Custom?.Invoke();
        pending.Rows?.Invoke();
        pending.Progress?.Invoke();
        UpdateSidebarInput();
    }

    private void UpdateSidebarInput()
    {
        bool enabled = !_workspaceOpen && !_sidebarLeaving;
        SecondaryContent.IsHitTestVisible = enabled;
        KeyboardNavigation.SetTabNavigation(SecondaryContent, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        if (!enabled && SecondaryContent.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    private const string SelectedRowTag = "SidebarSelectedRow";

    // Category caption: small secondary text that groups the rows below it (Fluent NavigationView header style).
    private FrameworkElement SidebarHeader(GlassSidebarItem item, bool first)
    {
        var caption = new TextBlock
        {
            Text = item.Label ?? string.Empty, FontSize = 12, Margin = new Thickness(12, first ? 2 : 10, 12, 4),
            TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Resources["GlassText"],
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        AutomationProperties.SetHeadingLevel(caption, AutomationHeadingLevel.Level3);
        return caption;
    }

    private FrameworkElement SidebarRow(GlassSidebarItem item)
    {
        var button = new Button
        {
            Style = (Style)Resources["GlassButton"],
            Height = 33,
            MinHeight = 33,
            Padding = new Thickness(11, 4, 11, 4),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = item.IsEnabled,
            ToolTip = string.IsNullOrWhiteSpace(item.ToolTip) || item.ToolTip == item.Label ? null : item.ToolTip,
        };
        AutomationProperties.SetName(button, item.Label ?? string.Empty);
        AutomationProperties.SetHelpText(button, item.ToolTip ?? string.Empty);
        var contents = new StackPanel { Orientation = Orientation.Horizontal };
        if (item.Image != null)
        {
            contents.Children.Add(new Image { Source = item.Image, Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0), Stretch = Stretch.Uniform });
        }
        else if (SidebarGlyph(item.IconData, 16) is Path path)
        {
            path.Margin = new Thickness(0, 0, 10, 0);
            contents.Children.Add(path);
        }
        var label = new TextBlock { Text = item.Label ?? string.Empty, FontSize = item.IsCommand ? 13.5 : 14.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Resources["GlassText"] };
        if (item.IsCommand) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        else if (item.IsSelected) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentBrush");
        contents.Children.Add(label);
        button.Content = contents;
        button.Click += (_, _) => item.Invoked?.Invoke();
        if (item.ContextRequested is { } context)
            button.MouseRightButtonUp += (_, args) => { args.Handled = true; context(button); };

        var row = new Grid { Margin = new Thickness(0, 0, 0, 2), Tag = item.IsSelected ? SelectedRowTag : null };
        row.Children.Add(button);
        if (item.Actions.Count > 0)
        {
            // Accessories (refresh, configure) appear while the row is hovered or keyboard-focused, like the original list.
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 0), Opacity = 0 };
            foreach (GlassSidebarAction action in item.Actions)
            {
                var accessory = new Button { Style = (Style)Resources["GlassCircleButton"], Width = 28, Height = 28, MinHeight = 28, Padding = new Thickness(6), ToolTip = action.ToolTip, Content = SidebarGlyph(action.IconData, 14) };
                AutomationProperties.SetName(accessory, $"{item.Label}：{action.ToolTip}");
                accessory.Click += (_, _) => {
                    if (action.TargetInvoked is { } invoke) invoke(accessory);
                    else action.Invoked?.Invoke();
                };
                actions.Children.Add(accessory);
            }
            row.Children.Add(actions);
            void Reveal() => actions.Opacity = row.IsMouseOver || row.IsKeyboardFocusWithin ? 1 : 0;
            row.MouseEnter += (_, _) => Reveal();
            row.MouseLeave += (_, _) => Reveal();
            row.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
        }
        return row;
    }

    private static Path SidebarGlyph(string data, double size)
    {
        Geometry geometry = GetCachedGlyph(data);
        if (geometry == null) return null;
        var path = new Path { Data = geometry, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        path.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
        return path;
    }

    private void UpdateSidebarAvailability()
    {
        _hasSidebar = SidebarPanel.Children.Count > 0;
        WorkspaceHint.Visibility = _hasSidebar || _shownSidebar.Home ? Visibility.Hidden : Visibility.Visible;
        if (_hasSidebar && !_shownSidebar.Home) SideRail.Visibility = Visibility.Visible;
        SideRail.IsHitTestVisible = _hasSidebar && !_shownSidebar.Home;
        _railMotion.Retarget(_hasSidebar ? 1 : 0, ShouldSnapMotion || _sidebarFlipMotion?.IsRunning == true);
    }

    public void SetAccountContent(UIElement content)
    {
        if (!ReferenceEquals(AccountContent.Content, content)) AccountContent.Content = content;
        if (content is null) SetAccountOpen(false);
    }

    public void SetAccountOpen(bool isOpen)
        => SetAccountOpenCore(isOpen, ShouldSnapMotion);

    private void SetAccountOpenCore(bool isOpen, bool immediate)
    {
        _accountOpen = isOpen && AccountContent.Content != null;
        if (_accountOpen) AccountPopover.Visibility = Visibility.Visible;
        AccountPopover.IsHitTestVisible = _accountOpen;
        _accountMotion.Retarget(_accountOpen ? 1 : 0, immediate);
        AutomationProperties.SetHelpText(AccountButton, _accountOpen ? "账户面板已展开" : "打开账户面板");
        if (_accountOpen)
            AccountPopover.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        ScheduleLayout();
    }


    private string _sidebarColor = GlassSidebarPalette.FollowWallpaper;
    private int _sidebarStrength = GlassSidebarPalette.DefaultStrength;
    internal IReadOnlyList<Color> WallpaperColors { get; private set; } = [];

    internal void SetSidebarPalette(string value, int strength)
    {
        strength = Math.Clamp(strength, 0, 100);
        if (_sidebarColor == value && _sidebarStrength == strength) return;
        _sidebarColor = value;
        _sidebarStrength = strength;
        ApplySidebarTint(_state.UseDarkText, WallpaperImage.Source is not null, blend: false);
    }

    internal void SetWallpaperColors(IReadOnlyList<Color> colors)
    {
        if (ReferenceEquals(WallpaperColors, colors)) return;
        WallpaperColors = colors;
        ApplySidebarTint(_state.UseDarkText, WallpaperImage.Source is not null, blend: false);
    }

    private void ApplySidebarTint(bool darkText, bool wallpaper, bool blend)
    {
        if (SystemParameters.HighContrast) return;
        Color neutral = darkText ? Color.FromArgb(247, 248, 249, 251) : Color.FromArgb(245, 32, 32, 32);
        Color? seed = wallpaper && _sidebarStrength > 0 ? GlassSidebarPalette.Resolve(_sidebarColor, WallpaperColors) : null;
        Color tint = seed is Color color
            ? LerpColor(neutral, TonalTint(color, darkText, neutral.A), _sidebarStrength / 100d)
            : neutral;
        SetBrush("GlassChromeBrush", tint, blend);
        SetSidebarFallback(seed.HasValue && !RailTranslucent ? Color.FromRgb(tint.R, tint.G, tint.B) : null);
        // The floating chrome (window buttons, music player and playlist) takes the same tint over its card tone,
        // keeping the card's own transparency.
        Color card = _neutralCard ?? (Resources["GlassCardBrush"] is SolidColorBrush cardBrush ? cardBrush.Color : neutral);
        Color floating = seed is Color hue ? LerpColor(card, TonalTint(hue, darkText, card.A), _sidebarStrength / 100d) : card;
        SetBrush("GlassFloatingBrush", floating, blend);
        // The panels inside the body (the sidebar card here, the pages' cards through GlassPanelTintBrush) take only a
        // slight share of it, so they read as belonging to the rail without losing their neutral, readable body.
        double share = seed is null ? 0 : _sidebarStrength / 100d * PanelTintShare;
        Color tone = seed is Color panelHue ? TonalTint(panelHue, darkText, 255) : card;
        if (_neutralCard is not null) SetBrush("GlassCardBrush", share > 0 ? LerpColor(card, Color.FromArgb(card.A, tone.R, tone.G, tone.B), share) : card, blend);
        if (PanelTint != (tone, share) )
        {
            PanelTint = (tone, share);
            var panelTint = new SolidColorBrush(tone) { Opacity = share };
            panelTint.Freeze();
            Resources["GlassPanelTintBrush"] = panelTint;
            PanelTintRevision++;
        }
    }

    // How much of the rail's hue the body's panels take (of the rail's own strength): a slight tint.
    private const double PanelTintShare = .34;
    private Color? _neutralCard;
    /// <summary>The tint the body's panels mix in (tone and share); its revision changes whenever it does.</summary>
    internal (Color Tone, double Share) PanelTint { get; private set; }
    internal int PanelTintRevision { get; private set; }

    private bool RailTranslucent => NavigationSurface.IsTransparencyActive ||
        GlassMaterial.GetAlphaFallback(NavigationSurface) && GlassMaterial.AllowsTransparency(NavigationSurface);

    private void SetSidebarFallback(Color? tint)
    {
        // The account card under the rail is the rail's own material: it takes the same tint.
        foreach (GlassSurface surface in new[] { NavigationSurface, AccountCardSurface })
        {
            object current = surface.ReadLocalValue(GlassMaterial.FallbackColorProperty);
            if (tint is Color color)
            {
                if (!Equals(current, color)) GlassMaterial.SetFallbackColor(surface, color);
            }
            else if (current != DependencyProperty.UnsetValue)
            {
                surface.ClearValue(GlassMaterial.FallbackColorProperty);
                surface.ClearValue(GlassMaterial.FallbackBrushProperty);
            }
        }
    }

    // Keep the sampled hue and adapt its tone to the current text palette.
    private static Color TonalTint(Color color, bool darkText, byte alpha)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min, hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6; else if (max == g) hue = (b - r) / delta + 2; else hue = (r - g) / delta + 4;
            hue *= 60; if (hue < 0) hue += 360;
        }
        double lightness = (max + min) / 2, saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        double s = Math.Min(saturation * 1.25, .8), l = darkText ? .87 : .22;
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = l - c / 2;
        (double rr, double gg, double bb) = hue switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        var tone = Color.FromArgb(alpha, (byte)((rr + m) * 255), (byte)((gg + m) * 255), (byte)((bb + m) * 255));
        if (darkText) return tone;
        // Bright greens and yellows need a deeper tone under the light selection highlight.
        const float maximumLuminance = .045f;
        float luminance = .2126f * tone.ScR + .7152f * tone.ScG + .0722f * tone.ScB;
        if (luminance <= maximumLuminance) return tone;
        float scale = maximumLuminance / luminance;
        var capped = Color.FromScRgb(1, tone.ScR * scale, tone.ScG * scale, tone.ScB * scale);
        capped.A = alpha;
        return capped;
    }

    public void SetWallpaper(ImageSource source) =>
        SetWallpaperDisplay(source, source, source is null ? [] : GlassSidebarPalette.Sample(source));

    private ImageSource? _customWallpaperMaterial;
    private ImageSource? _systemWallpaper;
    private const double SystemWallpaperBlurRadius = 28;
    internal ImageSource? ActiveWallpaperMaterial => GlassMaterial.GetWallpaperSource(ShellRoot);
    internal FrameworkElement ActiveWallpaperHost => GlassMaterial.GetWallpaperHost(ShellRoot) ?? this;

    internal void SetWallpaperDisplay(ImageSource? source, ImageSource? materialSource, IReadOnlyList<Color> colors)
    {
        WallpaperImage.Source = source;
        GlassMaterial.SetIsEnabled(ShellRoot, true);
        SetWallpaperMaterialSource(materialSource);
        GlassMaterial.SetDesktopBackdropEnabled(BodyFrame, source is null && GlassMaterial.GetDesktopBackdropEnabled(ShellRoot));
        ApplyPalette(_state.UseDarkText);
        SetWallpaperColors(colors);
        UpdateWallpaperClip();
    }

    internal void SetWallpaperMaterialSource(ImageSource? source)
    {
        if (_customWallpaperMaterial is { } previous && !ReferenceEquals(previous, source))
            GlassMaterial.ReleaseWallpaperCache(WallpaperImage, previous);
        _customWallpaperMaterial = source;
        UpdateWallpaperMaterial();
    }

    internal void SetSystemWallpaperFallback(ImageSource? source)
    {
        if (ReferenceEquals(_systemWallpaper, source)) return;
        if (_systemWallpaper is { } previous) GlassMaterial.ReleaseWallpaperCache(this, previous);
        _systemWallpaper = source;
        SetSystemWallpaperSurface(NavigationSurface, 0);
        SetSystemWallpaperSurface(AccountCardSurface, 0);
        SetSystemWallpaperSurface(WindowControlsChrome, 0);
        SetSystemWallpaperSurface(MusicDockSurface.Chrome, 24);
        if (_musicDockCompanion is { } playlist) SetSystemWallpaperSurface(playlist.Chrome, 24);
        UpdateWallpaperMaterial();
        ApplyPalette(_state.UseDarkText);
    }

    private void SetSystemWallpaperSurface(GlassSurface surface, double defaultRadius)
    {
        bool fallback = _systemWallpaper is not null;
        if (fallback) {
            GlassMaterial.SetWallpaperSource(surface, _systemWallpaper);
            GlassMaterial.SetWallpaperHost(surface, this);
        } else {
            surface.ClearValue(GlassMaterial.WallpaperSourceProperty);
            surface.ClearValue(GlassMaterial.WallpaperHostProperty);
        }
        surface.BlurRadius = fallback ? SystemWallpaperBlurRadius : defaultRadius;
        surface.PaintsWallpaper = fallback;
    }

    private void UpdateWallpaperMaterial()
    {
        bool useSystemWallpaper = _systemWallpaper is not null && WallpaperImage.Source is null;
        // Performance mode samples no wallpaper: surfaces draw plain colour (see SetPerformanceMode).
        GlassMaterial.SetWallpaperSource(ShellRoot, PerformanceMode ? null : useSystemWallpaper ? _systemWallpaper : _customWallpaperMaterial);
        GlassMaterial.SetWallpaperHost(ShellRoot, useSystemWallpaper ? this : WallpaperImage);
        ApplicationBackdrop.BlurRadius = useSystemWallpaper ? SystemWallpaperBlurRadius : 0;
        ApplicationBackdrop.PaintsWallpaper = useSystemWallpaper;
        // Keep detached surfaces on their own material even while the main panel plays a custom wallpaper.
        foreach (GlassSurface surface in new[] { NavigationSurface, AccountCardSurface })
        {
            GlassMaterial.SetWallpaperSource(surface, _systemWallpaper);
            GlassMaterial.SetWallpaperHost(surface, _systemWallpaper is null ? null : this);
        }
    }

    public void SetDesktopBackdropActive(bool active)
    {
        GlassMaterial.SetDesktopBackdropEnabled(ShellRoot, active);
        GlassMaterial.SetDesktopBackdropEnabled(BodyFrame, active && WallpaperImage.Source is null);
        ApplyPalette(_state.UseDarkText);
    }

    /// <summary>The painted rounded surfaces; transparent gaps and corners stay outside the window shape.</summary>
    public IReadOnlyList<GlassWindowRegion> GetSurfaceRegions()
    {
        if (NavigationSurface.ActualWidth <= 0 || BodyFrame.ActualWidth <= 0 || WindowControlsSurface.ActualWidth <= 0 || ActualHeight <= 0)
            return Array.Empty<GlassWindowRegion>();
        if (_splashActive || _splashRequested) return new[] { new GlassWindowRegion(new Rect(RenderSize), 0) };

        var surfaces = new List<GlassWindowRegion>(5) {
            new GlassWindowRegion(NavigationSurface.TransformToAncestor(this).TransformBounds(
                ReferenceEquals(RailPresentation.Clip, _railReveal) ? _railReveal.Rect : new Rect(NavigationSurface.RenderSize)), NavigationSurface.CornerRadius.TopLeft),
            new GlassWindowRegion(BodyFrame.TransformToAncestor(this).TransformBounds(new Rect(BodyFrame.RenderSize)), BodyFrame.CornerRadius.TopLeft),
            new GlassWindowRegion(WindowControlsSurface.TransformToAncestor(this).TransformBounds(new Rect(WindowControlsSurface.RenderSize)), WindowControlsChrome.CornerRadius.TopLeft)
        };
        // The account card under the rail is a surface of its own (AccountRegionIndex), anchored to the bottom left.
        if (AccountCardSurface.ActualWidth > 0 && AccountCardSurface.ActualHeight > 0)
            surfaces.Add(new GlassWindowRegion(AccountCardSurface.TransformToAncestor(this).TransformBounds(new Rect(AccountCardSurface.RenderSize)),
                // The shell switch fades the layer through its own depth opacity; elsewhere the region fades with the card.
                AccountCardSurface.CornerRadius.TopLeft, _depthActive ? 1 : AccountCardSurface.Opacity));
        // The bottom-right dock protrudes like the window controls: its own region after the controls.
        if (MusicDockShown) surfaces.Add(MusicRegion(MusicDockSurface));
        if (_musicDockCompanion is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } playlist)
            surfaces.Add(MusicRegion(playlist));
        return surfaces;

        GlassWindowRegion MusicRegion(GlassMusicSurface surface) {
            Rect bounds = surface.TransformToAncestor(this).TransformBounds(new Rect(surface.RenderSize));
            double scale = Math.Min(bounds.Width / surface.ActualWidth, bounds.Height / surface.ActualHeight);
            return new(bounds, surface.Chrome.CornerRadius.TopLeft * scale, surface.Opacity);
        }
    }

    public IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions() => GetDesktopBackdropRegions(RenderSize);

    private IReadOnlyList<GlassWindowRegion> SplashBackdropRegions()
    {
        var regions = new List<GlassWindowRegion>(2);
        double fade = _splashFade is null ? 0 : Math.Clamp(_splashFade.Value, 0, 1);
        if (fade > .001 && NavigationSurface.Clip is RectangleGeometry rail && !rail.Rect.IsEmpty)
            regions.Add(new GlassWindowRegion(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect), NavigationSurface.CornerRadius.TopLeft, fade));
        Rect body = SplashBodyRect();
        if (!body.IsEmpty && body.Width > 1 && WallpaperImage.Source is null)
            regions.Add(new GlassWindowRegion(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft));
        // Window buttons: their blur fades in with them, together with the loading screen.
        double buttons = _skipSplashIntro ? 1 : _splashLogo is null ? 0 : Math.Clamp(_splashLogo.Value, 0, 1);
        if (buttons > .001 && WindowControlsSurface.ActualWidth > 0)
            regions.Add(new GlassWindowRegion(WindowControlsSurface.TransformToAncestor(this).TransformBounds(new Rect(WindowControlsSurface.RenderSize)),
                WindowControlsChrome.CornerRadius.TopLeft, buttons));
        // The account card has its own blur from the first frame, moving with it (last, as after the splash).
        if (fade > .001 && AccountCardSurface.ActualWidth > 0 && AccountCardSurface.ActualHeight > 0)
            regions.Add(new GlassWindowRegion(AccountCardSurface.TransformToAncestor(this).TransformBounds(new Rect(AccountCardSurface.RenderSize)),
                AccountCardSurface.CornerRadius.TopLeft, fade));
        return regions;
    }

    private IReadOnlyList<GlassWindowRegion> _lastSplashBackdrop = Array.Empty<GlassWindowRegion>();

    public IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions(Size clientSize) =>
        GetDesktopBackdropRegions(clientSize, null);

    internal IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions(Size clientSize, IReadOnlyList<GlassWindowRegion> surfaces)
    {
        if (_farewellActive) return _farewellBackdrop;
        // The backdrop host also asks on every move/resize: keep the splash shapes (or nothing) while it runs.
        if (_splashActive) return SplashBackdropRegions();
        if (_depthActive) return DepthBackdropRegions(surfaces ?? GetSurfaceRegions());
        if (_splashRequested) return Array.Empty<GlassWindowRegion>();
        surfaces ??= GetSurfaceRegions();
        if (surfaces.Count < 3) return surfaces;
        GlassWindowRegion rail = surfaces[0], body = surfaces[1], controls = surfaces[2];
        double widthDelta = clientSize.Width - RenderSize.Width;
        double heightDelta = clientSize.Height - RenderSize.Height;
        if (WallpaperImage.Source is null && Math.Abs(widthDelta) <= .5 && Math.Abs(heightDelta) <= .5) return surfaces;
        // The rail and body stretch vertically. The window controls keep their size and follow the right edge.
        if (Math.Abs(widthDelta) > 0.5) {
            Rect bounds = controls.Bounds;
            bounds.Offset(widthDelta, 0);
            controls = controls with { Bounds = bounds };
            body = body with { Bounds = ResizeBounds(body.Bounds, widthDelta, 0) };
        }
        if (Math.Abs(heightDelta) > 0.5) {
            rail = rail with { Bounds = ResizeBounds(rail.Bounds, 0, heightDelta) };
            body = body with { Bounds = ResizeBounds(body.Bounds, 0, heightDelta) };
        }
        var backdrop = new List<GlassWindowRegion>(surfaces.Count) { rail };
        if (WallpaperImage.Source is null) backdrop.Add(body);
        backdrop.Add(controls);
        for (int index = 3; index < surfaces.Count; index++)
        {
            GlassWindowRegion surface = surfaces[index];
            Rect moved = surface.Bounds;
            // The account card is anchored to the bottom left; the music dock and playlist to the bottom right.
            if (index == AccountRegionIndex) { if (Math.Abs(heightDelta) > .5) moved.Offset(0, heightDelta); }
            else if (Math.Abs(widthDelta) > .5 || Math.Abs(heightDelta) > .5) moved.Offset(widthDelta, heightDelta);
            backdrop.Add(surface with { Bounds = moved });
        }
        return backdrop;

        static Rect ResizeBounds(Rect bounds, double widthDelta, double heightDelta) =>
            new(bounds.Location, new Size(Math.Max(1, bounds.Width + widthDelta), Math.Max(1, bounds.Height + heightDelta)));
    }

    public IReadOnlyList<GlassWindowRegion> GetWindowHitRegions() => GetWindowHitRegions(GetSurfaceRegions());

    internal IReadOnlyList<GlassWindowRegion> GetWindowHitRegions(IReadOnlyList<GlassWindowRegion> surfaces)
    {
        if (surfaces.Count < 3 || !IsRailAnimating || _leftExpansionAllowance <= 0) return surfaces;
        Rect rail = surfaces[0].Bounds;
        // Keep one fixed native envelope for the moving rail and account card. Their
        // individual WPF clips still control painting and hit testing inside it.
        var expanded = new List<GlassWindowRegion>(surfaces);
        if (expanded.Count > AccountRegionIndex) {
            rail.Union(expanded[AccountRegionIndex].Bounds);
            expanded.RemoveAt(AccountRegionIndex);
        }
        expanded[0] = surfaces[0] with { Bounds = new Rect(0, rail.Top, rail.Right, rail.Height) };
        return expanded;
    }

    private static string NavigationTitle(int page) => page switch
    {
        0 => "主页", 1 => "资源中心", 2 => "联机", 3 => "设置", 4 => "更多",
        5 => "选择实例", 6 => "任务管理", 7 => "实例管理", 8 => "资源详情", 9 => "帮助详情", 10 => "收藏",
        _ => "页面选项",
    };
    private double Radius(string resource) => ((CornerRadius)Resources[resource]).TopLeft;
    private bool ShouldSnapMotion => _state.ReduceMotion || !IsLoaded || _keyboardInteraction;
    internal bool AnimateInnerPageChanges => !ShouldSnapMotion;

    private void ApplyPalette(bool darkText)
    {
        bool highContrast = SystemParameters.HighContrast;
        bool wallpaper = WallpaperImage.Source != null;
        // Performance mode: no blur anywhere. Over a wallpaper the body's panels stay see-through (plain alpha, the
        // wallpaper unblurred behind them); the rail and the window chrome, over the desktop, are opaque.
        bool performance = PerformanceMode;
        bool desktop = !performance && GlassMaterial.GetDesktopBackdropEnabled(ShellRoot);
        bool systemWallpaper = !performance && _systemWallpaper is not null;
        bool alphaFallback = !performance && GlassMaterial.GetAlphaFallback(ShellRoot) && GlassMaterial.AllowsTransparency(ShellRoot);
        bool translucent = wallpaper || desktop || systemWallpaper || alphaFallback;
        // Extra painted layers belong to the solid default background. Glass needs its original alpha and foreground contrast.
        RefreshAmbient(!translucent && !performance && !highContrast, !darkText);
        // Colourless blur only (no tint), and never on the launch page, which has no page title.
        PageTitleBacking.Visibility = wallpaper && !performance && !_state.IsHome ? Visibility.Visible : Visibility.Collapsed;
        PerformanceTitleBacking.Visibility = wallpaper && performance && !_state.IsHome && !highContrast ? Visibility.Visible : Visibility.Collapsed;
        bool controlsFrost = translucent && !highContrast && WindowControlsChrome.IsTransparencyActive;
        WindowControlsWallpaperFrost.Visibility = controlsFrost ? Visibility.Visible : Visibility.Collapsed;
        double density = translucent ? Math.Clamp(GlassMaterial.GetOpacityMultiplier(this), 0, 1) : 1;
        var paletteKey = (darkText, wallpaper, desktop, systemWallpaper, alphaFallback, RailTranslucent, density, highContrast, _state.IsHome);
        if (_lastPalette == paletteKey) return;
        _blendPalette = _lastPalette is { HighContrast: false } old && old.DarkText != darkText && !highContrast &&
            !ShouldSnapMotion && IsVisible && !HoldsBackdrop && !IsClosing && ThemeTransition.CanBlendPalette;
        _lastPalette = paletteKey;
        // Fade out part of the theme base near the transparent end, leaving enough
        // contrast for the shared foreground colors on bright and dark backdrops.
        double lowDensity = Math.Max(0, 1 - density * 2);
        double backdropOpacity = !highContrast && (desktop || systemWallpaper || alphaFallback)
            ? (darkText ? .70 + .04 * density - .10 * lowDensity : .83 + .02 * density - .11 * lowDensity) : 0;
        GlassMaterial.SetMinimumBackdropOpacity(ShellRoot, backdropOpacity);
        // A sharp wallpaper needs a stronger theme base behind the text. Constrain only the body's density,
        // leaving the rail, the stored slider value and normal frosted mode unchanged.
        bool unblurred = performance && wallpaper && !highContrast;
        if (unblurred) GlassMaterial.SetOpacityMultiplier(BodyFrame, darkText ? .88 + .12 * density : .94 + .06 * density);
        else BodyFrame.ClearValue(GlassMaterial.OpacityMultiplierProperty);
        // A user-selected launcher wallpaper is the body material. Its own opacity control remains authoritative.
        GlassMaterial.SetMinimumBackdropOpacity(BodyFrame, wallpaper ? 0 : backdropOpacity);
        // With a desktop backdrop the controls already sample the desktop.
        // Fade their copy of the painted body at low density to avoid stacking two tints.
        WindowControlsBodyFrost.Opacity = wallpaper || systemWallpaper ? 1 : 1 - lowDensity;
        ThemeToggleGlyph.Data = (Geometry)Resources[darkText ? "IconThemeMoon" : "IconThemeSun"];
        string themeAction = darkText ? "切换到深色主题" : "切换到浅色主题";
        ThemeToggleButton.ToolTip = themeAction;
        AutomationProperties.SetName(ThemeToggleButton, themeAction);

        if (highContrast)
        {
            foreach (string name in new[] { "GlassWindowBrush", "GlassMainBrush", "GlassSplashBrush", "GlassCardBrush", "GlassChromeBrush" }) SetBrush(name, SystemColors.WindowColor);
            foreach (string name in new[] { "GlassTextBrush", "GlassSecondaryTextBrush", "HomeTextBrush", "HomeSecondaryTextBrush" }) SetBrush(name, SystemColors.WindowTextColor);
            SetBrush("GlassControlBrush", SystemColors.ControlColor);
            SetBrush("GlassHoverBrush", SystemColors.ControlDarkColor);
            SetBrush("GlassSelectedBrush", SystemColors.HighlightColor);
            SetBrush("GlassListSelectedBrush", SystemColors.HighlightColor);
            SetBrush("GlassOutlineBrush", SystemColors.WindowTextColor);
            SetBrush("GlassNavHoverBrush", SystemColors.ControlColor);
            SetBrush("GlassNavHoverOutlineBrush", SystemColors.WindowTextColor);
            SetBrush("GlassAccentBrush", SystemColors.HighlightColor);
            SetBrush("GlassRailAccentBrush", SystemColors.HighlightTextColor);
            SetBrush("GlassAccentTextBrush", SystemColors.HighlightTextColor);
            SetSidebarFallback(null);
            SetMaterialFallback(SystemColors.WindowColor);
            ApplicationBackdrop.Visibility = Visibility.Visible;
            BodyFrame.Background = Brushes.Transparent;
            WindowControlsBodyFrostBase.Background = Brushes.Transparent;
            WindowControlsBodyFrostBase.BorderBrush = Brushes.Transparent;
            WallpaperImage.Visibility = wallpaper ? Visibility.Hidden : Visibility.Visible;
            WindowControlsWallpaperFrost.Visibility = Visibility.Hidden;
            WorkspaceSurface.Background = SystemColors.WindowBrush;
            ContextStrip.Background = SystemColors.WindowBrush;
            SetHomeTextShadow(false);
            UpdateWallpaperClip();
            return;
        }
        NavigationSurface.TintOpacity = AccountCardSurface.TintOpacity = wallpaper && !systemWallpaper ? 1 : .48;
        WindowControlsChrome.TintOpacity = wallpaper ? .66 : .52;
        // Let WPF render an empty Image after clearing Source. A collapsed Image
        // keeps the last draw command and its bitmap alive without redrawing.
        WallpaperImage.Visibility = Visibility.Visible;
        // Without transparency (performance mode, Windows transparency effects off) the backdrop surface paints its
        // opaque theme base and would cover the wallpaper: with a wallpaper, the wallpaper is the body's backdrop.
        ApplicationBackdrop.Visibility = wallpaper && !GlassMaterial.AllowsTransparency(ApplicationBackdrop) ? Visibility.Collapsed : Visibility.Visible;
        SetBrush("GlassWindowBrush", desktop || systemWallpaper || alphaFallback ? Color.FromArgb(1, 0, 0, 0) : darkText ? Color.FromRgb(245, 246, 248) : Color.FromRgb(24, 24, 24));
        SetBrush("GlassSplashBrush", darkText ? Color.FromArgb(0xC8, 0xF4, 0xF5, 0xF8) : Color.FromArgb(0xB8, 0x14, 0x14, 0x16));
        SetBrush("GlassTextBrush", darkText ? Color.FromRgb(32, 43, 58) : Color.FromRgb(244, 244, 244));
        SetBrush("GlassSecondaryTextBrush", darkText ? global::PCL.GlassCommandChrome.LightSecondaryTextColor : global::PCL.GlassCommandChrome.DarkSecondaryTextColor);
        Color mainBase = darkText ? Color.FromRgb(241, 243, 246) : Color.FromRgb(24, 24, 24);
        SetBrush("GlassMainBrush", wallpaper ? Colors.Transparent : mainBase);
        // Keep an opaque dark/theme base behind the wallpaper so lowering wallpaper opacity fades to it rather than the desktop.
        if (wallpaper) _wallpaperBaseBrush = ThemeTransition.BlendPaletteBrush(_wallpaperBaseBrush, mainBase, _blendPalette);
        BodyFrame.Background = wallpaper ? _wallpaperBaseBrush : Brushes.Transparent;
        // Without a wallpaper the dark card sits a step above the body (24) so the two read as separate layers.
        Color card = darkText ? Color.FromRgb(255, 255, 255) : wallpaper ? Color.FromRgb(32, 32, 32) : Color.FromRgb(38, 38, 40);
        card.A = unblurred ? (byte)Math.Round(darkText ? 220 + 28 * density : 240 + 15 * density) :
            translucent ? (byte)Math.Round(224 * density) : (byte)255;
        SecondarySurface.TintOpacity = AccountSideSurface.TintOpacity = unblurred && !darkText ? .84 : .72;
        // The neutral card tone; ApplySidebarTint mixes a slight share of the rail's hue into it over a wallpaper.
        _neutralCard = card;
        SetBrush("GlassCardBrush", card);
        ApplySidebarTint(darkText, wallpaper, _blendPalette);
        SetBrush("GlassControlBrush", darkText ? Color.FromArgb(231, 232, 237, 243) : Color.FromRgb(51, 51, 51));
        SetBrush("GlassHoverBrush", darkText ? Color.FromRgb(220, 230, 236) : Color.FromRgb(65, 65, 65));
        SetBrush("GlassNavHoverBrush", darkText ? Color.FromArgb(16, 32, 43, 58) : Color.FromArgb(24, 255, 255, 255));
        SetBrush("GlassNavHoverOutlineBrush", darkText ? Color.FromArgb(40, 32, 43, 58) : Color.FromArgb(48, 255, 255, 255));
        // Selections are a same-tone overlay of the panel beneath (lighter in dark mode, darker in light mode).
        SetBrush("GlassSelectedBrush", darkText ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(36, 255, 255, 255));
        SetBrush("GlassListSelectedBrush", darkText ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255));
        SetBrush("GlassOutlineBrush", darkText ? Color.FromArgb(32, 128, 148, 168) : Color.FromArgb(32, 255, 255, 255));
        // The accent is also the foreground of the selected sidebar item. That
        // item still needs contrast over its selection fill at minimum tint.
        Color accent = global::PCL.GlassPageResources.DefaultAccent(!darkText);
        Color railAccent = backdropOpacity > 0 && lowDensity > 0
            ? LerpColor(accent, darkText ? Color.FromRgb(17, 17, 17) : Colors.White, lowDensity) : accent;
        SetBrush("GlassRailAccentBrush", wallpaper && !darkText ? Colors.White : railAccent);
        SetBrush("GlassAccentBrush", wallpaper ? accent : railAccent);
        SetBrush("GlassAccentTextBrush", darkText ? Colors.White : Color.FromRgb(26, 26, 26));
        SetBrush("HomeTextBrush", darkText ? Color.FromRgb(32, 43, 58) : Color.FromRgb(248, 250, 253));
        SetBrush("HomeSecondaryTextBrush", darkText ? global::PCL.GlassCommandChrome.LightSecondaryTextColor : Color.FromRgb(221, 221, 221));
        SetMaterialFallback(darkText ? Color.FromRgb(245, 246, 248) : Color.FromRgb(24, 24, 24));
        SetHomeTextShadow(false);
        WorkspaceSurface.Background = Brushes.Transparent;
        ContextStrip.Background = Brushes.Transparent;
        ContextStrip.BorderBrush = _state.IsHome ? Brushes.Transparent : (Brush)Resources["GlassOutlineBrush"];
        WindowControlsBodyFrostBase.Background = BodyFrame.Background;
        WindowControlsBodyFrostBase.BorderBrush = (Brush)Resources["GlassOutlineBrush"];
        WindowControlsBodyFrostBase.BorderThickness = new Thickness(0, 1, 1, 0);
        UpdateWallpaperClip();
    }

    private void SetHomeTextShadow(bool enabled)
    {
        if (_homeTextShadowEnabled == enabled) return;
        _homeTextShadowEnabled = enabled;
        System.Windows.Media.Effects.DropShadowEffect effect = null;
        if (enabled)
        {
            effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Opacity = .4, Color = Colors.Black };
            effect.Freeze();
        }
        InstanceNameText.Effect = effect;
        InstanceDescriptionText.Effect = effect;
        LaunchStatusText.Effect = effect;
    }

    private void SetMaterialFallback(Color color)
    {
        _materialFallbackBrush = ThemeTransition.BlendPaletteBrush(_materialFallbackBrush, color, _blendPalette);
        if (GlassMaterial.GetFallbackColor(_surfaceMaskHost) != color)
            GlassMaterial.SetFallbackColor(_surfaceMaskHost, color);
        GlassMaterial.SetFallbackBrush(_surfaceMaskHost, _materialFallbackBrush);
    }

    private void SetBrush(string key, Color newColor, bool? blend = null)
    {
        var old = Resources[key] as SolidColorBrush;
        var next = ThemeTransition.BlendPaletteBrush(old, newColor, blend ?? _blendPalette);
        if (!ReferenceEquals(old, next)) Resources[key] = next;
    }

    private ImageSource GetFallbackInstanceIcon()
    {
        if (_fallbackInstanceIcon != null) return _fallbackInstanceIcon;
        try
        {
            var image = new BitmapImage(new Uri("pack://application:,,,/LivingPCL;component/Images/Blocks/Grass.png", UriKind.Absolute));
            if (image.CanFreeze) image.Freeze();
            _fallbackInstanceIcon = image;
        }
        catch (Exception exception) when (exception is System.IO.IOException or InvalidOperationException or NotSupportedException)
        {
            // An isolated preview can omit the main app resources. The adapter supplies real icons at runtime.
        }
        return _fallbackInstanceIcon;
    }

    private void ApplyExpansion(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        PrimaryTranslation.X = 0;
        ExpandTranslation.X = 0;
        // Drops down from the panel header.
        AuxiliaryTranslation.X = 0;
        AuxiliaryTranslation.Y = -MotionTokens.AuxiliaryTravel * (1 - p);
        // The outgoing sidebar owns the card until it finishes fading and swaps to the destination.
        bool home = _shownSidebar.Home;
        bool available = _expanded && _state.LaunchOptionsAvailable;
        AuxiliaryCards.Opacity = home ? p : 0;
        ExpandRotation.Angle = p * 45;
        AuxiliaryCards.IsHitTestVisible = home && _state.IsHome && available && p > MotionTokens.VisibilityThreshold;
        AuxiliaryCards.Visibility = home && (available || p >= MotionTokens.VisibilityThreshold) ? Visibility.Visible : Visibility.Hidden;
        MakeRoomForOptions(home ? p : 0);
    }

    /// <summary>
    /// The startup options drop down over the top of the centred instance block. As they open, the block moves down
    /// just enough to clear them; if the panel has too little height below, the rest is taken by scaling the block down
    /// (anchored at its bottom), so the two never overlap.
    /// </summary>
    private void MakeRoomForOptions(double p)
    {
        PrimaryScale.ScaleX = PrimaryScale.ScaleY = 1;
        PrimaryTranslation.Y = 0;
        double height = PrimaryCard.ActualHeight, options = AuxiliaryCards.ActualHeight;
        if (p <= 0 || height <= 0 || options <= 0) return;
        Rect slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(PrimaryCard);
        if (slot.Height <= 0) return;
        const double gap = 14;
        double top = slot.Top + (slot.Height - height) / 2;
        double needed = slot.Top + AuxiliaryCards.Margin.Top + options + gap - top;
        if (needed <= 0) return;
        double below = Math.Max(0, slot.Bottom - (top + height));
        double shift = Math.Min(needed, below);
        double scale = Math.Clamp((height - (needed - shift)) / height, .55, 1);
        PrimaryCard.RenderTransformOrigin = new Point(.5, 1);
        PrimaryScale.ScaleX = PrimaryScale.ScaleY = 1 - (1 - scale) * p;
        PrimaryTranslation.Y = shift * p;
    }

    private void ApplyRail(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        RailTranslation.X = 0;
        RailTranslation.Y = -MotionTokens.RailTravel * (1 - p);
        SideRail.Opacity = p;
        SideRail.Visibility = _shownSidebar.Home || p < MotionTokens.VisibilityThreshold && !_hasSidebar ? Visibility.Hidden : Visibility.Visible;
    }

    private void ApplyRailExpansion(double value)
    {
        double maxExtra = _leftExpansionAllowance > 0 ? _leftExpansionAllowance : RailExpandDelta + RailOvershootHeadroom;
        double width = Math.Clamp(RailCollapsedWidth + RailExpandDelta * value, RailCollapsedWidth - 4, RailCollapsedWidth + maxExtra);
        bool sliding = _leftExpansionAllowance > 0 && ((_railExpandMotion?.IsRunning ?? false) || value is not (0 or 1));
        double layoutWidth = sliding ? RailCollapsedWidth + maxExtra : width;
        if (sliding) {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            width = Math.Round(width * dpi) / dpi;
            if (_railSliding && _railPaintedExpanded == _railExpanded && width == _railVisibleWidth &&
                layoutWidth == NavigationSurface.Width) return;
            value = (width - RailCollapsedWidth) / RailExpandDelta;
        }
        _railSliding = sliding;
        _railVisibleWidth = width;
        _railPaintedExpanded = _railExpanded;
        if (NavigationSurface.Width != layoutWidth) NavigationSurface.Width = layoutWidth;
        UpdateRailReveal();
        RailToggleRotation.Angle = 180 * value;
        // Labels: expanding, they follow the growing width one after another from top to bottom (each slides in and
        // settles); collapsing, they all leave quickly in the first part of the travel so the rail shrinks clean.
        for (int index = 0; index < _railLabels.Length; index++)
        {
            TextBlock label = _railLabels[index];
            double progress = _railExpanded
                ? Math.Clamp((value - .14 - .045 * index) / .5, 0, 1)
                : Math.Clamp((value - .5) / .4, 0, 1);
            double eased = 1 - Math.Pow(1 - progress, 3);
            ((TranslateTransform)label.RenderTransform).X = 14 * (1 - eased);
            label.Opacity = eased;
            Visibility visibility = _railSliding || progress > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
            if (label.Visibility != visibility) label.Visibility = visibility;
        }
        ApplyAccountCard(value);
        if (IsLoaded) SyncRailRegions();
    }

    private void OnRailSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ReferenceEquals(sender, NavigationSurface)) UpdateRailReveal();
        SyncRailRegions();
    }

    private void SyncRailRegions()
    {
        if (!IsLoaded || _disposed) return;
        if (_leftExpansionAllowance <= 0 || _farewellActive || _splashActive || _depthActive) {
            SyncSurfaceRegions();
            return;
        }
        // Width, height and the card gap all settle in the same layout pass. Publishing
        // a mix of old and new rectangles briefly moves the native frost off the rail.
        if (!NavigationSurface.IsArrangeValid || !AccountCardSurface.IsArrangeValid || !RailPresentation.IsArrangeValid) {
            if (!_railLayoutPending) {
                _railLayoutPending = true;
                LayoutUpdated += OnRailLayoutUpdated;
            }
            return;
        }
        if (_railLayoutPending) return;
        var regions = GetSurfaceRegions();
        UpdateSurfaceMask(regions);
        NotifyRegionsChanged(regions);
    }

    private bool _railLayoutPending;
    private void OnRailLayoutUpdated(object sender, EventArgs args)
    {
        LayoutUpdated -= OnRailLayoutUpdated;
        _railLayoutPending = false;
        SyncRailRegions();
    }

    private void SettleRailForWindowMotion()
    {
        if (!_railExpandMotion.IsRunning) return;
        _railExpandMotion.Snap(_railExpanded ? 1 : 0);
        NavigationSurface.UpdateLayout(); // Splash and farewell capture the arranged rail as their starting shape.
    }

    private void UpdateRailReveal()
    {
        // Keep the last reveal until WPF arranges the resting width; the native region can
        // be queried synchronously between the Width assignment and that layout pass.
        bool awaitingLayout = ReferenceEquals(RailPresentation.Clip, _railReveal) &&
            !NavigationSurface.IsArrangeValid && Math.Abs(NavigationSurface.ActualWidth - NavigationSurface.Width) > 1;
        if (!_railSliding && !awaitingLayout) {
            if (RailPresentation.Clip is null) return;
            RailPresentation.Clip = null;
            RailPresentationOffset.X = 0;
            NavigationSurface.SetPaintWidth(null);
            foreach (var (element, _) in _railButtonClips) element.Clip = null;
            return;
        }
        // The rail is laid out once at maximum width. Slide its left edge and reveal the
        // corresponding part while the right edge stays aligned with the workspace.
        double hidden = NavigationSurface.ActualWidth - _railVisibleWidth;
        RailPresentationOffset.X = hidden;
        _railReveal.Rect = new Rect(0, 0, _railVisibleWidth, NavigationSurface.ActualHeight);
        _railReveal.RadiusX = _railReveal.RadiusY = NavigationSurface.CornerRadius.TopLeft;
        if (!ReferenceEquals(RailPresentation.Clip, _railReveal)) RailPresentation.Clip = _railReveal;
        NavigationSurface.SetPaintWidth(_railVisibleWidth);
        foreach (var (element, clip) in _railButtonClips) {
            clip.Rect = new Rect(0, 0, Math.Max(0, element.ActualWidth - hidden), element.ActualHeight);
            if (!ReferenceEquals(element.Clip, clip)) element.Clip = clip;
        }
    }

    private void ApplyAccountPopover(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        AccountPopover.Opacity = p;
        AccountPopoverScale.ScaleX = AccountPopoverScale.ScaleY = 1;
        AccountPopoverTranslation.Y = MotionTokens.PopoverTravel * (1 - p);
        AccountPopover.Visibility = _accountOpen || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
        AccountPopover.IsHitTestVisible = _accountOpen;
    }

    private void ApplyHomeTransition(double value)
    {
        _homeProgress = Math.Clamp(value, 0, 1);
        // The right-hand home content fades independently of the sidebar's section transition.
        double homeOpacity = _state.IsHome ? Math.Clamp(_homeProgress / .6, 0, 1) : Math.Clamp((_homeProgress - .5) / .5, 0, 1);
        HomePanel.Opacity = homeOpacity;
        HomeTranslation.X = 0;
        HomePanel.Visibility = _state.IsHome || _homeProgress > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Hidden;
        HomePanel.IsHitTestVisible = _state.IsHome;
        ApplyExpansion(_expansionMotion?.Value ?? 0);
    }

    private void ApplyPageTransition(double value)
    {
        double exit = Math.Clamp(value / PageExitEnd, 0, 1);
        if (_awaitingPageContent) _currentPage.Apply(PageExitPose(_entryStart, exit));
        else if (_currentPage.Host.Content is not null)
        {
            double travel = Math.Clamp((value - _entryDelay) / (1 - _entryDelay), 0, 1.10);
            double fade = Math.Clamp((value - _entryDelay) / (PageEntryFadeEnd - _entryDelay), 0, 1);
            _currentPage.Apply(new PagePose(
                _entryStart.Opacity + (1 - _entryStart.Opacity) * SmoothPageFade(fade),
                _entryStart.Scale + (1 - _entryStart.Scale) * travel,
                _entryStart.Offset * (1 - travel)));
        }
        if (_alternatePage.Host.Content is null) return;
        _alternatePage.Apply(PageExitPose(_exitStart, exit));
        if (exit >= 1) ReleasePage(_alternatePage);
    }

    private PagePose PageExitPose(PagePose start, double exit)
    {
        double recede = 1 - (1 - exit) * (1 - exit);
        return new PagePose(start.Opacity * (1 - SmoothPageFade(exit)),
            start.Scale + (PageExitScale - start.Scale) * recede,
            start.Offset + (-PageExitTravel * _transitionDirection - start.Offset) * recede);
    }

    private static double SmoothPageFade(double value) => value * value * (3 - 2 * value);

    private void ApplyTitleTransition(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        NavigationButtons.Opacity = 1;
        NavigationButtons.Visibility = Visibility.Visible;
        NavigationButtons.IsHitTestVisible = true;
        BackTitlePanel.Opacity = p;
        BackTitleTranslation.X = -MotionTokens.LayerTravel * (1 - p);
        BackTitlePanel.Visibility = _state.CanGoBack || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
        // The back button's slot grows and shrinks with it, so the title glides instead of jumping 40 px at the end.
        double slot = Math.Clamp(value, 0, 1.1);
        BackTitlePanel.Width = 36 * slot;
        BackTitlePanel.Margin = new Thickness(0, 0, 4 * slot, 0);
        BackTitlePanel.IsHitTestVisible = _state.CanGoBack;
    }

    private void ApplyOptionsAvailability(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        ExpandButtonContainer.Opacity = p;
        ExpandAvailabilityScale.ScaleX = ExpandAvailabilityScale.ScaleY = 1;
        ExpandButton.Visibility = _state.LaunchOptionsAvailable || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Hidden;
        ExpandButtonContainer.IsHitTestVisible = _state.IsHome && _state.LaunchOptionsAvailable;
    }

    private void ArrangeHomeDeck()
    {
        if (HomeDeck.ActualWidth <= 0) return;
        bool compact = IsCompactViewport;
        PrimaryCard.Width = double.NaN;
        PrimaryCard.Height = double.NaN;
        InstanceImage.Width = InstanceImage.Height = 64;
        InstanceNameText.FontSize = 18;
        InstanceCenter.Margin = new Thickness(0);
        LaunchButton.Width = compact ? 180 : 190;
        LaunchButton.Height = 48;
        LaunchButton.Margin = new Thickness(0, 22, 0, 0);
        AuxiliaryCards.Width = compact ? 244 : 272;
        bool shortWindow = ActualHeight < 540;
        LaunchOptionsHeading.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        DependencyCard.Padding = new Thickness(14, shortWindow ? 7 : 10, 14, shortWindow ? 7 : 10);
        DependencyCheckBox.MinHeight = AutoFillCheckBox.MinHeight = LaunchLogCheckBox.MinHeight = shortWindow ? 28 : 36;
        ApplyExpansion(_expansionMotion.Value);
    }

    private void OnLaunchCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_expansionMotion.Value > 0 && _shownSidebar.Home) MakeRoomForOptions(_expansionMotion.Value);
    }

    private void UpdateSidebarSelection(bool immediate)
    {
        if (_disposed) return;
        FrameworkElement selected = SidebarPanel.Children.OfType<FrameworkElement>().FirstOrDefault(row => Equals(row.Tag, SelectedRowTag));
        if (selected is null || selected.ActualHeight <= 0)
        {
            _sidebarSelectionVisible = false;
            SidebarSelection.Opacity = 0;
            return;
        }
        // Layout offset, not TranslatePoint: rows may still carry their entrance rise (a render transform).
        double target = VisualTreeHelper.GetOffset(selected).Y + VisualTreeHelper.GetOffset(SidebarPanel).Y;
        SidebarSelection.Height = selected.ActualHeight;
        // The first appearance lands in place; later changes slide on the spring.
        _sidebarSelectionMotion.Retarget(target, immediate || !_sidebarSelectionVisible);
        _sidebarSelectionVisible = true;
        SidebarSelection.Opacity = 1;
    }

    private void SetSelectedNavigation(bool immediate)
    {
        int index = Math.Max(0, Array.IndexOf(NavigationOrder, _state.SelectedNavigationId));
        Button[] buttons = [NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther];
        TextBlock[] labels = [NavLaunchText, NavDownloadText, NavFavoritesText, NavLinkText, NavSettingsText, NavOtherText];
        Button selected = buttons[index];
        // The account page lives on its own card, outside the rail: while it is open the highlight simply fades out where
        // it is. The next page's highlight then fades in on its item instead of sliding back up from the account.
        if (_workspaceOpen)
        {
            index = -1;
            _navSelectionFade.Retarget(0, immediate);
        }
        else if (selected.ActualHeight > 0 && NavigationButtons.ActualHeight > 0)
        {
            bool hidden = _navSelectionFade.Target < .5;
            NavSelectionPresentation.Height = selected.ActualHeight;
            Rect slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(selected);
            _navigationMotion.Retarget(slot.Top + (slot.Height - selected.ActualHeight) / 2, immediate || hidden);
            _navSelectionFade.Retarget(1, immediate);
        }
        for (int i = 0; i < buttons.Length; i++)
        {
            FontWeight weight = i == index ? FontWeights.Medium : FontWeights.Normal;
            buttons[i].FontWeight = weight;
            labels[i].FontWeight = weight;
            AutomationProperties.SetItemStatus(buttons[i], i == index ? "当前页面" : string.Empty);
            buttons[i].SetResourceReference(Control.ForegroundProperty, i == index ? "GlassRailAccentBrush" : "GlassTextBrush");
            UpdateNavigationHover(buttons[i], immediate);
        }
    }

    private void NavigationButton_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _navigationHoverMotions.ContainsKey(button)) return;
        button.ApplyTemplate();
        _navigationHoverMotions.Add(button, new SpringMotion(button, 0,
            value => ApplyNavigationHover(button, value), MotionTokens.Reveal));
        button.IsEnabledChanged += NavigationButton_IsEnabledChanged;
        UpdateNavigationHover(button, ShouldSnapMotion);
    }

    private void NavigationButton_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        button.IsEnabledChanged -= NavigationButton_IsEnabledChanged;
        if (_navigationHoverMotions.Remove(button, out SpringMotion motion)) motion.Dispose();
    }

    private void NavigationButton_HoverChanged(object sender, MouseEventArgs e)
    {
        if (sender is Button button) UpdateNavigationHover(button);
    }

    private void NavigationButton_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Button button) UpdateNavigationHover(button, true);
    }

    private void UpdateNavigationHover(Button button, bool immediate = false)
    {
        if (_navigationHoverMotions.TryGetValue(button, out SpringMotion motion))
        {
            bool selected = AutomationProperties.GetItemStatus(button) == "当前页面";
            double target = button.IsEnabled && button.IsMouseOver ? (selected ? .45 : 1) : 0;
            motion.Retarget(target, immediate || _state.ReduceMotion || !button.IsLoaded);
        }
    }

    private static void ApplyNavigationHover(Button button, double value)
    {
        double progress = Math.Clamp(value, 0, 1);
        if (button.Template?.FindName("NavHoverLayer", button) is Border layer)
            layer.Opacity = progress;
        if (button.Template?.FindName("NavHoverTranslation", button) is TranslateTransform translation)
            translation.X = progress * 1.5;
    }

    private void ScheduleLayout()
    {
        if (_layoutPending || _disposed) return;
        _layoutPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _layoutPending = false;
            if (_disposed) return;
            UpdateWorkspaceSize();
            ArrangeHomeDeck();
            SetSelectedNavigation(ShouldSnapMotion);
            SyncSurfaceRegions();
        }));
    }

    // ---------- Startup splash ----------
    //
    // The window already has its final size; everything but the logo is transparent at first.
    // 1. The logo tile fades in at the window's bottom-right corner.
    // 2. It travels up the right edge to the top-right corner.
    // 3. The rail extends down from it along the right edge, then the whole rail glides left to its place; the path it
    //    sweeps becomes the body (solid frosted glass in the theme's tone).
    // 4. The large logo pops in, "PCL Living Fork" rises under it, then the loader; once the shell reports everything
    //    loaded (CompleteSplash), the splash fades into the real interface.
    // Every stage is an iOS-style spring and starts when the previous one is mostly settled; the window's visible
    // region follows the animated shapes frame by frame.

    private static readonly SpringParameters SplashRevealSpring = new(.55, .8);
    private static readonly SpringParameters SplashSlideSpring = new(.62, .84);
    private static readonly SpringParameters SplashLogoSpring = new(.5, .68);
    private static readonly SpringParameters SplashTextSpring = new(.45, .82);
    private static readonly SpringParameters SplashExitSpring = new(.42, 1);
    private const double SplashTile = 62;           // the rail header that holds the logo
    private const double SplashMaxSeconds = 6;      // never hold the interface back longer than this

    private bool _splashRequested, _splashActive, _splashReady, _splashExiting;
    private System.Diagnostics.Stopwatch _splashClock;
    private double _splashTime, _splashLastFrame = double.NaN;
    private SpringMotion _splashFade, _splashRise, _splashReveal, _splashSlide, _splashText, _splashLoader;
    private SpringValue _splashLogo, _splashExit;
    private readonly TranslateTransform _splashRailShift = new();
    // The account card glides left with the rail (it stays at the foot while the tile climbs the right edge).
    private readonly TranslateTransform _splashCardShift = new();
    private double _splashStartX, _splashStartY;
    private SolidColorBrush _splashRailTone;

    private bool _skipSplashIntro;
    /// <summary>True while the startup splash is showing.</summary>
    public bool IsSplashing => _splashActive;
    /// <summary>The splash has finished its entrance and is showing its loader.</summary>
    public bool IsSplashLoading => _splashActive && !_splashExiting && !IsSplashHeld && _splashLoader is { Value: > .85 };
    /// <summary>True from the splash request until it has finished (the native backdrop is held back meanwhile).</summary>
    public bool HoldsBackdrop => _splashRequested && !_splashActive;
    /// <summary>Raised when the splash has gone and the interface is fully shown.</summary>
    public event EventHandler SplashFinished;
    /// <summary>Raised when the splash starts drawing (its shapes now carry the native blur).</summary>
    public event EventHandler SplashStarted;

    /// <summary>Requests the startup splash; it starts when the view is loaded. Ignored with reduced motion.</summary>
    public void BeginSplash(bool skipIntro = false)
    {
        if (_splashActive || _splashRequested) return;
        _skipSplashIntro = skipIntro || PerformanceMode;
        if (!MotionPreferences.AllowsStartupAnimation ||
            (!_skipSplashIntro && (_state.ReduceMotion || !MotionPreferences.AllowsAnimation))) return;
        _splashReady = false;
        _splashTideShown = 0;
        SplashProgress = 0;
        if (_skipSplashIntro) SplashStageText = "正在加载";
        SettleRailForWindowMotion();
        _splashRequested = true;
        // The splash uses a rectangular envelope for its moving surfaces. Only the
        // individual splash panels may paint a fallback inside that envelope.
        ShellRoot.Background = Brushes.Transparent;
        Opacity = 0; // revealed by StartSplash with the splash's own first frame
        if (IsLoaded) StartSplash();
    }

    /// <summary>Readiness lets the loading phase finish once the visible progress has filled.</summary>
    public void CompleteSplash()
    {
        _splashReady = true;
        if (_skipSplashIntro) SplashProgress = 1;
    }
    // Closing: the window buttons fade away, the body folds leftwards into the rail and vanishes, then the rail fades
    // out; the window closes once everything has gone. Each stage starts while the previous one is finishing.
    private bool _farewellActive;
    private DispatcherOperation _farewellDraw;
    private SpringMotion _byeControls, _byeBody, _byeRail;
    private Action _farewellDone;
    private IReadOnlyList<GlassWindowRegion> _farewellSurfaces = Array.Empty<GlassWindowRegion>();
    private IReadOnlyList<GlassWindowRegion> _farewellBackdrop = Array.Empty<GlassWindowRegion>();
    public bool IsClosing => _farewellActive;
    /// <summary>Raised each closing frame with how far the overlays above the interface should have faded (0..1).</summary>
    public event Action<double> FarewellOverlayFade;

    /// <summary>Plays the closing animation and then runs <paramref name="done"/>; false when it cannot play.</summary>
    public bool BeginFarewell(Action done)
    {
        if (_farewellActive) return true;
        if (_splashActive || _splashRequested || !MotionPreferences.AllowsAnimation || !IsLoaded || BodyFrame.ActualWidth <= 0) return false;
        SettleRailForWindowMotion();
        _farewellSurfaces = GetSurfaceRegions();
        _farewellBackdrop = GetDesktopBackdropRegions();
        _farewellActive = true;
        _farewellDone = done;
        IsHitTestVisible = false;
        _byeControls = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.28, 1));
        _byeBody = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.46, 1));
        _byeRail = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.5, 1)); // rolls up, then breathes out
        _byeControls.Retarget(1);
        RollFarewellGlitch();
        return true;
    }

    private void QueueFarewellDraw()
    {
        if (!_farewellActive || _farewellDraw?.Status == DispatcherOperationStatus.Pending) return;
        _farewellDraw = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _farewellDraw = null;
            ApplyFarewell();
        }));
    }

    private void ApplyFarewell()
    {
        if (!_farewellActive || _byeControls is null || _byeBody is null || _byeRail is null) return;
        double controls = Math.Clamp(_byeControls.Value, 0, 1), body = Math.Clamp(_byeBody.Value, 0, 1), rail = Math.Clamp(_byeRail.Value, 0, 1);
        if (controls > .6 && _byeBody.Target < 1) _byeBody.Retarget(1);
        if (body > .85 && _byeRail.Target < 1) _byeRail.Retarget(1);
        bool finished = rail >= 1;
        if (finished) controls = body = 1;
        // 1. The button capsule fades out (shrinking a little, like a bubble).
        WindowControlsSurface.Opacity = 1 - controls;
        if (WindowControlsSurface.RenderTransform is not ScaleTransform bubble)
        {
            WindowControlsSurface.RenderTransformOrigin = new Point(.5, .5);
            WindowControlsSurface.RenderTransform = bubble = new ScaleTransform();
        }
        bubble.ScaleX = bubble.ScaleY = 1 - .22 * controls;
        // The music dock and its playlist go the same way, at the same time.
        ApplyMusicFarewell(controls);
        // 2. The body folds towards the rail: its right edge travels left, its content fading near the end.
        double width = BodyFrame.ActualWidth * (1 - body);
        Rect visible = width <= .5 ? Rect.Empty : new Rect(0, 0, width, BodyFrame.ActualHeight);
        _farewellBodyClip.Rect = visible;
        _farewellBodyClip.RadiusX = _farewellBodyClip.RadiusY = BodyFrame.CornerRadius.TopLeft;
        BodyFrame.Clip = visible.IsEmpty ? Geometry.Empty : _farewellBodyClip;
        BodyContentRoot.Opacity = 1 - Math.Clamp((body - .45) / .5, 0, 1);
        ApplyBodyFarewell(body, visible);
        // Dialogs, toasts and floating buttons sit above the body: they leave with the button capsule and the body.
        FarewellOverlayFade?.Invoke(Math.Max(controls, body));
        // 3. The rail rolls up into its header tile, which then breathes out.
        ApplyRailFarewell(rail);
        // Arrange the changed transforms before measuring them for both masks.
        UpdateLayout();
        int bodyIndex = -1;
        _farewellSurfaces = finished ? Array.Empty<GlassWindowRegion>() : GetFarewellSurfaces(visible, out bodyIndex);
        UpdateSurfaceMask(_farewellSurfaces);
        IReadOnlyList<GlassWindowRegion> blur = WallpaperImage.Source is null || bodyIndex < 0
            ? _farewellSurfaces
            : _farewellSurfaces.Where((_, index) => index != bodyIndex).ToArray();
        if (!blur.SequenceEqual(_farewellBackdrop)) { _farewellBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
        if (finished && _farewellDone is { } done)
        {
            _farewellDone = null;
            _farewellDraw = Dispatcher.BeginInvoke(DispatcherPriority.Background, done);
        }
    }

    /// <summary>Brings the interface back when closing was refused after the animation (e.g. a file operation still running).</summary>
    public void CancelFarewell()
    {
        if (!_farewellActive) return;
        _farewellActive = false;
        _glitch?.Stop();
        StopFarewellFrames();
        WindowControlsSurface.Opacity = 1;
        WindowControlsSurface.RenderTransform = null;
        ApplyMusicFarewell(0);
        BodyContentRoot.Opacity = 1;
        NavigationSurface.Opacity = 1;
        ResetFarewellDecor();
        FarewellOverlayFade?.Invoke(0);
        BodyFrame.Clip = null;
        _lastBodyClipKey = null;
        _farewellSurfaces = _farewellBackdrop = Array.Empty<GlassWindowRegion>();
        IsHitTestVisible = true;
        UpdateLayout();
        SyncSurfaceRegions();
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopFarewellFrames()
    {
        if (_farewellDraw?.Status == DispatcherOperationStatus.Pending) _farewellDraw.Abort();
        _farewellDraw = null;
        _farewellDone = null;
        _byeControls?.Dispose();
        _byeBody?.Dispose();
        _byeRail?.Dispose();
        _byeControls = _byeBody = _byeRail = null;
    }

    private IReadOnlyList<GlassWindowRegion> GetFarewellSurfaces(Rect body, out int bodyIndex)
    {
        bodyIndex = -1;
        IReadOnlyList<GlassWindowRegion> surfaces = GetSurfaceRegions();
        if (surfaces.Count < 3) return Array.Empty<GlassWindowRegion>();
        var regions = new List<GlassWindowRegion>(surfaces.Count);
        if (NavigationSurface.Opacity > .001 && NavigationSurface.Clip is RectangleGeometry rail)
            regions.Add(new(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect),
                rail.RadiusX * (_railBreath?.ScaleX ?? 1), NavigationSurface.Opacity));
        if (!body.IsEmpty) {
            bodyIndex = regions.Count;
            regions.Add(new(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft, BodyContentRoot.Opacity));
        }
        if (WindowControlsSurface.Opacity > .001)
            regions.Add(surfaces[2] with {
                CornerRadius = surfaces[2].CornerRadius * ((ScaleTransform)WindowControlsSurface.RenderTransform).ScaleX,
                Opacity = WindowControlsSurface.Opacity
            });
        // The music dock and playlist (their regions already carry the fading opacity and shrinking bounds).
        for (int index = 3; index < surfaces.Count; index++)
            if (surfaces[index].Opacity > .001) regions.Add(surfaces[index]);
        return regions;
    }

    private void StartSplash()
    {
        try { StartSplashCore(); }
        catch (Exception) { AbortSplash(); }
    }

    // Whatever goes wrong, the interface comes up as if there had been no splash.
    private void AbortSplash()
    {
        Opacity = 1;
        try { FinishSplash(); }
        catch (Exception error) { Logger.Warn(error, "恢复启动界面失败"); }
    }

    private void StartSplashCore()
    {
        if (!_splashRequested || _splashActive) return;
        UpdateLayout();
        if (NavigationSurface.ActualHeight <= 0 || BodyFrame.ActualWidth <= 0) return;
        _splashRequested = false; // only once it can actually start (layout may not be ready on the first call)
        _splashActive = true;
        SetSplashUnderlay(0);
        if (AppLogoImage.Source is null)
        {
            try { AppLogoImage.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
            catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { }
        }
        // A separate instance: the logo's colour is a DynamicResource, which resolves through the one element a drawing is
        // attached to — sharing the rail's instance left the large logo without a brush (invisible).
        try { SplashLogo.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { SplashLogo.Source = AppLogoImage.Source; }
        SplashLayer.Visibility = Visibility.Visible;
        SplashLayer.Opacity = 1;
        SplashGlass.Opacity = 1;
        SplashStatusContent.Opacity = 1;
        BeginSplashDecor();
        // The travelling rail carries only the logo. Its navigation items arrive with the interface.
        foreach (UIElement item in RailItems) item.Opacity = 0;
        // Start: the rail stands against the body's right edge, its tile at the bottom.
        Point railAt = NavigationSurface.TranslatePoint(new Point(0, 0), this);
        Point bodyRight = BodyFrame.TranslatePoint(new Point(BodyFrame.ActualWidth, 0), this);
        _splashStartX = bodyRight.X - NavigationSurface.ActualWidth - railAt.X;
        _splashStartY = NavigationSurface.ActualHeight - SplashTile;
        NavigationSurface.RenderTransform = _splashRailShift;
        NavigationSurface.IsHitTestVisible = false;
        // Cache the travelling rail's tint while the native blur follows its moving region underneath.
        NavigationSurface.SetResourceReference(Border.BackgroundProperty, "GlassSplashBrush");
        NavigationSurface.CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = true };
        CancelAccountCardShuffle();
        ApplySplashAccount(0);
        // The account card appears with the tile, as the foot of the column at the bottom right: the tile climbs away
        // from it, the rail unrolls back down to it, and the two glide left together. It wears the rail's splash tone.
        AccountCardSurface.Opacity = 0;
        AccountCardSurface.IsHitTestVisible = false;
        AccountCardSurface.RenderTransform = _splashCardShift;
        AccountCardSurface.SetResourceReference(Border.BackgroundProperty, "GlassSplashBrush");
        RegionsChanged?.Invoke(this, EventArgs.Empty);
        WindowControlsSurface.Opacity = 0;
        // Every spring advances at most one 40 fps step per rendered frame, so a busy startup pauses the splash
        // instead of letting its first stages run out unseen.
        const double frameCap = 1 / 40d;
        // SplashFrame commits visuals once. Each spring only advances its own state.
        // Skipping window motion leaves the logo's own loading animation intact.
        double entered = _skipSplashIntro ? 1 : 0;
        _splashFade = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = frameCap };
        _splashRise = new SpringMotion(this, entered, static _ => { }, SplashSlideSpring) { MaxFrameSeconds = frameCap };
        _splashReveal = new SpringMotion(this, entered, static _ => { }, SplashRevealSpring) { MaxFrameSeconds = frameCap };
        _splashSlide = new SpringMotion(this, entered, static _ => { }, SplashSlideSpring) { MaxFrameSeconds = frameCap };
        _splashLogo = new SpringValue(0, SplashLogoSpring);
        _splashText = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = frameCap };
        _splashLoader = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = frameCap };
        _splashExit = new SpringValue(0, SplashExitSpring);
        SplashLoader.IsActive = _skipSplashIntro;
        _splashClock = System.Diagnostics.Stopwatch.StartNew();
        _splashTime = 0; _splashLastFrame = double.NaN;
        ApplySplash();
        Opacity = 1;
        SplashStarted?.Invoke(this, EventArgs.Empty);
        if (!_skipSplashIntro) RollStartupGlitch();
        CompositionTarget.Rendering += OnSplashFrame;
    }

    // Starts each stage once the previous one is mostly in place, and the exit once loading has finished.
    private void OnSplashFrame(object sender, EventArgs args)
    {
        try { SplashFrame(); }
        catch (Exception) { AbortSplash(); }
    }

    private void SplashFrame()
    {
        // Splash time counts rendered frames (each at most 1/40 s), not wall-clock time.
        double now = _splashClock.Elapsed.TotalSeconds;
        double frameStep = double.IsNaN(_splashLastFrame) ? 0 : Math.Clamp(now - _splashLastFrame, 0, 1 / 40d);
        if (_skipSplashIntro) _splashTime = now;
        else _splashTime += frameStep;
        _splashLastFrame = now;
        double t = _splashTime;
        if (t > .12 && _splashFade.Target < 1) _splashFade.Retarget(1);
        if (_splashFade.Value > .8 && _splashRise.Target < 1) _splashRise.Retarget(1);
        if (_splashRise.Value > .85 && _splashReveal.Target < 1) _splashReveal.Retarget(1);
        if (_splashReveal.Value > .85 && _splashSlide.Target < 1) _splashSlide.Retarget(1);
        if (_splashSlide.Value > .78 && _splashLogo.Target < 1) _splashLogo.Retarget(1);
        // Advance with the existing loading frames, including when ordinary UI motion is suppressed.
        if (!_splashLogo.IsAtRest && frameStep > 0) _splashLogo.Advance(frameStep);
        if (_splashExiting && frameStep > 0) _splashExit.Advance(frameStep);
        if (_splashLogo.Value > .55 && _splashText.Target < 1) _splashText.Retarget(1);
        if (_splashText.Value > .6 && _splashLoader.Target < 1) { _splashLoader.Retarget(1); SplashLoader.IsActive = true; }
        // While loading, the resting rail fills with water up to the load progress, its percentage written across it.
        if (_splashLoader.Value > .5 && !_splashExiting)
        {
            if (_splashTide is null)
            {
                NavigationSurface.CacheMode = null; // the rail is at rest now; the water animates inside it
                // The water fills the whole rail (behind the logo); the figure stands on its side in the rail's middle.
                _splashTide = new global::PCL.GlassTideProgress(NavigationSurface.CornerRadius.TopLeft) { IsHitTestVisible = false, PosterFigure = true };
                Grid.SetRow(_splashTide, 0); Grid.SetRowSpan(_splashTide, 3);
                NavigationRailContent.Children.Insert(0, _splashTide);
                _splashTideStart = t;
                _splashTide.Update(true, 0, string.Empty); // the water starts empty
            }
            // Rises at a steady pace (full in about 1.6 s) but never above the real progress, so it always reads as a fill.
            _splashTideShown = Math.Min(Math.Clamp(SplashProgress, 0, 1), (t - _splashTideStart) / 1.6);
            _splashTide.Update(true, _splashTideShown, string.Empty);
        }
        bool entered = _splashLoader.Value > .85;
        bool filled = _splashTideShown >= .995; // the rail's water shows the interface is ready
        // The first-run guide may hold the splash here and show its pages on it (see GlassLauncherView.Onboarding).
        if (!_splashExiting && (entered && _splashReady && (_skipSplashIntro || t > 2.2) && filled || now > SplashMaxSeconds + 4) && !HoldSplash())
        {
            // Only the window entrance is optional. The loading scene always hands off to the workspace.
            _splashExiting = true;
            _splashTide?.Update(true, 1, string.Empty);
            // The rail is at rest from here on: render it live again before the tone starts changing.
            NavigationSurface.CacheMode = null;
            if (SplashGlass.Background is SolidColorBrush tone)
                NavigationSurface.Background = AccountCardSurface.Background = _splashRailTone = new SolidColorBrush(tone.Color);
            _splashExit.Retarget(1);
        }
        // Halfway through loading (the rail's percentage), the startup glitch (when rolled) breaks in over the splash.
        if (!_skipSplashIntro && _splashTideShown >= .5) PlayStartupGlitch();
        if (_splashExiting && _splashExit.Value > .995) { FinishSplash(); return; }
        ApplySplash();
    }

    private void ApplySplash()
    {
        if (!_splashActive || _splashFade is null || _splashRise is null || _splashReveal is null || _splashSlide is null || _splashLogo is null ||
            _splashText is null || _splashLoader is null || _splashExit is null) return;
        double reveal = _splashReveal.Value, slide = _splashSlide.Value;
        // Stages 1-2: the tile fades in at the bottom-right and travels up the right edge.
        NavigationSurface.Opacity = Math.Clamp(_splashFade.Value, 0, 1);
        _splashRailShift.Y = _splashStartY * (1 - _splashRise.Value);
        // Stage 3: the rail extends down from the tile, then glides left.
        double height = NavigationSurface.ActualHeight;
        double visible = SplashTile + (height - SplashTile) * Math.Clamp(reveal, 0, 1.04);
        _splashRailShift.X = _splashStartX * (1 - slide);
        _splashCardShift.X = _splashRailShift.X;
        AccountCardSurface.Opacity = NavigationSurface.Opacity;
        NavigationSurface.Clip = new RectangleGeometry(new Rect(0, 0, NavigationSurface.ActualWidth, Math.Min(height, Math.Max(SplashTile, visible))),
            NavigationSurface.CornerRadius.TopLeft, NavigationSurface.CornerRadius.TopLeft);
        // Stage 2: the body unfolds to the right of the moving rail, growing to its full width as the rail arrives.
        Rect body = SplashBodyRect();
        if (body.Width <= 0) BodyFrame.Clip = Geometry.Empty;
        else
        {
            Geometry revealed = new RectangleGeometry(body, BodyFrame.CornerRadius.TopLeft, BodyFrame.CornerRadius.TopLeft);
            if (_controlsCutout is { } notch && body.IntersectsWith(notch.Rect))
                revealed = new CombinedGeometry(GeometryCombineMode.Exclude, revealed, new RectangleGeometry(notch.Rect, notch.Radius, notch.Radius));
            BodyFrame.Clip = revealed;
        }
        // The existing exit spring drives both the logo's depth pose and the staggered workspace reveal.
        double exit = Math.Clamp(_splashExit.Value, 0, 1);
        double logoDepth = SplashSegment(exit, 0, .72);
        double workspace = SplashSegment(exit, .50, 1);
        if (_splashExiting) ApplySplashAccount(workspace);
        double logo = _splashLogo.Value;
        SplashLogo.Opacity = Math.Clamp(logo * 1.4, 0, 1) * (1 - SplashSegment(exit, .10, .72));
        SplashLogoScale.ScaleX = SplashLogoScale.ScaleY = (.6 + .4 * logo) * (1 + .68 * logoDepth);
        SplashStatusContent.Opacity = 1 - SplashSegment(exit, 0, .48);
        double text = _splashText.Value;
        SplashTitle.Opacity = Math.Clamp(text, 0, 1);
        SplashTitleShift.Y = 14 * (1 - text);
        SplashLoader.Opacity = Math.Clamp(_splashLoader.Value, 0, 1);
        if (SplashStage.HasAnimatedProperties == false) SplashStage.Opacity = Math.Clamp(_splashLoader.Value, 0, 1);
        // The loader gives way first. As the enlarged logo disappears, reveal the workspace in place.
        SplashGlass.Opacity = 1 - workspace;
        SetSplashUnderlay(workspace);
        // The rail's tone glides from the splash glass to its own chrome while the splash leaves, so restoring the
        // chrome resource at the end changes nothing visible (an abrupt swap read as a flash of the blur).
        if (_splashRailTone is not null && SplashGlass.Background is SolidColorBrush from && TryFindResource("GlassChromeBrush") is SolidColorBrush to)
            _splashRailTone.Color = LerpColor(from.Color, to.Color, workspace);
        WindowControlsSurface.Opacity = _skipSplashIntro ? 1 : Math.Clamp(logo, 0, 1);
        ApplySplashDecor();
        IReadOnlyList<GlassWindowRegion> blur = SplashBackdropRegions();
        if (!blur.SequenceEqual(_lastSplashBackdrop)) { _lastSplashBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
    }

    private static double SplashSegment(double progress, double start, double end) => Math.Clamp((progress - start) / (end - start), 0, 1);

    private void ApplySplashAccount(double progress)
    {
        AccountAvatarContent.Opacity = progress;
        SplashAccountLoader.Opacity = 1 - progress;
        bool loading = progress < 1;
        if (SplashAccountLoader.IsActive == loading) return;
        SplashAccountLoader.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        SplashAccountLoader.IsActive = loading;
    }

    private void SetSplashUnderlay(double opacity)
    {
        ApplicationBackdrop.Opacity = opacity;
        WorkspaceContentLayer.Opacity = opacity;
        WorkspaceContentLayer.IsHitTestVisible = opacity >= 1;
    }

    // The body's revealed part, in BodyFrame coordinates: the path the rail has swept, from its right edge to the
    // body's right edge.
    private Rect SplashBodyRect()
    {
        if (_splashSlide is null || _splashSlide.Value <= .001) return Rect.Empty;
        double railRight = NavigationSurface.TranslatePoint(new Point(NavigationSurface.ActualWidth, 0), BodyFrame).X;
        double left = Math.Clamp(railRight, 0, BodyFrame.ActualWidth);
        double width = BodyFrame.ActualWidth - left;
        return width <= 1 ? Rect.Empty : new Rect(left, 0, width, BodyFrame.ActualHeight);
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromArgb(Mix(from.A, to.A), Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private IReadOnlyList<GlassWindowRegion> SplashRegions()
    {
        var regions = new List<GlassWindowRegion>(2);
        if (NavigationSurface.Clip is RectangleGeometry rail && !rail.Rect.IsEmpty)
            regions.Add(new GlassWindowRegion(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect), NavigationSurface.CornerRadius.TopLeft));
        Rect body = SplashBodyRect();
        if (!body.IsEmpty && body.Width > 1)
            regions.Add(new GlassWindowRegion(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft));
        if (_splashExiting)
            regions.Add(new GlassWindowRegion(WindowControlsSurface.TransformToAncestor(this).TransformBounds(new Rect(WindowControlsSurface.RenderSize)), WindowControlsChrome.CornerRadius.TopLeft));
        return regions;
    }

    private void FinishSplash()
    {
        CompositionTarget.Rendering -= OnSplashFrame;
        if (!_splashRequested && !_splashActive && SplashLayer.Visibility != Visibility.Visible) return;
        _splashRequested = _splashActive = _splashExiting = false;
        _splashRailTone = null;
        SplashLayer.Visibility = Visibility.Collapsed;
        SetSplashUnderlay(1);
        ApplySplashAccount(1);
        try {
            foreach (SpringMotion motion in new[] { _splashFade, _splashRise, _splashReveal, _splashSlide, _splashText, _splashLoader }) motion?.Dispose();
            NavigationSurface.Opacity = 1;
            SplashLoader.IsActive = false;
            NavigationSurface.ClearValue(UIElement.ClipProperty);
            NavigationSurface.CacheMode = null;
            NavigationSurface.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
            NavigationSurface.RenderTransform = Transform.Identity;
            NavigationSurface.IsHitTestVisible = true;
            AccountCardSurface.Opacity = 1;
            AccountCardSurface.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
            AccountCardSurface.IsHitTestVisible = true;
            AccountCardSurface.RenderTransform = Transform.Identity;
            _splashCardShift.X = 0;
            WindowControlsSurface.Opacity = 1;
            if (_splashTide is global::PCL.GlassTideProgress tide)
            {
                _splashTide = null;
                tide.Update(false, 1, string.Empty);
                if (_skipSplashIntro) NavigationRailContent.Children.Remove(tide);
                else {
                    var removal = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    removal.Tick += (_, _) => { removal.Stop(); NavigationRailContent.Children.Remove(tide); };
                    removal.Start();
                }
            }
            EndSplashDecor();
            RevealRailItems();
            BodyFrame.Clip = null;
            _lastBodyClipKey = null; // let the window-controls cutout rebuild the body clip
            SyncSurfaceRegions();
            ShellRoot.SetResourceReference(Panel.BackgroundProperty, "GlassWindowBrush");
            RegionsChanged?.Invoke(this, EventArgs.Empty);
        } finally {
            _skipSplashIntro = false;
            SplashFinished?.Invoke(this, EventArgs.Empty);
            PlayStartupGlitch();
        }
    }

    // Easter egg: now and then (about one start in four) the window glitches halfway through the loading splash, or during the
    // closing animation. A window that glitched on the way in is much more likely to glitch on the way out. Never with reduced motion.
    // It only draws over the interface: loading and closing go on underneath at their usual pace.
    private const double StartupGlitchChance = .23, CloseGlitchChance = .23, CloseGlitchChanceAfterStartup = .42;
    private static bool s_glitchedAtStartup;
    private PCL.GlassWindowGlitch _glitch;
    private PCL.GlassWindowGlitch Glitch => _glitch ??= new PCL.GlassWindowGlitch(ShellRoot, WorkspaceGrid);
    private bool GlitchAllowed => MotionPreferences.AllowsAnimation && !_state.ReduceMotion && IsLoaded && IsVisible;

    private static bool RollGlitch(double chance, string moment)
    {
#if DEBUG
        // PCL_GLITCH=start|close|both forces the effect in development builds.
        string forced = Environment.GetEnvironmentVariable("PCL_GLITCH");
        if (!string.IsNullOrEmpty(forced)) return forced == "both" || forced == moment;
#endif
        return Random.Shared.NextDouble() < chance;
    }

    private void RollStartupGlitch()
    {
        try
        {
            if (!GlitchAllowed || !RollGlitch(StartupGlitchChance, "start")) return;
            s_glitchedAtStartup = true;
            // Decided now, played when loading reaches 50 % (see SplashFrame).
            _startupGlitchPending = true;
        }
        catch (Exception) { }
    }

    private bool _startupGlitchPending;

    private void PlayStartupGlitch()
    {
        if (!_startupGlitchPending) return;
        _startupGlitchPending = false;
        try { if (GlitchAllowed && !IsClosing) Glitch.Play(TimeSpan.FromMilliseconds(700)); }
        catch (Exception) { }
    }

    // The window tears while it folds away; the closing animation itself keeps its timing.
    private void RollFarewellGlitch()
    {
        try
        {
            if (!GlitchAllowed || !RollGlitch(s_glitchedAtStartup ? CloseGlitchChanceAfterStartup : CloseGlitchChance, "close")) return;
            _glitch?.Stop();
            Glitch.Play(TimeSpan.FromMilliseconds(560));
        }
        catch (Exception)
        {
            _glitch?.Stop();
        }
    }

    /// <summary>Startup progress for the local instance selection and first workspace; set by the shell.</summary>
    public double SplashProgress { get; set; }

    /// <summary>The loading stage shown under the splash loader (crossfades when it changes).</summary>
    public string SplashStageText
    {
        get => _splashStageTarget;
        set
        {
            if (value == _splashStageTarget) return;
            _splashStageTarget = value ?? string.Empty;
            if (!_splashActive || !MotionPreferences.AllowsAnimation) { SplashStage.Text = _splashStageTarget; return; }
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fadeOut.Completed += (_, _) =>
            {
                SplashStage.Text = _splashStageTarget;
                SplashStage.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
            };
            SplashStage.BeginAnimation(OpacityProperty, fadeOut);
        }
    }
    private string _splashStageTarget = string.Empty;
    private global::PCL.GlassTideProgress _splashTide;
    private double _splashTideStart, _splashTideShown;

    // The rail's own items, top to bottom: page icons, the selection box and the collapse toggle.
    // The account card is its own surface with its own entrance (it settles in as the splash rail arrives) and exit.
    private FrameworkElement[] RailItems => new FrameworkElement[] { NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther, NavSelectionPresentation, RailToggleButton };

    // One after another from the top, each settles from slightly in front of the rail (larger, transparent) to its
    // place on an iOS-like spring; elements that already carry their own transform only fade.
    private void RevealRailItems()
    {
        FrameworkElement[] items = RailItems;
        if (_skipSplashIntro || !MotionPreferences.AllowsAnimation) { foreach (UIElement item in items) item.Opacity = 1; return; }
        for (int index = 0; index < items.Length; index++)
        {
            FrameworkElement item = items[index];
            bool scalable = item.RenderTransform is null || item.RenderTransform == Transform.Identity;
            ScaleTransform? depth = null;
            if (scalable)
            {
                depth = new ScaleTransform(1.25, 1.25);
                item.RenderTransformOrigin = new Point(.5, .5);
                item.RenderTransform = depth;
            }
            SpringMotion? motion = null;
            motion = new SpringMotion(item, 0, value =>
            {
                item.Opacity = Math.Clamp(value * 1.2, 0, 1);
                if (depth is not null) depth.ScaleX = depth.ScaleY = 1.25 - .25 * value;
                if (Math.Abs(value - 1) < .002 && motion is { IsRunning: false })
                {
                    if (depth is not null && ReferenceEquals(item.RenderTransform, depth)) item.RenderTransform = Transform.Identity;
                    motion.Dispose();
                }
            }, new SpringParameters(.46, .8));
            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120 + 55 * index) };
            delay.Tick += (_, _) => { delay.Stop(); motion.Retarget(1); };
            delay.Start();
        }
    }

    private void SyncSurfaceRegions()
    {
        var regions = GetSurfaceRegions();
        UpdateWallpaperClip(regions);
        NotifyRegionsChanged(regions);
    }

    private void NotifyRegionsChanged(IReadOnlyList<GlassWindowRegion> regions = null)
    {
        if (!IsLoaded) return;
        regions ??= GetSurfaceRegions();
        bool animating = IsRailAnimating;
        if (_lastRailAnimating == animating && _lastRegions.Count == regions.Count && _lastRegions.SequenceEqual(regions)) return;
        _lastRailAnimating = animating;
        _lastRegions = regions;
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        global::PCL.AccountCardPictures.Changed += AccountCardPictureChanged;
        if (_accountCardKey is { } key && global::PCL.AccountCardPictures.TryGetCached(key, out var picture) &&
            !ReferenceEquals(AccountCardImage.Source, picture)) SetAccountCardPicture(picture);
        if (AppLogoImage.Source is null)
        {
            try { AppLogoImage.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
            catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { }
        }
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        global::PCL.AccountCardPictures.Changed -= AccountCardPictureChanged;
        WindowControlsBodyBrush.Visual = null;
    }

    private void OnViewIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) {
            UpdateWallpaperClip();
        } else {
            WindowControlsBodyBrush.Visual = null;
        }
    }

    private double SecondaryWidth(bool wide) => wide ? 284 + 20 * WorkspaceWidthProgress : 230 + 24 * WorkspaceWidthProgress;

    private readonly ScaleTransform _secondaryWidthScale = new();
    // Undo the width stretch for what the glass holds, so text and icons keep their shape while the edge moves.
    private readonly ScaleTransform _secondaryContentUnstretch = new(), _accountContentUnstretch = new();
    private readonly TranslateTransform _mainColumnWidthOffset = new();
    private SpringMotion _columnMotion;
    private double _columnTarget = double.NaN;

    private void SetSecondaryColumnWidth(double width, bool animate)
    {
        if (Math.Abs(_columnTarget - width) < .01) return;
        double current = _columnMotion?.Value ?? SecondaryColumn.Width.Value;
        _columnTarget = width;
        // Lay the columns out once. Render transforms keep the sidebar edge and right page aligned as it moves.
        SecondaryColumn.Width = new GridLength(width);
        if (!animate)
        {
            if (_columnMotion is not null) _columnMotion.Snap(width);
            else ApplySecondaryColumnWidth(width);
            return;
        }
        _columnMotion ??= new SpringMotion(this, current, ApplySecondaryColumnWidth, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        _columnMotion.Retarget(width);
        ApplySecondaryColumnWidth(_columnMotion.Value);
    }

    private void ApplySecondaryColumnWidth(double width)
    {
        double offset = width - _columnTarget;
        double surfaceWidth = _columnTarget - SecondarySurface.Margin.Left - SecondarySurface.Margin.Right;
        double scale = 1 + offset / Math.Max(1, surfaceWidth);
        _secondaryWidthScale.ScaleX = scale;
        _mainColumnWidthOffset.X = AccountSceneTranslation.X = offset;
        // Only the glass stretches. Its contents are scaled back about their left edge, and their layout width follows
        // the moving edge (a negative right margin lets them grow past the target slot), so nothing jumps to its final
        // position on the first frame. Only the sidebar re-lays out; the page column keeps its one layout pass.
        double unstretch = 1 / Math.Max(.05, scale);
        _secondaryContentUnstretch.ScaleX = _accountContentUnstretch.ScaleX = unstretch;
        // SecondaryContent scales about its RenderTransformOrigin (.5): shift the centre back to its left edge.
        _secondaryContentUnstretch.CenterX = -SecondaryContent.RenderTransformOrigin.X * SecondaryContent.ActualWidth;
        double extra = Math.Abs(offset) < .5 ? 0 : Math.Round(offset);
        SetRightMargin(SecondaryContent, SecondaryContentInset - extra);
        SetRightMargin(AccountSideHost, -extra);
    }

    private const double SecondaryContentInset = 12;

    private static void SetRightMargin(FrameworkElement element, double right)
    {
        Thickness margin = element.Margin;
        if (Math.Abs(margin.Right - right) < .5) return;
        element.Margin = new Thickness(margin.Left, margin.Top, right, margin.Bottom);
    }

    private void UpdateWorkspaceSize()
    {
        double inset = WorkspaceInset;
        // Keep the content width stable when the floating actions appear.
        double right = FloatingActionRightInset + PCL.GlassFloatingAction.Diameter + 8 - WorkspaceGrid.Margin.Right - BodyFrame.BorderThickness.Right;
        MainContentGrid.Margin = new Thickness(inset, 0, right, 24);
        Thickness account = AccountSceneHost.Margin;
        AccountSceneHost.Margin = new Thickness(account.Left, account.Top, right, account.Bottom);
        SetSecondaryColumnWidth(SecondaryWidth(_state.IsHome || _workspaceOpen), animate: false);
        UpdateHeaderLayout();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateNavigationRows();
        UpdateWorkspaceSize();
        AccountPopover.HorizontalAlignment = HorizontalAlignment.Left;
        AccountPopover.VerticalAlignment = VerticalAlignment.Bottom;
        AccountPopover.Margin = new Thickness(84 + _leftExpansionAllowance, 0, 0, 16);
        AccountPopover.MaxHeight = Math.Max(160, ActualHeight - 40);
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    internal void UpdateNavigationRows()
    {
        double height = ActualHeight > 0 && ActualHeight < 515 ? 44 : (double)Resources["WorkspaceNavRowHeight"];
        foreach (Button button in NavigationButtons.Children.OfType<Button>())
        {
            var row = NavigationButtons.RowDefinitions[Grid.GetRow(button)];
            var size = new GridLength(button.Visibility == Visibility.Visible ? height : 0);
            if (row.Height != size) row.Height = size;
        }
    }

    private void UpdateHeaderLayout()
    {
        bool hasPageHeading = !_state.IsHome;
        double inset = WorkspaceInset;
        PageHeaderRow.Height = new GridLength(hasPageHeading ? 88 : 60);
        PageHeading.VerticalAlignment = hasPageHeading ? VerticalAlignment.Top : VerticalAlignment.Center;
        // Page headings share one baseline below the caption while retaining its click area.
        PageHeading.Margin = new Thickness(inset, hasPageHeading ? 40 : 0, 100, 0);
    }

    private void UpdateWallpaperClip(IReadOnlyList<GlassWindowRegion> regions = null)
    {
        if (MainSurface.ActualWidth <= 0 || MainSurface.ActualHeight <= 0) return;
        UpdateSurfaceMask(_farewellActive ? _farewellSurfaces : regions ?? GetSurfaceRegions());
        if (BodyContentRoot.ActualWidth > 0 && BodyContentRoot.ActualHeight > 0)
        {
            Rect innerBounds = new(BodyContentRoot.RenderSize);
            double innerRadius = Math.Max(0, BodyFrame.CornerRadius.TopRight - Math.Max(BodyFrame.BorderThickness.Right, BodyFrame.BorderThickness.Top));
            if (_bodyContentClip.Rect != innerBounds) _bodyContentClip.Rect = innerBounds;
            if (_bodyContentClip.RadiusX != innerRadius) _bodyContentClip.RadiusX = _bodyContentClip.RadiusY = innerRadius;
            if (!ReferenceEquals(BodyContentRoot.Clip, _bodyContentClip))
                BodyContentRoot.Clip = _bodyContentClip;
        }
        if (IsVisible && WindowControlsWallpaperFrost.Visibility == Visibility.Visible &&
            BodyFrame.ActualWidth > 0 && BodyFrame.ActualHeight > 0 &&
            BodyContentRoot.ActualWidth > 0 && BodyContentRoot.ActualHeight > 0 &&
            WindowControlsSurface.ActualWidth > 0 && WindowControlsSurface.ActualHeight > 0)
        {
            Rect capsuleBounds = new(WindowControlsSurface.RenderSize);
            double capsuleRadius = WindowControlsChrome.CornerRadius.TopLeft;
            if (_controlsWallpaperClip.Rect != capsuleBounds) _controlsWallpaperClip.Rect = capsuleBounds;
            if (_controlsWallpaperClip.RadiusX != capsuleRadius) _controlsWallpaperClip.RadiusX = _controlsWallpaperClip.RadiusY = capsuleRadius;
            if (!ReferenceEquals(WindowControlsWallpaperFrost.Clip, _controlsWallpaperClip))
                WindowControlsWallpaperFrost.Clip = _controlsWallpaperClip;

            const double blurPad = 36;
            MusicDockSurface.UpdateBackdrop(BodyFrame, BodyBackdropLayer);
            // The playlist overlaps the workspace. Its frosted slice needs the painted page,
            // including the frame's background underneath translucent cards and wallpaper.
            _musicDockCompanion?.UpdateBackdrop(BodyFrame, BodyFrame);
            UpdatePlaylistCutout(_musicDockCompanion);
            Rect bodyInControls = BodyFrame.TransformToVisual(WindowControlsSurface).TransformBounds(new Rect(BodyFrame.RenderSize));
            double sliceLeft = Math.Max(bodyInControls.Left, -blurPad);
            double sliceTop = bodyInControls.Top;
            double sliceRight = bodyInControls.Right;
            double sliceBottom = Math.Min(bodyInControls.Bottom, capsuleBounds.Height + blurPad);
            double sliceWidth = Math.Max(0, sliceRight - sliceLeft);
            double sliceHeight = Math.Max(0, sliceBottom - sliceTop);
            Canvas.SetLeft(WindowControlsBodyFrost, sliceLeft);
            Canvas.SetTop(WindowControlsBodyFrost, sliceTop);
            WindowControlsBodyFrost.Width = sliceWidth;
            WindowControlsBodyFrost.Height = sliceHeight;
            var bodyCorner = new CornerRadius(0, BodyFrame.CornerRadius.TopRight, 0, 0);
            WindowControlsBodyFrostBase.CornerRadius = bodyCorner;
            WindowControlsBodyFrostVisual.CornerRadius = bodyCorner;

            Rect contentSlice = WindowControlsSurface.TransformToVisual(BodyBackdropLayer).TransformBounds(new Rect(sliceLeft, sliceTop, sliceWidth, sliceHeight));
            if (!ReferenceEquals(WindowControlsBodyBrush.Visual, BodyBackdropLayer))
                WindowControlsBodyBrush.Visual = BodyBackdropLayer;
            if (WindowControlsBodyBrush.Viewbox != contentSlice)
                WindowControlsBodyBrush.Viewbox = contentSlice;

            Rect fullBody = new(BodyFrame.RenderSize);
            Rect controlsInBody = WindowControlsSurface.TransformToVisual(BodyFrame).TransformBounds(capsuleBounds);
            var insetCutout = new Rect(
                controlsInBody.Left + 1,
                controlsInBody.Top - 2,
                Math.Max(0, controlsInBody.Width + 2),
                Math.Max(0, controlsInBody.Height + 1));
            double cutoutRadius = Math.Max(0, capsuleRadius - 1);
            _controlsCutout = (insetCutout, cutoutRadius);
            Rect dockCutout = MusicDockShown ? MusicDockCutout() : Rect.Empty;
            double dockRadius = cutoutRadius;
            // The dock notch is part of the key: it follows the dock while it grows out of / folds into the corner.
            var bodyClipKey = (fullBody, insetCutout, BodyFrame.CornerRadius.TopRight, cutoutRadius, dockCutout);
            if (_lastBodyClipKey != bodyClipKey)
            {
                _lastBodyClipKey = bodyClipKey;
                Geometry cutouts = new RectangleGeometry(insetCutout, cutoutRadius, cutoutRadius);
                if (!dockCutout.IsEmpty)
                    cutouts = new CombinedGeometry(GeometryCombineMode.Union, cutouts, new RectangleGeometry(dockCutout, dockRadius, dockRadius));
                var bodyCut = Geometry.Combine(
                    new RectangleGeometry(fullBody, BodyFrame.CornerRadius.TopLeft, BodyFrame.CornerRadius.TopLeft),
                    cutouts, GeometryCombineMode.Exclude, null, .03, ToleranceType.Absolute);
                bodyCut.Freeze();
                if (!_splashActive && !_farewellActive) BodyFrame.Clip = bodyCut; // the splash / farewell own the body clip while they run
            }
        }
        else
        {
            _lastBodyClipKey = null;
            _controlsCutout = null;
            MusicDockSurface.ClearBackdrop();
            _musicDockCompanion?.ClearBackdrop();
            UpdatePlaylistCutout(null);
            if (WindowControlsBodyBrush.Visual is not null) WindowControlsBodyBrush.Visual = null;
            if (BodyFrame.Clip is not null && !_splashActive && !_farewellActive) BodyFrame.Clip = null;
        }
    }

    private readonly RectangleGeometry _playlistBody = new(), _playlistNotch = new();
    private readonly SolidColorBrush _pageBehindPlaylist = new(Colors.White);
    private CombinedGeometry _outsidePlaylist;
    private DrawingBrush _playlistFadeMask;

    private void UpdatePlaylistCutout(GlassMusicSurface playlist)
    {
        if (playlist is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } ||
            !playlist.Chrome.IsTransparencyActive || _splashActive || _farewellActive)
        {
            BodyPresentation.Clip = null;
            BodyPresentation.OpacityMask = null;
            return;
        }
        // Cut the sharp page out of its presentation only. The playlist's brush still sees
        // the intact BodyFrame, including its border, with room for the Gaussian halo.
        Rect body = new(BodyPresentation.RenderSize);
        Rect notch = playlist.TransformToVisual(BodyPresentation).TransformBounds(new Rect(playlist.RenderSize));
        double radius = playlist.Chrome.CornerRadius.TopLeft * notch.Width / playlist.ActualWidth;
        notch.Inflate(-1, -1);
        if (notch.IsEmpty) return;
        if (_playlistBody.Rect != body) _playlistBody.Rect = body;
        if (_playlistNotch.Rect != notch) _playlistNotch.Rect = notch;
        radius = Math.Max(0, radius - 1);
        if (_playlistNotch.RadiusX != radius) _playlistNotch.RadiusX = _playlistNotch.RadiusY = radius;
        if (_outsidePlaylist is null)
        {
            _outsidePlaylist = new CombinedGeometry(GeometryCombineMode.Exclude, _playlistBody, _playlistNotch);
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.White, null, _outsidePlaylist));
            drawing.Children.Add(new GeometryDrawing(_pageBehindPlaylist, null, _playlistNotch));
            _playlistFadeMask = new DrawingBrush(drawing) { ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute };
        }
        if (playlist.Opacity >= .999)
        {
            BodyPresentation.Clip = _outsidePlaylist;
            BodyPresentation.OpacityMask = null;
        }
        else
        {
            _pageBehindPlaylist.Opacity = 1 - playlist.Opacity;
            if (_playlistFadeMask.Viewbox != body) _playlistFadeMask.Viewbox = _playlistFadeMask.Viewport = body;
            BodyPresentation.OpacityMask = _playlistFadeMask;
            BodyPresentation.Clip = null;
        }
    }

    private Rect MusicDockCutout()
    {
        Rect capsuleBounds = new(MusicDockSurface.RenderSize);
        Rect dockInBody = MusicDockSurface.TransformToVisual(BodyFrame).TransformBounds(capsuleBounds);
        return new Rect(dockInBody.Left + 1, dockInBody.Top + 1, Math.Max(0, dockInBody.Width + 2), Math.Max(0, dockInBody.Height + 1));
    }

    private void UpdateSurfaceMask(IReadOnlyList<GlassWindowRegion> regions)
    {
        GeneralTransform transform = TransformToVisual(_surfaceMaskHost);
        UpdateClip(FrameClip, regions, transform);
        Rect viewport = transform.TransformBounds(new Rect(RenderSize));
        if (FrameMask.Viewbox != viewport) FrameMask.Viewbox = viewport;
        if (FrameMask.Viewport != viewport) FrameMask.Viewport = viewport;
    }

    private static void UpdateClip(GeometryGroup clip, IReadOnlyList<GlassWindowRegion> regions, GeneralTransform transform)
    {
        for (int index = 0; index < regions.Count; index++)
        {
            GlassWindowRegion region = regions[index];
            Rect bounds = transform.TransformBounds(region.Bounds);
            if (index >= clip.Children.Count) clip.Children.Add(new RectangleGeometry());
            var rectangle = (RectangleGeometry)clip.Children[index];
            if (rectangle.Rect != bounds) rectangle.Rect = bounds;
            if (rectangle.RadiusX != region.CornerRadius) rectangle.RadiusX = rectangle.RadiusY = region.CornerRadius;
        }
        while (clip.Children.Count > regions.Count) clip.Children.RemoveAt(clip.Children.Count - 1);
    }

    private void OnSurfaceGeometryChanged(object sender, SizeChangedEventArgs e) => SyncSurfaceRegions();
    private void HomeDeck_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeHomeDeck();
    private void NavigationButtons_SizeChanged(object sender, SizeChangedEventArgs e) => SetSelectedNavigation(ShouldSnapMotion);

    private void ExpandButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_shownSidebar.Home || !_state.IsHome || !_state.LaunchOptionsAvailable) return;
        _expanded = !_expanded;
        ExpandButton.ToolTip = _expanded ? "收起启动选项" : "更多启动选项";
        AutomationProperties.SetName(ExpandButton, _expanded ? "收起启动选项" : "展开启动选项");
        _expansionMotion.Retarget(_expanded ? 1 : 0, ShouldSnapMotion);
    }

    private global::PCL.GlassTideProgress _launchTide;

    private global::PCL.GlassTideProgress EnsureLaunchTide()
    {
        if (_launchTide is not null) return _launchTide;
        _launchTide = new global::PCL.GlassTideProgress(11, "终止启动") { Margin = new Thickness(-12, 0, -12, 0), Covers = InstanceCenter };
        _launchTide.StopRequested += (_, _) => { if (_state.IsLaunching) CancelRequested?.Invoke(this, EventArgs.Empty); };
        if (SecondarySurface.Child is Grid card)
        {
            Grid.SetRowSpan(_launchTide, Math.Max(1, card.RowDefinitions.Count));
            Panel.SetZIndex(_launchTide, 3);
            card.Children.Add(_launchTide);
        }
        return _launchTide;
    }

    private void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsLaunching) CancelRequested?.Invoke(this, EventArgs.Empty);
        else StartRequested?.Invoke(this, EventArgs.Empty);
    }

    private void NavigationButton_Click(object sender, RoutedEventArgs e)
    {
        SetAccountOpen(false);
        SetAccountWorkspaceOpen(false);
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int page)) NavigationRequested?.Invoke(page);
    }

    private void AccountButton_Click(object sender, RoutedEventArgs e)
    {
        AccountRequested?.Invoke(this, EventArgs.Empty);
        // With a full account workspace supplied by the shell, the avatar opens that page instead of the small popover.
        if (AccountSideHost.Content is not null && AccountSceneHost.Content is not null)
        {
            SetAccountWorkspaceOpen(!_workspaceOpen);
            return;
        }
        SetAccountOpen(!_accountOpen);
    }

    private bool _workspaceOpen;
    private readonly TranslateTransform _secondaryShift = new();
    private SpringMotion _workspaceMotion;

    /// <summary>The signed-in account's display name, as shown on the rail avatar.</summary>
    public string AccountNameLabel => _state.AccountName ?? string.Empty;
    /// <summary>The signed-in account's avatar image, as shown on the rail.</summary>
    public ImageSource AccountAvatarSource => AccountAvatarImage.Source;

    /// <summary>True while the account workspace is shown over the secondary panel and main column.</summary>
    public bool IsAccountWorkspaceOpen => _workspaceOpen;

    /// <summary>Supplies the account workspace: a side card (replaces the secondary panel) and a main scene.</summary>
    // ---------- Bottom-right dock (music) ----------

    /// <summary>Content of the bottom-right dock's chrome (the music bar); null empties the dock.</summary>
    public void SetMusicDock(FrameworkElement content)
    {
        MusicDockSurface.Chrome.IsBackdropSurface = true;
        MusicDockSurface.Host.Content = content;
        MusicDockSurface.SizeChanged -= OnMusicDockSizeChanged;
        MusicDockSurface.SizeChanged += OnMusicDockSizeChanged;
    }

    internal double MusicDockReservedWidth
    {
        get {
            if (MusicDockSurface.Host.Content is not FrameworkElement bar || !double.IsFinite(bar.Width)) return 0;
            Thickness padding = MusicDockSurface.Chrome.Padding;
            Thickness border = MusicDockSurface.Chrome.BorderThickness;
            return (bar.Width + bar.Margin.Left + bar.Margin.Right + padding.Left + padding.Right + border.Left + border.Right) * MusicDockMaxScale;
        }
    }

    /// <summary>Shows or hides the dock (it protrudes from the corner only while shown) and refreshes the window shape.</summary>
    public void SetMusicDockVisible(bool visible)
    {
        if (_musicDockVisible == visible) return;
        _musicDockVisible = visible;
        if (visible) MusicDockSurface.Visibility = Visibility.Visible;
        _musicDockMotion ??= new SpringMotion(this, 0, ApplyMusicDock, new SpringParameters(.42, .78));
        _musicDockMotion.Retarget(visible ? 1 : 0, ShouldSnapMotion);
        _lastBodyClipKey = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncSurfaceRegions));
    }

    private bool _musicDockVisible;
    private const double MusicDockMaxScale = 1.06;
    private double _musicDockContentOpacity = 1, _musicDockVeilOpacity = 1;
    private SpringMotion _musicDockMotion;
    private readonly ScaleTransform _musicDockScale = new(1, 1);
    // Closing: the music dock and its playlist leave with the window controls (a bubble shrinking about its centre).
    private readonly ScaleTransform _musicDockBye = new(1, 1), _musicPlaylistBye = new(1, 1);
    private TransformGroup _musicDockTransform;
    private double _musicDockByeOpacity = 1;
    private readonly System.Windows.Media.Effects.BlurEffect _musicDockVeil = new() { Radius = 0, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };

    // The dock grows out of (and shrinks back into) the window's bottom-right corner. The layout never moves for it:
    // the body is only notched around the dock, as around the window controls.
    private void ApplyMusicDock(double value)
    {
        double v = Math.Clamp(value, 0, 1);
        // The chrome (and the frost behind it) stays opaque and grows out of the corner, so the notch never shows the
        // window colour through a half-faded dock; only the controls fade.
        MusicDockSurface.Opacity = _musicDockByeOpacity;
        _musicDockContentOpacity = Math.Clamp(value * 1.4 - .3, 0, 1);
        MusicDockSurface.Host.Opacity = _musicDockContentOpacity * _musicDockVeilOpacity;
        MusicDockSurface.RenderTransformOrigin = new Point(1, 1);
        _musicDockTransform ??= new TransformGroup { Children = { _musicDockScale, _musicDockBye } };
        MusicDockSurface.RenderTransform = _musicDockTransform;
        _musicDockScale.ScaleX = _musicDockScale.ScaleY = Math.Max(.001, Math.Clamp(value, 0, MusicDockMaxScale));
        // The notch and window shape follow the scaled dock on every frame (they read its transformed bounds).
        if (MusicDockSurface.Visibility == Visibility.Visible) SyncSurfaceRegions();
        if (v < .01 && !_musicDockVisible) { MusicDockSurface.Visibility = Visibility.Collapsed; _lastBodyClipKey = null; SyncSurfaceRegions(); }
    }

    /// <summary>Veils the dock with a dialog's blur (0 = clear, 1 = fully under the veil).</summary>
    internal void SetMusicDockVeil(double progress, double blurRadius)
    {
        double p = Math.Clamp(progress, 0, 1);
        _musicDockVeil.Radius = blurRadius;
        MusicDockSurface.Chrome.Effect = blurRadius > .001 ? _musicDockVeil : null;
        _musicDockVeilOpacity = 1 - .35 * p;
        MusicDockSurface.Host.Opacity = _musicDockContentOpacity * _musicDockVeilOpacity;
        MusicDockSurface.IsHitTestVisible = p < .5;
    }

    internal const double MusicPlaylistGap = 8;
    private GlassMusicSurface _musicDockCompanion;

    // Fades and shrinks the dock and the playlist about their centres (0 = in place, 1 = gone).
    private void ApplyMusicFarewell(double progress)
    {
        double scale = 1 - .22 * progress;
        _musicDockByeOpacity = 1 - progress;
        if (MusicDockSurface.Visibility == Visibility.Visible)
        {
            _musicDockTransform ??= new TransformGroup { Children = { _musicDockScale, _musicDockBye } };
            if (!ReferenceEquals(MusicDockSurface.RenderTransform, _musicDockTransform)) MusicDockSurface.RenderTransform = _musicDockTransform;
            // RenderTransformOrigin is the bottom-right corner: the centre lies half the size up and to the left of it.
            _musicDockBye.CenterX = -MusicDockSurface.ActualWidth / 2;
            _musicDockBye.CenterY = -MusicDockSurface.ActualHeight / 2;
            MusicDockSurface.Opacity = _musicDockByeOpacity;
        }
        _musicDockBye.ScaleX = _musicDockBye.ScaleY = scale;
        if (_musicDockCompanion is { } playlist)
        {
            if (playlist.RenderTransform is TransformGroup group && !group.IsFrozen && !group.Children.Contains(_musicPlaylistBye)) group.Children.Add(_musicPlaylistBye);
            _musicPlaylistBye.CenterX = -playlist.ActualWidth / 2;
            _musicPlaylistBye.CenterY = -playlist.ActualHeight / 2;
            _musicPlaylistBye.ScaleX = _musicPlaylistBye.ScaleY = scale;
            // A shown playlist fades with the dock; when closing is cancelled, an open one (still hit-testable) comes back.
            if (playlist.Visibility == Visibility.Visible)
            {
                if (progress > 0) playlist.Opacity = Math.Min(playlist.Opacity, 1 - progress);
                else if (playlist.IsHitTestVisible) playlist.Opacity = 1;
            }
        }
    }

    internal void AddMusicDockCompanion(GlassMusicSurface companion)
    {
        if (MusicDockSurface.Parent is not Panel layer) return;
        _musicDockCompanion = companion;
        companion.Chrome.IsBackdropSurface = true;
        if (_systemWallpaper is not null) SetSystemWallpaperSurface(companion.Chrome, 24);
        Panel.SetZIndex(companion, Panel.GetZIndex(MusicDockSurface) + 1);
        layer.Children.Add(companion);
        companion.SizeChanged += OnSurfaceGeometryChanged;
        UpdateMusicPlaylistPlacement();
    }

    private void UpdateMusicPlaylistPlacement()
    {
        if (_musicDockCompanion is not { } playlist) return;
        var margin = new Thickness(0, 0, 0, MusicDockSurface.ActualHeight + MusicPlaylistGap);
        if (playlist.Margin != margin) playlist.Margin = margin;
        if (MusicDockSurface.ActualWidth > 0 && playlist.Width != MusicDockSurface.ActualWidth)
            playlist.Width = MusicDockSurface.ActualWidth;
    }

    private void OnMusicDockSizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateMusicPlaylistPlacement();
        _lastBodyClipKey = null;
        SyncSurfaceRegions();
    }

    internal void RefreshMusicDockRegions() => SyncSurfaceRegions();

    /// <summary>The dock itself (for placing things above it).</summary>
    public FrameworkElement MusicDock => MusicDockSurface;

    internal Rect MusicOverlayBounds(Visual relativeTo)
    {
        Rect bounds = MusicDockShown ? Bounds(MusicDockSurface) : Rect.Empty;
        if (_musicDockCompanion is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } playlist)
            bounds.Union(Bounds(playlist));
        return bounds;

        Rect Bounds(FrameworkElement surface) => surface.TransformToVisual(relativeTo).TransformBounds(new Rect(surface.RenderSize));
    }

    private bool MusicDockShown => MusicDockSurface.IsVisible && MusicDockSurface.ActualWidth > 0 && MusicDockSurface.ActualHeight > 0;

    public void SetAccountWorkspace(FrameworkElement side, FrameworkElement scene)
    {
        AccountSideHost.Content = side;
        AccountSceneHost.Content = scene;
        if (side is null || scene is null) SetAccountWorkspaceOpen(false, immediate: true);
    }

    /// <summary>
    /// Opens or closes the account workspace. The current page recedes and fades while the account side card and
    /// scene rise into place on the sidebar spring; any navigation closes it again.
    /// </summary>
    public void SetAccountWorkspaceOpen(bool open, bool immediate = false)
    {
        open &= AccountSideHost.Content is not null && AccountSceneHost.Content is not null;
        if (_workspaceOpen == open && !immediate) return;
        _workspaceOpen = open;
        if (open) { SetAccountOpen(false); AccountSideSurface.Visibility = AccountSceneHost.Visibility = Visibility.Visible; }
        _workspaceMotion ??= new SpringMotion(this, 0, ApplyAccountWorkspace, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        _workspaceMotion.Retarget(open ? 1 : 0, immediate || ShouldSnapMotion);
        AutomationProperties.SetHelpText(AccountButton, open ? "账号页面已打开" : "打开账号页面");
        AccountSideSurface.IsHitTestVisible = AccountSceneHost.IsHitTestVisible = open;
        // The page underneath is not just hidden but inert: no clicks, focus or keyboard activation reach it.
        MainColumn.IsHitTestVisible = !open; MainColumn.IsEnabled = !open;
        SecondaryContent.IsEnabled = !open;
        UpdateSidebarInput();
        SetSelectedNavigation(ShouldSnapMotion || immediate);
        SetSecondaryColumnWidth(SecondaryWidth(_state.IsHome || open), animate: !(ShouldSnapMotion || immediate));
    }

    // Same rhythm as switching pages: the current page leaves first (fading and receding), then the account page
    // arrives — the side card flips up from below like the sidebar, the scene rises — so the two never overlap.
    private void ApplyAccountWorkspace(double value)
    {
        double outgoing = Math.Clamp(value / .38, 0, 1);
        double incoming = Math.Clamp((value - .3) / .55, 0, 1);
        double eased = 1 - Math.Pow(1 - incoming, 2);
        double travel = Math.Clamp((value - .3) / .7, 0, 1.12); // keeps the spring's overshoot for the rise
        AccountSideSurface.Opacity = eased;
        AccountSideTranslation.Y = SidebarFlipTravel * (1 - travel);
        AccountSceneHost.Opacity = eased;
        AccountSceneTranslation.Y = PageRise * (1 - travel);
        AccountSceneScale.ScaleX = AccountSceneScale.ScaleY = .97 + .03 * Math.Min(travel, 1);
        double leave = 1 - outgoing * outgoing * (3 - 2 * outgoing);
        MainColumn.Opacity = leave;
        // The whole previous sidebar card leaves (and returns) with the page, so nothing stays layered underneath.
        _secondaryWorkspaceOpacity = leave;
        ApplySecondarySurfaceOpacity();
        SecondarySurface.Visibility = leave <= MotionTokens.VisibilityThreshold ? Visibility.Hidden : Visibility.Visible;
        _secondaryShift.Y = 24 * outgoing;
        if (!_workspaceOpen && value <= MotionTokens.VisibilityThreshold)
            AccountSideSurface.Visibility = AccountSceneHost.Visibility = Visibility.Hidden;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        _keyboardInteraction = true;
        if (e.Key == Key.Escape && _workspaceOpen)
        {
            SetAccountWorkspaceOpen(false);
            AccountButton.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _accountOpen)
        {
            SetAccountOpenCore(false, true);
            AccountButton.Focus();
            e.Handled = true;
        }
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _keyboardInteraction = false;
        if (e.OriginalSource is not DependencyObject source) return;
        if (_accountOpen && !IsWithin(source, AccountPopover) && !IsWithin(source, AccountButton)) SetAccountOpen(false);
    }

    private static bool IsWithin(DependencyObject source, DependencyObject ancestor)
    {
        for (DependencyObject item = source; item != null; item = item is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
            if (ReferenceEquals(item, ancestor)) return true;
        return false;
    }

    private void Chrome_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RequestWindowDrag((DependencyObject)sender, e);
    }

    private void AccountWorkspace_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_workspaceOpen) RequestWindowDrag((DependencyObject)sender, e);
    }

    private void RequestWindowDrag(DependencyObject boundary, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        for (DependencyObject item = source; item != null && !ReferenceEquals(item, boundary);
             item = item is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
        {
            if (item is ButtonBase or TextBoxBase or PasswordBox or Selector or RangeBase or Thumb or System.Windows.Documents.Hyperlink ||
                (bool)item.GetValue(PreventWindowDragProperty)) return;
        }
        DragRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void DependencyCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) DependencyCheckChanged?.Invoke(DependencyCheckBox.IsChecked == true); }
    private void AutoFillCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) AutoFillChanged?.Invoke(AutoFillCheckBox.IsChecked == true); }
    private void LaunchLogCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) ShowLaunchLogChanged?.Invoke(LaunchLogCheckBox.IsChecked == true); }
    private void SelectInstanceButton_Click(object sender, RoutedEventArgs e) => SelectInstanceRequested?.Invoke(this, EventArgs.Empty);
    private void InstanceSettingsButton_Click(object sender, RoutedEventArgs e) => InstanceSettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OpenBlendingPlugins_Click(object sender, RoutedEventArgs e) => global::PCL.BlendingPluginWindow.Open();

    private void OpenBlendingMods_Click(object sender, RoutedEventArgs e)
    {
        var instance = global::PCL.ModMinecraft.McInstanceSelected;
        global::PCL.BlendingModDiagnostics.Open(instance?.PathIndie, instance?.Name);
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke(this, EventArgs.Empty);
    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e) => ThemeToggleRequested?.Invoke(this, EventArgs.Empty);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void RecentWorldButton_Click(object sender, RoutedEventArgs e) => RecentWorldRequested?.Invoke(this, EventArgs.Empty);

    // The recent world card clips its image backdrop to its rounded outline.
    private void RecentWorldSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RecentWorldSurface.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);

    private void RecentWorldButton_MouseEnter(object sender, MouseEventArgs e) => SetRecentWorldHover(true);
    private void RecentWorldButton_MouseLeave(object sender, MouseEventArgs e) => SetRecentWorldHover(false);

    // Hover drifts the world image closer, lifts the shade a little and grows the play button.
    private void SetRecentWorldHover(bool hover)
    {
        bool animate = MotionPreferences.AllowsAnimation && RecentWorldButton.IsEnabled;
        void To(Animatable target, DependencyProperty property, double value, double seconds)
        {
            if (!animate) { target.BeginAnimation(property, null); target.SetValue(property, value); return; }
            target.BeginAnimation(property, new System.Windows.Media.Animation.DoubleAnimation(value, TimeSpan.FromSeconds(seconds)) {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }
        void Fade(UIElement target, double value, double seconds)
        {
            if (!animate) { target.BeginAnimation(UIElement.OpacityProperty, null); target.Opacity = value; return; }
            target.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(value, TimeSpan.FromSeconds(seconds)) {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }
        bool active = hover && RecentWorldButton.IsEnabled;
        To(RecentWorldImageScale, ScaleTransform.ScaleXProperty, active ? 1.06 : 1, .6);
        To(RecentWorldImageScale, ScaleTransform.ScaleYProperty, active ? 1.06 : 1, .6);
        Fade(RecentWorldScrim, active ? .82 : 1, .25);
        To(RecentWorldPlayScale, ScaleTransform.ScaleXProperty, active ? 1.05 : 1, .2);
        To(RecentWorldPlayScale, ScaleTransform.ScaleYProperty, active ? 1.05 : 1, .2);
        RecentWorldPlay.Background = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0xF2, 255, 255, 255));
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void RailToggleButton_Click(object sender, RoutedEventArgs e) => SetRailExpanded(!_railExpanded);
    private void CloseAccountButton_Click(object sender, RoutedEventArgs e) { SetAccountOpen(false); AccountButton.Focus(); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // A closed view (e.g. the workbench left by a shell switch) takes no more input: keyboard, screen readers and
        // UI Automation could otherwise still reach its buttons and drive disposed motions.
        IsEnabled = false;
        IsHitTestVisible = false;
        global::PCL.AccountCardPictures.Changed -= AccountCardPictureChanged;
        LayoutUpdated -= OnRailLayoutUpdated;
        CompositionTarget.Rendering -= OnSplashFrame;
        CancelAccountCardShuffle();
        ApplySplashAccount(1);
        StopFarewellFrames();
        StopDepthFrames();
        _titleFallback?.Stop();
        _sidebarSwap?.Abort();
        _pendingSidebarRows = _pendingSidebarCustom = _pendingSidebarProgress = null;
        WindowControlsBodyBrush.Visual = null;
        _expansionMotion.Dispose();
        _railMotion.Dispose();
        _railExpandMotion.Dispose();
        _navigationMotion.Dispose();
        _navSelectionFade.Dispose();
        _sidebarSelectionMotion.Dispose();
        _accountMotion.Dispose();
        _homeMotion.Dispose();
        _pageMotion.Dispose();
        ReleasePage(_currentPage);
        ReleasePage(_alternatePage);
        _titleMotion.Dispose();
        _optionsMotion.Dispose();
        _sidebarFlipMotion?.Dispose();
        _titleSwapMotion?.Dispose();
        _columnMotion?.Dispose();
        _workspaceMotion?.Dispose();
        foreach (SpringMotion hover in _navigationHoverMotions.Values) hover.Dispose();
        _navigationHoverMotions.Clear();
    }
}
