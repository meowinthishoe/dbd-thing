namespace Lantern.Core;

/// <summary>
/// Notices on this PC whether there is a new line of text in the chat area, so a picture is sent only when there is
/// something new to read. Other bright things, the scene moving behind the chat, and lines that were sent already
/// (also after they moved up) do not count.
/// </summary>
public sealed class ChatWatch
{
    private const int StrokeLevel = 90;              // of the relief picture
    private const int Steady = 2;                    // looks a line has to stay where it is
    private const int Certain = 3;                   // looks in a row that must find something new: a flash of light is not a message
    private const int Remember = 8;                  // sent pictures

    private readonly List<Strokes> _before = [];
    private readonly List<Strokes> _sent = [];
    private Strokes? _now;
    private Strokes? _spare;                         // let go of: its memory serves the next look
    private GrayImage? _relief;                      // only needed during a look
    private int _new;
    private readonly Lock _lock = new();             // looks happen beside the window's thread, which may start over meanwhile

    public bool HasText { get; private set; }

    /// <summary>The row below the last line that was sent before: only what follows is worth sending.</summary>
    public int NewFrom { get; private set; }

    /// <summary>
    /// Everything below that row was written since. False when a line there may be an old one that only looks different,
    /// because something bright moves behind it: then what it says must decide.
    /// </summary>
    public bool OnlyNew { get; private set; }

    /// <param name="rows">Only lines above this row count. The picture stays whole, so another height does not make everything new.</param>
    /// <returns>True once a line that was not sent yet stands still.</returns>
    public bool Look(GrayImage gray, int rows = int.MaxValue)
    {
        lock (_lock)
        {
            if (_now is not null && (_now.Width != gray.Width || _now.Height != gray.Height)) Reset();
            var relief = _relief = gray.Relief(10, 2.0, into: _relief);
            _now = new Strokes(relief, StrokeLevel, _spare);
            _spare = null;
            OnlyNew = false;
            var lines = TextLines.Find(relief, StrokeLevel).Where(l => l.Bottom < rows && _before.Count >= Steady && _before.All(b => b.Has(_now, l, 0))).ToList();
            _now.Lines = lines;
            _before.Add(_now);
            if (_before.Count > Steady)
            {
                if (!_sent.Contains(_before[0])) _spare = _before[0];
                _before.RemoveAt(0);
            }
            HasText = lines.Count > 0;
            var unknown = lines;
            foreach (var s in _sent.AsEnumerable().Reverse())
            {
                var missing = s.Missing(_now, lines);
                if (missing.Count < unknown.Count) unknown = missing;
                if (unknown.Count == 0) break;
            }
            _new = unknown.Count > 0 ? _new + 1 : 0;
            if (_new == 0) return false;
            var first = unknown.Min(l => l.Top);
            var known = lines.Except(unknown).ToList();
            var above = known.Where(l => l.Bottom < first).ToList();
            NewFrom = above.Select(l => l.Bottom + 1).DefaultIfEmpty(0).Max();
            // a new line pushes the others up or stands where nothing was; most of them, because those can be disturbed, too
            OnlyNew = above.Count > 0 && above.Count == known.Count && !_sent.Any(s =>
                unknown.Any(l => s.Lines.Any(o => o.Top <= l.Bottom && o.Bottom >= l.Top)) && 2 * above.Count(l => s.Has(_now, l, 0)) > above.Count);
            return _new >= Certain;
        }
    }

    /// <summary>The picture of the last look goes out: what is in it is not new any more.</summary>
    public void MarkSent()
    {
        lock (_lock)
        {
            if (_now is null) return;
            _new = 0;
            _sent.Add(_now);
            if (_sent.Count > Remember) _sent.RemoveAt(0);
        }
    }

    /// <summary>That picture was not read after all; look at the same text again.</summary>
    public void TakeBack() { lock (_lock) if (_sent.Count > 0) _sent.RemoveAt(_sent.Count - 1); }

    public void Reset()
    {
        lock (_lock)
        {
            _before.Clear();
            _sent.Clear();
            _new = 0;
            _now = _spare = null;
            _relief = null;
            HasText = OnlyNew = false;
        }
    }

    /// <summary>Which pixels are bright, and the same one pixel wider on all sides.</summary>
    private sealed class Strokes
    {
        private const byte On = 1, Wide = 2;
        private readonly byte[] _map;

        public int Width { get; }
        public int Height { get; }

        /// <summary>The lines of text that stood still in it.</summary>
        public IReadOnlyList<TextLine> Lines { get; set; } = [];

        /// <param name="old">One that is not needed any more: its memory is used again.</param>
        public Strokes(GrayImage relief, int level, Strokes? old)
        {
            (Width, Height) = (relief.Width, relief.Height);
            if (old?._map.Length == relief.Data.Length) Array.Clear(_map = old._map); else _map = new byte[relief.Data.Length];
            for (var y = 0; y < Height; y++)
            {
                var row = relief.Data.AsSpan(y * Width, Width);
                for (var x = 0; x < Width; x++)
                {
                    var next = row[x..].IndexOfAnyInRange((byte)level, (byte)255);          // most of it is dark
                    if (next < 0) break;
                    x += next;
                    _map[y * Width + x] |= On;
                    int from = Math.Max(0, x - 1), to = Math.Min(Width - 1, x + 1);
                    for (var ny = Math.Max(0, y - 1); ny <= Math.Min(Height - 1, y + 1); ny++)
                        for (var nx = from; nx <= to; nx++) _map[ny * Width + nx] |= Wide;
                }
            }
        }

