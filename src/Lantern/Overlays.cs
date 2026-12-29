using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Lantern;

/// <summary>An ordinary transparent window on top. Clicks go through it and it never takes the focus from the game.</summary>
internal abstract class OverlayWindow : Window
{
    private PixelRect _at;

    protected OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Height = 10;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        Native.SetWindowLongPtrW(h, Native.ExStyle,
            Native.GetWindowLongPtrW(h, Native.ExStyle) | Native.ExTransparent | Native.ExNoActivate | Native.ExToolWindow);
    }

    public void ShowAt(PixelRect r)
    {
        if (!IsVisible) { Show(); _at = default; }
        if (r == _at) return;
        _at = r;
        Native.Put(new WindowInteropHelper(this).Handle, r, Native.NoActivate);
    }
}

internal static class Pictures
{
    public static Transform Turn(int degrees) => degrees == 0 ? Transform.Identity : new RotateTransform(degrees);

    /// <param name="height">As high as it is needed. Smaller than the file it takes less memory and is sharper than one made smaller while drawing.</param>
    public static BitmapSource? Load(string path, int height)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.IgnoreColorProfile;
            if (height < PictureConverter.HeightOf(path)) b.DecodePixelHeight = height;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is NotSupportedException or System.IO.IOException or System.IO.FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed class MapOverlay : OverlayWindow
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _note = new()
    {
        Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 4, Opacity = 1 },
    };

    public MapOverlay()
    {
        Title = "Lantern map";
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        var g = new DockPanel();
        DockPanel.SetDock(_note, Dock.Bottom);
        g.Children.Add(_note);
        g.Children.Add(_image);
        Content = g;
    }

    public double Aspect { get; private set; } = 0.9;

    public void Set(BitmapSource picture, string note, int opacity, int degrees)
    {
        _image.Source = picture;
        _image.LayoutTransform = Pictures.Turn(degrees);
        Aspect = (double)picture.PixelWidth / picture.PixelHeight;
        _note.Text = note;
        _note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Opacity = opacity / 100.0;
    }
}

internal sealed class ChatOverlay : OverlayWindow
{
    private readonly StackPanel _lines = new() { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(0.5) };

    public ChatOverlay()
    {
        Title = "Lantern translations";
        Content = _lines;
        _clock.Tick += (_, _) => Expire();
    }

    public bool HasLines => _lines.Children.Count > 0;

    public void Add(ChatMessage m, int size, int seconds)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = Brushes.White };
        text.Inlines.Add(new System.Windows.Documents.Run(m.Language + "  ") { Foreground = Look.Amber, FontSize = size * 0.8 });
        if (m.IsName) text.Inlines.Add(new System.Windows.Documents.Run(m.Original + " = ") { Foreground = Brushes.LightGray });
        if (m.Player.Length > 0) text.Inlines.Add(new System.Windows.Documents.Run(m.Player + ": ") { Foreground = Brushes.LightGray });
        text.Inlines.Add(new System.Windows.Documents.Run(m.Translation) { FontWeight = FontWeights.SemiBold });
        Add(text, seconds);
    }

    private Border? _note;

    /// <summary>A few words about Lantern itself, for a moment. Only the last ones are kept.</summary>
    public void Say(string words, int size)
    {
        if (_note is not null) _lines.Children.Remove(_note);
        _note = Add(new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = Look.Amber }, 3);
    }

    private Border Add(TextBlock text, int seconds)
    {
        var line = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 16, 18, 22)), CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 5),
            Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = text, Tag = DateTime.Now.AddSeconds(seconds),
        };
        _lines.Children.Add(line);
        while (_lines.Children.Count > 8) _lines.Children.RemoveAt(0);
        _clock.Start();
        return line;
    }

    public void Clear() => _lines.Children.Clear();

    private void Expire()
    {
        while (_lines.Children.Count > 0 && _lines.Children[0] is Border { Tag: DateTime end } && end < DateTime.Now) _lines.Children.RemoveAt(0);
        if (!HasLines) _clock.Stop();
    }
}

