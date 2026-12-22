using System.Net;
using Lantern.Core;
using SkiaSharp;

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
        var links = CalloutDownloader.Links(
            Img("coal-tower", "classic") + Img("coal-tower", "dark") + Img("coal-tower", "empty") + Img("rpd-east-wing", "dark") + Img("hens-full", "classic") +
            """<img src="https://evil.example/_astro/coal-tower-ii.a.webp" data-style="classic"><img src="/_astro/../coal-tower-ii.a.webp" data-style="classic">""");
        Assert.Equal(["coal-tower classic", "coal-tower dark", "raccoon-city-police-station-east-wing dark"], links.Select(l => $"{l.Map.Id} {l.Style}"));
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
        var result = await new CalloutDownloader(http, library).RunAsync(null, default);
        Assert.Equal(2, result.Saved);
        Assert.Equal(["Dead Sands (classic)", "The Game (classic)"], result.Failed.Order());
        Assert.Equal((1, 1), (library.Count("classic"), library.Count("dark")));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], File.ReadAllBytes(library.Find(MapCatalog.ById("coal-tower")!, "dark")!.Path)[..4]);
        Assert.Equal(3, Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Length + 1);
    }

    [Fact]
    public void Style_and_layout_fall_back()
    {
        var lib = Library;
        lib.Save("classic", MapCatalog.ById("coal-tower")!, Picture(SKEncodedImageFormat.Png));
        Assert.Equal(("classic", true), Get("coal-tower", "dark"));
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
        var result = await new CalloutDownloader(GuardedHandler.CreateClient(new NetLog()), library).RunAsync(null, default);
        Assert.Empty(result.Failed);
        var missing = MapCatalog.All.SelectMany(m => CalloutLibrary.Styles.Where(s => library.Find(m, s) is not { Exact: true } c || c.Style != s).Select(s => $"{m.Id} {s}"));
        Assert.Equal(["lampkin-lane classic", "lampkin-lane dark"], missing);       // not on the site (December 2026)
        Assert.Equal(116, result.Saved);
        if (Environment.GetEnvironmentVariable("LANTERN_LIVE_KEEP") is { } keep) Directory.Move(library.Folder, keep);
    }
}