        /// <summary>The lines that are not here, at any height. Two alike need two here: "gg" can be written twice.</summary>
        public List<TextLine> Missing(Strokes other, IReadOnlyList<TextLine> lines)
        {
            var missing = new List<TextLine>();
            var taken = new List<(int Top, int Bottom, int Left, int Right)>();
            foreach (var l in lines)
            {
                var found = false;
                for (var step = 0; step <= 2 * Height && !found; step++)
                {
                    var up = step % 2 == 0 ? step / 2 : -(step + 1) / 2;         // where it was first, then further and further away
                    int top = l.Top + up, bottom = l.Bottom + up;
                    if (top < 0 || bottom >= Height || taken.Any(t => top <= t.Bottom && bottom >= t.Top && l.Left <= t.Right && l.Right >= t.Left)) continue;
                    if (!Has(other, l, up)) continue;
                    taken.Add((top, bottom, l.Left, l.Right));
                    found = true;
                }
                if (!found) missing.Add(l);
            }
            return missing;
        }

        /// <summary>The line of the other picture is here too, moved by some rows.</summary>
        public bool Has(Strokes other, TextLine l, int up)
        {
            int height = l.Bottom - l.Top + 1, wide = Math.Max(5, height * 2 / 3), parts = (l.Right - l.Left) / wide + 1;
            var part = new (int There, int Both, int Here, int Back)[parts];      // about a letter each
            for (var x = l.Left; x <= l.Right; x++)
            {
                ref var p = ref part[(x - l.Left) / wide];
                for (var y = l.Top; y <= l.Bottom; y++)
                {
                    int a = y * Width + x, b = (y + up) * Width + x;
                    int theirs = other._map[a], ours = _map[b];
                    if ((theirs & On) != 0) { p.There++; if ((ours & Wide) != 0) p.Both++; }
                    if ((ours & On) != 0) { p.Here++; if ((theirs & Wide) != 0) p.Back++; }
                }
                // most heights are wrong and show it early
                if ((x - l.Left) % wide == wide - 1 && p.Both < 0.35 * p.There && p.There > height) return false;
            }
            int there = part.Sum(p => p.There), here = part.Sum(p => p.Here);
            if (there == 0 || part.Sum(p => p.Both) < 0.88 * there || part.Sum(p => p.Back) < 0.75 * here) return false;
            // one other letter makes another message
            if (part.Any(p => p.There > height && p.Both < 0.72 * p.There || p.Here > height && p.Back < 0.5 * p.Here)) return false;

            // "Ana: gg" is not the start of "Ana: gg wp": what follows must be the same, too
            int more = 0, end = Math.Min(Width - 1, l.Right + 2 * height);
            for (var y = l.Top; y <= l.Bottom; y++)
                for (var x = l.Right + 2; x <= end; x++)
                    if ((_map[(y + up) * Width + x] & On) != 0 && (other._map[y * Width + x] & Wide) == 0) more++;
            return more < 0.12 * height * 2 * height;
        }
    }
}

/// <summary>Keeps requests inside the service's free limits: a pause between two, a cap per day, waits after errors.</summary>
public sealed class RequestBudget(TimeSpan minGap, int perDay)
{
    private DateTime _next = DateTime.MinValue, _quiet = DateTime.MinValue;
    private int _empty, _failed;

    public DateOnly Day { get; private set; }
    public int Used { get; private set; }
    public int PerDay { get; set; } = perDay;

    public void Restore(DateOnly day, int used) => (Day, Used) = (day, Math.Max(0, used));

    public bool MaySend(DateTime now)
    {
        Roll(now);
        return Used < PerDay && Wait(now) == TimeSpan.Zero;
    }

    public bool DayIsUsedUp(DateTime now) { Roll(now); return Used >= PerDay; }

    public void Sent(DateTime now) { Roll(now); Used++; _next = now + minGap; }

    /// <summary>
    /// Nothing new in the picture: wait longer each time. Never for long, because only a new line of text gets this far,
    /// and the next one may be a real message that is gone when the lobby is.
    /// </summary>
    public void Answered(DateTime now, bool anyNew)
    {
        _failed = 0;
        _empty = anyNew ? 0 : Math.Min(_empty + 1, 3);
        _quiet = now + TimeSpan.FromSeconds(10 * _empty);
    }

    /// <summary>How long until the next picture may go out, apart from the cap per day.</summary>
    public TimeSpan Wait(DateTime now)
    {
        var until = _next > _quiet ? _next : _quiet;
        return until > now ? until - now : TimeSpan.Zero;
    }

    /// <summary>Another screen: what was empty before says nothing about it.</summary>
    public void NewScreen() { _empty = 0; _quiet = DateTime.MinValue; }

    /// <summary>Not answered: as long as the service says, and longer each time.</summary>
    public void Refused(DateTime now, TimeSpan? retryAfter)
    {
        _failed = Math.Min(_failed + 1, 6);
        var wait = Math.Max(Math.Clamp(retryAfter?.TotalSeconds ?? 30, 5, 3600), Math.Min(600, 15 * Math.Pow(2, _failed - 1)));
        var until = now + TimeSpan.FromSeconds(wait);
        if (until > _next) _next = until;
    }

    private void Roll(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        if (Day != today) (Day, Used) = (today, 0);
    }
}
