using System.Globalization;

namespace Lantern.Core;

/// <param name="Mood">"good", "bad", "wait" or nothing.</param>
/// <param name="Short">The label where there is little room; empty for the same.</param>
/// <param name="Sign">A small picture that goes with it, or empty.</param>
public sealed record BoardCell(string Label, string Value, bool Main = false, string Mood = "", string Short = "", string Sign = "");

/// <param name="Picture">File of a logo, or empty.</param>
public sealed record BoardSide(string Name, string Score, string Note = "", string Picture = "", bool Ahead = false);

/// <summary>What a board says, without how it looks: every theme can show every one of these.</summary>
public sealed record BoardContent(string Title, string Sub, IReadOnlyList<BoardCell> Cells)
{
    /// <summary>Two sides against each other, with the score between them.</summary>
    public BoardSide? Left { get; init; }
    public BoardSide? Right { get; init; }
    /// <summary>The name the board is about, larger than its title.</summary>
    public string Big { get; init; } = "";
    /// <summary>Whose picture goes with it.</summary>
    public string Who { get; init; } = "";
    /// <summary>The last matches as W and L, the newest at the end.</summary>
    public string Last { get; init; } = "";
    /// <summary>From 0 to 1, as a bar.</summary>
    public double? Part { get; init; }

    /// <param name="now">The time of this PC, for the countdown.</param>
    public static BoardContent Of(BoardKind kind, BoardData d, DateTime now) => kind switch
    {
        BoardKind.KillerStreak => Streak(d.KillerTitle, d.Killer, d.KillerCount),
        BoardKind.SurvivorStreak => Streak(d.Way, d.Survivor, d.SurvivorCount),
        BoardKind.AllKillers => new("All killers streak", d.AllCount >= d.AllTarget.Count ? "All done" : "Now: " + d.Killer,
            [new("Current", $"{d.AllCount}/{d.AllTarget.Count}", true, "", "", "flame"), new("Best", $"{d.AllBest}/{d.AllTarget.Count}", Sign: "trophy"), new("Runs", N(d.AllTries), Sign: "medal")])
            { Part = d.AllTarget.Count == 0 ? 0 : (double)d.AllCount / d.AllTarget.Count, Who = d.Killer },
        BoardKind.Copycat => Streak("Copycat streak", "", d.Copycat) with { Sub = $"Next: {(d.CopyKiller ? "killer" : "survivor")}{(d.CopyWhat.Length > 0 ? ", " + d.CopyWhat : "")}" },
        BoardKind.StreakText => new("", "", [new(d.TextWords, d.TextOf switch { "survivor" => N(d.SurvivorCount.Now), "all" => $"{d.AllCount}/{d.AllTarget.Count}", "copycat" => N(d.Copycat.Now), "winloss" => $"{d.Wins} - {d.Losses}", _ => N(d.KillerCount.Now) }, true),
            .. d.TextBest ? new BoardCell[] { d.TextOf switch { "all" => new("Best", N(d.AllBest)), "winloss" => new("Rate", Rate(d.Wins, d.Losses)), "survivor" => Best(d.SurvivorCount), "copycat" => Best(d.Copycat), _ => Best(d.KillerCount) } } : []]),
        BoardKind.WinLoss => new(d.WinTitle, "", [new("Won", N(d.Wins), true, "good"), new("Lost", N(d.Losses), true, "bad"), new("Rate", Rate(d.Wins, d.Losses))]),
        BoardKind.Scoreboard => Versus(d.ScoreTitle, d.FirstTo > 0 ? $"First to {d.FirstTo}" : "", Or(d.NameA, "Player 1"), d.ScoreA, Or(d.NameB, "Player 2"), d.ScoreB, d.FirstTo),
        BoardKind.Tournament => Versus(d.CupTitle, d.CupWinner is { } w ? $"{(w == 0 ? Or(d.CupA, "Team 1") : Or(d.CupB, "Team 2"))} wins" : $"Best of {d.BestOf}", Or(d.CupA, "Team 1"), d.CupWins(0), Or(d.CupB, "Team 2"), d.CupWins(1), d.CupNeeds)
            with { Cells = [.. Enumerable.Range(0, d.BestOf).Select(i => Round(d, i))] },
        BoardKind.Scrims => Versus("Scrim", d.ScrimRules, Or(d.ScrimTeam, "Us"), d.ScrimA, Or(d.ScrimOther, "Them"), d.ScrimB, 0, d.ScrimKiller ? "Killer" : "Survivors", d.ScrimKiller ? "Survivors" : "Killer"),
        BoardKind.Broadcast => Cast(d),
        BoardKind.Ladder => new("Ladder", d.LadderOther.Length > 0 ? $"Now against {d.LadderOther}{(d.LadderOtherRank.Length > 0 ? $", {d.LadderOtherRank}" : "")}" : "",
            [new("Rating", N(d.LadderRating), true), .. d.LadderRank.Length > 0 ? new BoardCell[] { new("Rank", d.LadderRank) } : [], new("Matches", N(d.LadderWins + d.LadderLosses)), new("Won", N(d.LadderWins), Mood: "good"), new("Lost", N(d.LadderLosses), Mood: "bad"), new("Win rate", Rate(d.LadderWins, d.LadderLosses))])
            { Big = d.LadderName, Last = d.LadderLast, Part = d.LadderWins + d.LadderLosses == 0 ? null : (double)d.LadderWins / (d.LadderWins + d.LadderLosses) },
        BoardKind.Countdown => Until(d, now),
        BoardKind.KillerWheel => Picks("Killer wheel", d.KillersNow, d.KillerPool), BoardKind.SurvivorWheel => Picks("Survivor wheel", d.SurvivorWheel, d.SurvivorNames),
        _ => new("", "", []),
    };

