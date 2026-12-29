using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

/// <summary>Overlays for streams and matches. Like the clocks of the 1v1 they only know what somebody pressed or typed.</summary>
public enum BoardKind { KillerStreak, SurvivorStreak, AllKillers, Copycat, StreakText, WinLoss, Scoreboard, Tournament, Scrims, Broadcast, Ladder, Countdown, KillerWheel, SurvivorWheel, Crosshair }

/// <summary>How one of them looks and where it is.</summary>
public sealed class BoardFrame
{
    public const int Smallest = 40, Largest = 300;

    public bool On { get; set; }
    public string Theme { get; set; } = BoardTheme.All[0].Name;
    public string Colour { get; set; } = "";                   // like #F2A33A; empty for the one of the theme
    public int Size { get; set; } = 100;                       // percent
    public int Opacity { get; set; } = 100;
    public bool Picture { get; set; } = true;                  // of the killer or survivor, in the themes that have room for one
    public bool Locked { get; set; }                           // clicks go through; until then it can be dragged
    public int? X { get; set; }                                // pixels of the whole desktop; null until it was moved
    public int? Y { get; set; }

    internal BoardFrame Checked(BoardKind kind)
    {
        if (BoardTheme.All.All(t => t.Name != Theme)) Theme = BoardTheme.For(kind);
        Colour = IsColour(Colour) ? Colour : "";
        Size = Math.Clamp(Size, Smallest, Largest);
        Opacity = Math.Clamp(Opacity, 20, 100);
        return this;
    }

    public static bool IsColour(string? text) => text is { Length: 7 } && text[0] == '#' && text.Skip(1).All(char.IsAsciiHexDigit);
}

public sealed class StreakCount
{
    public int Now { get; set; }
    public int Best { get; set; }
    public int Record { get; set; }                            // the best of anybody, typed by the user; 0 is not shown

    public void Win() { Now = Math.Min(Boards.Most, Now + 1); Best = Math.Max(Best, Now); }
    public void Lose() => Now = 0;
    internal StreakCount Checked() { Now = Math.Clamp(Now, 0, Boards.Most); Best = Math.Clamp(Best, Now, Boards.Most); Record = Math.Clamp(Record, 0, Boards.Most); return this; }
}

/// <param name="Winner">0 for the left team, 1 for the right one, null while it is played.</param>
public sealed record BoardRound(string Killer, string Map, int? Winner);

public sealed record Team(string Name, string Logo);

public sealed record WheelPick(string Name, string Result);

/// <summary>Picks at random from those who are left. Who was picked is not picked again until put back.</summary>
public sealed class Wheel
{
    public List<string> Out { get; set; } = [];                // taken off by the user
    public List<WheelPick> Picks { get; set; } = [];           // the newest first

    public IReadOnlyList<string> Left(IEnumerable<string> all) => [.. all.Where(n => !Out.Contains(n) && Picks.All(p => p.Name != n))];

    public string? Spin(IEnumerable<string> all, Random random)
    {
        var left = Left(all);
        if (left.Count == 0) return null;
        var name = left[random.Next(left.Count)];
        Picks.Insert(0, new(name, ""));
        return name;
    }

    /// <summary>How it went with one of them.</summary>
    public void Note(string name, string result) { if (Picks.FindIndex(p => p.Name == name) is >= 0 and var at) Picks[at] = Picks[at] with { Result = Boards.Clean(result, 40) }; }
    public void PutBack(string name) => Picks.RemoveAll(p => p.Name == name);

    internal Wheel Checked()
    {
        Out = Boards.Names(Out);
        Picks = [.. (Picks ?? []).Where(p => p is { Name: not null }).DistinctBy(p => p.Name).Take(200).Select(p => new WheelPick(Boards.Clean(p.Name, 40), Boards.Clean(p.Result, 40)))];
        return this;
    }
}

