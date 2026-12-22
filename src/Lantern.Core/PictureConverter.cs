using SkiaSharp;

namespace Lantern.Core;

/// <summary>Decodes a downloaded or imported picture and writes it anew as PNG, so only pixels are kept.</summary>
public static class PictureConverter
{
    private const int MaxSide = 8000, KeepHeight = 1200;

    public static byte[]? ToPng(byte[] data)
    {
        using var source = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(source);
        if (codec is null || codec.Info.Width is < 16 or > MaxSide || codec.Info.Height is < 16 or > MaxSide) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var full = new SKBitmap(info);
        if (codec.GetPixels(info, full.GetPixels()) != SKCodecResult.Success) return null;
        var bitmap = full;
        if (full.Height > KeepHeight)
            bitmap = full.Resize(new SKImageInfo(Math.Max(1, full.Width * KeepHeight / full.Height), KeepHeight, SKColorType.Bgra8888, SKAlphaType.Premul),
                                 new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (bitmap is null) return null;
        try
        {
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png?.ToArray();
        }
        finally { if (!ReferenceEquals(bitmap, full)) bitmap.Dispose(); }
    }
}
