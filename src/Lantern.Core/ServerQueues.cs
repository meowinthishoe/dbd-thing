using System.Globalization;
using System.Text.Json;

namespace Lantern.Core;

/// <param name="Killer">Seconds until a match, or null when it is not known.</param>
public sealed record QueueTimes(bool Online, int? Killer, int? Survivor);

/// <summary>How long others wait for a match in each region, collected by Dead by Queue (deadbyqueue.com).</summary>
public static class ServerQueues
{
    public static readonly TimeSpan GoodFor = TimeSpan.FromMinutes(5);

    /// <exception cref="HttpRequestException">No answer, or not one that can be understood.</exception>
    public static async Task<IReadOnlyDictionary<string, QueueTimes>> Ask(HttpClient http, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var (regions, queues) = (Get("regions"), Get("queues"));
        try { await Task.WhenAll(regions, queues).ConfigureAwait(false); return Parse(await regions, await queues); }
        catch (Exception e) when (e is JsonException or OperationCanceledException && !ct.IsCancellationRequested) { throw new HttpRequestException("no queue times", e); }

        async Task<string> Get(string what)
        {
            using var answer = await http.GetAsync($"https://{GuardedHandler.Queues}/{what}", limit.Token).ConfigureAwait(false);
            answer.EnsureSuccessStatusCode();
            return await answer.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        }
    }

    /// <exception cref="JsonException">Not what the site usually sends.</exception>
    public static IReadOnlyDictionary<string, QueueTimes> Parse(string regions, string queues)
    {
        using var on = JsonDocument.Parse(regions);
        using var times = JsonDocument.Parse(queues);
        if (Child(on.RootElement, "regions") is not { } there) throw new JsonException("no regions");
        var live = Child(times.RootElement, "queues") is { } q ? Child(q, "live") : null;
        var found = new Dictionary<string, QueueTimes>();
        foreach (var r in ServerBlock.Regions)
            if (there.TryGetProperty(r.Code, out var online))
            {
                var row = live is { } l ? Child(l, r.Code) : null;
                found[r.Code] = new(online.ValueKind == JsonValueKind.True, Seconds(row, "killer"), Seconds(row, "survivor"));
            }
        return found;
    }

    private static JsonElement? Child(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var c) && c.ValueKind == JsonValueKind.Object ? c : null;

    private static int? Seconds(JsonElement? row, string side) =>
        row is { } r && Child(r, side) is { } s && s.TryGetProperty("time", out var t) && int.TryParse(t.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 36000 ? n : null;

    public static string Text(int? seconds) => seconds switch { null => "?", < 60 => $"{seconds} s", _ => $"{seconds / 60}:{seconds % 60:00} min" };
}
