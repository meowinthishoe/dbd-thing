namespace Lantern.Core;

/// <summary>
/// Finds the bar at the bottom of the chat where the player types ("Enter text..."). Where it is, there is a chat: other
/// screens have none. What is on it, the hint or an unfinished message, is not chat. Known by its shape, not its words:
/// a speech bubble on a strip that is darker than what is above it.
/// </summary>
public sealed class InputBar
{
    private const int StrokeLevel = 90;              // of the relief picture, as in ChatWatch
    private const int Patience = 6;                  // looks without a sign of the bar until its place is forgotten

    private (int Width, int Height, int Top, int From, int To)? _bar;
    private int _missed;
    private readonly Lock _lock = new();
    private GrayImage? _gray, _relief;               // only needed during a look; kept so that not every look asks for new memory

    /// <summary>The part of the screen to look for it: the marked chat, a little to the left, and what is below.</summary>
    public static PixelRect Around(PixelRect chat, PixelRect game)
    {
        int left = Math.Max(game.X, chat.X - game.Height * 3 / 100), bottom = Math.Min(game.Bottom, chat.Bottom + game.Height * 15 / 100);
        return new PixelRect(left, chat.Y, chat.Right - left, bottom - chat.Y);
    }

    /// <param name="lowest">It is not looked for above this row.</param>
    /// <returns>The row where the bar begins; null when it is not on the screen right now.</returns>
    public int? Top(ReadOnlySpan<byte> bgra, int width, int height, int stride, int lowest)
    {
        lock (_lock)
        {
            if (_bar is { } b && (b.Width != width || b.Height != height)) _bar = null;
            if (Find(bgra, width, height, stride, lowest) is { } found)
            {
                // the same bar over another scene can seem a row or two higher
                if (_bar is not { } old || Math.Abs(old.Top - found.Top) > 4) _bar = (width, height, found.Top, found.From, found.To);
                _missed = 0;
            }
            // the bubble may be missing while somebody types, or for a moment in front of something bright
            else if (_bar is { } known)
            {
                _missed = IsEdge(bgra, stride, known.Top, known.From, known.To) ? 0 : _missed + 1;
                if (_missed >= Patience) _bar = null;
            }
            return _missed == 0 ? _bar?.Top : null;
        }
    }

    public void Reset() { lock (_lock) (_bar, _missed, _gray, _relief) = (null, 0, null, null); }

    private (int Top, int From, int To)? Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, int lowest)
    {
        _gray = GrayImage.FromBgraMin(bgra, width, height, stride, _gray);
        foreach (var radius in new[] { 10, 22 })                    // the lines are thicker on a 4K screen
        {
            _relief = _gray.Relief(radius, 2.0, into: _relief);
            if (Find(bgra, stride, _relief, lowest) is { } found) return found;
        }
        return null;
    }

    private static (int Top, int From, int To)? Find(ReadOnlySpan<byte> bgra, int stride, GrayImage relief, int lowest)
    {
        var width = relief.Width;
        foreach (var s in TextLines.Shapes(relief, StrokeLevel))
        {
            if (!IsBubble(relief, s) || s.Top < lowest) continue;
            int from = Math.Max(0, s.Left - s.Height / 4), to = Math.Min(width - 1, s.Left + 8 * s.Height);
            if (to - from < 4 * s.Height) continue;
            for (var y = s.Top - s.Height / 6; y >= Math.Max(2 * s.Height, s.Top - s.Height); y--)
                if (IsEdge(bgra, stride, y, from, to)) return (Topmost(bgra, stride, y, from, to), from, to);
        }
        return null;
    }

    /// <summary>The edge is seen over a few rows; the border belongs to the bar.</summary>
    private static int Topmost(ReadOnlySpan<byte> bgra, int stride, int y, int from, int to)
    {
        for (var i = 0; i < 4 && y > 6 && IsEdge(bgra, stride, y - 1, from, to); i++) y--;
        return y;
    }

    /// <summary>A ring wider than high with nothing in its middle.</summary>
    private static bool IsBubble(GrayImage relief, TextLines.Shape s)
    {
        if (s.Height < 10 || s.Width < 1.1 * s.Height || s.Width > 1.8 * s.Height || s.Area > 0.6 * s.Width * s.Height) return false;
        bool On(int x, int y) => relief.Data[y * relief.Width + x] >= StrokeLevel;
        int cx = (s.Left + s.Right) / 2, cy = s.Top + s.Height * 2 / 5;                 // the tail hangs down
        for (var y = cy - s.Height / 7; y <= cy + s.Height / 7; y++)
            for (var x = cx - s.Width / 5; x <= cx + s.Width / 5; x++) if (On(x, y)) return false;
        int left = 0, right = 0, up = 0, down = 0;
        for (var x = s.Left; x < cx; x++) if (On(x, cy)) left++;
        for (var x = cx; x <= s.Right; x++) if (On(x, cy)) right++;
        for (var y = s.Top; y < cy; y++) if (On(cx, y)) up++;
        for (var y = cy; y <= s.Bottom; y++) if (On(cx, y)) down++;
        return left > 0 && right > 0 && up > 0 && down > 0;
    }

    /// <summary>Along nearly the whole row it is darker below than above.</summary>
    private static bool IsEdge(ReadOnlySpan<byte> bgra, int stride, int y, int from, int to)
    {
        const int Rows = 4;
        var height = bgra.Length / stride;
        if (y < Rows + 1 || y + Rows >= height) return false;
        var darker = 0;
        for (var x = from; x <= to; x++)
        {
            int above = 0, below = 0;
            for (var i = 1; i <= Rows; i++) { above += Light(bgra, (y - 1 - i) * stride + 4 * x); below += Light(bgra, (y + i) * stride + 4 * x); }
            if (below + 2 * Rows <= 0.88 * above) darker++;
        }
        return darker >= 0.75 * (to - from + 1);
    }

    private static int Light(ReadOnlySpan<byte> bgra, int at) => bgra[at] + bgra[at + 1] + bgra[at + 2];
}
