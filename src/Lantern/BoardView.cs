using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Lantern;

/// <summary>Draws one board in one of the themes: over the game, and small on the Overlays page.</summary>
internal sealed class BoardView : Border
{
    /// <summary>So long a wheel turns.</summary>
    public static readonly TimeSpan Turning = TimeSpan.FromSeconds(4.5);

    private static readonly System.Diagnostics.Stopwatch Since = System.Diagnostics.Stopwatch.StartNew();

    private string _shown = "", _dressed = "", _face = "";
    private BoardTheme _theme = BoardTheme.All[0];
    private Brush _ink = Brushes.White, _quiet = Brushes.Gray, _good = Look.Good, _bad = Look.Bad;
    private Brush? _back, _edge;
    private Color[] _colours = [];
    private Brush[] _brushes = [];
    private WheelDisc? _disc;
    private DispatcherTimer? _turning;
    private Action? _next;                                      // waits until the wheel stands still

    public void Show(BoardKind kind, BoardData data, BoardFrame frame, DateTime now)
    {
        if (_turning is not null) { _next = () => Show(kind, data, frame, DateTime.Now); return; }
        var content = BoardContent.Of(kind, data, now);
        var theme = BoardTheme.Named(frame.Theme);
        var wheel = kind switch { BoardKind.KillerWheel => OnWheel(data.KillersNow, data.KillerPool), BoardKind.SurvivorWheel => OnWheel(data.SurvivorWheel, data.SurvivorNames), _ => null };
        // while a picture is still on its way the board is shown without it
        _face = frame.Picture && theme.Face > 0 && wheel is null ? Faces.File(content.Who) : "";
        var faces = frame.Picture && wheel is { Length: <= WheelDisc.MostFaces } ? wheel.Select(Faces.File).ToArray() : null;
        var key = JsonSerializer.Serialize(new { kind, content, frame.Theme, frame.Colour, wheel, _face, faces });
        if (key == _shown) return;
        _shown = key;
        Dress(theme, frame.Colour);
        _disc = null;
        Child = wheel is null ? Lay(content) : WithWheel(content, wheel, faces);
    }

    private static string[] OnWheel(Wheel wheel, IReadOnlyList<string> pool)
    {
        var last = wheel.Picks.Count > 0 ? wheel.Picks[0].Name : null;
        var left = wheel.Left(pool);
        return [.. pool.Where(n => n == last || left.Contains(n))];
    }

    /// <summary>Turns until the name is at the pointer. What is shown meanwhile does not tell yet.</summary>
    public void Spin(IReadOnlyList<string> from, string name)
    {
        if (_disc is null || _turning is not null) return;
        _disc.Spin(from, name, Turning);
        _turning = new DispatcherTimer { Interval = Turning + TimeSpan.FromMilliseconds(150) };
        _turning.Tick += (_, _) =>
        {
            _turning!.Stop();
            _turning = null;
            (var next, _next) = (_next, null);
            next?.Invoke();
        };
        _turning.Start();
    }

    // ---------------------------------------------------------------- colours

    private static Color Colour(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Darker below 0, lighter above it.</summary>
    private static Color Tone(Color c, double by)
    {
        return Color.FromRgb(One(c.R), One(c.G), One(c.B));
        byte One(byte v) => (byte)Math.Clamp(by < 0 ? v * (1 + by) : v + (255 - v) * by, 0, 255);
    }

    /// <summary>The same colour, but richer, so that it does not turn brown when it is made darker.</summary>
    private static Color Rich(Color c, double by = 0.55)
    {
        var least = Math.Min(c.R, Math.Min(c.G, c.B)) * by;
        return Color.FromRgb((byte)(c.R - least * (255 - c.R) / 255), (byte)(c.G - least * (255 - c.G) / 200), (byte)(c.B - least * (255 - c.B) / 255));
    }

    private void Dress(BoardTheme theme, string colour)
    {
        if (_dressed == theme.Name + colour) return;
        (_dressed, _theme) = (theme.Name + colour, theme);
        var all = theme.Colours.ToArray();
        if (colour.Length > 0) all[Math.Max(0, Array.FindIndex(all, c => c != "#FFFFFF"))] = colour;
        _colours = [.. all.Select(Colour)];
        _brushes = [.. _colours.Select(c => new SolidColorBrush(c))];
        var ink = Colour(theme.Ink);
        (_ink, _quiet) = (new SolidColorBrush(ink), new SolidColorBrush(Colour(theme.Quiet)));
        (_good, _bad) = ink.R + ink.G + ink.B < 380 ? (new SolidColorBrush(Colour("#2F6B3A")), new SolidColorBrush(Colour("#A8281C"))) : (new SolidColorBrush(Colour("#2BC48A")), new SolidColorBrush(Colour("#F0525A")));
        _edge = theme.Edge.Length == 0 ? null : new SolidColorBrush(Colour(theme.Edge));
        _back = theme.Back.Length == 0 ? null : new SolidColorBrush(Colour(theme.Back));
    }

    /// <summary>The colour of the whole board: the first that is one.</summary>
    private Color Accent => _colours[Math.Max(0, Array.FindIndex(_colours, c => c != Colors.White))];
    private Brush AccentBrush => new SolidColorBrush(Accent);
    private Color At(int i) => _colours[i % _colours.Length];
    private Brush Brush(int i) => _brushes[i % _brushes.Length];
    private Brush Mood(string mood, Brush otherwise) => mood switch { "good" => _good, "bad" => _bad, "wait" => AccentBrush, _ => otherwise };
    private static SolidColorBrush See(Color c, double part) => new(c with { A = (byte)(255 * part) });

    // ---------------------------------------------------------------- the pieces

    private Letters Text(string text, double size, Brush colour, string? font = null, double track = 0, double most = 330, bool strong = false)
    {
        font ??= _theme.Label;
        return new()
        {
            Text = text, Size = size, Fill = colour, Font = font, Track = track, Most = most, Strong = strong || font is "Segoe UI", Wide = font == "Lantern Block" ? 1.34 : 1, Edge = font == "Lantern Block" ? colour : null, EdgeWidth = font == "Lantern Block" ? size * 0.035 : 0,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
        };
    }

    private static StackPanel Beside(params UIElement?[] all) => Fill(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }, all);
    private static StackPanel Below(params UIElement?[] all) => Fill(new StackPanel { VerticalAlignment = VerticalAlignment.Center }, all);
    private static StackPanel Fill(StackPanel p, UIElement?[] all) { foreach (var e in all) if (e is not null) p.Children.Add(e); return p; }

    private static T Apart<T>(T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement { e.Margin = new Thickness(left, top, right, bottom); return e; }
    private static T Centred<T>(T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Center; e.VerticalAlignment = VerticalAlignment.Center; return e; }
    private static T Shade<T>(T e, double blur = 4, double depth = 1, double opacity = 0.85, Color? colour = null) where T : FrameworkElement
    {
        e.Effect = new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = opacity, Color = colour ?? Colors.Black, RenderingBias = RenderingBias.Performance };
        return e;
    }

    /// <summary>A number whose part behind the stroke is smaller: 12/45.</summary>
    private FrameworkElement Number(string value, double size, Brush colour, string? font = null, double most = 220)
    {
        font ??= _theme.Number;
        var cut = value.IndexOf('/');
        if (cut <= 0) return Text(value, size, colour, font, most: most);
        var both = Beside(Text(value[..cut], size, colour, font), Apart(Text(value[cut..], size * 0.62, _quiet, font), left: 2));
        foreach (FrameworkElement e in both.Children) e.VerticalAlignment = VerticalAlignment.Bottom;
        return both;
    }

    private static Polygon Cut(double w, double h, Brush fill, Brush? line, params Point[] points) => new() { Width = w, Height = h, Points = [.. points], Fill = fill, Stroke = line, StrokeThickness = line is null ? 0 : 1.2, StrokeLineJoin = PenLineJoin.Miter };

    private static LinearGradientBrush Across(params (Color Colour, double At)[] stops) => new(new GradientStopCollection(stops.Select(s => new GradientStop(s.Colour, s.At))), new Point(0, 0), new Point(1, 0));

    private Rectangle Line(double width, double height = 1, double opacity = 0.35) => new() { Width = width, Height = height, Fill = _ink, Opacity = opacity, HorizontalAlignment = HorizontalAlignment.Left };

    private Border Box(UIElement child, double sides = 16, double ends = 13) => new()
    {
        Background = _back, BorderBrush = _edge, BorderThickness = new Thickness(_edge is null ? 0 : 1), CornerRadius = new CornerRadius(_theme.Round), Padding = new Thickness(sides, ends, sides, ends), Child = child,
    };

