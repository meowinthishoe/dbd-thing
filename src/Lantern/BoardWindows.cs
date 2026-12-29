using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lantern;

/// <summary>
/// One board on the screen. It never takes the focus. Until it is locked it can be dragged; then clicks go through it.
/// Programs for streaming can pick it by its name, so it is no tool window as the other overlays are.
/// </summary>
internal sealed class BoardWindow : Window
{
    private readonly Border _grip = new() { BorderThickness = new Thickness(1) };
    private (int X, int Y)? _at;
    private Point? _from;                                       // where the mouse took hold of it, in pixels from its corner

    public BoardView View { get; } = new();
    public event Action<int, int>? Moved;

    public BoardWindow(BoardKind kind)
    {
        Title = "Lantern " + Boards.Name(kind);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;
        _grip.Child = View;
        Content = _grip;
        MouseLeftButtonDown += (_, e) => { _from = (Point)(PointToScreen(e.GetPosition(this)) - PointToScreen(new Point())); CaptureMouse(); };
        MouseMove += (_, e) => { if (_from is { } from && IsMouseCaptured) { var to = PointToScreen(e.GetPosition(this)); Put((int)(to.X - from.X), (int)(to.Y - from.Y)); } };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        LostMouseCapture += (_, _) => { if (_from is not null && _at is { } at) Moved?.Invoke(at.X, at.Y); _from = null; };
    }

    public bool Held => _from is not null;

    public void Set(BoardFrame frame)
    {
        View.LayoutTransform = new ScaleTransform(frame.Size / 100.0, frame.Size / 100.0);
        Opacity = frame.Opacity / 100.0;
        var h = new WindowInteropHelper(this).EnsureHandle();
        var style = Native.GetWindowLongPtrW(h, Native.ExStyle) | Native.ExNoActivate;
        Native.SetWindowLongPtrW(h, Native.ExStyle, frame.Locked ? style | Native.ExTransparent : style & ~(nint)Native.ExTransparent);
        // nearly nothing, so that the mouse finds it between the letters, too
        _grip.Background = frame.Locked ? null : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        _grip.BorderBrush = frame.Locked ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(120, 242, 163, 58));
        Cursor = frame.Locked ? null : System.Windows.Input.Cursors.SizeAll;
    }

    /// <summary>In pixels of the whole desktop.</summary>
    public void Put(int x, int y)
    {
        if (_at == (x, y)) return;
        _at = (x, y);
        Native.SetWindowPos(new WindowInteropHelper(this).EnsureHandle(), Native.Topmost, x, y, 0, 0, Native.NoActivate | Native.NoSize);
    }
}

internal sealed class CrossOverlay : OverlayWindow
{
    private readonly CrossView _view = new();

    public CrossOverlay()
    {
        Title = "Lantern crosshair";
        Content = _view;
    }

    public void Show(Crosshair cross, int opacity, PixelRect over)
    {
        _view.Set(cross);
        Opacity = opacity / 100.0;
        var size = CrossView.Pixels(cross);
        ShowAt(new PixelRect(over.X + (over.Width - size) / 2, over.Y + (over.Height - size) / 2, size, size));
    }
}

/// <summary>Keeps the windows of the boards as the settings say. One that is off has none.</summary>
internal sealed class BoardDesk : IDisposable
{
    private readonly Engine _engine;
    private readonly Dictionary<BoardKind, BoardWindow> _windows = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CrossOverlay? _cross;
    private DateTime _crossUntil;

    /// <summary>For the countdown: a part of a second has gone by.</summary>
    public event Action? Ticked;

    /// <summary>The page shows the countdown, whether or not it is on.</summary>
    public bool Watched { get; set; }

    public BoardDesk(Engine engine)
    {
        _engine = engine;
        _clock.Tick += (_, _) => { ShowOne(BoardKind.Countdown); Ticked?.Invoke(); };
    }

    private Boards Boards => _engine.Settings.Boards;

    /// <summary>After every change, and with every look for the game.</summary>
    public void Refresh()
    {
        foreach (var kind in Boards.Kinds) if (kind != BoardKind.Crosshair) ShowOne(kind);
        ShowCross();
        _clock.IsEnabled = Watched || Boards.Frame(BoardKind.Countdown).On;
    }

    /// <summary>For a few seconds even without the game, to try it.</summary>
    public void TryCross() => _crossUntil = DateTime.Now.AddSeconds(8);

    private void ShowCross()
    {
        var frame = Boards.Frame(BoardKind.Crosshair);
        var game = frame.On ? GameWindow.Find() : null;
        if (frame.On && (game?.InFront == true || DateTime.Now < _crossUntil)) (_cross ??= new()).Show(Boards.Data.Cross, frame.Opacity, game?.Bounds ?? Screen(System.Windows.Forms.Screen.PrimaryScreen));
        else if (_cross is { } old) { _cross = null; old.Close(); }
    }

    private void ShowOne(BoardKind kind)
    {
        var frame = Boards.Frame(kind);
        if (!frame.On) { if (_windows.Remove(kind, out var gone)) gone.Close(); return; }
        if (!_windows.TryGetValue(kind, out var window))
        {
            window = _windows[kind] = new BoardWindow(kind);
            window.Moved += (x, y) => { var f = Boards.Frame(kind); (f.X, f.Y) = (x, y); _engine.SaveSoon(); };
        }
        window.View.Show(kind, Boards.Data, frame, DateTime.Now);
        window.Set(frame);
        if (!window.Held) { var (x, y) = Place(kind, frame); window.Put(x, y); }
        var wanted = !Boards.OnlyInGame || _engine.GameInFront || Application.Current.Windows.OfType<Window>().Any(w => w.IsActive);
        if (wanted && !window.IsVisible) window.Show();
        if (!wanted && window.IsVisible && !window.Held) window.Hide();
    }

    /// <summary>Where it was left, if that screen is still there; else beside the others on the first screen.</summary>
    private static (int X, int Y) Place(BoardKind kind, BoardFrame frame)
    {
        if (frame is { X: { } x, Y: { } y } && System.Windows.Forms.Screen.AllScreens.Select(Screen).Any(s => x > s.X - 60 && x < s.Right - 20 && y > s.Y - 20 && y < s.Bottom - 20)) return (x, y);
        var first = Screen(System.Windows.Forms.Screen.PrimaryScreen);
        var n = Array.IndexOf(Boards.Kinds, kind);
        return (first.X + first.Width * (n % 3 == 0 ? 3 : n % 3 == 1 ? 36 : 68) / 100, first.Y + first.Height * (6 + n / 3 * 17) / 100);
    }

    private static PixelRect Screen(System.Windows.Forms.Screen? s) => s?.Bounds is { } b ? new(b.X, b.Y, b.Width, b.Height) : default;

    public void Spin(BoardKind kind, IReadOnlyList<string> from, string name) { if (_windows.TryGetValue(kind, out var w)) w.View.Spin(from, name); }

    internal BoardWindow? Window(BoardKind kind) => _windows.GetValueOrDefault(kind);

    public void Dispose()
    {
        _clock.Stop();
        foreach (var w in _windows.Values) w.Close();
        _windows.Clear();
        _cross?.Close();
    }
}
