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
        foreach (var c in Settings.Corners)
        {
            var r = OverlayPlacement.Map(game, c, 38, 0.9, 16);
            Assert.True(r.X >= game.X && r.Y >= game.Y && r.Right <= game.Right && r.Bottom <= game.Bottom, c);
        }
    }

    [Fact]
    public void Area_survives_another_resolution()
    {
        var a = Area.From(new PixelRect(192, 540, 384, 270), new PixelRect(0, 0, 1920, 1080));
        Assert.Equal(new PixelRect(256, 720, 512, 360), a.On(new PixelRect(0, 0, 2560, 1440)));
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
            File.WriteAllText(path, """{"MapSize":9999,"MapStyle":"x","MapCorner":null,"Language":"Klingon","GeminiKey":null,"ChatArea":{"X":5,"Y":1,"Width":1,"Height":1}}""");
            s = Settings.Load(path);
            Assert.Equal((55, "classic", "TopRight", "English", ""), (s.MapSize, s.MapStyle, s.MapCorner, s.Language, s.GeminiKey));
            Assert.False(s.ChatArea.IsUsable);
            File.WriteAllText(path, "{broken");
            Assert.Equal(38, Settings.Load(path).MapSize);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
