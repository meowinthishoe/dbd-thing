namespace Lantern.Core;

/// <summary>
/// A key combination the player picked, as "Ctrl+Alt+M". Windows takes it away from every other program, the game too, so
/// a letter or digit needs two of Ctrl, Alt and Shift; the F keys do not.
/// </summary>
public sealed record Shortcut
{
    private const uint AltBit = 1, CtrlBit = 2, ShiftBit = 4;              // as Windows wants them

    public uint Modifiers { get; }
    /// <summary>A letter, a digit, or F1 to F11.</summary>
    public string Key { get; }

    private Shortcut(uint modifiers, string key) => (Modifiers, Key) = (modifiers, key);

    /// <summary>The number Windows knows the key by.</summary>
    public uint Code => Key.Length == 1 ? Key[0] : 0x6F + uint.Parse(Key.AsSpan(1));

    /// <summary>An F key alone, which other programs use too: F5 loads a page again.</summary>
    public bool Alone => Modifiers == 0;

    /// <summary>Whether it is left to the program in front, for players who want that. Without the game it always works: somebody may only want the clocks.</summary>
    public bool LeftToOthers(bool wanted, bool gameRuns, bool gameInFront, bool lanternInFront) => wanted && Alone && gameRuns && !gameInFront && !lanternInFront;

    public static Shortcut? From(bool ctrl, bool alt, bool shift, string key)
    {
        key = key.ToUpperInvariant();
        var plain = key.Length == 1 && key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9';
        // F12 is kept by Windows for debuggers
        var function = key.Length is 2 or 3 && key[0] == 'F' && key[1] != '0' && uint.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, null, out var n) && n <= 11;
        if (function || plain && (ctrl ? 1 : 0) + (alt ? 1 : 0) + (shift ? 1 : 0) >= 2)
            return new Shortcut((ctrl ? CtrlBit : 0) | (alt ? AltBit : 0) | (shift ? ShiftBit : 0), key);
        return null;
    }

    public static Shortcut? Parse(string? text)
    {
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        bool ctrl = false, alt = false, shift = false;
        foreach (var p in parts[..^1])
            switch (p.ToUpperInvariant())
            {
                case "CTRL": ctrl = true; break;
                case "ALT": alt = true; break;
                case "SHIFT": shift = true; break;
                default: return null;
            }
        return From(ctrl, alt, shift, parts[^1]);
    }

    public override string ToString() =>
        ((Modifiers & CtrlBit) != 0 ? "Ctrl+" : "") + ((Modifiers & AltBit) != 0 ? "Alt+" : "") + ((Modifiers & ShiftBit) != 0 ? "Shift+" : "") + Key;
}
