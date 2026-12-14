// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Details of the startup splash and the closing animation.
/// Splash: a soft halo breathing behind the logo, a thin ring around it whose arc sweeps with the loading progress,
/// a few motes of light drifting up the glass; leaving, the ring spreads out as a shock wave and the workspace settles
/// from slightly enlarged to its place. Closing: the body's content slides under the rail as the body folds, with a
/// seam of light on the folding edge, and the rail rolls up into its header tile, which breathes out last — the
/// splash's opening played backwards.
/// </summary>
public partial class GlassLauncherView
{
    private const double RingRadius = 66;
    private Canvas? _splashDecor;
    private Ellipse? _splashHalo, _splashTrack;
    private Path? _splashArc;
    private readonly (Ellipse Dot, double X, double Speed, double Sway, double Phase, double Peak)[] _motes = new (Ellipse, double, double, double, double, double)[16];
    private readonly ScaleTransform _haloScale = new(1, 1);
    private readonly ScaleTransform _workspaceZoom = new(1, 1);

    private Color DecorColor => TryFindResource("GlassTextBrush") is SolidColorBrush brush ? brush.Color : Colors.White;

    // Built when the splash starts, behind its logo and words.
    private void BeginSplashDecor()
    {
        try
        {
            EndSplashDecor();
            Color ink = DecorColor;
            _splashDecor = new Canvas { IsHitTestVisible = false };
            _splashHalo = new Ellipse {
                Width = 300, Height = 300, RenderTransformOrigin = new Point(.5, .5), RenderTransform = _haloScale,
                Fill = new RadialGradientBrush(new GradientStopCollection {
                    new(Color.FromArgb(46, ink.R, ink.G, ink.B), 0), new(Color.FromArgb(16, ink.R, ink.G, ink.B), .45), new(Color.FromArgb(0, ink.R, ink.G, ink.B), 1) }) };
            _splashTrack = new Ellipse { StrokeThickness = 1, Opacity = 0 };
            _splashTrack.SetResourceReference(Shape.StrokeProperty, "GlassTextBrush");
            _splashArc = new Path { StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0 };
            _splashArc.SetResourceReference(Shape.StrokeProperty, "GlassTextBrush");
            _splashDecor.Children.Add(_splashHalo);
            var random = new Random();
            for (int index = 0; index < _motes.Length; index++)
            {
                var dot = new Ellipse { Width = 1.6 + 2.4 * random.NextDouble(), Height = 0, Opacity = 0 };
                dot.Height = dot.Width;
                dot.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
                _splashDecor.Children.Add(dot);
                _motes[index] = (dot, random.NextDouble(), 7 + 16 * random.NextDouble(), 6 + 14 * random.NextDouble(), random.NextDouble() * Math.PI * 2, .18 + .32 * random.NextDouble());
            }
            _splashDecor.Children.Add(_splashTrack);
            _splashDecor.Children.Add(_splashArc);
            SplashLayer.Children.Insert(1, _splashDecor); // above the glass, under the logo and words
            WorkspaceContentLayer.RenderTransformOrigin = new Point(.5, .5);
            WorkspaceContentLayer.RenderTransform = _workspaceZoom;
        }
        catch (Exception) { EndSplashDecor(); }
    }