    private static BoardContent Streak(string title, string who, StreakCount c) =>
        new(title, "", [new("Streak", N(c.Now), true, "", "", "bomb"), Best(c), .. c.Record > 0 ? new BoardCell[] { new("World record", N(c.Record), Short: "WR", Sign: "medal") } : []])
        { Big = who, Who = who, Part = c.Best == 0 ? 0 : (double)c.Now / c.Best };

    private static BoardCell Best(StreakCount c) => new("Personal best", N(c.Best), Short: "PB", Sign: "flame");

    private static BoardContent Versus(string title, string sub, string a, int scoreA, string b, int scoreB, int needs, string noteA = "", string noteB = "") =>
        new(title, sub, []) { Left = new(a, N(scoreA), noteA, "", needs > 0 ? scoreA >= needs && scoreA > scoreB : scoreA > scoreB), Right = new(b, N(scoreB), noteB, "", needs > 0 ? scoreB >= needs && scoreB > scoreA : scoreB > scoreA) };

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
        return new(d.CastTitle, where, [new("Generators left", N(d.CastGens), true), new("Hooks", N(d.CastHooks), true), new("Kills", $"{d.CastKills}/4", true, d.CastKills == 4 ? "bad" : "")])
        {
            Who = d.CastKiller, Left = Side(d.CastA, "Team 1", d.CastScoreA, d.CastScoreB, d.CastAKills), Right = Side(d.CastB, "Team 2", d.CastScoreB, d.CastScoreA, !d.CastAKills),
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
        new(title, $"{wheel.Left(pool).Count} left", [.. wheel.Picks.Take(5).Select((p, i) => new BoardCell(p.Name, p.Result.Length > 0 ? p.Result : i == 0 ? "now" : "-", i == 0))]) { Who = wheel.Picks.Count > 0 ? wheel.Picks[0].Name : "" };

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Or(string name, string otherwise) => name.Length > 0 ? name : otherwise;
    private static string Rate(int won, int lost) => won + lost == 0 ? "-" : $"{Math.Round(100.0 * won / (won + lost), MidpointRounding.AwayFromZero):0}%";
}

/// <summary>How a board looks. Each one works for every board.</summary>
/// <param name="Shape">How the numbers are laid out; BoardView knows them.</param>
/// <param name="Small">Font of the title; the others are for the name, the numbers and their labels.</param>
/// <param name="Colours">For the first, the second and the third number. The user's own colour takes the place of the first.</param>
/// <param name="Moves">"" stands still; "cycle": the lesser numbers take turns; "shine": a light runs over it; "fire": it burns.</param>
/// <param name="Face">Height of the picture of the killer or survivor; 0 for none.</param>
public sealed record BoardTheme(string Name, string Shape, string Small, string Big, string Number, string Label, string[] Colours, double Face, string Moves = "", string Back = "", string Edge = "", double Round = 0, string Ink = "#FFFFFF", string Quiet = "#B4B4BC")
{
    private const string Pop = "Lantern Pop Semi", PopLight = "Lantern Pop Medium", PopHeavy = "Lantern Pop Heavy", Thin = "Lantern Out Thin", Out = "Lantern Out Medium", OutBold = "Lantern Out Bold", Orbit = "Lantern Orbit", Tall = "Lantern Tall", Block = "Lantern Block", Usual = "Segoe UI Semibold";
    private static readonly string[] Pink = ["#F062A8", "#7C45F0", "#28C4F8"], Cool = ["#4CB9F0", "#F2C230", "#A98BF5"];

