namespace Lantern.Core;

/// <summary>
/// Notices on this PC whether the text in the chat area changed, so a picture is sent only when there is
/// something new to read. The lobby moving behind the chat does not count: only thin bright strokes do.
/// </summary>
public sealed class ChatWatch
{
    private const int Cell = 8;
    private const int StrokeLevel = 90;              // of the relief picture
    private const double MinText = 0.002, MaxText = 0.35;

    private bool[]? _sent;
    private bool[]? _last;
    private int _w, _h;

    /// <returns>True once new text has settled (two looks alike) and differs from the last text sent.</returns>
    public bool Look(GrayImage gray)
    {
        var strokes = gray.Relief(10, 2.0);
        var now = Cells(strokes, out var share);
        if (gray.Width != _w || gray.Height != _h) { (_w, _h) = (gray.Width, gray.Height); _sent = _last = null; }
        var settled = _last is not null && Difference(_last, now) < 0.06;
        _last = now;
        HasText = share is > MinText and < MaxText;
        if (!HasText || !settled) return false;
        return _sent is null || Difference(_sent, now) > 0.08;
    }

    public bool HasText { get; private set; }

    public void MarkSent() => _sent = _last;

    public void Reset() => _sent = _last = null;

    private static bool[] Cells(GrayImage strokes, out double share)
    {
        int cw = Math.Max(1, strokes.Width / Cell), ch = Math.Max(1, strokes.Height / Cell);
        var cells = new bool[cw * ch];
        long total = 0;
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                var n = 0;
                for (var y = cy * Cell; y < Math.Min((cy + 1) * Cell, strokes.Height); y++)
                    for (var x = cx * Cell; x < Math.Min((cx + 1) * Cell, strokes.Width); x++)
                        if (strokes.Data[y * strokes.Width + x] >= StrokeLevel) n++;
                total += n;
                cells[cy * cw + cx] = n >= 6;
            }
        share = (double)total / strokes.Data.Length;
        return cells;
    }

    /// <summary>Changed cells relative to the cells that carry text in either picture.</summary>
    private static double Difference(bool[] a, bool[] b)
    {
        if (a.Length != b.Length) return 1;
        int changed = 0, used = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] || b[i]) used++;
            if (a[i] != b[i]) changed++;
        }
        return used == 0 ? 0 : (double)changed / used;
    }
}

/// <summary>Keeps requests inside the service's free limits: a pause between two, a cap per day, waits after errors.</summary>
public sealed class RequestBudget(TimeSpan minGap, int perDay)
{
    private DateTime _next = DateTime.MinValue;
    private int _empty;

    public DateOnly Day { get; private set; }
    public int Used { get; private set; }
    public int PerDay { get; set; } = perDay;

    public void Restore(DateOnly day, int used) => (Day, Used) = (day, Math.Max(0, used));

    public bool MaySend(DateTime now)
    {
        Roll(now);
        return Used < PerDay && now >= _next;
    }

    public bool DayIsUsedUp(DateTime now) { Roll(now); return Used >= PerDay; }

    public void Sent(DateTime now) { Roll(now); Used++; _next = now + minGap; }

    /// <summary>Pictures without any message in them: wait longer each time (15 s up to 5 min).</summary>
    public void Answered(DateTime now, bool anyMessage)
    {
        _empty = anyMessage ? 0 : Math.Min(_empty + 1, 6);
        if (_empty > 0) WaitUntil(now + TimeSpan.FromSeconds(Math.Min(300, 15 * Math.Pow(2, _empty - 1))));
    }

    public void Refused(DateTime now, TimeSpan? retryAfter) =>
        WaitUntil(now + TimeSpan.FromSeconds(Math.Clamp(retryAfter?.TotalSeconds ?? 30, 5, 3600)));

    private void WaitUntil(DateTime t) { if (t > _next) _next = t; }

    private void Roll(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        if (Day != today) (Day, Used) = (today, 0);
    }
}
