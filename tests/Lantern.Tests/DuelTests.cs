using Lantern.Core;

namespace Lantern.Tests;

public class DuelTests
{
    private TimeSpan _now = TimeSpan.FromHours(5);
    private readonly Duel _duel;

    public DuelTests() => _duel = new Duel(() => _now);

    private void Run(double seconds) { _duel.StartOrStop(); _now += TimeSpan.FromSeconds(seconds); _duel.StartOrStop(); }

    private (int, int) Score => (_duel.Score(0), _duel.Score(1));

    [Fact]
    public void One_key_plays_round_after_round()
    {
        Run(41.5);
        Assert.Equal((1, false, false), (_duel.Turn, _duel.Running, _duel.Finished));
        Assert.Equal((0, 0), Score);
        Run(60);
        Assert.True(_duel.Finished);
        Assert.Equal((0, 1), Score);
        Assert.Equal(("0:41.50", "1:00.00"), (Duel.Text(_duel.Time(0)), Duel.Text(_duel.Time(1))));       // stays to be read
        _duel.StartOrStop();
        Assert.Equal((0, true, TimeSpan.Zero), (_duel.Turn, _duel.Running, _duel.Time(1)));
        _now += TimeSpan.FromSeconds(90);
        _duel.StartOrStop();
        Run(3);
        Assert.Equal((1, 1), Score);
    }

    [Fact]
    public void The_second_run_shows_when_it_is_won()
    {
        Run(10);
        Assert.False(_duel.Ahead(0));                          // nothing to compare with yet
        _duel.StartOrStop();
        _now += TimeSpan.FromSeconds(9.99);
        Assert.False(_duel.Ahead(1));
        _now += TimeSpan.FromSeconds(0.02);
        Assert.True(_duel.Ahead(1));
        Assert.False(_duel.Ahead(0));
    }

    [Fact]
    public void Times_that_look_the_same_are_nobodys_round()
    {
        Run(12.341);
        Run(12.348);
        Assert.True(_duel.Finished);
        Assert.Equal((0, 0), Score);
    }

    [Fact]
    public void A_clock_started_for_the_wrong_player_goes_on_for_the_other()
    {
        _duel.StartOrStop();
        _now += TimeSpan.FromSeconds(4);
        _duel.Switch();
        _now += TimeSpan.FromSeconds(4);
        Assert.Equal((TimeSpan.Zero, TimeSpan.FromSeconds(8)), (_duel.Time(0), _duel.Time(1)));
        _duel.StartOrStop();
        Assert.Equal(0, _duel.Turn);
        _duel.StartOrStop();
        _duel.Switch();                                        // the other run is over: its time is not lost
        Assert.Equal((0, true, TimeSpan.FromSeconds(8)), (_duel.Turn, _duel.Running, _duel.Time(1)));
    }

    [Fact]
    public void A_run_can_be_done_again()
    {
        Run(2);
        _duel.Switch();
        Run(30);
        Assert.Equal((1, TimeSpan.FromSeconds(30)), (_duel.Turn, _duel.Time(0)));
        Run(20);
        Assert.Equal((1, 0), Score);
    }

    [Fact]
    public void After_a_round_the_other_player_can_begin()
    {
        Run(2);
        Run(1);
        _duel.Switch();
        Assert.Equal((1, false, TimeSpan.Zero), (_duel.Turn, _duel.Finished, _duel.Time(0)));
        Run(5);
        Assert.Equal(0, _duel.Turn);
        Run(4);
        Assert.Equal((1, 1), Score);
    }

    [Fact]
    public void Clearing_keeps_the_score_and_the_score_can_be_corrected()
    {
        Run(2);
        Run(1);
        _duel.StartOrStop();
        _duel.Clear();
        Assert.Equal((0, false, TimeSpan.Zero), (_duel.Turn, _duel.Running, _duel.Time(0)));
        Assert.Equal((1, 0), Score);
        _duel.Correct(0, -1);
        _duel.Correct(0, -1);
        _duel.Correct(1, 1);
        Assert.Equal((0, 1), Score);
        _duel.ClearScore();
        Assert.Equal((0, 0), Score);
    }

    [Fact]
    public void A_forgotten_clock_stops_counting_where_it_can_still_be_read()
    {
        Run(100_000);
        Assert.Equal("99:59.00", Duel.Text(_duel.Time(0)));
    }

