using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

public sealed class Settings
{
    // Maps
    public bool AutoMap { get; set; } = true;
    public string MapStyle { get; set; } = "classic";          // classic | dark | empty (dark without numbers)
    public bool MapInWindow { get; set; }                      // a normal window instead of one over the game
    public int MapX { get; set; } = 100;                       // place in the free room: 0 left, 100 right
    public int MapY { get; set; }                              // 0 top, 100 bottom
    public int MapRotation { get; set; }                       // degrees, clockwise
    public bool MapNames { get; set; } = true;                 // the name under pictures that do not carry one
    public int MapSize { get; set; } = 38;                     // percent of the game's height
    public int MapOpacity { get; set; } = 90;
    public bool HideInMenus { get; set; } = true;
    public bool HideOldLayouts { get; set; }                   // leaves the ones that are only in custom games out of the list and the search

    public string SeenVersion { get; set; } = "";              // whose changes were shown
    public bool LookForUpdates { get; set; } = true;           // only looks; installing always takes a click

    public bool LookForMaps { get; set; } = true;              // once a day: new or redrawn clocks

    public bool NewsOn { get; set; }                           // the shrine and the events: asks one more site, so only when wanted

    public bool SendReports { get; set; }                      // a bug report may be sent; until then it is only copied

    // Servers: only what is picked on the page. What is blocked stands in the hosts file.
    public List<string> ServersAllowed { get; set; } = [];     // codes of regions; empty for all
    public bool ServersFirewall { get; set; } = true;
    public bool ServersRelays { get; set; } = true;            // relays in the other regions, too
    public bool ServersSay { get; set; } = true;               // the region, in the game, when the tracker finds it
    public string GamePlace { get; set; } = "";                // picked by the user when the game was not found

    // Perks, by their names
    public List<string> PerksMissing { get; set; } = [];       // the player does not have them: never rolled
    public List<string> PerksWanted { get; set; } = [];        // said when one is in the shrine
    public long ShrineTold { get; set; }                       // end of the shrine for which that was done
    public bool RollKiller { get; set; }

    public List<Profile> Profiles { get; set; } = [];

    // Window
    public bool CloseToTray { get; set; }                      // closing keeps Lantern running as an icon by the clock
    public bool TrayTold { get; set; }                         // said once where it went

    public WindowSpot? MainSpot { get; set; }                  // where the windows were left
    public WindowSpot? MapSpot { get; set; }

    // Shortcuts
    public string MapKeys { get; set; } = UsualMapKeys;
    public string ChatKeys { get; set; } = UsualChatKeys;
    public string SearchKeys { get; set; } = UsualSearchKeys;
    public const string UsualMapKeys = "Ctrl+Alt+M", UsualChatKeys = "Ctrl+Alt+T", UsualSearchKeys = "Ctrl+Alt+F";
    public string ReplyKeys { get; set; } = "Ctrl+Alt+R";
    public string BigMapKeys { get; set; } = "";               // none until the user picks some, like those of the phrases

    public bool LendKeys { get; set; }                         // F keys alone are left to other programs while those are in front

    // 1v1
    public bool DuelOn { get; set; }                           // only then are its keys taken from other programs
    public string DuelNameA { get; set; } = "";
    public string DuelNameB { get; set; } = "";
    public string DuelNameC { get; set; } = "";
    public string DuelNameD { get; set; } = "";
    public int DuelPlayers { get; set; } = 2;                  // with three or four the winner stays
    [JsonIgnore] public IReadOnlyList<string> DuelNames => [DuelNameA, DuelNameB, DuelNameC, DuelNameD];
    public string DuelPlace { get; set; } = "TopMiddle";       // TopLeft | TopMiddle | TopRight
    public int DuelSize { get; set; } = 8;                     // percent of the game's height
    public string DuelLook { get; set; } = DuelLooks[0];
    public string DuelColour { get; set; } = "";               // like #E8559F; empty for that of the look
    public static readonly string[] DuelLooks = ["Classic", "Glass", "Circles", "Nostalgia", "Arcade", "Strip", "Slate", "Lantern"];
    public string DuelKeys { get; set; } = "F1";
    public string DuelSwitchKeys { get; set; } = "F2";
    public string DuelClearKeys { get; set; } = "F3";
    public string DuelUndoKeys { get; set; } = "F4";
    public bool DuelCountdown { get; set; }                    // 3, 2, 1 before a clock starts
    public int DuelFirstTo { get; set; }                       // so many rounds win; 0 plays on without an end
    public List<string>? DrawPool { get; set; }                // ids of the maps to draw from; null for all that are in normal matches
    public WindowSpot? DuelSpot { get; set; }                  // of its window for streaming

    public Boards Boards { get; set; } = new();                // the overlays for streams and matches