/// <summary>A cross in the middle of the screen, or whatever is made of it. As a short code it can be passed on.</summary>
public sealed record Crosshair(int Length = 6, int Gap = 4, int Thick = 2, int Dot = 0, bool Edge = true, bool Circle = false, string Colour = "#4DFF7C")
{
    public static readonly (string Name, Crosshair Cross)[] Usual =
    [
        ("Small cross", new()), ("Dot", new(0, 0, 2, 4)), ("Cross with a dot", new(7, 5, 2, 2)), ("Circle", new(0, 9, 2, 2, Circle: true)), ("Long cross", new(14, 6, 1)), ("Thick cross", new(8, 3, 4)), ("Plus", new(8, 0, 2)),
    ];

    public Crosshair Checked() => new(Math.Clamp(Length, 0, 60), Math.Clamp(Gap, 0, 60), Math.Clamp(Thick, 1, 12), Math.Clamp(Dot, 0, 20), Edge, Circle, BoardFrame.IsColour(Colour) ? Colour : "#4DFF7C");

    [JsonIgnore] public string Code => $"LX1-{Length}-{Gap}-{Thick}-{Dot}-{(Edge ? 1 : 0)}{(Circle ? 1 : 0)}-{Colour.TrimStart('#')}";

    /// <returns>null when it is no such code.</returns>
    public static Crosshair? From(string? code)
    {
        var p = (code ?? "").Trim().Split('-');
        if (p.Length != 7 || p[0] != "LX1" || p[5].Length != 2 || p[5].Any(c => c is not ('0' or '1')) || !BoardFrame.IsColour("#" + p[6])) return null;
        var n = new int[4];
        for (var i = 0; i < 4; i++) if (!int.TryParse(p[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return null;
        var c = new Crosshair(n[0], n[1], n[2], n[3], p[5][0] == '1', p[5][1] == '1', "#" + p[6]);
        return c == c.Checked() ? c : null;
    }
}

/// <summary>Everything the boards show. Going back a step is taking an older one of these.</summary>
public sealed class BoardData
{
    // Streaks
    public string Killer { get; set; } = "The Trapper";
    public string KillerTitle { get; set; } = "Win streak";
    public Dictionary<string, StreakCount> Killers { get; set; } = [];
    public string Survivor { get; set; } = "Dwight Fairfield";
    public string Way { get; set; } = Boards.Ways[0];
    public List<string> OwnWays { get; set; } = [];
    public Dictionary<string, StreakCount> Survivors { get; set; } = [];
    public List<string> AllDone { get; set; } = [];
    public int AllBest { get; set; }
    public int AllTries { get; set; } = 1;
    public StreakCount Copycat { get; set; } = new();
    public bool CopyKiller { get; set; }                       // the next match is one as killer
    public string CopyWhat { get; set; } = "";                 // who and which build, in the user's words
    public string TextOf { get; set; } = "killer";             // killer | survivor | all | copycat | winloss
    public string TextWords { get; set; } = "Win streak";
    public bool TextBest { get; set; }                         // the best one beside it

    // Scores
    public string WinTitle { get; set; } = "Today";
    public int Wins { get; set; }
    public int Losses { get; set; }
    public string ScoreTitle { get; set; } = "";
    public string NameA { get; set; } = "";
    public string NameB { get; set; } = "";
    public int ScoreA { get; set; }
    public int ScoreB { get; set; }
    public int FirstTo { get; set; } = 3;
    public string CupTitle { get; set; } = "Tournament";
    public string CupA { get; set; } = "";
    public string CupB { get; set; } = "";
    public int BestOf { get; set; } = 3;
    public List<BoardRound> Rounds { get; set; } = [];
    public string ScrimTeam { get; set; } = "";
    public string ScrimOther { get; set; } = "";
    public string ScrimRules { get; set; } = "";
    public bool ScrimKiller { get; set; }
    public int ScrimA { get; set; }
    public int ScrimB { get; set; }

    // Broadcast
    public List<Team> Teams { get; set; } = [];
    public string CastTitle { get; set; } = "Live";
    public string CastA { get; set; } = "";                    // names of teams
    public string CastB { get; set; } = "";
    public bool CastAKills { get; set; } = true;
    public string CastKiller { get; set; } = "";
    public string CastMap { get; set; } = "";
    public int CastScoreA { get; set; }
    public int CastScoreB { get; set; }
    public int CastHooks { get; set; }
    public int CastGens { get; set; } = 5;                     // still to be repaired
    public int CastKills { get; set; }

    // Ladder
    public string LadderName { get; set; } = "";
    public string LadderRank { get; set; } = "";
    public int LadderRating { get; set; }
    public int LadderWins { get; set; }
    public int LadderLosses { get; set; }
    public string LadderLast { get; set; } = "";               // W and L of the last matches
    public string LadderOther { get; set; } = "";
    public string LadderOtherRank { get; set; } = "";

    // Countdown
    public string EventTitle { get; set; } = "Next stream";
    public DateTime? EventAt { get; set; }                     // of this PC's clock
    public string EventLive { get; set; } = "Live now";

    // Wheels
    public Wheel KillerWheel { get; set; } = new();
    public Wheel DuelWheel { get; set; } = new();
    public List<string>? DuelPool { get; set; }                // null for the usual ones
    public bool WheelDuel { get; set; }                        // the killers of a 1v1 instead of all
    public bool WheelFromAll { get; set; }                     // only those left in All killers
    public Wheel SurvivorWheel { get; set; } = new();
    public List<string> MoreKillers { get; set; } = [];        // newer than this version
    public List<string> MoreSurvivors { get; set; } = [];

    public Crosshair Cross { get; set; } = new();

    [JsonIgnore] public IReadOnlyList<string> KillerNames => [.. Roster.Killers.Union(MoreKillers).Order(StringComparer.InvariantCulture)];
    [JsonIgnore] public IReadOnlyList<string> SurvivorNames => [.. Roster.Survivors.Union(MoreSurvivors).Order(StringComparer.InvariantCulture)];
    [JsonIgnore] public IReadOnlyList<string> WayNames => [.. Boards.Ways, .. OwnWays];
    [JsonIgnore] public StreakCount KillerCount => Of(Killers, Killer);
    [JsonIgnore] public StreakCount SurvivorCount => Of(Survivors, Way);
    /// <summary>All but those the user has taken off the wheel: somebody may not own them.</summary>
    [JsonIgnore] public IReadOnlyList<string> AllTarget => [.. KillerNames.Where(k => !KillerWheel.Out.Contains(k))];
    [JsonIgnore] public int AllCount => AllTarget.Count(AllDone.Contains);
    [JsonIgnore] public Wheel KillersNow => WheelDuel ? DuelWheel : KillerWheel;

    [JsonIgnore]
    public IReadOnlyList<string> KillerPool => WheelDuel ? DuelPool ?? [.. Roster.Duelists] : WheelFromAll ? [.. KillerNames.Where(k => !AllDone.Contains(k))] : KillerNames;

    private static StreakCount Of(Dictionary<string, StreakCount> all, string name) => all.TryGetValue(name, out var c) ? c : all[name] = new();

    /// <summary>A hand-edited or damaged file must not lead to strange behaviour.</summary>
    internal BoardData Checked()
    {
        MoreKillers = [.. Boards.Names(MoreKillers).Except(Roster.Killers)];
        MoreSurvivors = [.. Boards.Names(MoreSurvivors).Except(Roster.Survivors)];
        OwnWays = [.. Boards.Names(OwnWays).Except(Boards.Ways).Take(Boards.MostWays)];
        if (!KillerNames.Contains(Killer)) Killer = "The Trapper";
        if (!SurvivorNames.Contains(Survivor)) Survivor = "Dwight Fairfield";
        if (!WayNames.Contains(Way)) Way = Boards.Ways[0];
        Killers = Counts(Killers, KillerNames);
        Survivors = Counts(Survivors, WayNames);
        AllDone = Boards.Names(AllDone);
        AllBest = Math.Clamp(AllBest, 0, Boards.Most);
        AllTries = Math.Clamp(AllTries, 1, Boards.Most);
        Copycat = (Copycat ?? new()).Checked();
        if (TextOf is not ("killer" or "survivor" or "all" or "copycat" or "winloss")) TextOf = "killer";
        (KillerTitle, CopyWhat, TextWords) = (Boards.Clean(KillerTitle, 40), Boards.Clean(CopyWhat, 200), Boards.Clean(TextWords, 40));
        (WinTitle, ScoreTitle, CupTitle, ScrimRules, CastTitle) = (Boards.Clean(WinTitle, 40), Boards.Clean(ScoreTitle, 60), Boards.Clean(CupTitle, 60), Boards.Clean(ScrimRules, 80), Boards.Clean(CastTitle, 60));
        (NameA, NameB, CupA, CupB, ScrimTeam, ScrimOther) = (Boards.Clean(NameA, 30), Boards.Clean(NameB, 30), Boards.Clean(CupA, 30), Boards.Clean(CupB, 30), Boards.Clean(ScrimTeam, 30), Boards.Clean(ScrimOther, 30));
        (CastA, CastB, CastKiller, CastMap) = (Boards.Clean(CastA, 30), Boards.Clean(CastB, 30), Boards.Clean(CastKiller, 40), Boards.Clean(CastMap, 60));
        (LadderName, LadderRank, LadderOther, LadderOtherRank) = (Boards.Clean(LadderName, 30), Boards.Clean(LadderRank, 20), Boards.Clean(LadderOther, 30), Boards.Clean(LadderOtherRank, 20));
        LadderLast = Boards.Lately(LadderLast);
        (EventTitle, EventLive) = (Boards.Clean(EventTitle, 60), Boards.Clean(EventLive, 40));
        (Wins, Losses, ScoreA, ScoreB, ScrimA, ScrimB) = (Number(Wins), Number(Losses), Number(ScoreA), Number(ScoreB), Number(ScrimA), Number(ScrimB));
        (CastScoreA, CastScoreB, LadderRating, LadderWins, LadderLosses) = (Number(CastScoreA), Number(CastScoreB), Number(LadderRating), Number(LadderWins), Number(LadderLosses));
        (CastHooks, CastGens, CastKills, FirstTo) = (Math.Clamp(CastHooks, 0, 12), Math.Clamp(CastGens, 0, 5), Math.Clamp(CastKills, 0, 4), Math.Clamp(FirstTo, 0, 20));
        BestOf = Math.Clamp(BestOf, 1, 9) | 1;
        Rounds = [.. (Rounds ?? []).OfType<BoardRound>().Take(BestOf).Select(r => new BoardRound(Boards.Clean(r.Killer, 40), Boards.Clean(r.Map, 60), r.Winner is 0 or 1 ? r.Winner : null))];
        Teams = [.. (Teams ?? []).OfType<Team>().Select(t => new Team(Boards.Clean(t.Name, 30), t.Logo is { Length: < 260 } l ? l : "")).Where(t => t.Name.Length > 0).DistinctBy(t => t.Name).Take(64)];
        KillerWheel = (KillerWheel ?? new()).Checked();
        DuelWheel = (DuelWheel ?? new()).Checked();
        SurvivorWheel = (SurvivorWheel ?? new()).Checked();
        if (DuelPool is not null) DuelPool = Boards.Names(DuelPool);
        Cross = (Cross ?? new()).Checked();
        return this;

        static int Number(int n) => Math.Clamp(n, 0, Boards.Most);
        static Dictionary<string, StreakCount> Counts(Dictionary<string, StreakCount>? all, IReadOnlyList<string> known) =>
            (all ?? []).Where(p => p.Value is not null && known.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value.Checked());
    }

    /// <summary>Best of 3 is over with two wins.</summary>
    [JsonIgnore] public int CupNeeds => BestOf / 2 + 1;
    public int CupWins(int side) => Rounds.Count(r => r.Winner == side);
    [JsonIgnore] public int? CupWinner => CupWins(0) >= CupNeeds ? 0 : CupWins(1) >= CupNeeds ? 1 : null;
}

/// <param name="Id">In the settings, for its key.</param>
public sealed record BoardAction(string Id, BoardKind Kind, string Text, Action<BoardData> Do);

public sealed class Boards
{
    public const int Most = 99999, MostWays = 20;
    private const int MostSteps = 30;
    public static readonly string[] Ways = ["Solo escapes", "Duo escapes", "Team escapes", "3 out", "4 out"];
    public static readonly BoardKind[] Kinds = Enum.GetValues<BoardKind>();

    public Dictionary<string, BoardFrame> Frames { get; set; } = [];     // by the name of the kind: one that a newer version knows does no harm
    public BoardData Data { get; set; } = new();
    public Dictionary<string, string> Keys { get; set; } = []; // none until the user picks some
    public bool OnlyInGame { get; set; }                       // hidden while the game is not in front

    public Dictionary<string, string> Pictures { get; set; } = []; // of the user's own, by the name of the killer or survivor

    private readonly LinkedList<BoardData> _before = new();

    public BoardFrame Frame(BoardKind kind) => Frames.TryGetValue(kind.ToString(), out var f) ? f : Frames[kind.ToString()] = new() { Theme = BoardTheme.For(kind) };

    public static string Name(BoardKind kind) => kind switch
    {
        BoardKind.KillerStreak => "Killer streak", BoardKind.SurvivorStreak => "Survivor streak", BoardKind.AllKillers => "All killers", BoardKind.Copycat => "Copycat", BoardKind.StreakText => "Streak as text",
        BoardKind.WinLoss => "Wins and losses", BoardKind.Scoreboard => "Scoreboard", BoardKind.Tournament => "Tournament", BoardKind.Scrims => "Scrims", BoardKind.Broadcast => "Broadcast", BoardKind.Ladder => "Ladder",
        BoardKind.Countdown => "Event countdown", BoardKind.KillerWheel => "Killer wheel", BoardKind.SurvivorWheel => "Survivor wheel", _ => "Crosshair",
    };

    // ---------------------------------------------------------------- what a key or a button does

    /// <summary>Those that are not only a change of the data: the program does them.</summary>
    public const string SpinKillers = "killerwheel.spin", SpinSurvivors = "survivorwheel.spin", TakePicture = "copycat.picture", Show = ".show";

    public static readonly BoardAction[] Actions =
    [
        new("killer.win", BoardKind.KillerStreak, "Won", d => d.KillerCount.Win()), new("killer.lose", BoardKind.KillerStreak, "Lost", d => d.KillerCount.Lose()),
        new("survivor.win", BoardKind.SurvivorStreak, "Won", d => d.SurvivorCount.Win()), new("survivor.lose", BoardKind.SurvivorStreak, "Lost", d => d.SurvivorCount.Lose()),
        new("all.win", BoardKind.AllKillers, "This killer is done", d =>
        {
            if (!d.AllDone.Contains(d.Killer)) d.AllDone.Add(d.Killer);
            d.AllBest = Math.Max(d.AllBest, d.AllCount);
            if (d.AllTarget.FirstOrDefault(k => !d.AllDone.Contains(k)) is { } next) d.Killer = next;
        }),
        new("all.lose", BoardKind.AllKillers, "Lost, start over", d => { d.AllDone.Clear(); d.AllTries = Math.Min(Most, d.AllTries + 1); }),
        new("copycat.win", BoardKind.Copycat, "Won", d => { d.Copycat.Win(); d.CopyKiller = !d.CopyKiller; }), new("copycat.lose", BoardKind.Copycat, "Lost", d => { d.Copycat.Lose(); d.CopyKiller = false; }),
        new(TakePicture, BoardKind.Copycat, "Keep a picture of the scoreboard", _ => { }),
        new("winloss.win", BoardKind.WinLoss, "Won", d => d.Wins = Up(d.Wins)), new("winloss.lose", BoardKind.WinLoss, "Lost", d => d.Losses = Up(d.Losses)), new("winloss.clear", BoardKind.WinLoss, "Back to 0", d => d.Wins = d.Losses = 0),
        new("score.a", BoardKind.Scoreboard, "Left +1", d => d.ScoreA = Up(d.ScoreA)), new("score.b", BoardKind.Scoreboard, "Right +1", d => d.ScoreB = Up(d.ScoreB)), new("score.clear", BoardKind.Scoreboard, "Back to 0", d => d.ScoreA = d.ScoreB = 0),
        new("cup.a", BoardKind.Tournament, "Left wins the round", d => Round(d, 0)), new("cup.b", BoardKind.Tournament, "Right wins the round", d => Round(d, 1)), new("cup.clear", BoardKind.Tournament, "New match", d => d.Rounds = []),
        new("scrim.a", BoardKind.Scrims, "We won", d => { d.ScrimA = Up(d.ScrimA); d.ScrimKiller = !d.ScrimKiller; }), new("scrim.b", BoardKind.Scrims, "They won", d => { d.ScrimB = Up(d.ScrimB); d.ScrimKiller = !d.ScrimKiller; }),
        new("scrim.side", BoardKind.Scrims, "Change sides", d => d.ScrimKiller = !d.ScrimKiller), new("scrim.clear", BoardKind.Scrims, "Back to 0", d => d.ScrimA = d.ScrimB = 0),
        new("cast.hook", BoardKind.Broadcast, "Hook", d => d.CastHooks = Math.Min(12, d.CastHooks + 1)), new("cast.gen", BoardKind.Broadcast, "Generator done", d => d.CastGens = Math.Max(0, d.CastGens - 1)),
        new("cast.kill", BoardKind.Broadcast, "Kill", d => d.CastKills = Math.Min(4, d.CastKills + 1)), new("cast.a", BoardKind.Broadcast, "Left +1", d => d.CastScoreA = Up(d.CastScoreA)), new("cast.b", BoardKind.Broadcast, "Right +1", d => d.CastScoreB = Up(d.CastScoreB)),
        new("cast.next", BoardKind.Broadcast, "Next round, change sides", d => (d.CastHooks, d.CastGens, d.CastKills, d.CastAKills) = (0, 5, 0, !d.CastAKills)),
        new("ladder.win", BoardKind.Ladder, "Won", d => { d.LadderWins = Up(d.LadderWins); d.LadderLast = Lately(d.LadderLast + "W"); }), new("ladder.lose", BoardKind.Ladder, "Lost", d => { d.LadderLosses = Up(d.LadderLosses); d.LadderLast = Lately(d.LadderLast + "L"); }),
        new(SpinKillers, BoardKind.KillerWheel, "Spin", _ => { }), new(SpinSurvivors, BoardKind.SurvivorWheel, "Spin", _ => { }),
    ];

    /// <summary>All that can have a key: the actions, and showing or hiding each board.</summary>
    public static readonly (string Id, BoardKind Kind, string Text)[] Keyed = [.. Kinds.SelectMany(k => Actions.Where(a => a.Kind == k).Select(a => (a.Id, k, a.Text)).Append((k + Show, k, "Show or hide")))];

    public static string Lately(string? all) => new([.. (all ?? "").Where(c => c is 'W' or 'L').TakeLast(10)]);
    private static int Up(int n) => Math.Min(Most, n + 1);

    /// <summary>Fills the round that is on, or adds one. A match that is over takes no more.</summary>
    private static void Round(BoardData d, int winner)
    {
        if (d.CupWinner is not null) return;
        var open = d.Rounds.FindIndex(r => r.Winner is null);
        if (open >= 0) d.Rounds[open] = d.Rounds[open] with { Winner = winner };
        else if (d.Rounds.Count < d.BestOf) d.Rounds.Add(new("", "", winner));
    }

    public void Do(string id)
    {
        if (Actions.FirstOrDefault(a => a.Id == id) is { } action) Change(action.Do);
    }

    /// <summary>Anything that Undo takes back.</summary>
    public void Change(Action<BoardData> what)
    {
        _before.AddLast(JsonSerializer.Deserialize<BoardData>(JsonSerializer.Serialize(Data))!);
        if (_before.Count > MostSteps) _before.RemoveFirst();
        what(Data);
    }

    /// <summary>A name or a title: Undo takes back what was counted, not what was written in between.</summary>
    public void Edit(Action<BoardData> what)
    {
        what(Data);
        foreach (var older in _before) what(older);
    }

    [JsonIgnore] public bool CanUndo => _before.Count > 0;

    public void Undo()
    {
        if (_before.Last is not { } last) return;
        _before.RemoveLast();
        Data = last.Value;
    }

    /// <returns>Who it stops at, and all who were on it; null when nobody is left.</returns>
    public (string Name, IReadOnlyList<string> From)? Spin(bool killers, Random random)
    {
        IReadOnlyList<string> pool = killers ? Data.KillerPool : Data.SurvivorNames;
        var from = (killers ? Data.KillersNow : Data.SurvivorWheel).Left(pool);
        if (from.Count == 0) return null;
        string? name = null;
        Change(d => name = (killers ? d.KillersNow : d.SurvivorWheel).Spin(pool, random));
        return (name!, from);
    }

    internal Boards Checked()
    {
        Frames = (Frames ?? []).Where(f => f.Value is not null && Kinds.Any(k => k.ToString() == f.Key)).ToDictionary(f => f.Key, f => f.Value.Checked(Enum.Parse<BoardKind>(f.Key)));
        Data = (Data ?? new()).Checked();
        Pictures = (Pictures ?? []).Where(p => p.Value is { Length: > 0 and < 260 } && Clean(p.Key, 40) == p.Key).Take(200).ToDictionary(p => p.Key, p => p.Value);
        Keys = (Keys ?? []).Where(k => Keyed.Any(a => a.Id == k.Key) && k.Value is { Length: > 0 }).ToDictionary(k => k.Key, k => k.Value);
        return this;
    }

    public static string Clean(string? text, int most)
    {
        var s = new string([.. (text ?? "").Where(c => !char.IsControl(c) && c is not ('\u200e' or '\u200f' or (>= '\u202a' and <= '\u202e') or (>= '\u2066' and <= '\u2069')))]).Trim();
        return s.Length <= most ? s : s[..(char.IsHighSurrogate(s[most - 1]) ? most - 1 : most)].Trim();
    }

    internal static List<string> Names(IEnumerable<string?>? names) => [.. (names ?? []).Select(n => Clean(n, 40)).Where(n => n.Length > 0).Distinct().Take(300)];
}

/// <summary>Countdowns for perks and powers, to pick from. The seconds are those of the highest level, from the game's own data in December 2026.</summary>
public static class PerkTimers
{
    public static readonly (string Name, int Seconds, string When)[] All =
    [
        ("Borrowed Time", 20, "at the unhook, with the protection everybody gets"), ("Unhook protection", 10, "at the unhook"), ("Decisive Strike", 60, "at the unhook"), ("Off the Record", 40, "at the unhook"),
        ("Made for This", 10, "when an injured survivor has healed another"), ("We're Gonna Live", 10, "when a survivor is healed from the ground"), ("Corrupt Intervention", 120, "at the start of the trial"),
        ("Dragon's Grip", 30, "when the killer damages a generator"), ("Dead Man's Switch", 40, "at the hook"), ("Bamboozle", 16, "when the killer vaults a window"), ("Reassurance", 30, "when it is used"),
        ("Hook stage", 70, "at the hook"), ("Victor", 30, "when he latches on"), ("Wiggle", 16, "when the killer picks somebody up"), ("Blood Fury", 60, "when the Oni starts it"),
    ];
}
