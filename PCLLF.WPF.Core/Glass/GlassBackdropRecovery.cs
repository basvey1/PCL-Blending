// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PCLLF.Wpf.Glass;

[Flags]
internal enum GlassBackdropRefreshReason {
    None = 0,
    WindowInitialized = 1,
    ExplicitRefresh = 2,
    WallpaperMode = 4,
    Theme = 8,
    SystemPreferences = 16,
    DisplayTopology = 32,
    Monitor = 64,
    Dpi = 128,
    DesktopComposition = 256,
    SystemResume = 512,
    DisplayWake = 1024,
    PowerSource = 2048,
    EnergySaver = 4096,
    CompositionFailure = 8192,
    VirtualDesktop = 16384,
    RebuildReasons = DisplayTopology | Monitor | Dpi | DesktopComposition | SystemResume | DisplayWake | PowerSource | EnergySaver | VirtualDesktop
}

internal readonly record struct GlassBackdropRefresh(GlassBackdropRefreshReason Reasons, int Attempt) {
    internal bool Rebuild => Attempt == 0 && (Reasons & GlassBackdropRefreshReason.RebuildReasons) != 0;
    internal bool CanRetry => Attempt < GlassBackdropRecovery.RetryDelays.Length;
}

internal sealed class GlassBackdropRecovery : IDisposable {
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(150);
    internal static ReadOnlySpan<int> RetryDelays => [200, 500, 1000]; // Milliseconds after the preceding attempt.
    private readonly DispatcherTimer _timer;
    private readonly Action<GlassBackdropRefresh> _apply;
    private GlassBackdropRefreshReason _pendingReasons;
    private GlassBackdropRefresh? _retry;
    private bool _disposed;

    internal GlassBackdropRecovery(Dispatcher dispatcher, Action<GlassBackdropRefresh> apply) {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += OnTick;
        _apply = apply;
    }

