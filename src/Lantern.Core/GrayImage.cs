namespace Lantern.Core;

/// <summary>8-bit picture, one byte per pixel, rows from the top. Pure arithmetic, no Windows needed.</summary>
public sealed class GrayImage(int width, int height, byte[] data)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Data { get; } = data.Length == width * height ? data : throw new ArgumentException("size");

    /// <summary>The darkest of the three colours: white or grey letters stay bright, coloured floors and blood go dark.</summary>
    public static GrayImage FromBgraMin(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var data = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = bgra.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
                data[y * width + x] = Math.Min(row[x * 4], Math.Min(row[x * 4 + 1], row[x * 4 + 2]));
        }
        return new GrayImage(width, height, data);
    }

    /// <summary>
    /// How much each pixel stands out from its surroundings (box of 2·radius+1). Thin letters stay,
    /// flat or slowly changing background disappears.
    /// </summary>
    public GrayImage Relief(int radius, double gain, double floor = 0)
    {
        var w = Width;
        var sum = new long[(w + 1) * (Height + 1)];
        for (var y = 0; y < Height; y++)
        {
            long line = 0;
            for (var x = 0; x < w; x++)
            {
                line += Data[y * w + x];
                sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + line;
            }
        }
        var result = new byte[Data.Length];
        for (var y = 0; y < Height; y++)
        {
            int y0 = Math.Max(0, y - radius), y1 = Math.Min(Height, y + radius + 1);
            for (var x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w, x + radius + 1);
                var mean = (double)(sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0])
                           / ((y1 - y0) * (x1 - x0));
                result[y * w + x] = (byte)Math.Clamp((Data[y * w + x] - mean - floor) * gain, 0, 255);
            }
        }
        return new GrayImage(w, Height, result);
    }

    public GrayImage Invert() => new(Width, Height, Array.ConvertAll(Data, b => (byte)(255 - b)));

    public GrayImage Scale(double factor)
    {
        if (Math.Abs(factor - 1) < 0.01) return this;
        int w = Math.Max(1, (int)(Width * factor)), h = Math.Max(1, (int)(Height * factor));
        var result = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Clamp((y + 0.5) / factor - 0.5, 0, Height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, Height - 1);
            var fy = sy - y0;
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Clamp((x + 0.5) / factor - 0.5, 0, Width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, Width - 1);
                var fx = sx - x0;
                var top = Data[y0 * Width + x0] * (1 - fx) + Data[y0 * Width + x1] * fx;
                var bottom = Data[y1 * Width + x0] * (1 - fx) + Data[y1 * Width + x1] * fx;
                result[y * w + x] = (byte)(top * (1 - fy) + bottom * fy + 0.5);
            }
        }
        return new GrayImage(w, h, result);
    }

    /// <summary>
    /// The map-name part of the screen as dark letters on white, letters about as tall whatever the resolution.
    /// <paramref name="hard"/> drops everything but the brightest strokes: better over grass and rubble,
    /// worse for the faint realm line. The program takes turns with both.
    /// </summary>
    public static GrayImage ForReading(ReadOnlySpan<byte> bgra, int width, int height, int stride, int gameHeight, bool hard = false)
    {
        var radius = Math.Max(6, gameHeight / 72);
        return FromBgraMin(bgra, width, height, stride)
            .Relief(radius, hard ? 5.0 : 3.0, hard ? 55 : 0)
            .Scale(Math.Clamp(1600.0 / gameHeight, 0.5, 2.0))
            .Invert();
    }
}
