using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;

namespace Lantern.Core;

/// <summary>A round that is over: how long each player lasted, and who they were when more than two take turns.</summary>
public sealed record DuelRound(TimeSpan A, TimeSpan B, int PlayerA = 0, int PlayerB = 1)
{
    /// <summary>0 or 1 for the side, or null when both times look the same.</summary>
    public int? Winner => Duel.Hundredths(A) == Duel.Hundredths(B) ? null : A > B ? 0 : 1;
}

/// <summary>A 1v1 as it is passed on to the others in the lobby. Times are in milliseconds.</summary>
public sealed record DuelState
{
    [JsonPropertyName("t")] public int Turn { get; init; }
    [JsonPropertyName("r")] public bool Running { get; init; }
    /// <summary>What the running clock shows at the moment this is sent; below zero while it is still counted down.</summary>
    [JsonPropertyName("e")] public long Elapsed { get; init; }
    [JsonPropertyName("c")] public long[] Times { get; init; } = [];
    [JsonPropertyName("d")] public bool[] Done { get; init; } = [];
    [JsonPropertyName("s")] public int[] Score { get; init; } = [];
    /// <summary>Two times for every round that is over.</summary>
    [JsonPropertyName("h")] public long[] Rounds { get; init; } = [];
    [JsonPropertyName("f")] public int FirstTo { get; init; }
    [JsonPropertyName("a")] public string NameA { get; init; } = "";
    [JsonPropertyName("b")] public string NameB { get; init; } = "";

    // Only when three or four take turns. The score and names above are then those of the two who play, which is all that
    // versions before 0.17 know of.
    /// <summary>All players, in the order in which they were entered.</summary>
    [JsonPropertyName("g")] public string[]? Names { get; init; }
    /// <summary>Who plays, two of them, and behind them who waits.</summary>
    [JsonPropertyName("q")] public int[]? Order { get; init; }
    [JsonPropertyName("w")] public int[]? Wins { get; init; }
    /// <summary>Two players for every round that is over.</summary>
    [JsonPropertyName("i")] public int[]? Who { get; init; }

    /// <summary>What comes from outside is only used when all of it makes sense.</summary>
    [JsonIgnore]
    public bool IsSound =>
        Turn is 0 or 1 && (Time(Elapsed) || Running && Elapsed < 0 && Elapsed >= -Duel.CountFrom.TotalMilliseconds) && FirstTo is >= 0 and <= Duel.MostWins && NameA is not null && NameB is not null &&
        Times is { Length: 2 } && Times.All(Time) && Done is { Length: 2 } && Score is { Length: 2 } && Score.All(s => s is >= 0 and <= 99) &&
        Rounds is { Length: <= 2 * Duel.MostRounds } && Rounds.Length % 2 == 0 && Rounds.All(Time) && !(Running && Done[Turn]) && GroupIsSound;

    private bool GroupIsSound => Order is null || Order.Length is > 2 and <= Duel.MostPlayers && Order.Order().SequenceEqual(Enumerable.Range(0, Order.Length)) &&
        Names is not null && Names.Length == Order.Length && Names.All(n => n is not null) && Wins is not null && Wins.Length == Order.Length && Wins.All(w => w is >= 0 and <= 99) &&
        Who is not null && Who.Length == Rounds.Length && Who.All(p => p >= 0 && p < Order.Length);

    private static bool Time(long ms) => ms >= 0 && ms <= Duel.Longest.TotalMilliseconds;
}

/// <summary>
/// The clocks of a 1v1: both players run once as survivor against the same killer, and whoever lasted longer gets the
/// round. One key does it all: start, stop (which moves on to the other player), start, stop, and on to the next round.
/// With three or four players the winner of a round stays, and the next in line takes the place of the other.
/// It only knows the keys that were pressed, nothing about the game.
/// </summary>
public sealed class Duel(Func<TimeSpan>? clock = null)
{
    internal static readonly TimeSpan Longest = new(0, 99, 59);
    /// <summary>So long before a clock starts, when that is wanted.</summary>
    public static readonly TimeSpan CountFrom = TimeSpan.FromSeconds(3);
    public const int MostWins = 10, MostRounds = 30, MostPlayers = 4;
    private const int MostSteps = 20;