    [Fact]
    public void So_many_rounds_win_the_match_and_the_next_key_begins_another()
    {
        _duel.FirstTo = 2;
        Run(5); Run(1);
        Assert.Null(_duel.Winner);
        Run(5); Run(5);                                         // nobody's round
        Run(1); Run(5);
        Run(9); Run(5);
        Assert.Equal((0, (2, 1), 4), (_duel.Winner, Score, _duel.Rounds.Count));
        Assert.Equal([0, null, 1, 0], _duel.Rounds.Select(r => r.Winner));
        _duel.StartOrStop();
        Assert.Equal((null, true, (0, 0), 0), (_duel.Winner, _duel.Running, Score, _duel.Rounds.Count));
        _duel.Undo();                                           // pressed by mistake: the result is back
        Assert.Equal((0, (2, 1), 4), (_duel.Winner, Score, _duel.Rounds.Count));
        _duel.Switch();
        Assert.Equal((1, (0, 0)), (_duel.Turn, Score));
    }

    [Fact]
    public void A_clock_stopped_by_mistake_goes_on_as_if_it_never_stood_still()
    {
        Run(10);
        _now += TimeSpan.FromSeconds(3);
        _duel.Undo();
        _now += TimeSpan.FromSeconds(2);
        Assert.Equal((0, true, TimeSpan.FromSeconds(15)), (_duel.Turn, _duel.Running, _duel.Time(0)));
        _duel.StartOrStop();
        Run(1);
        Assert.Equal((1, 0), Score);
        _duel.Undo();
        Assert.Equal((0, 0), Score);
        while (_duel.CanUndo) _duel.Undo();
        _duel.Undo();
        Assert.Equal((0, false, TimeSpan.Zero), (_duel.Turn, _duel.Running, _duel.Time(0)));
    }

    [Fact]
    public void The_result_can_be_copied()
    {
        Run(41.5); Run(60);
        Run(75.25); Run(3);
        Assert.Equal("Ana 1 : 1 Player 2\n1.  0:41.50 - 1:00.00\n2.  1:15.25 - 0:03.00", _duel.Result(["Ana", ""]));
        for (var i = 0; i < 40; i++) { Run(2); Run(1); }
        Assert.Equal(Duel.MostRounds, _duel.Rounds.Count);
        Assert.True(_duel.State(["", ""]).IsSound);
    }

    [Fact]
    public void The_other_player_sees_the_same()
    {
        var there = new Duel(() => _now);
        _duel.FirstTo = 3;
        Run(12.5);
        there.Take(_duel.State(["Ana", "Ben"]));
        Assert.Equal((1, 3, TimeSpan.FromSeconds(12.5)), (there.Turn, there.FirstTo, there.Time(0)));
        _now += TimeSpan.FromSeconds(5);
        there.StartOrStop();                                    // the other one runs, and their PC measures
        var started = there.State(["Ana", "Ben"]);
        _now += TimeSpan.FromSeconds(1);                        // on its way
        _duel.Take(started);
        _now += TimeSpan.FromSeconds(20);
        Assert.Equal(TimeSpan.FromSeconds(20), _duel.Time(1));  // a little behind
        _duel.Correct(0, 1);
        there.Take(_duel.State(["Ana", "Ben"]));                  // news about the score does not move the clock that counts
        Assert.Equal((TimeSpan.FromSeconds(21), 1), (there.Time(1), there.Score(0)));
        there.StartOrStop();
        _duel.Take(there.State(["Ana", "Ben"]));
        Assert.Equal((TimeSpan.FromSeconds(21), 1, 1), (_duel.Time(1), _duel.Score(0), _duel.Score(1)));
    }

    [Fact]
    public void Both_pressing_at_the_end_of_a_run_stops_it_once()
    {
        var there = new Duel(() => _now);
        _duel.StartOrStop();
        there.Take(_duel.State(["", ""]));
        _now += TimeSpan.FromSeconds(30);
        _duel.StartOrStop();
        there.Take(_duel.State(["", ""]));
        _now += TimeSpan.FromSeconds(0.4);
        there.StartOrStop();
        Assert.False(there.Running);
        _now += TimeSpan.FromSeconds(5);
        there.StartOrStop();
        Assert.True(there.Running);
    }

