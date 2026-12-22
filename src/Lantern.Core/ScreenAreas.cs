namespace Lantern.Core;

/// <summary>A part of the game picture in fractions of its size, so it survives another resolution.</summary>
public readonly record struct Area(double X, double Y, double Width, double Height)
{
    /// <summary>Bottom left, where the map name appears when a trial starts (also when the picture has black bars).</summary>
    public static readonly Area MapName = new(0.0, 0.55, 0.72, 0.43);

    /// <summary>Bottom right, where PLAY / READY / CANCEL / CONTINUE stand outside a trial.</summary>
    public static readonly Area MenuButton = new(0.70, 0.78, 0.30, 0.22);

    public bool IsUsable => Width > 0.02 && Height > 0.02 && X >= 0 && Y >= 0 && X + Width <= 1.0001 && Y + Height <= 1.0001;

    public PixelRect On(PixelRect game) => new(
        game.X + (int)Math.Round(X * game.Width), game.Y + (int)Math.Round(Y * game.Height),
        Math.Max(1, (int)Math.Round(Width * game.Width)), Math.Max(1, (int)Math.Round(Height * game.Height)));

    public static Area From(PixelRect part, PixelRect game) => new(
        Math.Clamp((double)(part.X - game.X) / game.Width, 0, 1), Math.Clamp((double)(part.Y - game.Y) / game.Height, 0, 1),
        Math.Clamp((double)part.Width / game.Width, 0, 1), Math.Clamp((double)part.Height / game.Height, 0, 1));
}

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Where the map picture goes, in pixels.</summary>
public static class OverlayPlacement
{
    public static PixelRect Map(PixelRect game, string corner, int sizePercent, double aspect, int margin)
    {
        var h = Math.Max(80, game.Height * Math.Clamp(sizePercent, 10, 100) / 100);
        var w = (int)(h * Math.Clamp(aspect, 0.2, 5));
        var x = corner.EndsWith("Left", StringComparison.Ordinal) ? game.X + margin : game.Right - w - margin;
        var y = corner.StartsWith("Top", StringComparison.Ordinal) ? game.Y + margin
              : corner.StartsWith("Bottom", StringComparison.Ordinal) ? game.Bottom - h - margin
              : game.Y + (game.Height - h) / 2;
        return new PixelRect(x, y, w, h);
    }

    /// <summary>The translations sit right above the chat, or below it when there is no room. They never cover it.</summary>
    public static PixelRect Chat(PixelRect game, PixelRect chat)
    {
        var w = Math.Max(chat.Width, game.Width / 4);
        var h = game.Height * 30 / 100;
        var x = Math.Min(chat.X, game.Right - w);
        var above = chat.Y - h - 8;
        if (above >= game.Y) return new PixelRect(x, above, w, h);
        var room = chat.Y - 8 - game.Y;
        var below = game.Bottom - chat.Bottom - 8;
        return room >= below ? new PixelRect(x, game.Y, w, Math.Max(60, room))
                             : new PixelRect(x, chat.Bottom + 8, w, Math.Max(60, Math.Min(h, below)));
    }
}
