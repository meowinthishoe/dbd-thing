namespace Lantern.Core;

/// <summary>What one look at the game showed.</summary>
/// <param name="MapName">The name of a map, as it is shown when a match starts.</param>
/// <param name="Button">The big button of the lobby and of the screen after a match.</param>
/// <param name="MainMenu">The words of the main menu.</param>
public readonly record struct Signs(bool MapName, bool Button, bool MainMenu);

/// <summary>
/// In a match or not, worked out from what is written on the screen. "Menu" is everything outside a match: main menu,
/// lobby and the screen after a match.
/// </summary>
public sealed class Scene
{
    public enum Kind { Unknown, Menu, Match }

    private static readonly TimeSpan Together = TimeSpan.FromSeconds(4);      // two signs of a menu within this time are sure
    private static readonly TimeSpan Fades = TimeSpan.FromSeconds(30);        // store, friends, loading: no sign either way

    private static readonly TimeSpan Calm = TimeSpan.FromSeconds(15);

    private DateTime _seen = DateTime.MinValue;               // anything at all that was written
    private DateTime _sign = DateTime.MinValue, _main = DateTime.MinValue, _button = DateTime.MinValue;

    public Kind Now { get; private set; }

    /// <summary>There is no chat in a match or in the main menu, only other text.</summary>
    public bool ChatPossible(DateTime now) => Now != Kind.Match && (now - _main > Together || _button > _main);

    /// <summary>
    /// Well into a match, and nothing on the screen says otherwise. All that can come now is its end: the small corner with
    /// the button is worth every look, the big part with the map name only a few.
    /// </summary>
    public bool Settled(DateTime now) => Now == Kind.Match && now - _seen > Calm;

    /// <summary>Something that may be the name of a map: look closely again.</summary>
    public void Hint(DateTime now) => _seen = now;

    /// <returns>True when a menu was just entered.</returns>
    public bool See(Signs s, DateTime now)
    {
        if (s.MapName || s.Button || s.MainMenu) _seen = now;
        if (s.MapName) { Now = Kind.Match; _sign = _main = _button = DateTime.MinValue; return false; }
        if (s.MainMenu) _main = now;
        if (s.Button) _button = now;
        if (!s.Button && !s.MainMenu)
        {
            if (Now == Kind.Menu && now - _sign > Fades) Now = Kind.Unknown;
            return false;
        }
        var sure = now - _sign <= Together;
        _sign = now;
        if (!sure || Now == Kind.Menu) return false;
        Now = Kind.Menu;
        return true;
    }

    /// <summary>Somebody asked for the map: without a fresh sign of a menu this may well be a match whose name was missed.</summary>
    public void Asked(DateTime now) { if (Now == Kind.Menu && now - _sign > Together) Now = Kind.Unknown; }

    public void GameClosed() { Now = Kind.Unknown; _sign = _main = _button = DateTime.MinValue; }
}
