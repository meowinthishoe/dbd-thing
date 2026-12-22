using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Lantern;

/// <summary>A small drawing of the screen: drag the map to where it should be. The shaded parts are what Lantern reads.</summary>
internal sealed class PlacePad : FrameworkElement
{
    private static readonly PixelRect Game = new(0, 0, 1920, 1080);
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(12, 14, 16)), Zone = new SolidColorBrush(Color.FromRgb(42, 46, 52)), Mark = new SolidColorBrush(Color.FromArgb(200, 242, 163, 58));
    private static readonly Typeface Face = new("Segoe UI");
    private Settings _settings = new();
    private Point _grip;

    public event Action? Moved;
    public double Aspect { get; set; } = 0.9;

    public PlacePad() { Width = 256; Height = 144; Cursor = Cursors.SizeAll; Focusable = false; }

    public void Show(Settings s) { _settings = s; InvalidateVisual(); }

    public PixelRect Map => OverlayPlacement.Map(Game, _settings.MapX, _settings.MapY, _settings.MapSize, Aspect, _settings.MapRotation, 18);
    public (bool Name, bool Menu) Covers => OverlayPlacement.Covers(Map, Game);

    private double Scale => ActualWidth / Game.Width;
    private Rect On(PixelRect r) => new(r.X * Scale, r.Y * Scale, r.Width * Scale, r.Height * Scale);

    protected override void OnRender(DrawingContext d)
    {
        d.DrawRoundedRectangle(Back, null, new Rect(0, 0, ActualWidth, ActualHeight), 4, 4);
        Named(new Area(0.02, 0.76, 0.40, 0.18), "map name");
        Named(new Area(0.74, 0.82, 0.24, 0.13), "menu");
        d.DrawRoundedRectangle(Mark, null, On(Map), 2, 2);

        void Named(Area a, string text)
        {
            var r = On(a.On(Game));
            d.DrawRoundedRectangle(Zone, null, r, 2, 2);
            var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Look.Quiet, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            d.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        var r = On(Map);
        _grip = r.Contains(p) ? new Point(p.X - r.X, p.Y - r.Y) : new Point(r.Width / 2, r.Height / 2);
        CaptureMouse();
        Follow(p);
    }

    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Follow(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Follow(Point p)
    {
        var r = On(Map);
        (_settings.MapX, _settings.MapY) = (Share(p.X - _grip.X, ActualWidth - r.Width), Share(p.Y - _grip.Y, ActualHeight - r.Height));
        InvalidateVisual();
        Moved?.Invoke();
    }

    private static int Share(double at, double room) => room <= 1 ? 0 : (int)Math.Round(Math.Clamp(at / room, 0, 1) * 100);
}