    /// <summary>When both players press the key at the end of a run, the second press must not start the next clock.</summary>
    private static readonly TimeSpan BothPressed = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly LinkedList<Moment> _before = new();
    private Moment _now = Fresh(2);
    private TimeSpan? _pressedElsewhere;

    /// <summary>Everything that a key changes. Never changed itself, so going back is simply using an older one.</summary>
    /// <param name="Score">Of all players, while the times are those of the two sides.</param>
    /// <param name="Order">The players on the two sides, and then the ones who wait.</param>
    private sealed record Moment(TimeSpan[] Time, bool[] Done, int[] Score, DuelRound[] Rounds, int[] Order, int Turn, bool Running, TimeSpan Since);

    public int Players => _now.Order.Length;
    /// <summary>Which player is on this side, 0 or 1.</summary>
    public int On(int side) => _now.Order[side];
    /// <summary>Who waits, the next one first.</summary>
    public IReadOnlyList<int> Waiting => _now.Order[2..];
    /// <summary>Who comes in with the next round, and for whom; null when the same two play on.</summary>
    public (int In, int Out)? Change => Finished && Turned(_now) is var next && !next.SequenceEqual(_now.Order) ? (_now.Order[2], next[^1]) : null;
    public int ScoreOf(int player) => _now.Score[player];

    /// <summary>Whose run it is, 0 or 1.</summary>
    public int Turn => _now.Turn;
    public bool Running => _now.Running;
    public bool Finished => _now.Done[0] && _now.Done[1];
    public int Score(int side) => _now.Score[On(side)];
    public bool Done(int player) => _now.Done[player];
    public IReadOnlyList<DuelRound> Rounds => _now.Rounds;

    /// <summary>So many rounds win the match; 0 for playing on without an end.</summary>
    public int FirstTo { get; set; }

    /// <summary>Who has won the match, 0 or 1.</summary>
    public int? Winner => FirstTo <= 0 || Running || Score(0) == Score(1) || Math.Max(Score(0), Score(1)) < FirstTo ? null : Score(0) > Score(1) ? 0 : 1;

    /// <summary>3, 2, 1 before a clock starts.</summary>
    public bool CountDown { get; set; }

    /// <summary>The number to show before the clock starts; 0 when nothing is counted down.</summary>
    public int Count => Running && Elapsed < TimeSpan.Zero ? (int)Math.Ceiling(-Elapsed.TotalSeconds) : 0;

    private TimeSpan Elapsed => _clock() - _now.Since;

    public bool CanUndo => _before.Count > 0;

    public TimeSpan Time(int player)
    {
        if (!Running || player != Turn) return _now.Time[player];
        var t = Elapsed;
        return t > Longest ? Longest : t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }

    /// <summary>In front of a run of the other that is over: during the second run it says when the round is won.</summary>
    public bool Ahead(int player) => _now.Done[1 - player] && Hundredths(Time(player)) > Hundredths(Time(1 - player));

    /// <summary>So long before the time of the other is reached the clock turns amber, and in the last ten seconds red.</summary>
    public static readonly TimeSpan Near = TimeSpan.FromSeconds(30), VeryNear = TimeSpan.FromSeconds(10);

    /// <summary>What is missing to win the round; null when this is not the second run, or it is won.</summary>
    public TimeSpan? Missing(int player) => Running && Turn == player && _now.Done[1 - player] && Count == 0 && !Ahead(player) ? _now.Time[1 - player] - Time(player) : null;

    public void StartOrStop()
    {
        if (_clock() - _pressedElsewhere < BothPressed) return;
        if (Count > 0)                                                      // the run has not begun: as if the key had never been pressed
        {
            if (_before.Last is { Value.Running: false }) Undo(); else _now = _now with { Running = false };
            return;
        }
        if (Running)
        {
            var next = _now with { Time = With(_now.Time, Turn, Time(Turn)), Done = With(_now.Done, Turn, true), Running = false };
            if (next.Done[0] && next.Done[1])
            {
                var round = new DuelRound(next.Time[0], next.Time[1], On(0), On(1));
                next = next with { Rounds = [.. next.Rounds.TakeLast(MostRounds - 1), round] };
                if (round.Winner is { } w) next = next with { Score = With(next.Score, On(w), Math.Min(99, next.Score[On(w)] + 1)) };      // the same time on both: nobody's round
            }
            else next = next with { Turn = 1 - Turn };
            Go(next);
            return;
        }
        var now = Next;
        Go(now with { Time = With(now.Time, now.Turn, default), Done = With(now.Done, now.Turn, false), Since = _clock() + (CountDown ? CountFrom : TimeSpan.Zero), Running = true });      // also a run that is done again
    }

