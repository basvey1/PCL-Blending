// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Surfaces scale and fade in stacking order. The native blur tracks the same bounds and opacity.
/// The incoming window overlaps the outgoing one, keeping the selected theme visible throughout.
/// </summary>
public partial class GlassLauncherView
{
    private const double DepthScale = .9, InnerDepthScale = .94, DepthEnterSeconds = .46, DepthExitSeconds = .3,
        DepthStagger = .09, DepthExitStagger = .06;
    private bool _depthActive;
    internal bool IsSwitchingShell => _depthActive;
    private readonly double[] _depth = { 1, 1, 1, 1 }; // body, rail, window buttons, account card: the stacking order
    private readonly double[] _innerDepth = { 1, 1 }; // the sidebar card's content, the page content (inside the body)
    private Transform?[]? _depthSavedTransforms;
    private ScaleTransform[]? _depthScales;
    private FrameworkElement[]? _depthLayers, _innerDepthLayers;
    private (Transform Transform, double Opacity)[]? _innerSaved;
    private ScaleTransform[]? _innerScales;
    // Stack position of each layer (bottom first) — the entering order; leaving runs it backwards.
    private static readonly int[] DepthStack = { 0, 1, 4, 1 }, InnerStack = { 2, 3 };
    private const int StackHeight = 5;
    private EventHandler? _depthFrame;
    private IReadOnlyList<GlassWindowRegion> _lastDepthBackdrop = Array.Empty<GlassWindowRegion>();

    private FrameworkElement[] DepthLayers => _depthLayers ??= [BodyFrame, NavigationSurface, WindowControlsSurface, AccountCardSurface];
    private FrameworkElement[] InnerDepthLayers => _innerDepthLayers ??= [SecondaryContent, PageScene];
    private static double InnerOpacity(double p) => Math.Clamp((p - .08) / .55, 0, 1);

    private static double LayerOpacity(double p) => Math.Clamp(p / .85, 0, 1);

    /// <summary>Hides the surfaces in depth before the window is shown, so it can rise into view.</summary>
    public void PrepareShellSwitchEnter()
    {
        BeginDepth();
        for (int index = 0; index < _depth.Length; index++) _depth[index] = 0;
        Array.Fill(_innerDepth, 0d);
        ApplyDepth();
    }

    /// <summary>
    /// Plays the switch: <paramref name="entering"/> rises from depth in stacking order, otherwise the surfaces sink
    /// from the top down. <paramref name="done"/> runs when the last surface has settled (at once without motion).
    /// </summary>
    public void PlayShellSwitch(bool entering, Action done)
    {
        BeginDepth();
        StopDepthFrames();
        if (!MotionPreferences.AllowsAnimation || _state.ReduceMotion || !IsLoaded || !IsVisible)
        {
            for (int index = 0; index < _depth.Length; index++) _depth[index] = entering ? 1 : 0;
            Array.Fill(_innerDepth, entering ? 1d : 0d);
            FinishDepth(entering);
            done();
            return;
        }
        double[] from = (double[])_depth.Clone(), innerFrom = (double[])_innerDepth.Clone();
        double duration = entering ? DepthEnterSeconds : DepthExitSeconds, stagger = entering ? DepthStagger : DepthExitStagger;
        var clock = Stopwatch.StartNew();
        _depthFrame = (_, _) =>
        {
            double time = clock.Elapsed.TotalSeconds;
            bool settled = true;
            // Entering starts at the bottom of the stack; leaving starts at the top.
            double Step(int stack, double start)
            {
                int order = entering ? stack : StackHeight - 1 - stack;
                double t = Math.Clamp((time - order * stagger) / duration, 0, 1);
                if (t < 1) settled = false;
                double eased = entering ? EaseOutBack(t) : t * t * (3 - 2 * t);
                return start + ((entering ? 1 : 0) - start) * eased;
            }
            for (int layer = 0; layer < _depth.Length; layer++) _depth[layer] = Step(DepthStack[layer], from[layer]);
            for (int layer = 0; layer < _innerDepth.Length; layer++) _innerDepth[layer] = Step(InnerStack[layer], innerFrom[layer]);
            ApplyDepth();
            if (!settled) return;
            StopDepthFrames();
            FinishDepth(entering);
            done();
        };
        CompositionTarget.Rendering += _depthFrame;
    }

    /// <summary>Shows the surfaces again at once (a cancelled switch).</summary>
    public void ResetShellSwitch()
    {
        StopDepthFrames();
        if (!_depthActive) return;
        for (int index = 0; index < _depth.Length; index++) _depth[index] = 1;
        Array.Fill(_innerDepth, 1d);
        FinishDepth(entering: true);
    }

    private static double EaseOutBack(double t)
    {
        const double overshoot = 1.1;
        double p = t - 1;
        return 1 + (overshoot + 1) * p * p * p + overshoot * p * p;
    }