    internal void Request(GlassBackdropRefreshReason reason) {
        var dispatcher = _timer.Dispatcher;
        if (reason == GlassBackdropRefreshReason.None || dispatcher.HasShutdownStarted) return;
        if (!dispatcher.CheckAccess()) {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Request(reason)));
            return;
        }
        if (_disposed) return;
        _pendingReasons |= reason;
        if ((reason & GlassBackdropRefreshReason.RebuildReasons) != 0) _retry = null;
        else if (_retry is not null) return;
        Schedule(SettleDelay);
    }

    internal void ApplyNow(GlassBackdropRefreshReason reason) {
        if (_disposed) return;
        _retry = null;
        _pendingReasons |= reason;
        OnTick(this, EventArgs.Empty);
    }

    internal bool Retry(GlassBackdropRefresh refresh) {
        if (_disposed || !refresh.CanRetry) return false;
        // A new display or power event already has a refresh queued after its own settle delay.
        if ((_pendingReasons & GlassBackdropRefreshReason.RebuildReasons) != 0) return true;
        _retry = refresh with { Attempt = refresh.Attempt + 1 };
        Schedule(TimeSpan.FromMilliseconds(RetryDelays[refresh.Attempt]));
        return true;
    }

    internal void CancelRetry() {
        if (_retry is null) return;
        _retry = null;
        if (_pendingReasons == GlassBackdropRefreshReason.None) _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs args) {
        _timer.Stop();
        var refresh = _retry ?? new GlassBackdropRefresh(GlassBackdropRefreshReason.None, 0);
        _retry = null;
        refresh = refresh with { Reasons = refresh.Reasons | _pendingReasons };
        _pendingReasons = GlassBackdropRefreshReason.None;
        _apply(refresh);
    }

    private void Schedule(TimeSpan delay) {
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    internal static bool IsNativeFailure(Exception error) =>
        error is COMException or Win32Exception or DllNotFoundException or EntryPointNotFoundException;

    internal static int GetHResult(Exception error) => error is Win32Exception { NativeErrorCode: > 0 } win32
        ? unchecked((int)0x80070000) | (win32.NativeErrorCode & 0xFFFF)
        : error.HResult;

    internal static bool CanRetryFailure(Exception error) =>
        error is COMException or Win32Exception && CanRetryFailure(GetHResult(error));

    internal static bool CanRetryFailure(int hResult) => hResult is not (
        unchecked((int)0x80004001) or // E_NOTIMPL
        unchecked((int)0x80004002) or // E_NOINTERFACE
        unchecked((int)0x80070005) or // E_ACCESSDENIED
        unchecked((int)0x80070057));  // E_INVALIDARG

    public void Dispose() {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}

internal sealed class GlassBackdropSystemState : IDisposable {
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;
    private const int UnknownPowerSource = -1;
    private static readonly Guid SessionDisplayStatus = new("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
    private static readonly Guid AcDcPowerSource = new("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
    private static readonly Guid BatterySaverStatus = new("e00958c0-c213-4ace-ac77-fecced2eeea5");
    private static readonly Guid EnergySaverStatus = new("550e8400-e29b-41d4-a716-446655440000");

    private readonly nint[] _registrations;
    private int _powerSource = UnknownPowerSource;
    private int _displayState = 1; // On. The registration can immediately report the current state.
    private bool _batterySaver;
    private bool? _energySaver;

    internal GlassBackdropSystemState(nint hwnd) {
        ReadPowerStatus();
        _registrations = [
            RegisterPowerSettingNotification(hwnd, in SessionDisplayStatus, 0),
            RegisterPowerSettingNotification(hwnd, in AcDcPowerSource, 0),
            RegisterPowerSettingNotification(hwnd, in BatterySaverStatus, 0),
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) ? RegisterPowerSettingNotification(hwnd, in EnergySaverStatus, 0) : 0
        ];
    }

    internal bool EnergySaverEnabled => _energySaver ?? _batterySaver;
    internal string PowerSource => _powerSource switch { 0 => "AC", 1 => "battery", 2 => "short-term", _ => "unknown" };

    internal GlassBackdropRefreshReason ReadNotification(int message, nint reason, nint data) {
        if (message == 0x007E) return GlassBackdropRefreshReason.DisplayTopology; // WM_DISPLAYCHANGE.
        if (message == 0x031E) return GlassBackdropRefreshReason.DesktopComposition; // WM_DWMCOMPOSITIONCHANGED.
        if (message == 0x02E0) return GlassBackdropRefreshReason.Dpi; // WM_DPICHANGED.
        if (message != WmPowerBroadcast) return GlassBackdropRefreshReason.None;
        if (reason is 0x12 or 0x07) { // PBT_APMRESUMEAUTOMATIC / PBT_APMRESUMESUSPEND.
            ReadPowerStatus();
            return GlassBackdropRefreshReason.SystemResume;
        }
        if (reason == 0x0A) return ReadPowerStatus(); // PBT_APMPOWERSTATUSCHANGE also reports battery percentage.
        if (reason != PbtPowerSettingChange || data == 0 || Marshal.ReadInt32(data, 16) != sizeof(uint))
            return GlassBackdropRefreshReason.None;
        Guid setting = Marshal.PtrToStructure<Guid>(data);
        int value = Marshal.ReadInt32(data, 20);
        if (setting == SessionDisplayStatus && value is >= 0 and <= 2) {
            bool wokeDisplay = value == 1 && _displayState != 1;
            _displayState = value;
            return wokeDisplay ? GlassBackdropRefreshReason.DisplayWake : GlassBackdropRefreshReason.None;
        }
        if (setting == AcDcPowerSource && value is >= 0 and <= 2 && value != _powerSource) {
            _powerSource = value;
            return GlassBackdropRefreshReason.PowerSource;
        }
        bool oldSaver = EnergySaverEnabled;
        if (setting == BatterySaverStatus && value is 0 or 1) _batterySaver = value == 1;
        if (setting == EnergySaverStatus && value is >= 0 and <= 2) _energySaver = value != 0;
        return oldSaver != EnergySaverEnabled ? GlassBackdropRefreshReason.EnergySaver : GlassBackdropRefreshReason.None;
    }

    private GlassBackdropRefreshReason ReadPowerStatus() {
        if (!GetSystemPowerStatus(out var power)) return GlassBackdropRefreshReason.None;
        GlassBackdropRefreshReason reason = GlassBackdropRefreshReason.None;
        int source = power.AcLineStatus switch { 1 => 0, 0 => 1, _ => UnknownPowerSource };
        // An offline AC line can mean the already identified short-term (UPS) power source.
        if (source != UnknownPowerSource && source != _powerSource && !(source == 1 && _powerSource == 2)) {
            _powerSource = source;
            reason |= GlassBackdropRefreshReason.PowerSource;
        }
        bool oldSaver = EnergySaverEnabled;
        _batterySaver = power.SystemStatusFlag == 1;
        if (oldSaver != EnergySaverEnabled) reason |= GlassBackdropRefreshReason.EnergySaver;
        return reason;
    }

    public void Dispose() {
        foreach (nint registration in _registrations) {
            if (registration != 0) UnregisterPowerSettingNotification(registration);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("user32.dll")] private static extern nint RegisterPowerSettingNotification(nint hwnd, in Guid setting, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterPowerSettingNotification(nint notification);
}
