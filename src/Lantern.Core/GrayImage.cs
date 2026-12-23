using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Lantern.Core;

/// <summary>8-bit picture, one byte per pixel, rows from the top. Pure arithmetic, no Windows needed.</summary>
public sealed class GrayImage(int width, int height, byte[] data)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Data { get; } = data.Length == width * height ? data : throw new ArgumentException("size");

    /// <summary>The darkest of the three colours: white or grey letters stay bright, coloured floors and blood go dark.</summary>
    /// <param name="into">A picture of the same size that is not needed any more: its memory is used again.</param>
    public static GrayImage FromBgraMin(ReadOnlySpan<byte> bgra, int width, int height, int stride, GrayImage? into = null)
    {
        var result = Room(width, height, into);
        for (var y = 0; y < height; y++) MinRow(bgra.Slice(y * stride, width * 4), result.Data.AsSpan(y * width, width));
        return result;
    }

    /// <summary>One row of <see cref="FromBgraMin"/>.</summary>
    public static void MinRow(ReadOnlySpan<byte> bgra, Span<byte> gray)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var low = Vector128.Create(0xFFu);
            for (; x <= gray.Length - 16; x += 16)
            {
                var part = MemoryMarshal.Cast<byte, uint>(bgra.Slice(x * 4, 64));
                Vector128<uint> a = Darkest(part), b = Darkest(part[4..]), c = Darkest(part[8..]), d = Darkest(part[12..]);
                Vector128.Narrow(Vector128.Narrow(a, b), Vector128.Narrow(c, d)).CopyTo(gray[x..]);
            }

            Vector128<uint> Darkest(ReadOnlySpan<uint> four)
            {
                var v = Vector128.Create(four[..4]);
                return Vector128.Min(Vector128.Min(v & low, (v >>> 8) & low), (v >>> 16) & low);
            }
        }
        for (; x < gray.Length; x++) gray[x] = Math.Min(bgra[x * 4], Math.Min(bgra[x * 4 + 1], bgra[x * 4 + 2]));
    }

    private static GrayImage Room(int width, int height, GrayImage? into) =>
        into is not null && into.Width == width && into.Height == height ? into : new GrayImage(width, height, new byte[width * height]);

    /// <summary>
    /// How much each pixel stands out from its surroundings (box of 2·radius+1). Thin letters stay,
    /// flat or slowly changing background disappears.
    /// </summary>
    /// <param name="into">Another picture of the same size that is not needed any more: its memory is used again.</param>
    public GrayImage Relief(int radius, double gain, double floor = 0, GrayImage? into = null)
    {
        var result = Room(Width, Height, into);
        Relief(Data, Width, Height, radius, gain, floor, result.Data);
        return result;
    }

    private static void Relief(ReadOnlySpan<byte> data, int w, int h, int radius, double gain, double floor, Span<byte> to)
    {
        radius = Math.Min(radius, 128);                         // so that a column of the box fits into 16 bits
        var columns = new ushort[w];                            // the sum of each column of the box, moved down row by row
        var upTo = new int[w + 1];                              // the sum of all columns before x
        for (var y = 0; y < Math.Min(radius, h); y++) Move(columns, data.Slice(y * w, w), add: true);
        for (var y = 0; y < h; y++)
        {
            if (y + radius < h) Move(columns, data.Slice((y + radius) * w, w), add: true);
            if (y - radius - 1 >= 0) Move(columns, data.Slice((y - radius - 1) * w, w), add: false);
            var rows = Math.Min(h, y + radius + 1) - Math.Max(0, y - radius);
            var sum = 0;
            for (var x = 0; x < w; x++) upTo[x + 1] = sum += columns[x];

            var from = data.Slice(y * w, w);
            var row = to.Slice(y * w, w);
            var at = 0;
            for (; at < Math.Min(radius, w); at++) row[at] = One(from[at], at);
            if (Avx2.IsSupported)                               // eight at a time; the same arithmetic as One
            {
                var count = Vector256.Create((double)(rows * (2 * radius + 1)));
                Vector256<double> minus = Vector256.Create(floor), times = Vector256.Create(gain), most = Vector256.Create(255.0);
                for (; at + 8 <= w - radius; at += 8)
                {
                    var box = Vector256.Create(upTo.AsSpan(at + radius + 1, 8)) - Vector256.Create(upTo.AsSpan(at - radius, 8));
                    var here = Avx2.ConvertToVector256Int32(Vector128.CreateScalar(MemoryMarshal.Read<ulong>(from[at..])).AsByte());
                    var eight = Vector128.Narrow(Four(here.GetLower(), box.GetLower()), Four(here.GetUpper(), box.GetUpper()));
                    MemoryMarshal.Write(row[at..], Vector128.Narrow(eight, eight).AsUInt64().ToScalar());
                }

                Vector128<int> Four(Vector128<int> pixels, Vector128<int> boxes)
                {
                    var over = (Avx.ConvertToVector256Double(pixels) - Avx.ConvertToVector256Double(boxes) / count - minus) * times;
                    return Avx.ConvertToVector128Int32WithTruncation(Vector256.Min(Vector256.Max(over, Vector256<double>.Zero), most));
                }
            }
            for (; at < w; at++) row[at] = One(from[at], at);

            byte One(byte pixel, int x)
            {
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w, x + radius + 1);
                var mean = (double)(upTo[x1] - upTo[x0]) / (rows * (x1 - x0));
                return (byte)Math.Clamp((pixel - mean - floor) * gain, 0, 255);
            }
        }
    }

    private static void Move(Span<ushort> columns, ReadOnlySpan<byte> row, bool add)
    {
        var x = 0;
        for (; x <= columns.Length - Vector<byte>.Count; x += Vector<byte>.Count)
        {
            Vector.Widen(new Vector<byte>(row[x..]), out var low, out var high);
            Span<ushort> first = columns[x..], second = first[Vector<ushort>.Count..];
            Vector<ushort> a = new(first), b = new(second);
            (add ? a + low : a - low).CopyTo(first);
            (add ? b + high : b - high).CopyTo(second);
        }
        for (; x < columns.Length; x++) columns[x] = (ushort)(add ? columns[x] + row[x] : columns[x] - row[x]);
    }

    public GrayImage Scale(double factor) =>
        Math.Abs(factor - 1) < 0.01 ? this : Scale(Data, Width, Height, factor, invert: false);

    private static GrayImage Scale(ReadOnlySpan<byte> data, int width, int height, double factor, bool invert)
    {
        if (Math.Abs(factor - 1) < 0.01) factor = 1;
        int w = Math.Max(1, (int)(width * factor)), h = Math.Max(1, (int)(height * factor));
        var result = new byte[w * h];
        var columns = new (int Left, int Right, double Share)[w];       // the same in every row
        for (var x = 0; x < w; x++)
        {
            var sx = Math.Clamp((x + 0.5) / factor - 0.5, 0, width - 1);
            columns[x] = ((int)sx, Math.Min((int)sx + 1, width - 1), sx - (int)sx);
        }
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Clamp((y + 0.5) / factor - 0.5, 0, height - 1);
            var fy = sy - (int)sy;
            ReadOnlySpan<byte> above = data.Slice((int)sy * width, width), below = data.Slice(Math.Min((int)sy + 1, height - 1) * width, width);
            var row = result.AsSpan(y * w, w);
            for (var x = 0; x < row.Length; x++)
            {
                var (x0, x1, fx) = columns[x];
                var top = above[x0] * (1 - fx) + above[x1] * fx;
                var bottom = below[x0] * (1 - fx) + below[x1] * fx;
                var v = (byte)(top * (1 - fy) + bottom * fy + 0.5);
                row[x] = invert ? (byte)(255 - v) : v;
            }
        }
        return new GrayImage(w, h, result);
    }

    /// <summary>
    /// The map-name part of the screen as dark letters on white, letters about as tall whatever the resolution.
    /// <paramref name="hard"/> drops everything but the brightest strokes: better over grass and rubble,
    /// worse for the faint realm line. The program takes turns with both.
    /// </summary>
    /// <param name="gray">As made by <see cref="FromBgraMin"/>.</param>
    public static GrayImage ForReading(ReadOnlySpan<byte> gray, int width, int height, int gameHeight, bool hard = false)
    {
        // more than a million pixels, up to every look: the steps in between use borrowed memory
        var relief = ArrayPool<byte>.Shared.Rent(width * height);
        try
        {
            Relief(gray, width, height, Math.Max(6, gameHeight / 72), hard ? 5.0 : 3.0, hard ? 55 : 0, relief);
            return Scale(relief, width, height, Math.Clamp(1600.0 / gameHeight, 0.5, 2.0), invert: true);
        }
        finally { ArrayPool<byte>.Shared.Return(relief); }
    }
}
