using System.Net;
using System.Text;
using System.Text.Json;
using Lantern.Core;
using SkiaSharp;

namespace Lantern.Tests;

public class ChatTests
{
    private sealed class Fake(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            Calls.Add((r, body));
            return answer(r, body);
        }
    }

    private static HttpResponseMessage Json(string s, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    private static HttpClient Guarded(Fake fake, NetLog? log = null) => new(new GuardedHandler(log ?? new NetLog(), fake));

    private const string Messages = """{"messages":[{"player":"Ana","original":"привет","language":"Russian","foreign":true,"translation":"hi"},{"player":"Bo","original":"gg","language":"English","foreign":false,"translation":""}]}""";

    [Fact]
    public async Task Gemini_round_trip()
    {
        var fake = new Fake((_, _) => Json(JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new object[] { new { text = "thinking", thought = true }, new { text = Messages } } } } } })));
        var got = await new GeminiTranslator(Guarded(fake), "secret-key", GeminiTranslator.DefaultModel).ReadAsync([1, 2, 3], "English", default);
        Assert.Equal(2, got.Count);
        Assert.True(got[0].Foreign);
        Assert.Equal("hi", got[0].Translation);
        Assert.False(got[1].Foreign);
        var (request, body) = Assert.Single(fake.Calls);
        Assert.DoesNotContain("secret-key", request.RequestUri!.ToString());
        Assert.DoesNotContain("secret-key", body);
        Assert.Equal("secret-key", request.Headers.GetValues("x-goog-api-key").Single());
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("AQID", doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("inlineData").GetProperty("data").GetString());
        Assert.Equal("object", doc.RootElement.GetProperty("generationConfig").GetProperty("responseJsonSchema").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Claude_round_trip()
    {
        var fake = new Fake((_, _) => Json(JsonSerializer.Serialize(new { stop_reason = "end_turn", content = new object[] { new { type = "thinking", thinking = "" }, new { type = "text", text = Messages } } })));
        var got = await new ClaudeTranslator(Guarded(fake), "secret-key", ClaudeTranslator.DefaultModel).ReadAsync([1], "English", default);
        Assert.Equal(2, got.Count);
        using var doc = JsonDocument.Parse(fake.Calls[0].Body);
        Assert.Equal("json_schema", doc.RootElement.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("2026-10-21", fake.Calls[0].Request.Headers.GetValues("anthropic-version").Single());
    }

    [Theory]
    [InlineData(400, """{"error":{"message":"API key not valid.","details":[{"reason":"API_KEY_INVALID"}]}}""", TranslateProblem.BadKey, null)]
    [InlineData(403, "{}", TranslateProblem.BadKey, null)]
    [InlineData(429, """{"error":{"details":[{"@type":"x"},{"retryDelay":"23s"}]}}""", TranslateProblem.Limit, 23.0)]
    [InlineData(503, "not json", TranslateProblem.Busy, 20.0)]
    [InlineData(500, "{}", TranslateProblem.Busy, 20.0)]
    [InlineData(404, "{}", TranslateProblem.BadModel, null)]
    [InlineData(200, "not json", TranslateProblem.BadAnswer, null)]
    [InlineData(200, """{"promptFeedback":{"blockReason":"SAFETY"}}""", TranslateProblem.Refused, 15.0)]
    public async Task Errors_say_what_is_wrong(int status, string body, TranslateProblem problem, double? retry)
    {
        var t = new GeminiTranslator(Guarded(new Fake((_, _) => Json(body, (HttpStatusCode)status))), "k", GeminiTranslator.DefaultModel);
        var e = await Assert.ThrowsAsync<TranslateException>(() => t.ReadAsync([1], "English", default));
        Assert.Equal(problem, e.Problem);
        Assert.Equal(retry, e.RetryAfter?.TotalSeconds);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"models":3,"data":[3],"candidates":[3],"stop_reason":"end_turn"}""")]
    [InlineData("""{"models":[3],"data":3,"candidates":[{"content":{"parts":3}}],"stop_reason":"end_turn","content":[{}]}""")]
    public async Task Answers_of_another_shape_are_a_plain_problem(string body)
    {
        var http = Guarded(new Fake((_, _) => Json(body)));
        foreach (IChatTranslator t in new IChatTranslator[] { new GeminiTranslator(http, "k", "m"), new ClaudeTranslator(http, "k", "m") })
        {
            Assert.Equal(TranslateProblem.BadAnswer, (await Assert.ThrowsAsync<TranslateException>(() => t.ReadAsync([1], "English", default))).Problem);
            Assert.Equal(TranslateProblem.BadAnswer, (await Assert.ThrowsAsync<TranslateException>(() => t.ModelsAsync(default))).Problem);
        }
    }

    [Fact]
    public async Task Claude_models_that_refuse_our_request_are_not_offered()
    {
        var fake = new Fake((_, _) => Json("""{"data":[{"id":"claude-old","capabilities":{"effort":{"supported":false},"structured_outputs":{"supported":true}}},{"id":"claude-new","capabilities":{"effort":{"supported":true}}},{"id":"claude-unknown","capabilities":null},{"id":"claude-haiku-5-5"}]}"""));
        Assert.Equal(["claude-haiku-5-5", "claude-new", "claude-unknown"], await new ClaudeTranslator(Guarded(fake), "k", "x").ModelsAsync(default));
    }

    [Fact]
    public void A_long_message_is_not_cut_inside_an_emoji()
    {
        var m = ChatPrompt.Parse(JsonSerializer.Serialize(new { messages = new[] { new { player = "A", original = new string('a', 499) + "😀 and more", language = "", foreign = true, translation = "y" } } }));
        Assert.Equal(499, m[0].Original.Length);
        Assert.Single(new ChatHistory().Add(m));
        Assert.Equal("AB", NameText.Key("a\ud83d b\ude00"));
    }

    [Fact]
    public async Task Starting_over_while_a_picture_is_looked_at_does_no_harm()
    {
        var w = new ChatWatch();
        var picture = Picture(0, "Ana: hello everyone");
        var looks = Task.Run(() => { for (var i = 0; i < 60; i++) if (w.Look(picture)) w.MarkSent(); });
        while (!looks.IsCompleted) { w.Reset(); w.TakeBack(); await Task.Yield(); }
        await looks;
        w.Reset();
        Assert.Equal(1, Sent(w, 6, _ => picture));
    }

    [Fact]
    public async Task Models_are_filtered()
    {
        var fake = new Fake((_, _) => Json("""{"models":[{"name":"models/gemini-9-flash","supportedGenerationMethods":["generateContent"]},{"name":"models/gemini-9-flash-image","supportedGenerationMethods":["generateContent"]},{"name":"models/gemini-flash-lite-latest","supportedGenerationMethods":["generateContent"]},{"name":"models/embed","supportedGenerationMethods":["embedContent"]}]}"""));
        Assert.Equal(["gemini-flash-lite-latest", "gemini-9-flash"], await new GeminiTranslator(Guarded(fake), "k", "x").ModelsAsync(default));
    }

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("http://api.anthropic.com/")]
    [InlineData("https://api.anthropic.com:8443/")]
    [InlineData("https://api.anthropic.com.evil.example/")]
    public async Task Other_addresses_are_refused_before_connecting(string url)
    {
        var fake = new Fake((_, _) => Json("{}"));
        var log = new NetLog();
        await Assert.ThrowsAsync<HttpRequestException>(() => Guarded(fake, log).GetAsync(url));
        Assert.Empty(fake.Calls);
        Assert.Equal("refused", Assert.Single(log.Snapshot()).Result);
    }

    [Fact]
    public void Same_message_shows_once_but_a_second_gg_shows_again()
    {
        var h = new ChatHistory();
        ChatMessage hello = new("Ana", "привет всем", "Russian", "hi all"), gg = new("Bo", "gg", "English", "");
        Assert.Equal(2, h.Add([hello, gg]).Count);
        Assert.Empty(h.Add([hello with { Original = "привет всeм" }, gg]));
        Assert.Equal([gg], h.Add([hello, gg, gg]));
        Assert.Single(h.Add([hello with { Player = "Someone Else" }]));
    }

    [Fact]
    public void Parse_drops_control_characters_and_rejects_nonsense()
    {
        var m = ChatPrompt.Parse("""{"messages":[{"player":"A\u0007","original":"x\u001b[31m","language":"","foreign":true,"translation":"y"}, {"player":"B"}]}""");
        Assert.Equal("A", Assert.Single(m).Player);
        Assert.Throws<TranslateException>(() => ChatPrompt.Parse("[]"));
        Assert.Throws<TranslateException>(() => ChatPrompt.Parse("""{"messages":3}"""));
    }

    [Fact]
    public void Budget_keeps_gap_day_limit_and_waits()
    {
        var t = new DateTime(2026, 12, 22, 12, 0, 0);
        var b = new RequestBudget(TimeSpan.FromSeconds(6), 2);
        Assert.True(b.MaySend(t));
        b.Sent(t);
        Assert.False(b.MaySend(t.AddSeconds(5)));
        Assert.True(b.MaySend(t.AddSeconds(6)));
        b.Answered(t, anyNew: false);
        Assert.False(b.MaySend(t.AddSeconds(9)));
        Assert.Equal(1, b.Wait(t.AddSeconds(9)).TotalSeconds);
        b.Refused(t, TimeSpan.FromSeconds(60));
        Assert.False(b.MaySend(t.AddSeconds(59)));
        Assert.True(b.MaySend(t.AddSeconds(60)));
        b.Sent(t.AddSeconds(60));
        Assert.True(b.DayIsUsedUp(t.AddHours(1)));
        Assert.True(b.MaySend(t.AddDays(1)));
    }

    [Fact]
    public void Budget_slows_down_when_nothing_new_comes_back()
    {
        var t = new DateTime(2026, 12, 22, 12, 0, 0);
        var b = new RequestBudget(TimeSpan.FromSeconds(6), 1000);
        for (var i = 0; i < 10; i++) b.Answered(t, anyNew: false);
        Assert.False(b.MaySend(t.AddSeconds(29)));
        Assert.True(b.MaySend(t.AddSeconds(30)));                   // never longer: the next line may be a real message
        b.Answered(t, anyNew: true);
        Assert.True(b.MaySend(t));
        b.Answered(t, anyNew: false);
        Assert.False(b.MaySend(t.AddSeconds(9)));
        b.NewScreen();
        Assert.True(b.MaySend(t));

        b.Refused(t, TimeSpan.FromSeconds(5));
        b.Refused(t, TimeSpan.FromSeconds(5));
        b.NewScreen();                                             // what the service asked for still counts
        Assert.False(b.MaySend(t.AddSeconds(29)));
        Assert.True(b.MaySend(t.AddSeconds(30)));
    }

    [Fact]
    public void The_home_page_says_when_nothing_was_found()
    {
        Assert.Contains("Gemini found no messages", ChatNotes.Picture("Gemini", 0, 0));
        Assert.Equal("Claude found 1 message in it.", ChatNotes.Picture("Claude", 1, 2));
        Assert.Equal("Reading the chat. 1 request today.", ChatNotes.Reading(true, null, null, 1));
        Assert.Equal("Reading the chat. 2 requests today.", ChatNotes.Reading(true, 3, TimeSpan.Zero, 2));
        Assert.StartsWith("Reading the chat, but there were no messages", ChatNotes.Reading(true, 0, null, 2));
        Assert.Contains("goes out in 13 s.", ChatNotes.Reading(true, 0, TimeSpan.FromSeconds(12.2), 2));
        Assert.StartsWith("No chat text", ChatNotes.Reading(false, 0, null, 2));
    }

    [Fact]
    public void A_problem_says_when_it_is_tried_again_and_goes_away()
    {
        Assert.Equal("Gemini is overloaded. Trying again in 40 s.", ChatNotes.Trouble("Gemini is overloaded.", true, TimeSpan.FromSeconds(39.2)));
        Assert.Equal("X. Trying again in 4 min.", ChatNotes.Trouble("X.", true, TimeSpan.FromSeconds(240)));
        Assert.Equal("X. Trying again now.", ChatNotes.Trouble("X.", true, TimeSpan.Zero));
        Assert.Equal("X.", ChatNotes.Trouble("X.", false, TimeSpan.FromSeconds(5)));
        Assert.Null(ChatNotes.Trouble("X.", false, TimeSpan.Zero));
    }

    // --- the backup model ---------------------------------------------------------------------------

    private const string Lite = GeminiTranslator.DefaultModel, Flash = "gemini-flash-latest";
    private static readonly string Read = JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = Messages } } } } } });

    private sealed class Pair
    {
        public DateTime Now = new(2026, 12, 23, 12, 0, 0);
        public int First = 503, Second = 200;
        public bool Wanted = true;
        public RequestBudget Budget;
        public BackupModel Backup;
        private readonly Fake _fake;
        private readonly HttpClient _http;

        public Pair(int perDay = 100)
        {
            Budget = new RequestBudget(TimeSpan.FromSeconds(6), perDay);
            Backup = new BackupModel(Budget);
            _fake = new Fake((r, _) =>
            {
                var status = r.RequestUri!.AbsolutePath.Contains(Lite) ? First : Second;
                return Json(status == 200 ? Read : "{}", (HttpStatusCode)status);
            });
            _http = Guarded(_fake);
        }

        public string Asked => string.Join(" ", _fake.Calls.Select(c => c.Request.RequestUri!.AbsolutePath.Split('/')[^1].Split(':')[0]));

        public Task<(IReadOnlyList<ChatMessage> Seen, bool ByBackup)> Ask(bool hasBackup = true)
        {
            _fake.Calls.Clear();
            Budget.Sent(Now);
            return Backup.ReadAsync(new GeminiTranslator(_http, "k", Lite), hasBackup ? new GeminiTranslator(_http, "k", Flash) : null,
                [1], "English", () => Wanted, () => Now, default);
        }

        public async Task<string> Fails(bool hasBackup = true) => (await Assert.ThrowsAsync<TranslateException>(() => Ask(hasBackup))).Message;
    }

    [Fact]
    public async Task A_busy_model_is_replaced_for_this_picture_only()
    {
        Assert.Equal(Flash, GeminiTranslator.BackupFor(Lite));
        Assert.Equal(Lite, GeminiTranslator.BackupFor("gemini-9-flash"));

        var p = new Pair();
        var (seen, byBackup) = await p.Ask();
        Assert.True(byBackup);
        Assert.Equal(2, seen.Count);
        Assert.Equal($"{Lite} {Flash}", p.Asked);
        Assert.Equal(2, p.Budget.Used);                             // both count for the day
        p.First = 200;
        Assert.False((await p.Ask()).ByBackup);
        Assert.Equal(Lite, p.Asked);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    public async Task Only_a_busy_model_is_replaced(int status)
    {
        var p = new Pair { First = status };
        await p.Fails();
        Assert.Equal(Lite, p.Asked);
    }

    [Fact]
    public async Task The_backup_is_not_asked_unasked()
    {
        var p = new Pair { Wanted = false };                        // switched off or in a match meanwhile
        Assert.Equal("Gemini is overloaded.", await p.Fails());
        Assert.Equal(Lite, p.Asked);

        p = new Pair();
        await p.Fails(hasBackup: false);                            // as with Claude
        Assert.Equal(Lite, p.Asked);

        p = new Pair(perDay: 1);                                    // the day's last request is gone
        await p.Fails();
        Assert.Equal(Lite, p.Asked);
    }

    [Fact]
    public async Task A_used_up_backup_rests_for_a_while()
    {
        var p = new Pair { Second = 429 };
        const string both = "Gemini is overloaded. The backup model's limit is reached.";
        Assert.Equal(both, await p.Fails());
        p.Now = p.Now.AddMinutes(9);
        Assert.Equal(both, await p.Fails());
        Assert.Equal(Lite, p.Asked);
        p.Now = p.Now.AddMinutes(2);
        await p.Fails();
        Assert.Equal($"{Lite} {Flash}", p.Asked);
        p.Backup.Reset();                                           // another key
        p.Second = 200;
        Assert.True((await p.Ask()).ByBackup);
    }

    [Fact]
    public async Task When_both_are_busy_both_are_tried_again()
    {
        var p = new Pair { Second = 503 };
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("Gemini is overloaded. The backup model is busy, too.", await p.Fails());
            Assert.Equal($"{Lite} {Flash}", p.Asked);
        }
    }

    [Fact]
    public void Names_in_another_script_are_translated_once()
    {
        const string answer = """{"messages":[{"player":"会吃鱼的猫","original":"gg","language":"English","foreign":false,"translation":""}],"names":[{"name":"会吃鱼的猫","language":"Chinese","translation":"cat that eats fish"},{"name":"MiNzDRaV","language":"Russian","translation":"health ministry"},{"name":"猫","language":"Chinese","translation":""}]}""";
        var seen = ChatPrompt.Parse(answer);
        Assert.Equal(2, seen.Count);
        Assert.True(seen[0].IsName);
        Assert.Equal(("会吃鱼的猫", "cat that eats fish", "Chinese"), (seen[0].Original, seen[0].Translation, seen[0].Language));
        Assert.False(seen[1].IsName);

        var h = new ChatHistory();
        Assert.Equal(2, h.Add(seen).Count);
        Assert.Empty(h.Add(seen));
        h.Clear();
        Assert.Equal(2, h.Add(seen).Count);
        Assert.Throws<TranslateException>(() => ChatPrompt.Parse("""{"messages":[],"names":[3]}"""));
        Assert.Equal("Gemini found no messages in it, only the name of a player.", ChatNotes.Picture("Gemini", 0, 1));
    }

    [Fact]
    public void A_player_who_leaves_is_a_name_and_not_a_message()
    {
        static ChatMessage[] Read(string player, string original, string translation, string names = "") =>
            [.. ChatPrompt.Parse($$"""{"messages":[{"player":"{{player}}","original":"{{original}}","language":"Chinese","foreign":true,"translation":"{{translation}}"}],"names":[{{names}}]}""")];

        // a name that reads like a sentence
        var m = Assert.Single(Read("", "你是要逼死我吗 left", "are you trying to drive me to death left"));
        Assert.True(m.IsName);
        Assert.Equal(("你是要逼死我吗", "are you trying to drive me to death"), (m.Original, m.Translation));
        Assert.Equal("猫", Assert.Single(Read("", "猫 joined the lobby", "cat has joined")).Original);

        // "left" stays when it is in the name
        m = Assert.Single(Read("", "猫 left left", "cat left left"));
        Assert.Equal(("猫 left", "cat left"), (m.Original, m.Translation));
        Assert.Equal("cat left", Assert.Single(Read("", "猫 left left", "cat left left", """{"name":"猫 left","language":"Chinese","translation":"cat left"}""")).Translation);

        Assert.Empty(Read("", "That Bill left", "That Bill left"));                     // nothing to translate in it
        Assert.Empty(Read("", "猫 left", "猫 ist gegangen"));                            // better nothing than a wrong name
        m = Assert.Single(Read("Ana", "他 left", "he left"));                           // said by a player: a message like any other
        Assert.Equal((false, "he left"), (m.IsName, m.Translation));
        Assert.Contains("'left'", ChatPrompt.Task("English"));
    }

    /// <summary>The name can stand in the player's place, too, and the game's word alone or behind the name.</summary>
    [Theory]
    [InlineData("燃烧精血也得活下去", "燃烧精血也得活下去 left", "燃烧精血也得活下去 left")]          // as seen in a lobby
    [InlineData("燃烧精血也得活下去", "left", "燃烧精血也得活下去 left")]
    [InlineData("燃烧精血也得活下去", "left", "left")]
    [InlineData("燃烧精血也得活下去", "燃烧精血也得活下去", "燃烧精血也得活下去 left")]
    [InlineData("燃烧精血也得活下去", "燃烧精血也得活下去left", "Gotta survive left")]
    [InlineData("", "燃烧精血也得活下去left", "Gotta survive left")]
    [InlineData("", "燃烧精血也得活下去", "Gotta survive")]
    [InlineData("", "Joined Match", "Spiel beigetreten")]
    public void The_games_own_line_never_comes_after_a_players_name(string player, string original, string translation)
    {
        var answer = $$"""{"messages":[{"player":"{{player}}","original":"{{original}}","language":"Chinese","foreign":true,"translation":"{{translation}}"}],"names":[{"name":"燃烧精血也得活下去","language":"Chinese","translation":"Gotta survive"}]}""";
        var m = Assert.Single(ChatPrompt.Parse(answer));
        Assert.Equal((true, "燃烧精血也得活下去", "Gotta survive"), (m.IsName, m.Original, m.Translation));
    }

    [Fact]
    public void Only_the_games_own_lines_are_taken_out()
    {
        static ChatMessage[] Read(string player, string original, string translation) =>
            [.. ChatPrompt.Parse($$"""{"messages":[{"player":"{{player}}","original":"{{original}}","language":"Chinese","foreign":true,"translation":"{{translation}}"}],"names":[]}""")];

        // the name was not listed, but the line says what it means
        var m = Assert.Single(Read("猫", "猫 left", "cat left"));
        Assert.Equal((true, "猫", "cat"), (m.IsName, m.Original, m.Translation));
        Assert.Equal(("猫", "cat"), (Read("猫", "left", "cat left")[0].Original, Read("猫", "left", "cat left")[0].Translation));

        // players talk about others who left, also when the names are much alike or have no letters
        Assert.False(Assert.Single(Read("玩家1", "玩家2 left", "player 2 left")).IsName);
        Assert.False(Assert.Single(Read("★", "☆ left", "star left")).IsName);
        Assert.False(Assert.Single(Read("猫", "他 left 了", "he left")).IsName);

        // what is the same as before is no translation
        Assert.False(Assert.Single(Read("猫", "他走了", "他走了")).Foreign);
        Assert.True(Assert.Single(Read("猫", "他走了", "he is gone")).Foreign);
    }

    // --- the bar for typing, on drawn pictures ------------------------------------------------------

    private const int BarWidth = 360, BarHeight = 270, BarTop = 222;

    /// <summary>The chat panel of the game: scenery, a dark sheet over it, and a darker strip with a speech bubble.</summary>
    private static byte[] Panel(float scale, int light, string? typed, bool bubble, params string[] lines)
    {
        int w = (int)(BarWidth * scale), h = (int)(BarHeight * scale);
        using var b = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var c = new SKCanvas(b);
        c.Scale(scale);
        c.Clear(new SKColor((byte)light, (byte)(light * 1.05), (byte)(light * 1.2)));
        var random = new Random(9);
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 70; i++)
        {
            var v = (byte)Math.Min(255, light * (0.6 + random.NextDouble()));
            paint.Color = new SKColor(v, v, v, 150);
            paint.StrokeWidth = random.Next(1, 5);
            float x = random.Next(BarWidth), y = random.Next(BarHeight);
            c.DrawLine(x, y, x + random.Next(-20, 20), y - random.Next(20, 90), paint);
        }
        paint.Color = new SKColor(0, 0, 0, 100);
        c.DrawRect(0, 0, BarWidth, BarHeight, paint);
        using var font = new SKFont(Letters, 15);
        if (typed is not null)
        {
            paint.Color = new SKColor(0, 0, 0, 110);
            c.DrawRect(6, BarTop, BarWidth - 12, 41, paint);
            paint.Color = new SKColor(150, 150, 150);
            c.DrawText(typed, 58, BarTop + 27, SKTextAlign.Left, font, paint);
            if (bubble)
            {
                (paint.Style, paint.StrokeWidth) = (SKPaintStyle.Stroke, 2.5f);
                c.DrawOval(34, BarTop + 20, 13, 9, paint);
                c.DrawLine(25, BarTop + 27, 23, BarTop + 32, paint);
                paint.Style = SKPaintStyle.Fill;
            }
        }
        paint.Color = new SKColor(215, 215, 215);
        for (var i = 0; i < lines.Length; i++) c.DrawText(lines[i], 14, BarTop - 10 - (lines.Length - 1 - i) * 22, SKTextAlign.Left, font, paint);
        c.Flush();
        return b.GetPixelSpan().ToArray();
    }

    private static int? Top(InputBar bar, byte[] picture, float scale = 1) =>
        bar.Top(picture, (int)(BarWidth * scale), (int)(BarHeight * scale), (int)(BarWidth * scale) * 4, (int)(BarTop * scale) / 2);

    [Theory]
    [InlineData(1, 90, "Enter text...")]
    [InlineData(1, 35, "Enter text...")]
    [InlineData(1, 170, "Введите текст...")]
    [InlineData(1, 90, "")]
    [InlineData(0.7f, 90, "Enter text...")]
    [InlineData(1.4f, 90, "Enter text...")]
    [InlineData(2, 90, "Enter text...")]
    public void The_bar_for_typing_is_left_out(float scale, int light, string typed)
    {
        foreach (var lines in new[] { Array.Empty<string>(), ["Ana: hello everyone", "Bo: OOO good game"] })
            {
            var top = Top(new InputBar(), Panel(scale, light, typed, true, lines), scale);
            Assert.NotNull(top);
            Assert.InRange(top.Value / scale, BarTop - 6, BarTop + 2);
        }
    }

    [Theory]
    [InlineData(40)]
    [InlineData(90)]
    [InlineData(170)]
    public void Without_a_bar_there_is_no_chat(int light)
    {
        Assert.Null(Top(new InputBar(), Panel(1, light, null, false)));
        Assert.Null(Top(new InputBar(), Panel(1, light, null, false, "Ana: hello everyone", "(O) OOO: 0000 @@", "Bo: OOO good game")));
    }

    [Fact]
    public void The_bar_stays_known_while_typing_but_not_on_another_screen()
    {
        var bar = new InputBar();
        var top = Top(bar, Panel(1, 90, "Enter text...", true));
        Assert.NotNull(top);
        for (var i = 0; i < 20; i++) Assert.Equal(top, Top(bar, Panel(1, 90, "hello this is what I type", false)));
        var gone = Panel(1, 90, null, false);
        for (var i = 0; i < 10; i++) Assert.Null(Top(bar, gone));              // at once: the tomes must not be sent
        Assert.Equal(top, Top(bar, Panel(1, 90, "Enter text...", true)));
    }

    [Fact]
    public void The_bar_is_looked_for_below_a_box_that_leaves_it_out()
    {
        var game = new PixelRect(100, 50, 1920, 1080);
        var chat = new PixelRect(1540, 630, 350, 210);
        var around = InputBar.Around(chat, game);
        Assert.Equal((1508, 630, 1890, 1002), (around.X, around.Y, around.Right, around.Bottom));
        around = InputBar.Around(new PixelRect(110, 900, 300, 200), game);        // never outside the game
        Assert.Equal((100, 900, 410, 1130), (around.X, around.Y, around.Right, around.Bottom));
    }

    [Fact]
    public void The_same_chat_is_sent_once_however_the_light_flickers()
    {
        string[] chat = ["Joined Match", "Ana: hello everyone", "Bo: have a good day"];
        foreach (var light in new[] { 40, 90, 150 })
        {
            var bar = new InputBar();
            var w = new ChatWatch();
            int Looks(int looks, params string[] lines)
            {
                var n = 0;
                for (var i = 0; i < looks; i++)
                {
                    var p = Panel(1, (int)(light * (1 + 0.25 * Math.Sin(i * 0.7))), "Enter text...", true, lines);
                    if (!w.Look(GrayImage.FromBgraMin(p, BarWidth, BarHeight, BarWidth * 4), Top(bar, p) ?? 0)) continue;
                    n++;
                    w.MarkSent();
                }
                return n;
            }
            Assert.Equal(1, Looks(60, chat));
            Assert.Equal(1, Looks(8, [.. chat, "Bo: gg"]));                   // and a new one still goes out soon
            Assert.Equal(0, Looks(30, [.. chat, "Bo: gg"]));
        }
    }

    [Fact]
    public void Only_the_new_lines_are_worth_sending()
    {
        var w = new ChatWatch();
        int Look(params string[] lines)
        {
            for (var i = 0; i < 8; i++) if (w.Look(Picture(3 * i, lines))) { w.MarkSent(); return w.NewFrom; }
            return -1;
        }
        const int h = 240, spacing = 25, foot = h - 14;                      // of Picture
        Assert.Equal(0, Look("Ana: hello everyone", "Bo: hi there all"));
        Assert.InRange(Look("Ana: hello everyone", "Bo: hi there all", "Ana: good luck to you"), foot - spacing, foot - 13);
        Assert.InRange(Look("Bo: hi there all", "Ana: good luck to you", "Bo: thanks", "Cy: ready when you are"), foot - 2 * spacing, foot - spacing - 13);
        Assert.Equal(-1, Look("Bo: hi there all", "Ana: good luck to you", "Bo: thanks", "Cy: ready when you are"));
    }

    [Fact]
    public void A_party_chat_is_not_new_after_a_match()
    {
        var w = new ChatWatch();
        string[] chat = ["Ana: hello everyone", "Bo: hi there all"];
        Assert.Equal(1, Sent(w, 10, i => Picture(3 * i, chat)));
        for (var match = 1; match < 4; match++)
        {
            Assert.Equal(0, Sent(w, 10, i => Picture(90 * match + 3 * i)));       // the chat is closed
            Assert.Equal(0, Sent(w, 10, i => Picture(200 * match + 3 * i, chat)));
        }
    }

    [Fact]
    public void Words_said_again_show_again_when_only_new_lines_were_sent()
    {
        var h = new ChatHistory();
        ChatMessage gg = new("Bo", "gg", "English", ""), name = new("", "可爱", "Chinese", "cute") { IsName = true };
        Assert.Equal(2, h.Add([name, gg]).Count);
        Assert.Equal([gg], h.Add([name, gg], onlyNew: true));                 // the name is known
        Assert.Empty(h.Add([gg, gg]));
    }

    // Something bright behind the letters makes a line that was sent look like another one. That is not a new message.
    [Theory]
    [InlineData(2)]
    [InlineData(2, 3, 4, 5, 6)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(5, 6)]
    public void A_chat_that_stays_is_shown_once_whatever_is_behind_it(params int[] washed)
    {
        ChatMessage[] chat =
        [
            new("MCote", "hello there", "English", ""), new("Ana", "ready when you are", "English", ""),
            new("MCote", "Have fun *try to atleast* and good luck", "English", ""), new("MCote", "o7 my friend", "English", ""),
            new("MCote", "Ciao", "Italian", "Bye"), new("Ana", "ciao", "Italian", "bye"), new("Ana", "o7 all", "English", ""),
        ];
        var lines = chat.Select(m => $"{m.Player}: {m.Original}").ToArray();
        var (w, h) = (new ChatWatch(), new ChatHistory());
        var (pictures, shown) = (0, 0);
        for (var i = 0; i < 80; i++)
        {
            var behind = i < 8 ? [] : washed;
            if (!w.Look(Picture(0, lines, behind, 20 + 23 * (i / 8)))) continue;
            pictures++;
            var (from, onlyNew) = (w.NewFrom, w.OnlyNew);
            w.MarkSent();
            // the service reads what is below the cut
            shown += h.Add([.. chat.Where((_, n) => 240 - 14 - (chat.Length - 1 - n) * 25 > from)], onlyNew).Count;
        }
        Assert.True(pictures > 1, "nothing was put to the test");
        Assert.Equal(chat.Length, shown);
    }

    [Fact]
    public void The_same_short_word_said_again_still_shows()
    {
        var w = new ChatWatch();
        bool? Look(params string[] lines)
        {
            for (var i = 0; i < 8; i++) if (w.Look(Picture(3 * i, lines))) { var only = w.OnlyNew; w.MarkSent(); return only; }
            return null;
        }
        Assert.False(Look("Ana: hello everyone", "Bo: gg"));                  // the whole picture
        Assert.True(Look("Ana: hello everyone", "Bo: gg", "Bo: gg"));
        Assert.True(Look("Bo: gg", "Bo: gg", "Cy: thanks a lot"));
    }

    [Fact]
    public void Lines_that_were_read_before_are_not_said_again()
    {
        ChatMessage fun = new("M", "have fun", "English", ""), o7 = new("M", "o7", "English", ""), ciao = new("Bo", "ciao", "Italian", "bye"), more = new("Bo", "a domani", "Italian", "see you tomorrow");
        var h = new ChatHistory();
        Assert.Equal(3, h.Add([fun, o7, ciao]).Count);
        Assert.Empty(h.Add([fun, o7, ciao], onlyNew: true));
        Assert.Equal([more], h.Add([o7, ciao, more], onlyNew: true));
        Assert.Equal([more], h.Add([more], onlyNew: true));                   // one line alone can be said twice
    }

    [Fact]
    public void What_is_typed_and_where_the_bar_begins_do_not_make_the_chat_new()
    {
        static GrayImage Gray(string typed) => GrayImage.FromBgraMin(Panel(1, 90, typed, true, "Ana: hello everyone"), BarWidth, BarHeight, BarWidth * 4);
        var w = new ChatWatch();
        var sent = 0;
        void Look(string typed, int rows) { if (w.Look(Gray(typed), rows)) { sent++; w.MarkSent(); } }
        for (var i = 0; i < 6; i++) Look("Enter text...", BarTop);
        Assert.Equal(1, sent);
        for (var i = 0; i < 20; i++) Look("Enter text...", BarTop - i % 3);
        for (var i = 0; i < 6; i++) Look("hello this is what I type", BarTop);
        Assert.Equal(1, sent);
    }

    // --- new lines of text, on drawn pictures -------------------------------------------------------

    private static readonly SKTypeface Letters = SKTypeface.FromFamilyName("sans-serif") ?? SKTypeface.Default;

    /// <summary>A dim scene of soft shapes and crossing branches, moved by some pixels, with lines of chat on it.</summary>
    private static GrayImage Picture(int scene, params string[] lines) => Picture(scene, lines, [], 0);

    /// <param name="washed">Lines with something bright behind them, beginning at this place.</param>
    private static GrayImage Picture(int scene, string[] lines, int[] washed, int at)
    {
        const int w = 520, h = 240;
        using var b = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var c = new SKCanvas(b);
        c.Clear(new SKColor(25, 28, 35));
        var random = new Random(5);
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 60; i++)
        {
            paint.Color = new SKColor(90, 95, 105, (byte)random.Next(40, 160));
            paint.StrokeWidth = random.Next(1, 7);
            float x = random.Next(-100, w + 100) + scene, y = random.Next(-50, h + 50);
            c.DrawLine(x, y, x + random.Next(-90, 90), y + random.Next(-90, 90), paint);
        }
        using var font = new SKFont(Letters, 17);
        paint.Color = new SKColor(205, 205, 205);
        foreach (var i in washed) c.DrawRect(at, h - 14 - (lines.Length - 1 - i) * 25 - 18, 26, 25, paint);
        paint.Color = new SKColor(215, 215, 215);
        for (var i = 0; i < lines.Length; i++) c.DrawText(lines[i], 12, h - 14 - (lines.Length - 1 - i) * 25, SKTextAlign.Left, font, paint);
        c.Flush();
        return GrayImage.FromBgraMin(b.GetPixelSpan(), w, h, b.RowBytes);
    }

    private static int Sent(ChatWatch w, int looks, Func<int, GrayImage> picture)
    {
        var n = 0;
        for (var i = 0; i < looks; i++) if (w.Look(picture(i))) { n++; w.MarkSent(); }
        return n;
    }

    [Fact]
    public void Each_new_line_is_sent_once()
    {
        var w = new ChatWatch();
        Assert.Equal(0, Sent(w, 10, i => Picture(i)));
        Assert.False(w.HasText);
        Assert.Equal(1, Sent(w, 10, i => Picture(3 * i, "Ana: hello everyone")));
        Assert.Equal(1, Sent(w, 10, i => Picture(3 * i, "Ana: hello everyone", "Bo: gg wp all")));
        Assert.Equal(1, Sent(w, 10, i => Picture(3 * i, "Ana: hello everyone", "Bo: gg wp all", "Bo: gg")));       // not the start of the one above
        Assert.Equal(1, Sent(w, 10, i => Picture(3 * i, "Ana: hello everyone", "Bo: gg wp all", "Bo: gg", "Bo: gg")));
        Assert.Equal(0, Sent(w, 10, i => Picture(3 * i, "Bo: gg wp all", "Bo: gg", "Bo: gg")));                    // the oldest one went away
        Assert.Equal(0, Sent(w, 5, i => Picture(3 * i)));
        Assert.Equal(0, Sent(w, 10, i => Picture(3 * i, "Ana: hello everyone", "Bo: gg wp all")));                 // chat opened again
    }

    [Theory]
    [InlineData("Bo: no", "Bo: yo")]
    [InlineData("Ana: да", "Ana: не")]
    [InlineData("Yu: 10", "Yu: 16")]
    [InlineData("Al: hook", "Al: look")]
    public void Short_messages_that_look_alike_are_both_sent(string first, string second)
    {
        var w = new ChatWatch();
        Assert.Equal(1, Sent(w, 8, i => Picture(i, "Someone: hello there", "Other: hi all", first)));
        Assert.Equal(1, Sent(w, 8, i => Picture(i, "Other: hi all", first, second)));
    }

    [Fact]
    public void A_picture_that_was_not_read_is_tried_again()
    {
        var w = new ChatWatch();
        Assert.Equal(1, Sent(w, 6, i => Picture(0, "Ana: hello everyone")));
        w.TakeBack();
        Assert.Equal(1, Sent(w, 6, i => Picture(0, "Ana: hello everyone")));
    }

    [Fact]
    public void Scenery_without_letters_is_never_sent()
    {
        var w = new ChatWatch();
        for (var spot = 0; spot < 30; spot++) Assert.Equal(0, Sent(w, 5, _ => Picture(37 * spot)));                // walk, stand still, walk
    }

    [Fact]
    public void Another_size_of_the_area_starts_over()
    {
        var w = new ChatWatch();
        Sent(w, 4, _ => Picture(0, "Ana: hello everyone"));
        Assert.False(w.Look(new GrayImage(100, 50, new byte[5000])));
    }
}
