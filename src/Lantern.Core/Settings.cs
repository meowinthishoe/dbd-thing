using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

public sealed class Settings
{
    // Maps
    public bool AutoMap { get; set; } = true;
    public string MapStyle { get; set; } = "classic";          // classic | dark
    public bool MapInWindow { get; set; }                      // a normal window instead of one over the game
    public int MapX { get; set; } = 100;                       // place in the free room: 0 left, 100 right
    public int MapY { get; set; }                              // 0 top, 100 bottom
    public int MapRotation { get; set; }                       // degrees, clockwise
    public bool MapNames { get; set; } = true;                 // the name under pictures that do not carry one
    public int MapSize { get; set; } = 38;                     // percent of the game's height
    public int MapOpacity { get; set; } = 90;
    public bool HideInMenus { get; set; } = true;

    public string SeenVersion { get; set; } = "";              // whose changes were shown
    public bool LookForUpdates { get; set; } = true;           // only looks; installing always takes a click

    public bool LookForMaps { get; set; } = true;              // once a day: new or redrawn clocks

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

    // 1v1
    public bool DuelOn { get; set; }                           // only then are its keys taken from other programs
    public string DuelNameA { get; set; } = "";
    public string DuelNameB { get; set; } = "";
    public string DuelPlace { get; set; } = "TopMiddle";       // TopLeft | TopMiddle | TopRight
    public int DuelSize { get; set; } = 8;                     // percent of the game's height
    public string DuelKeys { get; set; } = "F1";
    public string DuelSwitchKeys { get; set; } = "F2";
    public string DuelClearKeys { get; set; } = "F3";

    // Lobby
    public string PlayerName { get; set; } = "";

    // Chat
    public bool ChatOn { get; set; }
    public string Service { get; set; } = "gemini";            // gemini | claude
    public string GeminiKey { get; set; } = "";                // encrypted by Windows (DPAPI), only this user can read it
    public string ClaudeKey { get; set; } = "";
    public string GeminiModel { get; set; } = GeminiTranslator.DefaultModel;
    public string ClaudeModel { get; set; } = ClaudeTranslator.DefaultModel;
    public string Language { get; set; } = "English";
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
                return File.Exists(path) ? (JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new()).Checked() : new();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(100);                              // a virus scanner or a synced folder holds it for a moment
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new() { FileUnusable = true };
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
        if (MapStyle is not ("classic" or "dark")) MapStyle = "classic";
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
        MapKeys = Shortcut.Parse(MapKeys)?.ToString() ?? UsualMapKeys;
        ChatKeys = Shortcut.Parse(ChatKeys)?.ToString() ?? UsualChatKeys;
        SearchKeys = Shortcut.Parse(SearchKeys)?.ToString() ?? UsualSearchKeys;
        if (MapKeys == ChatKeys || MapKeys == SearchKeys || ChatKeys == SearchKeys) (MapKeys, ChatKeys, SearchKeys) = (UsualMapKeys, UsualChatKeys, UsualSearchKeys);
        CheckNewerKeys();
        GeminiKey ??= "";
        ClaudeKey ??= "";
        GeminiModel = string.IsNullOrWhiteSpace(GeminiModel) ? GeminiTranslator.DefaultModel : GeminiModel;
        ClaudeModel = string.IsNullOrWhiteSpace(ClaudeModel) ? ClaudeTranslator.DefaultModel : ClaudeModel;
        return this;
    }

    private void CheckNewerKeys()
    {
        DuelNameA = Lobby.CleanName(DuelNameA);
        DuelNameB = Lobby.CleanName(DuelNameB);
        if (DuelPlace is not ("TopLeft" or "TopMiddle" or "TopRight")) DuelPlace = "TopMiddle";
        DuelSize = Math.Clamp(DuelSize, 5, 16);
        // somebody may have picked one of these for the map long before there was a reply or a 1v1
        var used = new List<string> { MapKeys, ChatKeys, SearchKeys };
        ReplyKeys = Free(ReplyKeys, ["Ctrl+Alt+R", "Ctrl+Alt+G", "Ctrl+Alt+Y", "Ctrl+Alt+H"]);
        DuelKeys = Free(DuelKeys);
        DuelSwitchKeys = Free(DuelSwitchKeys);
        DuelClearKeys = Free(DuelClearKeys);

        string Free(string keys, string[]? others = null)
        {
            var good = Shortcut.Parse(keys)?.ToString();
            if (good is null || used.Contains(good)) good = (others ?? [.. Enumerable.Range(1, 11).Select(n => "F" + n)]).First(k => !used.Contains(k));
            used.Add(good);
            return good;
        }
    }
}