/// <summary>The two clocks of a 1v1 with the score between them. Drawn on the 1v1 page and over the game.</summary>
internal sealed class DuelBoard : Viewbox
{
    private const double Side = 170, Middle = 84, Tall = 64;
    public const double Aspect = (2 * Side + Middle) / Tall;

    private readonly TextBlock[] _names = [Line(15), Line(15)], _times = [Line(30), Line(30)];
    private readonly TextBlock _score = Line(24);

    public DuelBoard()
    {
        Stretch = Stretch.Uniform;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Player(0));
        row.Children.Add(new Grid { Width = Middle, Children = { _score } });
        row.Children.Add(Player(1));
        Child = new Border { Height = Tall, Background = new SolidColorBrush(Color.FromArgb(200, 16, 18, 22)), CornerRadius = new CornerRadius(8), Child = row };

        StackPanel Player(int p) => new() { Width = Side, VerticalAlignment = VerticalAlignment.Center, Children = { _names[p], _times[p] } };
    }

    private static TextBlock Line(double size) => new()
    {
        FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 6, 0),
    };

    /// <param name="names">Of all players; the board shows the two who play.</param>
    public void Show(Duel duel, IReadOnlyList<string> names)
    {
        for (var p = 0; p < 2; p++)
        {
            var name = Duel.Name(names[duel.On(p)], duel.On(p));
            _names[p].Text = duel.Winner == p ? name + " wins" : name;
            _names[p].Foreground = duel.Winner == p ? Look.Good : !duel.Finished && duel.Turn == p ? Look.Amber : Brushes.LightGray;       // whose run it is
            var counting = duel.Count > 0 && duel.Turn == p;
            _times[p].Text = counting ? duel.Count.ToString() : Duel.Text(duel.Time(p));
            _times[p].Foreground = counting ? Look.Amber : duel.Ahead(p) ? Look.Good : duel.Missing(p) is { } missing && missing <= Duel.Near ? missing <= Duel.VeryNear ? Look.Bad : Look.Amber : duel.Done(p) || duel.Running && duel.Turn == p ? Brushes.White : Look.Quiet;
        }
        _score.Text = $"{duel.Score(0)} : {duel.Score(1)}";
    }
}

internal sealed class DuelOverlay : OverlayWindow
{
    public DuelBoard Board { get; } = new();

    public DuelOverlay()
    {
        Title = "Lantern 1v1";
        Content = Board;
    }
}

/// <summary>The clocks in an ordinary window: programs for streaming can pick it, which they cannot do with the see-through one.</summary>
internal sealed class DuelWindow : Window
{
    private readonly WindowSpot? _left;

    public DuelBoard Board { get; } = new();
    public event Action<WindowSpot>? Moved;

    public DuelWindow(WindowSpot? left)
    {
        _left = left;
        Title = "Lantern 1v1 clocks";
        Width = 700; Height = 160;
        ShowActivated = false;
        Background = Look.Ground;
        Icon = Look.Icon;
        Board.Margin = new Thickness(8);
        Content = Board;
        LocationChanged += (_, _) => Tell();
        SizeChanged += (_, _) => Tell();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Spots.Return(this, _left);
    }

    private void Tell() { if (WindowState == WindowState.Normal && Spots.Of(this) is { } spot) Moved?.Invoke(spot); }
}

/// <summary>The countdowns that run, one below the other. The free rows stay empty, so that none of them jumps.</summary>
internal sealed class TimersOverlay : OverlayWindow
{
    private const double Wide = 190, Tall = 40;
    public static double Aspect(int rows) => Wide / (rows * Tall);

    private readonly Border[] _rows = new Border[Timers.Rows];
    private readonly TextBlock[] _names = new TextBlock[Timers.Rows], _left = new TextBlock[Timers.Rows];