    /// <summary>The other player's turn. A clock that was started for the wrong one goes on for the other.</summary>
    public void Switch()
    {
        if (Running && _now.Done[1 - Turn]) return;                         // would lose the time of the first run
        var now = Next;
        Go(now with { Time = Running ? With(now.Time, Turn, default) : now.Time, Turn = 1 - now.Turn });
    }

    /// <summary>Both clocks to zero. The score stays.</summary>
    public void Clear() => Go(Again(_now));

    /// <summary>By hand, when a run was stopped too early or too late.</summary>
    public void Correct(int player, int by) { if (player < Players) Go(_now with { Score = With(_now.Score, player, Math.Clamp(_now.Score[player] + by, 0, 99)) }); }

    public void ClearScore() => Go(_now with { Score = new int[Players], Rounds = [] });

    /// <summary>
    /// How many take turns. Who stays keeps the score; the clocks start over when somebody who plays is gone. What was
    /// before cannot be taken back, or it would bring back somebody who is not there.
    /// </summary>
    public void SetPlayers(int count)
    {
        count = Math.Clamp(count, 2, MostPlayers);
        if (count == Players) return;
        var order = _now.Order.Where(p => p < count).Concat(Enumerable.Range(Players, Math.Max(0, count - Players))).ToArray();
        if (count == 2) order = [0, 1];
        var next = order[0] == On(0) && order[1] == On(1) ? _now : Fresh(count);
        _now = next with { Order = order, Score = [.. Enumerable.Range(0, count).Select(p => p < Players ? _now.Score[p] : 0)], Rounds = [.. _now.Rounds.Where(r => r.PlayerA < count && r.PlayerB < count)] };
        _before.Clear();
    }

    /// <summary>Takes back the last key or button. A clock that was stopped by mistake goes on as if it had never stood still.</summary>
    public void Undo()
    {
        if (_before.Last is not { } last) return;
        _before.RemoveLast();
        _now = last.Value;
    }

    /// <summary>Forgets everything, also what could be taken back.</summary>
    public void Reset() { _now = Fresh(Players); _before.Clear(); _pressedElsewhere = null; }

    /// <summary>After a won match a new one, after a round the next one, and otherwise the round goes on.</summary>
    private Moment Next => Winner is not null ? Fresh(Players) with { Order = Turned(_now) } : Finished ? Again(_now) : _now;

    private static Moment Fresh(int players) => new([default, default], [false, false], new int[players], [], [.. Enumerable.Range(0, players)], 0, false, default);

    private static Moment Again(Moment m) => Fresh(m.Order.Length) with { Score = m.Score, Rounds = m.Rounds, Order = Turned(m) };

    /// <summary>After a round that somebody won, the next in line comes in for the other, who goes to the end of the line.</summary>
    private static int[] Turned(Moment m)
    {
        if (m.Order.Length == 2 || !m.Done[0] || !m.Done[1] || new DuelRound(m.Time[0], m.Time[1]).Winner is not { } stays) return m.Order;
        return [.. stays == 0 ? new[] { m.Order[0], m.Order[2] } : [m.Order[2], m.Order[1]], .. m.Order[3..], m.Order[1 - stays]];
    }

    private void Go(Moment next)
    {
        _before.AddLast(_now);
        if (_before.Count > MostSteps) _before.RemoveFirst();
        _now = next;
    }

    private static T[] With<T>(T[] all, int at, T value) { T[] next = [.. all]; next[at] = value; return next; }

    // ---------------------------------------------------------------- together with others

