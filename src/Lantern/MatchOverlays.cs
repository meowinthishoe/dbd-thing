using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Lantern;

/// <summary>A place for one line of text that changes often.</summary>
internal sealed class Line : Decorator
{
    private string _shown = "";

    public string Font { get; init; } = "Segoe UI Semibold";
    public double Size { get; init; } = 14;
    public double Most { get; init; } = 200;
    public double Track { get; init; }
    public bool Clock { get; init; }
    public bool Capitals { get; init; }
    /// <summary>A light of the same colour around it.</summary>
    public double Glow { get; init; }

    public Line() => VerticalAlignment = VerticalAlignment.Center;

    public void Set(string text, Color colour)
    {
        if (Capitals) text = text.ToUpperInvariant();
        if (_shown == text + colour) return;
        _shown = text + colour;
        var brush = new SolidColorBrush(colour);
        Child = new Letters { Text = text, Fill = brush, Font = Font, Size = Size, Most = Most, Track = Track, Even = Clock, Wide = Font == "Lantern Block" ? 1.34 : 1, HorizontalAlignment = HorizontalAlignment };
        Effect = Glow > 0 ? new DropShadowEffect { Color = colour, ShadowDepth = 0, BlurRadius = Glow, Opacity = 0.8, RenderingBias = RenderingBias.Performance } : null;
    }
}

/// <summary>The two clocks of a 1v1 with the score between them, in one of several looks. Drawn on the 1v1 page and over the game.</summary>
internal sealed class DuelBoard : Viewbox
{
    private static readonly Color Pink = Hex("#E8559F"), Purple = Hex("#7A5CC0"), Green = Hex("#3BE24A"), Amber = Hex("#F2A33A"), Good = Hex("#5CD68A"), Bad = Hex("#FF5A52"), Grey = Hex("#9A9DA3");

    private string _made = "";
    private Color _accent;
    private readonly Line[] _names = new Line[2], _times = new Line[2];
    private Line? _score, _scoreB;
    private Action<int, bool, double> _mark = (_, _, _) => { };
    private Color _idle, _name = Colors.White;

    public DuelBoard() => Stretch = Stretch.Uniform;

