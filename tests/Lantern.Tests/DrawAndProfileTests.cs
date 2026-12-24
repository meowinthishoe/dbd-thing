using System.Net;
using System.Text;
using Lantern.Core;

namespace Lantern.Tests;

public class DrawAndProfileTests
{
    private static MapInfo Map(string id) => MapCatalog.ById(id)!;

    [Fact]
    public void Only_the_numbered_layouts_are_for_custom_games()
    {
        var old = MapCatalog.All.Where(m => m.CustomOnly).Select(m => m.Id).ToList();
        Assert.Equal(13, old.Count);                            // as marked on the callouts page in December 2026
        Assert.Contains("coal-tower-ii", old);
        Assert.DoesNotContain("badham-preschool-i", old);
        Assert.DoesNotContain(MapDraw.Pool(null), m => m.CustomOnly);
        Assert.Equal(["coal-tower-ii"], MapDraw.Pool(["coal-tower-ii", "gone"]).Select(m => m.Id));
    }

    [Fact]
    public void Players_take_turns_to_ban_and_one_map_is_left()
    {
        var pool = MapDraw.Pool(["coal-tower", "dead-sands", "the-game"]);
        var draw = new MapDraw();
        Assert.True(draw.Ban(Map("coal-tower"), pool, 2));
        Assert.Equal((0, 1), (draw.BannedBy(Map("coal-tower")), draw.Next(2)));
        Assert.True(draw.Ban(Map("dead-sands"), pool, 2));
        Assert.Equal(1, draw.BannedBy(Map("dead-sands")));
        Assert.False(draw.Ban(Map("the-game"), pool, 2));
        for (var i = 0; i < 5; i++) Assert.Equal("the-game", draw.Draw(pool)!.Id);

        Assert.True(draw.Ban(Map("coal-tower"), pool, 2));      // taken back: the first player is behind again
        Assert.Null(draw.BannedBy(Map("coal-tower")));
        Assert.Equal(0, draw.Next(2));
        draw.ClearBans();
        Assert.Equal(3, draw.Left(pool).Count);
    }

    [Fact]
    public void Never_the_same_map_twice_in_a_row_and_none_from_an_empty_pool()
    {
        var pool = MapDraw.Pool(["coal-tower", "dead-sands", "the-game"]);
        var draw = new MapDraw();
        var seen = new HashSet<string>();
        string? before = null;
        for (var i = 0; i < 200; i++)
        {
            var id = draw.Draw(pool)!.Id;
            Assert.NotEqual(before, id);
            seen.Add(before = id);
        }
        Assert.Equal(3, seen.Count);
        Assert.Null(new MapDraw().Draw([]));
    }

    [Fact]
    public void A_profile_brings_back_what_is_shown_and_nothing_else()
    {
        var s = new Settings { MapStyle = "empty", MapSize = 50, DuelOn = true, PlayerName = "Ana", GeminiKey = "secret", MapKeys = "Ctrl+Alt+K" }.Checked();
        var profile = Profile.Keep(s, " 1v1 ")!;
        Assert.Equal("1v1", profile.Name);
        Assert.True(profile.Fits(s));
        Assert.DoesNotContain(profile.Values, v => v.Key.Contains("Key", StringComparison.Ordinal) || v.Key.Contains("Name", StringComparison.Ordinal) && v.Key != nameof(Settings.MapNames));

        (s.MapStyle, s.MapSize, s.DuelOn, s.PlayerName, s.GeminiKey, s.MapKeys) = ("dark", 20, false, "Ben", "other", "Ctrl+Alt+L");
        Assert.False(profile.Fits(s));
        profile.Use(s);
        Assert.Equal(("empty", 50, true, "Ben", "other", "Ctrl+Alt+L"), (s.MapStyle, s.MapSize, s.DuelOn, s.PlayerName, s.GeminiKey, s.MapKeys));
        Assert.True(s.Profiles.Single().Fits(s));

        s.MapSize = 30;
        Profile.Keep(s, "1V1");                                 // the same name in other letters: replaced
        Assert.Equal("1V1", Assert.Single(s.Profiles).Name);
        Assert.Null(Profile.Keep(s, "  "));
        for (var i = 0; i < 20; i++) Profile.Keep(s, "p" + i);
        Assert.Equal(Profile.Most, s.Profiles.Count);
    }

