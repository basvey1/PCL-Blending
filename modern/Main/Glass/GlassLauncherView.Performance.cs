// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Performance mode of the workbench (the view's part): no blur anywhere. The surfaces sample no wallpaper; inside the
/// body they keep their see-through tint over the (unblurred) wallpaper, while the rail and the window chrome, which
/// sit over the desktop, are drawn opaque. The rail carries a small 性能模式 tag under the logo. The shell does the rest: it turns motion off
/// (<see cref="PCLLF.Wpf.Motion.MotionPreferences.Suppressed"/>), hides the native blur, stills a video wallpaper and
/// switches the audio spectrum off.
/// </summary>
public partial class GlassLauncherView
{
    private FrameworkElement? _performanceTag;

    /// <summary>Whether the interface is drawn in performance mode.</summary>
    public bool PerformanceMode { get; private set; }

    public void SetPerformanceMode(bool enabled)
    {
        if (PerformanceMode == enabled) return;
        PerformanceMode = enabled;
        // Plain alpha inside the body (the layered-window path used without a blur backend), no wallpaper sample anywhere.
        if (enabled) GlassMaterial.SetAlphaFallback(BodyFrame, true); else BodyFrame.ClearValue(GlassMaterial.AlphaFallbackProperty);
        UpdateWallpaperMaterial();
        ShowPerformanceTag(enabled);
        _lastPalette = null;
        ApplyPalette(_state.UseDarkText);
        UpdateWallpaperClip();
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    // A small tag centred under the logo in the rail's header; the logo moves up a little to make room.
    private void ShowPerformanceTag(bool shown)
    {
        if (shown && _performanceTag is null)
        {
            var text = new TextBlock { Text = "性能模式", FontSize = 9, FontWeight = FontWeights.SemiBold };
            TextOptions.SetTextFormattingMode(text, TextFormattingMode.Display);
            text.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
            var tag = new Border { Child = text, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 1.5),
                HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1) };
            tag.SetResourceReference(Border.BackgroundProperty, "GlassSelectedBrush");
            tag.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
            // As wide as the collapsed rail's content, so the tag stays under the logo when the rail expands.
            _performanceTag = new Grid { Width = 62, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 3), IsHitTestVisible = false, Children = { tag } };
            AutomationProperties.SetName(_performanceTag, "性能模式已开启");
            NavigationHeaderEndcap.Children.Add(_performanceTag);
        }
        if (_performanceTag is not null) _performanceTag.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        AppLogoImage.Margin = new Thickness(15, 0, 0, shown ? 13 : 0);
    }
}
