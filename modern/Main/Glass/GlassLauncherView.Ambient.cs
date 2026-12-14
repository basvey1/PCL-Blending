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

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Depth for the default (wallpaper-free) interface, which would otherwise be one flat tone:
/// <list type="bullet">
/// <item>the body's backdrop: a wide pool of diffuse light from the upper right, deepening towards the bottom, and a
/// large, faint LF mark rising out of the bottom-right corner (all hidden over a wallpaper);</item>
/// <item>the sidebar card: an edge lit from above (bright at the top, fading down), a sheen along its top and a soft
/// glow behind the instance on the home page.</item>
/// </list>
/// Everything is drawn in the theme's own colours, at strengths chosen for light and dark.
/// </summary>
public partial class GlassLauncherView
{
    private Grid? _ambient;
    private Image? _brandMark;
    private Ellipse? _ambientLight;
    private Border? _ambientShade;
    private Border? _sidebarSheen;
    private Ellipse? _instanceGlow;
    private bool _ambientVisible;
    private bool? _ambientDark;

    private void InitializeAmbient()
    {
        // ---------- The body's backdrop (behind every pane, only without a wallpaper) ----------
        _ambient = new Grid { ClipToBounds = true, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        // Diffuse light from the upper right, as if the window were lit from there.
        _ambientLight = new Ellipse {
            Width = 1100, Height = 820, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -430, -300, 0), OpacityMask = new RadialGradientBrush(Colors.Black, Colors.Transparent)
        };
        _ambientLight.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
        // The lower part of the body sinks a little deeper.
        _ambientShade = new Border {
            Background = Brushes.Black,
            OpacityMask = new LinearGradientBrush(Colors.Transparent, Colors.Black, 90) { StartPoint = new Point(0, .35), EndPoint = new Point(0, 1) }
        };
        _ambient.Children.Add(_ambientLight);
        _ambient.Children.Add(_ambientShade);
        // The LF mark, tilted, coming out of the bottom-right corner.
        _brandMark = new Image {
            Width = 460, Height = 460, Stretch = Stretch.Uniform, Opacity = .055,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -120, -130), RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(-14)
        };
        RenderOptions.SetBitmapScalingMode(_brandMark, BitmapScalingMode.HighQuality);
        try
        {
            _brandMark.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative));
            _ambient.Children.Add(_brandMark);
        }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { _brandMark = null; }
        // Right after the wallpaper viewport: over the plain backdrop, under the panes.
        BodyBackdropLayer.Children.Insert(Math.Min(2, BodyBackdropLayer.Children.Count), _ambient);
        // ---------- Depth in the sidebar card (behind its content) ----------
        _sidebarSheen = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Opacity = .06, Margin = new Thickness(-12, 0, -12, 0),
            OpacityMask = new LinearGradientBrush(Colors.Black, Colors.Transparent, 90) { EndPoint = new Point(0, .38) } };
        _sidebarSheen.SetResourceReference(Border.BackgroundProperty, "GlassTextBrush");
        _instanceGlow = new Ellipse { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Width = 260, Height = 260, Opacity = .07,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 90),
            OpacityMask = new RadialGradientBrush(Colors.Black, Colors.Transparent) };
        _instanceGlow.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
        int rows = Math.Max(1, SecondaryContent.RowDefinitions.Count);
        Grid.SetRowSpan(_sidebarSheen, rows);
        Grid.SetRow(_instanceGlow, Math.Min(1, rows - 1));
        SecondaryContent.Children.Insert(0, _instanceGlow);
        SecondaryContent.Children.Insert(0, _sidebarSheen);
    }

    private void RefreshAmbient(bool visible, bool dark)
    {
        if (_ambient is null || _sidebarSheen is null || _instanceGlow is null) return;
        _instanceGlow.Visibility = visible && _state.IsHome ? Visibility.Visible : Visibility.Collapsed;
        if (_ambientVisible == visible && (!visible || _ambientDark == dark)) return;
        _ambientVisible = visible;
        _ambient.Visibility = _sidebarSheen.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            SecondarySurface.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
            return;
        }
        _ambientDark = dark;
        // Light reads more on dark and shade more on light, so each is weighted for its theme.
        _ambientLight!.Opacity = dark ? .05 : .03;
        _ambientShade!.Opacity = dark ? .22 : .05;
        // The sidebar card's edge, lit from above: bright along the top, fading down its sides.
        Color top = dark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(255, 255, 255, 255);
        Color bottom = dark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(34, 70, 84, 104);
        var edge = new LinearGradientBrush(top, bottom, 90);
        edge.Freeze();
        SecondarySurface.BorderBrush = edge;
    }
}
