using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern.Core;

public sealed record Update(Version Version, long AssetId, long Size, string Sha256, IReadOnlyList<string> Changes)
{
    public string FileName => $"Lantern-Setup-{Version}.exe";
}

/// <summary>A sentence for the user.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Looks for a newer release of this one repository and fetches its setup. The setup is only accepted when it is newer
/// than the running version and its SHA-256 is the one GitHub states for it. Running it is left to a click by the user.
/// </summary>
public sealed partial class Updater(HttpClient http, Version current)
{
    public const string Repository = "meowinthishoe/dbd-thing";
    public const string Page = $"https://github.com/{Repository}/releases/latest";
    private const long Largest = 300L * 1024 * 1024;
    private const int LongestAnswer = 1024 * 1024;

    /// <summary>null when this is the newest version.</summary>
    public async Task<Update?> CheckAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            const string latest = $"https://{GuardedHandler.Releases}/repos/{Repository}/releases/latest";
            var response = await GetAsync(latest, "application/vnd.github+json", limit.Token).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500)                // a hiccup over there is often gone a moment later
            {
                response.Dispose();
                await Task.Delay(Pause, limit.Token).ConfigureAwait(false);
                response = await GetAsync(latest, "application/vnd.github+json", limit.Token).ConfigureAwait(false);
            }
            using var answer = response;
            if (response.StatusCode == HttpStatusCode.NotFound) throw new UpdateException("No release was found.");
            if (!response.IsSuccessStatusCode) throw new UpdateException(Reason(response, DateTimeOffset.Now));
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var text = new MemoryStream();
            await CopyAsync(stream, text, LongestAnswer, null, limit.Token).ConfigureAwait(false);
            var update = Read(text.ToArray());
            return update.Version > current ? update : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException("No connection to GitHub.");
        }
    }

    internal TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Why GitHub said no, and what helps.</summary>
    internal static string Reason(HttpResponseMessage response, DateTimeOffset now)
    {
        string? Header(string name) => response.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;
        var code = (int)response.StatusCode;
        if (code is 403 or 429 && (code == 429 || Header("x-ratelimit-remaining") == "0" || response.Headers.RetryAfter is not null))
        {
            // 60 an hour without an account, for everybody who shares the address: a VPN, a dormitory, some providers
            var minutes = response.Headers.RetryAfter?.Delta?.TotalMinutes
                ?? (long.TryParse(Header("x-ratelimit-reset"), out var at) && at is > 0 and < 100_000_000_000 ? (DateTimeOffset.FromUnixTimeSeconds(at) - now).TotalMinutes : 60);
            var wait = Math.Clamp((int)Math.Ceiling(minutes), 1, 60);
            return $"GitHub has had too many requests from your internet address, which others may share (a VPN, for example). Try again in {wait} min, or get the setup from the release page.";
        }
        return code >= 500 ? $"GitHub has a problem of its own right now (error {code}). Try again later, or get the setup from the release page."
            : $"GitHub refused the request (error {code}). Get the setup from the release page instead.";
    }

    internal static Update Read(byte[] json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var tag = Tag().Match(d.RootElement.GetProperty("tag_name").GetString() ?? "");
            if (!tag.Success) throw new UpdateException("The newest release has no usable version number.");
            var version = Version.Parse(tag.Groups[1].Value);
            foreach (var a in d.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != $"Lantern-Setup-{version}.exe") continue;
                var digest = Digest().Match(a.GetProperty("digest").GetString() ?? "");
                var size = a.GetProperty("size").GetInt64();
                if (!digest.Success || size is <= 0 or > Largest) break;
                return new Update(version, a.GetProperty("id").GetInt64(), size, digest.Groups[1].Value,
                    Changelog.FromRelease(d.RootElement.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null));
            }
            throw new UpdateException("The newest release has no setup that can be checked.");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new UpdateException("GitHub's answer could not be read.");
        }
    }

    /// <summary>Returns the path of the checked setup. Anything else is deleted again.</summary>
    public async Task<string> DownloadAsync(Update update, string folder, IProgress<int>? percent, CancellationToken ct)
    {
        var path = Path.Combine(folder, update.FileName);
        var part = path + ".part";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(20));
        try
        {
            Directory.CreateDirectory(folder);
            using var first = await GetAsync($"https://{GuardedHandler.Releases}/repos/{Repository}/releases/assets/{update.AssetId}", "application/octet-stream", limit.Token).ConfigureAwait(false);
            // GitHub answers with the address of its file store. The guard refuses any other place.
            if ((int)first.StatusCode >= 400) throw new UpdateException(Reason(first, DateTimeOffset.Now));
            if (first.StatusCode != HttpStatusCode.Found || first.Headers.Location is not { IsAbsoluteUri: true } place) throw new UpdateException("The download is not available.");
            using var response = await GetAsync(place.AbsoluteUri, null, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new UpdateException("The download is not available.");
            using (var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
            using (var file = File.Create(part))
                await CopyAsync(stream, file, update.Size, percent, limit.Token).ConfigureAwait(false);
            using (var file = File.OpenRead(part))
            {
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, limit.Token).ConfigureAwait(false));
                if (file.Length != update.Size || hash != update.Sha256) throw new UpdateException("The download is damaged or not the published file. It was deleted.");
            }
            File.Move(part, path, overwrite: true);
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException("The download did not work. Check the connection and the free disk space.");
        }
        finally
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private Task<HttpResponseMessage> GetAsync(string address, string? accept, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("User-Agent", "Lantern");            // GitHub asks for a name; nothing about the user is in it
        if (accept is not null) request.Headers.Add("Accept", accept);
        return http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task CopyAsync(Stream from, Stream to, long most, IProgress<int>? percent, CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        long done = 0;
        var said = -1;
        int n;
        while ((n = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            done += n;
            if (done > most) throw new UpdateException("The answer is larger than it should be.");
            await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            var now = (int)(done * 100 / most);
            if (now != said) percent?.Report(said = now);
        }
    }

    [GeneratedRegex(@"^v(\d{1,5}\.\d{1,5}\.\d{1,5})\z")]
    private static partial Regex Tag();

    [GeneratedRegex(@"^sha256:([0-9a-f]{64})\z")]
    private static partial Regex Digest();
}
