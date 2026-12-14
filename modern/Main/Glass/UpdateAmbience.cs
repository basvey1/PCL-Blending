// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace PCL;

/// <summary>
/// The idle backdrop of the update page's cards (shared by both shells): faint circuit-board traces reaching in from
/// the card's left and right edges (square bends with 45° chamfers, a via ring at each end), light pulses running
/// along them with short tails (more and faster while <see cref="Energy"/> is up, e.g. while checking), twinkling
/// stars (a few of them four-pointed) and dust drifting slowly up and across. The middle of the card, where the logo
/// and the words sit, is kept clear of traces. Colours come from the theme (<see cref="InkKey"/>,
/// <see cref="AccentKey"/>), so it follows light and dark. Drawn in one pass per frame, only while visible.
/// </summary>
internal sealed class UpdateAmbience : FrameworkElement
{
    private sealed class Star { public Point At; public double Size, Phase, Rate, Peak; public bool Cross; }
    private sealed class Mote { public double X, Y, Size, Speed, Drift, Phase, Peak; }
    private sealed class Pulse { public int Trace; public double Distance, Speed, Wait; }

    internal string InkKey { get; init; } = "GlassPresentationText";
    internal string AccentKey { get; init; } = "GlassPresentationAccent";
    /// <summary>Explicit colours instead of the resource keys (the classic card paints its own palette).</summary>
    internal Func<Color>? Ink { get; init; }
    internal Func<Color>? Accent { get; init; }
    /// <summary>Traces and pulses (the hero card); without them only stars and dust.</summary>
    internal bool Circuits { get; init; } = true;
    /// <summary>How many stars and motes, relative to the hero card.</summary>
    internal double Density { get; init; } = 1;
    /// <summary>Corner radius of the card it lies under; the backdrop clips itself to it.</summary>
    internal double Radius { get; init; } = 20;
    /// <summary>Whether animation is allowed (the shell's motion preference); still frames otherwise.</summary>
    internal Func<bool> AllowsMotion { get; init; } = () => SystemParameters.ClientAreaAnimation;
    /// <summary>0 at rest, 1 while something happens (pulses run more often and faster).</summary>
    internal double Energy { get; set; }

    private readonly Random _random = new(20260);
    private readonly List<Point[]> _traces = new();
    private readonly List<double> _lengths = new();
    private readonly List<Point> _vias = new();
    private Geometry? _traceGeometry;
    private Star[] _stars = Array.Empty<Star>();
    private Mote[] _dust = Array.Empty<Mote>();
    private readonly Pulse[] _pulses = new Pulse[6];
    private Size _built;
    private double _time, _energy;
    private TimeSpan? _lastFrame;
    private bool _hooked;

    internal UpdateAmbience()
    {
        IsHitTestVisible = false;
        for (int index = 0; index < _pulses.Length; index++) _pulses[index] = new Pulse { Trace = -1, Wait = index * .9 };
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => Hook();
        IsVisibleChanged += (_, _) => Hook();
        SizeChanged += (_, args) => Clip = new RectangleGeometry(new Rect(args.NewSize), Radius, Radius);
    }

    private void Hook()
    {
        bool run = IsLoaded && IsVisible && AllowsMotion();
        if (run == _hooked) return;
        _hooked = run;
        _lastFrame = null;
        if (run) CompositionTarget.Rendering += OnFrame; else CompositionTarget.Rendering -= OnFrame;
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs args)
    {
        if (args is not RenderingEventArgs frame || _lastFrame == frame.RenderingTime) return;
        double step = _lastFrame is { } last ? Math.Clamp((frame.RenderingTime - last).TotalSeconds, 0, .05) : 0;
        _lastFrame = frame.RenderingTime;
        if (!AllowsMotion()) { Hook(); return; }
        _time += step;
        _energy += (Energy - _energy) * Math.Min(1, step * 2.5);
        AdvancePulses(step);
        InvalidateVisual();
    }

    // ---- Layout (rebuilt when the card's size changes) ----

