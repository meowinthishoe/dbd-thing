using System.Text;

namespace Lantern;

/// <summary>Where the game's window is and whether it is in front. The game's process is never opened.</summary>
internal sealed record GameWindow(PixelRect Bounds, bool InFront)
{
    private const string ClassName = "UnrealWindow";
    private const string Title = "DeadByDaylight";

    /// <summary>The self-test puts a window of its own here.</summary>
    internal static Func<GameWindow?>? Stand { get; set; }

    public static GameWindow? Find()
    {
        if (Stand is not null) return Stand();
        nint window = 0;
        for (var i = 0; i < 64; i++)
        {
            window = Native.FindWindowExW(0, window, ClassName, null);
            if (window == 0) return null;
            var text = new StringBuilder(64);
            Native.GetWindowTextW(window, text, text.Capacity);
            if (text.ToString().Trim() == Title) return From(window);
        }
        return null;
    }

    internal static GameWindow? From(nint window)
    {
        if (Native.IsIconic(window) || !Native.GetClientRect(window, out var r)) return null;
        var origin = new Native.Point();
        if (!Native.ClientToScreen(window, ref origin)) return null;
        var bounds = new PixelRect(origin.X, origin.Y, r.Right - r.Left, r.Bottom - r.Top);
        return bounds.Width < 320 || bounds.Height < 200 ? null : new GameWindow(bounds, Native.GetForegroundWindow() == window);
    }
}
