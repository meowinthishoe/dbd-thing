using System.Diagnostics;

namespace Lantern.Core;

/// <summary>
/// The clocks of a 1v1: both players run once as survivor against the same killer, and whoever lasted longer gets the
/// round. One key does it all: start, stop (which moves on to the other player), start, stop, and on to the next round.
/// It only knows the keys that were pressed, nothing about the game.
/// </summary>
public sealed class Duel(Func<TimeSpan>? clock = null)
{
    private static readonly TimeSpan Longest = new(0, 99, 59);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly TimeSpan[] _time = new TimeSpan[2];
    private readonly bool[] _done = new bool[2];
    private readonly int[] _score = new int[2];
    private TimeSpan _since;

    /// <summary>Whose run it is, 0 or 1.</summary>
    public int Turn { get; private set; }
    public bool Running { get; private set; }
    public bool Finished => _done[0] && _done[1];
    public int Score(int player) => _score[player];
    public bool Done(int player) => _done[player];

    public TimeSpan Time(int player)
    {
        if (!Running || player != Turn) return _time[player];
        var t = _clock() - _since;
        return t > Longest ? Longest : t;
    }

    /// <summary>In front of a run of the other that is over: during the second run it says when the round is won.</summary>
    public bool Ahead(int player) => _done[1 - player] && Shown(player) > Shown(1 - player);

    public void StartOrStop()
    {
        if (Running)
        {
            _time[Turn] = Time(Turn);
            _done[Turn] = true;
            Running = false;
            if (!Finished) { Turn = 1 - Turn; return; }
            for (var p = 0; p < 2; p++) if (Ahead(p)) _score[p]++;         // the same time on both: nobody's round
            return;
        }
        if (Finished) Clear();
        _time[Turn] = default;                                              // also a run that is done again
        _done[Turn] = false;
        _since = _clock();
        Running = true;
    }

    /// <summary>The other player's turn. A clock that was started for the wrong one goes on for the other.</summary>
    public void Switch()
    {
        if (Running && _done[1 - Turn]) return;                             // would lose the time of the first run
        if (Finished) Clear();
        if (Running) _time[Turn] = default;
        Turn = 1 - Turn;
    }

    /// <summary>Both clocks to zero. The score stays.</summary>
    public void Clear()
    {
        Running = false;
        Turn = 0;
        Array.Clear(_time);
        Array.Clear(_done);
    }

    /// <summary>By hand, when a run was stopped too early or too late.</summary>
    public void Correct(int player, int by) => _score[player] = Math.Clamp(_score[player] + by, 0, 99);

    public void ClearScore() => Array.Clear(_score);

    /// <summary>What can be read on the screen decides: two times that look the same are the same.</summary>
    private long Shown(int player) => (long)Time(player).TotalMilliseconds / 10;

    public static string Text(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}";
}