    /// <summary>What stands on a small tag.</summary>
    private static string Short(BoardCell c, bool tiny) => (c.Label switch { "Streak" => tiny ? "STRK" : "STREAK", "Personal best" => tiny ? "PB" : "P. BEST", _ => c.Short.Length > 0 ? c.Short : c.Label }).ToUpperInvariant();

    // ---------------------------------------------------------------- what moves

    /// <summary>All boards move by the same clock, so that a number that changes does not start anything anew.</summary>
    private static T Along<T>(T animation, double seconds, int rate = 20) where T : AnimationTimeline
    {
        (animation.Duration, animation.RepeatBehavior, animation.BeginTime) = (TimeSpan.FromSeconds(seconds), RepeatBehavior.Forever, -TimeSpan.FromSeconds(Since.Elapsed.TotalSeconds % seconds));
        Timeline.SetDesiredFrameRate(animation, rate);
        return animation;
    }

    /// <summary>They take turns in one place: each stays a while, sinks away, and the next one comes up.</summary>
    private static Grid InTurn(IReadOnlyList<FrameworkElement> all)
    {
        var place = new Grid();
        const double stay = 3.5, change = 0.45;
        for (var i = 0; i < all.Count; i++)
        {
            place.Children.Add(all[i]);
            if (all.Count == 1) break;
            var move = new TranslateTransform();
            all[i].RenderTransform = move;
            double from = i * stay, to = from + stay - change, whole = all.Count * stay;
            var (seen, up) = (new DoubleAnimationUsingKeyFrames(), new DoubleAnimationUsingKeyFrames());
            foreach (var (at, o, y) in new[] { (0.0, i == 0 ? 0.0 : 0, 5.0), (from, 0, 5), (from + change, 1, 0), (to, 1, 0), (to + change * 0.9, 0, -4), (whole, 0, 5) })
            {
                seen.KeyFrames.Add(new LinearDoubleKeyFrame(o, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
                up.KeyFrames.Add(new LinearDoubleKeyFrame(y, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
            }
            all[i].Opacity = 0;
            all[i].BeginAnimation(OpacityProperty, Along(seen, whole));
            move.BeginAnimation(TranslateTransform.YProperty, Along(up, whole));
        }
        return place;
    }

    /// <summary>A light that runs over the shape, one shape after the other.</summary>
    private Grid Shining(FrameworkElement on, Geometry shape, double width, double height, int row, int rows)
    {
        if (_theme.Moves != "shine") return new Grid { Children = { on } };
        const double each = 1.5, pause = 1.5;
        var move = new TranslateTransform(-60, 0);
        var light = new Rectangle
        {
            Width = 34, Height = height, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TransformGroup { Children = { new SkewTransform(-18, 0), move } },
            Fill = Across((Color.FromArgb(0, 255, 255, 255), 0), (Color.FromArgb(95, 255, 255, 255), 0.5), (Color.FromArgb(0, 255, 255, 255), 1)),
        };
        var run = new DoubleAnimationUsingKeyFrames();
        foreach (var (at, x) in new[] { (0.0, -60.0), (row * each, -60), ((row + 1) * each, width + 30), (rows * each + pause, width + 30) }) run.KeyFrames.Add(new LinearDoubleKeyFrame(x, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        move.BeginAnimation(TranslateTransform.XProperty, Along(run, rows * each + pause));
        return new Grid { Children = { on, new Grid { Clip = shape, Children = { light }, IsHitTestVisible = false } } };
    }

    // ---------------------------------------------------------------- the whole board

    private FrameworkElement Lay(BoardContent c)
    {
        var board = _theme.Shape switch
        {
            "strip" => Strip(c),
            "cards" => Cards(c),
            "words" => Words(c),
            "monolith" => Monolith(c),
            "chisel" => Chisel(c),
            "editorial" => Editorial(c),
            "list" => Box(List(c), 18, 13),
            "card" => Box(WithFace(Below(Head(c), Versus(c), Columns(c), Bar(c)))),
            "pills" => Box(WithFace(Below(Head(c), Versus(c), Chips(c))), 18, 14),
            "chips" or "clear" => WithFace(Below(Head(c), Versus(c), Chips(c))),
            "arrows" => WithFace(Below(Head(c), Versus(c), Arrows(c))),
            "tags" => WithFace(Below(Head(c), Versus(c), Tags(c))),
            "ribbons" => WithFace(Below(Head(c), Versus(c), Ribbons(c))),
            "comic" => WithFace(Below(Head(c), Versus(c), Comic(c))),
            "slate" => WithFace(Below(Head(c), Versus(c), Slates(c))),
            "progress" => WithFace(Below(Head(c), Versus(c), Progress(c))),
            "stacked" => Stacked(c),
            "axis" => Below(Head(c), AxisLine(c), Versus(c), Columns(c)),
            _ => WithFace(Below(Head(c), Versus(c), Columns(c))),
        };
        // room for shadows and for the letters that reach below the line
        if (_back is null) board.Margin = new Thickness(8);
        return board;
    }

    private FrameworkElement WithFace(FrameworkElement what)
    {
        if (Faces.Get(_face, _theme.Face, _theme.Face / 8) is not { } picture) return what;
        what.VerticalAlignment = VerticalAlignment.Center;
        var shadow = _theme.Face / 8;
        return Beside(new Image { Source = picture, Height = _theme.Face + 2 * shadow, Margin = new Thickness(-shadow, -shadow, -shadow + _theme.Face / 7, -shadow) }, what);
    }

    /// <summary>Title, name and a note, as large and as wide as the theme has them.</summary>
    private FrameworkElement? Head(BoardContent c)
    {
        var (small, big, note) = c.Big.Length > 0 ? (c.Title, c.Big, c.Sub) : c.Title.Length > 0 ? ("", c.Title, c.Sub) : ("", "", c.Sub);
        if (_theme.Shape == "axis" && small.Length > 0) (small, big) = ("", $"{small}: {big}");
        var lead = Lead(c);
        if (big.Length == 0 && lead is not null && _theme.Shape is "chips" or "pills" or "clear") big = lead.Label;
        if (small.Length + big.Length + note.Length == 0) return null;
        // size of the title, room between its letters, size of the name, gap to it, gap below, capitals
        var (title, track, name, gap, below, caps) = _theme.Shape switch
        {
            "arrows" => (13.0, 0.0, 29.0, 13.0, 16.0, false),
            "tags" => (11.5, 1.2, 22, 8, 9, true),
            "ribbons" => (9.5, 1.2, 28, 8, 11, true),
            "chips" => _theme.Moves == "cycle" && _theme.Face < 100 ? (12, 0.2, 25, 11, 12, false) : (13.5, 0, 28, 13, 17, false),
            "pills" => (12, 0.2, 27, 12, 15, false),
            "clear" => (12.5, 0.2, 29, 12, 14, false),
            "comic" => (12, 0, 27, 12, 11, true),
            "inline" => (11.5, 0, 25, 11, 13, false),
            "progress" => (12, 0, 27, 11, 16, false),
            "columns" => (8.5, 2.2, 31, 6, 9, true),
            "slate" => (12, 0, 30, 12, 14, false),
            "axis" => (11, 0.4, 17, 6, 8, true),
            _ => (12, 0, 25, 8, 12, false),
        };
        if (caps) big = big.ToUpperInvariant();
        FrameworkElement top = Text(big, name, _ink, _theme.Big, _theme.Shape == "axis" ? 0.5 : 0, 300, strong: _theme.Big == "Segoe UI");
        if (_theme.Shape == "comic")
            top = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new RotateTransform(-2.5), Margin = new Thickness(2, 0, 4, 0),
                Children = { Apart(Drawn("#FF00C8", 2.4), 3, 2.4), Drawn("#FFFF14", 1.6) },
            };
        else if (_theme.Shape == "axis") top = Beside(Cut(8, 15, Brush(0), null, new(4, 0), new(8, 0), new(4, 15), new(0, 15)), Apart(top, left: 6));
        else if (_theme.Shape is "arrows" || _theme is { Shape: "chips", Face: > 100 }) Shade(top, 9, 0, 0.75, Colors.White);
        else if (_back is null) Shade(top, 5, 1.5);
        if (lead is not null && big.Length > 0 && _theme.Shape is "chips" or "pills" or "clear" or "progress") top = Beside(top, Apart(LeadNumber(lead, name), left: 13));
        if (_theme.Shape == "axis" && c.Part is { } part) { var all = new DockPanel { Width = 360 }; var percent = Text($"{part:0%}", 11, Brush(0), "Lantern Out Bold"); DockPanel.SetDock(percent, Dock.Right); all.Children.Add(percent); all.Children.Add(top); top = all; }
        var head = Below(Text(_theme.Shape is "list" ? small : small.ToUpperInvariant(), title, _quiet, _theme.Small, track), small.Length > 0 && big.Length > 0 ? new Border { Height = gap } : null, big.Length > 0 ? top : null,
            note.Length > 0 ? Apart(Text(note, Math.Max(11, title), _quiet, _theme.Small), top: big.Length > 0 ? 12 : 0) : null,
            _theme.Shape == "tags" ? Apart(new Rectangle { Width = 210, Height = 1, HorizontalAlignment = HorizontalAlignment.Left, Fill = Across((Color.FromArgb(230, 255, 255, 255), 0), (Color.FromArgb(0, 255, 255, 255), 1)) }, top: 8) : null);
        return Apart(head, bottom: c.Cells.Count > 0 || c.Left is not null ? below : 0);

        Letters Drawn(string colour, double edge) => new() { Text = big, Size = name, Font = _theme.Big, Wide = 1.34, Track = 0.4, Most = 300, Fill = new SolidColorBrush(Colour(colour)), Edge = colour == "#FF00C8" ? new SolidColorBrush(Colour(colour)) : Brushes.Black, EdgeWidth = edge, HorizontalAlignment = HorizontalAlignment.Left };
    }

    /// <summary>The one number that stands beside the name, in the themes that do so.</summary>
    private BoardCell? Lead(BoardContent c) => _theme.Shape is "chips" or "pills" or "clear" or "progress" && c.Cells.Count(x => x.Main) == 1 && c.Cells[0].Main && c.Cells.Count < 5 ? c.Cells[0] : null;

    private FrameworkElement LeadNumber(BoardCell lead, double size)
    {
        if (_theme.Shape is "clear" or "progress")
            return new Border { Background = _theme.Shape == "clear" ? See(Colors.White, 0.24) : See(Accent, 0.45), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6.5, 10, 6.5), VerticalAlignment = VerticalAlignment.Center, Child = Text(lead.Value, 17, Brushes.White, "Lantern Out Bold") };
        return Shade((FrameworkElement)Number(lead.Value, size, Mood(lead.Mood, Brush(0))), 4, 1, 0.6);
    }

    private static int Place(BoardContent c, BoardCell x) => c.Cells.Index().First(e => ReferenceEquals(e.Item, x)).Index;

    private IEnumerable<BoardCell> Rest(BoardContent c) => Lead(c) is { } lead ? c.Cells.Where(x => x != lead) : c.Cells;

    /// <summary>One below the other; more than four stand in two rows.</summary>
    private static FrameworkElement Rows(IReadOnlyList<FrameworkElement> all, double gap)
    {
        if (all.Count <= 4) return Fill(new StackPanel(), [.. all.Select((e, i) => Apart(e, top: i == 0 ? 0 : gap))]);
        var half = (all.Count + 1) / 2;
        return Beside(Rows([.. all.Take(half)], gap), Apart(new StackPanel { Children = { Rows([.. all.Skip(half)], gap) } }, left: 16));
    }

    /// <summary>How wide a theme with a fixed width has to be for the two sides, as far as that is sensible.</summary>
    private static double Room(FrameworkElement? sides, double least, double edges) => sides is null ? least : Math.Clamp(Widest([sides]) + edges, least, 480);

    /// <summary>What is still too wide gets smaller as a whole; nothing is cut off.</summary>
    private static Viewbox Within(FrameworkElement e, double most) => new() { StretchDirection = StretchDirection.DownOnly, MaxWidth = most, HorizontalAlignment = HorizontalAlignment.Left, Child = e };

    private static double Widest(IEnumerable<FrameworkElement> all) => all.Select(e => { e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return e.DesiredSize.Width; }).DefaultIfEmpty().Max();

    // ---------------------------------------------------------------- numbers, theme by theme

    private FrameworkElement Arrows(BoardContent c)
    {
        const double h = 29, tip = 8;
        var words = c.Cells.Select((x, i) => Text(Short(x, false), 13.6, new SolidColorBrush(Tone(At(i), 0.55)), track: 0.1, most: 150)).ToArray();
        var numbers = c.Cells.Select(x => Shade(Number(x.Value, 21.5, Mood(x.Mood, _ink), most: 150), 3, 0.5)).ToArray();
        double w = Math.Max(114, Widest(words) + 24 + 24), room = Math.Max(37, Widest(numbers));
        return Rows([.. c.Cells.Select((x, i) =>
        {
            var colour = At(i);
            var ribbon = Cut(w, h, Across((Tone(Rich(colour), -0.2), 0), (Tone(Rich(colour), -0.3), 0.3), (Tone(Rich(colour), -0.78), 1)), Across((colour, 0), (Tone(colour, 0.35), 1)), new(0.6, 0.6), new(w - tip, 0.6), new(w - 0.6, h / 2), new(w - tip, h - 0.6), new(0.6, h - 0.6));
            var sign = x.Sign.Length > 0 ? Apart(Marks.Of(x.Sign, 13, new SolidColorBrush(Tone(colour, 0.6)))!, left: 5) : null;
            words[i].Margin = new Thickness(sign is null ? 9 : 6, 0, 0, 0);
            numbers[i].HorizontalAlignment = HorizontalAlignment.Right;
            return Beside(new Grid { Width = room, Margin = new Thickness(0, 0, 13, 0), Children = { numbers[i] } }, new Grid { Children = { Shade(ribbon, 6, 1, 0.5), Beside(sign, words[i]) } });
        })], 12);
    }

    private FrameworkElement Tags(BoardContent c)
    {
        const double h = 26;
        var words = c.Cells.Select((x, i) => Text(Short(x, true), 11.5, new SolidColorBrush(Tone(At(i), i % 3 == 0 ? 0.45 : 0.78)), track: 0.3, most: 130)).ToArray();
        var numbers = c.Cells.Select((x, i) => x.Main && c.Cells.Count(y => y.Main) == 1 ? Shade(Number(x.Value, 17, Brush(i)), 5, 0, 0.6, At(i)) : Shade(Number(x.Value, 25, Mood(x.Mood, _ink)), 4, 1)).ToArray();
        double w = Math.Max(85, Widest(words) + 30 + 18), room = Math.Max(84, Widest(numbers) + 10);
        return Rows([.. c.Cells.Select((x, i) =>
        {
            var (colour, cut) = (At(i), i % 3 == 0);
            Point[] points = cut ? [new(0.6, 0.6), new(w - 12, 0.6), new(w - 4, h - 0.6), new(0.6, h - 0.6)] : [new(0.6, 0.6), new(w - 9, 0.6), new(w - 0.6, h / 2), new(w - 9, h - 0.6), new(0.6, h - 0.6)];
            var tag = Cut(w, h, cut ? Across((Tone(colour, -0.38), 0), (Tone(colour, -0.82), 1)) : new LinearGradientBrush(Tone(colour, -0.12), Tone(colour, -0.38), 90), Across((Tone(colour, 0.3), 0), (cut ? Tone(colour, -0.4) : Tone(colour, 0.3), 1)), points);
            var dark = new Ellipse { Width = room + 16, Height = 32, Fill = new RadialGradientBrush(Color.FromArgb(235, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)), Margin = new Thickness(-8, -4, -8, -4) };
            var sign = Marks.Of(x.Sign switch { "bomb" => "flame", "flame" => "trophy", "medal" => "star", var s => s }, 14, new SolidColorBrush(Tone(colour, cut ? 0.35 : 0.75)));
            words[i].Margin = new Thickness(7, 0, 0, 0);
            return Beside(new Grid { Width = room, Children = { dark, Centred(numbers[i]) } }, new Grid { Children = { Shining(Shade(tag, 6, 1, 0.5), Shape(points), w, h, i, c.Cells.Count), Beside(sign is null ? null : Apart(sign, left: 7), words[i]) } });
        })], 12);
    }

    private FrameworkElement Ribbons(BoardContent c)
    {
        const double h = 23, tip = 7, lean = 8;
        var words = c.Cells.Select(x => Text(Short(x, false), 12.5, Brushes.White, track: 0.6, most: 150)).ToArray();
        var numbers = c.Cells.Select(x => Number(x.Value, 16.5, Mood(x.Mood, _ink))).ToArray();
        double w = Math.Max(164, Widest(words) + 60), room = Math.Max(44, Widest(numbers) + 24);
        return Rows([.. c.Cells.Select((x, i) =>
        {
            var colour = At(i);
            Point[] points = [new(lean, 0.6), new(w - tip, 0.6), new(w - 0.6, h / 2), new(w - tip, h - 0.6), new(0.6, h - 0.6)];
            var ribbon = Cut(w, h, Across((Tone(Rich(colour), -0.45), 0), (Tone(Rich(colour), -0.83), 1)), new SolidColorBrush(colour), points);
            var dark = Cut(room, h, new LinearGradientBrush(Colour("#F22A2E36"), Colour("#F20A0B0E"), 90), null, new(7, 0), new(room, 0), new(room - lean, h), new(7, h), new(0, h / 2));
            words[i].Margin = new Thickness(7, 0, 0, 0);
            var sign = x.Sign.Length > 0 ? Apart(Marks.Of(x.Sign, 11, new SolidColorBrush(Tone(colour, 0.55)))!, left: 18) : new Border { Width = 11 };
            return Beside(new Grid { Children = { dark, Centred(numbers[i]) } }, Apart(new Grid { Children = { Shining(ribbon, Shape(points), w, h, i, c.Cells.Count), Beside(sign, words[i]) } }, left: 1 - lean));
        })], 5);
    }

    private static Geometry Shape(Point[] points)
    {
        var g = new StreamGeometry();
        using (var o = g.Open()) { o.BeginFigure(points[0], true, true); o.PolyLineTo([.. points.Skip(1)], false, false); }
        g.Freeze();
        return g;
    }

    private FrameworkElement? Chips(BoardContent c)
    {
        var (pill, clear, small) = (_theme.Shape == "pills", _theme.Shape == "clear", _theme.Face < 100);
        var all = Rest(c).Select(x => (Cell: x, Colour: At(Place(c, x) is var n && _colours[0] == Colors.White && n % 3 == 0 ? 1 : n))).Select(x =>
        {
            var word = Text(small ? x.Cell.Label : Short(x.Cell, true), small ? 12 : 12.5, clear ? See(Colors.White, 0.75) : Brushes.White, most: 170);
            var chip = new Border
            {
                Background = clear ? See(Colors.White, 0.22) : new LinearGradientBrush(Tone(x.Colour, 0.06), Tone(x.Colour, -0.06), 90), CornerRadius = new CornerRadius(pill ? 15 : clear ? 1 : 2.5),
                Padding = new Thickness(pill ? 9 : small ? 7 : 13, small ? 7 : 9, pill ? 9 : small ? 7 : 13, small ? 7 : 9), MinWidth = small ? 0 : 44, VerticalAlignment = VerticalAlignment.Center, Child = Centred(word),
            };
            return (FrameworkElement)Beside(_back is null && !clear ? Shade(chip, 4, 1, 0.5) : chip, Apart(Shade(Number(x.Cell.Value, small ? 16.5 : 17, clear ? See(Colors.White, 0.8) : Mood(x.Cell.Mood, _ink), small && !clear ? _theme.Big : null), 3, 1, 0.7), left: small ? 10 : 15));
        }).ToArray();
        if (all.Length == 0) return null;
        foreach (var e in all) e.HorizontalAlignment = HorizontalAlignment.Left;
        // several numbers that are equally important are not hidden behind each other
        return _theme.Moves == "cycle" && Lead(c) is not null ? InTurn(all) : Rows(all, 8);
    }

    private FrameworkElement Comic(BoardContent c)
    {
        var dots = new DrawingBrush(new GeometryDrawing(See(Colors.White, 0.4), null, new EllipseGeometry(new Point(1, 1), 0.6, 0.6))) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 3, 3), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 3, 3), ViewboxUnits = BrushMappingMode.Absolute };
        var words = c.Cells.Select(x => Text(x.Label switch { "Personal best" => "P.BEST", "World record" => "W.RECORD", var l => l.ToUpperInvariant() }, 10, Brushes.Black, most: 130)).ToArray();
        var numbers = c.Cells.Select(x => Text(x.Value, 17, Brushes.Black, _theme.Number, most: 130)).ToArray();
        double w = Math.Max(85, Widest(words) + 18), n = Math.Max(35, Widest(numbers) + 14);
        return Rows([.. c.Cells.Select((x, i) =>
        {
            words[i].Margin = new Thickness(8, 0, 8, 0);
            var row = new Border { Background = Brushes.Black, Padding = new Thickness(1.6), HorizontalAlignment = HorizontalAlignment.Left, Child = Beside(new Border { Width = w, Height = 20, Background = Brushes.White, Child = words[i] }, new Border { Width = n, Height = 20, Margin = new Thickness(1.6, 0, 0, 0), Background = Brush(i), Child = new Grid { Background = dots, Children = { Centred(numbers[i]) } } }) };
            return new Grid { HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(i % 3 == 0 ? -0.8 : i % 3 == 1 ? 1 : 0), Children = { Apart(new Rectangle { Fill = Brushes.Black }, 3.5, 3.5, -3.5, -3.5), row } };
        })], 9);
    }

    private FrameworkElement Slates(BoardContent c)
    {
        var words = c.Cells.Select(x => Text(x.Label.ToUpperInvariant(), 13.5, Brushes.White, most: 190)).ToArray();
        var numbers = c.Cells.Select(x => Text(x.Value, 19, Brushes.White, _theme.Number, most: 200)).ToArray();
        // only one of them: the words of the overlay itself
        var alone = c.Title.Length + c.Big.Length == 0;
        double w = Math.Max(alone ? 0 : 155, Widest(words) + 26), n = Math.Max(50, Widest(numbers) + 20);
        return Shade((FrameworkElement)Rows([.. c.Cells.Select((x, i) =>
        {
            words[i].Margin = new Thickness(13, 0, 13, 0);
            var colour = x.Mood is "good" or "bad" ? ((SolidColorBrush)Mood(x.Mood, _ink)).Color : At(i) == Colors.White ? Accent : At(i);
            return Beside(alone ? new Rectangle { Width = 4, Fill = new SolidColorBrush(colour) } : null, new Border { Width = w, Height = 34, Background = Across((Colour("#F20E1318"), 0), (Colour("#F21A2028"), 1)), Child = words[i] }, new Border { Width = n, Height = 34, Background = new SolidColorBrush(colour), Child = Centred(numbers[i]) });
        })], 6), 8, 2, 0.5);
    }

    /// <summary>Numbers beside each other: in a row with their words, or above them, with thin lines between.</summary>
    private FrameworkElement? Columns(BoardContent c)
    {
        if (c.Cells.Count == 0) return null;
        var axis = _theme.Shape == "axis";
        var rows = Below();
        foreach (var some in c.Cells.Chunk(c.Cells.Count > 6 ? 4 : 6))
        {
            var row = Beside();
            foreach (var x in some)
            {
                var i = Place(c, x);
                var colour = Mood(x.Mood, Brush(i));
                FrameworkElement one = _theme.Shape switch
                {
                    "inline" => Beside(Number(x.Value, 17, x.Main ? Mood(x.Mood, Brush(0)) : Mood(x.Mood, _ink)), Apart(Text(x.Label, 11, _quiet), left: x.Label.Length > 0 ? 6 : 0)),
                    "columns" => Below(Number(x.Value, 24, colour), Apart(Text(x.Label.ToUpperInvariant(), 7.5, _quiet, track: 1.2, most: 120), top: 5)),
                    "axis" => Below(Beside(Cut(5, 5, Brush(i), null, new(2.5, 0), new(5, 2.5), new(2.5, 5), new(0, 2.5)), Apart(Text(x.Label.ToUpperInvariant(), 9, _quiet, track: 0.5, most: 100), left: 5)), Apart(Number(x.Value, 25, Mood(x.Mood, _ink)), top: 8, bottom: 6), Cut(23, 2.4, Brush(i), null, new(0, 0), new(23, 0), new(20, 2.4), new(0, 2.4))),
                    _ => Below(Number(x.Value, x.Main ? 30 : 21, Mood(x.Mood, x.Main ? Brush(0) : _ink)), Apart(Text(x.Label, 11.5, _quiet, most: 130), top: 8)),
                };
                foreach (var part in one is StackPanel p ? p.Children.OfType<Polygon>() : []) part.HorizontalAlignment = HorizontalAlignment.Left;
                one.VerticalAlignment = VerticalAlignment.Bottom;
                if (axis) one.MinWidth = 360.0 / Math.Max(3, some.Length) - 24;
                row.Children.Add(one);
                if (x != some[^1]) row.Children.Add(_theme.Shape == "card" ? new Border { Width = 20 } : new Rectangle { Width = 1, Fill = _ink, Opacity = 0.16, Margin = new Thickness(axis ? 11 : 10, 0, 12, 0) });
            }
            rows.Children.Add(Apart(row, top: rows.Children.Count > 0 ? 12 : 0));
        }
        return _back is null ? Shade(rows, 4, 1, 0.7) : rows;
    }

    private FrameworkElement AxisLine(BoardContent c)
    {
        const double w = 360;
        var part = c.Part ?? 0;
        var line = new Grid { Width = w, Height = 7, HorizontalAlignment = HorizontalAlignment.Left, Children = { new Rectangle { Height = 2.4, Fill = _ink, Opacity = 0.32 }, new Rectangle { Height = 2.4, Width = w * part, Fill = Brush(0), HorizontalAlignment = HorizontalAlignment.Left } } };
        if (c.Part is not null) line.Children.Add(new Polygon { Points = [new(3.5, 0), new(7, 3.5), new(3.5, 7), new(0, 3.5)], Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Math.Clamp(w * part - 3.5, 0, w - 7), 0, 0, 0) });
        return Apart(line, bottom: 7);
    }

