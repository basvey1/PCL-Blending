// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace PCLLF.Wpf.Glass;

/// <summary>Owns the redirected HWNDs that DWM blurs behind a layered WPF window on Windows 10.</summary>
internal sealed class GlassWin10AccentHost : IDisposable {
    private const string ClassName = "PCLLF.Glass.Win10AccentBackdrop.1";
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;
    private const int WsExTopmost = 0x00000008;
    private const uint WsPopup = 0x80000000;
    private const uint WsDisabled = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint PositionFlags = SwpNoActivate | SwpNoOwnerZOrder;
    private const uint GwHwndNext = 2;
    private const int SmRemoteSession = 0x1000;
    private const double CornerInsetFactor = 0.2928932188134525; // 1 - 1/sqrt(2)
    private const int CornerPixelGuard = 2;
    private const double VisibilityThreshold = .5;
    private const int WcaAccentPolicy = 19;
    private const int AccentEnableBlurBehind = 3;
    private const int ErrorClassAlreadyExists = 1410;
    private const int ErrorGenFailure = 31;
    private static readonly object ClassGate = new();
    private static readonly WindowProcedure Procedure = BackdropWindowProcedure;
    private static bool _classRegistered;

    private readonly nint _owner;
    private readonly Action _queueSync;
    private readonly GlassWindowCloakWatch _cloakWatch;
    private readonly List<Companion> _companions = [];
    private bool _suspended;
    private bool _resetCompanions;

    internal nint Handle => _companions.Count > 0 ? _companions[0].Handle : 0;

    internal static bool IsSupported =>
        OperatingSystem.IsWindows() && SupportsPlatform(RuntimeInformation.ProcessArchitecture, Environment.OSVersion.Version) &&
        GetSystemMetrics(SmRemoteSession) == 0;

    // Windows 10 21H2 (including LTSC 2021) can leave unowned Accent companions
    // visible after desktop/display switches. Use the existing wallpaper fallback on that build (#93).
    internal static bool SupportsPlatform(Architecture architecture, Version version) =>
        architecture == Architecture.X64 && version.Major == 10 && version.Build is not 19044 and < 22000;

    internal GlassWin10AccentHost(nint owner, Action queueSync) {
        _owner = owner;
        _queueSync = queueSync;
        int result = DwmIsCompositionEnabled(out bool compositionEnabled);
        if (result < 0) throw new COMException("Windows could not query desktop composition.", result);
        if (!compositionEnabled) throw new COMException("Desktop composition is disabled.", unchecked((int)0x80263001));

        RegisterWindowClass();
        _cloakWatch = new GlassWindowCloakWatch(owner, OnOwnerCloakChanged);
        try {
            if (_cloakWatch.IsUncloaked) _companions.Add(CreateCompanion());
        } catch {
            _cloakWatch.Dispose();
            throw;
        }
    }

    private void OnOwnerCloakChanged(bool cloaked) {
        if (_suspended) return;
        // A window moved to another virtual desktop must not reuse companions from its old desktop.
        if (cloaked) {
            _resetCompanions = true;
            HideCompanions(0);
        }
        _queueSync();
    }

    internal void Suspend() {
        // A display transition rebuilds the host after the existing settle delay.
        _suspended = true;
        HideCompanions(0);
    }

    private static Companion CreateCompanion() {
        // An owned popup would stay above its Win32 owner. The controller owns the lifetime;
        // the native host follows directly below the WPF HWND and is skipped by hit testing.
        nint hwnd = CreateWindowEx(WsExToolWindow | WsExNoActivate, ClassName, string.Empty, WsPopup | WsDisabled,
            0, 0, 1, 1, 0, 0, GetModuleHandle(null), 0);
        if (hwnd == 0) throw LastNativeError("Windows could not create the blur companion.");
        try {
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            int result = DwmExtendFrameIntoClientArea(hwnd, ref margins);
            if (result < 0) throw new COMException("Windows rejected the blur companion's frame extension.", result);
            EnableBlur(hwnd);
            return new Companion(hwnd);
        } catch {
            DestroyWindow(hwnd);
            throw;
        }
    }

    internal void SyncBounds(Func<bool> shouldBeVisible, Func<Size, IReadOnlyList<GlassWindowRegion>> getRegions,
                             Matrix toDevice, double presence) {
        if (_suspended) return;
        if (_resetCompanions) {
            _resetCompanions = false;
            DestroyCompanions();
        }
        var origin = new NativePoint();
        if (presence < VisibilityThreshold || !shouldBeVisible() || !IsWindowVisible(_owner) || IsIconic(_owner)) {
            HideCompanions(0);
            return;
        }
        if (!_cloakWatch.IsUncloaked) {
            DestroyCompanions();
            return;
        }
        if (!ClientToScreen(_owner, ref origin) || !GetClientRect(_owner, out NativeRect client) ||
            client.Right <= 0 || client.Bottom <= 0) {
            HideCompanions(0);
            return;
        }

        var clientSize = new Size(client.Right, client.Bottom);
        bool ownerTopmost = (GetWindowLong(_owner, GwlExStyle) & WsExTopmost) != 0;
        nint insertAfter = _owner;
        int shown = 0;
        foreach (GlassWindowRegion region in getRegions(clientSize)) {
            if (_suspended || _resetCompanions) break;
            // Accent has binary visibility. Wait until the foreground tint is visible.
            if (region.Opacity * presence < VisibilityThreshold) continue;
            Int32Rect pixels = InscribedPixelBounds(region, toDevice, clientSize);
            if (pixels.IsEmpty) continue;
            if (shown == _companions.Count) _companions.Add(CreateCompanion());
            Companion companion = _companions[shown++];
            var bounds = new Int32Rect(origin.X + pixels.X, origin.Y + pixels.Y, pixels.Width, pixels.Height);
            companion.Position(insertAfter, bounds, ownerTopmost);
            insertAfter = companion.Handle;
        }
        if (_suspended || _resetCompanions || !shouldBeVisible() || !IsWindowVisible(_owner) || IsIconic(_owner)) shown = 0;
        HideCompanions(shown);
    }

