using System.Globalization;

namespace Lantern.Core;

/// <param name="Mood">"good", "bad", "wait" or nothing.</param>
public sealed record BoardCell(string Label, string Value, bool Main = false, string Mood = "");

/// <param name="Picture">File of a logo, or empty.</param>
public sealed record BoardSide(string Name, string Score, string Note = "", string Picture = "", bool Ahead = false);

/// <summary>What a board says, without how it looks: every theme can show every one of these.</summary>
public sealed record BoardContent(string Title, string Sub, IReadOnlyList<BoardCell> Cells)
{
    /// <summary>Two sides against each other, with the score between them.</summary>
    public BoardSide? Left { get; init; }
    public BoardSide? Right { get; init; }
    public string Middle { get; init; } = "";
    /// <summary>From 0 to 1, as a bar.</summary>
    public double? Part { get; init; }

    /// <param name="now">The time of this PC, for the countdown.</param>
    public static BoardContent Of(BoardKind kind, BoardData d, DateTime now) => kind switch
    {
        BoardKind.KillerStreak => Streak(d.KillerTitle, d.Killer, d.KillerCount),
        BoardKind.SurvivorStreak => Streak(d.Way, d.Survivor, d.SurvivorCount),
        BoardKind.AllKillers => new("All killers", d.AllCount >= d.AllTarget.Count ? "All done" : "Now: " + d.Killer, [new("Done", $"{d.AllCount} / {d.AllTarget.Count}", true, d.AllCount >= d.AllTarget.Count ? "good" : ""), new("Best", N(d.AllBest)), new("Tries", N(d.AllTries))])
            { Part = d.AllTarget.Count == 0 ? 0 : (double)d.AllCount / d.AllTarget.Count },
        BoardKind.Copycat => Streak("Copycat", $"Next: {(d.CopyKiller ? "killer" : "survivor")}{(d.CopyWhat.Length > 0 ? ", " + d.CopyWhat : "")}", d.Copycat),
        BoardKind.StreakText => new("", "", [new(d.TextWords, d.TextOf switch { "survivor" => N(d.SurvivorCount.Now), "all" => $"{d.AllCount} / {d.AllTarget.Count}", "copycat" => N(d.Copycat.Now), "winloss" => $"{d.Wins} - {d.Losses}", _ => N(d.KillerCount.Now) }, true)]),
        BoardKind.WinLoss => new(d.WinTitle, "", [new("Won", N(d.Wins), true, "good"), new("Lost", N(d.Losses), true, "bad"), new("Rate", Rate(d.Wins, d.Losses))]),
        BoardKind.Scoreboard => Versus(d.ScoreTitle, d.FirstTo > 0 ? $"First to {d.FirstTo}" : "", Or(d.NameA, "Player 1"), d.ScoreA, Or(d.NameB, "Player 2"), d.ScoreB, d.FirstTo),
        BoardKind.Tournament => Versus(d.CupTitle, d.CupWinner is { } w ? $"{(w == 0 ? Or(d.CupA, "Team 1") : Or(d.CupB, "Team 2"))} wins" : $"Best of {d.BestOf}", Or(d.CupA, "Team 1"), d.CupWins(0), Or(d.CupB, "Team 2"), d.CupWins(1), d.CupNeeds)
            with { Cells = [.. Enumerable.Range(0, d.BestOf).Select(i => Round(d, i))] },
        BoardKind.Scrims => Versus("Scrim", d.ScrimRules, Or(d.ScrimTeam, "Us"), d.ScrimA, Or(d.ScrimOther, "Them"), d.ScrimB, 0, d.ScrimKiller ? "Killer" : "Survivors", d.ScrimKiller ? "Survivors" : "Killer"),
        BoardKind.Broadcast => Cast(d),
        BoardKind.Ladder => new(Or(d.LadderName, "Ladder"), d.LadderOther.Length > 0 ? $"Now against {d.LadderOther}{(d.LadderOtherRank.Length > 0 ? $" ({d.LadderOtherRank})" : "")}" : "",
            [.. d.LadderRank.Length > 0 ? new BoardCell[] { new("Rank", d.LadderRank, true) } : [], new("Rating", N(d.LadderRating), d.LadderRank.Length == 0), new("Won", N(d.LadderWins)), new("Lost", N(d.LadderLosses)), new("Rate", Rate(d.LadderWins, d.LadderLosses))]),
        BoardKind.Countdown => Until(d, now),
        BoardKind.KillerWheel => Picks("Killer wheel", d.KillersNow, d.KillerPool), BoardKind.SurvivorWheel => Picks("Survivor wheel", d.SurvivorWheel, d.SurvivorNames),
        _ => new("", "", []),
    };

    private static BoardContent Streak(string title, string who, StreakCount c) =>
        new(title, who, [new("Now", N(c.Now), true, c.Now > 0 && c.Now >= c.Best ? "good" : ""), new("Best", N(c.Best)), .. c.Record > 0 ? new BoardCell[] { new("World record", N(c.Record)) } : []])
        { Part = c.Record > 0 ? Math.Min(1, (double)c.Now / c.Record) : null };

    private static BoardContent Versus(string title, string sub, string a, int scoreA, string b, int scoreB, int needs, string noteA = "", string noteB = "") =>
        new(title, sub, []) { Left = new(a, N(scoreA), noteA, "", needs > 0 ? scoreA >= needs && scoreA > scoreB : scoreA > scoreB), Right = new(b, N(scoreB), noteB, "", needs > 0 ? scoreB >= needs && scoreB > scoreA : scoreB > scoreA), Middle = ":" };

