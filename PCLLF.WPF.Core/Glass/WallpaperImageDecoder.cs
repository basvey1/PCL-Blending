// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeloongCore;

namespace PCLLF.Wpf.Glass;

public static class WallpaperImageDecoder
{
    public static BitmapSource? TryDecode(string path, int maxSide)
    {
        try {
            using Stream stream = FileUtils.ReadAsStream(path);
            if (stream.ReadByte() == 'R' && stream.ReadByte() == 'I') return null; // Let the original WebP path preserve alpha.
            stream.Position = 0;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width >= height && width > maxSide) bitmap.DecodePixelWidth = maxSide;
            else if (height > width && height > maxSide) bitmap.DecodePixelHeight = maxSide;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        } catch { return null; }
    }

    public static BitmapSource DecodeFallback(string path, int maxSide)
    {
        using Stream stream = FileUtils.ReadAsStream(path);
        return PCLCS.InstanceResourceImages.DecodeWallpaper(stream, maxSide);
    }

    public static BitmapSource LimitLongestSide(BitmapSource source, int maxSide)
    {
        int size = Math.Max(source.PixelWidth, source.PixelHeight);
        if (size <= maxSide) return source;
        double scale = (double)maxSide / size;
        var result = new WriteableBitmap(new TransformedBitmap(source, new ScaleTransform(scale, scale)));
        result.Freeze();
        return result;
    }
}
