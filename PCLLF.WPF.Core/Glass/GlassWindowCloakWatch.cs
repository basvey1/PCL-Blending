// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PCLLF.Wpf.Glass;

/// <summary>Observes DWM visibility for a window and its in-process root owner.</summary>
internal sealed class GlassWindowCloakWatch : IDisposable {
    private const uint RootOwner = 3; // GA_ROOTOWNER
    private const uint CloakedEvent = 0x8017;
    private const uint UncloakedEvent = 0x8018;
    private const int CloakedAttribute = 14; // DWMWA_CLOAKED
    private readonly nint _window;
    private readonly nint _rootOwner;
    private readonly Action<bool> _changed;
    private readonly WinEventProcedure _callback;
    private nint _hook;

    internal GlassWindowCloakWatch(nint window, Action<bool> changed) {
        _window = window;
        _changed = changed;
        uint process = (uint)Environment.ProcessId;
        nint owner = GetAncestor(window, RootOwner);
        if (owner != 0 && owner != window && GetWindowThreadProcessId(owner, out uint ownerProcess) != 0 && ownerProcess == process)
            _rootOwner = owner;
        _callback = OnWinEvent;
        // The shell can cloak our HWND. Watch both events regardless of which process
        // sends them, and accept only the window or root owner in OnWinEvent.
        _hook = SetWinEventHook(CloakedEvent, UncloakedEvent, 0, _callback, 0, 0, 0);
        if (_hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not watch backdrop owner visibility.");
    }

    internal bool IsUncloaked => _hook != 0 && IsWindowUncloaked(_window) && (_rootOwner == 0 || IsWindowUncloaked(_rootOwner));

    internal static bool IsWindowUncloaked(nint hwnd) {
        int result = DwmGetWindowAttribute(hwnd, CloakedAttribute, out uint flags, sizeof(uint));
        if (result < 0) throw new COMException("Windows could not query backdrop owner visibility.", result);
        return flags == 0;
    }

    private void OnWinEvent(nint hook, uint message, nint hwnd, int objectId, int childId, uint thread, uint time) {
        if (_hook == 0 || hook != _hook || hwnd == 0 || (hwnd != _window && hwnd != _rootOwner) ||
            objectId != 0 || childId != 0) return; // OBJID_WINDOW / CHILDID_SELF
        _changed(message == CloakedEvent);
    }

    public void Dispose() {
        nint hook = _hook;
        _hook = 0;
        if (hook != 0) UnhookWinEvent(hook);
        GC.KeepAlive(_callback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEventProcedure(nint hook, uint message, nint hwnd, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        WinEventProcedure callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out uint value, int size);
}
