using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Lantern.Core;

/// <summary>
/// Passes the lobby's sealed texts through ntfy.sh, a free public message relay that needs no account. The players
/// only ever connect to it, never to each other, so nobody in a lobby learns another player's IP address and no router
/// has to be opened. The relay sees the players' addresses and unreadable text, and is asked not to store any of it.
/// </summary>
public sealed class Relay(HttpClient send, HttpClient listen, string channel) : ILobbyWire
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(120);       // it says "keepalive" more often than this
    private const int LongestLine = 16 * 1024;
    private readonly CancellationTokenSource _stop = new();

    public event Action<string>? Received;
    public event Action<bool>? Connected;

    public void Start() => _ = Task.Run(Listen);

    private async Task Listen()
    {
        var wait = 2;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await listen.GetAsync($"https://{GuardedHandler.Relay}/{channel}/json", HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                await ReadLines(stream, limit, () => wait = 2).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidDataException) { }
            if (_stop.IsCancellationRequested) return;
            Connected?.Invoke(false);
            try { await Task.Delay(TimeSpan.FromSeconds(wait), _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            wait = Math.Min(wait * 2, 120);
        }
    }

    private async Task ReadLines(Stream stream, CancellationTokenSource limit, Action opened)
    {
        var buffer = new byte[4096];
        var line = new MemoryStream();
        while (true)
        {
            limit.CancelAfter(Silence);
            var n = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (n == 0) return;
            for (var i = 0; i < n; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length >= LongestLine) throw new InvalidDataException("line too long");
                    line.WriteByte(buffer[i]);
                    continue;
                }
                Line(line.ToArray(), opened);
                line.SetLength(0);
            }
        }
    }

    private void Line(byte[] json, Action opened)
    {
        string? kind, message;
        try
        {
            using var d = JsonDocument.Parse(json);
            kind = d.RootElement.GetProperty("event").GetString();
            message = d.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return; }
        if (kind == "open") { opened(); Connected?.Invoke(true); }
        else if (kind == "message" && message is not null) Received?.Invoke(message);
    }

    public async Task<bool> SendAsync(string text)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{GuardedHandler.Relay}/{channel}") { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(text)) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            request.Headers.Add("Cache", "no");              // do not store it on the server
            request.Headers.Add("Firebase", "no");           // do not pass it on to phones
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await send.SendAsync(request, limit.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ObjectDisposedException) { return false; }
    }

    public void Dispose() { _stop.Cancel(); listen.Dispose(); }
}
