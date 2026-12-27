using System.Net;
using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class BugReportTests
{
    private sealed class Site(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(string Method, string Address, string? Type, string Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add((request.Method.Method, request.RequestUri!.ToString(), request.Content!.Headers.ContentType?.ToString(), await request.Content.ReadAsStringAsync(ct)));
            return await answer(ct);
        }
    }

    private static Site Says(int status, string body) => new(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) }));

    private static BugReport Make(string what, params string[] log) => new(what, "1.2.3", "Windows 11", log.Select(l => new LogLine(Now, l)), Now, ["MyOwnKey77", @"C:\Users\Jane Doe"], ["Jane Doe", "Mika", "", "x"]);

    private static readonly DateTime Now = new(2026, 12, 24, 10, 30, 0);

    private static Task<string?> Send(Site site, bool on = true, CancellationToken ct = default, TimeSpan? patience = null) =>
        Make("the map stays").SendAsync(new HttpClient(new GuardedHandler(new NetLog(), site)), new Settings { SendReports = on }, ct, patience);

    [Fact]
    public async Task Nothing_is_sent_until_it_is_switched_on()
    {
        Assert.False(new Settings().Checked().SendReports);
        var site = Says(200, """{"sent":true}""");
        Assert.Equal("Sending is off.", await Send(site, on: false));
        Assert.Empty(site.Asked);
    }

    [Fact]
    public async Task It_goes_to_the_site_in_the_agreed_form()
    {
        var site = Says(200, """{"sent":true}""");
        Assert.Null(await Make("the map stays", "older", "newest").SendAsync(new HttpClient(new GuardedHandler(new NetLog(), site)), new Settings { SendReports = true }, default));
        var (method, address, type, body) = Assert.Single(site.Asked);
        Assert.Equal(("POST", "https://www.ibemeowing.xyz/api/surf?report=app", "application/json"), (method, address, type));
        Assert.Equal("""{"app":"Lantern app","what":"the map stays","version":"1.2.3","os":"Windows 11","log":["10:30:00 older","10:30:00 newest"]}""", body);
        Assert.True(BugReport.App.Length <= 40);
    }

    [Theory]
    [InlineData(400, """{"error":"Say what went wrong."}""", "Say what went wrong.")]
    [InlineData(429, """{"error":"Slow down."}""", "Slow down.")]
    [InlineData(429, "", "Too many reports. Try again later.")]
    [InlineData(200, """{"sent":false,"error":"Discord is down."}""", "Discord is down.")]
    [InlineData(200, """{"sent":"true"}""", "The site did not take it (200).")]
    [InlineData(200, "<html>", "The site did not take it (200).")]
    [InlineData(202, """{"sent":true}""", "The site did not take it (202).")]
    [InlineData(502, "[1]", "The site did not take it (502).")]
    [InlineData(500, """{"error":{"a":1}}""", "The site did not take it (500).")]
    public async Task Anything_but_a_clear_yes_is_a_failure(int status, string body, string said) => Assert.Equal(said, await Send(Says(status, body)));

    [Fact]
    public async Task No_answer_is_said_too()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), BugReport.Patience);
        Assert.Equal("The site cannot be reached.", await Send(new Site(_ => throw new HttpRequestException("x"))));
        var slow = new Site(async ct => { await Task.Delay(Timeout.Infinite, ct); return new(); });
        Assert.StartsWith("The site took too long", await Send(slow, patience: TimeSpan.FromMilliseconds(50)));
        using var stop = new CancellationTokenSource(50);
        Assert.Equal("Sending was stopped.", await Send(slow, ct: stop.Token));
    }

    [Fact]
    public void The_limits_are_kept_and_the_newest_lines_win()
    {
        var many = Make(new string('a', 500), [.. Enumerable.Range(1, 30).Select(i => "line " + i)]);
        Assert.Equal(300, many.What.Length);
        Assert.Equal(Enumerable.Range(19, 12).Select(i => "10:30:00 line " + i), many.Log);
        var big = Make("x", [.. Enumerable.Range(1, 30).Select(i => $"{i} " + string.Concat(Enumerable.Repeat("word ", 60)))]);
        Assert.All(big.Log, l => Assert.True(l.Length <= 160));
        Assert.True(big.Log.Sum(l => l.Length) is > 700 and <= 900);
        Assert.StartsWith("10:30:00 30 ", big.Log[^1]);
        Assert.DoesNotContain(Make(string.Concat(Enumerable.Repeat("😀", 200)) + "a").What, c => c == '\uFFFD');
        Assert.True(char.IsLowSurrogate(Make("a" + string.Concat(Enumerable.Repeat("😀", 200))).What[^2]));
    }

    [Theory]
    [InlineData(@"cannot open 'C:\Users\Someone Else\App Data\x y\a.png' now", "cannot open '…' now")]
    [InlineData(@"C:\Users\Jane Doe crashed", "… crashed")]
    [InlineData(@"D:/Someone/map.png is gone", "… is gone")]
    [InlineData(@"\\server\someone\map.png is gone", "… is gone")]
    [InlineData("/home/someone/x is gone", "… is gone")]
    [InlineData("jane doe and MIKA, not Mikado", "… and …, not Mikado")]
    [InlineData("key was xMyOwnKey77x", "key was x…x")]
    [InlineData("AIzaSyA1234567890abc or sk-ant-api03-abcdef", "… or …")]
    [InlineData("password: hunter2 and token=abc", "password: … and token=…")]
    [InlineData("my password is hunter2", "my password is …")]
    [InlineData("Authorization: Bearer a.b.c", "Authorization: …")]
    [InlineData("code ABCD-EFGH-JKMN-PQRS", "code …")]
    [InlineData("mail me@example.com or 76561198000000001", "mail … or …")]
    [InlineData("https://a.example/x?key=1 fails", "https://a.example/x… fails")]
    [InlineData("the api key is missing at https://hens333.com/callouts/ in System.InvalidOperationException", "the api key is missing at https://hens333.com/callouts/ in System.InvalidOperationException")]
    public void Private_things_are_taken_out(string wrote, string sent)
    {
        Assert.Equal(sent, Make(wrote).What);
        Assert.Equal("10:30:00 " + sent, Assert.Single(Make("x", wrote).Log));
    }

    [Fact]
    public void No_webhook_link_or_long_key_gets_through()
    {
        var link = string.Join('/', "https://discord.com/api", "webhooks", "123", "abc-DEF");
        Assert.Equal("see … there", Make($"see {link} there").What);
        // at the end of the room: half of it must not be left
        var text = Make(new string('a', 285) + " " + new string('b', 20) + "1234567890.abc.def").What;
        Assert.DoesNotContain("b", text);
    }

    [Fact]
    public void The_log_is_in_the_order_of_time()
    {
        NetEntry[] net = [new(new(2026, 12, 24, 10, 0, 5), "ntfy.sh", "Lobby", 5, "timeout"), new(new(2026, 12, 24, 10, 0, 4), "ntfy.sh", "Lobby", 5, "200"), new(new(2026, 12, 24, 10, 0, 1), "hens333.com", "Maps", 5, "404")];
        const string errors = "2026-12-24T10:00:03 System.IO.IOException: gone\r\n   at System.IO.File.Open(String path)\r\n   at Lantern.Engine.Save(String x)\r\n\r\nno date\n\n";
        var lines = BugReport.LogLines([new(new(2026, 12, 24, 10, 0, 2), "page MapsPage")], net, errors);
        Assert.Equal(["hens333.com: 404", "page MapsPage", "error: System.IO.IOException: gone", "at Lantern.Engine.Save", "ntfy.sh: timeout"], lines.Select(l => l.Text));
        Assert.Empty(BugReport.LogLines([], [], ""));
    }

    /// <param name="ago">Minutes before the report.</param>
    [Theory]
    [InlineData(new[] { 25, 19, 11, 6, 1 }, 4)]                                         // everything of the 20 minutes
    [InlineData(new[] { 19, 18, 17, 16, 15, 14, 13, 12, 9, 8, 7, 6, 1 }, 5)]            // too much: 10
    [InlineData(new[] { 19, 9, 9, 8, 8, 8, 7, 7, 7, 6, 6, 4, 3, 1 }, 3)]                // still too much: 5
    [InlineData(new[] { 9, 4, 4, 4, 4, 4, 3, 3, 3, 3, 3, 2, 2, 2, 1, 1 }, 12)]          // and then the newest
    public void The_last_20_minutes_go_along_or_10_or_5(int[] ago, int lines)
    {
        var report = new BugReport("x", "1", "Windows 11", ago.Select((m, i) => new LogLine(Now.AddMinutes(-m), "step " + i)), Now, [], []);
        Assert.Equal(ago.Select((m, i) => $"{Now.AddMinutes(-m):HH:mm:ss} step {i}").TakeLast(lines), report.Log);
    }

    [Fact]
    public void Actions_are_forgotten_after_20_minutes_and_repeats_are_counted()
    {
        var log = new ActionLog();
        log.Add(Now.AddMinutes(-21), "old");
        log.Add(Now.AddMinutes(-2), "shortcut: map");
        log.Add(Now.AddMinutes(-1), "shortcut: map");
        log.Add(Now, "page MapsPage");
        Assert.Equal([new LogLine(Now.AddMinutes(-1), "shortcut: map (2 times)"), new LogLine(Now, "page MapsPage")], log.Snapshot());
        for (var i = 0; i < 1000; i++) log.Add(Now, "x" + i);
        Assert.Equal(500, log.Snapshot().Count);
    }

    [Fact]
    public void The_copy_reads_like_the_message()
    {
        Assert.Equal("Lantern app bug report: the map stays\nVersion: 1.2.3\nSystem: Windows 11\nLog:\n  10:30:00 a", Make("the map stays", "a").Text());
        Assert.Equal(["Windows 10", "Windows 11", "Windows 6.3"], new[] { new Version(10, 0, 19045), new Version(10, 0, 26100), new Version(6, 3, 9600) }.Select(BugReport.Windows));
        Assert.Equal(5, JsonDocument.Parse(Make("x").Json()).RootElement.EnumerateObject().Count());
    }
}
