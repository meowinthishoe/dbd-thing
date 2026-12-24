using System.Buffers;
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

    /// <param name="into">Of the same size and not needed any more: its memory is used again.</param>
    public static Shot? Take(PixelRect r, Shot? into = null)
    {
        Shot? shot = null;
        return Copy(r, data =>
        {
            shot = into is not null && into.Width == r.Width && into.Height == r.Height ? into : new Shot(new byte[r.Width * r.Height * 4], r.Width, r.Height);
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, shot.Bgra, 0, shot.Bgra.Length);
        }) ? shot : null;
    }

    /// <summary>A part of the screen as dark letters on white. The copy in colour, many megabytes on a big screen, is never kept.</summary>
    public static GrayImage? TakeForReading(PixelRect r, int gameHeight, bool hard)
    {
        if (r.IsEmpty) return null;
        byte[] gray = ArrayPool<byte>.Shared.Rent(r.Width * r.Height), row = ArrayPool<byte>.Shared.Rent(r.Width * 4);
        try
        {
            return Copy(r, data =>
            {
                for (var y = 0; y < r.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, r.Width * 4);
                    GrayImage.MinRow(row.AsSpan(0, r.Width * 4), gray.AsSpan(y * r.Width, r.Width));
                }
            }) ? GrayImage.ForReading(gray, r.Width, r.Height, gameHeight, hard) : null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(gray);
            ArrayPool<byte>.Shared.Return(row);
        }
    }

    private static bool Copy(PixelRect r, Action<BitmapData> use)
    {
        if (r.IsEmpty) return false;
        try
        {
            using var bitmap = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(r.X, r.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
            var data = bitmap.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { use(data); }
            finally { bitmap.UnlockBits(data); }
            return true;
        }
        catch (Exception e) when (e is ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            return false;                   // locked screen, display change: just try again at the next look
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
/// <param name="language">Of the game, like "de-DE"; empty for English.</param>
internal sealed class TextReader(string language)
{
    private readonly OcrEngine? _engine = Create(language);

    public bool Available => _engine is not null;
    public string Language => _engine?.RecognizerLanguage.LanguageTag ?? "none";

    /// <summary>The ones Windows can read, by their names there.</summary>
    public static IReadOnlyList<(string Tag, string Name)> Languages
    {
        get
        {
            try { return [.. OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.DisplayName))]; }
            catch (Exception) { return []; }
        }
    }

    private static OcrEngine? Create(string wanted)
    {
        try
        {
            if (wanted.Length > 0 && OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l => l.LanguageTag.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } own && OcrEngine.TryCreateFromLanguage(own) is { } engine) return engine;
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