    public TimersOverlay()
    {
        Title = "Lantern timers";
        var all = new StackPanel { Width = Wide };
        for (var i = 0; i < Timers.Rows; i++)
        {
            _names[i] = new TextBlock { FontSize = 15, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            _left[i] = new TextBlock { FontSize = 23, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var row = new DockPanel { Margin = new Thickness(10, 0, 10, 0) };
            DockPanel.SetDock(_left[i], Dock.Right);
            row.Children.Add(_left[i]);
            row.Children.Add(_names[i]);
            _rows[i] = new Border { Height = Tall - 4, Margin = new Thickness(0, 0, 0, 4), Background = new SolidColorBrush(Color.FromArgb(200, 16, 18, 22)), CornerRadius = new CornerRadius(6), Child = row };
            all.Children.Add(_rows[i]);
        }
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = all };
    }

    /// <param name="all">Also those that do not run, to try size and place.</param>
    public void Show(Timers timers, IReadOnlyList<TimerSetup> setup, bool right, bool all)
    {
        ((Viewbox)Content).HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var rows = timers.InRows(setup.Count);
        for (var row = 0; row < Timers.Rows; row++)
        {
            var timer = row >= rows.Count ? null : rows[row] ?? (all && !rows.Contains(row) ? row : null);
            var left = timer is not { } i ? null : timers.Left(i) ?? (all ? TimeSpan.FromSeconds(setup[i].Seconds) : null);
            _rows[row].Visibility = row >= rows.Count ? Visibility.Collapsed : left is null ? Visibility.Hidden : Visibility.Visible;
            if (left is not { } t) continue;
            _names[row].Text = TimerName(setup[timer!.Value], timer.Value);
            _left[row].Text = Timers.Text(t);
            _left[row].Foreground = t == TimeSpan.Zero ? Look.Good : t.TotalSeconds <= 5 ? Look.Amber : Brushes.White;
        }
    }

    public static string TimerName(TimerSetup t, int i) => t.Name.Length > 0 ? t.Name : $"Timer {i + 1}";
}

/// <summary>Says for a moment what a key did, for keys whose work cannot be seen: a phrase that was copied.</summary>
internal sealed class NoteOverlay : OverlayWindow
{
    private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(3) };

    public NoteOverlay()
    {
        Title = "Lantern note";
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(225, 16, 18, 22)), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 3, 14, 4), HorizontalAlignment = HorizontalAlignment.Center, Child = _text };
        _clock.Tick += (_, _) => { _clock.Stop(); Hide(); };
        Closed += (_, _) => _clock.Stop();
    }

    public void Say(string text, PixelRect at)
    {
        _text.Text = text;
        ShowAt(at);
        _clock.Stop();
        _clock.Start();
    }
}

/// <summary>The map in a normal window, for a second screen: then nothing at all is drawn over the game.</summary>
internal sealed class MapWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Margin = new Thickness(8) };
    private readonly TextBlock _none = new() { Foreground = Look.Quiet, FontSize = 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private readonly WindowSpot? _left;
    private PixelRect _small;

    /// <summary>Moved or pulled to another size by the user.</summary>
    public event Action<WindowSpot>? Moved;

    /// <param name="left">Where it was the last time.</param>
    public MapWindow(WindowSpot? left)
    {
        _left = left;
        Title = "Lantern map";
        Width = 520; Height = 600;
        ShowActivated = false;
        Background = Look.Ground;
        Icon = Look.Icon;
        Content = new Grid { Children = { _none, _image } };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        LocationChanged += (_, _) => Tell();
        SizeChanged += (_, _) => Tell();
        StateChanged += (_, _) => { if (WindowState == WindowState.Maximized) Dispatcher.BeginInvoke(Fill); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Spots.Return(this, _left);
    }

    private void Tell() { if (WindowState == WindowState.Normal && Spots.Of(this) is { } spot) Moved?.Invoke(spot); }

    /// <summary>
    /// Windows cannot show a maximized window without taking the focus from the game. So it is made as big as the screen
    /// instead, and as it was before when asked a second time.
    /// </summary>
    private void Fill()
    {
        if (WindowState != WindowState.Maximized) return;
        WindowState = WindowState.Normal;
        if (Spots.Of(this) is not { } now) return;
        var room = Spots.Room(this);
        if (now.Rect != room) _small = now.Rect;
        Native.Move(new WindowInteropHelper(this).Handle, now.Rect == room && !_small.IsEmpty ? _small : room);
    }

    internal bool HasPicture => _image.Source is not null;

    /// <param name="picture">null: there is none for this map, and the one of another map must not stay.</param>
    public void Set(BitmapSource? picture, string name, int degrees)
    {
        _image.Source = picture;
        _none.Text = picture is null ? $"{name}: no callout picture yet." : "";
        _image.LayoutTransform = Pictures.Turn(degrees);
        Title = name;
    }
}

internal static class Look
{
    public static readonly SolidColorBrush Amber = Frozen("#F2A33A");
    public static readonly SolidColorBrush Ground = Frozen("#121417");
    public static readonly SolidColorBrush Good = Frozen("#6BBF7B");
    public static readonly SolidColorBrush Bad = Frozen("#E4685D");
    public static readonly SolidColorBrush Quiet = Frozen("#8D949E");
    public static BitmapFrame Icon { get; } = BitmapFrame.Create(new Uri("pack://application:,,,/lantern.ico"));

    private static SolidColorBrush Frozen(string s)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
        b.Freeze();
        return b;
    }
}