    private void Build(Size size)
    {
        _built = size;
        _traces.Clear(); _lengths.Clear(); _vias.Clear();
        // The same layout for the same size, independent of earlier frames.
        var random = new Random(20260 + (int)size.Width * 7 + (int)size.Height);
        if (Circuits)
        {
            double band = Math.Min(size.Width * .27, 230);
            for (int side = 0; side < 2; side++)
            for (int index = 0; index < 7; index++)
            {
                Point[] trace = Trace(random, size, side == 0, band, index);
                if (trace.Length < 2) continue;
                _traces.Add(trace);
                double length = 0;
                for (int point = 1; point < trace.Length; point++) length += (trace[point] - trace[point - 1]).Length;
                _lengths.Add(length);
                _vias.Add(trace[^1]);
                // Some traces run as a pair, like a bus.
                if (random.NextDouble() < .35)
                {
                    double offset = 6 * (random.NextDouble() < .5 ? 1 : -1);
                    var twin = Array.ConvertAll(trace, p => new Point(p.X, p.Y + offset));
                    twin[^1] = new Point(twin[^1].X - (side == 0 ? 10 : -10), twin[^1].Y);
                    _traces.Add(twin);
                    double twinLength = 0;
                    for (int point = 1; point < twin.Length; point++) twinLength += (twin[point] - twin[point - 1]).Length;
                    _lengths.Add(twinLength);
                    _vias.Add(twin[^1]);
                }
            }
            var geometry = new StreamGeometry();
            using (StreamGeometryContext context = geometry.Open())
                foreach (Point[] trace in _traces)
                {
                    context.BeginFigure(trace[0], false, false);
                    for (int point = 1; point < trace.Length; point++) context.LineTo(trace[point], true, true);
                }
            geometry.Freeze();
            _traceGeometry = geometry;
        }
        int stars = (int)(26 * Density), motes = (int)(18 * Density);
        _stars = new Star[stars];
        for (int index = 0; index < stars; index++)
            _stars[index] = new Star {
                At = new Point(random.NextDouble() * size.Width, random.NextDouble() * size.Height),
                Size = .7 + 1.3 * Math.Pow(random.NextDouble(), 2), Phase = random.NextDouble() * Math.PI * 2,
                Rate = .6 + 1.6 * random.NextDouble(), Peak = .25 + .45 * random.NextDouble(), Cross = random.NextDouble() < .16 };
        _dust = new Mote[motes];
        for (int index = 0; index < motes; index++)
            _dust[index] = new Mote {
                X = random.NextDouble(), Y = random.NextDouble(), Size = .8 + 1.8 * random.NextDouble(),
                Speed = 5 + 11 * random.NextDouble(), Drift = (random.NextDouble() - .3) * 9,
                Phase = random.NextDouble() * Math.PI * 2, Peak = .1 + .22 * random.NextDouble() };
        foreach (Pulse pulse in _pulses) pulse.Trace = -1;
    }

    // A trace from the card's left or right edge (or its top or bottom edge within the side band) inwards: straight
    // runs on a 6 px grid joined by short 45° chamfers, ending inside the band.
    private static Point[] Trace(Random random, Size size, bool left, double band, int index)
    {
        static double Snap(double value) => Math.Round(value / 6) * 6;
        double inward = left ? 1 : -1;
        double edgeX = left ? -2 : size.Width + 2;
        double limit = left ? band : size.Width - band;
        var points = new List<Point>();
        bool fromSide = index % 3 != 2;
        Point at;
        if (fromSide)
        {
            at = new Point(edgeX, Snap(size.Height * (.08 + .84 * random.NextDouble())));
            points.Add(at);
            at = new Point(Snap(at.X + inward * (24 + 60 * random.NextDouble())), at.Y);
        }
        else
        {
            bool top = random.NextDouble() < .5;
            double x = Snap(left ? band * (.15 + .7 * random.NextDouble()) : size.Width - band * (.15 + .7 * random.NextDouble()));
            at = new Point(x, top ? -2 : size.Height + 2);
            points.Add(at);
            at = new Point(x, Snap(top ? 18 + 50 * random.NextDouble() : size.Height - 18 - 50 * random.NextDouble()));
        }
        points.Add(at);
        int turns = 1 + random.Next(3);
        for (int turn = 0; turn < turns; turn++)
        {
            double chamfer = 12 + 12 * random.NextDouble(), vertical = random.NextDouble() < .5 ? -1 : 1;
            if (at.Y + vertical * chamfer < 10 || at.Y + vertical * chamfer > size.Height - 10) vertical = -vertical;
            at = new Point(at.X + inward * chamfer, at.Y + vertical * chamfer);
            points.Add(at);
            double run = 18 + 54 * random.NextDouble();
            double next = at.X + inward * run;
            if (left ? next > limit : next < limit) { points.Add(new Point(limit, at.Y)); break; }
            at = new Point(Snap(next), at.Y);
            points.Add(at);
        }
        return points.ToArray();
    }

    // ---- Pulses ----

    private void AdvancePulses(double step)
    {
        if (_traces.Count == 0) return;
        int active = 3 + (int)Math.Round(3 * _energy);
        for (int index = 0; index < _pulses.Length; index++)
        {
            Pulse pulse = _pulses[index];
            if (pulse.Trace < 0)
            {
                if (index >= active) continue;
                pulse.Wait -= step * (1 + 2 * _energy);
                if (pulse.Wait > 0) continue;
                pulse.Trace = _random.Next(_traces.Count);
                pulse.Distance = 0;
                pulse.Speed = 70 + 90 * _random.NextDouble();
                continue;
            }
            pulse.Distance += step * pulse.Speed * (1 + 1.6 * _energy);
            if (pulse.Distance > _lengths[pulse.Trace] + 30)
            {
                pulse.Trace = -1;
                pulse.Wait = .4 + 2.2 * _random.NextDouble();
            }
        }
    }

