using System.Net;

namespace Lantern.Core;

public sealed record NetEntry(DateTime Time, string Host, string Purpose, long SentBytes, string Result);

/// <summary>Every connection the program makes, shown live on the Safety page. Never holds keys or content.</summary>
public sealed class NetLog
{
    private readonly LinkedList<NetEntry> _entries = new();
    private const int Keep = 200;

    public event Action<NetEntry>? Added;

    public void Add(NetEntry e)
    {
        lock (_entries)
        {
            _entries.AddFirst(e);
            if (_entries.Count > Keep) _entries.RemoveLast();
        }
        Added?.Invoke(e);
    }

    public NetEntry[] Snapshot() { lock (_entries) return [.. _entries]; }
}

/// <summary>
/// The only way out to the internet. A request to any host that is not listed here fails before a connection is made,
/// redirects are not followed, and plain http is refused.
/// </summary>
public sealed class GuardedHandler(NetLog log, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    public const string Gemini = "generativelanguage.googleapis.com";
    public const string Claude = "api.anthropic.com";
    public const string Callouts = "hens333.com";
    public const string Relay = "ntfy.sh";
    public const string News = "dbd.tricky.lol";
    public const string Wiki = "deadbydaylight.wiki.gg";
    public const string Queues = "api2.deadbyqueue.com";
    public const string Reports = "www.ibemeowing.xyz";
    public const string Releases = "api.github.com";
    public const string ReleaseFiles = "release-assets.githubusercontent.com";

    public static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(ServerBlock.Regions.Select(r => KeyValuePair.Create(ServerPing.Host(r.Code), "Ping of a server region")))
    {
        [Gemini] = "Translate chat (Gemini)",
        [Claude] = "Translate chat (Claude)",
        [Callouts] = "Download callout maps",
        [Relay] = "Lobby (encrypted)",
        [News] = "Shrine, events and perks",
        [Wiki] = "Pictures for the overlays",
        [Queues] = "Queue times of the servers",
        [Reports] = "Send a bug report",
        [ServerPing.RangesHost] = "Addresses of the server regions",
        [Releases] = "Look for an update",
        [ReleaseFiles] = "Download an update",
    };

    public static HttpClient CreateClient(NetLog log) =>
        new(new GuardedHandler(log, new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = DecompressionMethods.All,
        }))
        { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 32 * 1024 * 1024 };

    /// <summary>For the lobby's long-running answer and big downloads: same guard, no overall time limit.</summary>
    public static HttpClient CreateListener(NetLog log)
    {
        var client = CreateClient(log);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("no address");
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !Allowed.TryGetValue(uri.Host, out var purpose))
        {
            log.Add(new NetEntry(DateTime.Now, uri.Host, "blocked: not on the list", 0, "refused"));
            throw new HttpRequestException($"Lantern does not connect to {uri.Host}.");
        }
        var size = request.Content?.Headers.ContentLength ?? 0;
        try
        {
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            log.Add(new NetEntry(DateTime.Now, uri.Host, purpose, size, ((int)response.StatusCode).ToString()));
            return response;
        }
        catch (Exception e)
        {
            log.Add(new NetEntry(DateTime.Now, uri.Host, purpose, size, e is OperationCanceledException ? "timeout" : "no connection"));
            throw;
        }
    }
}
