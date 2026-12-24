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
        Assert.Equal("Ana 1 : 1 Player 2\n1.  0:41.50 - 1:00.00\n2.  1:15.25 - 0:03.00", _duel.Result("Ana", ""));
        for (var i = 0; i < 40; i++) { Run(2); Run(1); }
        Assert.Equal(Duel.MostRounds, _duel.Rounds.Count);
        Assert.True(_duel.State("", "").IsSound);
    }

    [Fact]
    public void The_other_player_sees_the_same()
    {
        var there = new Duel(() => _now);
        _duel.FirstTo = 3;
        Run(12.5);
        there.Take(_duel.State("Ana", "Ben"));
        Assert.Equal((1, 3, TimeSpan.FromSeconds(12.5)), (there.Turn, there.FirstTo, there.Time(0)));
        _now += TimeSpan.FromSeconds(5);
        there.StartOrStop();                                    // the other one runs, and their PC measures
        var started = there.State("Ana", "Ben");
        _now += TimeSpan.FromSeconds(1);                        // on its way
        _duel.Take(started);
        _now += TimeSpan.FromSeconds(20);
        Assert.Equal(TimeSpan.FromSeconds(20), _duel.Time(1));  // a little behind
        _duel.Correct(0, 1);
        there.Take(_duel.State("Ana", "Ben"));                  // news about the score does not move the clock that counts
        Assert.Equal((TimeSpan.FromSeconds(21), 1), (there.Time(1), there.Score(0)));
        there.StartOrStop();
        _duel.Take(there.State("Ana", "Ben"));
        Assert.Equal((TimeSpan.FromSeconds(21), 1, 1), (_duel.Time(1), _duel.Score(0), _duel.Score(1)));
    }

    [Fact]
    public void Both_pressing_at_the_end_of_a_run_stops_it_once()
    {
        var there = new Duel(() => _now);
        _duel.StartOrStop();
        there.Take(_duel.State("", ""));
        _now += TimeSpan.FromSeconds(30);
        _duel.StartOrStop();
        there.Take(_duel.State("", ""));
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
        var good = _duel.State("", "");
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
}