    [Fact]
    public void Profiles_and_the_pool_survive_the_file_also_a_damaged_one()
    {
        var path = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid() + ".json");
        try
        {
            var s = new Settings { MapSize = 44, DrawPool = ["coal-tower"], HideOldLayouts = true, NewsOn = true };
            Profile.Keep(s, "Normal");
            s.Save(path);
            var back = Settings.Load(path);
            back.MapSize = 20;
            back.Profiles.Single().Use(back);
            Assert.Equal((44, true, true, "coal-tower"), (back.MapSize, back.HideOldLayouts, back.NewsOn, back.DrawPool!.Single()));

            File.WriteAllText(path, """{"DrawPool":[null,"x"],"Profiles":[null,{"Name":null},{"Name":"a","Values":null},{"Name":"A"},{"Name":"b","Values":{"MapSize":9999,"MapStyle":"x","MapX":"left","MapY":null,"GeminiKey":"stolen"}}]}""");
            var odd = Settings.Load(path);
            Assert.False(odd.FileUnusable);
            Assert.Equal(["a", "b"], odd.Profiles.Select(p => p.Name));
            odd.Profiles[1].Use(odd);
            Assert.Equal((55, "classic", 100, 0, ""), (odd.MapSize, odd.MapStyle, odd.MapX, odd.MapY, odd.GeminiKey));
        }
        finally { File.Delete(path); }
    }

    private const string Shrine = """{"id":624,"perks":[{"id":"boilover","name":"Boil Over","character":"Kate Denson","shards":2000},{"id":"x","name":"No One Escapes Death","character":null},{"id":"y"}],"start":1797951600,"end":1798556399}""";
    private const string Events = """
        [{"event":"Old","type":"seasonalevent","name":"Old Event","multiplier":0,"start":1441929600,"end":1442016000},
         {"event":"ScoobyEvent2026","type":"seasonalevent","name":null,"multiplier":0,"start":1796745600,"end":1800979200},
         {"event":"Winter2026","type":"gamemode","name":"BONE CHILL","multiplier":0,"start":1796745600,"end":1799164800},
         {"event":"Bloodhunt","type":"bloodpoints","name":"BLOODHUNT!","multiplier":2,"start":1798400000,"end":1798700000},
         {"event":"Far","type":"gamemode","name":"Next Year","multiplier":0,"start":1810000000,"end":1811000000}]
        """;

    [Fact]
    public void Shrine_and_events_are_read()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1798000000);
        var news = News.Read(Shrine, Events);
        Assert.Equal([new ShrinePerk("Boil Over", "Kate Denson"), new ShrinePerk("No One Escapes Death", "")], news.Shrine);
        Assert.False(news.ShrineIsOver(now));
        Assert.True(news.ShrineIsOver(now.AddDays(8)));
        var around = news.Around(now);
        Assert.Equal(["BONE CHILL", "BLOODHUNT! (2x bloodpoints)"], around.Select(e => e.Name));
        Assert.StartsWith("until ", News.When(around[0], now));
        Assert.StartsWith("from ", News.When(around[1], now));
    }

    private sealed class Site(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Assert.Equal("Lantern", r.Headers.UserAgent.ToString());
            lock (Asked) Asked.Add(r.RequestUri!.ToString());
            return Task.FromResult(answer(r.RequestUri!.AbsolutePath));
        }
    }

    [Fact]
    public async Task Only_the_two_lists_are_asked_for_and_odd_answers_are_one_kind_of_problem()
    {
        static HttpResponseMessage Ok(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        var site = new Site(p => Ok(p.EndsWith("events", StringComparison.Ordinal) ? Events : Shrine));
        var news = await News.LoadAsync(new HttpClient(new GuardedHandler(new NetLog(), site)), default);
        Assert.Equal(2, news.Shrine.Count);
        Assert.Equal(["https://dbd.tricky.lol/api/events", "https://dbd.tricky.lol/api/shrine?includeperkinfo=1"], site.Asked.Order(StringComparer.Ordinal));

        foreach (var bad in new Func<HttpResponseMessage>[] { () => Ok("<html>"), () => Ok("{}"), () => Ok("[]"), () => Ok("[1]"), () => Ok("""{"perks":1,"end":"x"}"""), () => Ok("""{"perks":[],"end":99999999999999999}"""), () => new(HttpStatusCode.Forbidden) })
            await Assert.ThrowsAsync<HttpRequestException>(() => News.LoadAsync(new HttpClient(new GuardedHandler(new NetLog(), new Site(_ => bad()))), default));
    }
}
