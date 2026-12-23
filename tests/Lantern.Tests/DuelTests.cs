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
