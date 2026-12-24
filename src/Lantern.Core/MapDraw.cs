namespace Lantern.Core;

/// <summary>Finds a map for a 1v1: the players take turns to ban maps, and one of the rest is drawn.</summary>
public sealed class MapDraw(Func<int, int>? random = null)
{
    private readonly Func<int, int> _random = random ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32;
    private readonly List<(string Id, int Player)> _bans = [];

    /// <summary>The map that was drawn last.</summary>
    public MapInfo? Drawn { get; private set; }

    public int Bans => _bans.Count;

    /// <summary>The maps to draw from, in the order of the catalogue.</summary>
    /// <param name="ids">null for all that are in normal matches</param>
    public static IReadOnlyList<MapInfo> Pool(IReadOnlyCollection<string>? ids) =>
        [.. MapCatalog.All.Where(m => ids is null ? !m.CustomOnly : ids.Contains(m.Id))];

    /// <summary>Who banned this map; null when nobody did.</summary>
    public int? BannedBy(MapInfo map) => _bans.FindIndex(b => b.Id == map.Id) is >= 0 and var i ? _bans[i].Player : null;

    /// <summary>Whose turn it is to ban: whoever has banned the fewest, the first of them.</summary>
    public int Next(int players) => Enumerable.Range(0, players).MinBy(p => _bans.Count(b => b.Player == p));

    /// <summary>Bans a map for the player whose turn it is, or takes the ban back.</summary>
    /// <returns>false when it is the last one that is left.</returns>
    public bool Ban(MapInfo map, IReadOnlyList<MapInfo> pool, int players)
    {
        if (_bans.RemoveAll(b => b.Id == map.Id) > 0) return true;
        if (Left(pool).Count <= 1) return false;
        _bans.Add((map.Id, Next(players)));
        return true;
    }

    /// <summary>The maps of the pool that nobody has banned.</summary>
    public IReadOnlyList<MapInfo> Left(IReadOnlyList<MapInfo> pool) => [.. pool.Where(m => BannedBy(m) is null)];

    /// <summary>One of the maps that are left. Not the one of the last time again, unless there is no other.</summary>
    public MapInfo? Draw(IReadOnlyList<MapInfo> pool)
    {
        var left = Left(pool);
        if (left.Count > 1) left = [.. left.Where(m => m.Id != Drawn?.Id)];
        return left.Count == 0 ? null : Drawn = left[_random(left.Count)];
    }

    public void ClearBans() => _bans.Clear();
}
