// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Reads the current desktop image and its placement in physical screen pixels.</summary>
internal sealed class GlassSystemWallpaper
{
    private const int DecodeLimit = 1920;
    private const uint MonitorDefaultToNearest = 2;
    private const uint GetDeviceInterfaceName = 1;

    internal enum WallpaperPosition { Center, Tile, Stretch, Fit, Fill, Span }
    internal readonly record struct Snapshot(string? Path, Rect MonitorBounds, Rect DesktopBounds,
        WallpaperPosition Position, Color BackgroundColor);
    internal sealed record WallpaperImage(ImageSource Source, Size PixelSize);
    internal readonly record struct Monitor(string? DeviceName, Rect Bounds);

    // Continue discovering wallpaper slideshows and in-place file changes while the window is idle.
    internal struct PollSchedule
    {
        private Rect? _viewport;
        private long _nextPoll;

        internal bool TryStart(Rect viewport, long now, bool force = false)
        {
            if (!force && _viewport == viewport && now < _nextPoll) return false;
            _viewport = viewport;
            _nextPoll = now + 5000;
            return true;
        }
    }

    private string? _cachedPath;
    private (DateTime LastWriteTimeUtc, long Length) _cachedFile;
    private WallpaperImage? _cachedImage;

    internal static Snapshot? Read(Monitor monitor)
    {
        IDesktopWallpaper? desktop = null;
        try
        {
            desktop = (IDesktopWallpaper)new DesktopWallpaper();
            Rect monitorBounds = monitor.Bounds;
            Rect desktopBounds = monitorBounds;
            string? matchingDevice = null, matchingBounds = null;
            if (desktop.GetMonitorDevicePathCount(out uint count) == 0)
            {
                var devicePaths = GetMonitorDevicePaths(monitor.DeviceName);
                for (uint index = 0; index < count; index++)
                {
                    // S_FALSE identifies a remembered monitor that is currently disconnected.
                    if (desktop.GetMonitorDevicePathAt(index, out string? id) != 0 || string.IsNullOrEmpty(id) ||
                        desktop.GetMonitorRect(id, out NativeRect bounds) != 0 || !bounds.IsValid) continue;
                    Rect candidateBounds = bounds.ToRect();
                    desktopBounds.Union(candidateBounds);
                    if (candidateBounds == monitorBounds) matchingBounds ??= id;
                    if (devicePaths.Contains(id)) matchingDevice ??= id;
                }
            }

            string? monitorId = matchingDevice ?? matchingBounds;
            string? path = desktop.GetWallpaper(monitorId, out string? wallpaper) == 0 &&
                !string.IsNullOrWhiteSpace(wallpaper) ? wallpaper : null;
            if (desktop.GetPosition(out WallpaperPosition position) != 0) position = WallpaperPosition.Fill;
            uint color = desktop.GetBackgroundColor(out uint background) == 0 ? background : 0;
            return new Snapshot(path, monitorBounds, desktopBounds, position,
                Color.FromRgb((byte)(color & 255), (byte)((color >> 8) & 255), (byte)((color >> 16) & 255)));
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (desktop is not null) Marshal.ReleaseComObject(desktop);
        }
    }

    internal static Monitor? GetMonitor(nint hwnd) =>
        TryGetMonitorInfo(hwnd, out var info) ? new Monitor(info.DeviceName, info.Monitor.ToRect()) : null;

    private static bool TryGetMonitorInfo(nint hwnd, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        nint monitor = hwnd != 0 ? MonitorFromWindow(hwnd, MonitorDefaultToNearest) : 0;
        return monitor != 0 && GetMonitorInfo(monitor, ref info) && info.Monitor.IsValid;
    }

