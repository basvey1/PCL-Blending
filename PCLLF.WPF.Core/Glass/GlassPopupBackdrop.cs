// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PCLLF.Wpf.Glass;

/// <summary>Aligns popup frost to the wallpaper viewport or to the windows behind the popup.</summary>
public static class GlassPopupBackdrop {
    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(GlassPopupBackdrop), new PropertyMetadata(false, OnEnableChanged));
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(double), typeof(GlassPopupBackdrop), new PropertyMetadata(24d));
    private static readonly DependencyProperty LeaseProperty = DependencyProperty.RegisterAttached(
        "Lease", typeof(Lease), typeof(GlassPopupBackdrop), new PropertyMetadata(null));
    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);
    public static double GetCornerRadius(DependencyObject element) => (double)element.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject element, double value) => element.SetValue(CornerRadiusProperty, value);

    private static void OnEnableChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) {
        if (element is not FrameworkElement root) return;
        if ((bool)args.NewValue) {
            root.Loaded += OnLoaded; root.Unloaded += OnUnloaded;
            if (root.IsLoaded) OnLoaded(root, new RoutedEventArgs());
        } else {
            root.Loaded -= OnLoaded; root.Unloaded -= OnUnloaded;
            OnUnloaded(root, new RoutedEventArgs());
        }
    }
    private static void OnLoaded(object sender, RoutedEventArgs args) {
        var root = (FrameworkElement)sender;
        if (root.GetValue(LeaseProperty) is not null || PresentationSource.FromVisual(root) is not HwndSource source) return;
        root.SetValue(LeaseProperty, new Lease(root, source));
    }
    private static void OnUnloaded(object sender, RoutedEventArgs args) {
        var root = (FrameworkElement)sender;
        (root.GetValue(LeaseProperty) as Lease)?.Dispose(); root.ClearValue(LeaseProperty);
    }

    private sealed class Lease : IDisposable {
        private static readonly DependencyPropertyDescriptor? OpacityProperty =
            DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(UIElement));
        private readonly FrameworkElement _root;
        private readonly FrameworkElement _surface;
        private readonly HwndSource _source;
        private readonly HwndSourceHook _hook;
        private GlassBackdropSystemState? _systemState;
        private DispatcherOperation? _nativeStart;
        private readonly GlassBackdropRecovery _recovery;
        private readonly Canvas? _wallpaperLayer;
        private readonly Border? _wallpaperHost;
        private readonly GlassSurface.TransformWatch _transform;
        private GlassCompositionHost? _host;
        private GlassWin10AccentHost? _accentHost;
        private Window? _wallpaperWindow;
        private nint _monitor;
        private bool _disposed, _queued, _waitingForNative;
        internal Lease(FrameworkElement root, HwndSource source) {
            _root = root; _source = source; _hook = Hook;
            _surface = (root as Panel)?.Children.OfType<GlassSurface>().FirstOrDefault() ?? root;
            if (root is Panel panel) {
                _wallpaperLayer = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Hidden };
                _wallpaperHost = new Border(); _wallpaperLayer.Children.Add(_wallpaperHost);
                panel.Children.Insert(0, _wallpaperLayer);
            }
            if (root.TemplatedParent is not ToolTip) _systemState = new GlassBackdropSystemState(source.Handle);
            _recovery = new GlassBackdropRecovery(root.Dispatcher, refresh => Refresh(refresh));
            _monitor = GlassCompositionHost.MonitorFromWindow(source.Handle, 2);
            source.AddHook(_hook);
            _transform = new GlassSurface.TransformWatch(_surface, QueueRefresh);
            OpacityProperty?.AddValueChanged(_surface, OnSurfaceOpacityChanged);
            root.LayoutUpdated += OnLayoutUpdated;
            SystemParameters.StaticPropertyChanged += OnSystemChanged;
            QueueRefresh();
        }
        private void OnLayoutUpdated(object? sender, EventArgs args) => QueueRefresh();
        private void OnWallpaperWindowMoved(object? sender, EventArgs args) => QueueRefresh();
        private void OnSurfaceOpacityChanged(object? sender, EventArgs args) => QueueRefresh();
        private void OnSystemChanged(object? sender, PropertyChangedEventArgs args) => _recovery.Request(GlassBackdropRefreshReason.SystemPreferences);
        private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled) {
            if (message == 0x0082) { Dispose(); return 0; }
            var reason = _systemState?.ReadNotification(message, wParam, lParam) ?? GlassBackdropRefreshReason.None;
            if (_systemState is null && message is 0x007E or 0x02E0) QueueRefresh(); // Wallpaper display/DPI change.
            if (message == 0x0047) {
                nint monitor = GlassCompositionHost.MonitorFromWindow(hwnd, 2);
                if (monitor != 0 && monitor != _monitor) {
                    _monitor = monitor;
                    reason |= GlassBackdropRefreshReason.Monitor;
                }
            }
            if (message is 0x001A or 0x031A) reason |= GlassBackdropRefreshReason.SystemPreferences;
            if ((reason & GlassBackdropRefreshReason.RebuildReasons) != 0) _accentHost?.Suspend();
            if (reason != GlassBackdropRefreshReason.None) _recovery.Request(reason);
            else if (message is 0x0047 or 0x0018) QueueRefresh();
            return 0;
        }
        private void QueueRefresh() {
            if (_disposed || _queued || _root.Dispatcher.HasShutdownStarted) return;
            _queued = true;
            _root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { _queued = false; if (!_disposed) Refresh(); }));
        }
        private void Refresh(GlassBackdropRefresh? refresh = null, bool startNative = false) {
            if (refresh?.Rebuild == true) DisposeHost();
            if (refresh.HasValue) GlassSystemPreferences.Refresh();
            if (_source.CompositionTarget is not { } target || _source.RootVisual is not { } windowRoot ||
                _surface.RenderSize.Width <= 0 || _surface.RenderSize.Height <= 0) return;
            var context = MaterialContext();
            bool requested = GlassMaterial.GetIsEnabled(context);
            bool wallpaper = GlassMaterial.GetWallpaperSource(context) is not null;
            bool useWallpaper = false;
            try {
                var original = wallpaper ? GlassMaterial.GetWallpaperHost(context) : null;
                WatchWallpaperWindow(original is null ? null : Window.GetWindow(original));
                Rect surface = _surface.TransformToVisual(_root).TransformBounds(new Rect(_surface.RenderSize));
                bool crossesWallpaper = false;
                bool extendWallpaper = _surface is GlassSurface { ExtendWallpaper: true };
                if (wallpaper && original is not null && TryWallpaperPlacement(original, extendWallpaper, out Rect texture, out Rect visible)) {
                    // Tooltips keep a single mirrored wallpaper sample while following the cursor.
                    // Other popups can use a single live desktop sample when they straddle the wallpaper.
                    crossesWallpaper = !extendWallpaper && !visible.Contains(surface);
                    if (_wallpaperHost is not null && extendWallpaper) WallpaperBlurCache.ShareHostCache(_wallpaperHost, original);
                    useWallpaper = requested && !crossesWallpaper && AlignWallpaper(original, texture);
                }
                if (!useWallpaper && _wallpaperHost is not null && extendWallpaper) WallpaperBlurCache.ShareHostCache(_wallpaperHost, null);
                bool desktopEnabled = GlassMaterial.GetDesktopBackdropEnabled(context);
                bool requestedNative = crossesWallpaper || (!wallpaper && desktopEnabled);
                bool useWin10Accent = requestedNative && desktopEnabled && target.UsesPerPixelOpacity && GlassWin10AccentHost.IsSupported;
                bool allowed = requested && requestedNative && !SystemParameters.HighContrast &&
                               GlassSystemPreferences.TransparencyEnabled && (GlassCompositionHost.IsSupported || useWin10Accent);
                if (allowed && _systemState is null && _root.TemplatedParent is ToolTip { IsOpen: true }) {
                    // Show the tooltip text and service queued input before setting up power notifications and DWM.
                    if (startNative) _systemState = new GlassBackdropSystemState(_source.Handle);
                    else _nativeStart ??= _root.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
                        _nativeStart = null;
                        if (!_disposed && _root.TemplatedParent is ToolTip { IsOpen: true }) Refresh(startNative: true);
                    }));
                }
                allowed &= _systemState is { EnergySaverEnabled: false };
                bool checkReady = !_waitingForNative || refresh.HasValue;
                if (!allowed) {
                    DisposeHost();
                    _waitingForNative = false;
                } else if (checkReady) {
                    if (useWin10Accent) _accentHost ??= new GlassWin10AccentHost(_source.Handle, QueueRefresh);
                    else _host ??= new GlassCompositionHost(_source.Handle, QueueRefresh,
                        () => _recovery.Request(GlassBackdropRefreshReason.VirtualDesktop));
                }

                if (_host is not null || _accentHost is not null) {
                    Rect bounds = _surface.TransformToVisual(windowRoot).TransformBounds(new Rect(_surface.RenderSize));
                    double radius = GetCornerRadius(_root) * Math.Min(bounds.Width / _surface.RenderSize.Width, bounds.Height / _surface.RenderSize.Height);
                    GlassWindowRegion[] regions = [new GlassWindowRegion(bounds, radius, _surface.Opacity)];
                    bool ShouldShow() => !_disposed && _surface.IsVisible;
                    if (_accentHost is { } accentHost) {
                        accentHost.SyncBounds(ShouldShow, _ => regions, target.TransformToDevice, presence: 1);
                        _waitingForNative = false;
                    } else if (_host is { } host) {
                        host.SetRegions(regions, target.TransformToDevice);
                        host.SyncBounds(ShouldShow);
                        if (checkReady) {
                            if (!host.HasBlurredEffectBrush) host.EnsureEffectReady();
                            _waitingForNative = !host.HasBlurredEffectBrush;
                            if (_waitingForNative && !RetryNative(refresh)) DisposeHost();
                        }
                    }
                }
                ApplyMaterial(context, useWallpaper, native: _accentHost is not null || _host?.HasBlurredEffectBrush == true);
            } catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error) || error is InvalidOperationException) {
                DisposeHost();
                _waitingForNative = true;
                if (GlassBackdropRecovery.CanRetryFailure(error)) RetryNative(refresh);
                ApplyMaterial(context, useWallpaper, native: false);
            }
        }

        private bool RetryNative(GlassBackdropRefresh? refresh) => _recovery.Retry(refresh ??
            new GlassBackdropRefresh(GlassBackdropRefreshReason.WindowInitialized, 0));

        private DependencyObject MaterialContext() {
            // A submenu must see the command menu's owner's wallpaper, even if the parent popup uses desktop frost.
            var context = _root.TemplatedParent ?? _root.Parent ?? _root;
            while (context is MenuItem item && ItemsControl.ItemsControlFromItemContainer(item) is { } owner)
                context = owner;
            return context;
        }

        private void WatchWallpaperWindow(Window? window) {
            if (ReferenceEquals(_wallpaperWindow, window)) return;
            if (_wallpaperWindow is not null) _wallpaperWindow.LocationChanged -= OnWallpaperWindowMoved;
            _wallpaperWindow = window;
            if (window is not null) window.LocationChanged += OnWallpaperWindowMoved;
        }

        private void ApplyMaterial(DependencyObject context, bool wallpaper, bool native) {
            GlassMaterial.SetDesktopBackdropEnabled(_root, native);
            GlassMaterial.SetIsEnabled(_root, wallpaper || native);
            GlassMaterial.SetWallpaperSource(_root, wallpaper ? GlassMaterial.GetWallpaperSource(context) : null);
            GlassMaterial.SetWallpaperHost(_root, wallpaper ? _wallpaperHost : null);
        }

        private bool TryWallpaperPlacement(FrameworkElement original, bool extendWallpaper, out Rect texture, out Rect visible) {
            texture = visible = Rect.Empty;
            if (ReferenceEquals(original, _wallpaperHost) || original.RenderSize.Width <= 0 || original.RenderSize.Height <= 0 ||
                PresentationSource.FromVisual(original)?.RootVisual is not FrameworkElement windowRoot) return false;
            texture = ToPopupBounds(original, new Rect(original.RenderSize));
            visible = texture;
            if (texture.IsEmpty || texture.Width <= 0 || texture.Height <= 0) return false;
            if (extendWallpaper) return true;
            for (Visual? element = original; element is not null; element = VisualTreeHelper.GetParent(element) as Visual) {
                if (VisualTreeHelper.GetClip(element) is { } clip)
                    visible.Intersect(ToPopupBounds(element, clip.Bounds));
                if (ReferenceEquals(element, windowRoot)) break;
            }
            visible.Intersect(ToPopupBounds(windowRoot, new Rect(windowRoot.RenderSize)));
            return true;
        }

        private Rect ToPopupBounds(Visual original, Rect bounds) => bounds.IsEmpty ? Rect.Empty : new Rect(
            _root.PointFromScreen(original.PointToScreen(bounds.TopLeft)),
            _root.PointFromScreen(original.PointToScreen(bounds.BottomRight)));

        private bool AlignWallpaper(FrameworkElement original, Rect bounds) {
            if (_wallpaperHost is null) return false;
            _wallpaperHost.Width = bounds.Width; _wallpaperHost.Height = bounds.Height;
            _wallpaperHost.Opacity = original.Opacity;
            GlassMaterial.SetWallpaperStretch(_wallpaperHost, original is Image ? Stretch.Fill : GlassMaterial.GetWallpaperStretch(original));
            if (original.Effect is BlurEffect blur) {
                if (_wallpaperHost.Effect is not BlurEffect current || current.Radius != blur.Radius || current.KernelType != blur.KernelType)
                    _wallpaperHost.Effect = blur.CloneCurrentValue();
            } else if (_wallpaperHost.Effect is not null) _wallpaperHost.Effect = null;
            Canvas.SetLeft(_wallpaperHost, bounds.Left); Canvas.SetTop(_wallpaperHost, bounds.Top);
            return true;
        }
        private void DisposeHost() {
            var host = _host;
            _host = null;
            host?.Dispose();
            var accentHost = _accentHost;
            _accentHost = null;
            accentHost?.Dispose();
        }
        public void Dispose() {
            if (_disposed) return; _disposed = true;
            _source.RemoveHook(_hook);
            _nativeStart?.Abort();
            _systemState?.Dispose();
            _recovery.Dispose();
            _root.LayoutUpdated -= OnLayoutUpdated;
            SystemParameters.StaticPropertyChanged -= OnSystemChanged;
            WatchWallpaperWindow(null);
            OpacityProperty?.RemoveValueChanged(_surface, OnSurfaceOpacityChanged);
            _transform.Dispose();
            DisposeHost();
            if (_wallpaperHost is not null) WallpaperBlurCache.ShareHostCache(_wallpaperHost, null);
            if (_root is Panel panel && _wallpaperLayer is not null) panel.Children.Remove(_wallpaperLayer);
            _root.ClearValue(GlassMaterial.IsEnabledProperty); _root.ClearValue(GlassMaterial.WallpaperHostProperty);
            _root.ClearValue(GlassMaterial.WallpaperSourceProperty);
            _root.ClearValue(GlassMaterial.DesktopBackdropEnabledProperty);
        }
    }
}
