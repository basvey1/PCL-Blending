using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL.Core.UI.Media;

public static class ImageConverter
{
    public static MemoryStream FromWebpToPng(this Stream input, int frameIndex = 0) =>
        NormalizeToPng(input, frameIndex);

    public static MemoryStream NormalizeToPng(Stream input, int frameIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var buffer = new MemoryStream();
        if (input.CanSeek) input.Position = 0;
        input.CopyTo(buffer);
        buffer.Position = 0;
        var image = BitmapDecoder.Create(buffer, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if ((uint)frameIndex >= (uint)image.Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        return Encode(image.Frames[frameIndex]);
    }

    public static MemoryStream Bgra32ToPng(byte[] pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("Pixel buffer dimensions do not match its length.", nameof(pixels));
        return Encode(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4));
    }

    public static MemoryStream Rgba32ToPng(byte[] pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        var bgra = (byte[])pixels.Clone();
        for (int offset = 0; offset + 3 < bgra.Length; offset += 4)
            (bgra[offset], bgra[offset + 2]) = (bgra[offset + 2], bgra[offset]);
        return Bgra32ToPng(bgra, width, height);
    }

    private static MemoryStream Encode(BitmapSource source)
    {
        var output = new MemoryStream();
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(output);
        output.Position = 0;
        return output;
    }
}
