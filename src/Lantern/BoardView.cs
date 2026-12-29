using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Lantern;

/// <summary>Draws one board in one of the themes: over the game, and small on the Overlays page.</summary>
internal sealed class BoardView : Border
{
    /// <summary>So long a wheel turns.</summary>
    public static readonly TimeSpan Turning = TimeSpan.FromSeconds(4.5);

    private readonly Dictionary<string, BitmapSource?> _logos = [];
    private string _shown = "", _dressed = "";
    private BoardTheme _theme = BoardTheme.All[0];
    private Brush _ink = Brushes.White, _quiet = Brushes.Gray, _accent = Look.Amber, _good = Look.Good, _bad = Look.Bad;
    private Brush? _back, _edge;
    private WheelDisc? _disc;
    private DispatcherTimer? _turning;
    private Action? _next;                                      // waits until the wheel stands still

    public void Show(BoardKind kind, BoardData data, BoardFrame frame, DateTime now)
    {
        if (_turning is not null) { _next = () => Show(kind, data, frame, DateTime.Now); return; }
        var content = BoardContent.Of(kind, data, now);
        var wheel = kind switch { BoardKind.KillerWheel => OnWheel(data.KillersNow, data.KillerPool), BoardKind.SurvivorWheel => OnWheel(data.SurvivorWheel, data.SurvivorNames), _ => null };
        var key = JsonSerializer.Serialize(new { kind, content, frame.Theme, frame.Colour, wheel });
        if (key == _shown) return;
        _shown = key;
        Dress(BoardTheme.Named(frame.Theme), frame.Colour);
        _disc = null;
        Child = wheel is null ? Lay(content) : WithWheel(content, wheel);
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

    /// <summary>The brushes stay the same while only the numbers change, so that what moves does not start anew.</summary>
    private void Dress(BoardTheme theme, string colour)
    {
        if (_dressed == theme.Name + colour) return;
        (_dressed, _theme) = (theme.Name + colour, theme);
        var light = theme.Ink is not "#FFFFFF" && Colour(theme.Ink) is var ink && ink.R + ink.G + ink.B < 380;
        (_ink, _quiet, _accent) = (new SolidColorBrush(Colour(theme.Ink)), new SolidColorBrush(Colour(theme.Quiet)), new SolidColorBrush(Colour(colour.Length > 0 ? colour : theme.Accent)));
        (_good, _bad) = light ? (new SolidColorBrush(Colour("#2F6B3A")), new SolidColorBrush(Colour("#A8281C"))) : (Look.Good, Look.Bad);
        _edge = theme.Edge.Length == 0 ? null : new SolidColorBrush(theme.Moves == "glow" && colour.Length > 0 ? Colour(colour) : Colour(theme.Edge));
        _back = theme.Back.Length == 0 ? null : theme.Back2.Length == 0 ? new SolidColorBrush(Colour(theme.Back)) : new LinearGradientBrush(Colour(theme.Back), Colour(theme.Back2), new Point(0, 0), new Point(1, 1));
        if (theme.Moves == "glow" && _edge is not null) _edge.BeginAnimation(Brush.OpacityProperty, Slowly(new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(1.8))));
        if (theme.Moves == "drift" && _back is LinearGradientBrush drifting)
        {
            drifting.BeginAnimation(LinearGradientBrush.StartPointProperty, Slowly(new PointAnimation(new Point(-0.6, 0), new Point(0.4, 0.3), TimeSpan.FromSeconds(6))));
            drifting.BeginAnimation(LinearGradientBrush.EndPointProperty, Slowly(new PointAnimation(new Point(0.7, 1), new Point(1.7, 0.7), TimeSpan.FromSeconds(6))));
        }
        TextElement.SetFontFamily(this, new FontFamily(theme.Font + ", Segoe UI"));
        Effect = theme.Shape == "plain" ? new DropShadowEffect { ShadowDepth = 0, BlurRadius = 5, Opacity = 1, Color = Colors.Black } : null;
    }

    /// <summary>There and back without end. Few pictures a second: it runs beside a game.</summary>
    private static T Slowly<T>(T animation) where T : AnimationTimeline
    {
        (animation.AutoReverse, animation.RepeatBehavior) = (true, RepeatBehavior.Forever);
        Timeline.SetDesiredFrameRate(animation, 12);
        return animation;
    }

