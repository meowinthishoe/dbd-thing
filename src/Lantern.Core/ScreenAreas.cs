namespace Lantern.Core;

/// <summary>A part of the game picture in fractions of its size, so it survives another resolution.</summary>
public readonly record struct Area(double X, double Y, double Width, double Height)
{
    /// <summary>Bottom left, where the map name appears when a trial starts (also when the picture has black bars).</summary>
    public static readonly Area MapName = new(0.0, 0.55, 0.72, 0.43);

    /// <summary>Left, where the main menu lists RIFT PASS, QUESTS, STORE and QUIT.</summary>
    public static readonly Area MainMenu = new(0.0, 0.36, 0.32, 0.62);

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
    /// <summary>Presets for the place, as shares of the free room around the picture.</summary>
    public static readonly IReadOnlyDictionary<string, (int X, int Y)> Presets = new Dictionary<string, (int, int)>
    {
        ["TopLeft"] = (0, 0), ["TopRight"] = (100, 0), ["MiddleLeft"] = (0, 50), ["MiddleRight"] = (100, 50), ["BottomRight"] = (100, 100), ["BottomLeft"] = (0, 100),
    };

    /// <summary>The size of a picture after turning it: the box around it grows so that no corner is cut off.</summary>
    public static (double Width, double Height) Turned(double width, double height, int degrees)
    {
        var a = degrees * Math.PI / 180;
        double cos = Math.Abs(Math.Cos(a)), sin = Math.Abs(Math.Sin(a));
        return (width * cos + height * sin, width * sin + height * cos);
    }

    /// <param name="placeX">0 = left edge, 100 = right edge</param>
    /// <param name="placeY">0 = top edge, 100 = bottom edge</param>
    public static PixelRect Map(PixelRect game, int placeX, int placeY, int sizePercent, double aspect, int degrees, int margin)
    {
        double h = Math.Max(80, game.Height * Math.Clamp(sizePercent, 10, 100) / 100);
        var (w, turned) = Turned(h * Math.Clamp(aspect, 0.2, 5), h, degrees);
        double roomW = game.Width - 2 * margin, roomH = game.Height - 2 * margin;
        var shrink = Math.Min(1, Math.Min(roomW / w, roomH / turned));
        (w, turned) = (w * shrink, turned * shrink);
        return new PixelRect(
            game.X + margin + (int)Math.Round((roomW - w) * Math.Clamp(placeX, 0, 100) / 100),
            game.Y + margin + (int)Math.Round((roomH - turned) * Math.Clamp(placeY, 0, 100) / 100),
            Math.Max(1, (int)w), Math.Max(1, (int)turned));
    }

    /// <summary>The clocks of a 1v1, at the top where nothing is read.</summary>
    public static PixelRect Duel(PixelRect game, string place, double sizePercent, double aspect)
    {
        var margin = game.Height / 60;
        double h = Math.Max(40, game.Height * Math.Clamp(sizePercent, 3, 30) / 100.0), w = h * aspect;
        var shrink = Math.Min(1, (game.Width - 2 * margin) / w);
        (w, h) = (w * shrink, h * shrink);
        var room = game.Width - 2 * margin - w;
        var x = place switch { "TopLeft" => 0, "TopRight" => room, _ => room / 2 };
        return new PixelRect(game.X + margin + (int)Math.Round(x), game.Y + margin, Math.Max(1, (int)w), Math.Max(1, (int)h));
    }

    /// <summary>
    /// The countdowns: below the top of the game, where the clocks of a 1v1 may be, and above everything that is read.
    /// </summary>
    /// <param name="rows">How many there is room for, shown or not, in rows of the plain list.</param>
    public static PixelRect Timers(PixelRect game, bool right, int sizePercent, double rows, double aspect)
    {
        var margin = game.Height / 60;
        var bottom = game.Y + Area.MainMenu.Y * game.Height - 1;
        double h = game.Height * Math.Clamp(sizePercent, 3, 6) * rows / 100.0, w = h * aspect;
        var y = game.Y + game.Height * 0.18;
        var shrink = Math.Min(1, Math.Min((game.Width - 2 * margin) / w, (bottom - y) / h));
        (w, h) = (w * shrink, h * shrink);
        return new PixelRect(right ? game.Right - margin - (int)w : game.X + margin, (int)y, Math.Max(1, (int)w), Math.Max(1, (int)h));
    }

    /// <summary>A line that says what a key did, in the middle below the clocks of a 1v1, for a moment.</summary>
    public static PixelRect Note(PixelRect game)
    {
        int w = Math.Min(game.Width, game.Height * 9 / 10), h = Math.Max(24, game.Height / 18);
        return new PixelRect(game.X + (game.Width - w) / 2, game.Y + game.Height * 20 / 100, w, h);
    }

    /// <summary>What automatic reading would lose behind the picture: the overlay is part of what a screen copy sees.</summary>
    public static (bool Name, bool Menu) Covers(PixelRect map, PixelRect game) =>
        (Overlap(map, NameText(game)), Overlap(map, Area.MenuButton.On(game)));

    // the words themselves sit in the lower left part of the area that is searched for them
    private static PixelRect NameText(PixelRect game) => new Area(0, 0.70, 0.45, 0.28).On(game);

    private static bool Overlap(PixelRect a, PixelRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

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
