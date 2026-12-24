using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

public sealed record Perk(string Name, bool Killer);

/// <summary>Perks that were rolled for one player.</summary>
public sealed record Build([property: JsonPropertyName("k")] bool Killer, [property: JsonPropertyName("p")] string[] Perks)
{
    public const int Size = 4;

    /// <summary>What comes from outside is only used when all of it makes sense.</summary>
    [JsonIgnore] public bool IsSound => Perks is { Length: >= 1 and <= Size } && Perks.All(p => PerkBook.Clean(p) is { Length: > 0 } clean && clean == p);

    /// <summary>Up to four different perks for one side, without those the player does not have.</summary>
    /// <returns>null when there is none to pick from.</returns>
    public static Build? Roll(IEnumerable<Perk> all, bool killer, IReadOnlyCollection<string> missing)
    {
        var own = all.Where(p => p.Killer == killer && !missing.Contains(p.Name)).Select(p => p.Name).Distinct().ToArray();
        RandomNumberGenerator.Shuffle<string>(own);
        return own.Length == 0 ? null : new Build(killer, own[..Math.Min(Size, own.Length)]);
    }

    public override string ToString() => string.Join(", ", Perks);
}

/// <summary>The names of all perks, kept in a file so that the site is asked only now and then.</summary>
public sealed class PerkBook
{
    public const string FileName = "perks.json";
    public static readonly TimeSpan GoodFor = TimeSpan.FromDays(7);
    private const int Most = 2000, MostText = 60;

    public List<Perk> Perks { get; set; } = [];
    public DateTime Loaded { get; set; }

    public static PerkBook Load(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            var book = File.Exists(path) ? JsonSerializer.Deserialize<PerkBook>(File.ReadAllText(path)) ?? new() : new();
            book.Perks = [.. (book.Perks ?? []).OfType<Perk>().Where(p => Clean(p.Name).Length > 0).Take(Most)];
            return book;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this));
        File.Move(path + ".new", path, overwrite: true);
    }

    /// <exception cref="HttpRequestException">No answer, or one that cannot be used.</exception>
    public static async Task<PerkBook> AskAsync(HttpClient http, CancellationToken ct) =>
        new() { Perks = await News.AskAsync(async () => Read(await News.GetAsync(http, "perks", ct).ConfigureAwait(false)), ct).ConfigureAwait(false), Loaded = DateTime.UtcNow };

    internal static List<Perk> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var perks = doc.RootElement.EnumerateObject().Take(Most)
            .Select(p => (Name: Clean(p.Value.GetProperty("name").GetString()), Role: p.Value.GetProperty("role").GetString()))
            .Where(p => p.Name.Length > 0 && p.Role is "killer" or "survivor")
            .Select(p => new Perk(p.Name, p.Role == "killer")).DistinctBy(p => p.Name).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return perks.Count > 0 ? perks : throw new FormatException("no perks");
    }

    /// <summary>One line without odd characters. The same perk is written with different blanks and apostrophes in different places.</summary>
    internal static string Clean(string? name)
    {
        var s = string.Join(' ', new string([.. (name ?? "").Select(c => char.IsWhiteSpace(c) ? ' ' : c is '‘' or '’' ? '\'' : c).Where(c => !char.IsControl(c) && c is not ('<' or '>'))]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length > MostText ? s[..MostText].Trim() : s;
    }
}
