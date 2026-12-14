// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCLLF.Wpf.Glass;

public enum GlassBackdropStatus {
    WaitingForHandle,
    DesktopAcrylic,
    Wallpaper,
    WallpaperOnly,
    TransparencyDisabled,
    HighContrast,
    UnsupportedPlatform,
    LayeredWindowUnsupported,
    Failed,
    Disposed,
    Recovering,
    EnergySaver,
    ExperimentalDesktopBlur
}

public sealed class GlassBackdropOptions {
    public bool UseDarkTheme { get; init; }
    public bool PreferCompositionBackdrop { get; init; } = true;
    /// <summary>Allows the experimental Windows 10 x64 Accent blur companion.</summary>
    public bool EnableExperimentalWin10Backdrop { get; init; }
    public bool RespectSystemTransparency { get; init; } = true;
    /// <summary>
    /// Owns the main HWND region. When disabled, the caller also paints fallback
    /// surfaces inside its own mask, so this controller keeps the window background transparent.
    /// </summary>
    public bool ManageWindowRegion { get; init; } = true;
    /// <summary>Resolves the composition clips from the current native client size in DIPs. An empty result hides the backdrop.</summary>
    public Func<Size, IReadOnlyList<GlassWindowRegion>>? RegionsForClientSize { get; init; }
    public Color LightFallbackColor { get; init; } = Color.FromRgb(242, 245, 248);
    public Color DarkFallbackColor { get; init; } = Color.FromRgb(31, 37, 43);
}

/// <summary>A rounded region in client-area device-independent units.</summary>
public readonly record struct GlassWindowRegion(Rect Bounds, double CornerRadius, double Opacity = 1) {
    public GlassWindowRegion(Rect bounds, double cornerRadius) : this(bounds, cornerRadius, 1) { }
    public void Deconstruct(out Rect bounds, out double cornerRadius) { bounds = Bounds; cornerRadius = CornerRadius; }

    // At fractional DPI the same anchored edge can land just above or below a whole
    // device pixel as its origin and height change. Remove only floating-point noise.
    private const double PixelTolerance = 1e-6;
    internal static double FloorPixel(double value) => Math.Floor(value + PixelTolerance);
    internal static double CeilingPixel(double value) => Math.Ceiling(value - PixelTolerance);
}

public enum GlassBackdropBackend { None, HostBackdropComposition, DwmSystemBackdrop, Win10AccentBlur }

/// <summary>
/// Owns a Windows desktop backdrop. A layered WPF HWND uses a clipped native companion.
/// A non-layered HWND can use full-window DWM Desktop Acrylic on Windows 11.
/// </summary>
public sealed class GlassWindowBackdrop : IDisposable {
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmSystemBackdropNone = 1;
    private const int DwmSystemBackdropTransientWindow = 3; // Desktop Acrylic, not wallpaper-only Mica.
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000;
    private const int RgnOr = 2;
    private const int RegionError = 0;
    private const int EffectPending = unchecked((int)0x8000000A);
    private static bool SupportsDwmSystemBackdrop => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    private readonly Window _window;
    private readonly GlassBackdropOptions _options;
    private readonly Brush? _originalBackground;
    private readonly HwndSourceHook _hook;
    private readonly DependencyPropertyDescriptor? _windowStateDescriptor;
    private readonly GlassBackdropRecovery _recovery;
    private HwndSource? _source;
    private nint _handle;
    private GlassWindowRegion[] _regions = [];
    private PixelRegion[]? _appliedRegions;
    private bool _wallpaperMode;
    private bool _darkTheme;
    private bool _disposed;
    private bool _refreshing;
    private bool _regionRefreshQueued;
    private bool _usedDwmBackdrop;
    private nint _monitor;
    private bool _reserveLeftInset;
    private Color? _originalTargetBackground;
    private GlassCompositionHost? _compositionHost;
    private GlassWin10AccentHost? _accentHost;
    private GlassBackdropSystemState? _systemState;
    private string _statusMessage = "Waiting for the WPF window handle.";

