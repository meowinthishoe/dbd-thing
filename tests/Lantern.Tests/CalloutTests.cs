using System.Net;
using Lantern.Core;
using SkiaSharp;

// the list of maps is shared by the whole program, and one test adds to it
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Lantern.Tests;

public sealed class CalloutTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid());
    private CalloutLibrary Library => new(Path.Combine(_dir, "callouts"), PictureConverter.ToPng);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static byte[] Picture(SKEncodedImageFormat format, int w = 60, int h = 80)
    {
        using var b = new SKBitmap(w, h);
        b.Erase(SKColors.SteelBlue);
        using var i = SKImage.FromBitmap(b);
        using var d = i.Encode(format, 90);
        return d.ToArray();
    }

    private static string Img(string name, string style) =>
        $"""<img src="/_astro/{name}.B6Izm6ck_ZsA0VD.webp" srcset="/_astro/{name}.x_1.webp 240w" alt sizes="1px" loading="lazy" data-style="{style}" width="2000" height="2200">""";

    [Fact]
    public void Page_is_read_strictly()
    {
        var links = CalloutDownloader.Read(
            Img("coal-tower", "classic") + Img("coal-tower", "dark") + Img("coal-tower", "empty") + Img("coal-tower", "other") + Img("rpd-east-wing", "dark") + Img("hens-full", "classic") +
            """<img src="https://evil.example/_astro/coal-tower-ii.a.webp" data-style="classic"><img src="/_astro/../coal-tower-ii.a.webp" data-style="classic">""");
        Assert.Equal(["coal-tower classic", "coal-tower dark", "coal-tower empty", "rpd-east-wing dark", "hens-full classic"], links.Pictures.Select(l => $"{l.Slug} {l.Style}"));
        Assert.Empty(links.Unknown);
    }

    private sealed class Site(Func<string, byte[]?> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(files(r.RequestUri!.AbsolutePath) is { } b
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) } : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Download_saves_pictures_and_names_the_rest()
    {
        var page = System.Text.Encoding.UTF8.GetBytes(Img("coal-tower", "classic") + Img("coal-tower", "dark") + Img("the-game", "classic") + Img("dead-sands", "classic"));
        var http = new HttpClient(new GuardedHandler(new NetLog(), new Site(p =>
            p == "/callouts/" ? page : p.Contains("coal-tower") ? Picture(SKEncodedImageFormat.Webp) : p.Contains("the-game") ? "MZ not a picture at all"u8.ToArray() : null)));
        var library = Library;
        var result = await new CalloutDownloader(http, library).RunAsync(false, null, default);
        Assert.Equal(2, result.Saved);
        Assert.Equal(["Dead Sands (classic)", "The Game (classic)"], result.Failed.Order());
        Assert.Equal((1, 1), (library.Count("classic"), library.Count("dark")));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], File.ReadAllBytes(library.Find(MapCatalog.ById("coal-tower")!, "dark")!.Path)[..4]);
        Assert.Equal(["classic", "clocks.json", "dark"], Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Select(f => f.EndsWith(".json") ? "clocks.json" : Path.GetFileName(Path.GetDirectoryName(f))).Order());
    }

    private static string Card(string slug, string name, string hash = "B6Izm6ck_ZsA0VD") =>
        $"""<li><a href="/x" class="map-card"><span class="map-thumb">{Img(slug, "classic")}{Img(slug, "dark")}{Img(slug, "empty")}</span><span class="map-name" data-astro>{name}</span></a></li>""".Replace("B6Izm6ck_ZsA0VD", hash);

    private const string Realm = """<h2 id="a-h" class="realm-name label" data-x><span class="tick" data-x></span>Foggy Harbour&#39;s End<span class="realm-count mono">1</span></h2>""";

    [Fact]
    public async Task A_new_map_is_learned_and_only_what_changed_is_loaded_again()
    {
        var asked = new List<string>();
        var page = Realm + Card("coal-tower", "Coal Tower");
        var http = new HttpClient(new GuardedHandler(new NetLog(), new Site(p =>
        {
            if (p == "/callouts/") return System.Text.Encoding.UTF8.GetBytes(page);
            lock (asked) asked.Add(p);
            return Picture(SKEncodedImageFormat.Webp);
        })));
        var library = Library;
        Task<DownloadResult> Look(bool all = false) => new CalloutDownloader(http, library).RunAsync(all, null, default);
        try
        {
            Assert.Equal(3, (await Look()).Saved);
            Assert.Equal(0, (await Look()).Saved);

            page += Card("the-lighthouse", "The Lighthouse &amp; Pier") + Card("coal-tower-iii", "Coal Tower III");
            var result = await Look();
            Assert.Equal((6, 0), (result.Saved, result.Failed.Count));
            Assert.Equal(["The Lighthouse & Pier", "Coal Tower III"], result.NewMaps.Select(m => m.Name));
            var map = MapSearch.Find("lighth")[0];
            Assert.Equal(("the-lighthouse-pier", "Foggy Harbour's End"), (map.Id, map.Realm));
            Assert.NotNull(library.Find(map, "dark"));
            Assert.Equal(map, MapMatcher.Find(["THE LIGHTHOUSE & PIER", "FOGGY HARBOUR'S END"])!.Map);          // read from the screen, too
            Assert.Equal("coal-tower-iii", MapMatcher.Find(["COAL TOWER III", "FOGGY HARBOUR'S END"])!.Map.Id);

            asked.Clear();
            page = page.Replace("/_astro/coal-tower.B6", "/_astro/coal-tower.C7");                             // redrawn
            Assert.Equal(3, (await Look()).Saved);
            Assert.All(asked, a => Assert.Contains("coal-tower.C7", a));
            Assert.Equal(9, (await Look(all: true)).Saved);

            MapCatalog.Learn([]);                                                                              // next start of the program
            Assert.Null(MapCatalog.ById(map.Id));
            MapCatalog.Learn(new CalloutLibrary(library.Folder, PictureConverter.ToPng).Index.Maps);
            Assert.Equal(map.Name, MapCatalog.ById(map.Id)!.Name);
            Assert.Empty((await Look()).NewMaps);
        }
        finally { MapCatalog.Learn([]); }
    }

    [Fact]
    public async Task Pictures_that_are_here_already_are_kept()
    {
        var library = Library;
        library.Save("dark", MapCatalog.ById("coal-tower")!, Picture(SKEncodedImageFormat.Png, 61, 80));       // from version 0.10, or imported
        var http = new HttpClient(new GuardedHandler(new NetLog(), new Site(p => p == "/callouts/" ? System.Text.Encoding.UTF8.GetBytes(Realm + Card("coal-tower", "Coal Tower")) : Picture(SKEncodedImageFormat.Webp))));
        Assert.Equal(2, (await new CalloutDownloader(http, library).RunAsync(false, null, default)).Saved);
    }

    [Fact]
    public void Odd_names_are_not_learned()
    {
        var before = MapCatalog.All.Count;
        try
        {
            Assert.Empty(MapCatalog.Learn([null!, new(null!, null!), new("..", "Realm"), new("con", "Realm"), new("<>", "Realm"), new("Coal Tower", "Realm"), new("Gideon", "Realm"), new("Real Name", "")]));
            Assert.Equal(before, MapCatalog.All.Count);
            var learned = Assert.Single(MapCatalog.Learn([new("../../Evil\\Name<b>" + new string('x', 200), "Some Realm"), new("..EvilNameb", "x")]));
            Assert.Matches("^[a-z0-9-]{4,50}$", learned.Id);
            Assert.InRange(MapCatalog.Learn(Enumerable.Range(0, 500).Select(i => new LearnedMap($"Place number {i * 7919}", "Some Realm"))).Count, 1, 60);
        }
        finally { MapCatalog.Learn([]); }
    }

    [Fact]
    public void Style_and_layout_fall_back()
    {
        var lib = Library;
        lib.Save("classic", MapCatalog.ById("coal-tower")!, Picture(SKEncodedImageFormat.Png));
        Assert.Equal(("classic", true), Get("coal-tower", "dark"));
        Assert.Equal(("classic", true), Get("coal-tower", "empty"));
        Assert.Equal(("classic", false), Get("coal-tower-ii", "classic"));
        Assert.Null(lib.Find(MapCatalog.ById("the-game")!, "classic"));

        (string, bool) Get(string id, string style) => lib.Find(MapCatalog.ById(id)!, style) is { } c ? (c.Style, c.Exact) : default;
    }

    [Fact]
    public void Import_goes_by_file_name()
    {
        var from = Directory.CreateDirectory(Path.Combine(_dir, "mine", "sub")).FullName;
        File.WriteAllBytes(Path.Combine(from, "Rpd East Wing.webp"), Picture(SKEncodedImageFormat.Webp));
        File.WriteAllBytes(Path.Combine(from, "Preschool 4.jpg"), Picture(SKEncodedImageFormat.Jpeg));
        File.WriteAllText(Path.Combine(from, "The Game.png"), "no picture");
        File.WriteAllBytes(Path.Combine(from, "holiday.png"), Picture(SKEncodedImageFormat.Png));
        Assert.Equal(2, Library.Import(Path.Combine(_dir, "mine"), "dark"));
        Assert.NotNull(Library.Find(MapCatalog.ById("badham-preschool-iv")!, "dark"));
    }

    [Fact]
    public void Huge_pictures_are_made_smaller_and_broken_ones_refused()
    {
        using var small = SKBitmap.Decode(PictureConverter.ToPng(Picture(SKEncodedImageFormat.Png, 1000, 2400)));
        Assert.Equal((500, 1200), (small.Width, small.Height));
        Assert.Null(PictureConverter.ToPng(Picture(SKEncodedImageFormat.Png)[..60]));
        Assert.Null(PictureConverter.ToPng(new byte[500]));
    }

    /// <summary>Against the real site; only when asked for: LANTERN_LIVE=1.</summary>
    [Fact]
    public async Task Live_site_has_every_map_in_both_styles()
    {
        if (Environment.GetEnvironmentVariable("LANTERN_LIVE") != "1") return;
        var library = Library;
        var result = await new CalloutDownloader(GuardedHandler.CreateClient(new NetLog()), library).RunAsync(false, null, default);
        Assert.Empty(result.Failed);
        var missing = MapCatalog.All.SelectMany(m => CalloutLibrary.Styles.Where(s => library.Find(m, s) is not { Exact: true } c || c.Style != s).Select(s => $"{m.Id} {s}"));
        Assert.Equal(["lampkin-lane classic", "lampkin-lane dark"], missing);       // not on the site (December 2026)
        Assert.Equal(116, result.Saved);
        if (Environment.GetEnvironmentVariable("LANTERN_LIVE_KEEP") is { } keep) Directory.Move(library.Folder, keep);
    }
}
