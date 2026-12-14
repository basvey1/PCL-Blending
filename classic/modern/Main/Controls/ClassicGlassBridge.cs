// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>
/// Lets a workbench-built view live inside the classic window. Its brush keys resolve to the classic theme
/// (re-mapped on every light/dark switch), frosted surfaces fall back to the classic card colour, and the
/// workbench-only title frost and deck styles become plain. The view's layout and behaviour are untouched.
/// </summary>
internal static class ClassicGlassBridge
{
    // Workbench key → classic theme key (the "ColorBrush" prefix is implied).
    private static readonly (string Glass, string Classic)[] Palette = [
        ("GlassTextBrush", "1"), ("GlassSecondaryTextBrush", "TextSecondary"), ("GlassAccentBrush", "3"),
        ("GlassAccentTextBrush", "OnAccent"), ("GlassCardBrush", "Card"), ("GlassOutlineBrush", "Gray5"),
        ("GlassListSelectedBrush", "7"), ("GlassSelectedBrush", "7"),
        ("GlassPresentationText", "1"), ("GlassPresentationSecondary", "TextSecondary"), ("GlassPresentationDanger", "DangerText"),
        ("GlassPresentationAccent", "3"), ("GlassPresentationOnAccent", "OnAccent"), ("GlassPresentationField", "HalfWhite"),
        ("GlassPresentationFill", "Card"), ("GlassPresentationPopup", "Popup"), ("GlassPresentationSelected", "7"),
        ("GlassPresentationEdge", "Gray5"), ("GlassPresentationSeparator", "Gray6"),
        // Controls take the classic button and check box look: a ColorBrush1 rim that lights up with ColorBrush7.
        ("GlassPresentationControlStroke", "1"), ("GlassPresentationHover", "7"), ("GlassPresentationFocusEdge", "3"),
        ("GlassPresentationTrack", "Gray5"),
        ("GlassPresentationDangerText", "DangerText"), ("GlassPresentationDangerFill", "DangerBack"),
        ("GlassPresentationDangerEdge", "DangerBorder"), ("GlassPresentationDockEdge", "Gray5")
    ];

    // Plates floating over a 3D scene let its frosted sample show through a little.
    private const byte DockAlpha = 0xD8;

    [ThreadStatic]
    private static ResourceDictionary? _shared;

    private static ResourceDictionary Shared =>
        _shared ??= new ResourceDictionary { Source = new Uri("/PCLLF.Classic;component/Glass/GlassPresentationResources.xaml", UriKind.Relative) };

    /// <summary>Installs the classic palette and plain workbench styles on <paramref name="host"/> and keeps them current.</summary>
    internal static void Apply(FrameworkElement host)
    {
        host.Resources.MergedDictionaries.Add(Shared);
        host.Resources["GlassPageTitleFrost"] = new Style(typeof(GlassSurface));
        host.Resources["GlassAccountDeckContent"] = new Style(typeof(Grid));
        host.Resources["GlassCheckBox"] = Shared["GlassPresentationCheckBox"];
        Remap(host);
        ModTheme.WatchTheme(host, () => Remap(host));
    }

    /// <summary>
    /// For a workbench view that themes itself: it writes the workbench palette into its own resources when it loads
    /// (over defaults it merges in), which shadows the mapping of any host. The classic palette is written onto the view
    /// itself, after its own load handlers and again on every light/dark switch. Frozen copies are used so the view's
    /// palette blending never animates the application's theme brushes.
    /// </summary>
    internal static void Adopt(FrameworkElement view)
    {
        view.Loaded += (_, _) => WritePalette(view, copy: true);
        ModTheme.WatchTheme(view, () => WritePalette(view, copy: true));
    }

    private static void Remap(FrameworkElement host)
    {
        WritePalette(host, copy: false);
        GlassMaterial.SetFallbackColor(host, ModTheme.ThemeBrush("ColorBrushCard").Color);
    }

    private static void WritePalette(FrameworkElement target, bool copy)
    {
        foreach (var (glass, classic) in Palette)
        {
            SolidColorBrush brush = ModTheme.ThemeBrush("ColorBrush" + classic);
            target.Resources[glass] = copy ? Frozen(brush.Color) : brush;
        }
        Color popup = ModTheme.ThemeBrush("ColorBrushPopup").Color;
        target.Resources["GlassPresentationDockFill"] = Frozen(Color.FromArgb(DockAlpha, popup.R, popup.G, popup.B));
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
