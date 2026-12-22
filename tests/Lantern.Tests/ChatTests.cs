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
        Assert.Contains("Gemini found no messages", ChatNotes.Picture("Gemini", 0));
        Assert.Equal("Claude found 1 message in it.", ChatNotes.Picture("Claude", 1));
        Assert.Equal("Reading the chat. 1 picture sent today.", ChatNotes.Reading(true, null, null, 1));
        Assert.Equal("Reading the chat. 2 pictures sent today.", ChatNotes.Reading(true, 3, TimeSpan.Zero, 2));
        Assert.StartsWith("Reading the chat, but there were no messages", ChatNotes.Reading(true, 0, null, 2));
        Assert.Contains("goes out in 13 s.", ChatNotes.Reading(true, 0, TimeSpan.FromSeconds(12.2), 2));
        Assert.StartsWith("No chat text", ChatNotes.Reading(false, 0, null, 2));
    }

    // --- new lines of text, on drawn pictures -------------------------------------------------------

    private static readonly SKTypeface Letters = SKTypeface.FromFamilyName("sans-serif") ?? SKTypeface.Default;

    /// <summary>A dim scene of soft shapes and crossing branches, moved by some pixels, with lines of chat on it.</summary>
    private static GrayImage Picture(int scene, params string[] lines)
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