    private static HashSet<string> GetMonitorDevicePaths(string? deviceName)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(deviceName)) return paths;
        int size = Marshal.SizeOf<DisplayDevice>();
        for (uint index = 0; ; index++)
        {
            var device = new DisplayDevice { Size = size };
            if (!EnumDisplayDevices(deviceName, index, ref device, GetDeviceInterfaceName)) return paths;
            if (!string.IsNullOrEmpty(device.DeviceId)) paths.Add(device.DeviceId);
        }
    }

    internal WallpaperImage? GetImage(Snapshot snapshot)
    {
        if (snapshot.Path is not { } path) return null;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            var stamp = (file.LastWriteTimeUtc, file.Length);
            if (string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) && _cachedFile == stamp)
                return _cachedImage;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _cachedPath = path;
            _cachedFile = stamp;
            _cachedImage = null;
            return _cachedImage = Decode(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException or FormatException or COMException)
        {
            return null;
        }
    }

    private static WallpaperImage? Decode(Stream stream)
    {
        var probe = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (probe.Frames.Count == 0) return null;
        var frame = probe.Frames[0];
        int width = frame.PixelWidth;
        int height = frame.PixelHeight;
        if (width <= 0 || height <= 0) return null;

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height && width > DecodeLimit) bitmap.DecodePixelWidth = DecodeLimit;
        if (height > width && height > DecodeLimit) bitmap.DecodePixelHeight = DecodeLimit;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return new WallpaperImage(bitmap, new Size(width, height));
    }

    internal static DrawingImage? Compose(Snapshot snapshot, WallpaperImage? image, Rect viewportScreenPixels)
    {
        if (image is null || viewportScreenPixels.IsEmpty || viewportScreenPixels.Width <= 0 || viewportScreenPixels.Height <= 0)
            return null;
        var localViewport = new Rect(viewportScreenPixels.Size);
        Rect desktop = snapshot.DesktopBounds;
        desktop.Offset(-viewportScreenPixels.X, -viewportScreenPixels.Y);
        Rect monitor = snapshot.MonitorBounds;
        monitor.Offset(-viewportScreenPixels.X, -viewportScreenPixels.Y);
        var drawing = new DrawingGroup();
        using (DrawingContext context = drawing.Open())
        {
            context.DrawRectangle(new SolidColorBrush(snapshot.BackgroundColor), null, localViewport);
            context.PushClip(new RectangleGeometry(localViewport));
            if (snapshot.Position == WallpaperPosition.Tile)
            {
                var tiles = new ImageBrush(image.Source) { Stretch = Stretch.Fill, TileMode = TileMode.Tile,
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(desktop.Location, image.PixelSize) };
                context.DrawRectangle(tiles, null, desktop);
            }
            else
            {
                Rect target = snapshot.Position == WallpaperPosition.Span ? desktop : monitor;
                context.PushClip(new RectangleGeometry(target));
                context.DrawImage(image.Source, GetImageBounds(target, image.PixelSize, snapshot.Position));
                context.Pop();
            }
            context.Pop();
        }
        var result = new DrawingImage(drawing);
        result.Freeze();
        return result;
    }

    private static Rect GetImageBounds(Rect target, Size pixels, WallpaperPosition position)
    {
        if (position == WallpaperPosition.Stretch) return target;
        double horizontal = target.Width / pixels.Width;
        double vertical = target.Height / pixels.Height;
        double scale = position switch
        {
            WallpaperPosition.Center => 1,
            WallpaperPosition.Fit => Math.Min(horizontal, vertical),
            _ => Math.Max(horizontal, vertical)
        };
        double width = pixels.Width * scale, height = pixels.Height * scale;
        return new Rect(target.X + (target.Width - width) / 2, target.Y + (target.Height - height) / 2, width, height);
    }

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        // The unused setters retain their positions in the native interface.
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string? path);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string? monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out NativeRect rect);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(WallpaperPosition position);
        [PreserveSig] int GetPosition(out WallpaperPosition position);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly bool IsValid => Right > Left && Bottom > Top;
        public readonly Rect ToRect() => new Rect(new Point(Left, Top), new Point(Right, Bottom));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceKey;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string name, uint index, ref DisplayDevice device, uint flags);
}