    public static readonly BoardTheme[] All =
    [
        new("Classic", "arrows", Pop, PopHeavy, Block, Block, ["#EE5FA4", "#8A55F2", "#1FB4DE"], 150),
        new("Orbit", "tags", Orbit, Orbit, Orbit, Orbit, ["#FF9B21", "#1FA9DC", "#D63FC0"], 132, "shine", Quiet: "#AEBBD8"),
        new("Showcase", "ribbons", OutBold, Tall, Block, Tall, ["#EC2F7E", "#9A4DF0", "#22C8DA"], 140, "shine", Quiet: "#D5D5DE"),
        new("Badges", "chips", Pop, PopHeavy, PopLight, Pop, ["#FFFFFF", "#7C45F0", "#EC62A4"], 140),
        new("Badges in turn", "chips", Pop, PopHeavy, PopLight, Pop, ["#FFFFFF", "#7C45F0", "#EC62A4"], 140, "cycle"),
        new("Minimal", "chips", Usual, "Segoe UI", "Segoe UI", Usual, ["#FFFFFF", "#7C45F0", "#EC62A4"], 84, "cycle"),
        new("Glass", "pills", Pop, Pop, Pop, PopLight, ["#F6C544", "#B9BDC2", "#B9BDC2"], 84, "cycle", "#2EFFFFFF", "#30FFFFFF", 9),
        new("Clear", "clear", Out, Out, OutBold, Out, ["#FFFFFF", "#8E8A9C", "#8E8A9C"], 78, "cycle"),
        new("Comic", "comic", Pop, Block, Block, PopHeavy, ["#7FE0FF", "#EE7BF7", "#FFFF00"], 140),
        new("Editorial", "editorial", Thin, Thin, Thin, Thin, ["#FFFFFF", "#FFFFFF", "#FFFFFF"], 84, Quiet: "#A8ACA9"),
        new("Inline", "inline", Thin, Out, OutBold, Thin, ["#EE5FA4", "#FFFFFF", "#FFFFFF"], 72),
        new("Progress", "progress", Thin, Out, OutBold, Thin, ["#EE5FA4", "#FFFFFF", "#FFFFFF"], 84),
        new("Strip", "strip", OutBold, PopHeavy, OutBold, OutBold, ["#EE5FA4", "#FFFFFF", "#FFFFFF"], 40, Back: "#F20B0C10", Edge: "#26FFFFFF", Round: 5, Quiet: "#8E9096"),
        new("Condensed", "columns", Out, Tall, Tall, Out, Pink, 80),
        new("Slate", "slate", Thin, Out, OutBold, Out, Pink, 98, Back: "#F2151A21"),
        new("Axis", "axis", Tall, Tall, Out, Tall, Cool, 0, Back: "", Quiet: "#C2C6C8"),
        new("Monolith", "monolith", OutBold, OutBold, OutBold, OutBold, Cool, 0, Quiet: "#C2C6C8"),
        new("Chisel", "chisel", Tall, Tall, OutBold, Tall, Cool, 0, Back: "#F2111418", Quiet: "#AEB2B8"),
        new("Rank", "cards", OutBold, OutBold, OutBold, OutBold, ["#CBA876", "#FFFFFF", "#CBA876"], 0, Back: "#F223282D", Edge: "#FFB9975F", Round: 2, Quiet: "#7E848C"),
        new("Fire", "words", "Segoe UI Black", "Segoe UI Black", "Segoe UI Black", "Segoe UI Black", ["#FFD21A", "#FFD21A", "#FFD21A"], 0, "fire", Quiet: "#FFC98A"),
        new("Lumen", "words", "Segoe UI Black", "Segoe UI Black", "Segoe UI Black", "Segoe UI Black", ["#FF8A1F", "#FF8A1F", "#FF8A1F"], 0, Quiet: "#FFC98A"),
        new("Stacked", "stacked", Out, OutBold, OutBold, Out, ["#8DEBCB", "#8DEBCB", "#8DEBCB"], 0),
        new("Lantern", "card", Usual, "Segoe UI", "Segoe UI", "Segoe UI", ["#F2A33A", "#FFFFFF", "#FFFFFF"], 84, Back: "#E6101216", Edge: "#40F2A33A", Round: 10),
        new("Paper", "list", "Georgia", "Georgia", "Georgia", "Georgia", ["#A03A20", "#241F18", "#241F18"], 0, Back: "#F0F4EFE4", Edge: "#FF3B352B", Round: 2, Ink: "#241F18", Quiet: "#6C6354"),
        new("Terminal", "list", "Consolas", "Consolas", "Consolas", "Consolas", ["#38E07B", "#C9FFDD", "#C9FFDD"], 0, Back: "#F0050A07", Edge: "#5038E07B", Ink: "#C9FFDD", Quiet: "#4FA873"),
    ];

    public static BoardTheme Named(string? name) => All.FirstOrDefault(t => t.Name == name) ?? All[0];

    /// <summary>What a board looks like until somebody picks another theme.</summary>
    public static string For(BoardKind kind) => kind switch { BoardKind.StreakText => "Fire", BoardKind.Ladder => "Rank", BoardKind.AllKillers or BoardKind.Tournament => "Chisel", BoardKind.Countdown => "Condensed", _ => All[0].Name };
}