    /// <summary>A thin bar in the colour of the board.</summary>
    private Grid? Bar(BoardContent c, double width = double.NaN, double height = 4)
    {
        if (c.Part is not { } part) return null;
        var bar = new Grid { Height = height, Width = width, MinWidth = 140, Margin = new Thickness(0, 11, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        var ground = new Border { Background = _ink, Opacity = 0.22, CornerRadius = new CornerRadius(height / 2) };
        Grid.SetColumnSpan(ground, 2);
        bar.Children.Add(ground);
        bar.Children.Add(new Border { Background = AccentBrush, CornerRadius = new CornerRadius(height / 2) });
        return bar;
    }

    private FrameworkElement? Progress(BoardContent c)
    {
        var all = Below();
        var rest = Rest(c).ToList();
        if (c.Part is not null && c.Cells.Count > 0)
        {
            var (now, of) = (c.Cells[0].Value, rest.FirstOrDefault(x => x.Short == "PB"));
            var words = of is null ? Text(now, 12.5, _ink, _theme.Number) : (FrameworkElement)Beside(Text(now, 12.5, _ink, _theme.Number), Apart(Text($"/ {of.Value} PB", 12.5, _ink, "Lantern Out Medium"), left: 4));
            all.Children.Add(Beside(Apart(Bar(c, 178, 3.4)!), Apart(words, left: 9)));
            if (of is not null) rest.Remove(of);
        }
        if (rest.Count > 0)
        {
            var line = Beside();
            foreach (var x in rest) line.Children.Add(Apart(Beside(Text(x.Label, 11, _quiet), Apart(Text(x.Value, 12.5, Mood(x.Mood, _ink), _theme.Number), left: 5)), right: 14));
            all.Children.Add(Apart(line, top: all.Children.Count > 0 ? 13 : 0));
        }
        return Shade(all, 4, 1, 0.7);
    }

    private FrameworkElement Editorial(BoardContent c)
    {
        var title = string.Join(" · ", new[] { c.Title, c.Big, c.Sub }.Where(s => s.Length > 0)).ToUpperInvariant();
        var (first, rest) = (c.Cells.FirstOrDefault(), c.Cells.Skip(1).ToList());
        var body = Beside();
        if (first is not null)
        {
            body.Children.Add(new Rectangle { Width = 2, Fill = _ink, Margin = new Thickness(0, 0, 24, 0) });
            body.Children.Add(Below(Apart(Number(first.Value, 76, Mood(first.Mood, Brush(0)), most: 190), top: 4), Apart(Text(first.Label.Length > 0 ? first.Label is "Streak" ? "CURRENT" : first.Label.ToUpperInvariant() : "", 12, _quiet, track: 1.6, most: 190), top: 22, bottom: 4)));
        }
        if (rest.Count > 0)
        {
            var side = rest.Select((x, i) => (FrameworkElement)Below(Beside(Number(x.Value, rest.Count > 2 ? 22 : 31, Mood(x.Mood, Brush(i + 1))), Apart(Text(Short(x, true), 11, _quiet, track: 1.6, most: 120), left: 18)), i < rest.Count - 1 && rest.Count <= 4 ? Apart(Line(100, 1, 0.2), top: 13) : null)).ToArray();
            body.Children.Add(Apart(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Rows(side, 14) } }, left: 34));
        }
        var all = Below(Text(title, 12.5, _quiet, track: 1.8, most: 380), c.Left is null ? null : Apart(Versus(c)!, top: 16), body.Children.Count > 0 ? Apart(body, top: 20) : null);
        return WithFace(Shade(all, 4, 1, 0.55));
    }

