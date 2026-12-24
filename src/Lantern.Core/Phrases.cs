namespace Lantern.Core;

/// <summary>Something the player often writes, with its translations. Each language is asked for only once.</summary>
public sealed class Phrase
{
    public string Text { get; set; } = "";
    /// <summary>Copies it from inside the game; empty until the user picks some.</summary>
    public string Keys { get; set; } = "";
    public string KeysBehind => Keys.Length > 0 ? "   " + Keys : "";
    /// <summary>By the language the player understands and the one it was translated into.</summary>
    public Dictionary<string, Reply> Said { get; set; } = [];

    private static string Key(string own, string to) => own + " > " + to;

    /// <returns>null when it has to be translated first.</returns>
    public Reply? In(string to, string own) => to == own ? new Reply(Text, "") : Said.GetValueOrDefault(Key(own, to));

    public void Keep(string to, string own, Reply reply) { if (to != own) Said[Key(own, to)] = reply; }
}

public static class Phrases
{
    public const int Most = 12;

    public static List<Phrase> Usual() => [new() { Text = "good game, well played" }, new() { Text = "one more?" }, new() { Text = "that was fun, thanks" }];

    /// <summary>Not when it is there already, empty, or there are enough.</summary>
    public static bool CanAdd(List<Phrase> all, string text) =>
        Line(text) is { Length: > 0 } line && all.Count < Most && !all.Any(p => string.Equals(p.Text, line, StringComparison.OrdinalIgnoreCase));

    /// <returns>false when it cannot be added.</returns>
    public static bool Add(List<Phrase> all, string text, string? to = null, string own = "", Reply? reply = null)
    {
        if (!CanAdd(all, text)) return false;
        var phrase = new Phrase { Text = Line(text) };
        if (to is not null && reply is not null) phrase.Keep(to, own, reply);
        all.Add(phrase);
        return true;
    }

    /// <summary>From a settings file that somebody may have changed by hand.</summary>
    public static List<Phrase> Checked(List<Phrase>? all)
    {
        var good = new List<Phrase>();
        foreach (var p in all ?? [])
            if (p is not null && Add(good, p.Text ?? ""))
            {
                good[^1].Keys = p.Keys ?? "";
                foreach (var (key, reply) in p.Said ?? [])
                    if (reply is { Text.Length: > 0 and <= 1000 }) good[^1].Said[key] = reply with { Back = reply.Back ?? "" };
            }
        return good;
    }

    private static string Line(string text)
    {
        var line = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return line.Length > ReplyPrompt.Longest ? line[..ReplyPrompt.Longest].Trim() : line;
    }
}