    private static Point Along(Point[] trace, double distance)
    {
        for (int point = 1; point < trace.Length; point++)
        {
            Vector segment = trace[point] - trace[point - 1];
            double length = segment.Length;
            if (distance <= length) return trace[point - 1] + segment * (distance / Math.Max(length, .001));
            distance -= length;
        }
        return trace[^1];
    }

    // ---- Drawing ----

    private Color Resolve(string key, Color fallback) => TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;
    private static Color Alpha(Color color, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B);
    private static SolidColorBrush Brush(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    protected override void OnRender(DrawingContext context)
    {
        Size size = RenderSize;
        if (size.Width < 40 || size.Height < 40) return;
        if (size != _built) Build(size);
        Color ink = Ink?.Invoke() ?? Resolve(InkKey, Colors.White), accent = Accent?.Invoke() ?? Resolve(AccentKey, Color.FromRgb(91, 141, 239));
        double t = _time;

        // Traces and their vias.
        if (_traceGeometry is not null)
        {
            var trace = new Pen(Brush(Alpha(ink, .085)), 1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            trace.Freeze();
            context.DrawGeometry(null, trace, _traceGeometry);
            var via = new Pen(Brush(Alpha(ink, .16)), 1.2);
            via.Freeze();
            foreach (Point point in _vias) context.DrawEllipse(null, via, point, 2.6, 2.6);
        }

        // Pulses: a bright head with a soft glow and a fading tail; a flash on the via when one arrives.
        for (int index = 0; index < _pulses.Length; index++)
        {
            Pulse pulse = _pulses[index];
            if (pulse.Trace < 0 || pulse.Trace >= _traces.Count) continue;
            Point[] path = _traces[pulse.Trace];
            double length = _lengths[pulse.Trace];
            double head = Math.Min(pulse.Distance, length);
            double fade = Math.Clamp((length + 30 - pulse.Distance) / 30, 0, 1) * Math.Clamp(pulse.Distance / 20, 0, 1);
            for (int tail = 7; tail >= 0; tail--)
            {
                double back = head - tail * 4.5;
                if (back < 0) continue;
                double strength = (1 - tail / 8d) * fade;
                context.DrawEllipse(Brush(Alpha(accent, .55 * strength)), null, Along(path, back), 1.6 * (1 - tail / 12d), 1.6 * (1 - tail / 12d));
            }
            Point at = Along(path, head);
            context.DrawEllipse(Brush(Alpha(accent, .16 * fade)), null, at, 7, 7);
            context.DrawEllipse(Brush(Alpha(accent, .95 * fade)), null, at, 2.1, 2.1);
            if (pulse.Distance > length)
            {
                double flash = 1 - (pulse.Distance - length) / 30;
                context.DrawEllipse(Brush(Alpha(accent, .3 * flash)), null, path[^1], 4 + 6 * (1 - flash), 4 + 6 * (1 - flash));
            }
        }

        // Stars twinkle in place; a few are four-pointed.
        foreach (Star star in _stars)
        {
            double glow = star.Peak * (.3 + .7 * (.5 + .5 * Math.Sin(star.Phase + t * star.Rate)));
            if (star.Cross)
            {
                double arm = 3.5 + 2.5 * star.Size * glow / star.Peak;
                var pen = new Pen(Brush(Alpha(ink, glow * .9)), .9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                context.DrawLine(pen, new Point(star.At.X - arm, star.At.Y), new Point(star.At.X + arm, star.At.Y));
                context.DrawLine(pen, new Point(star.At.X, star.At.Y - arm), new Point(star.At.X, star.At.Y + arm));
                context.DrawEllipse(Brush(Alpha(ink, glow * .35)), null, star.At, 2.4, 2.4);
            }
            else context.DrawEllipse(Brush(Alpha(ink, glow)), null, star.At, star.Size * .6, star.Size * .6);
        }

        // Dust drifts up and across, wrapping round the card, fading in and out on its way.
        foreach (Mote mote in _dust)
        {
            double y = ((mote.Y * size.Height - t * mote.Speed) % size.Height + size.Height) % size.Height;
            double x = ((mote.X * size.Width + t * mote.Drift + 8 * Math.Sin(mote.Phase + t * .7)) % size.Width + size.Width) % size.Width;
            double edge = Math.Clamp(Math.Min(y, size.Height - y) / 40, 0, 1);
            context.DrawEllipse(Brush(Alpha(ink, mote.Peak * edge * (.6 + .4 * Math.Sin(mote.Phase + t)))), null, new Point(x, y), mote.Size * .5, mote.Size * .5);
        }
    }
}
