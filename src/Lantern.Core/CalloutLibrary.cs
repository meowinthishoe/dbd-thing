namespace Lantern.Core;

/// <param name="Exact">False when this layout has no picture of its own and another one is shown instead.</param>
public sealed record Callout(MapInfo Map, string Path, string Style, bool Exact);

/// <summary>The callout pictures on this PC: folder/style/map-id.png</summary>
/// <param name="toPng">Decodes a PNG, JPEG, GIF or WebP and writes it anew as PNG; null when it is not a sound picture.</param>
public sealed class CalloutLibrary(string folder, Func<byte[], byte[]?> toPng)
{
    public static readonly string[] Styles = ["classic", "dark", "empty"];        // empty: the dark ones without the numbers of the clock
    private static readonly string[] ImportTypes = [".png", ".webp", ".jpg", ".jpeg", ".gif"];
    private const int MaxBytes = 20 * 1024 * 1024;

    public string Folder { get; } = folder;
    public ClockIndex Index { get; } = ClockIndex.Load(folder);

    private string? PathOf(string style, string id) =>
        Path.Combine(Folder, style, id + ".png") is var path && File.Exists(path) ? path : null;

    public bool Has(string style, MapInfo map) => PathOf(style, map.Id) is not null;

    public int Count(string style) => MapCatalog.All.Count(m => PathOf(style, m.Id) is not null);

    /// <summary>The picture in the wanted style; then the one most like it; then the first layout of the same map.</summary>
    public Callout? Find(MapInfo map, string style)
    {
        string[] styles = style switch { "dark" => ["dark", "classic", "empty"], "empty" => ["empty", "dark", "classic"], _ => ["classic", "dark", "empty"] };
        foreach (var s in styles)
            if (PathOf(s, map.Id) is { } path) return new Callout(map, path, s, true);
        if (map.Variant > 1)
        {
            var key = NameText.Split(map.Name).Key;
            var first = MapCatalog.All.FirstOrDefault(m => m.Variant == 1 && NameText.Split(m.Name).Key == key);
            if (first is not null && Find(first, style) is { } other) return other with { Map = map, Exact = false };
        }
        return null;
    }

    public void Save(string style, MapInfo map, byte[] picture)
    {
        if (!Styles.Contains(style)) throw new ArgumentException("style");
        if (picture.Length > MaxBytes || toPng(picture) is not { } png) throw new InvalidDataException("not a picture");
        var dir = Path.Combine(Folder, style);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, map.Id + ".png");
        File.WriteAllBytes(target + ".new", png);
        File.Move(target + ".new", target, overwrite: true);
    }

    /// <summary>Takes over pictures from a folder of the user; the file name says which map it is.</summary>
    public int Import(string from, string style)
    {
        var n = 0;
        foreach (var file in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }).Take(2000))
        {
            if (!ImportTypes.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
            if (MapMatcher.FromLabel(Path.GetFileNameWithoutExtension(file)) is not { } map) continue;
            try
            {
                if (new FileInfo(file).Length > MaxBytes) continue;
                Save(style, map, File.ReadAllBytes(file));
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return n;
    }
}