    // Timers
    public bool TimersOn { get; set; }                         // only then are their keys taken from other programs
    public bool TimersRight { get; set; }                      // on the right side of the game instead of the left one
    public int TimersSize { get; set; } = 4;                   // of each, in percent of the game's height
    public string TimersLook { get; set; } = TimerLooks[0];
    public static readonly string[] TimerLooks = ["Icons", "Bars", "Numbers", "List"];
    public bool TimersSound { get; set; }                      // a short tone when one has run out
    public List<TimerSetup> Timers { get; set; } = [];         // at least three, see Checked
    private static readonly int[] UsualSeconds = [60, 30, 10];

    // A game that is not in English
    public string GameLanguage { get; set; } = "";             // of the text recognition, like "de-DE"; empty for English
    public List<TaughtWord> GameWords { get; set; } = [];

    // Reply
    public List<Phrase>? Phrases { get; set; }                 // null until there were any: then it starts with a few

    // Lobby
    public string PlayerName { get; set; } = "";
    public LobbySeat? Seat { get; set; }                       // the lobby the player is in, also while Lantern is closed

    // Chat
    public bool ChatOn { get; set; }
    public string Service { get; set; } = "gemini";            // gemini | claude
    public string GeminiKey { get; set; } = "";                // encrypted by Windows (DPAPI), only this user can read it
    public string ClaudeKey { get; set; } = "";
    public string GeminiModel { get; set; } = GeminiTranslator.DefaultModel;
    public string ClaudeModel { get; set; } = ClaudeTranslator.DefaultModel;
    public string Language { get; set; } = "English";
    public List<string> Understood { get; set; } = [];         // other languages the player can read: not translated
    public Area ChatArea { get; set; }
    public int DailyLimit { get; set; } = 450;                 // Gemini's free plan allows 500 for the default model
    public bool LimitRaised { get; set; }                      // the default was 300 up to 0.13.2
    public int ChatSeconds { get; set; } = 25;
    public int ChatTextSize { get; set; } = 15;
    public DateOnly UsedDay { get; set; }
    public int UsedCount { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.Strict };

    public static readonly string[] Languages =
    [
        "English", "Spanish", "Portuguese (Brazil)", "French", "German", "Italian", "Dutch", "Polish", "Czech", "Swedish", "Romanian",
        "Hungarian", "Greek", "Turkish", "Russian", "Ukrainian", "Arabic", "Chinese (Simplified)", "Chinese (Traditional)", "Japanese", "Korean", "Thai", "Vietnamese",
    ];

    /// <summary>There is a file, but it could not be used. It is put aside before these settings take its place.</summary>
    [JsonIgnore] public bool FileUnusable { get; private set; }