    private void BeginDepth()
    {
        if (_depthActive) return;
        SettleRailForWindowMotion();
        CancelAccountCardShuffle();
        _depthActive = true;
        FrameworkElement[] layers = DepthLayers;
        _depthSavedTransforms = layers.Select(layer => layer.RenderTransform).ToArray();
        _depthScales = layers.Select(_ => new ScaleTransform(1, 1)).ToArray();
        for (int index = 0; index < layers.Length; index++) {
            layers[index].RenderTransformOrigin = new Point(.5, .5);
            layers[index].RenderTransform = _depthScales[index];
        }
        // The inner layers keep their own (live) transforms: the depth scale is added after them and removed again.
        FrameworkElement[] inner = InnerDepthLayers;
        _innerSaved = inner.Select(layer => (layer.RenderTransform ?? Transform.Identity, layer.Opacity)).ToArray();
        _innerScales = inner.Select(_ => new ScaleTransform(1, 1)).ToArray();
        for (int index = 0; index < inner.Length; index++)
        {
            if (inner[index].RenderTransformOrigin == default) inner[index].RenderTransformOrigin = new Point(.5, .5);
            inner[index].RenderTransform = new TransformGroup { Children = { _innerSaved[index].Transform, _innerScales[index] } };
        }
        IsHitTestVisible = false;
    }

    private void ApplyDepth()
    {
        FrameworkElement[] layers = DepthLayers;
        for (int index = 0; index < layers.Length; index++)
        {
            double p = _depth[index];
            double scale = DepthScale + (1 - DepthScale) * p;
            ScaleTransform transform = _depthScales![index];
            transform.ScaleX = transform.ScaleY = scale;
            layers[index].Opacity = LayerOpacity(p);
        }
        FrameworkElement[] inner = InnerDepthLayers;
        for (int index = 0; index < inner.Length && _innerScales is not null && _innerSaved is not null; index++)
        {
            double p = _innerDepth[index], scale = InnerDepthScale + (1 - InnerDepthScale) * p;
            _innerScales[index].ScaleX = _innerScales[index].ScaleY = scale;
            inner[index].Opacity = _innerSaved[index].Opacity * InnerOpacity(p);
        }
        // Fade the root fill and any floating overlays as well as the individual panels.
        _surfaceMaskHost.Opacity = Math.Clamp(_depth[0] / .3, 0, 1);
        SyncDepthShapes();
    }

    // Arrange the transforms once before measuring the mask and native blur.
    private void SyncDepthShapes()
    {
        if (IsLoaded) UpdateLayout();
        var surfaces = GetSurfaceRegions();
        UpdateWallpaperClip(surfaces);
        IReadOnlyList<GlassWindowRegion> blur = DepthBackdropRegions(surfaces);
        if (!blur.SequenceEqual(_lastDepthBackdrop)) { _lastDepthBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
    }

    // The depth progress of each surface in GetSurfaceRegions order (rail, body, window buttons, music dock...).
    private double SurfaceDepth(int surface) => surface switch { 0 => _depth[1], 1 => _depth[0], AccountRegionIndex => _depth[3], _ => _depth[2] };
    // The native blur under each surface: the surface's scaled bounds, faded with it.
    private IReadOnlyList<GlassWindowRegion> DepthBackdropRegions(IReadOnlyList<GlassWindowRegion> surfaces)
    {
        if (surfaces.Count < 3) return surfaces;
        var regions = new List<GlassWindowRegion>(surfaces.Count);
        for (int index = 0; index < surfaces.Count; index++)
        {
            double p = Math.Clamp(SurfaceDepth(index), 0, 1), visible = LayerOpacity(p) * _surfaceMaskHost.Opacity;
            if (visible <= .001 || index == 1 && WallpaperImage.Source is not null) continue;
            double radius = index <= AccountRegionIndex ? surfaces[index].CornerRadius * (DepthScale + (1 - DepthScale) * p) : surfaces[index].CornerRadius;
            regions.Add(surfaces[index] with { CornerRadius = radius, Opacity = surfaces[index].Opacity * visible });
        }
        return regions;
    }

    private void FinishDepth(bool entering)
    {
        if (!entering) { ApplyDepth(); return; } // the leaving window stays hidden until it closes
        FrameworkElement[] layers = DepthLayers;
        for (int index = 0; index < layers.Length; index++)
        {
            layers[index].RenderTransform = _depthSavedTransforms?[index] ?? Transform.Identity;
            layers[index].Opacity = 1;
        }
        FrameworkElement[] inner = InnerDepthLayers;
        for (int index = 0; index < inner.Length && _innerSaved is not null; index++)
        {
            inner[index].RenderTransform = _innerSaved[index].Transform;
            inner[index].Opacity = _innerSaved[index].Opacity;
        }
        _innerSaved = null;
        _innerScales = null;
        _depthActive = false;
        _depthScales = null;
        _depthSavedTransforms = null;
        _lastDepthBackdrop = Array.Empty<GlassWindowRegion>();
        _surfaceMaskHost.Opacity = 1;
        IsHitTestVisible = true;
        RefreshShapesAfterDepth();
        // Once more after the window has settled (its size and the rail space can still change right after a switch).
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!_depthActive) RefreshShapesAfterDepth(); }));
    }

    private void RefreshShapesAfterDepth()
    {
        if (IsLoaded) UpdateLayout(); // the restored transforms must be arranged before the shapes are measured
        SyncSurfaceRegions();
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopDepthFrames()
    {
        if (_depthFrame is null) return;
        CompositionTarget.Rendering -= _depthFrame;
        _depthFrame = null;
    }
}
