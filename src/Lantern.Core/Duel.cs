using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;

namespace Lantern.Core;

/// <summary>A round that is over: how long each player lasted.</summary>
public sealed record DuelRound(TimeSpan A, TimeSpan B)
{
    /// <summary>0 or 1, or null when both times look the same.</summary>
    public int? Winner => Duel.Hundredths(A) == Duel.Hundredths(B) ? null : A > B ? 0 : 1;
}

/// <summary>A 1v1 as it is passed on to the others in the lobby. Times are in milliseconds.</summary>
public sealed record DuelState
{
    [JsonPropertyName("t")] public int Turn { get; init; }
    [JsonPropertyName("r")] public bool Running { get; init; }
    /// <summary>What the running clock shows at the moment this is sent.</summary>
    [JsonPropertyName("e")] public long Elapsed { get; init; }
    [JsonPropertyName("c")] public long[] Times { get; init; } = [];
    [JsonPropertyName("d")] public bool[] Done { get; init; } = [];
    [JsonPropertyName("s")] public int[] Score { get; init; } = [];
    /// <summary>Two times for every round that is over.</summary>
    [JsonPropertyName("h")] public long[] Rounds { get; init; } = [];
    [JsonPropertyName("f")] public int FirstTo { get; init; }
    [JsonPropertyName("a")] public string NameA { get; init; } = "";
    [JsonPropertyName("b")] public string NameB { get; init; } = "";

    /// <summary>What comes from outside is only used when all of it makes sense.</summary>
    [JsonIgnore]
    public bool IsSound =>
        Turn is 0 or 1 && Time(Elapsed) && FirstTo is >= 0 and <= Duel.MostWins && NameA is not null && NameB is not null &&
        Times is { Length: 2 } && Times.All(Time) && Done is { Length: 2 } && Score is { Length: 2 } && Score.All(s => s is >= 0 and <= 99) &&
        Rounds is { Length: <= 2 * Duel.MostRounds } && Rounds.Length % 2 == 0 && Rounds.All(Time) && !(Running && Done[Turn]);

    private static bool Time(long ms) => ms >= 0 && ms <= Duel.Longest.TotalMilliseconds;
}

/// <summary>
/// The clocks of a 1v1: both players run once as survivor against the same killer, and whoever lasted longer gets the
/// round. One key does it all: start, stop (which moves on to the other player), start, stop, and on to the next round.
/// It only knows the keys that were pressed, nothing about the game.
/// </summary>
public sealed class Duel(Func<TimeSpan>? clock = null)
{
    internal static readonly TimeSpan Longest = new(0, 99, 59);
    public const int MostWins = 10, MostRounds = 30;
    private const int MostSteps = 20;

    /// <summary>When both players press the key at the end of a run, the second press must not start the next clock.</summary>
    private static readonly TimeSpan BothPressed = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly LinkedList<Moment> _before = new();
    private Moment _now = new([default, default], [false, false], [0, 0], [], 0, false, default);
    private TimeSpan? _pressedElsewhere;

    /// <summary>Everything that a key changes. Never changed itself, so going back is simply using an older one.</summary>
    private sealed record Moment(TimeSpan[] Time, bool[] Done, int[] Score, DuelRound[] Rounds, int Turn, bool Running, TimeSpan Since);

    /// <summary>Whose run it is, 0 or 1.</summary>
    public int Turn => _now.Turn;
    public bool Running => _now.Running;
    public bool Finished => _now.Done[0] && _now.Done[1];
    public int Score(int player) => _now.Score[player];
    public bool Done(int player) => _now.Done[player];
    public IReadOnlyList<DuelRound> Rounds => _now.Rounds;

    /// <summary>So many rounds win the match; 0 for playing on without an end.</summary>
    public int FirstTo { get; set; }

    /// <summary>Who has won the match, 0 or 1.</summary>
    public int? Winner => FirstTo <= 0 || Running || Score(0) == Score(1) || Math.Max(Score(0), Score(1)) < FirstTo ? null : Score(0) > Score(1) ? 0 : 1;

    public bool CanUndo => _before.Count > 0;

    public TimeSpan Time(int player)
    {
        if (!Running || player != Turn) return _now.Time[player];
        var t = _clock() - _now.Since;
        return t > Longest ? Longest : t;
    }

    /// <summary>In front of a run of the other that is over: during the second run it says when the round is won.</summary>
    public bool Ahead(int player) => _now.Done[1 - player] && Hundredths(Time(player)) > Hundredths(Time(1 - player));

    public void StartOrStop()
    {
        if (_clock() - _pressedElsewhere < BothPressed) return;
        if (Running)
        {
            var next = _now with { Time = With(_now.Time, Turn, Time(Turn)), Done = With(_now.Done, Turn, true), Running = false };
            if (next.Done[0] && next.Done[1])
            {
                var round = new DuelRound(next.Time[0], next.Time[1]);
                next = next with { Rounds = [.. next.Rounds.TakeLast(MostRounds - 1), round] };
                if (round.Winner is { } w) next = next with { Score = With(next.Score, w, Math.Min(99, next.Score[w] + 1)) };      // the same time on both: nobody's round
            }
            else next = next with { Turn = 1 - Turn };
            Go(next);
            return;
        }
        var now = Next;
        Go(now with { Time = With(now.Time, now.Turn, default), Done = With(now.Done, now.Turn, false), Since = _clock(), Running = true });      // also a run that is done again
    }

