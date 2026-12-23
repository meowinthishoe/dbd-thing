using System.Net;
using System.Security.Cryptography;
using System.Text;
using Lantern.Core;

namespace Lantern.Tests;

public class UpdaterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid());
    private readonly byte[] _setup = RandomNumberGenerator.GetBytes(300_000);

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); GC.SuppressFinalize(this); }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<string> Seen = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Seen.Add(r.RequestUri!.ToString()); return Task.FromResult(answer(r)); }
    }

    private static string Release(string tag, string name, string digest, long size = 300_000) =>
        $$"""{"tag_name":"{{tag}}","assets":[{"id":1,"name":"{{name}}.sha256","size":90,"digest":null},{"id":7,"name":"{{name}}","size":{{size}},"digest":"{{digest}}"}]}""";

    private (Updater, Server) GitHub(string release, byte[]? file = null, string place = "https://release-assets.githubusercontent.com/x?sig=1")
    {
        var server = new Server(r => r.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal) ? new(HttpStatusCode.OK) { Content = new StringContent(release) }
            : r.RequestUri.Host == "api.github.com" ? new(HttpStatusCode.Found) { Headers = { Location = new Uri(place) } }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(file ?? _setup) });
        return (new Updater(new HttpClient(new GuardedHandler(new NetLog(), server)), new Version(0, 9, 0)), server);
    }

    private string Hash => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(_setup));

    [Fact]
    public async Task Newer_version_is_found_and_fetched()
    {
        var (updater, _) = GitHub(Release("v0.10.0", "Lantern-Setup-0.10.0.exe", Hash));
        var update = await updater.CheckAsync(default);
        Assert.Equal(new Version(0, 10, 0), update!.Version);                // 0.10 is newer than 0.9
        var path = await updater.DownloadAsync(update, _folder, null, default);
        Assert.Equal(_setup, File.ReadAllBytes(path));
        Assert.Equal("Lantern-Setup-0.10.0.exe", Path.GetFileName(Assert.Single(Directory.GetFiles(_folder))));
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.8.7")]
    public async Task Same_or_older_is_no_update(string v)
    {
        var (updater, _) = GitHub(Release("v" + v, $"Lantern-Setup-{v}.exe", Hash));
        Assert.Null(await updater.CheckAsync(default));
    }

    [Fact]
    public async Task A_changed_shortened_or_longer_file_is_refused_and_deleted()
    {
        var changed = (byte[])_setup.Clone();
        changed[1000] ^= 1;
        foreach (var file in new[] { changed, _setup[..^1], [.. _setup, 0] })
        {
            var (updater, _) = GitHub(Release("v1.0.0", "Lantern-Setup-1.0.0.exe", Hash), file);
            var update = await updater.CheckAsync(default);
            await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(update!, _folder, null, default));
            Assert.Empty(Directory.GetFiles(_folder));
        }
    }

    [Theory]
    [InlineData("https://example.com/setup.exe")]
    [InlineData("http://release-assets.githubusercontent.com/setup.exe")]
    public async Task Another_address_is_never_followed(string place)
    {
        var (updater, server) = GitHub(Release("v1.0.0", "Lantern-Setup-1.0.0.exe", Hash), place: place);
        var update = await updater.CheckAsync(default);
        await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(update!, _folder, null, default));
        Assert.DoesNotContain(place, server.Seen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tag_name":"v1.0.0","assets":[]}""")]
    [InlineData("""{"tag_name":"v1.0.0/../x","assets":[]}""")]
    [InlineData("""{"tag_name":"v1.0.0","assets":[{"id":7,"name":"Lantern-Setup-1.0.0.exe","size":5,"digest":null}]}""")]
    [InlineData("""{"tag_name":"v1.0.0","assets":[{"id":7,"name":"Lantern-Setup-1.0.0.exe","size":5}]}""")]
    [InlineData("""{"tag_name":"v1.0.0","assets":[{"id":7,"name":"Other.exe","size":5,"digest":"sha256:00"}]}""")]
    public void Odd_answers_give_a_plain_message(string json) => Assert.Throws<UpdateException>(() => Updater.Read(Encoding.UTF8.GetBytes(json)));

    [Theory]
    [InlineData(403, "0", 25 * 60, null, "Try again in 25 min")]
    [InlineData(403, "0", -5, null, "Try again in 1 min")]
    [InlineData(429, null, null, 90, "Try again in 2 min")]
    [InlineData(403, "12", null, null, "error 403")]
    [InlineData(502, null, null, null, "error 502")]
    public void A_refusal_says_why(int code, string? left, int? reset, int? retry, string expected)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_798_000_000);
        using var r = new HttpResponseMessage((HttpStatusCode)code);
        if (left is not null) r.Headers.Add("x-ratelimit-remaining", left);
        if (reset is { } s) r.Headers.Add("x-ratelimit-reset", (now.ToUnixTimeSeconds() + s).ToString());
        if (retry is { } w) r.Headers.RetryAfter = new(TimeSpan.FromSeconds(w));
        Assert.Contains(expected, Updater.Reason(r, now));
    }

    [Theory]
    [InlineData(503, 1, 2, true)]                       // a hiccup: asked once more
    [InlineData(503, 9, 2, false)]
    [InlineData(403, 9, 1, false)]                      // asking again would only make it worse
    public async Task Only_a_hiccup_is_asked_again(int code, int times, int asked, bool found)
    {
        var n = 0;
        var server = new Server(_ => n++ < times ? new((HttpStatusCode)code) : new(HttpStatusCode.OK) { Content = new StringContent(Release("v1.0.0", "Lantern-Setup-1.0.0.exe", Hash)) });
        var updater = new Updater(new HttpClient(new GuardedHandler(new NetLog(), server)), new Version(0, 9, 0)) { Pause = TimeSpan.Zero };
        if (found) Assert.NotNull(await updater.CheckAsync(default));
        else await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(default));
        Assert.Equal(asked, server.Seen.Count);
    }

    [Fact]
    public void Changelog_names_the_version_being_built()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "CHANGELOG.md"))) root = root.Parent;
        var entries = Changelog.Read(File.ReadAllText(Path.Combine(root.FullName, "CHANGELOG.md")));
        Assert.Contains($"<Version>{entries[0].Version}</Version>", File.ReadAllText(Path.Combine(root.FullName, "Directory.Build.props")));
        Assert.All(entries, e => Assert.NotEmpty(e.Changes));
        Assert.Equal(entries.OrderByDescending(e => e.Version).Select(e => e.Version), entries.Select(e => e.Version));
    }

    [Fact]
    public void Only_the_list_of_changes_is_taken_from_a_release()
    {
        Assert.Equal(["One", "Two"], Changelog.FromRelease("## What's new\r\n\r\n- One\r\n- Two\r\n\r\n## Install\r\n- not this"));
        Assert.Empty(Changelog.FromRelease(null));
        Assert.Equal(300, Changelog.FromRelease("- " + new string('x', 5000))[0].Length);
    }

    /// <summary>The published release, for real. Only when asked for: LANTERN_LIVE_UPDATE=1.</summary>
    [Fact]
    public async Task Live_release_can_be_fetched()
    {
        if (Environment.GetEnvironmentVariable("LANTERN_LIVE_UPDATE") != "1") return;
        using var http = GuardedHandler.CreateListener(new NetLog());
        var updater = new Updater(http, new Version(0, 0, 1));
        var update = await updater.CheckAsync(default);
        Assert.NotNull(update);
        Assert.True(File.Exists(await updater.DownloadAsync(update, _folder, null, default)));
    }
}
