using Lantern.Core;

namespace Lantern.Tests;

public class LayoutTests
{
    private static bool Overlap(PixelRect a, PixelRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    [Theory]
    [InlineData(0.02, 0.65, 0.3, 0.3)]
    [InlineData(0.02, 0.05, 0.3, 0.3)]
    [InlineData(0.7, 0.2, 0.3, 0.6)]
    public void Translations_never_cover_the_chat(double x, double y, double w, double h)
    {
        var game = new PixelRect(100, 50, 1920, 1080);
        var chat = new Area(x, y, w, h).On(game);
        var o = OverlayPlacement.Chat(game, chat);
        Assert.False(Overlap(o, chat));
        Assert.InRange(o.X, game.X, game.Right - o.Width);
    }

    [Fact]
    public void Map_stays_inside_the_game()
    {
        var game = new PixelRect(-1920, 0, 1920, 1080);
        foreach (var size in new[] { 15, 38, 55 })
            foreach (var turn in new[] { 0, 45, 90, 210 })
                foreach (var x in new[] { 0, 33, 100 })
                    foreach (var y in new[] { 0, 50, 100 })
                    {
                        var r = OverlayPlacement.Map(game, x, y, size, 1.6, turn, 16);
                        Assert.True(r.X >= game.X + 16 && r.Y >= game.Y + 16 && r.Right <= game.Right - 16 && r.Bottom <= game.Bottom - 16, $"{size} {turn} {x} {y}: {r}");
                    }
    }

    [Fact]
    public void Place_warns_when_it_hides_what_is_read()
    {
        var game = new PixelRect(0, 0, 1920, 1080);
        (bool, bool) At(string p) => OverlayPlacement.Covers(OverlayPlacement.Map(game, OverlayPlacement.Presets[p].X, OverlayPlacement.Presets[p].Y, 38, 0.9, 0, 18), game);
        Assert.Equal((false, false), At("TopRight"));
        Assert.Equal((false, false), At("MiddleRight"));
        Assert.Equal((false, false), At("TopLeft"));
        Assert.Equal((true, false), At("BottomLeft"));
        Assert.Equal((false, true), At("BottomRight"));
    }

    [Fact]
    public void A_quarter_turn_swaps_the_sides()
    {
        var (w, h) = OverlayPlacement.Turned(300, 400, 90);
        Assert.Equal((400, 300), (Math.Round(w), Math.Round(h)));
    }

    [Fact]
    public void Area_survives_another_resolution()
    {
        var a = Area.From(new PixelRect(192, 540, 384, 270), new PixelRect(0, 0, 1920, 1080));
        Assert.Equal(new PixelRect(256, 720, 512, 360), a.On(new PixelRect(0, 0, 2560, 1440)));
    }

    [Theory]
    [InlineData("""{"DailyLimit":300,"Service":"gemini"}""", 450)]
    [InlineData("""{"DailyLimit":300,"Service":"claude"}""", 300)]
    [InlineData("""{"DailyLimit":200,"Service":"gemini"}""", 200)]
    [InlineData("""{"DailyLimit":1000,"Service":"gemini"}""", 1000)]
    public void The_old_daily_limit_is_raised_once_unless_it_was_chosen(string stored, int expected)
    {
        Assert.Equal(450, new Settings().DailyLimit);
        var path = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid(), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllText(path, stored);
            var s = Settings.Load(path);
            Assert.Equal(expected, s.DailyLimit);
            s.DailyLimit = 300;                                                  // now it is a choice
            s.Service = "gemini";
            s.Save(path);
            Assert.Equal(300, Settings.Load(path).DailyLimit);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Settings_round_trip_and_damage()
    {
        var path = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid(), "settings.json");
        try
        {
            new Settings { MapStyle = "dark", ChatArea = new Area(.1, .2, .3, .4), Language = "German" }.Save(path);
            var s = Settings.Load(path);
            Assert.Equal(("dark", new Area(.1, .2, .3, .4), "German"), (s.MapStyle, s.ChatArea, s.Language));
            File.WriteAllText(path, """{"MapSize":9999,"MapStyle":"x","MapX":400,"MapRotation":-90,"PlayerName":"<b>\u0007Al</b>","Language":"Klingon","GeminiKey":null,"ChatArea":{"X":5,"Y":1,"Width":1,"Height":1}}""");
            s = Settings.Load(path);
            Assert.Equal((55, "classic", 100, 270, "bAlb", "English", ""), (s.MapSize, s.MapStyle, s.MapX, s.MapRotation, s.PlayerName, s.Language, s.GeminiKey));
            Assert.False(s.ChatArea.IsUsable);
            File.WriteAllText(path, "{broken");
            s = Settings.Load(path);
            Assert.Equal(38, s.MapSize);
            s.Save(path);                                                        // the damaged file is put aside, not lost
            Assert.Equal("{broken", File.ReadAllText(path + ".old"));
            s.Save(path);
            Assert.Equal("{broken", File.ReadAllText(path + ".old"));
            Assert.False(Settings.Load(path).FileUnusable);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
