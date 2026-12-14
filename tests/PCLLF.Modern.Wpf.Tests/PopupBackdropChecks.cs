using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class PopupBackdropChecks {
    internal static void Run() {
        var anchor = new Border { Width = 60, Height = 30 };
        using var source = new HwndSource(new HwndSourceParameters("Tooltip backdrop fixture", 60, 30) {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = anchor };
        anchor.Measure(new Size(60, 30));
        anchor.Arrange(new Rect(0, 0, 60, 30));
        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(GlassPopupBackdrop.EnableProperty, true);
        var surface = new FrameworkElementFactory(typeof(GlassSurface));
        surface.SetValue(GlassSurface.ExtendWallpaperProperty, true);
        root.AppendChild(surface);
        var tip = new ToolTip {
            PlacementTarget = anchor, Template = new ControlTemplate(typeof(ToolTip)) { VisualTree = root },
            Width = 8, Height = 8, Opacity = 0
        };
        var leaseProperty = (DependencyProperty)typeof(GlassPopupBackdrop)
            .GetField("LeaseProperty", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        object Field(object lease, string name) =>
            lease.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(lease);
        void Drain(DispatcherPriority priority) => tip.Dispatcher.Invoke(priority, new Action(() => { }));
        (Grid Pane, object Lease) Open() {
            tip.IsOpen = true;
            Drain(DispatcherPriority.Input);
            var pane = (Grid)VisualTreeHelper.GetChild(tip, 0);
            return (pane, pane.GetValue(leaseProperty) ?? throw new InvalidOperationException("Missing tooltip lease."));
        }
        void Close() {
            tip.IsOpen = false;
            Drain(DispatcherPriority.ApplicationIdle);
        }

        try {
            var wallpaper = new DrawingImage(new GeometryDrawing(Brushes.White, null,
                new RectangleGeometry(new Rect(0, 0, 1, 1))));
            GlassMaterial.SetWallpaperSource(tip, wallpaper);
            GlassMaterial.SetWallpaperHost(tip, anchor);
            var (pane, wallpaperLease) = Open();
            if (GlassMaterial.GetWallpaperHost(pane) is not { } mirror || ReferenceEquals(mirror, anchor) ||
                !ReferenceEquals(wallpaper, GlassMaterial.GetWallpaperSource(pane)) ||
                Field(wallpaperLease, "_nativeStart") != null || Field(wallpaperLease, "_systemState") != null)
                throw new InvalidOperationException("Wallpaper tooltip did not align immediately without native setup.");
            Close();

            GlassMaterial.SetWallpaperSource(tip, null);
            GlassMaterial.SetWallpaperHost(tip, null);
            GlassMaterial.SetDesktopBackdropEnabled(tip, true);
            var (_, firstLease) = Open();
            if (!SystemParameters.HighContrast && GlassSystemPreferences.TransparencyEnabled &&
                (GlassWin10AccentHost.IsSupported || GlassCompositionHost.IsSupported)) {
                if (Field(firstLease, "_nativeStart") is not DispatcherOperation pending ||
                    pending.Priority != DispatcherPriority.Background || pending.Status != DispatcherOperationStatus.Pending ||
                    Field(firstLease, "_systemState") != null)
                    throw new InvalidOperationException("Desktop tooltip performed native setup before input.");
                Close();
                if (Field(firstLease, "_systemState") != null)
                    throw new InvalidOperationException("Closed tooltip initialized a desktop backdrop.");

                var (nextPane, nextLease) = Open();
                var cancel = (DispatcherOperation)Field(nextLease, "_nativeStart");
                GlassPopupBackdrop.SetEnable(nextPane, false);
                if (cancel.Status != DispatcherOperationStatus.Aborted)
                    throw new InvalidOperationException("Disposing the tooltip lease did not cancel native setup.");
                GlassPopupBackdrop.SetEnable(nextPane, true);
                Drain(DispatcherPriority.ApplicationIdle);
                if (Field(nextPane.GetValue(leaseProperty), "_systemState") == null)
                    throw new InvalidOperationException("An open desktop tooltip never started native setup.");
                Console.WriteLine("PASS desktop tooltip defers native setup past input, cancels on close and starts when kept open.");
            }
            Console.WriteLine("PASS wallpaper tooltip aligns before background work without native setup.");
        } finally { Close(); }
    }
}