    private static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);
    private static SolidColorBrush See(Color c, double part) => new(c with { A = (byte)(255 * part) });

    /// <summary>How wide and how high each look is.</summary>
    private static (double Wide, double Tall) Room(string look) => look switch { "Classic" => (360, 82), "Glass" => (346, 84), "Circles" => (346, 118), "Nostalgia" => (337, 52), "Arcade" => (360, 98), "Strip" => (352, 28), "Slate" => (352, 68), _ => (424, 64) };
    public static double Aspect(string look) => Room(look).Wide / Room(look).Tall;
    /// <summary>In percent of the game's height, so that the letters are about equally large in every look, but never down to where the timers are.</summary>
    public static double HeightOf(string look, int size) => Math.Min(16, size * Room(look).Tall / 82);

    /// <param name="names">Of all players; the board shows the two who play.</param>
    public void Show(Duel duel, IReadOnlyList<string> names, string look, string colour)
    {
        if (_made != look + colour) { _made = look + colour; Make(look, colour); }
        for (var p = 0; p < 2; p++)
        {
            var name = Duel.Name(names[duel.On(p)], duel.On(p));
            var turn = !duel.Finished && duel.Turn == p;
            _names[p]?.Set(duel.Winner == p ? name + " wins" : name, duel.Winner == p ? Good : look == "Lantern" ? turn ? Amber : Colors.LightGray : _name);
            var counting = duel.Count > 0 && duel.Turn == p;
            var time = Duel.Text(duel.Time(p));
            _times[p].Set(counting ? duel.Count.ToString() : look != "Lantern" && time.StartsWith("0:", StringComparison.Ordinal) ? time[2..] : time,
                counting ? Amber : duel.Ahead(p) ? Good : duel.Missing(p) is { } missing && missing <= Duel.Near ? missing <= Duel.VeryNear ? Bad : Hex("#FFC04A")
                : look == "Nostalgia" ? p == 0 ? Hex("#5CC8FF") : Hex("#3CF04A") : duel.Done(p) || duel.Running && duel.Turn == p ? Colors.White : _idle);
            // around once for a minute; for the second player around once for the time to beat
            var beat = duel.Turn == 1 && p == 1 && duel.Done(0) ? duel.Time(0).TotalSeconds : 60;
            _mark(p, turn, beat <= 0 ? 1 : p == 1 && duel.Done(0) ? Math.Min(1, duel.Time(p).TotalSeconds / beat) : duel.Time(p).TotalSeconds % 60 / 60);
        }
        if (_scoreB is null) _score?.Set(look switch { "Lantern" => $"{duel.Score(0)} : {duel.Score(1)}", "Arcade" => $"{duel.Score(0)}-{duel.Score(1)}", _ => $"{duel.Score(0)} - {duel.Score(1)}" }, look == "Arcade" ? Hex("#FFD90F") : Colors.White);
        else { _score!.Set(duel.Score(0).ToString(), Colors.White); _scoreB.Set(duel.Score(1).ToString(), Colors.White); }
    }

    private void Make(string look, string colour)
    {
        _accent = colour.Length > 0 ? Hex(colour) : look switch { "Strip" => Purple, "Slate" => Green, _ => Pink };
        (_score, _scoreB, _mark, _idle, _name) = (null, null, (_, _, _) => { }, Grey, Colors.White);
        (_names[0], _names[1]) = (null!, null!);
        var (w, h) = Room(look);
        Child = new Grid { Width = w, Height = h, Children = { look switch { "Classic" => Classic(), "Glass" => Glass(), "Circles" => Circles(), "Nostalgia" => Nostalgia(), "Arcade" => Arcade(), "Strip" => Strip(), "Slate" => Slate(), _ => Plain() } } };
    }

    private static T Middle<T>(T e) where T : FrameworkElement { (e.HorizontalAlignment, e.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center); return e; }
    private static Line Title(double size, double most, string font = "Lantern Pop Semi", bool capitals = true) => Middle(new Line { Font = font, Size = size, Most = most, Capitals = capitals });
    private static Line Time(double size, double glow = 0) => Middle(new Line { Font = "Lantern Block", Size = size, Clock = true, Glow = glow, Track = 1.2 });

    /// <summary>Things beside each other, each as wide as said.</summary>
    private static Grid Row(double height, params (double Width, FrameworkElement What)[] all)
    {
        var g = new Grid { Height = height };
        foreach (var (i, (width, what)) in all.Index()) { g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) }); Grid.SetColumn(what, i); g.Children.Add(what); }
        return g;
    }

    private Border Plain()
    {
        const double side = 170, middle = 84;
        foreach (var p in new[] { 0, 1 }) (_names[p], _times[p]) = (Title(15, side - 14, "Segoe UI Semibold", capitals: false), Middle(new Line { Size = 30, Clock = true }));
        _score = Middle(new Line { Size = 24 });
        StackPanel Player(int p) { _times[p].Margin = new Thickness(0, 11, 0, 0); return new() { VerticalAlignment = VerticalAlignment.Center, Children = { _names[p], _times[p] } }; }
        return new Border { Background = See(Hex("#101216"), 0.8), CornerRadius = new CornerRadius(8), Child = Row(64, (side, Player(0)), (middle, _score), (side, Player(1))) };
    }

    private StackPanel Classic()
    {
        const double side = 146, middle = 68;
        var lines = new Rectangle[2];
        Grid Bar(int p)
        {
            _names[p] = Title(14, side - 14);
            return new Grid { Background = new LinearGradientBrush(p == 0 ? Hex("#F2303030") : Hex("#F24C4C4C"), p == 0 ? Hex("#F24C4C4C") : Hex("#F2303030"), 0.0), Children = { _names[p] } };
        }
        _score = Middle(new Line { Font = "Lantern Pop Semi", Size = 15.5 });
        var top = Row(34, (side, Bar(0)), (middle, new Grid { Background = new LinearGradientBrush(Dark(_accent, 0.72), Light(_accent, 0.18), 0.0), Children = { _score } }), (side, Bar(1)));
        Grid Below(int p)
        {
            _times[p] = Time(21, 3);
            lines[p] = new Rectangle { Height = 2, Fill = new LinearGradientBrush(Dark(_accent, 0.55), _accent, 0.0), VerticalAlignment = VerticalAlignment.Bottom, Effect = Soft() };
            return new Grid { Children = { _times[p], lines[p] } };
        }
        _idle = Hex("#E8E8E8");
        _mark = (p, turn, _) => lines[p].Visibility = turn ? Visibility.Visible : Visibility.Hidden;
        return new StackPanel { Children = { top, new Rectangle { Height = 1, Fill = See(Colors.White, 0.55) }, Row(46, (side, Below(0)), (middle, new Border()), (side, Below(1))) } };
    }

    private static DropShadowEffect Soft() => new() { BlurRadius = 5, ShadowDepth = 1, Direction = 270, Opacity = 0.7, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
    private static Color Dark(Color c, double part) => Color.FromRgb((byte)(c.R * part), (byte)(c.G * part), (byte)(c.B * part));
    private static Color Light(Color c, double by) => Color.FromRgb((byte)(c.R + (255 - c.R) * by), (byte)(c.G + (255 - c.G) * by), (byte)(c.B + (255 - c.B) * by));

    private Border Glass()
    {
        const double side = 125, middle = 73;
        foreach (var p in new[] { 0, 1 }) _names[p] = Title(13.5, side - 12);
        _score = Middle(new Line { Font = "Lantern Pop Semi", Size = 13.5 });
        var top = new Border { Background = See(Colors.White, 0.1), CornerRadius = new CornerRadius(5), Child = Row(31, (side + 1, _names[0]), (middle, new Border { Background = See(_accent, 0.42), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 4.5, 0, 4.5), Child = _score }), (side + 1, _names[1])) };
        var boxes = new Border[2];
        foreach (var p in new[] { 0, 1 }) boxes[p] = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.4), Margin = new Thickness(p == 0 ? 0 : 4, 0, p == 0 ? 4 : 0, 0), Child = _times[p] = Time(20) };
        _mark = (p, turn, _) => { boxes[p].Background = turn ? See(_accent, 0.3) : See(Colors.White, 0.1); boxes[p].BorderBrush = turn ? new SolidColorBrush(_accent) : Brushes.Transparent; };
        _idle = Hex("#DADADA");
        return new Border { Background = See(Hex("#22262B"), 0.5), BorderBrush = See(Colors.White, 0.35), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Child = new StackPanel { Children = { top, new Border { Height = 5 }, Row(31, (162, boxes[0]), (162, boxes[1])) } } };
    }

    private Border Circles()
    {
        const double side = 162, middle = 20, r = 39;
        var rings = new Path[2];
        StackPanel Player(int p)
        {
            _names[p] = Title(13, side - 10);
            rings[p] = new Path { Stroke = new LinearGradientBrush(_accent, Dark(_accent, 0.62), 0.0), StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var ring = new Grid { Width = 2 * r + 6, Height = 2 * r + 6, Children = { new Ellipse { Width = 2 * r + 4, Height = 2 * r + 4, Stroke = See(Colors.White, 0.12), StrokeThickness = 4 }, rings[p], (_times[p] = Time(15.5)) } };
            return new() { VerticalAlignment = VerticalAlignment.Center, Children = { _names[p], new Border { Height = 5 }, ring } };
        }
        _score = Middle(new Line { Font = "Lantern Pop Heavy", Size = 17, Track = 1.5, Glow = 0, Most = 70 });
        _score.Margin = new Thickness(-30, 20, -30, 0);
        _score.Effect = new DropShadowEffect { Color = _accent, ShadowDepth = 0, BlurRadius = 9, Opacity = 1 };
        _idle = Hex("#E8E8E8");
        _mark = (p, turn, part) => rings[p].Data = Arc(new Point(r + 3, r + 3), r, turn ? part : 0);
        return new Border { Background = See(Hex("#1B201E"), 0.88), CornerRadius = new CornerRadius(12), Child = Row(118, (side, Player(0)), (middle, _score), (side, Player(1))) };
    }

    /// <summary>Clockwise from the top.</summary>
    internal static Geometry Arc(Point middle, double r, double part)
    {
        var a = Math.Clamp(part, 0.0005, 0.9995) * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var o = g.Open())
        {
            o.BeginFigure(new Point(middle.X, middle.Y - r), false, false);
            o.ArcTo(new Point(middle.X + r * Math.Sin(a), middle.Y - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private Grid Nostalgia()
    {
        foreach (var p in new[] { 0, 1 }) _times[p] = Time(33, 7);
        var both = Row(52, (168.5, _times[0]), (168.5, _times[1]));
        both.Background = Brushes.Black;
        return both;
    }

    private Border Arcade()
    {
        Line Pixel(double size, double most) => Middle(new Line { Font = "Lantern Pixel", Size = size, Most = most, Capitals = true });
        foreach (var p in new[] { 0, 1 }) _names[p] = Pixel(9.5, 104);
        _name = Light(_accent, 0.12);
        _score = Pixel(10.5, 56);
        var (one, two) = (Pixel(9.5, 30), Pixel(9.5, 30));
        one.Set("P1", Hex("#FFD90F"));
        two.Set("P2", Hex("#FFD90F"));
        var top = new Border { Background = See(Colors.Black, 0.55), BorderBrush = See(_accent, 0.18), BorderThickness = new Thickness(1), Child = Row(25, (30, one), (110, _names[0]), (54, _score), (110, _names[1]), (30, two)) };
        var boxes = new Border[2];
        foreach (var p in new[] { 0, 1 }) boxes[p] = new Border { Background = Brushes.Black, BorderThickness = new Thickness(1.3), Margin = new Thickness(p == 0 ? 0 : 4, 0, p == 0 ? 4 : 0, 0), Child = _times[p] = Time(21, 4) };
        _mark = (p, turn, _) => { boxes[p].BorderBrush = turn ? new SolidColorBrush(_accent) : See(Colors.White, 0.12); boxes[p].Opacity = turn ? 1 : 0.75; };
        _idle = Hex("#3E7C96");
        return new Border
        {
            BorderBrush = See(Dark(_accent, 0.35), 1), BorderThickness = new Thickness(3), Background = See(Hex("#120810"), 0.95),
            Child = new Border { BorderBrush = new SolidColorBrush(_accent), BorderThickness = new Thickness(2.2), Effect = null, Padding = new Thickness(7, 6, 7, 6), Child = new StackPanel { Children = { top, new Border { Height = 5 }, Row(41, (167, boxes[0]), (167, boxes[1])) } } },
        };
    }

    private Border Strip()
    {
        foreach (var p in new[] { 0, 1 })
        {
            _names[p] = new Line { Font = "Lantern Pop Medium", Size = 9.5, Most = 82, Capitals = true, HorizontalAlignment = p == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
            _times[p] = new Line { Font = "Lantern Block", Size = 14.5, Clock = true, Track = 1, HorizontalAlignment = p == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        }
        _score = Middle(new Line { Font = "Lantern Pop Semi", Size = 10.5, Most = 32 });
        var lines = new Rectangle[2];
        Grid Player(int p) => new() { Margin = new Thickness(p == 0 ? 10 : 8, 0, p == 0 ? 8 : 10, 0), Children = { _names[p], _times[p], (lines[p] = new Rectangle { Height = 1.4, Fill = new SolidColorBrush(Green), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-4, 0, -4, 0) }) } };
        _mark = (p, turn, _) => lines[p].Visibility = turn ? Visibility.Visible : Visibility.Hidden;
        return new Border { Background = See(Hex("#15181B"), 0.96), CornerRadius = new CornerRadius(4), Child = Row(28, (158, Player(0)), (36, new Border { Background = See(_accent, 0.5), BorderBrush = See(_accent, 0.8), BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 5, 0, 5), Child = _score }), (158, Player(1))) };
    }

    private StackPanel Slate()
    {
        var bars = new Rectangle[2];
        Grid Player(int p)
        {
            _names[p] = new Line { Font = "Lantern Pop Medium", Size = 13, Most = 160, Capitals = true, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0) };
            _times[p] = new Line { Font = "Lantern Block", Size = 21, Clock = true, Track = 1.6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 13, 0) };
            var score = Middle(new Line { Font = "Lantern Pop Semi", Size = 15 });
            if (p == 0) _score = score; else _scoreB = score;
            bars[p] = new Rectangle { Fill = new SolidColorBrush(_accent) };
            var row = Row(33.5, (3, bars[p]), (152, _names[p]), (163, _times[p]), (34, new Grid { Background = See(Hex("#2B3036"), 0.97), Children = { score } }));
            row.Background = new LinearGradientBrush(Hex("#F7101518"), Hex("#F71A1F27"), 0.0);
            return row;
        }
        _mark = (p, turn, _) => bars[p].Visibility = turn ? Visibility.Visible : Visibility.Hidden;
        return new StackPanel { Children = { Player(0), new Rectangle { Height = 1, Fill = See(Hex("#3A4048"), 0.9) }, Player(1) } };
    }
}

/// <summary>The countdowns that run. The free places stay empty, so that none of them jumps.</summary>
internal sealed class TimersOverlay : OverlayWindow
{
    private static readonly Color[] Colours = [.. new[] { "#D94BFF", "#FF8433", "#5D7BFF", "#FF4D57", "#35D6C0", "#FFD23E" }.Select(c => (Color)ColorConverter.ConvertFromString(c))];
    private static readonly Color Late = (Color)ColorConverter.ConvertFromString("#FF2B2B");

    private readonly Grid _all = new();
    private readonly ITimerPlace[] _places = new ITimerPlace[Timers.Rows];
    private string _made = "";

    /// <summary>One countdown on the screen.</summary>
    private interface ITimerPlace
    {
        FrameworkElement Box { get; }
        void Set(string name, TimeSpan left, double part, Color colour);
    }

    public TimersOverlay()
    {
        Title = "Lantern timers";
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = _all };
    }

    /// <summary>How many beside each other, and how large each is.</summary>
    private static (int Across, double Wide, double Tall) Room(string look, int rows) => look switch { "Icons" => (rows > 3 ? 3 : rows, 92, 112), "Numbers" => (rows > 3 ? 3 : rows, 92, 56), "Bars" => (rows > 3 ? 2 : 1, 232, 72), _ => (1, 190, 40) };
    private static int Lines(string look, int rows) => (rows + Room(look, rows).Across - 1) / Room(look, rows).Across;
    public static double Aspect(string look, int rows) { var (across, wide, tall) = Room(look, rows); return across * wide / (Lines(look, rows) * tall); }
    /// <summary>In lines as high as those of the list.</summary>
    public static double HeightOf(string look, int rows) => Lines(look, rows) * Room(look, rows).Tall / 40;

    /// <param name="all">Also those that do not run, to try size and place.</param>
    public void Show(Timers timers, IReadOnlyList<TimerSetup> setup, bool right, bool all, string look)
    {
        var rows = timers.InRows(setup.Count);
        if (_made != look + rows.Count) { _made = look + rows.Count; Make(look, rows.Count); }
        ((Viewbox)Content).HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        for (var row = 0; row < rows.Count; row++)
        {
            var timer = rows[row] ?? (all && !rows.Contains(row) ? row : null);
            var left = timer is not { } i ? null : timers.Left(i) ?? (all ? TimeSpan.FromSeconds(setup[i].Seconds) : null);
            _places[row].Box.Visibility = left is null ? Visibility.Hidden : Visibility.Visible;
            if (left is { } t) _places[row].Set(TimerName(setup[timer!.Value], timer.Value), t, Math.Clamp(t.TotalSeconds / Math.Max(1, setup[timer.Value].Seconds), 0, 1), Colours[timer.Value % Colours.Length]);
        }
    }

    private void Make(string look, int rows)
    {
        _all.Children.Clear();
        _all.ColumnDefinitions.Clear();
        _all.RowDefinitions.Clear();
        var (across, wide, tall) = Room(look, rows);
        for (var i = 0; i < across; i++) _all.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wide) });
        for (var i = 0; i < Lines(look, rows); i++) _all.RowDefinitions.Add(new RowDefinition { Height = new GridLength(tall) });
        for (var i = 0; i < rows; i++)
        {
            _places[i] = look switch { "Icons" => new IconPlace(), "Numbers" => new NumberPlace(), "Bars" => new BarPlace(), _ => new ListPlace() };
            Grid.SetColumn(_places[i].Box, i % across);
            Grid.SetRow(_places[i].Box, i / across);
            _all.Children.Add(_places[i].Box);
        }
    }

    public static string TimerName(TimerSetup t, int i) => t.Name.Length > 0 ? t.Name : $"Timer {i + 1}";

    private static SolidColorBrush See(Color c, double part) => new(c with { A = (byte)(255 * part) });

    /// <summary>The picture of a perk or of the game, when there is one.</summary>
    private static ImageSource? Sign(string name, double height) => Faces.Get(Faces.File(GamePictures.Of(name) is null ? "" : name), height);

    private sealed class ListPlace : ITimerPlace
    {
        private readonly Line _name = new() { Size = 15, Most = 116 }, _left = new() { Size = 23, Clock = true, HorizontalAlignment = HorizontalAlignment.Right };
        public FrameworkElement Box { get; }
        public ListPlace() => Box = new Border { Height = 36, Margin = new Thickness(0, 0, 0, 4), Background = See(Color.FromRgb(16, 18, 22), 0.8), CornerRadius = new CornerRadius(6), Child = new Grid { Margin = new Thickness(10, 0, 10, 0), Children = { Put(_name), _left } } };
        private static Line Put(Line l) { l.HorizontalAlignment = HorizontalAlignment.Left; return l; }
        public void Set(string name, TimeSpan left, double part, Color colour)
        {
            _name.Set(name, Colors.LightGray);
            _left.Set(Timers.Text(left), left == TimeSpan.Zero ? Look.Good.Color : left.TotalSeconds <= 5 ? Look.Amber.Color : Colors.White);
        }
    }

    /// <summary>The sign of the perk, over which the time that is left runs around, and the seconds below it.</summary>
    private sealed class IconPlace : ITimerPlace
    {
        private const double Size = 80, Half = Size / 2;
        private static readonly Geometry Diamond = Shape(Half), Inner = Shape(Half - 5);
        private readonly Grid _frame = new() { Width = Size, Height = Size, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Path _sweep = new();
        private readonly Line _left = new() { Font = "Lantern Pop Heavy", Size = 23, Glow = 7, Clock = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        private string _made = "";
        private bool _perk;
        public FrameworkElement Box { get; }
        public IconPlace() { _left.Margin = new Thickness(0, 0, 0, 9); Box = new Grid { Children = { _frame, _left } }; }

        private static StreamGeometry Shape(double r)
        {
            var g = new StreamGeometry();
            using (var o = g.Open()) { o.BeginFigure(new Point(Half, Half - r), true, true); o.PolyLineTo([new(Half + r, Half), new(Half, Half + r), new(Half - r, Half)], true, true); }
            g.Freeze();
            return g;
        }

        public void Set(string name, TimeSpan left, double part, Color colour)
        {
            var file = Faces.File(GamePictures.Of(name) is null ? "" : name);
            if (_made != name + file) { _made = name + file; Make(name, file); }
            var late = left.TotalSeconds <= 5;
            if (_perk)
            {
                _sweep.Data = Wedge(part);
                (_sweep.Fill, _sweep.Clip) = (See(late ? Late : colour, 0.52), Diamond);
            }
            else (_sweep.Data, _sweep.Stroke, _sweep.StrokeThickness) = (DuelBoard.Arc(new Point(Half, Half), Half - 4, part), new SolidColorBrush(late ? Late : Color.FromRgb(240, 240, 238)), 4.5);
            _left.Set(Timers.Text(left), left == TimeSpan.Zero ? Look.Good.Color : late ? Late : _perk ? colour : Colors.White);
        }

        private void Make(string name, string file)
        {
            _perk = GamePictures.IsPerk(name);
            _frame.Children.Clear();
            (_sweep.Clip, _sweep.Fill, _sweep.Stroke) = (null, null, null);
            if (_perk)
            {
                _frame.Children.Add(new Path { Data = Diamond, Fill = new SolidColorBrush(Color.FromRgb(16, 14, 19)), Stroke = new SolidColorBrush(Color.FromRgb(16, 14, 19)), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
                _frame.Children.Add(new Path { Data = Inner, Fill = new RadialGradientBrush(Color.FromRgb(123, 52, 160), Color.FromRgb(38, 12, 66)) { RadiusX = 0.62, RadiusY = 0.62, GradientOrigin = new Point(0.45, 0.62) } });
            }
            else
            {
                _frame.Children.Add(new Ellipse { Margin = new Thickness(7), Fill = new RadialGradientBrush(new GradientStopCollection([new(Color.FromArgb(250, 8, 10, 11), 0.55), new(Color.FromArgb(90, 8, 10, 11), 1)])) });
                _frame.Children.Add(new Ellipse { Margin = new Thickness(1.7), Stroke = See(Colors.White, 0.18), StrokeThickness = 4.5 });
            }
            if (Faces.Get(file, _perk ? Size : 50) is { } sign) _frame.Children.Add(new Image { Source = sign, Width = _perk ? Size - 8 : 50, Height = _perk ? Size - 8 : 50 });
            else
            {
                // no picture: its name, in as many lines as it has words
                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                foreach (var word in name.ToUpperInvariant().Split(' ', 3)) words.Children.Add(new Letters { Text = word, Font = "Lantern Pop Semi", Size = 11, Most = 54, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2.5, 0, 2.5) });
                _frame.Children.Add(words);
            }
            _frame.Children.Add(_sweep);
        }

        /// <summary>A part of a disc, clockwise from the top. It is cut to the shape of the frame.</summary>
        private static StreamGeometry Wedge(double part)
        {
            var a = Math.Clamp(part, 0, 0.9995) * 2 * Math.PI;
            var g = new StreamGeometry();
            using (var o = g.Open())
            {
                o.BeginFigure(new Point(Half, Half), true, true);
                o.LineTo(new Point(Half, Half - Size), false, false);
                o.ArcTo(new Point(Half + Size * Math.Sin(a), Half - Size * Math.Cos(a)), new Size(Size, Size), 0, a > Math.PI, SweepDirection.Clockwise, false, false);
            }
            g.Freeze();
            return g;
        }
    }

    private sealed class NumberPlace : ITimerPlace
    {
        private readonly Line _left = new() { Font = "Lantern Pop Heavy", Size = 36, Most = 84, HorizontalAlignment = HorizontalAlignment.Center }, _name = new() { Font = "Lantern Pop Semi", Size = 9, Most = 84, HorizontalAlignment = HorizontalAlignment.Center };
        public FrameworkElement Box { get; }
        public NumberPlace() { _name.Margin = new Thickness(0, 8, 0, 0); Box = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _left, _name }, Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Direction = 270, Opacity = 0.8, RenderingBias = RenderingBias.Performance } }; }
        public void Set(string name, TimeSpan left, double part, Color colour)
        {
            var text = Timers.Text(left);
            _left.Set(text.Contains(':') ? text : text + "s", left == TimeSpan.Zero ? Look.Good.Color : left.TotalSeconds <= 5 ? Late : Mix(colour));
            _name.Set(name, Colors.White);
        }
        private static Color Mix(Color c) => Color.FromRgb((byte)((c.R + 255) / 2), (byte)((c.G + 255) / 2), (byte)((c.B + 255) / 2));
    }

    /// <summary>Sign, name, seconds and a bar that runs empty; red at the end.</summary>
    private sealed class BarPlace : ITimerPlace
    {
        private readonly Line _name = new() { Font = "Lantern Pop Heavy", Size = 11, Track = 1.1, Most = 96, Capitals = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
            _left = new() { Font = "Lantern Pop Heavy", Size = 21, Most = 62, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top },
            _note = new() { Font = "Lantern Pop Heavy", Size = 7.5, Track = 0.9, Capitals = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        private readonly Border _box = new() { Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) }, _sign = new() { Width = 48, Height = 48, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1) };
        private readonly Rectangle _bar = new() { Height = 9, RadiusX = 1.5, RadiusY = 1.5, HorizontalAlignment = HorizontalAlignment.Left };
        private const double Long = 144;
        private string _made = "";
        public FrameworkElement Box => _box;

        public BarPlace()
        {
            _name.Margin = new Thickness(0, 5, 0, 0);
            var right = new Grid { Width = Long, Margin = new Thickness(9, 8, 0, 8), Children = { _name, _left, new Border { Height = 10, Background = See(Colors.Black, 0.9), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = _bar }, _note } };
            _box.Child = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 7, 0), Children = { _sign, right } };
        }

        public void Set(string name, TimeSpan left, double part, Color colour)
        {
            var late = left.TotalSeconds <= 5;
            if (late) colour = Late;
            var look = $"{name}{colour}{Faces.File(GamePictures.Of(name) is null ? "" : name)}";
            if (_made != look)
            {
                _made = look;
                _box.Background = new LinearGradientBrush(Deep(colour, 0.16), Color.FromArgb(240, 15, 14, 18), 20);
                _box.BorderBrush = See(colour, 0.6);
                _sign.Background = new RadialGradientBrush(Deep(colour, 0.3), Color.FromRgb(8, 7, 9));
                _sign.BorderBrush = See(colour, 0.45);
                _bar.Fill = new LinearGradientBrush(Deep(colour, 0.75), Color.FromRgb((byte)((colour.R * 3 + 255) / 4), (byte)((colour.G * 3 + 255) / 4), (byte)((colour.B * 3 + 255) / 4)), 0.0);
                _sign.Child = Sign(name, 42) is { } sign ? new Image { Source = sign, Width = 42, Height = 42 } : new Letters { Text = name[..1].ToUpperInvariant(), Font = "Lantern Pop Heavy", Size = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                _note.Set(late ? "Last call" : "", colour);
            }
            _name.Set(name, Color.FromRgb((byte)((colour.R + 3 * 235) / 4), (byte)((colour.G + 3 * 235) / 4), (byte)((colour.B + 3 * 235) / 4)));
            var text = Timers.Text(left);
            _left.Set(text.Contains(':') ? text : text + "s", left == TimeSpan.Zero ? Look.Good.Color : late ? Late : Colors.White);
            _bar.Width = Long * part;
        }

        private static Color Deep(Color c, double part) => Color.FromArgb(240, (byte)(12 + c.R * part * 0.95), (byte)(11 + c.G * part * 0.95), (byte)(14 + c.B * part * 0.94));
    }
}
