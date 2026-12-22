using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Lantern;

/// <summary>A copy of a part of the visible screen (what a screenshot sees), in memory only.</summary>
internal sealed record Shot(byte[] Bgra, int Width, int Height)
{
    public int Stride => Width * 4;

    public static Shot? Take(PixelRect r)
    {
        if (r.IsEmpty) return null;
        try
        {
            using var bitmap = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(r.X, r.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
            var data = bitmap.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                var bytes = new byte[r.Width * r.Height * 4];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                return new Shot(bytes, r.Width, r.Height);
            }
            finally { bitmap.UnlockBits(data); }
        }
        catch (Exception e) when (e is ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            return null;                    // locked screen, display change: just try again at the next look
        }
    }

    public Shot Part(int x, int y, int width, int height)
    {
        var part = new byte[width * height * 4];
        for (var row = 0; row < height; row++) Buffer.BlockCopy(Bgra, (y + row) * Stride + x * 4, part, row * width * 4, width * 4);
        return new Shot(part, width, height);
    }

    /// <summary>With empty rows below: a very flat picture would be scaled down until nothing can be read.</summary>
    public Shot AtLeast(int height)
    {
        if (height <= Height) return this;
        var more = new byte[height * Stride];
        Bgra.CopyTo(more, 0);
        return new Shot(more, Width, height);
    }

    public System.Windows.Media.Imaging.BitmapSource ToImage()
    {
        var pixels = (byte[])Bgra.Clone();
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var b = System.Windows.Media.Imaging.BitmapSource.Create(Width, Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, Stride);
        b.Freeze();
        return b;
    }

    public byte[] ToPng()
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(ToImage()));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>Text recognition that is part of Windows 10/11. Runs on this PC; no model to install, no network.</summary>
internal sealed class TextReader
{
    private readonly OcrEngine? _engine = Create();

    public bool Available => _engine is not null;

    private static OcrEngine? Create()
    {
        try
        {
            var english = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
            return (english is null ? null : OcrEngine.TryCreateFromLanguage(english)) ?? OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch (Exception) { return null; }     // Windows without the recognition component
    }

    public async Task<IReadOnlyList<string>> ReadAsync(GrayImage image)
    {
        if (_engine is null) return [];
        var limit = OcrEngine.MaxImageDimension;
        if (image.Width > limit || image.Height > limit) image = image.Scale((double)limit / Math.Max(image.Width, image.Height));
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.Data.AsBuffer(), BitmapPixelFormat.Gray8, image.Width, image.Height);
        var result = await _engine.RecognizeAsync(bitmap);
        return [.. result.Lines.Select(l => l.Text)];
    }
}