    [Fact]
    public void A_state_that_makes_no_sense_is_not_used()
    {
        var good = _duel.State(["", ""]);
        Assert.True(good.IsSound);
        foreach (var bad in new[]
                 {
                     good with { Turn = 2 }, good with { Times = [1] }, good with { Times = null! }, good with { Times = [-1, 0] }, good with { Score = [0, 100] }, good with { Done = [] },
                     good with { Rounds = [1] }, good with { Rounds = new long[62] }, good with { Elapsed = long.MaxValue }, good with { FirstTo = 99 }, good with { NameA = null! },
                     good with { Running = true, Done = [true, false] },
                 })
            Assert.False(bad.IsSound);
        Run(3);
        _duel.Take(good with { Turn = 7 });
        Assert.Equal(TimeSpan.FromSeconds(3), _duel.Time(0));
    }

    [Fact]
    public void Its_keys_never_take_one_that_is_used_already()
    {
        var s = new Settings { MapKeys = "F1", DuelSwitchKeys = "F2", DuelClearKeys = "F2", DuelSize = 900, DuelPlace = "Moon", DuelNameA = "a\nb" }.Checked();
        Assert.Equal("F1", s.MapKeys);
        Assert.Equal(6, new[] { s.MapKeys, s.ChatKeys, s.SearchKeys, s.DuelKeys, s.DuelSwitchKeys, s.DuelClearKeys }.Distinct().Count());
        Assert.Equal((16, "TopMiddle", "ab"), (s.DuelSize, s.DuelPlace, s.DuelNameA));
        s = new Settings().Checked();
        Assert.Equal((false, "F1", "F2", "F3"), (s.DuelOn, s.DuelKeys, s.DuelSwitchKeys, s.DuelClearKeys));
    }

    [Theory]
    [InlineData("TopLeft")]
    [InlineData("TopMiddle")]
    [InlineData("TopRight")]
    public void It_stays_on_the_screen_and_away_from_what_is_read(string place)
    {
        foreach (var game in new[] { new PixelRect(0, 0, 1920, 1080), new PixelRect(-2560, 40, 2560, 1440), new PixelRect(0, 0, 640, 900) })
            foreach (var size in new[] { 5, 8, 16 })
            {
                var r = OverlayPlacement.Duel(game, place, size, 6.6);
                Assert.True(r.X >= game.X && r.Right <= game.Right && r.Y >= game.Y, $"{r} in {game}");
                foreach (var read in new[] { Area.MapName, Area.MainMenu, Area.MenuButton }) Assert.True(r.Bottom < read.On(game).Y);
            }
    }

    // ---------------------------------------------------------------- winner stays

    private static readonly string[] Four = ["Ana", "Ben", "Cy", "Dee"];
    private string Seats => string.Join(" ", new[] { _duel.On(0), _duel.On(1) }.Concat(_duel.Waiting).Select(p => Four[p]));

    [Fact]
    public void The_winner_stays_and_the_next_in_line_comes_in()
    {
        _duel.SetPlayers(4);
        Run(10);
        Run(20);                                               // Ben wins
        Assert.Equal("Ana Ben Cy Dee", Seats);                 // the result stays to be read
        Assert.Equal((2, 0), _duel.Change);
        Run(30);
        Assert.Equal("Cy Ben Dee Ana", Seats);
        Run(5);                                                // Cy wins
        Run(7);
        Assert.Equal("Cy Dee Ana Ben", Seats);
        Run(7);                                                // nobody's round: the same two again
        Assert.Null(_duel.Change);
        Run(1);
        Assert.Equal("Cy Dee Ana Ben", Seats);
        Assert.Equal([0, 1, 1, 0], Enumerable.Range(0, 4).Select(_duel.ScoreOf));
        Assert.Equal((1, 0), Score);                           // of the two who play
        Assert.Equal("Ben 1, Cy 1, Ana 0, Dee 0\n1.  Ana 0:10.00 - 0:20.00 Ben\n2.  Cy 0:30.00 - 0:05.00 Ben\n3.  Cy 0:07.00 - 0:07.00 Dee", _duel.Result(Four));
    }

    [Fact]
    public void Undo_brings_the_former_players_back()
    {
        _duel.SetPlayers(3);
        Run(10);
        Run(20);
        _duel.StartOrStop();
        Assert.Equal("Cy Ben Ana", Seats);
        _duel.Undo();
        Assert.Equal("Ana Ben Cy", Seats);
        Assert.True(_duel.Finished);
        _duel.Undo();                                          // and Ben's run goes on
        Assert.Equal((true, 0), (_duel.Running, _duel.ScoreOf(1)));
    }

