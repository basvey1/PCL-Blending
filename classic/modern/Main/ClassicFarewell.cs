// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// The classic window's closing motion, the startup reveal played backwards: bubbles swell from the window's edges
/// first, ring after ring towards the centre, where they close last, and the window dissolves into them (holes in
/// its opacity mask), each bubble edged with a thin line of foam. Then the launcher exits.
/// </summary>
internal sealed class ClassicFarewell
{
    private const double Spread = .46, Grow = .38, FrameCap = 1 / 40d;
    private readonly FormMain _window;
    private readonly Grid _host;
    private readonly Path _foam = new() { IsHitTestVisible = false, StrokeThickness = 1.4 };
    private readonly Action _done;
    private readonly Random _random = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private List<(double X, double Y, double Start, double Radius)>? _cells;
    private double _time, _lastFrame = double.NaN;
    private bool _finished;

    /// <summary>Starts the closing motion if the classic window can animate.</summary>
    internal static ClassicFarewell? TryPlay(FormMain window, Action done)
    {
        if (!SystemParameters.ClientAreaAnimation || !window.IsLoaded || !window.IsVisible || window.WindowState == WindowState.Minimized) return null;
        try { return new ClassicFarewell(window, done); }
        catch (Exception error) { Logger.Warn(error, "无法播放经典界面关闭动画"); return null; }
    }

    private ClassicFarewell(FormMain window, Action done)
    {
        _window = window;
        _done = done;
        _host = window.PanBack; // the frame with its shadow
        bool dark = Settings.Get<int>("UiLauncherColorMode") == 1;
        _foam.Stroke = new SolidColorBrush(dark ? Color.FromRgb(246, 246, 248) : Color.FromRgb(20, 20, 24));
        _foam.Opacity = .3;
        Grid.SetRowSpan(_foam, 99);
        Grid.SetColumnSpan(_foam, 99);
        Panel.SetZIndex(_foam, int.MaxValue);
        _host.Children.Add(_foam);
        CompositionTarget.Rendering += OnFrame;
        _window.Closed += OnWindowClosed;
    }

    private static double Segment(double value, double start, double end) => Math.Clamp((value - start) / (end - start), 0, 1);
    // Swelling bubbles start slowly and burst open.
    private static double EaseInOut(double t) { t = Math.Clamp(t, 0, 1); return t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; }

    private void OnFrame(object? sender, EventArgs args)
    {
        if (_finished) return;
        double now = _clock.Elapsed.TotalSeconds;
        _time += double.IsNaN(_lastFrame) ? 0 : Math.Min(now - _lastFrame, FrameCap);
        _lastFrame = now;
        double width = _host.ActualWidth, height = _host.ActualHeight;
        if (width <= 0 || height <= 0 || now > 3) { Finish(); return; }
        _cells ??= Cells(width, height);

        var holes = new GeometryGroup { FillRule = FillRule.Nonzero };
        var foam = new GeometryGroup { FillRule = FillRule.Nonzero };
        bool closed = true;
        foreach (var (x, y, start, radius) in _cells)
        {
            double grow = Segment(_time, start, start + Grow);
            if (grow < 1) closed = false;
            if (grow <= 0) continue;
            double size = radius * EaseInOut(grow);
            holes.Children.Add(new EllipseGeometry(new Point(x, y), size, size));
            if (grow < 1) foam.Children.Add(new EllipseGeometry(new Point(x, y), size + 5, size + 5));
        }
        if (closed) { Finish(); return; }
        var mask = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), holes);
        _host.OpacityMask = new DrawingBrush(new GeometryDrawing(Brushes.Black, null, mask)) {
            Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height),
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, height) };
        _foam.Data = foam;
    }

    // Bubble centres on a jittered grid; each starts by how close it is to the edge (the edges first, the centre
    // last), large enough that, grown, they cover everything. The last, largest one closes the centre.
    private List<(double, double, double, double)> Cells(double width, double height)
    {
        double spacing = Math.Max(width, height) / 6.5;
        double reach = Math.Sqrt(width * width + height * height) / 2;
        var cells = new List<(double, double, double, double)>();
        for (double y = -spacing * .3; y < height + spacing * .5; y += spacing * .86)
        for (double x = -spacing * .3; x < width + spacing * .5; x += spacing)
        {
            double cx = x + (_random.NextDouble() - .5) * spacing * .45;
            double cy = y + (_random.NextDouble() - .5) * spacing * .45;
            double fromCentre = Math.Clamp(Math.Sqrt((cx - width / 2) * (cx - width / 2) + (cy - height / 2) * (cy - height / 2)) / reach, 0, 1);
            cells.Add((cx, cy, Spread * (1 - fromCentre) + .04 * _random.NextDouble(), spacing * (.86 + .3 * _random.NextDouble())));
        }
        cells.Add((width / 2, height / 2, Spread + .06, spacing * 1.6));
        return cells;
    }

    private void Finish()
    {
        // Hide the same visual tree that the closing mask animated, including its sampled wallpaper.
        _host.Opacity = 0;
        Stop();
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, _done);
    }

    private void OnWindowClosed(object? sender, EventArgs args) => Stop();

    private void Stop()
    {
        _finished = true;
        CompositionTarget.Rendering -= OnFrame;
        _window.Closed -= OnWindowClosed;
        _host.Children.Remove(_foam);
    }
}