    private GlassWindowBackdrop(Window window, GlassBackdropOptions options) {
        _window = window;
        _options = options;
        _darkTheme = options.UseDarkTheme;
        _originalBackground = window.Background;
        _hook = WindowHook;
        _recovery = new GlassBackdropRecovery(window.Dispatcher, ApplyRefresh);
        _windowStateDescriptor = DependencyPropertyDescriptor.FromProperty(Window.WindowStateProperty, typeof(Window));
        _windowStateDescriptor?.AddValueChanged(window, OnWindowStatePropertyChanged);
        window.SourceInitialized += OnSourceInitialized;
        window.Closed += OnClosed;
        window.IsVisibleChanged += OnVisibilityChanged;
        window.StateChanged += OnStateChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        if (PresentationSource.FromVisual(window) is HwndSource source) InitializeSource(source);
    }

    public static GlassWindowBackdrop Attach(Window window, GlassBackdropOptions? options = null) {
        ArgumentNullException.ThrowIfNull(window);
        window.Dispatcher.VerifyAccess();
        return new GlassWindowBackdrop(window, options ?? new GlassBackdropOptions());
    }

    public GlassBackdropStatus Status { get; private set; } = GlassBackdropStatus.WaitingForHandle;
    public int LastHResult { get; private set; }
    public int LastRegionError { get; private set; }
    public int CompositionGeneration { get; private set; }
    /// <summary>Whether a native material is enabled. On Windows 10 this indicates acceptance of the Accent policy.</summary>
    public bool HasDesktopBackdrop => Status is GlassBackdropStatus.DesktopAcrylic or GlassBackdropStatus.ExperimentalDesktopBlur;
    public nint NativeBackdropHandle => _compositionHost?.Handle ?? _accentHost?.Handle ?? 0;
    public GlassBackdropBackend Backend { get; private set; }
    public bool SupportsSeparatedRegions => Backend is GlassBackdropBackend.HostBackdropComposition or GlassBackdropBackend.Win10AccentBlur;
    public string DiagnosticMessage { get; private set; } = "Waiting for the WPF window handle.";
    public event EventHandler? StatusChanged;
    public event EventHandler? DiagnosticChanged;

    public void SetWallpaperMode(bool enabled) {
        VerifyUsable();
        if (_wallpaperMode == enabled) return;
        _wallpaperMode = enabled;
        _recovery.ApplyNow(GlassBackdropRefreshReason.WallpaperMode);
    }

