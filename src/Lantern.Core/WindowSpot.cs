namespace Lantern.Core;

/// <summary>Where a window was left, in pixels of the whole desktop.</summary>
/// <param name="Full">It filled its screen; the rest says where it goes when it no longer does.</param>
public sealed record WindowSpot(int X, int Y, int Width, int Height, bool Full)
{
    private const int Smallest = 200, Bar = 30, Grip = 120;

    public PixelRect Rect => new(X, Y, Width, Height);

    /// <summary>Enough of the bar on top is on a screen to take hold of it. Not so when that screen is gone.</summary>
    public bool CanBeReached(IEnumerable<PixelRect> screens) =>
        Width is >= Smallest and < 20000 && Height is >= Smallest and < 20000 &&
        screens.Any(s => Math.Min((long)X + Width, s.Right) - Math.Max(X, s.X) >= Grip && Y >= s.Y - Bar / 2 && Y + Bar <= s.Bottom);
}
