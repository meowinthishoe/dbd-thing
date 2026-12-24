using System.Text;
using System.Text.RegularExpressions;

namespace Lantern.Core;

/// <summary>
/// What helps to find out why something does not work, as text the user copies and passes on. It is never sent by
/// Lantern. Keys, invite codes and the name of the Windows user are left out.
/// </summary>
public static partial class Report
{
    private const int ErrorsShown = 3, LongestError = 1500;

    /// <param name="facts">Name and value, in this order.</param>
    /// <param name="lines">Read from the game last.</param>
    /// <param name="errors">All of errors.txt, or empty.</param>
    /// <param name="secrets">Not to appear anywhere: keys, the folder of the user.</param>
    public static string Make(IEnumerable<(string Name, string Value)> facts, IEnumerable<string> lines, IEnumerable<NetEntry> connections, string errors, IEnumerable<string> secrets)
    {
        var text = new StringBuilder("Lantern problem report\n");
        foreach (var (name, value) in facts) text.Append($"{name}: {value}\n");
        Part("Read from the game last (can hold names of players)", lines);
        Part("Last connections", connections.Select(c => $"{c.Time:HH:mm:ss} {c.Host}: {c.Result}"));
        // each one starts with a date and ends with an empty line
        var last = errors.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries).TakeLast(ErrorsShown).Select(e => e.Length > LongestError ? e[..LongestError] + "…" : e);
        Part("Last errors", last);
        var all = text.ToString().TrimEnd();
        foreach (var secret in secrets.Where(s => s.Length >= 3).OrderByDescending(s => s.Length)) all = all.Replace(secret, "…", StringComparison.OrdinalIgnoreCase);
        return KeyShape().Replace(all, "…");

        void Part(string title, IEnumerable<string> what)
        {
            var list = what.ToList();
            text.Append($"\n{title}:{(list.Count == 0 ? " none" : "")}\n");
            foreach (var l in list) text.Append($"  {l.Replace("\n", "\n  ")}\n");
        }
    }

    [GeneratedRegex(@"AIza[\w-]{10,}|sk-ant-[\w-]{6,}")]
    private static partial Regex KeyShape();
}
