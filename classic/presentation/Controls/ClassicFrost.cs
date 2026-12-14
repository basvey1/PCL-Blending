// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PCLLF.Presentation.Controls;

/// <summary>
/// Frosted glass under a classic surface (a card, the sidebar): the window's background — whatever the background
/// canvas shows, tiled, aligned, blurred or playing a video — blurred again and clipped to the surface's rounded shape.
/// The surface's own colour is drawn over it. The window supplies its background canvas as an inherited property,
/// and each surface samples the portion behind it as the layout moves.
/// </summary>
public sealed class ClassicFrost : Canvas
{
    private const double CardBlurRadius = 24, SidebarBlurRadius = 36;
    private const double CardTintOpacity = .80, SidebarTintOpacity = .72;
    private static readonly DependencyPropertyDescriptor BackgroundDescriptor =
        DependencyPropertyDescriptor.FromProperty(Panel.BackgroundProperty, typeof(Panel));
    private static readonly ConditionalWeakTable<Panel, HashSet<ClassicFrost>> Samples = new();

    public static readonly DependencyProperty BackdropProperty = DependencyProperty.RegisterAttached("Backdrop",
        typeof(Panel), typeof(ClassicFrost), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits,
            (element, _) => { if (element is ClassicFrost frost) frost.WatchBackdrop(); }));
    public static Panel? GetBackdrop(DependencyObject element) => (Panel?)element.GetValue(BackdropProperty);
    public static void SetBackdrop(DependencyObject element, Panel? value) => element.SetValue(BackdropProperty, value);

    public static readonly DependencyProperty IsSidebarProperty = DependencyProperty.Register(nameof(IsSidebar),
        typeof(bool), typeof(ClassicFrost), new PropertyMetadata(false, (element, _) => ((ClassicFrost)element).RefreshMaterial()));
    public bool IsSidebar { get => (bool)GetValue(IsSidebarProperty); set => SetValue(IsSidebarProperty, value); }

    private static readonly DependencyPropertyKey TintOpacityPropertyKey = DependencyProperty.RegisterReadOnly(nameof(TintOpacity),
        typeof(double), typeof(ClassicFrost), new PropertyMetadata(1d));
    public static readonly DependencyProperty TintOpacityProperty = TintOpacityPropertyKey.DependencyProperty;

    /// <summary>How much of the theme tint to paint over the active wallpaper sample.</summary>
    public double TintOpacity => (double)GetValue(TintOpacityProperty);

    private readonly Border _slice;
    private readonly BlurEffect _blur = new() { Radius = CardBlurRadius, KernelType = KernelType.Gaussian,
        RenderingBias = RenderingBias.Performance };
    private readonly VisualBrush _brush = new() { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
        AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
    private readonly RectangleGeometry _clip = new();
    private CornerRadius _radius;
    private Panel? _backdrop;
    private ScrollContentPresenter? _viewport;
    private bool _attached;

    public ClassicFrost()
    {
        IsHitTestVisible = false;
        Clip = _clip;
        _slice = new Border {
            Background = _brush, Visibility = Visibility.Collapsed,
            Effect = _blur,
            CacheMode = new BitmapCache { RenderAtScale = .5, EnableClearType = false }
        };
        Children.Add(_slice);
        Loaded += (_, _) => Attach(true);
        Unloaded += (_, _) => Attach(false);
        IsVisibleChanged += (_, _) => Sync();
    }

    /// <summary>The surface's corner radius (the frost is clipped to it).</summary>
    public CornerRadius CornerRadius
    {
        get => _radius;
        set { _radius = value; Sync(); }
    }

    private void Attach(bool attach)
    {
        if (_attached == attach) return;
        _attached = attach;
        if (attach) {
            LayoutUpdated += OnLayoutUpdated;
            for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent is Visual; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollContentPresenter viewport) { _viewport = viewport; break; }
        } else {
            LayoutUpdated -= OnLayoutUpdated;
            _viewport = null;
        }
        WatchBackdrop();
    }

    private void WatchBackdrop()
    {
        Panel? backdrop = _attached ? GetBackdrop(this) : null;
        if (!ReferenceEquals(_backdrop, backdrop)) {
            if (_backdrop is not null) {
                BackgroundDescriptor.RemoveValueChanged(_backdrop, OnBackgroundChanged);
                if (Samples.TryGetValue(_backdrop, out var previous)) previous.Remove(this);
            }
            _backdrop = backdrop;
            if (_backdrop is not null) {
                BackgroundDescriptor.AddValueChanged(_backdrop, OnBackgroundChanged);
                Samples.GetOrCreateValue(_backdrop).Add(this);
            }
        }
        Sync();
    }

    private void OnLayoutUpdated(object? sender, EventArgs args) => Sync();
    private void OnBackgroundChanged(object? sender, EventArgs args) => Sync();

    /// <summary>Keep visible samples aligned when a render transform moves them without running layout.</summary>
    public static void SyncTransforms(Panel backdrop)
    {
        if (!Samples.TryGetValue(backdrop, out var samples)) return;
        Visual space = VisualTreeHelper.GetParent(backdrop) as Visual ?? backdrop;
        foreach (var frost in samples) {
            if (!frost._slice.IsVisible || !ReferenceEquals(frost._brush.Visual, backdrop)) continue;
            frost.UpdateViewbox(space, frost.SampleBounds());
        }
    }

    private Rect SampleBounds()
    {
        var crop = new Rect(RenderSize);
        double padding = _blur.Radius * 1.5;
        crop.Inflate(padding, padding);
        return crop;
    }

    private bool UpdateViewbox(Visual space, Rect crop)
    {
        // An absolute VisualBrush viewbox includes the wallpaper canvas's offset within its parent.
        Rect viewbox;
        try { viewbox = TransformToVisual(space).TransformBounds(crop); }
        catch (InvalidOperationException) { Hide(); return false; } // Detaching during a page change.
        if (_brush.Viewbox != viewbox) _brush.Viewbox = viewbox;
        return true;
    }

    private void RefreshMaterial()
    {
        _blur.Radius = IsSidebar ? SidebarBlurRadius : CardBlurRadius;
        Sync();
    }

    // Samples the part of the background behind this surface, with a margin so the blur has no faded edge.
    private void Sync()
    {
        if (!_attached || !IsVisible || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0 ||
            _backdrop is not { IsLoaded: true, IsVisible: true, Background: not null } backdrop)
        {
            Hide();
            return;
        }
        var bounds = new Rect(RenderSize);
        if (_clip.Rect != bounds) _clip.Rect = bounds;
        double radius = Math.Max(0, _radius.TopLeft);
        if (_clip.RadiusX != radius) _clip.RadiusX = _clip.RadiusY = radius;
        try
        {
            if (_viewport is { } viewport && !TransformToVisual(viewport).TransformBounds(bounds).IntersectsWith(new Rect(viewport.RenderSize)))
            {
                Hide();
                return;
            }
        }
        catch (InvalidOperationException) { Hide(); return; } // not in the same window (yet)
        Rect crop = SampleBounds();
        if (!UpdateViewbox(VisualTreeHelper.GetParent(backdrop) as Visual ?? backdrop, crop)) return;
        if (GetLeft(_slice) != crop.Left) SetLeft(_slice, crop.Left);
        if (GetTop(_slice) != crop.Top) SetTop(_slice, crop.Top);
        if (_slice.Width != crop.Width) _slice.Width = crop.Width;
        if (_slice.Height != crop.Height) _slice.Height = crop.Height;
        if (!ReferenceEquals(_brush.Visual, backdrop)) _brush.Visual = backdrop;
        if (_slice.Visibility != Visibility.Visible) {
            // The wallpaper sample can have alpha. Composite it over the opaque theme base so the sharp
            // wallpaper behind this surface cannot contribute through that alpha a second time.
            SetResourceReference(BackgroundProperty, "ColorBrushBackground");
            _slice.Visibility = Visibility.Visible;
        }
        SetTintOpacity(IsSidebar ? SidebarTintOpacity : CardTintOpacity);
    }

    private void Hide()
    {
        if (_brush.Visual is not null) _brush.Visual = null;
        if (_slice.Visibility != Visibility.Collapsed) {
            _slice.Visibility = Visibility.Collapsed;
            ClearValue(BackgroundProperty);
        }
        SetTintOpacity(1);
    }

    private void SetTintOpacity(double value)
    {
        if (TintOpacity != value) SetValue(TintOpacityPropertyKey, value);
    }
}