    private Brush Mood(string mood, Brush otherwise) => mood switch { "good" => _good, "bad" => _bad, "wait" => _accent, _ => otherwise };

    // ---------------------------------------------------------------- the pieces

    private TextBlock Text(string text, double size, Brush colour, double most = 280, bool strong = true)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, Foreground = colour, MaxWidth = most, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    private static StackPanel Beside(params UIElement[] all) { var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; foreach (var e in all) p.Children.Add(e); return p; }

    private static StackPanel Below(params UIElement[] all) { var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; foreach (var e in all) p.Children.Add(e); return p; }

    private static T Apart<T>(T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement { e.Margin = new Thickness(left, top, right, bottom); return e; }

    private Border Box(UIElement child, double sides = 16, double ends = 11) => new()
    {
        Background = _back, BorderBrush = _edge, BorderThickness = new Thickness(_edge is null ? 0 : _theme.Moves == "glow" ? 2 : 1), CornerRadius = new CornerRadius(_theme.Round), Padding = new Thickness(sides, ends, sides, ends), Child = child,
    };

    private UIElement Lay(BoardContent c)
    {
        // a few words and a number, nothing else
        if (c is { Title: "", Left: null, Cells: [{ } only] })
        {
            var line = Beside(Apart(Text(only.Label, 24, _accent), right: only.Label.Length > 0 ? 12 : 0), Text(only.Value, 30, _ink));
            return _theme.Shape == "plain" ? line : Box(line, ends: 5);
        }
        return _theme.Shape switch
        {
            "row" => Box(Row(c), 14, 8),
            "tiles" => Tiles(c),
            "list" => Box(List(c), 18, 12),
            "plain" => Card(c),
            _ => Box(Card(c)),
        };
    }

    private StackPanel Head(BoardContent c) => Below(Text(c.Title, 16, _accent, 360), Text(c.Sub, 13, _quiet, 360, strong: false));

    private StackPanel Card(BoardContent c)
    {
        var all = Below(Head(c));
        if (c.Left is not null) all.Children.Add(Apart(Versus(c), top: 6));
        if (c.Cells.Count > 0) all.Children.Add(Apart(Cells(c), top: 6));
        if (c.Part is { } part) all.Children.Add(Apart(Bar(part), top: 9));
        return all;
    }

    private StackPanel Cells(BoardContent c)
    {
        var row = Beside();
        foreach (var cell in c.Cells)
        {
            var one = Apart(Cell(cell), right: cell == c.Cells[^1] ? 0 : 20);
            one.VerticalAlignment = VerticalAlignment.Bottom;   // big and small numbers have their words on one line
            row.Children.Add(one);
        }
        return row;
    }

    private StackPanel Cell(BoardCell cell) => Below(Text(cell.Value, cell.Main ? 32 : 20, Mood(cell.Mood, _ink), 240), Text(cell.Label, 12, _quiet, 130, strong: false));

    private StackPanel Row(BoardContent c)
    {
        var row = Beside(new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = _accent, Margin = new Thickness(0, 2, 12, 2) }, Apart(Head(c), right: 20));
        if (c.Left is not null) row.Children.Add(Apart(Versus(c), right: c.Cells.Count > 0 ? 20 : 0));
        foreach (var cell in c.Cells)
            row.Children.Add(Apart(Beside(Apart(Text(cell.Label, 13, _quiet, 130, strong: false), right: cell.Label.Length > 0 ? 7 : 0), Text(cell.Value, cell.Main ? 26 : 18, Mood(cell.Mood, _ink), 200)), right: cell == c.Cells[^1] ? 0 : 18));
        return c.Part is { } part ? Below(row, Apart(Bar(part), top: 7)) : row;
    }

