using System.Text.Json.Serialization;

namespace Lantern.Core;

/// <summary>
/// Finds a map for a 1v1: the players ban maps, and one of the rest is drawn. Never changed itself, every step gives a
/// new one. In a lobby each player only changes their own bans, so two who click at the same time do not undo each other.
/// </summary>
public sealed record MapDraw
{
    public const int MostMaps = 100;                       // a message has to fit through the relay
    private const int MostPlayers = 8;                     // more than a lobby has: some may have left

    /// <param name="Step">Counts the changes of this player: the higher one is the newer one.</param>
    /// <param name="Maps">Places in the pool, which are shorter to send than names.</param>
    public sealed record Banned([property: JsonPropertyName("p")] string Player, [property: JsonPropertyName("s")] int Step, [property: JsonPropertyName("i")] int[] Maps);

    [JsonPropertyName("l")] public string[] Pool { get; init; } = [];
    [JsonPropertyName("b")] public Banned[] Bans { get; init; } = [];
    /// <summary>The map that was drawn last.</summary>
    [JsonPropertyName("m")] public string? Drawn { get; init; }
    [JsonPropertyName("n")] public int Draws { get; init; }

    /// <summary>What comes from outside is only used when all of it makes sense.</summary>
    [JsonIgnore]
    public bool IsSound =>
        Pool is { Length: <= MostMaps } && Pool.All(Id) && Pool.Distinct().Count() == Pool.Length && (Drawn is null || Id(Drawn)) && Draws is >= 0 and <= 1_000_000 &&
        Bans is { Length: <= MostPlayers } && Bans.All(b => b is { Player.Length: > 0 and <= 16, Step: >= 1 and <= 1_000_000, Maps.Length: <= MostMaps } && b.Maps.All(i => i >= 0 && i < Pool.Length)) &&
        Bans.Select(b => b.Player).Distinct().Count() == Bans.Length;

    private static bool Id(string? s) => s is { Length: > 0 and <= 50 } && s.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>The maps a player has chosen to draw from, in the order of the catalogue.</summary>
    /// <param name="ids">null for all that are in normal matches</param>
    public static IReadOnlyList<MapInfo> Choice(IReadOnlyCollection<string>? ids) =>
        [.. MapCatalog.All.Where(m => ids is null ? !m.CustomOnly : ids.Contains(m.Id))];

    /// <summary>Without those this version of Lantern does not know.</summary>
    [JsonIgnore] public IReadOnlyList<MapInfo> Maps => [.. Pool.Select(MapCatalog.ById).OfType<MapInfo>()];

    /// <summary>The maps that nobody has banned.</summary>
    [JsonIgnore] public IReadOnlyList<MapInfo> Left => [.. Maps.Where(m => BannedBy(m) is null)];

    [JsonIgnore] public bool AnyBans => Bans.Any(b => b.Maps.Length > 0);

    /// <summary>Who banned this map; null when nobody did.</summary>
    public string? BannedBy(MapInfo map) => Array.IndexOf(Pool, map.Id) is >= 0 and var at ? Array.Find(Bans, b => b.Maps.Contains(at))?.Player : null;

    public int BansOf(string player) => Array.Find(Bans, b => b.Player == player)?.Maps.Length ?? 0;

    /// <summary>Whose turn it is to ban: whoever has banned the fewest, the first of them.</summary>
    public string? Next(IEnumerable<string> players) => players.MinBy(BansOf);

    /// <summary>The same one when this map cannot be banned: it is already, is not in the pool, or is the last one left.</summary>
    public MapDraw Ban(MapInfo map, string player) =>
        Array.IndexOf(Pool, map.Id) is >= 0 and var at && BannedBy(map) is null && Left.Count > 1 ? Change(player, maps => [.. maps, at]) : this;

    public MapDraw Unban(MapInfo map) => BannedBy(map) is { } player ? Change(player, maps => [.. maps.Where(i => Pool[i] != map.Id)]) : this;

    private MapDraw Change(string player, Func<int[], int[]> change)
    {
        var old = Array.Find(Bans, b => b.Player == player) ?? new Banned(player, 0, []);
        var now = new Banned(player, old.Step + 1, change(old.Maps));
        return this with { Bans = old.Step == 0 ? [.. Bans, now] : [.. Bans.Select(b => b == old ? now : b)] };
    }

    /// <summary>Other maps to draw from. Bans of the ones that stay are kept.</summary>
    public MapDraw With(IEnumerable<MapInfo> maps)
    {
        string[] pool = [.. maps.Select(m => m.Id).Take(MostMaps)];
        return pool.SequenceEqual(Pool) ? this
            : this with { Pool = pool, Bans = [.. Bans.Select(b => b with { Step = b.Step + 1, Maps = [.. b.Maps.Select(i => Array.IndexOf(pool, Pool[i])).Where(i => i >= 0)] })] };
    }

    public MapDraw WithoutBans() => this with { Bans = [] };

    /// <summary>One of the maps that are left. Not the one of the last time again, unless there is no other.</summary>
    /// <returns>The same one when no map is left.</returns>
    public MapDraw Draw(Func<int, int>? random = null)
    {
        var left = Left;
        if (left.Count > 1) left = [.. left.Where(m => m.Id != Drawn)];
        return left.Count == 0 ? this : this with { Drawn = left[(random ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32)(left.Count)].Id, Draws = Math.Min(Draws + 1, 1_000_000) };
    }

    /// <summary>Puts together what two players know of the same draw: of everybody the newer bans, and the newer map.</summary>
    public MapDraw And(MapDraw other)
    {
        // only after somebody came back who had forgotten everything: no matter which, but the same one for both
        if (!other.Pool.SequenceEqual(Pool)) return string.CompareOrdinal(string.Join(' ', other.Pool), string.Join(' ', Pool)) > 0 ? other : this;
        var newer = other.Draws > Draws || other.Draws == Draws && string.CompareOrdinal(other.Drawn, Drawn) > 0;
        var bans = Bans.Concat(other.Bans).GroupBy(b => b.Player).Select(g => g.OrderByDescending(b => b.Step).ThenBy(Text, StringComparer.Ordinal).First()).OrderBy(b => b.Player, StringComparer.Ordinal).Take(MostPlayers);
        return this with { Bans = [.. bans], Drawn = newer ? other.Drawn : Drawn, Draws = newer ? other.Draws : Draws };
    }

    /// <summary>Whether both say the same.</summary>
    public bool Same(MapDraw other) =>
        Draws == other.Draws && Drawn == other.Drawn && Pool.SequenceEqual(other.Pool) && Bans.Select(Text).Order(StringComparer.Ordinal).SequenceEqual(other.Bans.Select(Text).Order(StringComparer.Ordinal));

    private static string Text(Banned b) => $"{b.Player} {b.Step} {string.Join(' ', b.Maps)}";
}