    private FrameworkElement Strip(BoardContent c)
    {
        var row = Beside();
        if (Faces.Get(_face, _theme.Face) is { } face)
            row.Children.Add(new Border { Width = 46, Background = new LinearGradientBrush(Accent, Tone(Accent, -0.35), 90), CornerRadius = new CornerRadius(4, 0, 0, 4), ClipToBounds = true, Child = new Image { Source = face, Height = 38, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center } });
        var (small, big) = c.Big.Length > 0 ? (c.Title, c.Big) : (c.Sub, c.Title);
        if (big.Length > 0) Add(Below(Text(small.ToUpperInvariant(), 7.5, _quiet, _theme.Small, 0.6), small.Length > 0 ? new Border { Height = 7 } : null, Text(big, 13, _ink, _theme.Big, most: 220)));
        if (c.Left is not null) Add(Versus(c)!);
        foreach (var x in c.Cells) Add(Below(Text(x.Label.ToUpperInvariant(), 7.5, _quiet, track: 0.6, most: 120), x.Label.Length > 0 ? new Border { Height = 7 } : null, Number(x.Value, 16, Mood(x.Mood, x.Main ? AccentBrush : _ink))));
        return new Border { Background = _back, BorderBrush = _edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(_theme.Round), Child = row };

        void Add(FrameworkElement e)
        {
            if (row.Children.Count > 0) row.Children.Add(new Rectangle { Width = 1, Fill = Brushes.White, Opacity = 0.1 });
            row.Children.Add(Apart(e, 10, 9, 10, 9));
        }
    }

