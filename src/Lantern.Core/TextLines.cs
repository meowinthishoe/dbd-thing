using System.Buffers;

namespace Lantern.Core;

/// <summary>A row of letters, in pixels.</summary>
public readonly record struct TextLine(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Tells rows of letters from other bright things (branches, fences, sparks) without knowing the language: many small
/// separate shapes of similar height, standing on one line, close together.
/// </summary>
public static class TextLines
{
    private const int MinShapes = 5;

    internal readonly record struct Shape(int Left, int Top, int Right, int Bottom, int Area)
    {
        public int Height => Bottom - Top + 1;
        public int Width => Right - Left + 1;
        public double Middle => (Top + Bottom) / 2.0;
    }

    /// <param name="strokes">Relief picture: letters bright, the rest dark.</param>
    public static IReadOnlyList<TextLine> Find(GrayImage strokes, int level)
    {
        var shapes = Shapes(strokes, level);
        shapes.Sort((a, b) => a.Left != b.Left ? a.Left - b.Left : a.Top - b.Top);
        var rows = new List<List<Shape>>();
        foreach (var s in shapes)
        {
            List<Shape>? best = null;
            var nearest = double.MaxValue;
            foreach (var row in rows)
            {
                // compared with the tallest of the last few: a dot or a comma must not end the row
                var last = row[^1];
                var tall = last;
                for (var i = Math.Max(0, row.Count - 4); i < row.Count; i++) if (row[i].Height > tall.Height) tall = row[i];
                var h = Math.Max(tall.Height, s.Height);
                if (s.Left - last.Right > 1.6 * h || s.Height > 2.2 * tall.Height && row.Count > 2) continue;
                var off = Math.Abs(s.Middle - tall.Middle);
                if (off > 0.55 * h || off >= nearest) continue;
                (best, nearest) = (row, off);
            }
            if (best is null) rows.Add([s]); else best.Add(s);
        }
        var lines = rows.Where(r => IsText(r, MinShapes)).Select(Box).ToList();
        if (lines.Count == 0) return lines;
        // beside a sure line a short one ("Bo: gg") is enough: same left edge, same size, a line or a few away
        var sure = lines.ToList();
        foreach (var row in rows.Where(r => !IsText(r, MinShapes) && IsText(r, 3)))
        {
            var box = Box(row);
            int h = box.Bottom - box.Top;
            if (sure.Any(l => Math.Abs(l.Left - box.Left) <= h && h <= 1.5 * (l.Bottom - l.Top) && l.Bottom - l.Top <= 1.7 * h && Math.Abs(l.Top - box.Top) <= 9 * (l.Bottom - l.Top))) lines.Add(box);
        }
        return lines;
    }

    private static TextLine Box(List<Shape> row) => new(row.Min(s => s.Left), row.Min(s => s.Top), row.Max(s => s.Right), row.Max(s => s.Bottom));

    private static bool IsText(List<Shape> row, int min)
    {
        if (row.Count < min) return false;
        var heights = row.Select(s => s.Height).Order().ToArray();
        var h = heights[heights.Length * 3 / 4];                    // the height of an ordinary letter
        if (h < 6) return false;
        var letters = row.Where(s => s.Height >= 0.5 * h && s.Height <= 1.6 * h).ToList();
        if (letters.Count < min || letters.Count < 0.5 * row.Count) return false;
        var width = row.Max(s => s.Right) - row.Min(s => s.Left) + 1;
        if (width < (min < MinShapes ? 2 : 3.5) * h) return false;
        // letters share a line at their feet, or at their heads when they hang down ("g"); branches do neither
        var slack = Math.Max(1.0, 0.13 * h);
        int foot = Most(letters.Select(s => s.Bottom)), head = Most(letters.Select(s => s.Top));
        if (min == MinShapes && letters.Count(s => Math.Abs(s.Bottom - foot) <= slack) < 0.5 * letters.Count) return false;
        return letters.Count(s => Math.Abs(s.Bottom - foot) <= slack || Math.Abs(s.Top - head) <= slack) >= 0.75 * letters.Count;

        int Most(IEnumerable<int> at)
        {
            var all = at.ToArray();
            return all.MaxBy(v => all.Count(o => Math.Abs(o - v) <= slack));
        }
    }

    internal static List<Shape> Shapes(GrayImage p, int level)
    {
        int w = p.Width, h = p.Height;
        var found = new List<Shape>();
        if (level is < 1 or > 255) return found;
        var seen = ArrayPool<bool>.Shared.Rent(p.Data.Length);
        Array.Clear(seen);
        var todo = new Stack<int>();
        for (var start = 0; start < p.Data.Length; start++)
        {
            var next = p.Data.AsSpan(start).IndexOfAnyInRange((byte)level, (byte)255);          // most of it is dark
            if (next < 0) break;
            start += next;
            if (seen[start]) continue;
            int left = w, right = 0, top = h, bottom = 0, area = 0;
            seen[start] = true;
            todo.Push(start);
            while (todo.TryPop(out var i))
            {
                int x = i % w, y = i / w;
                area++;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                    {
                        var n = ny * w + nx;
                        if (seen[n] || p.Data[n] < level) continue;
                        seen[n] = true;
                        todo.Push(n);
                    }
            }
            var s = new Shape(left, top, right, bottom, area);
            if (area >= 4 && s.Height is >= 3 and <= 70 && s.Width <= 6 * Math.Max(s.Height, 8)) found.Add(s);
        }
        ArrayPool<bool>.Shared.Return(seen);
        return found;
    }
}