    public void SetDarkTheme(bool enabled) {
        VerifyUsable();
        if (_darkTheme == enabled) return;
        _darkTheme = enabled;
        // A clipped host composition already has a live blur. This shell paints its own
        // theme tints, so leave that host and the extended window frame in place.
        if (!_options.ManageWindowRegion && Backend != GlassBackdropBackend.DwmSystemBackdrop) {
            int dark = enabled ? 1 : 0;
            DwmSetWindowAttribute(_handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            return;
        }
        _recovery.ApplyNow(GlassBackdropRefreshReason.Theme);
    }

    /// <summary>
    /// How present the native backdrop is (0 hidden … 1 full), multiplied into every region's opacity. The backdrop is
    /// drawn by a separate host window that Windows shows at once, while the WPF content needs a render pass; holding it
    /// at 0 until the content is up (startup, restore from minimized) and then fading it in keeps the blur from arriving
    /// before the interface.
    /// </summary>
    public double Presence { get; private set; } = 1;

    public void SetPresence(double presence) {
        VerifyUsable();
        presence = Math.Clamp(double.IsFinite(presence) ? presence : 1, 0, 1);
        if (Math.Abs(presence - Presence) < .001) return;
        Presence = presence;
        SyncCompositionHost();
    }

    /// <summary>Sets the painted shapes and, when managed here, the native hit region.</summary>
    public void SetRegions(IEnumerable<GlassWindowRegion>? regions) => SetRegions(regions, reserveLeftInset: false);

    /// <summary>Reserves native backdrop space on the left while the painted shapes animate into it.</summary>
    public void SetRegions(IEnumerable<GlassWindowRegion>? regions, bool reserveLeftInset) {
        VerifyUsable();
        var snapshot = regions?.ToArray() ?? [];
        foreach (var region in snapshot) {
            if (region.Bounds.IsEmpty || !double.IsFinite(region.Bounds.X) || !double.IsFinite(region.Bounds.Y) ||
                !double.IsFinite(region.Bounds.Width) || !double.IsFinite(region.Bounds.Height) ||
                region.Bounds.Width <= 0 || region.Bounds.Height <= 0 || !double.IsFinite(region.CornerRadius) || region.CornerRadius < 0 ||
                !double.IsFinite(region.Opacity) || region.Opacity < 0 || region.Opacity > 1)
                throw new ArgumentOutOfRangeException(nameof(regions), "Glass regions require finite, positive bounds and a nonnegative radius.");
        }
        bool regionsChanged = !_regions.SequenceEqual(snapshot);
        if (!regionsChanged && _reserveLeftInset == reserveLeftInset) return;
        _reserveLeftInset = reserveLeftInset;
        if (regionsChanged) {
            _regions = snapshot;
            ApplyRegions();
        }
        SyncCompositionHost();
    }

    public void Refresh() {
        VerifyUsable();
        _recovery.ApplyNow(GlassBackdropRefreshReason.ExplicitRefresh);
    }

    private void ApplyRefresh(GlassBackdropRefresh refresh) {
        if (_handle == 0 || _source?.CompositionTarget is null) return;
        var oldStatus = Status;
        var oldBackend = Backend;
        _refreshing = true;
        try {
            if (refresh.Rebuild) {
                DisposeBackdropHosts();
                ClearDwmBackdrop();
            }
            GlassSystemPreferences.Refresh();
            Backend = GlassBackdropBackend.None;
            LastHResult = 0;
            bool usesLayeredWindow = _window.AllowsTransparency || (GetExtendedStyle(_handle) & WsExLayered) != 0;
            bool useWin10Accent = usesLayeredWindow && _options.PreferCompositionBackdrop &&
                _options.EnableExperimentalWin10Backdrop && GlassWin10AccentHost.IsSupported;
            bool transparency = (!_options.RespectSystemTransparency && !useWin10Accent) || GlassSystemPreferences.TransparencyEnabled;

            if (SystemParameters.HighContrast) SetStatus(GlassBackdropStatus.HighContrast, "Windows high contrast uses an opaque system surface.");
            else if (!transparency) SetStatus(GlassBackdropStatus.TransparencyDisabled, "Windows transparency effects are disabled.");
            else if (_wallpaperMode) SetStatus(GlassBackdropStatus.Wallpaper, "Launcher wallpaper is sampled and blurred by each GlassSurface.");
            else if (!GlassMaterial.GetDesktopBackdropEnabled(_window)) SetStatus(GlassBackdropStatus.WallpaperOnly, "Desktop material is disabled by the launcher.");
            else if (_systemState?.EnergySaverEnabled == true) SetStatus(GlassBackdropStatus.EnergySaver, "Windows energy saver disables desktop acrylic.");
            else if (useWin10Accent) ApplyWin10AccentBackdrop(refresh);
            else if (usesLayeredWindow) ApplyHostBackdrop(refresh);
            else if (SupportsDwmSystemBackdrop) ApplyDwmBackdrop(refresh);
            else SetStatus(GlassBackdropStatus.UnsupportedPlatform, "System Desktop Acrylic requires Windows 11 build 22621 or newer.");

            if (!SupportsSeparatedRegions && Status != GlassBackdropStatus.Recovering) DisposeBackdropHosts();
            if (Backend != GlassBackdropBackend.DwmSystemBackdrop) ClearDwmBackdrop();
            var dark = _darkTheme ? 1 : 0;
            DwmSetWindowAttribute(_handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            ApplyMaterial();
            ApplyRegions();
        } finally {
            _refreshing = false;
        }
        PublishRefresh(refresh, oldStatus, oldBackend);
    }

    private void ApplyHostBackdrop(GlassBackdropRefresh refresh) {
        if (!GlassCompositionHost.IsSupported) {
            SetStatus(GlassBackdropStatus.UnsupportedPlatform, "The host-backdrop brush requires Windows 11 build 22000 or newer.");
            return;
        }
        if (!_options.PreferCompositionBackdrop) {
            SetStatus(GlassBackdropStatus.LayeredWindowUnsupported, "A layered WPF window requires the clipped host-backdrop composition backend.");
            return;
        }
        try {
            if (_compositionHost is null) {
                CompositionGeneration++;
                _compositionHost = new GlassCompositionHost(_handle, QueueRegionRefresh,
                    () => _recovery.Request(GlassBackdropRefreshReason.VirtualDesktop));
            }
            string effect = _compositionHost.EnsureEffectReady();
            bool ready = _compositionHost.HasBlurredEffectBrush;
            if (ready) {
                Backend = GlassBackdropBackend.HostBackdropComposition;
                SetStatus(GlassBackdropStatus.DesktopAcrylic, $"Native host-backdrop composition is ready ({effect}).");
            } else {
                SetStatus(GlassBackdropStatus.Recovering, $"The desktop blur effect is compiling ({effect}).");
            }
            // Keep the visual connected while DWM compiles the brush under the fallback surface.
            SyncCompositionHost(_compositionHost);
            if (!ready) SetFailure(refresh, EffectPending, _statusMessage, retryable: true);
        } catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error)) {
            DisposeBackdropHosts();
            Backend = GlassBackdropBackend.None;
            int result = GlassBackdropRecovery.GetHResult(error);
            SetFailure(refresh, result, $"Native backdrop composition failed: {error.Message}", GlassBackdropRecovery.CanRetryFailure(error));
        }
    }