    /// <summary>The other player's turn. A clock that was started for the wrong one goes on for the other.</summary>
    public void Switch()
    {
        if (Running && _now.Done[1 - Turn]) return;                         // would lose the time of the first run
        var now = Next;
        Go(now with { Time = Running ? With(now.Time, Turn, default) : now.Time, Turn = 1 - now.Turn });
    }

    /// <summary>Both clocks to zero. The score stays.</summary>
    public void Clear() => Go(Fresh with { Score = _now.Score, Rounds = _now.Rounds });

    /// <summary>By hand, when a run was stopped too early or too late.</summary>
    public void Correct(int player, int by) => Go(_now with { Score = With(_now.Score, player, Math.Clamp(_now.Score[player] + by, 0, 99)) });

    public void ClearScore() => Go(_now with { Score = [0, 0], Rounds = [] });

    /// <summary>Takes back the last key or button. A clock that was stopped by mistake goes on as if it had never stood still.</summary>
    public void Undo()
    {
        if (_before.Last is not { } last) return;
        _before.RemoveLast();
        _now = last.Value;
    }

    /// <summary>Forgets everything, also what could be taken back.</summary>
    public void Reset() { _now = Fresh; _before.Clear(); _pressedElsewhere = null; }

    /// <summary>After a won match a new one, after a round the next one, and otherwise the round goes on.</summary>
    private Moment Next => Winner is not null ? Fresh : Finished ? Fresh with { Score = _now.Score, Rounds = _now.Rounds } : _now;

    private static Moment Fresh => new([default, default], [false, false], [0, 0], [], 0, false, default);

    private void Go(Moment next)
    {
        _before.AddLast(_now);
        if (_before.Count > MostSteps) _before.RemoveFirst();
        _now = next;
    }

    private static T[] With<T>(T[] all, int at, T value) => at == 0 ? [value, all[1]] : [all[0], value];

    // ---------------------------------------------------------------- together with others

    public DuelState State(string nameA, string nameB) => new()
    {
        Turn = Turn, Running = Running, Elapsed = Running ? Ms(Time(Turn)) : 0, Times = [.. _now.Time.Select(Ms)], Done = [.. _now.Done], Score = [.. _now.Score],
        Rounds = [.. _now.Rounds.SelectMany(r => new[] { Ms(r.A), Ms(r.B) })], FirstTo = FirstTo, NameA = nameA, NameB = nameB,
    };

    /// <summary>Another player pressed a key: from here on this is what counts.</summary>
    public void Take(DuelState s)
    {
        if (!s.IsSound) return;
        if (s.Running != Running || s.Turn != Turn) _pressedElsewhere = _clock();
        FirstTo = s.FirstTo;
        // the PC on which the clock was started measures it: news about something else must not move it by the time they took
        var goesOn = s.Running && Running && s.Turn == Turn && (Time(Turn) - Span(s.Elapsed)).Duration() < TimeSpan.FromSeconds(5);
        var next = new Moment([.. s.Times.Select(Span)], [.. s.Done], [.. s.Score], [.. s.Rounds.Chunk(2).Select(r => new DuelRound(Span(r[0]), Span(r[1])))], s.Turn, s.Running, goesOn ? _now.Since : _clock() - Span(s.Elapsed));
        // only a new name, or the same once more: nothing that could be taken back
        if (Same(State("", ""), s)) _now = next; else Go(next);
    }

    private static bool Same(DuelState a, DuelState b) =>
        a.Turn == b.Turn && a.Running == b.Running && a.Times.SequenceEqual(b.Times) && a.Done.SequenceEqual(b.Done) && a.Score.SequenceEqual(b.Score) && a.Rounds.SequenceEqual(b.Rounds);

    private static long Ms(TimeSpan t) => (long)t.TotalMilliseconds;
    private static TimeSpan Span(long ms) => TimeSpan.FromMilliseconds(ms);

    // ---------------------------------------------------------------- as text

    /// <summary>What can be read on the screen decides: two times that look the same are the same.</summary>
    internal static long Hundredths(TimeSpan t) => (long)t.TotalMilliseconds / 10;

    public static string Text(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}";

    public static string Name(string name, int player) => name.Length > 0 ? name : $"Player {player + 1}";

    /// <summary>To be pasted somewhere: the score, and below it every round.</summary>
    public string Result(string nameA, string nameB)
    {
        var text = new StringBuilder($"{Name(nameA, 0)} {Score(0)} : {Score(1)} {Name(nameB, 1)}");
        for (var i = 0; i < Rounds.Count; i++) text.Append($"\n{i + 1}.  {Text(Rounds[i].A)} - {Text(Rounds[i].B)}");
        return text.ToString();
    }
}
