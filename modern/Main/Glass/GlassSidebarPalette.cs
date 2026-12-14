// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

internal sealed class GlassSidebarPalette
{
    internal const string SettingKey = "UiGlassSidebarColor";
    internal const string StrengthKey = "UiGlassSidebarColorStrength";
    internal const int DefaultStrength = 75;
    internal const string FollowWallpaper = "wallpaper";
    internal const string Default = "default";

    private ImageSource? _source;
    private IReadOnlyList<Color> _colors = [];
    private long _nextSample;
    private int _samplesLeft;

    internal IReadOnlyList<Color> Read(ImageSource? source, bool video)
    {
        if (!ReferenceEquals(source, _source))
        {
            _source = source;
            _colors = [];
            _nextSample = 0;
            _samplesLeft = video ? 3 : 1;
        }
        long now = Environment.TickCount64;
        if (source is null || _samplesLeft == 0 || now < _nextSample) return _colors;
        // Wait for the existing playback path to produce a frame. Retry briefly for a black intro.
        if (video && (source is DrawingImage { Drawing: ImageDrawing { ImageSource: null } } ||
            source is DrawingImage { Drawing: VideoDrawing { Player.NaturalVideoWidth: 0 } })) return _colors;
        _samplesLeft--;
        _nextSample = now + 1000;
        IReadOnlyList<Color> colors = Sample(source);
        if (colors.Count == 0) return _colors;
        if (!_colors.SequenceEqual(colors)) _colors = colors;
        Color seed = _colors[0];
        if (Math.Max(seed.R, Math.Max(seed.G, seed.B)) >= 24) _samplesLeft = 0;
        return _colors;
    }

    internal static Color? Resolve(string? value, IReadOnlyList<Color> colors)
    {
        if (string.Equals(value, Default, StringComparison.OrdinalIgnoreCase)) return null;
        if (TryParse(value, out Color color)) return color;
        return colors.Count > 0 ? colors[0] : null;
    }

    internal static bool TryParse(string? value, out Color color)
    {
        ReadOnlySpan<char> hex = value.AsSpan().Trim();
        if (hex.StartsWith("#")) hex = hex[1..];
        if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255));
            return true;
        }
        color = default;
        return false;
    }

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static IReadOnlyList<Color> Sample(ImageSource source)
    {
        try
        {
            if (source is DrawingImage { Drawing: ImageDrawing { ImageSource: BitmapSource frame } }) source = frame;
            if (source is BitmapSource bitmap && SampleRows(bitmap) is { } colors) return colors;
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
            using (DrawingContext drawing = visual.RenderOpen()) drawing.DrawImage(source, new Rect(0, 0, 32, 20));
            var preview = new RenderTargetBitmap(32, 20, 96, 96, PixelFormats.Pbgra32);
            preview.Render(visual);
            return SampleRows(preview) ?? [];
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static IReadOnlyList<Color>? SampleRows(BitmapSource bitmap)
    {
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        PixelFormat format = bitmap.Format;
        bool premultiplied = format == PixelFormats.Pbgra32;
        bool alpha = premultiplied || format == PixelFormats.Bgra32;
        int bytes = alpha || format == PixelFormats.Bgr32 ? 4 : format == PixelFormats.Bgr24 ? 3 : 0;
        if (width <= 0 || height <= 0 || bytes == 0) return null;
        int cols = Math.Min(32, width), rows = Math.Min(20, height);
        int stride = width * bytes;
        var pixels = new byte[stride];
        const int hueCount = 24;
        var hues = new Average[hueCount];
        var neutral = new Average();
        for (int y = 0; y < rows; y++)
        {
            int line = (int)((y + .5) * height / rows);
            bitmap.CopyPixels(new Int32Rect(0, line, width, 1), pixels, stride, 0);
            for (int x = 0; x < cols; x++)
            {
                int offset = (int)((x + .5) * width / cols) * bytes;
                double opacity = alpha ? pixels[offset + 3] / 255d : 1;
                if (opacity < .1) continue;
                double scale = premultiplied ? 1 / opacity : 1;
                double r = Math.Min(255, pixels[offset + 2] * scale);
                double g = Math.Min(255, pixels[offset + 1] * scale);
                double b = Math.Min(255, pixels[offset] * scale);
                neutral.Add(r, g, b, opacity);
                double max = Math.Max(r, Math.Max(g, b)), spread = max - Math.Min(r, Math.Min(g, b));
                if (spread < 14) continue;
                double hue = max == r ? (g - b) / spread : max == g ? 2 + (b - r) / spread : 4 + (r - g) / spread;
                int index = ((int)Math.Round(hue * hueCount / 6) + hueCount) % hueCount;
                hues[index].Add(r, g, b, opacity * spread);
            }
        }
        // Keep distinct hues separate so contrasting colours do not average into grey: up to six of them.
        var colors = new List<Color>(6);
        var chosen = new List<int>(6);
        double strongest = hues.Max(bucket => bucket.Weight);
        foreach (int index in Enumerable.Range(0, hueCount).OrderByDescending(index => hues[index].Weight))
        {
            if (hues[index].Weight <= 0 || hues[index].Weight < strongest * .03) break;
            if (chosen.Any(other => Math.Min(Math.Abs(index - other), hueCount - Math.Abs(index - other)) < 2)) continue;
            colors.Add(hues[index].Color);
            chosen.Add(index);
            if (colors.Count == 6) break;
        }
        if (colors.Count == 0 && neutral.Weight > 0) colors.Add(neutral.Color);
        // A picture with few hues still offers at least four colours: lighter and deeper shades of its main ones.
        for (int index = 0; colors.Count is > 0 and < 4 && index < 8; index++)
        {
            Color source = colors[index / 2 % colors.Count];
            Color shade = index % 2 == 0 ? Mix(source, Colors.White, .38) : Mix(source, Colors.Black, .32);
            if (colors.All(color => Distance(color, shade) > 40)) colors.Add(shade);
        }
        return colors;
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount), (byte)Math.Round(from.G + (to.G - from.G) * amount), (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static double Distance(Color a, Color b) =>
        Math.Sqrt((a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B));

    private struct Average
    {
        private double _r, _g, _b;
        internal double Weight { get; private set; }
        internal void Add(double r, double g, double b, double weight)
        {
            _r += weight * r;
            _g += weight * g;
            _b += weight * b;
            Weight += weight;
        }
        internal Color Color => Color.FromRgb(Channel(_r), Channel(_g), Channel(_b));
        private byte Channel(double sum) => (byte)Math.Clamp(Math.Round(sum / Weight), 0, 255);
    }
}
