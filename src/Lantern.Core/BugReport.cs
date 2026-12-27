using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern.Core;

/// <summary>
/// What somebody writes about a problem, with a few lines about what Lantern did last. It is sent only when the user
/// switched that on and presses the button. The site it goes to passes it on; Lantern does not know where to.
/// </summary>
public sealed partial class BugReport
{
    public const string App = "Lantern app";
    public const int LongestText = 300, MostLines = 12, LongestLine = 160, MostLog = 900;
    private const string Address = "https://" + GuardedHandler.Reports + "/api/surf?report=app";
    private const int LongestAnswer = 200;
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>So many minutes of the log go along: the most that fit.</summary>
    private static readonly int[] Minutes = [20, 10, 5];

    public string What { get; }
    public string Version { get; }
    public string Os { get; }
    public IReadOnlyList<string> Log { get; }

    /// <param name="log">Newest last. What is older than 20 minutes is left out.</param>
    /// <param name="secrets">Not to appear anywhere, not even inside a word: keys, codes, the folder of the user.</param>
    /// <param name="names">Of accounts and players: taken out where they stand as a word.</param>
    public BugReport(string what, string version, string os, IEnumerable<LogLine> log, DateTime now, IEnumerable<string> secrets, IEnumerable<string> names)
    {
        var hide = secrets.Where(s => s.Length >= 3).Distinct().OrderByDescending(s => s.Length).ToList();
        var people = names.Select(n => n.Trim()).Where(n => n.Length >= 2).Distinct().OrderByDescending(n => n.Length).ToList();
        // first cleaned, then cut: half a key would not be recognised any more
        What = Cut(Clean(what.Replace("\r\n", "\n", StringComparison.Ordinal), keepLines: true), LongestText);
        (Version, Os) = (version, os);
        var all = log.Where(l => l.Time >= now.AddMinutes(-Minutes[0])).Select(l => (l.Time, Text: Cut($"{l.Time:HH:mm:ss} {Clean(l.Text, keepLines: false)}", LongestLine))).ToList();
        List<string> lines = [];
        foreach (var minutes in Minutes)
        {
            lines = [.. all.Where(l => l.Time >= now.AddMinutes(-minutes)).Select(l => l.Text)];
            if (Fits()) break;
        }
        while (!Fits()) lines.RemoveAt(0);                      // too much even for the shortest time: the newest ones
        Log = lines;

        bool Fits() => lines.Count <= MostLines && lines.Sum(l => l.Length) <= MostLog;

        string Clean(string text, bool keepLines)
        {
            text = new string([.. text.Select(c => char.IsControl(c) && !(keepLines && c == '\n') ? ' ' : c)]).Trim();
            foreach (var s in hide) text = text.Replace(s, "…", StringComparison.OrdinalIgnoreCase);
            text = Hook().Replace(text, "…");
            text = Query().Replace(text, "…");
            text = Password().Replace(text, "${start}…");
            text = Key().Replace(text, "…");
            foreach (var n in people) text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(n)}(?![\p{{L}}\p{{N}}])", "…", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return FilePath().Replace(text, "…");
        }
    }

    /// <summary>What was done, the connections that failed and the errors, newest last.</summary>
    /// <param name="errors">All of errors.txt, or empty.</param>
    public static IReadOnlyList<LogLine> LogLines(IEnumerable<LogLine> actions, IEnumerable<NetEntry> connections, string errors)
    {
        var all = actions.ToList();
        all.AddRange(connections.Reverse().Where(c => c.Result is not (['2', _, _] or "304")).Select(c => new LogLine(c.Time, $"{c.Host}: {c.Result}")));
        foreach (var error in errors.Replace("\r", "", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries).TakeLast(50))
        {
            var lines = error.Trim('\n').Split('\n');
            var parts = lines[0].Split(' ', 2);
            if (parts.Length < 2 || !DateTime.TryParseExact(parts[0], "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
            // and where in Lantern it was, without the parameters
            var at = lines.Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("at Lantern.", StringComparison.Ordinal))?.Split('(')[0];
            all.Add(new(time, "error: " + parts[1]));
            if (at is not null) all.Add(new(time, at));
        }
        return [.. all.OrderBy(l => l.Time)];
    }

    /// <summary>"Windows 11": it still calls itself version 10, only the build tells.</summary>
    public static string Windows(Version version) => version.Major == 10 ? version.Build >= 22000 ? "Windows 11" : "Windows 10" : $"Windows {version.Major}.{version.Minor}";

    public string Json() => JsonSerializer.Serialize(new { app = App, what = What, version = Version, os = Os, log = Log });

    /// <summary>The same for the clipboard.</summary>
    public string Text() => $"{App} bug report: {What}\nVersion: {Version}\nSystem: {Os}\nLog:{(Log.Count == 0 ? " empty" : "")}{string.Concat(Log.Select(l => "\n  " + l))}";

    /// <summary>Sends it once. While the switch is off nothing leaves this PC.</summary>
    /// <returns>null when it arrived, otherwise what to tell the user.</returns>
    public async Task<string?> SendAsync(HttpClient http, Settings settings, CancellationToken ct, TimeSpan? patience = null)
    {
        if (!settings.SendReports) return "Sending is off.";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience ?? Patience);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = new StringContent(Json(), new MediaTypeHeaderValue("application/json")) };
            request.Headers.Add("User-Agent", "Lantern");
            using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var (sent, error) = Read(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
            if (response.StatusCode == HttpStatusCode.OK && sent) return null;
            if (error.Length > 0) return error;
            return response.StatusCode == HttpStatusCode.TooManyRequests ? "Too many reports. Try again later." : $"The site did not take it ({(int)response.StatusCode}).";
        }
        catch (OperationCanceledException) { return ct.IsCancellationRequested ? "Sending was stopped." : "The site took too long to answer, so it may or may not have arrived."; }
        catch (Exception e) when (e is HttpRequestException or IOException) { return "The site cannot be reached."; }
    }

    private static (bool Sent, string Error) Read(string answer)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return (false, "");
            var error = json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
            return (json.RootElement.TryGetProperty("sent", out var s) && s.ValueKind == JsonValueKind.True,
                Cut(new string([.. error.Select(c => char.IsControl(c) ? ' ' : c)]).Trim(), LongestAnswer));
        }
        catch (JsonException) { return (false, ""); }
    }

    private static string Cut(string text, int most)
    {
        if (text.Length <= most) return text;
        var end = most - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;         // not through the middle of an emoji
        return text[..end] + "…";
    }

    [GeneratedRegex(@"\S*/webhooks?/\S*|https?://hooks\.\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hook();

    /// <summary>What follows ? or # in a link, and a name and password in front of its host.</summary>
    [GeneratedRegex(@"(?<=https?://[^\s?#]*)[?#]\S+|(?<=https?://)[^\s/@]+(?=@)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Query();

    [GeneratedRegex("""(?<start>\bauthorization["']?\s*[:=]\s*)[^\r\n]+|(?<start>\bbearer\s+)\S+|(?<start>(?:password|passwort|passwd|pwd|token|secret|api[ _-]?key)["']?\s*[:=]\s*["']?|\bpass(?:word|wort)\s+(?:is|ist)\s+)[^\s"',;]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Password();

    /// <summary>Keys by their beginning, anything long with a digit in it, invite codes, e-mail addresses and Steam ids.</summary>
    [GeneratedRegex(@"AIza[\w-]{10,}|sk-[\w-]{6,}|gh[a-z]_\w{10,}|(?<![\w-])(?=[\w-]*\d)[\w-]{20,}(?:\.[\w-]+)*|(?<!\w)\w{4}(?:-\w{4}){3}(?!\w)|[\w.+-]+@[\w-]+(?:\.[\w-]+)+|(?<!\d)7656119\d{10}(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Key();

    /// <summary>A folder may have spaces in its name; what follows the last one ends at a space.</summary>
    [GeneratedRegex("""(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\|(?<![\w/.:])/(?:home|Users)/)(?:[^\\/:*?"<>|\r\n]+[\\/])*[^\\/:*?"'<>|\s]*""", RegexOptions.CultureInvariant)]
    private static partial Regex FilePath();
}
