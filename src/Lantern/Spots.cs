using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lantern;

/// <summary>Puts Lantern's own windows back where they were left, in pixels, so that screens with different scaling do no harm.</summary>
internal static class Spots
{
    public static bool CanReturn(WindowSpot? spot) => spot is not null && spot.CanBeReached(System.Windows.Forms.Screen.AllScreens.Select(s => Pixels(s.WorkingArea)));

    /// <summary>For a window that has its handle but was not shown yet.</summary>
    public static bool Return(Window window, WindowSpot? spot)
    {
        if (!CanReturn(spot)) return false;
        Native.Move(new WindowInteropHelper(window).Handle, spot!.Rect);
        return true;
    }

    /// <summary>null while there is nothing worth remembering.</summary>
    public static WindowSpot? Of(Window window)
    {
        if (!window.IsVisible || window.WindowState == WindowState.Minimized) return null;
        var full = window.WindowState == WindowState.Maximized;
        var r = full ? window.RestoreBounds : new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        if (r.IsEmpty || !double.IsFinite(r.X + r.Y + r.Width + r.Height)) return null;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        return new WindowSpot((int)Math.Round(r.X * scale), (int)Math.Round(r.Y * scale), (int)Math.Round(r.Width * scale), (int)Math.Round(r.Height * scale), full);
    }

    /// <summary>The screen the window is on, without the taskbar.</summary>
    public static PixelRect Room(Window window) => Pixels(System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea);

    private static PixelRect Pixels(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
}