    private FrameworkElement Monolith(BoardContent c)
    {
        var sides = Versus(c);
        var w = Room(sides, 340, 0);
        var all = new StackPanel { Width = w };
        var (first, rest) = (c.Cells.FirstOrDefault(), c.Cells.Skip(1).ToList());
        var title = c.Big.Length > 0 ? $"{c.Title}: {c.Big}" : c.Title;
        all.Children.Add(Text(title.ToUpperInvariant(), 17, _ink, track: 0.4, most: w));
        if (c.Sub.Length > 0) all.Children.Add(Apart(Text(c.Sub, 11, _quiet), top: 8));
        if (all.Children.Count > 0 && title.Length > 0) all.Children.Add(Apart(new Rectangle { Width = w, Height = 1, Fill = Across((Color.FromArgb(120, 255, 255, 255), 0), (Color.FromArgb(0, 255, 255, 255), 1)) }, top: 11, bottom: 9));
        if (sides is not null) all.Children.Add(Apart(Within(sides, w), bottom: 10));
        if (first is not null)
        {
            var line = new DockPanel();
            if (c.Part is { } part)
            {
                var percent = new Border { BorderBrush = Brush(0), BorderThickness = new Thickness(1.4), Background = See(Colors.Black, 0.35), Padding = new Thickness(8, 5, 8, 5), VerticalAlignment = VerticalAlignment.Bottom, Child = Text($"{part:0%}", 11, Brush(0)) };
                DockPanel.SetDock(percent, Dock.Right);
                line.Children.Add(percent);
            }
            line.Children.Add(Below(Text(first.Label.ToUpperInvariant(), 9.5, _quiet, track: 0.7), Apart(Number(first.Value, 36, Mood(first.Mood, _ink), most: w - 70), top: 9)));
            all.Children.Add(line);
        }
        foreach (var some in rest.Chunk(3))
        {
            all.Children.Add(Apart(Line(w, 1, 0.3), top: 10, bottom: 10));
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Max(2, some.Length), Width = w };
            foreach (var x in some) row.Children.Add(Beside(new Rectangle { Width = 2.6, Fill = Mood(x.Mood, Brush(rest.IndexOf(x) + 1)), Margin = new Thickness(0, 1, 8, 1) }, Below(Text(x.Label.ToUpperInvariant(), 9, _quiet, track: 0.7, most: 95), Apart(Number(x.Value, 20, Mood(x.Mood, _ink), most: 95), top: 8))));
            all.Children.Add(row);
        }
        var bar = new Rectangle { Width = 3.6, Margin = new Thickness(0, 0, 13, 0), Fill = new LinearGradientBrush(new GradientStopCollection([new(At(0), 0), new(At(1), 0.55), new(At(2), 1)]), 90) };
        return Shade(Beside(bar, all), 4, 1, 0.7);
    }

    private FrameworkElement Chisel(BoardContent c)
    {
        const double gap = 6, cut = 7;
        var sides = Versus(c);
        var across = Math.Clamp(c.Cells.Count, 1, c.Cells.Count is 4 ? 4 : 3);
        var cells = c.Cells.Select(x => Below(Text(x.Label.ToUpperInvariant(), 9, _quiet, track: 0.5, most: 130), x.Label.Length > 0 ? new Border { Height = 9 } : null, Number(x.Value, 22, Mood(x.Mood, _ink), most: 170))).ToArray();
        double one = Math.Max(c.Cells.Count == 1 ? 150 : 114, Widest(cells) + 26), w = Math.Max(across * one + (across - 1) * gap, Room(sides, 240, 24));
        one = (w - (across - 1) * gap) / across;
        var all = new StackPanel { Width = w };
        var title = c.Big.Length > 0 ? $"{c.Title}: {c.Big}" : c.Title;
        if (title.Length > 0)
        {
            var words = Below(Text(title.ToUpperInvariant(), 16.5, _ink, _theme.Big, 0.4, w - 24), c.Sub.Length > 0 ? Apart(Text(c.Sub, 11, _quiet, "Lantern Out Medium", most: w - 24), top: 7) : null);
            all.Children.Add(Piece(words, w, c.Sub.Length > 0 ? 44 : 27, null, both: true));
        }
        if (sides is not null) { sides.Margin = new Thickness(); all.Children.Add(Apart(Piece(Centred(Within(sides, w - 24)), w, 52, null), top: gap)); }
        foreach (var some in cells.Index().Chunk(across))
        {
            var row = Beside();
            foreach (var (i, e) in some) row.Children.Add(Apart(Piece(e, one, 50, Mood(c.Cells[i].Mood, Brush(i))), right: i == some[^1].Index ? 0 : gap));
            row.HorizontalAlignment = HorizontalAlignment.Left;
            all.Children.Add(Apart(row, top: all.Children.Count > 0 ? gap : 0));
        }
        return all;

        Grid Piece(FrameworkElement what, double width, double height, Brush? side, bool both = false)
        {
            Point[] p = both ? [new(0, 0), new(width - cut, 0), new(width, cut), new(width, height), new(cut, height), new(0, height - cut)] : [new(0, 0), new(width - cut, 0), new(width, cut), new(width, height), new(0, height)];
            if (what.HorizontalAlignment != HorizontalAlignment.Center) what.Margin = new Thickness(side is null ? 9 : 13, 0, 9, 0);
            return new Grid { Width = width, Height = height, Children = { Cut(width, height, _back!, null, p), new Rectangle { Width = 3.4, Fill = side, HorizontalAlignment = HorizontalAlignment.Left }, what } };
        }
    }

    /// <summary>Several dark cards below and beside each other, as on a page about a player.</summary>
    private FrameworkElement Cards(BoardContent c)
    {
        const double gap = 7;
        var sides = Versus(c);
        var w = Room(sides, 316, 28);
        var ground = Colour("#F2262B30");
        var all = new StackPanel { Width = w };
        var badge = c.Cells.FirstOrDefault(x => x.Label == "Rank");
        var rate = c.Cells.FirstOrDefault(x => x.Label == "Win rate" && c.Part is not null);
        var numbers = c.Cells.Where(x => x != badge && x != rate).ToList();
        var name = c.Big.Length > 0 ? c.Big : c.Title;
        if (name.Length > 0)
        {
            var line = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var mark = badge is not null ? new Border { BorderBrush = Brush(0), BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(1.5), Padding = new Thickness(8, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center, Child = Text(badge.Value.All(char.IsDigit) ? "RANK " + badge.Value : badge.Value.ToUpperInvariant(), 9.5, Brush(0), track: 0.6, most: 90) } : (FrameworkElement)Text(c.Big.Length > 0 ? c.Title.ToUpperInvariant() : "", 9, _quiet, track: 0.8, most: 110);
            DockPanel.SetDock(mark, Dock.Right);
            line.Children.Add(mark);
            line.Children.Add(Below(Text(name, 18, _ink, "Georgia", 0.4, 180, strong: true), c.Sub.Length > 0 ? Apart(Text(c.Sub, 10, _quiet, "Lantern Out Medium", most: 190), top: 9) : null));
            all.Children.Add(new Border { Background = new SolidColorBrush(ground), BorderBrush = Brush(0), BorderThickness = new Thickness(0, 0, 0, 1.4), CornerRadius = new CornerRadius(3, 3, 0, 0), Padding = new Thickness(13, 12, 13, 12), Child = line });
        }
        if (sides is not null) { sides.Margin = new Thickness(); all.Children.Add(Card(Centred(Within(sides, w - 28)), 13, 12)); }
        foreach (var some in numbers.Chunk(4))
        {
            var row = new Grid();
            var share = (w - (some.Length - 1) * gap) / some.Sum(x => x.Main ? 1.7 : 1);
            foreach (var (i, x) in some.Index())
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(x.Main ? 1.7 : 1, GridUnitType.Star) });
                var one = Below(Text(x.Label.ToUpperInvariant(), 8.5, _quiet, track: 0.7, most: x.Main ? 1.7 * share - 34 : share - 18), x.Label.Length > 0 ? new Border { Height = 10 } : null, Number(x.Value, x.Main ? 20 : 17, Mood(x.Mood, x.Main || i == some.Length - 1 ? Brush(0) : _ink), most: 130));
                if (!x.Main) foreach (FrameworkElement e in one.Children) e.HorizontalAlignment = HorizontalAlignment.Center;
                var card = Card(one, x.Main ? 13 : 5, 16);
                card.Margin = new Thickness(0, 0, i == some.Length - 1 ? 0 : gap, 0);
                Grid.SetColumn(card, i);
                row.Children.Add(card);
            }
            all.Children.Add(row);
        }
        if (c.Part is not null || c.Last.Length > 0)
        {
            var more = new StackPanel();
            if (c.Part is { } part) { more.Children.Add(Ends(Text(rate is null ? "PROGRESS" : "WINRATE", 9, _quiet, track: 0.7), Text($"{part:0%}", 12, _ink))); more.Children.Add(Bar(c, height: 3.4)!); }
            if (c.Last.Length > 0)
            {
                var last = Beside();
                foreach (var m in c.Last) last.Children.Add(Apart(Text(m.ToString(), 11.5, m == 'W' ? _good : _bad), left: 7));
                more.Children.Add(Apart(Ends(Text("LAST MATCHES", 8.5, _quiet, track: 0.7), last), top: more.Children.Count > 0 ? 15 : 0));
            }
            all.Children.Add(Card(more, 13, 14));
        }
        for (var i = 1; i < all.Children.Count; i++) ((FrameworkElement)all.Children[i]).Margin = new Thickness(0, gap, 0, 0);
        return all;

        Border Card(UIElement child, double sides, double ends) => new() { Background = new SolidColorBrush(ground), BorderBrush = See(Colors.White, 0.07), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(sides, ends, sides, ends), Child = child };
        static DockPanel Ends(FrameworkElement left, FrameworkElement right) { DockPanel.SetDock(right, Dock.Right); return new DockPanel { LastChildFill = false, Children = { right, left } }; }
    }

    private FrameworkElement Words(BoardContent c)
    {
        var fire = _theme.Moves == "fire";
        var all = Below();
        var title = c.Big.Length > 0 ? $"{c.Title}: {c.Big}" : c.Title;
        if (title.Length > 0) all.Children.Add(Shade(Text(title.ToUpperInvariant(), 13, _quiet, "Segoe UI Black", 0.6), 4, 1));
        if (c.Sub.Length > 0) all.Children.Add(Shade(Apart(Text(c.Sub, 12, _quiet, "Segoe UI Semibold"), top: 8), 4, 1));
        if (Versus(c) is { } sides) all.Children.Add(Shade(Apart(sides, top: 12), 4, 1));
        foreach (var x in c.Cells)
        {
            var words = (x.Label.Length > 0 ? $"{x.Label} : {x.Value}" : x.Value).ToUpperInvariant();
            var size = x.Main ? 34 : 19.0;
            var edge = new SolidColorBrush(Tone(Accent, fire ? 0.25 : -0.72));
            Letters one = fire && x.Main ? new FireLetters { Text = words, Size = size, Font = "Segoe UI Black", Edge = edge, EdgeWidth = 2.2, Most = 460 }
                : new Letters { Text = words, Size = size, Font = "Segoe UI Black", Most = 460, Edge = fire ? Brushes.Black : edge, EdgeWidth = x.Main ? 4.5 : 3, Fill = new LinearGradientBrush(new GradientStopCollection([new(Tone(Accent, 0.55), 0), new(Accent, 0.45), new(Tone(Accent, -0.18), 1)]), 90) };
            all.Children.Add(Apart(one, 3, all.Children.Count > 0 ? 15 : 3, 3, 3));
        }
        foreach (FrameworkElement e in all.Children) e.HorizontalAlignment = HorizontalAlignment.Left;
        return all;
    }

    private FrameworkElement Stacked(BoardContent c)
    {
        var all = Below();
        var alone = c.Title.Length + c.Big.Length == 0;
        foreach (var (words, size) in new[] { (c.Title, 13.0), (c.Big, 26), (c.Sub, 12) })
            if (words.Length > 0) all.Children.Add(Centred(Apart(Text(size > 20 ? words : words.ToUpperInvariant(), size, size > 20 ? _ink : _quiet, size > 20 ? _theme.Big : null, size > 20 ? 0 : 2.4), top: all.Children.Count > 0 ? 11 : 0)));
        if (Versus(c) is { } sides) all.Children.Add(Centred(Apart(sides, top: 14)));
        var row = Beside();
        foreach (var x in c.Cells)
        {
            var words = Text(x.Label.ToUpperInvariant(), alone && x.Main ? 17 : 10.5, _quiet, track: alone && x.Main ? 2.6 : 1.6, most: 220);
            var one = Below(Centred(words), Centred(Apart(Number(x.Value, x.Main ? alone ? 78 : 54 : 30, Mood(x.Mood, _ink)), top: x.Main ? 18 : 12)), x.Main ? Centred(Apart(new Rectangle { Width = 50, Height = 2.6, RadiusX = 1.3, RadiusY = 1.3, Fill = Brush(0) }, top: 18)) : null);
            one.VerticalAlignment = c.Cells.Count(y => y.Main) == c.Cells.Count ? VerticalAlignment.Top : VerticalAlignment.Center;
            row.Children.Add(Apart(one, left: row.Children.Count > 0 ? 26 : 0));
        }
        if (row.Children.Count > 0) all.Children.Add(Centred(Apart(row, top: all.Children.Count > 0 ? 18 : 0)));
        return Shade(all, 5, 1.5, 0.75);
    }

    private StackPanel List(BoardContent c)
    {
        var all = Below(Text(c.Title, c.Big.Length > 0 ? 13 : 17, AccentBrush), c.Big.Length > 0 ? Apart(Text(c.Big, 20, _ink, strong: true), top: 9) : null, c.Sub.Length > 0 ? Apart(Text(c.Sub, 12, _quiet), top: 9) : null);
        if (all.Children.Count > 0 && c.Title.Length > 0) all.Children.Add(new Rectangle { Height = 1, Fill = _quiet, Opacity = 0.6, Margin = new Thickness(0, 11, 0, 3) });
        all.MinWidth = 210;
        foreach (var side in new[] { c.Left, c.Right }.OfType<BoardSide>())
            all.Children.Add(Row(Beside(Logo(side, 22), Text(side.Name, 16, side.Ahead ? AccentBrush : _ink, most: 200), side.Note.Length > 0 ? Apart(Text(side.Note, 11, _quiet, most: 90), left: 9) : null), Text(side.Score, 20, side.Ahead ? AccentBrush : _ink)));
        foreach (var x in c.Cells) all.Children.Add(Row(Text(x.Label, 13.5, _quiet, most: 220), Text(x.Value, x.Main ? 21 : 16, Mood(x.Mood, x.Main ? AccentBrush : _ink), _theme.Number, strong: x.Main, most: 200)));
        if (Bar(c) is { } bar) all.Children.Add(bar);
        return all;

        static DockPanel Row(FrameworkElement left, FrameworkElement right)
        {
            DockPanel.SetDock(right, Dock.Right);
            return new DockPanel { Margin = new Thickness(0, 9, 0, 0), Children = { Apart(right, left: 24), left }, LastChildFill = false };
        }
    }

    /// <summary>Two sides against each other. Both take the same room, so the score stays in the middle whatever the names are.</summary>
    private FrameworkElement? Versus(BoardContent c)
    {
        if (c is not { Left: { } a, Right: { } b }) return null;
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetIsSharedSizeScope(grid, true);
        foreach (var shared in new[] { "side", null, "side" }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = shared });
        var number = _theme.Shape is "comic" or "arrows" ? "Lantern Block" : _theme.Number;
        FrameworkElement score = Beside(Text(a.Score, 26, Brushes.White, number), Apart(Text("-", 20, See(Colors.White, 0.75), "Lantern Out Bold"), 9, 0, 9, 0), Text(b.Score, 26, Brushes.White, number));
        score = _theme.Shape == "list" ? score : new Border { Background = new LinearGradientBrush(Tone(Accent, -0.05), Tone(Accent, -0.35), 0.0), CornerRadius = new CornerRadius(Math.Min(6, _theme.Round)), Padding = new Thickness(14, 9, 14, 9), Child = score };
        Put(Side(a, HorizontalAlignment.Right), 0);
        Put(Apart(score, 14, 0, 14, 0), 1);
        Put(Side(b, HorizontalAlignment.Left), 2);
        return Apart(_back is null ? Shade(grid, 5, 1, 0.7) : grid, bottom: c.Cells.Count > 0 ? 13 : 0);

        void Put(FrameworkElement e, int column) { e.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(e, column); grid.Children.Add(e); }
        StackPanel Side(BoardSide side, HorizontalAlignment to)
        {
            var name = Text(side.Name, 18, side.Ahead ? _ink : See(((SolidColorBrush)_ink).Color, 0.78), _theme.Big, most: 180);
            var note = side.Note.Length > 0 ? Apart(Text(side.Note, 11, _quiet, most: 180), top: 8) : null;
            name.HorizontalAlignment = to;
            if (note is not null) note.HorizontalAlignment = to;
            var (names, logo) = (Below(name, note), Logo(side, 38));
            var all = to == HorizontalAlignment.Right ? Beside(Apart(logo, right: 10), names) : Beside(names, Apart(logo, left: 10));
            all.HorizontalAlignment = to;
            return all;
        }
    }

    private static Image Logo(BoardSide side, double height)
    {
        var picture = side.Picture.Length > 0 && System.IO.File.Exists(side.Picture) ? Faces.Get(side.Picture, height) : null;
        var image = new Image { Source = picture, Height = height, MaxWidth = height * 1.6, Margin = new Thickness(0, 0, 10, 0), Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    // ---------------------------------------------------------------- wheels

    private FrameworkElement WithWheel(BoardContent c, string[] names, string[]? faces)
    {
        var last = c.Cells.Count > 0 ? c.Cells[0] : null;
        _disc = new WheelDisc(Accent, "Lantern Pop Semi");
        _disc.Set(names, last?.Label, faces);
        var hub = new Grid
        {
            Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { Shade(new Ellipse { Fill = new LinearGradientBrush(Colors.White, Colour("#C9CCD2"), 90) }, 9, 1, 0.8), Centred(Text("SPIN", 11, new SolidColorBrush(Colour("#15171C")), "Lantern Pop Heavy", 1)) },
        };
        var pointer = Shade(new Polygon { Points = [new(0, 0), new(18, 0), new(9, 27)], Fill = new LinearGradientBrush(Tone(Accent, 0.25), Tone(Accent, -0.25), 90), Stroke = See(Colors.White, 0.7), StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top }, 5, 1);
        var wheel = new Grid { Width = 2 * WheelDisc.Radius, Height = 2 * WheelDisc.Radius + 12, Children = { _disc, Apart(hub, top: 12), pointer } };

        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = false };
        var count = new Border { Background = See(Accent, 0.22), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 4, 6, 4), Child = Text($"{names.Length}", 9.5, new SolidColorBrush(Tone(Accent, 0.3)), "Lantern Out Bold") };
        DockPanel.SetDock(count, Dock.Right);
        title.Children.Add(count);
        title.Children.Add(Text(c.Title.ToUpperInvariant(), 10.5, Brushes.White, "Lantern Out Bold", 1, 180));
        var side = new StackPanel { Children = { title } };
        if (last is null) side.Children.Add(Apart(Text("Nobody yet", 14, _quiet, "Lantern Out Medium"), top: 8));
        foreach (var (i, x) in c.Cells.Index())
        {
            var picture = faces is null && i > 0 ? null : Faces.Get(Faces.File(x.Label), i == 0 ? 52 : 26);
            var state = x.Value is "-" ? "" : x.Value == "now" ? "Waiting for the result" : x.Value;
            side.Children.Add(new Border
            {
                Background = See(Colors.White, i == 0 ? 0.08 : 0.04), BorderBrush = i == 0 ? See(Accent, 0.6) : See(Colors.White, 0.08), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(9, i == 0 ? 6 : 4, 9, i == 0 ? 6 : 4), Margin = new Thickness(0, 5, 0, 0), MinHeight = i == 0 ? 56 : 30,
                Child = Beside(picture is null ? null : Apart(new Image { Source = picture, Height = i == 0 ? 52 : 26 }, right: 10),
                    Below(Text(x.Label, i == 0 ? 17 : 12, Brushes.White, "Lantern Pop Semi", most: 140), state.Length > 0 ? Apart(Text(state, i == 0 ? 11 : 9.5, new SolidColorBrush(Tone(Accent, 0.2)), "Lantern Out Medium", most: 140), top: i == 0 ? 9 : 6) : null)),
            });
        }
        side.Children.Add(Apart(Text(c.Sub, 10.5, new SolidColorBrush(Colour("#9A9FA8")), "Lantern Out Medium", most: 210), top: 12));
        var panel = new Border { Width = 240, Background = new SolidColorBrush(Colour("#EE101116")), BorderBrush = See(Colors.White, 0.1), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(13, 13, 13, 13), Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = side };
        return Apart(Beside(wheel, panel), 8, 4, 8, 8);
    }
}

