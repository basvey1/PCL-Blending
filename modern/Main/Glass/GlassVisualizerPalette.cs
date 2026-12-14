// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace PCL;

/// <summary>
/// The audio spectrum's colour. The setting takes the navigation rail's values: "wallpaper" follows the wallpaper's
/// main colour (toned so it stands out from the body), "default" keeps the theme's text colour, "#RRGGBB" is a colour
/// the player chose, used as is.
/// </summary>
internal static class GlassVisualizerPalette
{
    internal const string SettingKey = "UiMusicVisualizerColor";

    /// <summary>The spectrum colour for <paramref name="value"/>; null for the theme's own text colour.</summary>
    internal static Color? Resolve(string? value, IReadOnlyList<Color> colors, bool dark)
    {
        if (string.Equals(value, GlassSidebarPalette.Default, StringComparison.OrdinalIgnoreCase)) return null;
        if (GlassSidebarPalette.TryParse(value, out Color chosen)) return chosen;
        return colors.Count > 0 ? Legible(colors[0], dark) : null;
    }

    /// <summary>A wallpaper colour toned for the spectrum: light and lively over dark themes, deeper over light ones.</summary>
    internal static Color Legible(Color color, bool dark)
    {
        var (hue, saturation, lightness) = ToHsl(color);
        lightness = dark ? Math.Clamp(Math.Max(lightness, .66), .62, .8) : Math.Clamp(Math.Min(lightness, .46), .3, .46);
        // Lift washed-out hues, but leave a grey grey: there is no hue to lift.
        if (saturation > .08) saturation = Math.Clamp(Math.Max(saturation, .5), 0, .88);
        return FromHsl(hue, saturation, lightness);
    }

    private static (double Hue, double Saturation, double Lightness) ToHsl(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min, hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6; else if (max == g) hue = (b - r) / delta + 2; else hue = (r - g) / delta + 4;
            hue *= 60;
            if (hue < 0) hue += 360;
        }
        double lightness = (max + min) / 2;
        double saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        return (hue, Math.Clamp(saturation, 0, 1), lightness);
    }

    private static Color FromHsl(double hue, double saturation, double lightness)
    {
        double c = (1 - Math.Abs(2 * lightness - 1)) * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = lightness - c / 2;
        (double r, double g, double b) = hue switch {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x)
        };
        static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        return Color.FromRgb(Channel(r + m), Channel(g + m), Channel(b + m));
    }
}
