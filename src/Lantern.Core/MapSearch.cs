namespace Lantern.Core;

/// <summary>Type-to-find: every word may be the start or a part of a map name, a short name or a realm, typos included. Best match first.</summary>
public static class MapSearch
{
    private static readonly PerCatalog<List<(MapInfo Map, string[] Name, string[] Other, string[] Realm)>> Index =
        new(maps => maps.Select(m => (m, Words(m.Name), m.Aliases.SelectMany(Words).ToArray(), Words(m.Realm))).ToList());

    private static string[] Words(string text) =>
        text.Split([' ', '-', '/', '('], StringSplitOptions.RemoveEmptyEntries).Select(NameText.Key).Where(w => w.Length > 0).ToArray();

    public static IReadOnlyList<MapInfo> Find(string query)
    {
        var words = Words(query);
        if (words.Length == 0) return MapCatalog.All;
        List<(MapInfo Map, int Score)> Scored(bool typos) =>
            [.. Index.Value.Select(e => (e.Map, Score: Total(words, w => Score(w, e.Map, e.Name, e.Other, e.Realm, typos)))).Where(e => e.Score > 0)];
        var found = Scored(typos: false);
        if (found.Count == 0) found = Scored(typos: true);
        return [.. found.OrderByDescending(e => e.Score).Select(e => e.Map)];        // stable: equal ones keep the catalogue's order
    }

    private static int Total(string[] words, Func<string, int> score)
    {
        var sum = 0;
        foreach (var w in words)
        {
            var s = score(w);
            if (s == 0) return 0;
            sum += s;
        }
        return sum;
    }

    private static int Score(string w, MapInfo map, string[] name, string[] other, string[] realm, bool typos)
    {
        if (w.Length == 1 && w[0] is >= '1' and <= '5') return map.Variant == w[0] - '0' ? 10 : 0;       // "coal 2"
        if (name.Contains(w)) return 10;
        if (name.Any(n => n.StartsWith(w, StringComparison.Ordinal))) return 8;
        if (other.Any(n => n.StartsWith(w, StringComparison.Ordinal))) return 6;
        if (realm.Any(n => n.StartsWith(w, StringComparison.Ordinal))) return 4;
        if (w.Length >= 3 && name.Concat(other).Concat(realm).Any(n => n.Contains(w, StringComparison.Ordinal))) return 2;
        if (!typos || w.Length < 4) return 0;
        // half-typed words count too, so compare with the start of the longer word
        return name.Concat(other).Concat(realm).Any(n => n.Length >= w.Length - 1 &&
            Math.Max(NameText.Similarity(w, n[..Math.Min(n.Length, w.Length)]), NameText.Similarity(w, n[..Math.Min(n.Length, w.Length + 1)])) >= 0.7) ? 1 : 0;
    }
}
