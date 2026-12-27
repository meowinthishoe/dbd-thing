namespace Lantern.Core;

/// <param name="Text">Without the time.</param>
public sealed record LogLine(DateTime Time, string Text);

/// <summary>
/// What was done in Lantern in the last minutes, for a bug report. Kept in memory only. It gets the fixed names of
/// buttons, pages and maps, never what somebody typed, a name or a line of the chat.
/// </summary>
public sealed class ActionLog
{
    public static readonly TimeSpan Keeps = TimeSpan.FromMinutes(20);
    private const int Most = 500;
    private readonly List<(DateTime Time, string Text, int Times)> _lines = [];

    /// <summary>The same thing again only counts up, so that a clock key pressed all the time does not push out the rest.</summary>
    public void Add(DateTime now, string text)
    {
        lock (_lines)
        {
            if (_lines.Count > 0 && _lines[^1].Text == text) _lines[^1] = (now, text, _lines[^1].Times + 1);
            else _lines.Add((now, text, 1));
            _lines.RemoveAll(l => l.Time < now - Keeps);
            if (_lines.Count > Most) _lines.RemoveAt(0);
        }
    }

    public IReadOnlyList<LogLine> Snapshot() { lock (_lines) return [.. _lines.Select(l => new LogLine(l.Time, l.Times > 1 ? $"{l.Text} ({l.Times} times)" : l.Text))]; }
}
