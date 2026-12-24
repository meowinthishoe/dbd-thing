using System.Diagnostics;

namespace Lantern.Core;

/// <summary>One of the countdowns: a name, how long it takes, and its key.</summary>
public sealed class TimerSetup
{
    public const int Shortest = 1, Longest = 600;

    public string Name { get; set; } = "";
    public int Seconds { get; set; } = 60;
    public string Keys { get; set; } = "";
}

/// <summary>
/// Countdowns the player starts with a key: once to start, once more to stop. Like the clocks of a 1v1 they only know the
/// keys that were pressed, nothing about the game.
/// </summary>
public sealed class Timers(Func<TimeSpan>? clock = null)
{
    public const int Count = 3;

    /// <summary>So long a timer that has run out stays, to be noticed.</summary>
    public static readonly TimeSpan Lingers = TimeSpan.FromSeconds(3);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly TimeSpan?[] _ends = new TimeSpan?[Count];

    public void StartOrStop(int timer, int seconds) =>
        _ends[timer] = Left(timer) > TimeSpan.Zero ? null : _clock() + TimeSpan.FromSeconds(Math.Clamp(seconds, TimerSetup.Shortest, TimerSetup.Longest));

    public void Clear() => Array.Clear(_ends);

    /// <summary>What is left; zero for a moment when it has run out; null when there is nothing to show.</summary>
    public TimeSpan? Left(int timer)
    {
        if (_ends[timer] is not { } end) return null;
        var left = end - _clock();
        if (left > TimeSpan.Zero) return left;
        return -left < Lingers ? TimeSpan.Zero : null;
    }

    public bool Any => Enumerable.Range(0, Count).Any(t => Left(t) is not null);

    /// <summary>Whole seconds, so that it says 60 at the start and 0 only at the end.</summary>
    public static string Text(TimeSpan left)
    {
        var s = (int)Math.Ceiling(left.TotalSeconds);
        return s < 60 ? $"{s}" : $"{s / 60}:{s % 60:00}";
    }
}
