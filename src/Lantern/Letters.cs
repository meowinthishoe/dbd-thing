using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Lantern;

/// <summary>
/// One line of text for the overlays. It is exactly as high as its capital letters, so that things line up by what is seen
/// and not by the empty room of the font, and it gets smaller instead of losing its end.
/// </summary>
internal class Letters : FrameworkElement
{
    private static readonly Dictionary<string, (FontFamily Family, double Caps)> Fonts = [];

    public string Text { get; init; } = "";
    public string Font { get; init; } = "Segoe UI";
    public double Size { get; init; } = 14;
    public Brush Fill { get; init; } = Brushes.White;
    /// <summary>Room between the letters.</summary>
    public double Track { get; init; }
    /// <summary>1 for the font as it is, more for wider letters.</summary>
    public double Wide { get; init; } = 1;
    /// <summary>All digits take the same room, so that a clock stands still.</summary>
    public bool Even { get; init; }
    public double Most { get; init; } = 420;
    public bool Strong { get; init; }
    public Brush? Edge { get; init; }
    public double EdgeWidth { get; init; }

    private readonly List<(FormattedText Text, double X)> _parts = [];
    private double _width, _scale = 1;

    /// <summary>Lantern's own fonts are inside the program; whatever is missing in one comes from Windows.</summary>
    private static (FontFamily Family, double Caps) Get(string font)
    {
        if (Fonts.TryGetValue(font, out var known)) return known;
        var family = font.StartsWith("Lantern ", StringComparison.Ordinal) ? new FontFamily(new Uri("pack://application:,,,/"), $"./fonts/#{font}, Segoe UI") : new FontFamily(font + ", Segoe UI");
        var caps = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var g) ? g.CapsHeight : 0.7;
        return Fonts[font] = (family, caps is > 0.4 and < 1.2 ? caps : 0.7);
    }

    public static FontFamily Family(string font) => Get(font).Family;

    protected override Size MeasureOverride(Size given)
    {
        var (family, caps) = Get(Font);
        var face = new Typeface(family, FontStyles.Normal, Strong ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        _parts.Clear();
        double x = 0;
        // with room between the letters each one is placed by itself
        var digit = Even ? "0123456789".Max(n => Make(n.ToString()).WidthIncludingTrailingWhitespace) : 0;
        foreach (var part in Track == 0 && !Even ? [Text] : StringInfo.GetTextElementEnumerator(Text) is var e ? All(e) : [])
        {
            var t = Make(part);
            var room = Even && char.IsAsciiDigit(part[0]) ? digit : t.WidthIncludingTrailingWhitespace;
            _parts.Add((t, x + (room - t.WidthIncludingTrailingWhitespace) / 2));
            x += room + Track;
        }
        _width = Math.Max(0, x - Track) * Wide;
        _scale = _width > Most ? Most / _width : 1;
        return new Size(_width * _scale, caps * Size);

        FormattedText Make(string part) => new(part, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Size, Fill, 1);
        static IEnumerable<string> All(TextElementEnumerator e) { while (e.MoveNext()) yield return (string)e.Current; }
    }

    protected override Size ArrangeOverride(Size given) => given;

    /// <summary>The outlines, for filling them with something else.</summary>
    protected Geometry Outline()
    {
        var all = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var (t, x) in _parts) all.Children.Add(t.BuildGeometry(new Point(x, Top(t))));
        all.Transform = Turned();
        return all;
    }

    private double Top(FormattedText t) => Get(Font).Caps * Size - t.Baseline;

    private TransformGroup Turned() => new() { Children = { new ScaleTransform(Wide * _scale, _scale, 0, Get(Font).Caps * Size / 2) } };

    protected override void OnRender(DrawingContext d)
    {
        if (Edge is not null && EdgeWidth > 0) d.DrawGeometry(null, new Pen(Edge, EdgeWidth) { LineJoin = PenLineJoin.Round }, Outline());
        d.PushTransform(Turned());
        foreach (var (t, x) in _parts) d.DrawText(t, new Point(x, Top(t)));
        d.Pop();
    }
}

/// <summary>Letters that burn: heat that rises from below them and cools on its way, and a few sparks.</summary>
internal sealed class FireLetters : Letters
{
    private const int Across = 120, High = 26, Sparks = 9;
    private static readonly byte[][] Colours = [.. Enumerable.Range(0, 256).Select(Shade)];