    internal static Int32Rect InscribedPixelBounds(GlassWindowRegion region, Matrix toDevice, Size clientSize) {
        // DWM can paint outside a GDI window region. Inscribe the native window's entire
        // rectangle in the rounded foreground shape to protect its corners and the gaps.
        Rect bounds = region.Bounds;
        if (bounds.IsEmpty) return Int32Rect.Empty;
        double inset = Math.Min(region.CornerRadius, Math.Min(bounds.Width, bounds.Height) / 2) * CornerInsetFactor;
        bounds.Inflate(-inset, -inset);
        bounds.Transform(toDevice);
        bounds.Intersect(new Rect(clientSize));
        if (bounds.IsEmpty) return Int32Rect.Empty;
        // Leave room for pixel rounding and antialiasing differences at the corner.
        int guard = inset > 0 ? CornerPixelGuard : 0;
        int left = (int)GlassWindowRegion.CeilingPixel(bounds.Left) + guard, top = (int)GlassWindowRegion.CeilingPixel(bounds.Top) + guard;
        int right = (int)GlassWindowRegion.FloorPixel(bounds.Right) - guard, bottom = (int)GlassWindowRegion.FloorPixel(bounds.Bottom) - guard;
        return right > left && bottom > top ? new Int32Rect(left, top, right - left, bottom - top) : Int32Rect.Empty;
    }

    private void HideCompanions(int start) {
        for (int index = start; index < _companions.Count; index++)
            _companions[index].Hide();
    }

    private static unsafe void EnableBlur(nint hwnd) {
        var policy = new AccentPolicy { State = AccentEnableBlurBehind };
        var data = new WindowCompositionAttributeData {
            Attribute = WcaAccentPolicy,
            Data = (nint)(&policy),
            SizeOfData = (nuint)sizeof(AccentPolicy)
        };
        if (SetWindowCompositionAttribute(hwnd, ref data) == 0)
            throw LastNativeError("Windows rejected the experimental Accent blur policy.");
    }

    public void Dispose() {
        _suspended = true;
        _cloakWatch.Dispose();
        DestroyCompanions();
    }

    private void DestroyCompanions() {
        foreach (var companion in _companions) {
            companion.Hide();
            DestroyWindow(companion.Handle);
        }
        _companions.Clear();
    }

    private static Win32Exception LastNativeError(string message) {
        int error = Marshal.GetLastWin32Error();
        return new Win32Exception(error == 0 ? ErrorGenFailure : error, message);
    }

    private static void RegisterWindowClass() {
        lock (ClassGate) {
            if (_classRegistered) return;
            var windowClass = new WindowClass {
                Size = (uint)Marshal.SizeOf<WindowClass>(), Instance = GetModuleHandle(null), ClassName = ClassName,
                Procedure = Marshal.GetFunctionPointerForDelegate(Procedure)
            };
            if (RegisterClassEx(ref windowClass) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
                throw LastNativeError("Windows could not register the blur companion's window class.");
            _classRegistered = true;
        }
    }

    private static nint BackdropWindowProcedure(nint hwnd, uint message, nint wParam, nint lParam) => message switch {
        0x0084 => -1, // HTTRANSPARENT.
        0x0021 => 3, // MA_NOACTIVATE.
        0x0014 => 1, // The accent needs an unpainted redirection surface.
        _ => DefWindowProc(hwnd, message, wParam, lParam)
    };

    private sealed class Companion(nint handle) {
        private Int32Rect _bounds;
        internal nint Handle => handle;

        internal void Position(nint insertAfter, Int32Rect bounds, bool topmost) {
            if (((GetWindowLong(Handle, GwlExStyle) & WsExTopmost) != 0) != topmost) {
                Hide();
                if (!SetWindowPos(Handle, topmost ? -1 : -2, 0, 0, 0, 0, PositionFlags | SwpNoSize | SwpNoMove))
                    throw LastNativeError("Windows could not set the blur companion's z-order band.");
            }
            if (bounds == _bounds && GetWindow(insertAfter, GwHwndNext) == Handle && IsWindowVisible(Handle)) return;
            uint flags = PositionFlags | SwpShowWindow;
            if (bounds.Width == _bounds.Width && bounds.Height == _bounds.Height) flags |= SwpNoSize;
            if (bounds.X == _bounds.X && bounds.Y == _bounds.Y) flags |= SwpNoMove;
            if (!SetWindowPos(Handle, insertAfter, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags))
                throw LastNativeError("Windows could not position the blur companion.");
            _bounds = bounds;
        }

        internal void Hide() {
            if (IsWindowVisible(Handle)) ShowWindow(Handle, 0);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass {
        public uint Size; public uint Style; public nint Procedure; public int ClassExtra; public int WindowExtra;
        public nint Instance; public nint Icon; public nint Cursor; public nint Background;
        public string? MenuName; public string ClassName; public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct AccentPolicy { public int State, Flags, GradientColor, AnimationId; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowCompositionAttributeData { public int Attribute; public nint Data; public nuint SizeOfData; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint exStyle, string windowClass, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? moduleName);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
}
