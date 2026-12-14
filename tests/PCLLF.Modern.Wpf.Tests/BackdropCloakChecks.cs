using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class BackdropCloakChecks {
    private const int CloakAttribute = 13;
    private const uint CloakedEvent = 0x8017;
    private const uint UncloakedEvent = 0x8018;

    internal static void Run() {
        using var owner = CreateWindow("Backdrop owner");
        using var popup = CreateWindow("Owned backdrop popup", owner.Handle);
        using var unrelated = CreateWindow("Unrelated backdrop fixture");

        var events = new List<bool>();
        using var watch = new GlassWindowCloakWatch(popup.Handle, events.Add);
        NotifyWinEvent(CloakedEvent, unrelated.Handle, 0, 0);
        NotifyWinEvent(CloakedEvent, popup.Handle, -4, 0); // OBJID_CLIENT is not a window event.
        NotifyWinEvent(CloakedEvent, popup.Handle, 0, 1);
        NotifyWinEvent(CloakedEvent, owner.Handle, 0, 0);
        NotifyWinEvent(UncloakedEvent, popup.Handle, 0, 0);
        PumpUntil(() => events.Count >= 2);
        Require(events.SequenceEqual(new[] { true, false }), "Cloak watcher did not filter unrelated windows and accessible children.");

        var afterDispose = new List<bool>();
        using var sentinel = new GlassWindowCloakWatch(popup.Handle, afterDispose.Add);
        NotifyWinEvent(CloakedEvent, popup.Handle, 0, 0);
        watch.Dispose();
        NotifyWinEvent(UncloakedEvent, popup.Handle, 0, 0);
        PumpUntil(() => afterDispose.Contains(false));
        Require(!watch.IsUncloaked && events.Count == 2, "Disposed cloak watcher received an event or reported its window as available.");

        Require(sentinel.IsUncloaked, "The ordinary popup fixture is unexpectedly cloaked.");
        AssertNativeCloak(owner.Handle, sentinel);
        AssertNativeCloak(popup.Handle, sentinel);
        Console.WriteLine("PASS WinEvent cloak/uncloak delivery, owner filtering, disposal and actual DWM cloak state.");
        if (GlassCompositionHost.IsSupported) CheckCompositionCompanion();
    }

    private static void CheckCompositionCompanion() {
        using var owner = new HwndSource(new HwndSourceParameters("Offscreen backdrop owner", 32, 32) {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080,
            PositionX = -30000, PositionY = -30000
        });
        ShowWindow(owner.Handle, 4); // SW_SHOWNOACTIVATE
        GlassCompositionHost scheduledHost = null;
        int rebuilds = 0;
        using var host = new GlassCompositionHost(owner.Handle,
            () => owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => scheduledHost?.SyncBounds(() => true))),
            () => rebuilds++);
        scheduledHost = host;
        nint backdrop = host.Handle;
        host.SetRegions([new GlassWindowRegion(new Rect(0, 0, 24, 24), 4)], Matrix.Identity);
        host.SyncBounds(() => true);
        Require(IsWindowVisible(host.Handle), "The real Win11 backdrop fixture was not visible before cloak.");
        SetCloak(owner.Handle, 1);
        try {
            PumpUntil(() => !IsWindowVisible(host.Handle));
            Require(IsWindowVisible(owner.Handle), "The owner fixture lost its WS_VISIBLE state instead of only being cloaked.");
            host.SyncBounds(() => true);
            Require(!IsWindowVisible(host.Handle), "Bounds sync made the companion visible while its owner was cloaked.");
        } finally { SetCloak(owner.Handle, 0); }
        PumpUntil(() => IsWindowVisible(host.Handle));
        Require(rebuilds == 0, "Returning to the same desktop needlessly rebuilt the composition host.");

        // Model a companion that is still assigned to the desktop the owner left.
        SetCloak(owner.Handle, 1);
        PumpUntil(() => !IsWindowVisible(host.Handle));
        SetCloak(host.Handle, 1);
        SetCloak(owner.Handle, 0);
        PumpUntil(() => rebuilds != 0);
        host.SyncBounds(() => true);
        Require(!IsWindowVisible(host.Handle) && rebuilds == 1, "A companion on the old desktop resurfaced or repeatedly queued rebuilds.");
        host.Dispose();
        Require(!IsWindow(backdrop), "Disposing the Win11 host left a native backdrop window behind.");
        Console.WriteLine("PASS Win11 native backdrop hides on owner cloak, resumes, and rebuilds a companion on the old desktop.");
    }

    private static HwndSource CreateWindow(string name, nint owner = 0) => new(new HwndSourceParameters(name, 1, 1) {
        WindowStyle = unchecked((int)0x80000000), // Hidden WS_POPUP. ParentWindow sets its Win32 owner.
        ExtendedWindowStyle = 0x00000080, // WS_EX_TOOLWINDOW
        ParentWindow = owner
    });

    private static void AssertNativeCloak(nint hwnd, GlassWindowCloakWatch watch) {
        SetCloak(hwnd, 1);
        try {
            Require(!watch.IsUncloaked, "A DWM-cloaked popup or root owner was eligible to show a backdrop.");
        } finally {
            SetCloak(hwnd, 0);
        }
        Require(watch.IsUncloaked, "Removing DWM cloak did not make the popup and root owner eligible again.");
    }

    private static void SetCloak(nint hwnd, int cloak) {
        int result = DwmSetWindowAttribute(hwnd, CloakAttribute, ref cloak, sizeof(int));
        if (result < 0) throw new COMException("Could not change the fixture's DWM cloak state.", result);
    }

    private static void PumpUntil(Func<bool> condition) {
        if (condition()) return;
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => frame.Continue = !condition() && DateTime.UtcNow < deadline;
        timer.Start();
        try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
        Require(condition(), "Timed out waiting for WinEvent notifications.");
    }

    private static void Require(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }

    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint message, nint hwnd, int objectId, int childId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