    /// <param name="names">Of the players in the order they were entered; more than there are now do no harm.</param>
    public DuelState State(IReadOnlyList<string> names)
    {
        var state = new DuelState
        {
            Turn = Turn, Running = Running, Elapsed = !Running ? 0 : Count > 0 ? Math.Max(Ms(Elapsed), -Ms(CountFrom)) : Ms(Time(Turn)), Times = [.. _now.Time.Select(Ms)], Done = [.. _now.Done], Score = [Score(0), Score(1)],
            Rounds = [.. _now.Rounds.SelectMany(r => new[] { Ms(r.A), Ms(r.B) })], FirstTo = FirstTo, NameA = names[On(0)], NameB = names[On(1)],
        };
        return Players == 2 ? state : state with { Names = [.. names.Take(Players)], Order = [.. _now.Order], Wins = [.. _now.Score], Who = [.. _now.Rounds.SelectMany(r => new[] { r.PlayerA, r.PlayerB })] };
    }

    /// <summary>Another player pressed a key: from here on this is what counts.</summary>
    public void Take(DuelState s)
    {
        if (!s.IsSound) return;
        if (s.Running != Running || s.Turn != Turn) _pressedElsewhere = _clock();
        FirstTo = s.FirstTo;
        // the PC on which the clock was started measures it: news about something else must not move it by the time they took
        var goesOn = s.Running && Running && s.Turn == Turn && (Elapsed - Span(s.Elapsed)).Duration() < TimeSpan.FromSeconds(5);
        var rounds = s.Rounds.Chunk(2).Select((r, i) => new DuelRound(Span(r[0]), Span(r[1]), s.Order is null ? 0 : s.Who![2 * i], s.Order is null ? 1 : s.Who![2 * i + 1]));
        var next = new Moment([.. s.Times.Select(Span)], [.. s.Done], [.. s.Order is null ? s.Score : s.Wins!], [.. rounds], [.. s.Order ?? [0, 1]], s.Turn, s.Running, goesOn ? _now.Since : _clock() - Span(s.Elapsed));
        if (next.Order.Length != Players) { _before.Clear(); _now = next; }
        // only a new name, or the same once more: nothing that could be taken back
        else if (Same(State(["", "", "", ""]), s)) _now = next;
        else Go(next);
    }

    private static bool Same(DuelState a, DuelState b) =>
        a.Turn == b.Turn && a.Running == b.Running && a.Times.SequenceEqual(b.Times) && a.Done.SequenceEqual(b.Done) && a.Score.SequenceEqual(b.Score) && a.Rounds.SequenceEqual(b.Rounds) &&
        (a.Order is null ? b.Order is null : b.Order is not null && a.Order.SequenceEqual(b.Order) && a.Wins!.SequenceEqual(b.Wins!));

    private static long Ms(TimeSpan t) => (long)t.TotalMilliseconds;
    private static TimeSpan Span(long ms) => TimeSpan.FromMilliseconds(ms);

    // ---------------------------------------------------------------- as text

    /// <summary>What can be read on the screen decides: two times that look the same are the same.</summary>
    internal static long Hundredths(TimeSpan t) => (long)t.TotalMilliseconds / 10;

    public static string Text(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}";

    public static string Name(string name, int player) => name.Length > 0 ? name : $"Player {player + 1}";

    /// <summary>To be pasted somewhere: the score, and below it every round.</summary>
    public string Result(IReadOnlyList<string> names)
    {
        var two = Players == 2;
        var text = new StringBuilder(two ? $"{Name(names[0], 0)} {Score(0)} : {Score(1)} {Name(names[1], 1)}"
            : string.Join(", ", Enumerable.Range(0, Players).OrderByDescending(ScoreOf).Select(p => $"{Name(names[p], p)} {ScoreOf(p)}")));
        for (var i = 0; i < Rounds.Count; i++)
        {
            var r = Rounds[i];
            text.Append(two ? $"\n{i + 1}.  {Text(r.A)} - {Text(r.B)}" : $"\n{i + 1}.  {Name(names[r.PlayerA], r.PlayerA)} {Text(r.A)} - {Text(r.B)} {Name(names[r.PlayerB], r.PlayerB)}");
        }
        return text.ToString();
    }
}
