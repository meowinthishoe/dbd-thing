using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class BoardTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 18, 0, 0);

    private static string Big(Boards b, BoardKind kind) => string.Join("|", BoardContent.Of(kind, b.Data, Now).Cells.Where(c => c.Main).Select(c => c.Value));

    [Fact]
    public void Streaks_are_counted_for_each_killer_and_way_and_can_be_taken_back()
    {
        var b = new Boards();
        for (var i = 0; i < 3; i++) b.Do("killer.win");
        b.Data.Killer = "The Nurse";
        b.Do("killer.win");
        Assert.Equal("1", Big(b, BoardKind.KillerStreak));
        b.Data.Killer = "The Trapper";
        b.Do("killer.lose");
        Assert.Equal((0, 3), (b.Data.KillerCount.Now, b.Data.KillerCount.Best));
        b.Undo();
        Assert.Equal((3, 3), (b.Data.KillerCount.Now, b.Data.KillerCount.Best));
        b.Data.Way = "3 out";
        b.Do("survivor.win");
        Assert.Equal((1, 0), (b.Data.Survivors["3 out"].Now, b.Data.Survivors.GetValueOrDefault("Solo escapes")?.Now ?? 0));
        while (b.CanUndo) b.Undo();
        Assert.Equal(0, b.Data.KillerCount.Now);
        b.Undo();                                              // nothing left, and nothing happens

        b.Do("winloss.win");
        b.Edit(d => d.WinTitle = "Evening");
        b.Undo();
        Assert.Equal((0, "Evening"), (b.Data.Wins, b.Data.WinTitle));       // the title was only written
    }

    [Fact]
    public void All_killers_goes_on_to_the_next_one_and_starts_over()
    {
        var b = new Boards();
        b.Data.KillerWheel.Out = [.. b.Data.KillerNames.Skip(3)];
        b.Data.Killer = b.Data.KillerNames[1];
        b.Do("all.win");
        Assert.Equal((b.Data.KillerNames[0], 1), (b.Data.Killer, b.Data.AllCount));
        b.Do("all.win");
        b.Do("all.win");
        b.Do("all.win");                                        // done already: does not count twice
        Assert.Equal("3 / 3", Big(b, BoardKind.AllKillers));
        b.Do("all.lose");
        Assert.Equal((0, 3, 2), (b.Data.AllCount, b.Data.AllBest, b.Data.AllTries));
    }

    [Fact]
    public void A_tournament_ends_with_the_deciding_round()
    {
        var b = new Boards();
        (b.Data.CupA, b.Data.CupB, b.Data.BestOf) = ("Ana", "Ben", 5);
        b.Data.Rounds = [new("The Nurse", "Coal Tower", null)];
        foreach (var id in new[] { "cup.a", "cup.b", "cup.a", "cup.a", "cup.a" }) b.Do(id);
        Assert.Equal((3, 1, 0, 4), (b.Data.CupWins(0), b.Data.CupWins(1), b.Data.CupWinner!.Value, b.Data.Rounds.Count));
        var shown = BoardContent.Of(BoardKind.Tournament, b.Data, Now);
        Assert.Equal(("Ana wins", 5, true, false), (shown.Sub, shown.Cells.Count, shown.Left!.Ahead, shown.Right!.Ahead));
        Assert.Equal(("Nurse, Coal Tower", "Ana"), (shown.Cells[0].Label, shown.Cells[0].Value));
    }

    [Fact]
    public void A_wheel_names_everybody_once()
    {
        var b = new Boards();
        var random = new Random(3);
        b.Data.SurvivorWheel.Out = ["Meg Thomas"];
        var seen = new List<string>();
        while (b.Spin(killers: false, random) is { } s) { Assert.Contains(s.Name, s.From); seen.Add(s.Name); }
        Assert.Equal(Roster.Survivors.Length - 1, seen.Distinct().Count());
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.DoesNotContain("Meg Thomas", seen);
        b.Data.SurvivorWheel.Note(seen[^1], "Escaped");
        Assert.Equal((seen[^1], "Escaped"), (b.Data.SurvivorWheel.Picks[0].Name, b.Data.SurvivorWheel.Picks[0].Result));
        b.Data.SurvivorWheel.PutBack(seen[0]);
        Assert.Equal(seen[0], b.Spin(killers: false, random)!.Value.Name);

        b.Data.AllDone = [.. b.Data.KillerNames.Skip(1)];
        b.Data.WheelFromAll = true;
        Assert.Equal(b.Data.KillerNames[0], b.Spin(killers: true, random)!.Value.Name);
        Assert.Null(b.Spin(killers: true, random));
        b.Data.WheelDuel = true;
        Assert.Contains(b.Spin(killers: true, random)!.Value.Name, Roster.Duelists);
    }

    [Fact]
    public void A_countdown_counts_down_and_then_says_so()
    {
        var d = new BoardData { EventTitle = "Cup", EventLive = "Go!", EventAt = Now.AddDays(2).AddHours(3).AddSeconds(5) };
        Assert.Equal(["2", "03", "00", "05"], BoardContent.Of(BoardKind.Countdown, d, Now).Cells.Select(c => c.Value));
        Assert.Equal(["00", "00", "01"], BoardContent.Of(BoardKind.Countdown, d, d.EventAt.Value.AddMilliseconds(-300)).Cells.Select(c => c.Value));
        Assert.Equal("Go!", BoardContent.Of(BoardKind.Countdown, d, d.EventAt.Value).Cells.Single().Value);
    }

    [Fact]
    public void A_crosshair_travels_as_a_code()
    {
        foreach (var (_, cross) in Crosshair.Usual) Assert.Equal(cross, Crosshair.From(" " + cross.Code + " "));
        foreach (var bad in new[] { null, "", "LX1", "LX1-6-4-2-0-10-GGGGGG", "LX1-600-4-2-0-10-4DFF7C", "LX1-6-4-2-0-12-4DFF7C", "LX1--6-4-2-0-10-4DFF7C", "LX2-6-4-2-0-10-4DFF7C" }) Assert.Null(Crosshair.From(bad));
    }

    [Fact]
    public void Every_action_does_something_and_every_board_has_content()
    {
        Assert.Equal(Boards.Keyed.Length, Boards.Keyed.Select(k => k.Id).Distinct().Count());
        Assert.InRange(Boards.Keyed.Length, Boards.Kinds.Length, 100);
        foreach (var a in Boards.Actions.Where(a => a.Id is not (Boards.SpinKillers or Boards.SpinSurvivors or Boards.TakePicture)))
        {
            var b = new Boards();
            foreach (var c in new[] { b.Data.KillerCount, b.Data.SurvivorCount, b.Data.Copycat }) c.Win();
            b.Data.Wins = b.Data.ScoreA = b.Data.ScrimA = 1;
            b.Data.Rounds = [new("", "", null)];
            var before = JsonSerializer.Serialize(b.Data);
            b.Do(a.Id);
            Assert.True(before != JsonSerializer.Serialize(b.Data), a.Id);
            b.Undo();
            Assert.Equal(before, JsonSerializer.Serialize(b.Data));
        }
        foreach (var kind in Boards.Kinds)
        {
            Assert.NotEmpty(Boards.Name(kind));
            var c = BoardContent.Of(kind, new BoardData(), Now);
            Assert.True(kind is BoardKind.Crosshair or BoardKind.KillerWheel or BoardKind.SurvivorWheel || c.Cells.Count > 0 || c.Left is not null, kind.ToString());
        }
    }

    [Fact]
    public void Themes_are_complete()
    {
        Assert.Equal(BoardTheme.All.Length, BoardTheme.All.Select(t => t.Name).Distinct().Count());
        foreach (var t in BoardTheme.All)
        {
            Assert.All(new[] { t.Ink, t.Quiet, t.Accent }, c => Assert.True(BoardFrame.IsColour(c), t.Name + c));
            Assert.All(new[] { t.Back, t.Back2, t.Edge }, c => Assert.Matches("^(#[0-9A-F]{8})?$", c));
            Assert.Contains(t.Shape, new[] { "card", "row", "tiles", "list", "plain" });
        }
    }

    [Fact]
    public void Damaged_settings_are_put_right_and_kept_ones_come_back()
    {
        var file = Path.Combine(Path.GetTempPath(), $"lantern-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """
                {"Boards":{"Frames":{"Ladder":{"On":true,"Theme":"?","Colour":"red","Size":9999,"Opacity":0},"Later":{},"WinLoss":null},"Keys":{"killer.win":"ctrl+alt+k","killer.lose":"Ctrl+Alt+K","nope":"F9","cup.a":"x"},
                "Data":{"Killer":"?","Way":"x","Killers":{"The Nurse":{"Now":5,"Best":2},"Nobody":{"Now":1},"The Oni":null},"BestOf":4,"Rounds":[null,{"Killer":null,"Map":"a\u202eb","Winner":7}],"Teams":[{"Name":"A"},{"Name":""},{"Name":"A"}],
                "KillerWheel":null,"SurvivorWheel":{"Out":null,"Picks":[null,{"Name":"Meg Thomas"}]},"Cross":{"Length":999,"Colour":"x"},"CastGens":-3,"OwnWays":["Duo with Ana","Solo escapes",""]}}}
                """);
            var s = Settings.Load(file);
            var (b, d) = (s.Boards, s.Boards.Data);
            Assert.False(s.FileUnusable);
            Assert.Equal((true, "Lantern", "", BoardFrame.Largest, 20), (b.Frame(BoardKind.Ladder).On, b.Frame(BoardKind.Ladder).Theme, b.Frame(BoardKind.Ladder).Colour, b.Frame(BoardKind.Ladder).Size, b.Frame(BoardKind.Ladder).Opacity));
            Assert.Equal(["Ladder"], b.Frames.Keys);
            Assert.Equal("Ctrl+Alt+K", Assert.Single(b.Keys).Value);
            Assert.Equal(("The Trapper", "Solo escapes", 5, 5), (d.Killer, d.Way, d.Killers["The Nurse"].Best, d.BestOf));
            Assert.Equal(new BoardRound("", "ab", null), Assert.Single(d.Rounds));
            Assert.Equal(("A", ""), (Assert.Single(d.Teams).Name, d.Teams[0].Logo));
            Assert.Equal((60, 0, "Duo with Ana", "Meg Thomas"), (d.Cross.Length, d.CastGens, Assert.Single(d.OwnWays), Assert.Single(d.SurvivorWheel.Picks).Name));

            b.Do("killer.win");
            b.Frame(BoardKind.KillerStreak).On = true;
            d.EventAt = Now;
            s.Save(file);
            var again = Settings.Load(file).Boards;
            Assert.Equal(JsonSerializer.Serialize(b), JsonSerializer.Serialize(again));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Added_timers_find_a_row_and_move_up()
    {
        var now = TimeSpan.Zero;
        var t = new Timers(() => now);
        Assert.Equal([0, 1, 2], t.InRows(3));
        t.StartOrStop(2, 60);
        t.StartOrStop(9, 90);
        Assert.Equal([2, 9, null, null, null, null], t.InRows(10));
        t.Remove(2);
        Assert.Equal([8, null, null, null, null, null], t.InRows(9));
        Assert.Equal("1:30", Timers.Text(t.Left(8)!.Value));
        Assert.All(PerkTimers.All, p => Assert.True(p.Name == Lobby.CleanName(p.Name) && p.Seconds is >= TimerSetup.Shortest and <= TimerSetup.Longest, p.Name));
    }

    [Fact]
    public void The_second_run_is_told_how_much_is_missing()
    {
        var now = TimeSpan.Zero;
        var d = new Duel(() => now);
        d.StartOrStop();
        Assert.Null(d.Missing(0));                              // nothing to beat yet
        now += TimeSpan.FromSeconds(60);
        d.StartOrStop();
        now += TimeSpan.FromSeconds(5);
        d.StartOrStop();
        now += TimeSpan.FromSeconds(45);
        Assert.Equal((null, 15.0), (d.Missing(0), d.Missing(1)!.Value.TotalSeconds));
        now += TimeSpan.FromSeconds(16);
        Assert.Null(d.Missing(1));
        Assert.True(d.Ahead(1));
    }
}
