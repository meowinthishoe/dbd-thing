using System.Diagnostics;

namespace Lantern.Core;

/// <summary>One of the countdowns: a name, how long it takes, and its key.</summary>
public sealed class TimerSetup
{
    public const int Shortest = 1, Longest = 3600;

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
    public const int Fewest = 3, Most = 12;

    /// <summary>So long a timer that has run out stays, to be noticed.</summary>
    public static readonly TimeSpan Lingers = TimeSpan.FromSeconds(3);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly TimeSpan?[] _ends = new TimeSpan?[Most];
    private readonly bool[] _told = new bool[Most];

    public void StartOrStop(int timer, int seconds)
    {
        _told[timer] = false;
        _ends[timer] = Left(timer) > TimeSpan.Zero ? null : _clock() + TimeSpan.FromSeconds(Math.Clamp(seconds, TimerSetup.Shortest, TimerSetup.Longest));
    }

    public void Clear() => Array.Clear(_ends);

    /// <summary>One was taken out of the list: those behind it move up.</summary>
    public void Remove(int timer)
    {
        for (var i = timer; i < Most; i++) (_ends[i], _told[i]) = i + 1 < Most ? (_ends[i + 1], _told[i + 1]) : (null, false);
    }

    /// <summary>So many fit on the screen. With more timers than that only those that run are shown, one after the other.</summary>
    public const int Rows = 6;

    /// <summary>Which timer is in which row; null for a free one.</summary>
    public IReadOnlyList<int?> InRows(int count) => count <= Rows ? [.. Enumerable.Range(0, count).Select(i => (int?)i)]
        : [.. Enumerable.Range(0, count).Where(i => Left(i) is not null).Take(Rows).Select(i => (int?)i).Concat(Enumerable.Repeat((int?)null, Rows)).Take(Rows)];

    /// <summary>Whether one has run out since this was asked last. One that was stopped has not.</summary>
    public bool RanOut()
    {
        var any = false;
        for (var i = 0; i < Most; i++)
            if (!_told[i] && _ends[i] is { } end && end <= _clock()) any = _told[i] = true;
        return any;
    }

    /// <summary>What is left; zero for a moment when it has run out; null when there is nothing to show.</summary>
    public TimeSpan? Left(int timer)
    {
        if (_ends[timer] is not { } end) return null;
        var left = end - _clock();
        if (left > TimeSpan.Zero) return left;
        return -left < Lingers ? TimeSpan.Zero : null;
    }

    public bool Any => Enumerable.Range(0, Most).Any(t => Left(t) is not null);

    /// <summary>Whole seconds, so that it says 60 at the start and 0 only at the end.</summary>
    public static string Text(TimeSpan left)
    {
        var s = (int)Math.Ceiling(left.TotalSeconds);
        return s < 60 ? $"{s}" : $"{s / 60}:{s % 60:00}";
    }
}

/// <summary>Sounds: two soft tones when a timer has run out, and one for each step of a countdown. They are made here, so there is no file to carry or to miss.</summary>
public static class Chime
{
    private const int Rate = 22050;
    private const double Loud = 0.16;                      // of what is possible: to be noticed beside the game, not to startle

    public static byte[] Wav() => Make(0.45, (0, 660), (0.13, 880));

    /// <summary>3, 2, 1, and a higher one when it starts.</summary>
    public static byte[] Beep(bool go) => go ? Make(0.4, (0, 1175)) : Make(0.16, (0, 587));

    /// <summary>A complete WAV file, 16 bit, one channel.</summary>
    private static byte[] Make(double seconds, params (double From, double Pitch)[] tones)
    {
        var samples = new short[(int)(Rate * seconds)];
        foreach (var (from, pitch) in tones) Add(from, pitch);
        var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return file.ToArray();

        void Add(double from, double pitch)
        {
            for (var i = (int)(from * Rate); i < samples.Length; i++)
            {
                var t = (double)i / Rate - from;
                var end = Math.Min(1, (samples.Length - i) / (0.03 * Rate));            // no click where it starts or stops
                samples[i] += (short)(short.MaxValue * Loud * Math.Min(1, t / 0.008) * Math.Exp(-9 * t) * end * Math.Sin(2 * Math.PI * pitch * t));
            }
        }
    }
}
