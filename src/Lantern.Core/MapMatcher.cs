namespace Lantern.Core;

/// <param name="Score">How well the name fits, 0–1.</param>
/// <param name="RealmSeen">The realm line under the name was read too – then one look is enough.</param>
public sealed record MapMatch(MapInfo Map, double Score, bool RealmSeen);

/// <summary>Finds the map whose name is among recognised text lines.</summary>
public static class MapMatcher
{
    private const double MinName = 0.82;
    private const double MinRealm = 0.75;
    private const int ShortName = 7;       // names this short ("The Game") also occur in ordinary text

    private sealed record Entry(MapInfo Map, string Key, string RealmKey);

    private static readonly PerCatalog<Entry[]> Current = new(Index);
    private static Entry[] Entries => Current.Value;

    private static Entry[] Index(IReadOnlyList<MapInfo> maps) => [.. maps.Select(m => new Entry(m, NameText.Split(m.Name).Key, NameText.Key(m.Realm)))];

    public static MapMatch? Find(IReadOnlyList<string> lines)
    {
        MapMatch? best = null;
        var entries = Entries;
        var keys = lines.Select(NameText.Key).ToArray();

        void Try(string text, int first, int last)
        {
            var (key, variant) = NameText.Split(text);
            if (key.Length < 5) return;
            foreach (var e in entries)
            {
                if (e.Map.Variant != variant && HasVariant(entries, e.Key, variant)) continue;
                if (e.Map.Variant != variant && e.Map.Variant != 1) continue;
                var score = NameText.Similarity(key, e.Key);
                if (score < MinName) continue;
                var realm = keys.Where((_, i) => i < first || i > last)
                                .Any(k => NameText.Similarity(k, e.RealmKey) >= MinRealm);
                if (e.Key.Length <= ShortName && !realm) continue;
                // The numeral is one thin stroke: a full name that fits better always wins over it
                if (best is null || (score + (realm ? 0.1 : 0)) > best.Score + (best.RealmSeen ? 0.1 : 0))
                    best = new MapMatch(e.Map, score, realm);
            }
        }

        for (var i = 0; i < lines.Count; i++)
        {
            Try(lines[i], i, i);
            if (i + 1 < lines.Count) Try(lines[i] + " " + lines[i + 1], i, i + 1);     // long names can wrap
        }
        return best;
    }

    private static bool HasVariant(Entry[] entries, string key, int variant) => entries.Any(e => e.Key == key && e.Map.Variant == variant);

    /// <summary>The map a picture's file name or caption stands for ("Rpd East Wing", "Preschool 4", "Coal Tower II").</summary>
    public static MapInfo? FromLabel(string label) => FromLabel(label, Entries);

    internal static MapInfo? FromLabel(string label, IReadOnlyList<MapInfo> among) => FromLabel(label, Index(among));

    private static MapInfo? FromLabel(string label, Entry[] entries)
    {
        var (key, variant) = NameText.Split(label);
        if (key.Length < 4) return null;
        MapInfo? best = null;
        var bestScore = 0.85;
        foreach (var e in entries)
        {
            if (e.Map.Variant != variant) continue;
            foreach (var k in e.Map.Aliases.Select(NameText.Key).Append(e.Key))
            {
                var score = NameText.Similarity(key, k);
                if (score > bestScore) (best, bestScore) = (e.Map, score);
            }
        }
        return best;
    }
}

/// <summary>
/// Decides from look to look: a name with its realm counts at once, a name alone only when the same one was read
/// in one of the two looks before.
/// </summary>
public sealed class MapVote
{
    private string? _before, _last;

    public MapInfo? Push(MapMatch? match)
    {
        var id = match?.Map.Id;
        var agreed = match is not null && (match.RealmSeen || id == _last || id == _before);
        (_before, _last) = (_last, id);
        return agreed ? match!.Map : null;
    }
}

/// <summary>Words that are only on the screen outside a trial.</summary>
public static class MenuWords
{
    private static readonly HashSet<string> Words = ["PLAY", "READY", "UNREADY", "CANCEL", "CONTINUE"];
    private static readonly HashSet<string> Entries = [.. new[] { "RIFT PASS", "QUESTS", "STORE", "ARCHIVES", "PLAY EVENT", "EVENT INFO" }.Select(NameText.Key)];

    /// <summary>The list on the left of the main menu: two of its entries, or QUIT [ESC] below it.</summary>
    public static bool Main(IEnumerable<string> lines)
    {
        var keys = lines.Select(NameText.Key).Distinct().ToList();
        return keys.Count(Entries.Contains) >= 2 || keys.Any(k => k.StartsWith("QUIT", StringComparison.Ordinal) && k.Contains("ESC", StringComparison.Ordinal) && k.Length <= 10);
    }

    /// <summary>The big button at the bottom right (lobby, search, screen after a match).</summary>

    public static bool Any(IEnumerable<string> lines) => lines.Any(l =>
    {
        var words = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is 1 or 2 && Words.Contains(NameText.Key(words[0]));     // the logo beside it may read as a word
    });
}