    private readonly byte[] _heat = new byte[Across * High], _pixels = new byte[Across * High * 4];
    private readonly WriteableBitmap _picture = new(Across, High, 96, 96, PixelFormats.Bgr32, null);
    private readonly (double X, double Y, double Speed)[] _sparks = new (double, double, double)[Sparks];
    private readonly Random _random = new(7);
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(80) };

    public FireLetters()
    {
        for (var i = 0; i < Sparks; i++) _sparks[i] = (_random.NextDouble(), _random.NextDouble(), 0.03 + _random.NextDouble() * 0.05);
        for (var i = 0; i < 40; i++) Burn();
        _clock.Tick += (_, _) => { Burn(); InvalidateVisual(); };
        IsVisibleChanged += (_, _) => _clock.IsEnabled = IsVisible;
        Unloaded += (_, _) => _clock.Stop();
    }

    /// <summary>Blue, green, red of a heat.</summary>
    private static byte[] Shade(int heat)
    {
        (double At, int R, int G, int B)[] steps = [(0, 58, 18, 0), (70, 128, 44, 0), (130, 226, 122, 4), (185, 255, 214, 20), (225, 255, 238, 90), (255, 255, 252, 214)];
        var i = Array.FindIndex(steps, s => s.At >= heat);
        if (i <= 0) return [(byte)steps[0].B, (byte)steps[0].G, (byte)steps[0].R];
        var (a, b) = (steps[i - 1], steps[i]);
        var part = (heat - a.At) / (b.At - a.At);
        return [(byte)(a.B + (b.B - a.B) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.R + (b.R - a.R) * part)];
    }

    private void Burn()
    {
        for (var x = 0; x < Across; x++) _heat[(High - 1) * Across + x] = (byte)(150 + _random.Next(106));
        for (var y = 0; y < High - 1; y++)
            for (var x = 0; x < Across; x++)
            {
                var from = _heat[(y + 1) * Across + (x + _random.Next(3) - 1 + Across) % Across];
                _heat[y * Across + x] = (byte)Math.Max(0, (_heat[y * Across + x] + 2 * from) / 3 - _random.Next(17));
            }
        for (var i = 0; i < _heat.Length; i++) Colours[_heat[i]].CopyTo(_pixels, i * 4);
        _picture.WritePixels(new Int32Rect(0, 0, Across, High), _pixels, Across * 4, 0);
        for (var i = 0; i < Sparks; i++) _sparks[i] = _sparks[i] is var s && s.Y > 0 ? (s.X + (_random.NextDouble() - 0.5) * 0.01, s.Y - s.Speed, s.Speed) : (_random.NextDouble(), 1, s.Speed);
    }

    protected override void OnRender(DrawingContext d)
    {
        var shape = Outline();
        d.DrawGeometry(null, new Pen(Brushes.Black, EdgeWidth + 4) { LineJoin = PenLineJoin.Round }, shape);
        d.DrawGeometry(null, new Pen(Edge, EdgeWidth) { LineJoin = PenLineJoin.Round }, shape);
        d.DrawGeometry(new ImageBrush(_picture) { Stretch = Stretch.Fill }, null, shape);
        foreach (var (x, y, _) in _sparks)
        {
            var glow = new SolidColorBrush(Color.FromArgb((byte)(220 * Math.Clamp(y, 0, 1)), 255, 190, 70));
            d.DrawEllipse(glow, null, new Point(x * ActualWidth, y * ActualHeight * 1.8 - ActualHeight * 0.9), 0.9, 0.9);
        }
    }
}