    // Every splash frame, after ApplySplash.
    private void ApplySplashDecor()
    {
        if (_splashDecor is null || _splashHalo is null || _splashTrack is null || _splashArc is null || _splashLogo is null || _splashLoader is null || _splashExit is null) return;
        double width = SplashLayer.ActualWidth, height = SplashLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;
        double t = _splashTime;
        double logo = Math.Clamp(_splashLogo.Value, 0, 1), loader = Math.Clamp(_splashLoader.Value, 0, 1);
        double exit = Math.Clamp(_splashExit.Value, 0, 1);
        double wave = SplashSegment(exit, 0, .62);
        Point centre;
        try { centre = SplashLogo.TranslatePoint(new Point(SplashLogo.ActualWidth / 2, SplashLogo.ActualHeight / 2), SplashLayer); }
        catch (InvalidOperationException) { return; }

        // The halo breathes behind the logo and swells away with it.
        _haloScale.ScaleX = _haloScale.ScaleY = (.85 + .15 * logo) * (1 + .05 * Math.Sin(t * 1.7)) * (1 + .9 * wave);
        double guide = IsSplashHeld ? 0 : 1; // the guide's pages replace the logo, and the halo and ring with it
        _splashHalo.Opacity = logo * (1 - wave) * guide;
        Canvas.SetLeft(_splashHalo, centre.X - _splashHalo.Width / 2);
        Canvas.SetTop(_splashHalo, centre.Y - _splashHalo.Height / 2);

        // The ring: its arc sweeps with the loading progress; leaving, it spreads out as a shock wave and fades.
        double radius = RingRadius * (1 + 2.6 * EaseOutCubic(wave));
        _splashTrack.Width = _splashTrack.Height = radius * 2;
        Canvas.SetLeft(_splashTrack, centre.X - radius);
        Canvas.SetTop(_splashTrack, centre.Y - radius);
        _splashTrack.Opacity = .14 * loader * (1 - wave) * guide;
        _splashArc.Opacity = .7 * loader * (1 - wave) * guide;
        _splashArc.StrokeThickness = 2.2 * (1 - .6 * wave);
        double progress = _splashExiting ? 1 : Math.Clamp(_splashTideShown, 0, 1);
        _splashArc.Data = Arc(centre, radius, Math.Max(.004, progress));

        // Motes of light drift up the glass, swaying; they scatter when the splash leaves.
        for (int index = 0; index < _motes.Length; index++)
        {
            var (dot, x, speed, sway, phase, peak) = _motes[index];
            double travel = height + 40;
            double rise = (t * speed * (1 + 3 * wave) + phase / (Math.PI * 2) * travel) % travel;
            double y = height + 20 - rise;
            double fade = Math.Clamp(rise / 60, 0, 1) * Math.Clamp((travel - rise) / 80, 0, 1);
            Canvas.SetLeft(dot, x * width + sway * Math.Sin(phase + t * .9));
            Canvas.SetTop(dot, y);
            dot.Opacity = peak * fade * SplashSegment(t, .3, 1.4) * (1 - wave);
        }

        // The workspace comes in from slightly enlarged, settling as it appears.
        double workspace = SplashSegment(exit, .50, 1);
        _workspaceZoom.ScaleX = _workspaceZoom.ScaleY = 1 + .035 * (1 - EaseOutCubic(workspace));
    }

    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    // A clockwise arc from the top of the ring over the given fraction of the circle.
    private static Geometry Arc(Point centre, double radius, double fraction)
    {
        fraction = Math.Min(fraction, .9995);
        double angle = -Math.PI / 2 + fraction * Math.PI * 2;
        var start = new Point(centre.X, centre.Y - radius);
        var end = new Point(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, fraction > .5, SweepDirection.Clockwise, true, true);
        }
        geometry.Freeze();
        return geometry;
    }

    private void EndSplashDecor()
    {
        if (_splashDecor is not null) SplashLayer.Children.Remove(_splashDecor);
        _splashDecor = null;
        _splashHalo = _splashTrack = null;
        _splashArc = null;
        WorkspaceContentLayer.RenderTransform = Transform.Identity;
    }

    // ---- Closing ----

    private Canvas? _farewellDecor;
    private Rectangle? _farewellSeam;
    private readonly TranslateTransform _farewellSlide = new();
    private readonly RectangleGeometry _farewellBodyClip = new(), _farewellRailClip = new();
    private ScaleTransform? _railBreath;

    // As the body folds towards the rail, its content slides along under it and a seam of light runs on the edge.
    private void ApplyBodyFarewell(double body, Rect visible)
    {
        if (!ReferenceEquals(BodyContentRoot.RenderTransform, _farewellSlide)) BodyContentRoot.RenderTransform = _farewellSlide;
        _farewellSlide.X = -BodyFrame.ActualWidth * .3 * EaseOutCubic(body);
        if (_farewellDecor is null)
        {
            Color ink = DecorColor;
            _farewellSeam = new Rectangle { Width = 26, IsHitTestVisible = false,
                Fill = new LinearGradientBrush(new GradientStopCollection {
                    new(Color.FromArgb(0, ink.R, ink.G, ink.B), 0), new(Color.FromArgb(22, ink.R, ink.G, ink.B), .35),
                    new(Color.FromArgb(120, ink.R, ink.G, ink.B), .5), new(Color.FromArgb(22, ink.R, ink.G, ink.B), .65), new(Color.FromArgb(0, ink.R, ink.G, ink.B), 1) },
                    new Point(0, .5), new Point(1, .5)) };
            _farewellDecor = new Canvas { IsHitTestVisible = false };
            Grid.SetColumnSpan(_farewellDecor, 99);
            Grid.SetRowSpan(_farewellDecor, 99);
            Panel.SetZIndex(_farewellDecor, int.MaxValue - 1);
            _farewellDecor.Children.Add(_farewellSeam);
            ShellRoot.Children.Add(_farewellDecor);
        }
        if (_farewellSeam is null) return;
        if (visible.IsEmpty || visible.Width <= 1) { _farewellSeam.Opacity = 0; return; }
        try
        {
            Rect edge = BodyFrame.TransformToVisual(_farewellDecor).TransformBounds(new Rect(visible.Right, 0, 0, visible.Height));
            double inset = BodyFrame.CornerRadius.TopLeft;
            _farewellSeam.Height = Math.Max(0, edge.Height - inset * 2);
            Canvas.SetLeft(_farewellSeam, edge.X - _farewellSeam.Width / 2);
            Canvas.SetTop(_farewellSeam, edge.Y + inset);
            _farewellSeam.Opacity = Math.Sin(Math.PI * Math.Clamp(body, 0, 1));
        }
        catch (InvalidOperationException) { _farewellSeam.Opacity = 0; }
    }

    // The rail rolls up into its header tile (its icons fading as they are covered), then the tile breathes out.
    private void ApplyRailFarewell(double rail)
    {
        double height = NavigationSurface.ActualHeight, width = NavigationSurface.ActualWidth;
        if (height <= 0 || width <= 0) { NavigationSurface.Opacity = 1 - rail; return; }
        double roll = EaseOutCubic(SplashSegment(rail, 0, .58));
        double breath = SplashSegment(rail, .42, 1);
        double visible = height - (height - SplashTile) * roll;
        double corner = NavigationSurface.CornerRadius.TopLeft;
        _farewellRailClip.Rect = new Rect(0, 0, width, Math.Max(SplashTile, visible));
        _farewellRailClip.RadiusX = _farewellRailClip.RadiusY = corner;
        NavigationSurface.Clip = _farewellRailClip;
        foreach (UIElement item in RailItems) item.Opacity = 1 - Math.Clamp(roll * 1.4, 0, 1);
        AccountCardSurface.Opacity = 1 - Math.Clamp(roll * 1.4, 0, 1);
        if (_railBreath is null)
        {
            _railBreath = new ScaleTransform(1, 1);
            NavigationSurface.RenderTransform = _railBreath;
        }
        NavigationSurface.RenderTransformOrigin = new Point(.5, SplashTile / 2 / height);
        // A little swell, then gone: like a bubble letting go.
        _railBreath.ScaleX = _railBreath.ScaleY = 1 + .08 * Math.Sin(Math.PI * breath) - .3 * breath * breath;
        NavigationSurface.Opacity = 1 - breath * breath;
    }

    private void ResetFarewellDecor()
    {
        BodyContentRoot.RenderTransform = Transform.Identity;
        _farewellSlide.X = 0;
        if (_farewellDecor is not null) ShellRoot.Children.Remove(_farewellDecor);
        _farewellDecor = null;
        _farewellSeam = null;
        NavigationSurface.ClearValue(UIElement.ClipProperty);
        NavigationSurface.RenderTransform = Transform.Identity;
        _railBreath = null;
        foreach (UIElement item in RailItems) item.Opacity = 1;
        AccountCardSurface.Opacity = 1;
    }
}