/// <summary>The names around a circle, with their pictures while there is room. The one at the top is at the pointer.</summary>
internal sealed class WheelDisc : FrameworkElement
{
    public const double Radius = 165;
    public const int MostFaces = 16;

    private readonly RotateTransform _turn = new();
    private readonly Color _accent;
    private readonly Typeface _face;
    private string[] _names = [];
    private readonly Dictionary<string, string> _files = [];

    public WheelDisc(Color accent, string font)
    {
        (Width, Height, _accent) = (2 * Radius, 2 * Radius, accent);
        VerticalAlignment = VerticalAlignment.Bottom;
        _face = new Typeface(Letters.Family(font), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        (RenderTransform, RenderTransformOrigin) = (_turn, new Point(0.5, 0.5));
        CacheMode = new BitmapCache(1.5);                       // turned as one picture
    }

    /// <param name="at">Who is at the pointer.</param>
    public void Set(IReadOnlyList<string> names, string? at, string[]? faces)
    {
        _names = [.. names];
        if (faces is not null) foreach (var (i, f) in faces.Index()) _files[_names[i]] = f;
        _turn.BeginAnimation(RotateTransform.AngleProperty, null);
        _turn.Angle = To(at);
        InvalidateVisual();
    }

    private double To(string? name) => Array.IndexOf(_names, name) is >= 0 and var i ? -(i + 0.5) * 360 / _names.Length : 0;

    public void Spin(IReadOnlyList<string> names, string to, TimeSpan time)
    {
        var now = _turn.Angle % 360;
        _names = [.. names];
        InvalidateVisual();
        var end = now + 5 * 360 + ((To(to) - now) % 360 + 360) % 360;
        var turn = new DoubleAnimation(now, end, time) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(turn, 40);
        _turn.BeginAnimation(RotateTransform.AngleProperty, turn);
    }

    protected override void OnRender(DrawingContext d)
    {
        const double rim = Radius - 9;
        var middle = new Point(Radius, Radius);
        d.DrawEllipse(new SolidColorBrush(Color.FromRgb(13, 14, 19)), new Pen(new SolidColorBrush(Color.FromRgb(58, 62, 70)), 3), middle, Radius - 2, Radius - 2);
        var count = Math.Max(1, _names.Length);
        var step = 360.0 / count;
        var size = Math.Clamp(step * Math.PI / 180 * Radius * 0.52, 7.2, 13.5);
        Brush[] parts = [new SolidColorBrush(Color.FromRgb(21, 23, 31)), new SolidColorBrush(Color.FromRgb(29, 31, 41)), new SolidColorBrush(Color.FromRgb(37, 40, 52))];
        var (line, arc) = (new Pen(Brushes.Black, 1), new Pen(new SolidColorBrush(_accent), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        for (var i = 0; i < _names.Length; i++)
        {
            // each is drawn as the one at the top, and then turned to its place
            d.PushTransform(new RotateTransform((i + 0.5) * step, Radius, Radius));
            var half = step / 2;
            Geometry part = count == 1 ? new EllipseGeometry(middle, rim, rim) : Wedge(half, rim);
            d.DrawGeometry(parts[i == count - 1 && i % 3 == 0 ? 1 : i % 3], line, part);
            if (_files.TryGetValue(_names[i], out var file) && Faces.Get(file, 118) is { } picture)
            {
                var high = Math.Clamp(2 * rim * Math.Sin(Math.Min(half, 40) * Math.PI / 180) * 1.12, 46, 118);
                var wide = high * picture.PixelWidth / picture.PixelHeight;
                d.PushClip(part);
                d.PushOpacity(0.92);
                d.DrawImage(picture, new Rect(Radius - wide / 2, Radius - rim + 5, wide, high));
                d.Pop();
                d.DrawGeometry(new LinearGradientBrush(new GradientStopCollection([new(Color.FromArgb(70, 0, 0, 0), 0), new(Color.FromArgb(20, 0, 0, 0), 0.5), new(Color.FromArgb(150, 13, 14, 19), 1)]), 90) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, Radius - rim), EndPoint = new Point(0, Radius - rim * 0.45) }, null, part);
                d.Pop();
            }
            if (count > 1) d.DrawGeometry(null, arc, Arc(half * 0.86, rim - 1));
            var name = (_names[i].StartsWith("The ", StringComparison.Ordinal) ? _names[i][4..] : _names[i]).ToUpperInvariant();
            var text = new FormattedText(name, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, size, Brushes.White, 1) { MaxTextWidth = rim - 42, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            // along the radius, read from the middle outwards
            d.PushTransform(new RotateTransform(-90, Radius, Radius));
            var at = new Point(Radius + rim - 9 - text.WidthIncludingTrailingWhitespace, Radius - text.Height / 2);
            var letters = text.BuildGeometry(at);
            d.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 2.4) { LineJoin = PenLineJoin.Round }, letters);
            d.DrawText(text, at);
            d.Pop();
            d.Pop();
        }

        Point Rim(double angle, double r) => new(Radius + r * Math.Sin(angle * Math.PI / 180), Radius - r * Math.Cos(angle * Math.PI / 180));
        StreamGeometry Wedge(double half, double r)
        {
            var g = new StreamGeometry();
            using var o = g.Open();
            o.BeginFigure(middle, true, true);
            o.LineTo(Rim(-half, r), true, false);
            o.ArcTo(Rim(half, r), new Size(r, r), 0, half > 90, SweepDirection.Clockwise, true, false);
            return g;
        }
        StreamGeometry Arc(double half, double r)
        {
            var g = new StreamGeometry();
            using var o = g.Open();
            o.BeginFigure(Rim(-half, r), false, false);
            o.ArcTo(Rim(half, r), new Size(r, r), 0, half > 90, SweepDirection.Clockwise, true, false);
            return g;
        }
    }
}