/// <summary>Marking the chat on a still picture of the game: drag a box, Enter or Save keeps it, Esc cancels.</summary>
internal sealed class AreaPicker : Window
{
    private readonly PixelRect _game;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Cross };
    private readonly System.Windows.Shapes.Rectangle _box = new() { Stroke = Look.Amber, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(40, 242, 163, 58)), Visibility = Visibility.Collapsed };
    private readonly Button _save = new() { Content = "Save this area", IsEnabled = false, Margin = new Thickness(10, 0, 0, 0) };
    private Point _from;

    public Area Picked { get; private set; }

    public AreaPicker(Shot shot, PixelRect game)
    {
        _game = game;
        Title = "Mark the chat";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        _canvas.Children.Add(_box);
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(10, 0, 0, 0) };
        cancel.Click += (_, _) => DialogResult = false;
        _save.Click += (_, _) => DialogResult = true;
        var bar = new Border
        {
            Background = Look.Ground, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new TextBlock { Text = "Drag a box around the chat, a little wider than the longest line. The bar for typing is left out by itself.", Foreground = Brushes.White, FontSize = 15, VerticalAlignment = VerticalAlignment.Center }, _save, cancel },
            },
        };
        Content = new Grid { Children = { new Image { Source = shot.ToImage(), Stretch = Stretch.Fill }, _canvas, bar } };
        _canvas.MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(_canvas); _canvas.CaptureMouse(); Draw(_from); };
        _canvas.MouseMove += (_, e) => { if (_canvas.IsMouseCaptured) Draw(e.GetPosition(_canvas)); };
        _canvas.MouseLeftButtonUp += (_, _) => _canvas.ReleaseMouseCapture();
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) DialogResult = false;
            if (e.Key == System.Windows.Input.Key.Enter && _save.IsEnabled) DialogResult = true;
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Native.Put(new WindowInteropHelper(this).Handle, _game, 0);
    }

    private void Draw(Point to)
    {
        double w = _canvas.ActualWidth, h = _canvas.ActualHeight;
        double x0 = Math.Clamp(Math.Min(_from.X, to.X), 0, w), x1 = Math.Clamp(Math.Max(_from.X, to.X), 0, w);
        double y0 = Math.Clamp(Math.Min(_from.Y, to.Y), 0, h), y1 = Math.Clamp(Math.Max(_from.Y, to.Y), 0, h);
        Canvas.SetLeft(_box, x0); Canvas.SetTop(_box, y0);
        _box.Width = x1 - x0; _box.Height = y1 - y0;
        _box.Visibility = Visibility.Visible;
        Picked = new Area(x0 / w, y0 / h, (x1 - x0) / w, (y1 - y0) / h);
        _save.IsEnabled = Picked.IsUsable;
    }
}
