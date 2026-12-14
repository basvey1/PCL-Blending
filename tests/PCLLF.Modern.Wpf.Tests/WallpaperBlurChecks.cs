using System;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class WallpaperBlurChecks {
    internal static void Run() {
        foreach (var (width, height) in new[] { (1, 9), (3, 1), (3, 13), (16, 2), (17, 11), (320, 180) }) {
            var actual = new byte[width * height * 4];
            new Random(width * height).NextBytes(actual);
            byte[] expected = actual;
            // The three box radii for sigma 2 are [1, 1, 2]; for sigma 3 they are [2, 2, 3].
            for (int pass = 0; pass < 3; pass++) {
                expected = ReferencePass(expected, width, height, pass < 2 ? 1 : 2, vertical: false);
                expected = ReferencePass(expected, width, height, pass < 2 ? 2 : 3, vertical: true);
            }
            WallpaperBlurCache.BlurPbgra32(actual, width, height, 2, 3);
            if (!actual.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"Wallpaper blur differs from the reference at {width}x{height}.");
        }
        Console.WriteLine("PASS exact wallpaper blur across vector blocks, scalar tails and clamped edges.");
    }

    private static byte[] ReferencePass(byte[] source, int width, int height, int radius, bool vertical) {
        int bound = vertical ? height : width;
        radius = Math.Min(radius, bound - 1);
        if (radius == 0) return source;
        int kernel = radius * 2 + 1;
        var output = new byte[source.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                for (int channel = 0; channel < 4; channel++) {
                    int sum = 0;
                    for (int offset = -radius; offset <= radius; offset++) {
                        int column = vertical ? x : Math.Clamp(x + offset, 0, width - 1);
                        int row = vertical ? Math.Clamp(y + offset, 0, height - 1) : y;
                        sum += source[(row * width + column) * 4 + channel];
                    }
                    output[(y * width + x) * 4 + channel] = (byte)((sum + radius) / kernel);
                }
        return output;
    }
}
