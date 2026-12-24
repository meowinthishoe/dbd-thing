namespace Lantern.Core;

/// <summary>What is known about this PC when the setup is checked. Nothing in it is read from the game but its window.</summary>
public sealed record SetupFacts
{
    public bool GameThere { get; init; }
    public bool Minimized { get; init; }
    /// <summary>What a copy of the game's part of the screen shows; null when there was no chance to look.</summary>
    public bool? PictureSeen { get; init; }
    public bool CanRead { get; init; }
    public bool English { get; init; }
    public bool AutoMap { get; init; }
    /// <summary>The last map that was read from the game since Lantern was started.</summary>
    public string? MapRead { get; init; }
    public int Pictures { get; init; }
    public IReadOnlyList<string> KeysTaken { get; init; } = [];
    public bool ChatOn { get; init; }
    public bool KeySaved { get; init; }
    public string? ChatProblem { get; init; }
    public bool ChatMarked { get; init; }
}

public enum SetupState { Good, Waiting, Wrong, NotNeeded }

/// <param name="Text">How it is, and what to do about it when it is not good.</param>
public sealed record SetupLine(SetupState State, string Title, string Text);

/// <summary>One line for everything that has to be right before Lantern can do its work, in the order in which to go about it.</summary>
public static class SetupCheck
{
    public static IReadOnlyList<SetupLine> Look(SetupFacts f)
    {
        var lines = new List<SetupLine>
        {
            !f.GameThere ? new(SetupState.Waiting, "Game", "Not found. Start Dead by Daylight, then check again.")
            : f.Minimized ? new(SetupState.Waiting, "Game", "Found, but minimized. Open it, then check again.")
            : new(SetupState.Good, "Game", "Found."),
            f.PictureSeen switch
            {
                true => new(SetupState.Good, "Picture of the game", "Lantern can see it."),
                false => new(SetupState.Wrong, "Picture of the game", "Lantern only sees black. Set the game to borderless or windowed under its graphics settings."),
                null when !f.AutoMap && !f.ChatOn => new(SetupState.NotNeeded, "Picture of the game", "Not looked at, because automatic maps and chat translation are both off."),
                null => new(SetupState.Waiting, "Picture of the game", "Not looked at yet. Click into the game for a few seconds, then come back here."),
            },
            f.CanRead ? new(SetupState.Good, "Text recognition", "Windows can read text on this PC.")
            : new(SetupState.Wrong, "Text recognition", "Missing. In Windows, add English under Settings > Time & language > Language, then start Lantern again."),
            f.Pictures > 0 ? new(SetupState.Good, "Map pictures", $"{f.Pictures} are on this PC.")
            : new(SetupState.Wrong, "Map pictures", "None yet. Press \"Download all clocks\" on the Maps page."),
            !f.AutoMap ? new(SetupState.NotNeeded, "Map name", "Showing maps automatically is off. You can switch it on below.")
            : f.MapRead is not null ? new(SetupState.Good, "Map name", $"Read {f.MapRead} in the game.")
            : new(SetupState.Waiting, "Map name", f.English ? "None read since Lantern was started. Its name stands at the bottom left when a match begins."
                : "None read since Lantern was started. If the game is not in English, teach Lantern the map names on the Settings page."),
            f.KeysTaken.Count == 0 ? new(SetupState.Good, "Shortcuts", "They all work.")
            : new(SetupState.Wrong, "Shortcuts", $"Used by another program: {string.Join(", ", f.KeysTaken)}. Pick other ones."),
            Chat(f),
        };
        return lines;
    }

    private static SetupLine Chat(SetupFacts f)
    {
        const string title = "Chat translation";
        if (!f.ChatOn) return new(SetupState.NotNeeded, title, "Off. Switch it on below if you want messages translated.");
        if (!f.KeySaved) return new(SetupState.Wrong, title, "No key yet. Add one on the Chat page, step 1.");
        if (!f.ChatMarked) return new(SetupState.Wrong, title, "The chat is not marked yet. Do that on the Chat page, step 2.");
        if (f.ChatProblem is { } problem) return new(SetupState.Wrong, title, problem);
        return new(SetupState.Good, title, "The key is saved and the chat is marked. \"Save and test\" on the Chat page tries the key.");
    }
}