    private StackPanel Tiles(BoardContent c)
    {
        const double gap = 5;
        var all = Below();
        if (c.Title.Length + c.Sub.Length > 0) all.Children.Add(Apart(Box(Head(c), 14, 7), bottom: gap));
        if (c.Left is not null) all.Children.Add(Apart(Box(Versus(c), 14, 7), bottom: c.Cells.Count > 0 ? gap : 0));
        // more than five beside each other would be a long thin line
        foreach (var five in c.Cells.Chunk(5))
        {
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -gap, 0) };
            foreach (var cell in five) row.Children.Add(Apart(Box(Cell(cell), 14, 7), right: gap, bottom: gap));
            all.Children.Add(row);
        }
        if (c.Part is { } part) all.Children.Add(Bar(part));
        return all;
    }

    private StackPanel List(BoardContent c)
    {
        var all = Below(Head(c), new Border { Height = 1, Background = _quiet, Opacity = 0.6, Margin = new Thickness(0, 7, 0, 5) });
        all.MinWidth = 210;
        foreach (var side in new[] { c.Left, c.Right }.OfType<BoardSide>())
            all.Children.Add(Line(Beside(Logo(side, 24), Text(side.Name, 17, side.Ahead ? _accent : _ink, 200), Apart(Text(side.Note, 12, _quiet, 90, strong: false), left: 8)), Text(side.Score, 22, side.Ahead ? _accent : _ink)));
        foreach (var cell in c.Cells) all.Children.Add(Line(Text(cell.Label, 14, _quiet, 220, strong: false), Text(cell.Value, cell.Main ? 22 : 16, Mood(cell.Mood, _ink), 200)));
        if (c.Part is { } part) all.Children.Add(Apart(Bar(part), top: 7));
        return all;

        static DockPanel Line(FrameworkElement left, FrameworkElement right)
        {
            DockPanel.SetDock(right, Dock.Right);
            return new DockPanel { Margin = new Thickness(0, 1, 0, 1), Children = { Apart(right, left: 24), left }, LastChildFill = false };
        }
    }

    /// <summary>Both sides take the same room, so the score stays in the middle whatever the names are.</summary>
    private Grid Versus(BoardContent c)
    {
        var grid = new Grid();
        Grid.SetIsSharedSizeScope(grid, true);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "side" });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "side" });
        var score = Beside(Text(c.Left!.Score, 32, c.Left.Ahead ? _accent : _ink), Apart(Text(c.Middle, 26, _quiet), 10, 0, 10, 4), Text(c.Right!.Score, 32, c.Right.Ahead ? _accent : _ink));
        Put(Apart(Beside(Logo(c.Left, 40), Names(c.Left, HorizontalAlignment.Right)), right: 16), 0, HorizontalAlignment.Right);
        Put(score, 1, HorizontalAlignment.Center);
        Put(Apart(Beside(Names(c.Right, HorizontalAlignment.Left), Apart(Logo(c.Right, 40), left: 10)), left: 16), 2, HorizontalAlignment.Left);
        return grid;

        void Put(FrameworkElement e, int column, HorizontalAlignment to) { (e.HorizontalAlignment, e.VerticalAlignment) = (to, VerticalAlignment.Center); Grid.SetColumn(e, column); grid.Children.Add(e); }
        StackPanel Names(BoardSide side, HorizontalAlignment to)
        {
            var (name, note) = (Text(side.Name, 18, _ink, 190), Text(side.Note, 12, _quiet, 190, strong: false));
            name.HorizontalAlignment = note.HorizontalAlignment = to;
            return Below(name, note);
        }
    }

    private Image Logo(BoardSide side, double height)
    {
        BitmapSource? picture = null;
        if (side.Picture.Length > 0 && !_logos.TryGetValue(side.Picture, out picture)) _logos[side.Picture] = picture = File.Exists(side.Picture) ? Pictures.Load(side.Picture, 160) : null;
        var image = new Image { Source = picture, Height = height, MaxWidth = height * 1.6, Margin = new Thickness(0, 0, 10, 0), Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    private Grid Bar(double part)
    {
        var bar = new Grid { Height = 5, MinWidth = 140 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        var ground = new Border { Background = _quiet, Opacity = 0.35, CornerRadius = new CornerRadius(2.5) };
        Grid.SetColumnSpan(ground, 2);
        bar.Children.Add(ground);
        bar.Children.Add(new Border { Background = _accent, CornerRadius = new CornerRadius(2.5) });
        return bar;
    }

    // ---------------------------------------------------------------- wheels

    private UIElement WithWheel(BoardContent c, string[] names)
    {
        var last = c.Cells.Count > 0 ? c.Cells[0] : null;
        var ground = _back is null ? Colour("#1A1D24") : Colour(_theme.Back) with { A = 255 };
        _disc = new WheelDisc(ground, ((SolidColorBrush)_accent).Color, _ink, new FontFamily(_theme.Font + ", Segoe UI"));
        _disc.Set(names, last?.Label);
        var pointer = new System.Windows.Shapes.Polygon { Points = [new(0, 11), new(20, 0), new(20, 22)], Fill = _accent, Stroke = Brushes.Black, StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var wheel = new Grid { Width = 2 * WheelDisc.Radius + 14, Height = 2 * WheelDisc.Radius, Children = { _disc, pointer } };
        var side = Below(Text(c.Title, 16, _accent), Apart(Text(last?.Label ?? "Spin it", 26, _ink, 230), top: 6), Text(last is null || last.Value == "now" ? "" : last.Value, 16, _accent, 230), Apart(Text(c.Sub, 13, _quiet, strong: false), bottom: 8));
        foreach (var cell in c.Cells.Skip(1)) side.Children.Add(Text(cell.Value == "-" ? cell.Label : $"{cell.Label}: {cell.Value}", 13, _quiet, 230, strong: false));
        (side.Width, side.Margin) = (230, new Thickness(18, 0, 0, 0));
        var all = Beside(wheel, side);
        return _theme.Shape == "plain" ? all : Box(all);
    }
}

/// <summary>The names around a circle. The one at the right, where the pointer is, reads straight.</summary>
internal sealed class WheelDisc : FrameworkElement
{
    public const double Radius = 150;

    private readonly RotateTransform _turn = new();
    private readonly Brush[] _parts;
    private readonly Brush _ink;
    private readonly Pen _line;
    private readonly Typeface _face;
    private string[] _names = [];

    public WheelDisc(Color ground, Color accent, Brush ink, FontFamily font)
    {
        (Width, Height, _ink) = (2 * Radius, 2 * Radius, ink);
        HorizontalAlignment = HorizontalAlignment.Left;
        _parts = [.. new[] { 0.14, 0.3, 0.46 }.Select(p => new SolidColorBrush(Mix(ground, accent, p)))];
        _line = new Pen(new SolidColorBrush(ground), 1);
        _face = new Typeface(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        (RenderTransform, RenderTransformOrigin) = (_turn, new Point(0.5, 0.5));
    }

    private static Color Mix(Color a, Color b, double part) => Color.FromRgb(One(a.R, b.R, part), One(a.G, b.G, part), One(a.B, b.B, part));
    private static byte One(byte a, byte b, double part) => (byte)Math.Round(a + (b - a) * part);

    /// <param name="at">Who is at the pointer.</param>
    public void Set(IReadOnlyList<string> names, string? at)
    {
        _names = [.. names];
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
        _turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(now, end, time) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext d)
    {
        var middle = new Point(Radius, Radius);
        if (_names.Length < 2) d.DrawEllipse(_parts[1], _line, middle, Radius, Radius);
        var step = 360.0 / Math.Max(1, _names.Length);
        var size = Math.Clamp(step * Math.PI / 180 * Radius * 0.55, 7.5, 16);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var i = 0; i < _names.Length; i++)
        {
            if (_names.Length > 1)
            {
                var part = new StreamGeometry();
                using (var g = part.Open())
                {
                    g.BeginFigure(middle, true, true);
                    g.LineTo(Rim(i * step), true, false);
                    g.ArcTo(Rim((i + 1) * step), new Size(Radius, Radius), 0, step > 180, SweepDirection.Clockwise, true, false);
                }
                d.DrawGeometry(_parts[i == _names.Length - 1 && i % 3 == 0 ? 1 : i % 3], _line, part);
            }
            var name = _names[i].StartsWith("The ", StringComparison.Ordinal) ? _names[i][4..] : _names[i];
            var text = new FormattedText(name, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, size, _ink, dpi) { MaxTextWidth = Radius - 44, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            d.PushTransform(new RotateTransform((i + 0.5) * step, Radius, Radius));
            d.DrawText(text, new Point(2 * Radius - 14 - text.WidthIncludingTrailingWhitespace, Radius - text.Height / 2));
            d.Pop();
        }
        d.DrawEllipse(_line.Brush, null, middle, 16, 16);

        Point Rim(double angle) => new(Radius + Radius * Math.Cos(angle * Math.PI / 180), Radius + Radius * Math.Sin(angle * Math.PI / 180));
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