/// <summary>A crosshair, drawn in whole pixels of the screen.</summary>
internal sealed class CrossView : FrameworkElement
{
    private Crosshair _cross = new();

    /// <summary>Bigger than it is, for the page.</summary>
    public double Zoom { get; init; } = 1;

    /// <summary>How many pixels it needs in each direction; always an even number, so that the middle is between two.</summary>
    public static int Pixels(Crosshair c) => 2 * (Math.Max(c.Gap + c.Length, c.Dot) + c.Thick + 3);

    public void Set(Crosshair cross) { _cross = cross; InvalidateVisual(); }

    protected override void OnRender(DrawingContext d)
    {
        var c = _cross;
        var scale = Zoom / VisualTreeHelper.GetDpi(this).DpiScaleX;
        d.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        d.PushTransform(new ScaleTransform(scale, scale));
        var colour = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.Colour));
        var dark = new SolidColorBrush(Color.FromArgb(210, 0, 0, 0));
        double far = c.Gap + c.Length, half = c.Thick / 2;      // a whole number: an odd line leans to one side by a pixel instead of being blurred
        Rect[] arms = c.Length == 0 || c.Circle ? [] : [new(c.Gap, -half, c.Length, c.Thick), new(-far, -half, c.Length, c.Thick), new(-half, c.Gap, c.Thick, c.Length), new(-half, -far, c.Thick, c.Length)];
        if (c.Edge) foreach (var a in arms) d.DrawRectangle(dark, null, Rect.Inflate(a, 1, 1));
        if (c.Circle)
        {
            if (c.Edge) d.DrawEllipse(null, new Pen(dark, c.Thick + 2), new Point(), far, far);
            d.DrawEllipse(null, new Pen(colour, c.Thick), new Point(), far, far);
        }
        if (c.Edge && c.Dot > 0) d.DrawEllipse(dark, null, new Point(), c.Dot / 2.0 + 1, c.Dot / 2.0 + 1);
        foreach (var a in arms) d.DrawRectangle(colour, null, a);
        if (c.Dot > 0) d.DrawEllipse(colour, null, new Point(), c.Dot / 2.0, c.Dot / 2.0);
        d.Pop();
        d.Pop();
    }
}
