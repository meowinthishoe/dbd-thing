using System.Text.RegularExpressions;

namespace Lantern.Core;

public sealed record DownloadResult(int Saved, IReadOnlyList<string> Failed);

/// <summary>
/// Fetches the clock pictures (classic and dark) from https://hens333.com/callouts/ when Lantern opens without them, or with the button.
/// The pictures belong to their makers (Lethia and diesermerlin). They go straight from that site to this PC and are
/// not part of this program or its repository.
/// </summary>
public sealed partial class CalloutDownloader(HttpClient http, CalloutLibrary library)
{
    private const string Site = "https://" + GuardedHandler.Callouts;
    private const int AtOnce = 3;

    public sealed record Link(MapInfo Map, string Style, string Path);

    /// <summary>The pictures on the page that belong to a known map. Only paths of the expected form are accepted.</summary>
    public static IReadOnlyList<Link> Links(string html)
    {
        var found = new Dictionary<(string, string), Link>();
        foreach (Match tag in ImageTag().Matches(html))
        {
            var src = Source().Match(tag.Value);
            var style = Style().Match(tag.Value);
            if (!src.Success || !style.Success) continue;
            if (MapMatcher.FromLabel(src.Groups["name"].Value.Replace('-', ' ')) is not { } map) continue;
            found.TryAdd((map.Id, style.Groups[1].Value), new Link(map, style.Groups[1].Value, src.Groups["path"].Value));
        }
        return [.. found.Values];
    }

    public async Task<DownloadResult> RunAsync(IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var links = Links(await http.GetStringAsync(Site + "/callouts/", ct).ConfigureAwait(false));
        if (links.Count == 0) throw new HttpRequestException("the page has changed, no maps were found on it.");
        int done = 0, saved = 0;
        var failed = new List<string>();
        await Parallel.ForEachAsync(links, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (link, token) =>
        {
            try
            {
                library.Save(link.Style, link.Map, await http.GetByteArrayAsync(Site + link.Path, token).ConfigureAwait(false));
                Interlocked.Increment(ref saved);
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException || (e is TaskCanceledException && !token.IsCancellationRequested))
            {
                lock (failed) failed.Add($"{link.Map.Name} ({link.Style})");
            }
            progress?.Report((Interlocked.Increment(ref done), links.Count));
        }).ConfigureAwait(false);
        return new DownloadResult(saved, failed);
    }

    [GeneratedRegex("<img\\b[^>]{0,4000}>")]
    private static partial Regex ImageTag();

    [GeneratedRegex("\\ssrc=\"(?<path>/_astro/(?<name>[a-z0-9-]{3,60})\\.[A-Za-z0-9_-]{1,60}\\.webp)\"")]
    private static partial Regex Source();

    [GeneratedRegex("\\sdata-style=\"(classic|dark)\"")]
    private static partial Regex Style();
}