/// <summary>Small signs for the overlays, drawn in a square of 24.</summary>
internal static class Marks
{
    private static readonly Dictionary<string, Geometry> All = new Dictionary<string, string>
    {
        ["flame"] = "M12.6,1 C13.4,5 18.8,8 19.6,13.4 C20.4,18.6 16.6,23 12,23 C7.2,23 3.8,19.4 4.2,14.4 C4.5,11.2 6.4,9.4 7.4,6.8 C8.6,8 9.2,9.4 9.2,10.8 C11.6,8.6 13,5.2 12.6,1 Z M12.2,12.4 C11.8,14.8 8.8,15.8 8.8,18.4 C8.8,20.3 10.2,21.5 12,21.5 C13.9,21.5 15.3,20.2 15.3,18.3 C15.3,16 13,15 12.2,12.4 Z",
        ["trophy"] = "M7,2 H17 V4 H21 V7 C21,10 19.4,11.8 16.6,12.2 C15.8,13.8 14.6,14.8 13.2,15.2 V18 H16 V20 H18 V22 H6 V20 H8 V18 H10.8 V15.2 C9.4,14.8 8.2,13.8 7.4,12.2 C4.6,11.8 3,10 3,7 V4 H7 Z M5,6 V7 C5,8.6 5.6,9.5 7,10 V6 Z M17,6 V10 C18.4,9.5 19,8.6 19,7 V6 Z",
        ["medal"] = "M12,1.5 L14.3,3 L17,2.8 L18.2,5.3 L20.6,6.6 L20.4,9.3 L21.9,11.6 L20.4,13.9 L20.6,16.6 L18.2,17.9 L17,20.4 L16.6,20.4 L17.6,23 L14.4,22 L12,23.4 L9.6,22 L6.4,23 L7.4,20.4 L7,20.4 L5.8,17.9 L3.4,16.6 L3.6,13.9 L2.1,11.6 L3.6,9.3 L3.4,6.6 L5.8,5.3 L7,2.8 L9.7,3 Z M12,6.6 A5,5 0 1 0 12,16.6 A5,5 0 1 0 12,6.6 Z",
        ["star"] = "M12,1 L21.5,6.5 V17.5 L12,23 L2.5,17.5 V6.5 Z M12,3.3 L4.5,7.65 V16.35 L12,20.7 L19.5,16.35 V7.65 Z M12,6.4 L13.6,10.2 L17.6,10.5 L14.5,13.1 L15.5,17 L12,14.9 L8.5,17 L9.5,13.1 L6.4,10.5 L10.4,10.2 Z",
        ["bomb"] = "M10,8 A7.6,7.6 0 1 0 10.01,8 Z M13.4,8.6 L16.4,5.6 L18.6,7.8 L15.8,10.6 Z M17.6,5 C18.6,3.2 20,3 21.4,3.4 L21,4.8 C20,4.6 19.4,4.8 18.8,6.2 Z M20.6,0.6 H22 V2.4 H20.6 Z M22.6,4.4 H24 V5.8 H22.6 Z",
    }.ToDictionary(p => p.Key, p => { var g = Geometry.Parse("F0 " + p.Value); g.Freeze(); return g; });

    public static FrameworkElement? Of(string name, double size, Brush colour) => All.TryGetValue(name, out var g)
        ? new System.Windows.Shapes.Path { Data = g, Fill = colour, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center } : null;
}

/// <summary>The pictures of killers, survivors and perks for the overlays, with their soft shadow, kept while they are used.</summary>
internal static class Faces
{
    private const int Most = 160;
    private static readonly Dictionary<string, BitmapSource?> Kept = [];
    private static GamePictures? _pictures;
    private static Func<IReadOnlyDictionary<string, string>> _own = () => new Dictionary<string, string>();

    /// <param name="own">Pictures of the user, by name.</param>
    public static void Use(GamePictures pictures, Func<IReadOnlyDictionary<string, string>> own) => (_pictures, _own) = (pictures, own);

    /// <summary>The file, or "" while there is none. Asking makes Lantern fetch it.</summary>
    public static string File(string name) => name.Length == 0 ? "" : _own().TryGetValue(name, out var own) && System.IO.File.Exists(own) ? own : _pictures?.Find(name) ?? "";

    /// <param name="shadow">How far a dark glow reaches around it.</param>
    public static BitmapSource? Get(string file, double height, double shadow = 0)
    {
        if (file.Length == 0) return null;
        var key = $"{file}|{height}|{shadow}|{System.IO.File.GetLastWriteTimeUtc(file).Ticks}";
        if (Kept.TryGetValue(key, out var known)) return known;
        if (Kept.Count >= Most) Kept.Clear();
        var plain = Pictures.Load(file, (int)(2 * height));
        return Kept[key] = plain is null || shadow == 0 ? plain : Shaded(plain, height, shadow);
    }

    /// <summary>Drawn once and kept, so that it costs nothing while something beside it moves.</summary>
    private static RenderTargetBitmap Shaded(BitmapSource plain, double height, double shadow)
    {
        double w = height * plain.PixelWidth / plain.PixelHeight, h = height;
        var image = new System.Windows.Controls.Image { Source = plain, Width = w, Height = h, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 2 * shadow, ShadowDepth = 0, Color = Colors.Black, Opacity = 1 } };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        // twice: one alone is too thin to carry it before a bright picture
        var room = new System.Windows.Controls.Border { Padding = new Thickness(shadow), Child = image, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = shadow, ShadowDepth = 0, Color = Colors.Black, Opacity = 0.7 } };
        room.Measure(new Size(w + 2 * shadow, h + 2 * shadow));
        room.Arrange(new Rect(0, 0, w + 2 * shadow, h + 2 * shadow));
        var done = new RenderTargetBitmap((int)(2 * (w + 2 * shadow)), (int)(2 * (h + 2 * shadow)), 192, 192, PixelFormats.Pbgra32);
        done.Render(room);
        done.Freeze();
        return done;
    }
}
