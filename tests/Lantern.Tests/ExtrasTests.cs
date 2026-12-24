using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class TimersTests
{
    private TimeSpan _now = TimeSpan.FromHours(5);

    [Fact]
    public void One_key_starts_and_stops_a_countdown()
    {
        var timers = new Timers(() => _now);
        Assert.False(timers.Any);
        timers.StartOrStop(0, 60);
        timers.StartOrStop(2, 10);
        _now += TimeSpan.FromSeconds(9.5);
        Assert.Equal(("51", null, "1"), (Timers.Text(timers.Left(0)!.Value), timers.Left(1), Timers.Text(timers.Left(2)!.Value)));
        timers.StartOrStop(0, 60);
        Assert.Null(timers.Left(0));
        _now += TimeSpan.FromSeconds(1);
        Assert.Equal(TimeSpan.Zero, timers.Left(2));            // stays a moment
        timers.StartOrStop(2, 10);                              // over: the key starts it again
        Assert.Equal("10", Timers.Text(timers.Left(2)!.Value));
        _now += TimeSpan.FromSeconds(14);
        Assert.False(timers.Any);
        Assert.Equal(("1:00", "10:00", "1:01"), (Timers.Text(TimeSpan.FromSeconds(60)), Timers.Text(TimeSpan.FromSeconds(600)), Timers.Text(TimeSpan.FromSeconds(60.2))));
    }

    [Fact]
    public void They_are_off_and_every_key_is_its_own()
    {
        var s = new Settings().Checked();
        Assert.False(s.TimersOn);
        Assert.Equal(["F5", "F6", "F7"], s.Timers.Select(t => t.Keys));
        // somebody who has every F key in use already
        s = new Settings { MapKeys = "F1", ChatKeys = "F2", SearchKeys = "F3", ReplyKeys = "F4", Timers = [new() { Keys = "F1", Seconds = 0 }, null!, new() { Keys = "F9", Name = "a\nb", Seconds = 9999 }, new(), new(), new()] }.Checked();
        var keys = s.Timers.Select(t => t.Keys).Concat([s.MapKeys, s.ChatKeys, s.SearchKeys, s.ReplyKeys, s.DuelKeys, s.DuelSwitchKeys, s.DuelClearKeys, s.DuelUndoKeys]).ToList();
        Assert.Equal(11, keys.Distinct().Count());
        Assert.All(keys, k => Assert.NotNull(Shortcut.Parse(k)));
        Assert.Equal((3, 1, 600, "ab"), (s.Timers.Count, s.Timers[0].Seconds, s.Timers[1].Seconds, s.Timers[1].Name));
    }

    [Fact]
    public void They_never_cover_what_is_read_or_the_1v1()
    {
        foreach (var game in new[] { new PixelRect(0, 0, 1920, 1080), new PixelRect(-2560, 40, 2560, 1440), new PixelRect(0, 0, 640, 900) })
            foreach (var right in new[] { false, true })
                foreach (var size in new[] { 3, 4, 6 })
                {
                    var r = OverlayPlacement.Timers(game, right, size, Timers.Count, 1.6);
                    Assert.True(r.X >= game.X && r.Right <= game.Right, $"{r} in {game}");
                    foreach (var read in new[] { Area.MapName, Area.MainMenu, Area.MenuButton }) Assert.True(r.Bottom < read.On(game).Y, $"{r} in {game}");
                    foreach (var place in new[] { "TopLeft", "TopRight" }) Assert.True(OverlayPlacement.Duel(game, place, 16, 6.6).Bottom <= r.Y + 1);
                }
    }
}

public class PhraseTests
{
    [Fact]
    public void Each_language_is_asked_for_once()
    {
        var p = new Phrase { Text = "gg" };
        Assert.Null(p.In("Russian", "English"));
        p.Keep("Russian", "English", new Reply("хорошая игра", "good game"));
        Assert.Equal("хорошая игра", p.In("Russian", "English")!.Text);
        Assert.Null(p.In("Russian", "German"));                 // what it says would be in the wrong language
        Assert.Equal("gg", p.In("English", "English")!.Text);   // nothing to translate
    }

    [Fact]
    public void There_are_a_few_to_begin_with_and_removed_ones_stay_away()
    {
        var s = new Settings().Checked();
        Assert.NotEmpty(s.Phrases!);
        s.Phrases!.Clear();
        Assert.Empty(JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!.Checked().Phrases!);
        Assert.True(Phrases.Add(s.Phrases, " one \n more? ", "Polish", "English", new Reply("jeszcze jeden?", "one more?")));
        Assert.False(Phrases.Add(s.Phrases, "One more?"));
        Assert.False(Phrases.Add(s.Phrases, "  "));
        var again = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!.Checked().Phrases!;
        Assert.Equal("one more?", Assert.Single(again).Text);
        Assert.Equal("jeszcze jeden?", again[0].In("Polish", "English")!.Text);
        for (var i = 0; i < 30; i++) Phrases.Add(again, "phrase " + i);
        Assert.Equal(Phrases.Most, again.Count);
    }

    [Fact]
    public void A_damaged_list_does_no_harm()
    {
        var s = JsonSerializer.Deserialize<Settings>("""{"Phrases":[null,{"Text":null},{"Text":"a","Said":null},{"Text":"b","Said":{"x":null,"y":{"Text":"","Back":""},"z":{"Text":"c"}}}],"GameWords":[null,{"Text":null,"Means":"button"},{"Text":"X","Means":"menu"},{"Text":"LOS","Means":"button"}],"GameLanguage":"../x","Timers":null}""")!.Checked();
        Assert.Equal(["a", "b"], s.Phrases!.Select(p => p.Text));
        Assert.Equal("c", Assert.Single(s.Phrases![1].Said).Value.Text);
        Assert.Equal("LOS", Assert.Single(s.GameWords).Text);
        Assert.Equal("", s.GameLanguage);
        Assert.Equal(3, s.Timers.Count);
    }
}

