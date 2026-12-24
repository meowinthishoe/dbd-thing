using System.Net;
using System.Text.RegularExpressions;

namespace Lantern.Core;

public sealed record DownloadResult(int Saved, IReadOnlyList<string> Failed, IReadOnlyList<MapInfo> NewMaps);

/// <summary>
/// Fetches the clock pictures (classic, dark, and dark without numbers) from https://hens333.com/callouts/, and later only what is new or was
/// redrawn. Maps this version of Lantern does not know yet are learned from the page. The pictures belong to their
/// makers (Lethia and diesermerlin). They go straight from that site to this PC and are not part of this program or
/// its repository.
/// </summary>
public sealed partial class CalloutDownloader(HttpClient http, CalloutLibrary library)
{
    private const string Site = "https://" + GuardedHandler.Callouts;
    private const int AtOnce = 3;

    public sealed record Link(MapInfo Map, string Style, string Path) { internal string Key => Style + "/" + Map.Id; }

    /// <summary>The pictures on the page, and the maps among them that are unknown. Only addresses of the expected form are accepted.</summary>
    public static (IReadOnlyList<(string Slug, string Style, string Path, string Name)> Pictures, IReadOnlyList<LearnedMap> Unknown) Read(string html)
    {
        var pictures = new List<(string Slug, string Style, string Path, string Name)>();
        var unknown = new List<LearnedMap>();
        var card = 0;                                        // where the pictures of this card begin: they come before their name
        var realm = "";
        foreach (Match part in Parts().Matches(html))
        {
            if (part.Groups["realm"].Success) { realm = MapCatalog.CleanName(WebUtility.HtmlDecode(part.Groups["realm"].Value)); card = pictures.Count; }
            else if (part.Groups["name"].Success)
            {
                var name = MapCatalog.CleanName(WebUtility.HtmlDecode(part.Groups["name"].Value));
                for (var i = card; i < pictures.Count; i++) pictures[i] = pictures[i] with { Name = name };
                if (realm.Length > 0 && card < pictures.Count && Known(pictures[card].Slug) is null && MapMatcher.FromLabel(name) is null) unknown.Add(new LearnedMap(name, realm));
                card = pictures.Count;
            }
            else
            {
                var src = Source().Match(part.Value);
                var style = Style().Match(part.Value);
                if (!src.Success || !style.Success) continue;
                pictures.Add((src.Groups["name"].Value, style.Groups[1].Value, src.Groups["path"].Value, ""));
            }
        }
        return (pictures, unknown);
    }

    private static MapInfo? Known(string slug) => MapMatcher.FromLabel(slug.Replace('-', ' '));

    /// <param name="everything">Also pictures that are here and unchanged.</param>
    public async Task<DownloadResult> RunAsync(bool everything, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        string page;
        try { page = await http.GetStringAsync(Site + "/callouts/", ct).ConfigureAwait(false); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new HttpRequestException("the site took too long to answer."); }
        var (pictures, unknown) = Read(page);
        var index = library.Index;
        var newMaps = MapCatalog.Learn([.. index.Maps, .. unknown]);
        var links = pictures
            .Select(p => (p, Map: Known(p.Slug) ?? MapMatcher.FromLabel(p.Name)))
            .Where(x => x.Map is not null).Select(x => new Link(x.Map!, x.p.Style, x.p.Path)).DistinctBy(l => l.Key).ToList();
        if (links.Count == 0) throw new HttpRequestException("the page has changed, no maps were found on it.");

        // a picture from before the index existed, or put there by the user, is taken as it is
        foreach (var l in links.Where(l => library.Has(l.Style, l.Map))) index.Files.TryAdd(l.Key, l.Path);
        var wanted = everything ? links : [.. links.Where(l => !library.Has(l.Style, l.Map) || index.Files.GetValueOrDefault(l.Key) != l.Path)];

        int done = 0, saved = 0;
        var failed = new List<string>();
        try
        {
            await Parallel.ForEachAsync(wanted, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (link, token) =>
            {
                try
                {
                    library.Save(link.Style, link.Map, await http.GetByteArrayAsync(Site + link.Path, token).ConfigureAwait(false));
                    lock (index) index.Files[link.Key] = link.Path;
                    Interlocked.Increment(ref saved);
                }
                catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException || (e is TaskCanceledException && !token.IsCancellationRequested))
                {
                    lock (failed) failed.Add($"{link.Map.Name} ({link.Style})");
                }
                progress?.Report((Interlocked.Increment(ref done), wanted.Count));
            }).ConfigureAwait(false);
            if (failed.Count == 0) index.Checked = DateTime.UtcNow;
        }
        finally
        {
            index.Maps = [.. MapCatalog.Learned];
            index.Save(library.Folder);
        }
        return new DownloadResult(saved, failed, newMaps);
    }

    [GeneratedRegex("<img\\b[^>]{0,4000}>|<h2\\b[^>]{0,300}\\brealm-name\\b[^>]{0,300}>\\s*(?:<span[^>]{0,200}></span>)?(?<realm>[^<]{1,80})|<span class=\"map-name\"[^>]{0,200}>(?<name>[^<]{1,80})")]
    private static partial Regex Parts();

    [GeneratedRegex("\\ssrc=\"(?<path>/_astro/(?<name>[a-z0-9-]{3,60})\\.[A-Za-z0-9_-]{1,60}\\.webp)\"")]
    private static partial Regex Source();

    [GeneratedRegex("\\sdata-style=\"(classic|dark|empty)\"")]
    private static partial Regex Style();
}
