using System.Text.Json;

namespace Lantern.Core;

/// <param name="Owner">The character the perk belongs to; empty for one that everybody has.</param>
public sealed record ShrinePerk(string Name, string Owner);

public sealed record GameEvent(string Name, DateTimeOffset Start, DateTimeOffset End);

/// <summary>What is on in the game this week: the Shrine of Secrets and the events.</summary>
public sealed record News(IReadOnlyList<ShrinePerk> Shrine, DateTimeOffset ShrineEnd, IReadOnlyList<GameEvent> Events)
{
    private const string Site = "https://" + GuardedHandler.News + "/api/";
    private static readonly TimeSpan Ahead = TimeSpan.FromDays(14);
    private const int MostText = 80;

    /// <summary>Asks the site for both. Nothing about the player or the game goes there.</summary>
    /// <exception cref="HttpRequestException">No answer, or one that cannot be used.</exception>
    public static async Task<News> LoadAsync(HttpClient http, CancellationToken ct)
    {
        return await AskAsync(async () =>
        {
            var shrine = GetAsync(http, "shrine?includeperkinfo=1", ct);
            var events = GetAsync(http, "events", ct);
            return Read(await shrine.ConfigureAwait(false), await events.ConfigureAwait(false));
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Whatever goes wrong with this site is one kind of problem.</summary>
    internal static async Task<T> AskAsync<T>(Func<Task<T>> ask, CancellationToken ct)
    {
        try { return await ask().ConfigureAwait(false); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentOutOfRangeException)
        {
            throw new HttpRequestException("the answer cannot be read.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new HttpRequestException("the site took too long to answer."); }
    }

    internal static async Task<string> GetAsync(HttpClient http, string what, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Site + what);
        request.Headers.Add("User-Agent", "Lantern");            // the site refuses programs without a name; nothing about the user is in it
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    internal static News Read(string shrine, string events)
    {
        using var s = JsonDocument.Parse(shrine);
        using var e = JsonDocument.Parse(events);
        var perks = s.RootElement.GetProperty("perks").EnumerateArray().Take(8)
            .Select(p => new ShrinePerk(PerkBook.Clean(Text(p, "name")), Text(p, "character"))).Where(p => p.Name.Length > 0).ToList();
        var known = e.RootElement.EnumerateArray()
            .Select(x => new GameEvent(Title(x), Time(x, "start"), Time(x, "end")))
            .Where(x => x.Name.Length > 0 && x.End > x.Start).ToList();           // some have only an inner name, which says nothing
        return new News(perks, Time(s.RootElement, "end"), known);
    }

    private static string Title(JsonElement e)
    {
        var name = Text(e, "name");
        var more = e.TryGetProperty("multiplier", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 0;
        return name.Length > 0 && more > 1 ? $"{name} ({more.ToString(System.Globalization.CultureInfo.InvariantCulture)}x bloodpoints)" : name;
    }

    private static string Text(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var s = new string([.. v.GetString()!.Where(c => !char.IsControl(c))]).Trim();
        return s.Length > MostText ? s[..MostText] : s;
    }

    private static DateTimeOffset Time(JsonElement e, string name) => DateTimeOffset.FromUnixTimeSeconds(e.GetProperty(name).GetInt64());

    /// <summary>The perks somebody waits for that are in the shrine now.</summary>
    public IReadOnlyList<string> Found(IReadOnlyCollection<string> wanted, DateTimeOffset now) =>
        ShrineIsOver(now) ? [] : [.. Shrine.Select(p => p.Name).Where(wanted.Contains)];

    public bool ShrineIsOver(DateTimeOffset now) => now >= ShrineEnd;

    /// <summary>Those that are on, then those that begin within two weeks.</summary>
    public IReadOnlyList<GameEvent> Around(DateTimeOffset now) =>
        [.. Events.Where(e => e.End > now && e.Start < now + Ahead).OrderBy(e => e.Start > now).ThenBy(e => e.Start > now ? e.Start : e.End).Take(6)];

    /// <summary>"until 5 January", or "from 27 December to 5 January", in the time of this PC.</summary>
    public static string When(GameEvent e, DateTimeOffset now) => e.Start > now ? $"from {Day(e.Start)} to {Day(e.End)}" : $"until {Day(e.End)}";

    public static string Day(DateTimeOffset t) => t.ToLocalTime().ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture);
}