    private void ApplyWin10AccentBackdrop(GlassBackdropRefresh refresh) {
        try {
            if (_accentHost is null) {
                CompositionGeneration++;
                _accentHost = new GlassWin10AccentHost(_handle, QueueRegionRefresh);
            }
            Backend = GlassBackdropBackend.Win10AccentBlur;
            SetStatus(GlassBackdropStatus.ExperimentalDesktopBlur,
                "Windows accepted the experimental Accent blur policy. Visible blur depends on desktop composition.");
            SyncWin10AccentHost(_accentHost);
        } catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error)) {
            DisposeBackdropHosts();
            Backend = GlassBackdropBackend.None;
            LastHResult = GlassBackdropRecovery.GetHResult(error);
            if (error is DllNotFoundException or EntryPointNotFoundException)
                SetStatus(GlassBackdropStatus.UnsupportedPlatform, "Windows does not expose the experimental Accent blur API.");
            else SetFailure(refresh, LastHResult, $"Experimental Accent blur failed: {error.Message}", GlassBackdropRecovery.CanRetryFailure(error));
        }
    }

    private void ApplyDwmBackdrop(GlassBackdropRefresh refresh) {
        if (refresh.Rebuild || !_usedDwmBackdrop) CompositionGeneration++;
        var backdropType = DwmSystemBackdropTransientWindow;
        int result = DwmSetWindowAttribute(_handle, DwmwaSystemBackdropType, ref backdropType, sizeof(int));
        if (result < 0) {
            SetFailure(refresh, result, "Windows rejected Desktop Acrylic.", GlassBackdropRecovery.CanRetryFailure(result));
            return;
        }
        _usedDwmBackdrop = true;

        // WindowStyle=None leaves non-client rendering disabled and produces a flat gray result.
        var enabled = 2; // DWMNCRP_ENABLED.
        result = DwmSetWindowAttribute(_handle, 2, ref enabled, sizeof(int));
        if (result >= 0) {
            var margins = new Margins(-1);
            result = DwmExtendFrameIntoClientArea(_handle, ref margins);
        }
        if (result < 0) {
            SetFailure(refresh, result, "Windows rejected client-area composition.", GlassBackdropRecovery.CanRetryFailure(result));
            return;
        }
        Backend = GlassBackdropBackend.DwmSystemBackdrop;
        SetStatus(GlassBackdropStatus.DesktopAcrylic, "Windows Desktop Acrylic paints the full window bounds.");
    }

    private void ClearDwmBackdrop() {
        if (!_usedDwmBackdrop) return;
        _usedDwmBackdrop = false;
        var none = DwmSystemBackdropNone;
        DwmSetWindowAttribute(_handle, DwmwaSystemBackdropType, ref none, sizeof(int));
        var margins = new Margins(0);
        DwmExtendFrameIntoClientArea(_handle, ref margins);
        var automatic = 0; // DWMNCRP_USEWINDOWSTYLE.
        DwmSetWindowAttribute(_handle, 2, ref automatic, sizeof(int));
    }

    private void ApplyMaterial() {
        var hasTransparentMaterial = HasDesktopBackdrop || Status == GlassBackdropStatus.Wallpaper;
        var fallback = SystemParameters.HighContrast ? SystemColors.WindowColor : _darkTheme ? _options.DarkFallbackColor : _options.LightFallbackColor;
        // An external region/mask owner supplies its own opaque fallback surfaces.
        // A window-wide background would bypass that mask and fill its transparent gap.
        var transparentWindow = hasTransparentMaterial || !_options.ManageWindowRegion;
        if (_source?.CompositionTarget is { } target) target.BackgroundColor = transparentWindow ? Colors.Transparent : fallback;
        _window.SetCurrentValue(Window.BackgroundProperty, transparentWindow ? Brushes.Transparent : new SolidColorBrush(fallback));
        GlassMaterial.SetIsEnabled(_window, hasTransparentMaterial);
    }

    public void Dispose() {
        if (_disposed) return;
        _window.Dispatcher.VerifyAccess();
        _disposed = true;
        _window.SourceInitialized -= OnSourceInitialized;
        _window.Closed -= OnClosed;
        _window.IsVisibleChanged -= OnVisibilityChanged;
        _window.StateChanged -= OnStateChanged;
        _windowStateDescriptor?.RemoveValueChanged(_window, OnWindowStatePropertyChanged);
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _recovery.Dispose();
        _source?.RemoveHook(_hook);
        _systemState?.Dispose();
        DisposeBackdropHosts();
        if (_handle != 0 && IsWindow(_handle)) {
            ClearDwmBackdrop();
            if (_options.ManageWindowRegion) SetWindowRgn(_handle, 0, true);
            if (_source?.CompositionTarget is { } target && _originalTargetBackground is { } original) target.BackgroundColor = original;
        }
        _window.SetCurrentValue(Window.BackgroundProperty, _originalBackground);
        _window.ClearValue(GlassMaterial.IsEnabledProperty);
        _source = null;
        _handle = 0;
        Backend = GlassBackdropBackend.None;
        SetStatus(GlassBackdropStatus.Disposed, "Backdrop controller disposed.");
        DiagnosticMessage = _statusMessage;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void VerifyUsable() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _window.Dispatcher.VerifyAccess();
    }

    private void SetStatus(GlassBackdropStatus status, string message) {
        Status = status;
        _statusMessage = message;
    }

    private void SetFailure(GlassBackdropRefresh refresh, int hResult, string message, bool retryable) {
        LastHResult = hResult;
        bool retrying = retryable && _recovery.Retry(refresh);
        SetStatus(retrying ? GlassBackdropStatus.Recovering : GlassBackdropStatus.Failed,
            retrying || !retryable ? message : $"{message} Recovery attempts exhausted.");
    }

    private void PublishRefresh(GlassBackdropRefresh refresh, GlassBackdropStatus oldStatus, GlassBackdropBackend oldBackend) {
        string saver = _systemState?.EnergySaverEnabled == true ? "on" : "off";
        string diagnostic = $"{_statusMessage} [reason={refresh.Reasons}, generation={CompositionGeneration}, attempt={refresh.Attempt + 1}, " +
            $"HRESULT=0x{LastHResult:X8}, power={_systemState?.PowerSource ?? "unknown"}, energySaver={saver}]";
        bool diagnosticChanged = DiagnosticMessage != diagnostic;
        DiagnosticMessage = diagnostic;
        if (oldStatus != Status || oldBackend != Backend) StatusChanged?.Invoke(this, EventArgs.Empty);
        if (diagnosticChanged && !_disposed) DiagnosticChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSourceInitialized(object? sender, EventArgs args) {
        if (PresentationSource.FromVisual(_window) is HwndSource source) InitializeSource(source);
    }

    private void InitializeSource(HwndSource source) {
        _source = source;
        _handle = source.Handle;
        _monitor = GlassCompositionHost.MonitorFromWindow(_handle, 2);
        _originalTargetBackground = source.CompositionTarget?.BackgroundColor;
        source.AddHook(_hook);
        _systemState = new GlassBackdropSystemState(_handle);
        _recovery.ApplyNow(GlassBackdropRefreshReason.WindowInitialized);
    }

    private void OnClosed(object? sender, EventArgs args) => Dispose();
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => SyncCompositionHost();
    private void OnStateChanged(object? sender, EventArgs args) => SyncCompositionHost();
    // Window.StateChanged/IsIconic can lag the DP during foreground taskbar minimize animation.
    private void OnWindowStatePropertyChanged(object? sender, EventArgs args) => SyncCompositionHost();
    private void SyncCompositionHost() {
        if (_disposed || _refreshing || (_compositionHost is null && _accentHost is null)) return;
        try {
            if (_compositionHost is { } host) SyncCompositionHost(host);
            if (_accentHost is { } accentHost) SyncWin10AccentHost(accentHost);
        } catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error)) {
            // A compositor failure can happen while processing resize and window-position notifications.
            var oldStatus = Status;
            var oldBackend = Backend;
            DisposeBackdropHosts();
            Backend = GlassBackdropBackend.None;
            LastHResult = GlassBackdropRecovery.GetHResult(error);
            bool retryable = GlassBackdropRecovery.CanRetryFailure(error);
            SetStatus(retryable ? GlassBackdropStatus.Recovering : GlassBackdropStatus.Failed,
                $"Desktop composition became unavailable: {error.Message}");
            if (retryable && oldStatus != GlassBackdropStatus.Recovering)
                _recovery.Request(GlassBackdropRefreshReason.CompositionFailure);
            if (!retryable) _recovery.CancelRetry();
            ApplyMaterial();
            PublishRefresh(new GlassBackdropRefresh(GlassBackdropRefreshReason.CompositionFailure, 0), oldStatus, oldBackend);
        }
    }

    private void SyncCompositionHost(GlassCompositionHost host) {
        host.SyncBounds(
            () => !_disposed && Presence > .001 && (Backend == GlassBackdropBackend.HostBackdropComposition || Status == GlassBackdropStatus.Recovering) &&
                _window.IsVisible && _window.WindowState != WindowState.Minimized,
            pixels => {
                if (_source?.CompositionTarget is not { } target) return;
                Matrix toDevice = target.TransformToDevice;
                IReadOnlyList<GlassWindowRegion> shown = ResolveNativeRegions(pixels, toDevice);
                double presence = Presence;
                host.SetRegions(presence >= .999 ? shown : shown.Select(region => region with { Opacity = region.Opacity * presence }).ToArray(), toDevice);
            }, reserveLeftInset: _reserveLeftInset);
    }

    private void SyncWin10AccentHost(GlassWin10AccentHost host) {
        if (_source?.CompositionTarget is not { } target) return;
        Matrix toDevice = target.TransformToDevice;
        host.SyncBounds(
            () => !_disposed && Backend == GlassBackdropBackend.Win10AccentBlur && _window.IsVisible &&
                _window.WindowState != WindowState.Minimized,
            pixels => ResolveNativeRegions(pixels, toDevice), toDevice, Presence);
    }

    private IReadOnlyList<GlassWindowRegion> ResolveNativeRegions(Size pixels, Matrix toDevice) {
        Size clientSize = new(pixels.Width / toDevice.M11, pixels.Height / toDevice.M22);
        return _options.RegionsForClientSize?.Invoke(clientSize) ?? _regions;
    }

    private void DisposeBackdropHosts() {
        var host = _compositionHost;
        _compositionHost = null;
        host?.Dispose();
        var accentHost = _accentHost;
        _accentHost = null;
        accentHost?.Dispose();
    }
    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs args) {
        if (args.PropertyName == nameof(SystemParameters.HighContrast))
            _recovery.Request(GlassBackdropRefreshReason.SystemPreferences);
    }
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args) =>
        _recovery.Request(GlassBackdropRefreshReason.SystemPreferences);

    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled) {
        // Never consume input, resize, or DPI messages owned by the shell.
        var reason = _systemState?.ReadNotification(message, wParam, lParam) ?? GlassBackdropRefreshReason.None;
        if (message == 0x0047) {
            nint monitor = GlassCompositionHost.MonitorFromWindow(hwnd, 2);
            if (monitor != 0 && _monitor != monitor) reason |= GlassBackdropRefreshReason.Monitor;
            if (monitor != 0) _monitor = monitor;
        }
        if (message is 0x031A or 0x001A) reason |= GlassBackdropRefreshReason.SystemPreferences; // Theme, settings.
        if ((reason & GlassBackdropRefreshReason.RebuildReasons) != 0) _accentHost?.Suspend();
        _recovery.Request(reason);
        if (message is 0x02E0 or 0x0005) { // DPI changed / size.
            _appliedRegions = null;
            QueueRegionRefresh();
        }
        if (message is 0x0047 or 0x0018 or 0x0006 or 0x001C or 0x0005) SyncCompositionHost(); // Move, show, activate, minimize.
        if (message == 0x0047) QueueRegionRefresh(); // Reconcile after Win32 commits pending state/topmost changes.
        return 0;
    }

    private void QueueRegionRefresh() {
        if (_disposed || _regionRefreshQueued || _window.Dispatcher.HasShutdownStarted) return;
        _regionRefreshQueued = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            _regionRefreshQueued = false;
            if (!_disposed) { ApplyRegions(); SyncCompositionHost(); }
        }));
    }

    private void ApplyRegions() {
        if (_handle == 0 || _source?.CompositionTarget is not { } target) return;
        var transform = target.TransformToDevice;
        if (!_options.ManageWindowRegion) {
            LastRegionError = 0;
            return;
        }
        var origin = new NativePoint();
        if (!ClientToScreen(_handle, ref origin) || !GetWindowRect(_handle, out var windowBounds)) return;
        var offsetX = origin.X - windowBounds.Left;
        var offsetY = origin.Y - windowBounds.Top;
        var pixels = _regions.Select(region => {
            var bounds = region.Bounds;
            return new PixelRegion(
                (int)Math.Floor(bounds.Left * transform.M11) + offsetX,
                (int)Math.Floor(bounds.Top * transform.M22) + offsetY,
                (int)Math.Ceiling(bounds.Right * transform.M11) + offsetX,
                (int)Math.Ceiling(bounds.Bottom * transform.M22) + offsetY,
                (int)Math.Round(Math.Min(region.CornerRadius, Math.Min(bounds.Width, bounds.Height) / 2) * transform.M11 * 2),
                (int)Math.Round(Math.Min(region.CornerRadius, Math.Min(bounds.Width, bounds.Height) / 2) * transform.M22 * 2));
        }).ToArray();
        if (_appliedRegions is not null && _appliedRegions.SequenceEqual(pixels)) return;
        LastRegionError = 0;
        if (pixels.Length == 0) {
            if (SetWindowRgn(_handle, 0, true) != 0) _appliedRegions = pixels;
            else LastRegionError = Marshal.GetLastWin32Error();
            return;
        }

        var union = CreateRectRgn(0, 0, 0, 0);
        if (union == 0) {
            LastRegionError = Marshal.GetLastWin32Error();
            return;
        }
        try {
            foreach (var region in pixels) {
                var shape = CreateRoundRectRgn(region.Left, region.Top, region.Right + 1, region.Bottom + 1, region.EllipseWidth, region.EllipseHeight);
                if (shape == 0) {
                    LastRegionError = Marshal.GetLastWin32Error();
                    return;
                }
                try {
                    if (CombineRgn(union, union, shape, RgnOr) == RegionError) {
                        LastRegionError = Marshal.GetLastWin32Error();
                        return;
                    }
                } finally {
                    DeleteObject(shape);
                }
            }
            if (SetWindowRgn(_handle, union, true) == 0) {
                LastRegionError = Marshal.GetLastWin32Error();
                return;
            }
            // Windows owns the region after a successful SetWindowRgn call.
            union = 0;
            _appliedRegions = pixels;
        } finally {
            if (union != 0) DeleteObject(union);
        }
    }

    private readonly record struct PixelRegion(int Left, int Top, int Right, int Bottom, int EllipseWidth, int EllipseHeight);
    [StructLayout(LayoutKind.Sequential)] private struct Margins(int width) {
        public int Left = width;
        public int Right = width;
        public int Top = width;
        public int Bottom = width;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    private static long GetExtendedStyle(nint hwnd) => nint.Size == 8 ? GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() : GetWindowLong(hwnd, GwlExStyle);

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int CombineRgn(nint destination, nint source1, nint source2, int mode);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint handle);
}
