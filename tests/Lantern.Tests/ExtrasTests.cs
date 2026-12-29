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
        s = new Settings { MapKeys = "F1", ChatKeys = "F2", SearchKeys = "F3", ReplyKeys = "F4", Timers = [new() { Keys = "F1", Seconds = 0 }, null!, new() { Keys = "F9", Name = "a\nb", Seconds = 9999 }, new(), new() { Keys = "F9" }, new() { Keys = "alt+ctrl+9" }] }.Checked();
        var keys = s.Timers.Select(t => t.Keys).Concat([s.MapKeys, s.ChatKeys, s.SearchKeys, s.ReplyKeys, s.DuelKeys, s.DuelSwitchKeys, s.DuelClearKeys, s.DuelUndoKeys]).ToList();
        Assert.Equal((13, 13), (keys.Count, keys.Distinct().Count()));
        Assert.Equal(["", "Ctrl+Alt+9"], s.Timers.Skip(3).Select(t => t.Keys));      // added ones get no key by themselves
        Assert.All(keys.Where(k => k.Length > 0), k => Assert.NotNull(Shortcut.Parse(k)));
        Assert.Equal((5, 1, 3600, "ab"), (s.Timers.Count, s.Timers[0].Seconds, s.Timers[1].Seconds, s.Timers[1].Name));
    }

    [Fact]
    public void They_never_cover_what_is_read_or_the_1v1()
    {
        foreach (var game in new[] { new PixelRect(0, 0, 1920, 1080), new PixelRect(-2560, 40, 2560, 1440), new PixelRect(0, 0, 640, 900) })
            foreach (var right in new[] { false, true })
                foreach (var size in new[] { 3, 4, 6 })
                {
                    var r = OverlayPlacement.Timers(game, right, size, Timers.Rows, 0.8);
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
    public void Only_what_would_be_added_is_offered()
    {
        List<Phrase> all = [new() { Text = "one more?" }];
        Assert.False(Phrases.CanAdd(all, "One  more? "));       // the same to a player
        Assert.False(Phrases.CanAdd(all, " "));
        Assert.True(Phrases.CanAdd(all, "gg"));
        for (var i = 0; all.Count < Phrases.Most; i++) Phrases.Add(all, "phrase " + i);
        Assert.False(Phrases.CanAdd(all, "gg"));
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

public class ChosenKeysTests
{
    [Fact]
    public void Nothing_has_a_key_until_the_user_gives_it_one()
    {
        var s = new Settings().Checked();
        Assert.Equal("", s.BigMapKeys);
        Assert.All(s.Phrases!, p => Assert.Equal("", p.Keys));
        Assert.False(s.TimersSound);
        Assert.Equal(2, s.DuelPlayers);
    }

    [Fact]
    public void Chosen_keys_are_kept_and_never_used_twice()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var s = new Settings { BigMapKeys = "ctrl+alt+b" }.Checked();
        (s.Phrases![0].Keys, s.Phrases[1].Keys, s.Phrases[2].Keys) = ("Ctrl+Alt+1", "Ctrl+Alt+B", "F1");      // the second is the map's, the third the 1v1's
        s.Save(file);
        s = Settings.Load(file);
        File.Delete(file);
        Assert.Equal("Ctrl+Alt+B", s.BigMapKeys);
        Assert.Equal(["Ctrl+Alt+1", "", ""], s.Phrases!.Select(p => p.Keys));
        Assert.Equal("F1", s.DuelKeys);
    }
}

public class ChimeTests
{
    [Fact]
    public void Sounds_once_for_a_timer_that_ran_out()
    {
        var now = TimeSpan.Zero;
        var t = new Timers(() => now);
        t.StartOrStop(0, 5);
        t.StartOrStop(1, 5);
        t.StartOrStop(1, 5);                                   // stopped: no sound
        Assert.False(t.RanOut());
        now = TimeSpan.FromSeconds(5.05);
        Assert.True(t.RanOut());
        Assert.False(t.RanOut());
        t.StartOrStop(0, 1);
        now += TimeSpan.FromSeconds(9);
        Assert.True(t.RanOut());
    }

    [Fact]
    public void Is_a_short_and_quiet_sound()
    {
        var wav = Chime.Wav();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal((wav.Length - 8, wav.Length - 44), (BitConverter.ToInt32(wav, 4), BitConverter.ToInt32(wav, 40)));
        var samples = Enumerable.Range(0, (wav.Length - 44) / 2).Select(i => Math.Abs((int)BitConverter.ToInt16(wav, 44 + 2 * i))).ToList();
        Assert.InRange(samples.Max(), 2000, 9000);
        Assert.InRange(samples.Count, 5000, 15000);
        Assert.True(samples[0] < 100 && samples[^1] < 100);
    }
}

public class SharedWordsTests
{
    [Fact]
    public void A_friend_gets_the_words_and_keeps_their_own()
    {
        List<TaughtWord> mine = [], theirs = [];
        GameWords.Teach(mine, "KOHLETURM", "coal-tower");
        GameWords.Teach(mine, "BEREIT", TaughtWord.Button);
        GameWords.Teach(theirs, "Bereit", TaughtWord.Menu);
        var text = GameWords.Share(mine, "de-DE");
        Assert.Equal((1, 1, "de-DE"), GameWords.Take(theirs, "here you go:\n\n" + text));
        Assert.Equal([TaughtWord.Menu, "coal-tower"], theirs.Select(w => w.Means));
        Assert.Equal((0, 2, "de-DE"), GameWords.Take(theirs, text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("KOHLETURM = coal-tower")]
    public void Something_else_is_said_to_be_something_else(string? text) => Assert.Null(GameWords.Take([], text));

    [Fact]
    public void Lines_that_make_no_sense_are_left_out()
    {
        List<TaughtWord> all = [];
        Assert.Equal((1, 0, ""), GameWords.Take(all, "Lantern words <b>\nx\n = coal-tower\nTurm = no-such-map\nKohle = turm = coal-tower"));
        Assert.Equal("Kohle = turm", all.Single().Text);
    }
}

public class SetupCheckTests
{
    private static readonly SetupFacts Fine = new() { GameThere = true, PictureSeen = true, CanRead = true, English = true, AutoMap = true, MapRead = "Coal Tower", Pictures = 57, ChatOn = true, KeySaved = true, ChatMarked = true };

    [Fact]
    public void All_good() => Assert.All(SetupCheck.Look(Fine), l => Assert.Equal(SetupState.Good, l.State));

    [Fact]
    public void Everything_that_is_missing_says_what_to_do()
    {
        static SetupLine Only(SetupFacts f) => Assert.Single(SetupCheck.Look(f), l => l.State != SetupState.Good);
        Assert.Contains("borderless", Only(Fine with { PictureSeen = false }).Text);
        Assert.Contains("Click into the game", Only(Fine with { PictureSeen = null }).Text);
        Assert.Contains("Start Dead by Daylight", Only(Fine with { GameThere = false }).Text);
        Assert.Contains("minimized", Only(Fine with { Minimized = true }).Text);
        Assert.Contains("add English", Only(Fine with { CanRead = false }).Text);
        Assert.Contains("Download", Only(Fine with { Pictures = 0 }).Text);
        Assert.Contains("F1", Only(Fine with { KeysTaken = ["F1"] }).Text);
        Assert.Contains("step 1", Only(Fine with { KeySaved = false }).Text);
        Assert.Contains("step 2", Only(Fine with { ChatMarked = false }).Text);
        Assert.Equal("busy", Only(Fine with { ChatProblem = "busy" }).Text);
        Assert.Equal(SetupState.NotNeeded, Only(Fine with { ChatOn = false, KeySaved = false }).State);
        Assert.Equal(SetupState.Waiting, Only(Fine with { MapRead = null }).State);
        Assert.DoesNotContain(SetupCheck.Look(Fine with { AutoMap = false, ChatOn = false, PictureSeen = null }), l => l.State is SetupState.Waiting or SetupState.Wrong);
    }
}
