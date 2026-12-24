namespace Lantern.Core;

/// <summary>Words of a game that is not in English, and what the player said they mean.</summary>
/// <param name="Means">The id of a map, or one of the two below.</param>
public sealed record TaughtWord(string Text, string Means)
{
    public const string Button = "button", Menu = "menu";

    /// <summary>What it means as a person would say it; null when Lantern does not know a map of that id.</summary>
    public string? Meaning => Means switch
    {
        Button => "the big button in the lobby or after a match",
        Menu => "an entry of the main menu",
        _ => MapCatalog.ById(Means)?.Name,
    };
}

/// <summary>
/// Reads what is on the screen with the English words Lantern knows and the ones it was taught. A map taught once
/// stands for its other layouts as well: only the number behind the name is different.
/// </summary>
public sealed class GameWords
{
    public const int Most = 200;
    private const double Alike = 0.82;                     // as for the English names
    private const int Short = 7;                           // shorter ones have to be read exactly

    private readonly List<(string Key, string Map)> _maps = [];
    private readonly HashSet<string> _buttons = [], _menu = [];

    public GameWords(IEnumerable<TaughtWord> words)
    {
        foreach (var w in words)
        {
            var key = NameText.Key(w.Text);
            if (key.Length < 2) continue;
            if (w.Means == TaughtWord.Button) _buttons.Add(key);
            else if (w.Means == TaughtWord.Menu) _menu.Add(key);
            else _maps.Add((NameText.Split(w.Text).Key, w.Means));
        }
    }

    public MapMatch? Map(IReadOnlyList<string> lines) => MapMatcher.Find(lines) ?? Taught(lines);

    private MapMatch? Taught(IReadOnlyList<string> lines)
    {
        MapMatch? best = null;
        if (_maps.Count == 0) return null;
        for (var i = 0; i < lines.Count; i++)
        {
            Try(lines[i]);
            if (i + 1 < lines.Count) Try(lines[i] + " " + lines[i + 1]);        // long names can wrap
        }
        return best;

        void Try(string text)
        {
            var (key, variant) = NameText.Split(text);
            foreach (var (taught, id) in _maps)
            {
                var score = NameText.Similarity(key, taught);
                if (score < (taught.Length <= Short ? 1 : Alike) || score <= (best?.Score ?? 0)) continue;
                if (MapCatalog.ById(id) is not { } known) continue;             // Lantern may learn of it later
                var name = NameText.Split(known.Name).Key;
                var layouts = MapCatalog.All.Where(m => NameText.Split(m.Name).Key == name).ToList();
                if ((layouts.Find(m => m.Variant == variant) ?? layouts.Find(m => m.Variant == 1)) is { } map) best = new MapMatch(map, score, false);
            }
        }
    }

    public bool Button(IReadOnlyList<string> lines) => MenuWords.Any(lines) || _buttons.Count > 0 && lines.Any(Shown);

    /// <summary>The logo beside the button may read as a word before or behind it.</summary>
    private bool Shown(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _buttons.Contains(NameText.Key(line)) || words.Length > 1 && (_buttons.Contains(NameText.Key(string.Concat(words[1..]))) || _buttons.Contains(NameText.Key(string.Concat(words[..^1]))));
    }

    /// <summary>One entry alone could be the title of another screen, so it takes two.</summary>
    public bool Main(IReadOnlyList<string> lines) => MenuWords.Main(lines) || _menu.Count > 1 && lines.Select(NameText.Key).Distinct().Count(_menu.Contains) >= 2;

    /// <summary>Adds a word, or changes what it means.</summary>
    /// <returns>false when it cannot be used.</returns>
    public static bool Teach(List<TaughtWord> all, string? text, string? means)
    {
        text = Clean(text);
        var word = new TaughtWord(text, means ?? "");
        if (NameText.Key(text).Length < 2 || word.Meaning is null) return false;
        all.RemoveAll(w => NameText.Key(w.Text) == NameText.Key(text));
        if (all.Count >= Most) return false;
        all.Add(word);
        return true;
    }

    /// <summary>From a settings file. A word for a map that is not known yet is kept: it may be learned a moment later.</summary>
    public static List<TaughtWord> Checked(List<TaughtWord>? all) =>
        [.. (all ?? []).Where(w => w is { Text: not null, Means.Length: > 0 and <= 60 }).Select(w => w with { Text = Clean(w.Text) }).Where(w => NameText.Key(w.Text).Length >= 2).DistinctBy(w => NameText.Key(w.Text)).Take(Most)];

    // ---- to give them to a friend who plays in the same language

    private const string Title = "Lantern words", Is = " = ";

    /// <param name="language">Of the text recognition, may be empty.</param>
    public static string Share(IEnumerable<TaughtWord> words, string language) =>
        string.Join("\r\n", words.Select(w => w.Text + Is + w.Means).Prepend($"{Title} {language}".Trim()));

    /// <summary>Adds what a friend shared. Words that are known already keep the meaning this player gave them.</summary>
    /// <returns>How many are new and how many were known; null when the text is something else.</returns>
    public static (int New, int Known, string Language)? Take(List<TaughtWord> all, string? text)
    {
        if (text is null || text.Length > 100_000) return null;
        var lines = text.Split('\n').Select(l => l.Trim()).SkipWhile(l => !l.StartsWith(Title, StringComparison.OrdinalIgnoreCase)).ToList();
        if (lines.Count == 0) return null;
        var language = lines[0][Title.Length..].Trim();
        if (language.Length > 20 || !language.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) language = "";
        var (added, known) = (0, 0);
        foreach (var line in lines.Skip(1))
        {
            var at = line.LastIndexOf(Is, StringComparison.Ordinal);
            if (at <= 0) continue;
            var key = NameText.Key(line[..at]);
            if (all.Any(w => NameText.Key(w.Text) == key)) known++;
            else if (Teach(all, line[..at], line[(at + Is.Length)..].Trim())) added++;
        }
        return (added, known, language);
    }

    private static string Clean(string? text)
    {
        var line = new string([.. (text ?? "").Where(c => !char.IsControl(c))]).Trim();
        return line.Length > 60 ? line[..60].Trim() : line;
    }
}

/// <summary>
/// The last lines that were read from the game, newest first: to pick from when teaching a word. In memory only. What is
/// written there stays for a few looks; what the scenery is taken for does not, and is left out.
/// </summary>
public sealed class RecentText
{
    private const int Most = 40, Kept = 200;
    private readonly LinkedList<(string Text, string Key, int Seen)> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines.Where(l => l.Seen > 1).Take(Most).Select(l => l.Text)];

    public void Add(IEnumerable<string> lines)
    {
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length <= 60).Reverse())
        {
            var key = NameText.Key(line);
            if (key.Length < 2 || key.All(char.IsAsciiDigit)) continue;
            var seen = 1;
            for (var n = _lines.First; n is not null; n = n.Next)
                if (n.Value.Key == key) { seen += n.Value.Seen; _lines.Remove(n); break; }
            _lines.AddFirst((line, key, seen));
            if (_lines.Count > Kept) _lines.RemoveLast();
        }
    }
}
