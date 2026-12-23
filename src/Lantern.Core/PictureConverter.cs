using SkiaSharp;

namespace Lantern.Core;

/// <summary>Decodes a downloaded or imported picture and writes it anew as PNG, so only pixels are kept.</summary>
public static class PictureConverter
{
    private const int MaxSide = 8000, KeepHeight = 1200;
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The height stated in a PNG file, without decoding it; 0 when it is none.</summary>
    public static int HeightOf(string path)
    {
        Span<byte> start = stackalloc byte[24];                 // signature, then the first chunk: length, "IHDR", width, height
        using var file = File.OpenRead(path);
        return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start[..8].SequenceEqual(Signature)
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(start[20..]) : 0;
    }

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