    public static Settings Load(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.Exists(path) ? (JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new()).Checked() : new Settings().Checked();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(100);                              // a virus scanner or a synced folder holds it for a moment
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new Settings { FileUnusable = true }.Checked();
            }
        }
    }

    public void Save(string path)
    {
        LimitRaised = true;                                     // from here on 300 is somebody's choice
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        if (FileUnusable && File.Exists(path)) File.Move(path, path + ".old", overwrite: true);
        FileUnusable = false;
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>A hand-edited or damaged file must not lead to strange behaviour.</summary>
    public Settings Checked()
    {
        if (!CalloutLibrary.Styles.Contains(MapStyle)) MapStyle = "classic";
        MapX = Math.Clamp(MapX, 0, 100);
        MapY = Math.Clamp(MapY, 0, 100);
        MapRotation = (MapRotation % 360 + 360) % 360;
        PlayerName = Lobby.CleanName(PlayerName);
        if (Service is not ("gemini" or "claude")) Service = "gemini";
        if (!Languages.Contains(Language)) Language = "English";
        MapSize = Math.Clamp(MapSize, 15, 55);
        MapOpacity = Math.Clamp(MapOpacity, 20, 100);
        if (!LimitRaised && DailyLimit == 300 && Service == "gemini") DailyLimit = 450;     // Claude costs money: not raised unasked
        DailyLimit = Math.Clamp(DailyLimit, 10, 5000);
        ChatSeconds = Math.Clamp(ChatSeconds, 5, 300);
        ChatTextSize = Math.Clamp(ChatTextSize, 10, 40);
        if (!ChatArea.IsUsable) ChatArea = default;
        SeenVersion ??= "";
        Profiles = Profile.Checked(Profiles);
        ServersAllowed = [.. ServerBlock.Known(ServersAllowed)];
        GamePlace ??= "";
        PerksMissing = Names(PerksMissing);
        PerksWanted = Names(PerksWanted);
        Understood = [.. (Understood ?? []).Where(Languages.Contains).Distinct()];
        DrawPool = DrawPool?.OfType<string>().Distinct().Take(500).ToList();      // unknown ones may be maps Lantern has yet to learn again
        MapKeys = Shortcut.Parse(MapKeys)?.ToString() ?? UsualMapKeys;
        ChatKeys = Shortcut.Parse(ChatKeys)?.ToString() ?? UsualChatKeys;
        SearchKeys = Shortcut.Parse(SearchKeys)?.ToString() ?? UsualSearchKeys;
        if (MapKeys == ChatKeys || MapKeys == SearchKeys || ChatKeys == SearchKeys) (MapKeys, ChatKeys, SearchKeys) = (UsualMapKeys, UsualChatKeys, UsualSearchKeys);
        Boards = (Boards ?? new()).Checked();
        CheckNewerKeys();
        if (Seat is { IsSound: false }) Seat = null;
        Phrases = Phrases is null ? Core.Phrases.Usual() : Core.Phrases.Checked(Phrases);
        CheckChosenKeys();
        GameWords = Core.GameWords.Checked(GameWords);
        GameLanguage = GameLanguage is { Length: <= 20 } language && language.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? language : "";
        GeminiKey ??= "";
        ClaudeKey ??= "";
        GeminiModel = string.IsNullOrWhiteSpace(GeminiModel) ? GeminiTranslator.DefaultModel : GeminiModel;
        ClaudeModel = string.IsNullOrWhiteSpace(ClaudeModel) ? ClaudeTranslator.DefaultModel : ClaudeModel;
        return this;
    }

    private static List<string> Names(List<string>? perks) => [.. (perks ?? []).Select(PerkBook.Clean).Where(p => p.Length > 0).Distinct().Take(2000)];

    /// <summary>Keys that only the user gives out: one that is in use already is dropped, never replaced by another.</summary>
    private void CheckChosenKeys()
    {
        var used = new HashSet<string>([MapKeys, ChatKeys, SearchKeys, ReplyKeys, DuelKeys, DuelSwitchKeys, DuelClearKeys, DuelUndoKeys, .. Timers.Select(t => t.Keys)]);
        BigMapKeys = Mine(BigMapKeys);
        foreach (var p in Phrases!) p.Keys = Mine(p.Keys);
        Boards.Keys = Boards.Keys.Select(k => (k.Key, Keys: Mine(k.Value))).Where(k => k.Keys.Length > 0).ToDictionary(k => k.Key, k => k.Keys);

        string Mine(string keys) => Shortcut.Parse(keys)?.ToString() is { } good && used.Add(good) ? good : "";
    }

    private void CheckNewerKeys()
    {
        DuelNameA = Lobby.CleanName(DuelNameA);
        DuelNameB = Lobby.CleanName(DuelNameB);
        DuelNameC = Lobby.CleanName(DuelNameC);
        DuelNameD = Lobby.CleanName(DuelNameD);
        DuelPlayers = Math.Clamp(DuelPlayers, 2, Duel.MostPlayers);
        if (DuelPlace is not ("TopLeft" or "TopMiddle" or "TopRight")) DuelPlace = "TopMiddle";
        DuelSize = Math.Clamp(DuelSize, 5, 16);
        if (!DuelLooks.Contains(DuelLook)) DuelLook = DuelLooks[0];
        if (!BoardFrame.IsColour(DuelColour)) DuelColour = "";
        if (!TimerLooks.Contains(TimersLook)) TimersLook = TimerLooks[0];
        // somebody may have picked one of these for the map long before there was a reply or a 1v1
        var used = new List<string> { MapKeys, ChatKeys, SearchKeys };
        ReplyKeys = Free(ReplyKeys, ["Ctrl+Alt+R", "Ctrl+Alt+G", "Ctrl+Alt+Y", "Ctrl+Alt+H"]);
        DuelKeys = Free(DuelKeys);
        DuelSwitchKeys = Free(DuelSwitchKeys);
        DuelClearKeys = Free(DuelClearKeys);
        DuelUndoKeys = Free(DuelUndoKeys);
        DuelFirstTo = Math.Clamp(DuelFirstTo, 0, Duel.MostWins);
        TimersSize = Math.Clamp(TimersSize, 3, 6);
        Timers = [.. (Timers ?? []).OfType<TimerSetup>().Take(Core.Timers.Most)];
        while (Timers.Count < Core.Timers.Fewest) Timers.Add(new TimerSetup { Seconds = UsualSeconds[Timers.Count] });
        foreach (var (i, t) in Timers.Index())
        {
            t.Name = Lobby.CleanName(t.Name);
            t.Seconds = Math.Clamp(t.Seconds, TimerSetup.Shortest, TimerSetup.Longest);
            // those that were added have no key until the user picks one
            if (i < Core.Timers.Fewest) t.Keys = Free(t.Keys);
            else if (Shortcut.Parse(t.Keys)?.ToString() is { } good && !used.Contains(good)) used.Add(t.Keys = good);
            else t.Keys = "";
        }

        string Free(string keys, string[]? others = null)
        {
            var good = Shortcut.Parse(keys)?.ToString();
            if (good is null || used.Contains(good)) good = (others ?? [.. Enumerable.Range(1, 11).Select(n => "F" + n), .. Enumerable.Range(1, 11).Select(n => "Ctrl+Alt+F" + n)]).First(k => !used.Contains(k));
            used.Add(good);
            return good;
        }
    }
}
