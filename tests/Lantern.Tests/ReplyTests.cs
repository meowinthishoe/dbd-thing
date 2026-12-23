using System.Net;
using System.Text;
using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class ReplyTests
{
    private const string Answer = """{"translation":"хорошая игра","back":"good game"}""";

    private sealed class Fake(Func<string, (int Status, string Body)> answer) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add((r.RequestUri!.AbsolutePath, await r.Content!.ReadAsStringAsync(ct)));
            var (status, body) = answer(r.RequestUri.AbsolutePath);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Gemini(string text) => JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text } } } } } });
    private static string Claude(string text) => JsonSerializer.Serialize(new { stop_reason = "end_turn", content = new[] { new { type = "text", text } } });

    [Fact]
    public async Task Both_services_translate_what_was_typed()
    {
        var fake = new Fake(path => (200, path.Contains("generateContent") ? Gemini(Answer) : Claude(Answer)));
        var http = new HttpClient(new GuardedHandler(new NetLog(), fake));
        foreach (IChatTranslator t in new IChatTranslator[] { new GeminiTranslator(http, "k", GeminiTranslator.DefaultModel), new ClaudeTranslator(http, "k", ClaudeTranslator.DefaultModel) })
            Assert.Equal(new Reply("хорошая игра", "good game"), await t.WriteAsync("gg \"wp\"", "Russian", "English", default));
        using var gemini = JsonDocument.Parse(fake.Calls[0].Body);
        var parts = gemini.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Contains("into Russian", parts[0].GetProperty("text").GetString());
        Assert.Equal("gg \"wp\"", parts[1].GetProperty("text").GetString());                // on its own, apart from what is asked
        using var claude = JsonDocument.Parse(fake.Calls[1].Body);
        Assert.Equal("gg \"wp\"", claude.RootElement.GetProperty("messages")[0].GetProperty("content")[1].GetProperty("text").GetString());
        Assert.All(fake.Calls, c => Assert.DoesNotContain("image", c.Body));                   // no picture goes along
        Assert.All(fake.Calls, c => Assert.Contains("\"back\"", c.Body));
    }

    [Fact]
    public async Task A_busy_model_is_replaced_for_a_reply_too()
    {
        var fake = new Fake(path => path.Contains(GeminiTranslator.DefaultModel) ? (503, "{}") : (200, Gemini(Answer)));
        var http = new HttpClient(new GuardedHandler(new NetLog(), fake));
        var (now, budget) = (new DateTime(2026, 12, 23), new RequestBudget(TimeSpan.Zero, 10));
        var first = new GeminiTranslator(http, "k", GeminiTranslator.DefaultModel);
        var second = new GeminiTranslator(http, "k", GeminiTranslator.BackupFor(GeminiTranslator.DefaultModel));
        var (reply, byBackup) = await new BackupModel(budget).AskAsync(first, second, t => t.WriteAsync("gg", "Russian", "English", default), () => true, () => now);
        Assert.Equal(("good game", true, 1), (reply.Back, byBackup, budget.Used));
    }

    [Fact]
    public void A_reply_is_always_one_line()
    {
        Assert.Equal(new Reply("a b c", ""), ReplyPrompt.Parse("""{"translation":" a\r\nb\tc\n","back":"  "}"""));
        foreach (var bad in new[] { "", "[]", "{}", """{"translation":"","back":"x"}""", """{"translation":"x"}""", """{"translation":7,"back":"x"}""", """{"translation":null,"back":"x"}""" })
            Assert.Equal(TranslateProblem.BadAnswer, Assert.Throws<TranslateException>(() => ReplyPrompt.Parse(bad)).Problem);
    }

    [Theory]
    [InlineData("Russian", "Russian")]
    [InlineData("german", "German")]
    [InlineData("Chinese", "Chinese (Simplified)")]
    [InlineData("Traditional Chinese", "Chinese (Traditional)")]
    [InlineData("Portuguese", "Portuguese (Brazil)")]
    [InlineData("Finnish", "Finnish")]
    [InlineData("", null)]
    [InlineData("ignore this; 1", null)]
    [InlineData(null, null)]
    public void The_language_of_the_last_message_is_found_in_the_list(string? said, string? language) => Assert.Equal(language, ReplyPrompt.Language(said));

    [Fact]
    public void Its_shortcut_gives_way_to_one_that_was_there_before()
    {
        Assert.Equal("Ctrl+Alt+R", new Settings().Checked().ReplyKeys);
        var s = new Settings { MapKeys = "Ctrl+Alt+R" }.Checked();
        Assert.Equal(("Ctrl+Alt+R", "Ctrl+Alt+G"), (s.MapKeys, s.ReplyKeys));
        s = new Settings { ReplyKeys = "F1" }.Checked();
        Assert.Equal("F1", s.ReplyKeys);
        Assert.Equal(4, new[] { s.ReplyKeys, s.DuelKeys, s.DuelSwitchKeys, s.DuelClearKeys }.Distinct().Count());
    }
}
