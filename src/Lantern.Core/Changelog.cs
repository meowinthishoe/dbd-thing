using System.Text.RegularExpressions;

namespace Lantern.Core;

public sealed record ChangelogEntry(Version Version, string Date, IReadOnlyList<string> Changes);

/// <summary>CHANGELOG.md: "## 1.2.3 - date", then one line per change starting with "- ". The same text is the release's description.</summary>
public static partial class Changelog
{
    public static IReadOnlyList<ChangelogEntry> Read(string text)
    {
        var entries = new List<ChangelogEntry>();
        List<string>? changes = null;
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (Heading().Match(line) is { Success: true } h) entries.Add(new ChangelogEntry(Version.Parse(h.Groups[1].Value), h.Groups[2].Value, changes = []));
            else if (changes is not null && line.StartsWith("- ", StringComparison.Ordinal)) changes.Add(line[2..]);
        }
        return entries;
    }

    /// <summary>The changes named in a release's description: only its first list, as plain text of limited length.</summary>
    public static IReadOnlyList<string> FromRelease(string? body) =>
        [.. (body ?? "").Split('\n').Select(l => l.Trim()).SkipWhile(l => !l.StartsWith("- ", StringComparison.Ordinal)).TakeWhile(l => l.StartsWith("- ", StringComparison.Ordinal))
            .Take(30).Select(l => new string([.. l[2..].Where(c => !char.IsControl(c)).Take(300)]))];

    [GeneratedRegex(@"^## (\d{1,5}\.\d{1,5}\.\d{1,5}) - (\d{4}-\d{2}-\d{2})$")]
    private static partial Regex Heading();
}