    private static BoardCell Round(BoardData d, int i)
    {
        var r = i < d.Rounds.Count ? d.Rounds[i] : null;
        var what = r is null ? "" : r.Killer.Length > 0 && r.Map.Length > 0 ? $"{Short(r.Killer)}, {r.Map}" : Short(r.Killer) + r.Map;
        return new(what.Length > 0 ? what : $"Round {i + 1}", r?.Winner is { } w ? (w == 0 ? Or(d.CupA, "Team 1") : Or(d.CupB, "Team 2")) : i <= d.Rounds.Count(x => x.Winner is not null) && d.CupWinner is null && i == d.Rounds.Count(x => x.Winner is not null) ? "now" : "-", false, r?.Winner is null ? "" : "good");
    }

    private static string Short(string killer) => killer.StartsWith("The ", StringComparison.Ordinal) ? killer[4..] : killer;

    private static BoardContent Cast(BoardData d)
    {
        string where = string.Join(", ", new[] { d.CastKiller, d.CastMap }.Where(t => t.Length > 0));
        return new(d.CastTitle, where, [new("Generators left", N(d.CastGens), true), new("Hooks", N(d.CastHooks), true), new("Kills", $"{d.CastKills} / 4", true, d.CastKills == 4 ? "bad" : "")])
        {
            Left = Side(d.CastA, "Team 1", d.CastScoreA, d.CastScoreB, d.CastAKills), Right = Side(d.CastB, "Team 2", d.CastScoreB, d.CastScoreA, !d.CastAKills), Middle = ":",
        };

        BoardSide Side(string name, string otherwise, int score, int other, bool kills) =>
            new(Or(name, otherwise), N(score), kills ? "Killer" : "Survivors", d.Teams.FirstOrDefault(t => t.Name == name)?.Logo ?? "", score > other);
    }

    private static BoardContent Until(BoardData d, DateTime now)
    {
        if (d.EventAt is not { } at) return new(d.EventTitle, "No time set yet", [new("", "--:--", true)]);
        var left = at - now;
        if (left <= TimeSpan.Zero) return new(d.EventTitle, "", [new("", Or(d.EventLive, "Live now"), true, "good")]);
        left = TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds));
        BoardCell[] cells = [new("Hours", $"{left.Hours:00}", true), new("Minutes", $"{left.Minutes:00}", true), new("Seconds", $"{left.Seconds:00}", true)];
        return new(d.EventTitle, at.ToString("dddd, d MMMM, HH:mm", CultureInfo.InvariantCulture), left.Days > 0 ? [new("Days", N(left.Days), true), .. cells] : cells);
    }

    private static BoardContent Picks(string title, Wheel wheel, IEnumerable<string> pool) =>
        new(title, $"{wheel.Left(pool).Count} left", [.. wheel.Picks.Take(5).Select((p, i) => new BoardCell(p.Name, p.Result.Length > 0 ? p.Result : i == 0 ? "now" : "-", i == 0))]);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Or(string name, string otherwise) => name.Length > 0 ? name : otherwise;
    private static string Rate(int won, int lost) => won + lost == 0 ? "-" : $"{Math.Round(100.0 * won / (won + lost), MidpointRounding.AwayFromZero):0}%";
}

/// <summary>Lantern's own designs, as numbers and colours. Each one works for every board.</summary>
/// <param name="Shape">"card": title above the numbers; "row": all in one flat row; "tiles": a box for each number; "list": one line for each; "plain": nothing behind the words.</param>
/// <param name="Back2">The other end of a gradient, or empty.</param>
/// <param name="Moves">"" stands still; "glow": the edge breathes; "drift": the gradient wanders.</param>
public sealed record BoardTheme(string Name, string Shape, string Back, string Back2, string Edge, double Round, string Ink, string Quiet, string Accent, string Font, string Moves = "")
{
    public static readonly BoardTheme[] All =
    [
        new("Lantern", "card", "#E6101216", "", "#40F2A33A", 10, "#FFFFFF", "#A9B0BA", "#F2A33A", "Segoe UI"),
        new("Clear", "plain", "", "", "", 0, "#FFFFFF", "#E2E5EA", "#FFC861", "Segoe UI"),
        new("Ribbon", "row", "#F015171C", "", "", 0, "#FFFFFF", "#9BA2AC", "#E4685D", "Bahnschrift"),
        new("Tiles", "tiles", "#EB1A1D24", "", "", 8, "#FFFFFF", "#9BA2AC", "#63B3FF", "Segoe UI"),
        new("Ledger", "list", "#F0F4EFE4", "", "#FF3B352B", 2, "#241F18", "#6C6354", "#A03A20", "Georgia"),
        new("Terminal", "list", "#F0050A07", "", "#5038E07B", 0, "#C9FFDD", "#4FA873", "#38E07B", "Consolas"),
        new("Frost", "card", "#B8263445", "#8C41607A", "#80D9EEFF", 16, "#FFFFFF", "#C6DAEA", "#A8E1FF", "Segoe UI"),
        new("Neon", "card", "#F00B0814", "", "#FFB56CFF", 12, "#FFFFFF", "#B9A8D6", "#C58BFF", "Bahnschrift", "glow"),
        new("Ember", "tiles", "#F0300B08", "#F07A2410", "#60FFB067", 6, "#FFF4E8", "#F0B898", "#FFB547", "Bahnschrift", "drift"),
        new("Fog", "row", "#E0202A2E", "#E0465860", "", 22, "#FFFFFF", "#BFD0D6", "#9FF0D0", "Segoe UI", "drift"),
    ];

    public static BoardTheme Named(string? name) => All.FirstOrDefault(t => t.Name == name) ?? All[0];
}