    [Fact]
    public void A_match_of_three_ends_and_the_next_begins_with_the_next_in_line()
    {
        _duel.SetPlayers(3);
        _duel.FirstTo = 2;
        Run(1); Run(2);
        Run(1); Run(2);
        Assert.Equal((1, "Cy Ben Ana"), (_duel.Winner, Seats));
        _duel.StartOrStop();
        Assert.Equal(("Ana Ben Cy", 0, 0), (Seats, _duel.ScoreOf(1), _duel.Rounds.Count));
    }

    [Fact]
    public void The_number_of_players_can_change_in_between()
    {
        Run(1); Run(2);
        _duel.SetPlayers(3);
        Assert.Equal(("Ana Ben Cy", 1), (Seats, _duel.ScoreOf(1)));
        Run(3); Run(2);                                        // Cy beats Ben
        _duel.StartOrStop();
        Assert.Equal("Cy Ana Ben", Seats);
        _duel.SetPlayers(2);                                   // Cy goes home
        Assert.Equal(("Ana Ben", false, 1), (Seats, _duel.Running, _duel.Rounds.Count));
        Assert.False(_duel.CanUndo);
        _duel.Correct(2, 1);                                   // a button for somebody who is gone
        Assert.Equal((0, 1), Score);
    }

    [Fact]
    public void Three_players_arrive_as_they_are_and_older_versions_see_who_plays()
    {
        _duel.SetPlayers(3);
        Run(10); Run(20);
        _duel.StartOrStop();
        var s = System.Text.Json.JsonSerializer.Deserialize<DuelState>(System.Text.Json.JsonSerializer.Serialize(_duel.State(Four)))!;
        Assert.True(s.IsSound);
        Assert.Equal(("Cy", "Ben", 0, 1), (s.NameA, s.NameB, s.Score[0], s.Score[1]));
        var other = new Duel(() => _now);
        other.Take(s);
        Assert.Equal((3, 2, 1, true), (other.Players, other.On(0), other.On(1), other.Running));
        Assert.Equal(_duel.Rounds, other.Rounds);
        Assert.Null(new Duel(() => _now).State(Four).Order);   // two players send what they always did
        foreach (var bad in new[] { s with { Order = [0, 1] }, s with { Order = [0, 1, 1] }, s with { Order = [0, 1, 7] }, s with { Names = null }, s with { Names = ["a", "b", null!] }, s with { Wins = [1, 2] }, s with { Wins = [1, 2, 200] }, s with { Who = [0, 9] }, s with { Who = null } })
            Assert.False(bad.IsSound);
    }

    [Fact]
    public void A_countdown_comes_before_the_clock()
    {
        var now = TimeSpan.FromHours(1);
        var duel = new Duel(() => now) { CountDown = true };
        duel.StartOrStop();
        Assert.Equal((3, true, TimeSpan.Zero), (duel.Count, duel.Running, duel.Time(0)));
        now += TimeSpan.FromSeconds(2.5);
        Assert.Equal((1, TimeSpan.Zero), (duel.Count, duel.Time(0)));

        var state = duel.State(["", ""]);                                   // the other player sees the same number
        Assert.Equal(-500, state.Elapsed);
        Assert.True(state.IsSound);
        Assert.False((state with { Elapsed = -3001 }).IsSound);
        Assert.False((state with { Running = false }).IsSound);
        var other = new Duel(() => now);
        other.Take(state);
        Assert.Equal(1, other.Count);

        now += TimeSpan.FromSeconds(5.5);
        Assert.Equal((0, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)), (duel.Count, duel.Time(0), other.Time(0)));
        other.Take(duel.State(["", ""]));                                   // said once more: nothing jumps, nothing to undo
        Assert.Equal(TimeSpan.FromSeconds(5), other.Time(0));
        duel.StartOrStop();
        Assert.Equal((1, false), (duel.Turn, duel.Running));

        duel.StartOrStop();                                                 // pressed again before it begins: as if nothing had been
        now += TimeSpan.FromSeconds(1);
        duel.StartOrStop();
        Assert.Equal((0, 1, false, false), (duel.Count, duel.Turn, duel.Running, duel.Done(1)));
        Assert.Empty(duel.Rounds);

        duel.CountDown = false;
        duel.StartOrStop(); now += TimeSpan.FromSeconds(4); duel.StartOrStop();
        duel.CountDown = true;
        duel.StartOrStop();                                                 // the next round, cancelled: the times of the last one are back
        duel.StartOrStop();
        Assert.True(duel.Finished);
        Assert.Equal(TimeSpan.FromSeconds(4), duel.Time(1));
    }
}
