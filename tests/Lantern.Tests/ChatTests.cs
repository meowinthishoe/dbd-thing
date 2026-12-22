using System.Net;
using System.Text;
using System.Text.Json;
using Lantern.Core;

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
        b.Answered(t, anyMessage: false);
        Assert.False(b.MaySend(t.AddSeconds(14)));
        b.Refused(t, TimeSpan.FromSeconds(60));
        Assert.False(b.MaySend(t.AddSeconds(59)));
        Assert.True(b.MaySend(t.AddSeconds(60)));
        b.Sent(t.AddSeconds(60));
        Assert.True(b.DayIsUsedUp(t.AddHours(1)));
        Assert.True(b.MaySend(t.AddDays(1)));
    }

    // --- change detection on drawn pictures ---------------------------------------------------------

    /// <summary>Strokes like letters on a smooth background that can move.</summary>
    private static GrayImage Chat(int lines, int background)
    {
        const int w = 480, h = 240;
        var d = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) d[y * w + x] = (byte)(40 + 25 * Math.Sin((x + background) / 40.0) + 10 * Math.Sin((y - background) / 30.0));
        for (var l = 0; l < lines; l++)
            for (var x = 10; x < 200 + 37 * l; x += 5)
                for (var y = 0; y < 12; y++) for (var s = 0; s < 2; s++) d[(20 + l * 24 + y) * w + x + s] = 220;
        return new GrayImage(w, h, d);
    }

    [Fact]
    public void Only_new_text_counts_as_change()
    {
        var w = new ChatWatch();
        Assert.False(w.Look(Chat(0, 0)));
        Assert.False(w.HasText);
        Assert.False(w.Look(Chat(2, 0)));          // just appeared, not settled yet
        Assert.True(w.Look(Chat(2, 5)));
        w.MarkSent();
        for (var i = 0; i < 20; i++) Assert.False(w.Look(Chat(2, 10 * i)));      // only the background moves
        w.Look(Chat(3, 0));
        Assert.True(w.Look(Chat(3, 3)));
    }
}