public class GameWordsTests
{
    private static GameWords Words(params (string Text, string Means)[] words) => new(words.Select(w => new TaughtWord(w.Text, w.Means)));

    [Fact]
    public void A_map_taught_once_is_known_with_all_its_layouts()
    {
        var w = Words(("Kohleturm", "coal-tower"), ("煤塔", "coal-tower"), ("Башня смерти", "dead-sands"));
        Assert.Equal("coal-tower", w.Map(["KOHLETURM", "DAS ANWESEN"])!.Map.Id);
        Assert.Equal("coal-tower-ii", w.Map(["KOHLETURM Il"])!.Map.Id);
        Assert.Equal("coal-tower-ii", w.Map(["煤 塔 II"])!.Map.Id);
        Assert.Equal("dead-sands", w.Map(["БАШНЯ", "СМЕРТИ"])!.Map.Id);
        Assert.Equal("coal-tower", w.Map(["KOHLETUPM"])!.Map.Id);                           // one letter misread
        Assert.Null(w.Map(["KOHLE", "TURMUHR"]));
        Assert.Equal("dead-sands", w.Map(["DEAD SANDS"])!.Map.Id);                          // English goes on working
        Assert.False(w.Map(["KOHLETURM"])!.RealmSeen);                                      // so it takes two looks
    }

    [Fact]
    public void A_layout_taught_with_its_number_stands_for_the_others()
    {
        var w = Words(("Kohleturm II", "coal-tower-ii"));
        Assert.Equal(("coal-tower", "coal-tower-ii"), (w.Map(["KOHLETURM"])!.Map.Id, w.Map(["KOHLETURM II"])!.Map.Id));
    }

    [Fact]
    public void Buttons_and_menus_can_be_taught()
    {
        var w = Words(("BEREIT", "button"), ("NICHT BEREIT", "button"), ("LADEN", "menu"), ("ARCHIV", "menu"));
        foreach (var good in new[] { "BEREIT", "O BEREIT", "bereit !", "NICHT BEREIT", "READY" }) Assert.True(w.Button([good]), good);
        foreach (var bad in new[] { "BEREIT SEIN IST ALLES", "BEREITS", "" }) Assert.False(w.Button([bad]), bad);
        Assert.True(w.Main(["LADEN", "ARCHIV"]));
        Assert.False(w.Main(["LADEN", "LADEN"]));
        Assert.True(w.Main(["STORE", "QUESTS"]));
        Assert.False(Words(("LADEN", "menu")).Main(["LADEN"]));
        Assert.False(Words().Button(["BEREIT"]));
    }

    [Fact]
    public void Teaching_again_changes_the_meaning()
    {
        var all = new List<TaughtWord>();
        Assert.True(GameWords.Teach(all, " Bereit ", TaughtWord.Menu));
        Assert.True(GameWords.Teach(all, "BEREIT", TaughtWord.Button));
        Assert.Equal(new TaughtWord("BEREIT", TaughtWord.Button), Assert.Single(all));
        Assert.False(GameWords.Teach(all, "x", TaughtWord.Button));
        Assert.False(GameWords.Teach(all, "Kohleturm", "no-such-map"));
        Assert.False(GameWords.Teach(all, null, null));
    }

    [Fact]
    public void Recent_lines_are_kept_once_and_newest_first()
    {
        var r = new RecentText();
        r.Add(["KOHLETURM", "DAS ANWESEN"]);
        Assert.Empty(r.Lines);                                  // seen only once: may be the scenery
        r.Add(["|", "12", "Das Anwesen"]);
        r.Add(["|", "12", "Kohleturm", "xqz"]);
        Assert.Equal(["Kohleturm", "Das Anwesen"], r.Lines);
        for (var i = 0; i < 100; i++) { r.Add(["line x" + i]); r.Add(["line x" + i]); }
        Assert.Equal(40, r.Lines.Count);
    }
}

public class ReportTests
{
    [Fact]
    public void A_report_holds_what_helps_and_no_secrets()
    {
        var errors = string.Concat(Enumerable.Range(1, 5).Select(i => $"2026-12-24T10:00:0{i} System.Exception: number {i}\r\n   at C:\\Users\\Jane Doe\\AppData\\x.cs\r\n\r\n"));
        var text = Report.Make([("Version", "1.2.3")], ["COAL TOWER"], [new NetEntry(new(2026, 12, 24, 10, 0, 0), "ntfy.sh", "Lobby", 5, "200")],
            errors + "x AIzaSyA1234567890abc and sk-ant-api03-abcdef-ghi and MyOwnKey77", [@"C:\Users\Jane Doe", "Jane Doe", "MyOwnKey77", ""]);
        foreach (var there in new[] { "Version: 1.2.3", "COAL TOWER", "10:00:00 ntfy.sh: 200", "number 5" }) Assert.Contains(there, text);
        foreach (var not in new[] { "Jane", "AIza", "sk-ant", "MyOwnKey77", "number 2" }) Assert.DoesNotContain(not, text);
        Assert.Contains("Last errors: none", Report.Make([], [], [], "", []));
    }
}
