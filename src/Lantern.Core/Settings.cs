using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

public sealed class Settings
{
    // Maps
    public bool AutoMap { get; set; } = true;
    public string MapStyle { get; set; } = "classic";          // classic | dark
    public bool MapInWindow { get; set; }                      // a normal window instead of one over the game
    public string MapCorner { get; set; } = "TopRight";
    public int MapSize { get; set; } = 38;                     // percent of the game's height
    public int MapOpacity { get; set; } = 90;
    public bool HideInMenus { get; set; } = true;

    // Chat
    public bool ChatOn { get; set; }
    public string Service { get; set; } = "gemini";            // gemini | claude
    public string GeminiKey { get; set; } = "";                // encrypted by Windows (DPAPI), only this user can read it
    public string ClaudeKey { get; set; } = "";
    public string GeminiModel { get; set; } = GeminiTranslator.DefaultModel;
    public string ClaudeModel { get; set; } = ClaudeTranslator.DefaultModel;
    public string Language { get; set; } = "English";
    public Area ChatArea { get; set; }
    public int DailyLimit { get; set; } = 300;
    public int ChatSeconds { get; set; } = 25;
    public int ChatTextSize { get; set; } = 15;
    public DateOnly UsedDay { get; set; }
    public int UsedCount { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.Strict };

    /// <summary>No bottom corners: the map name and the menu button must stay visible to be read.</summary>
    public static readonly string[] Corners = ["TopLeft", "TopRight", "MiddleLeft", "MiddleRight"];
    public static readonly string[] Languages =
    [
        "English", "Spanish", "Portuguese (Brazil)", "French", "German", "Italian", "Dutch", "Polish", "Czech", "Swedish", "Romanian",
        "Hungarian", "Greek", "Turkish", "Russian", "Ukrainian", "Arabic", "Chinese (Simplified)", "Chinese (Traditional)", "Japanese", "Korean", "Thai", "Vietnamese",
    ];

    public static Settings Load(string path)
    {
        try
        {
            return File.Exists(path) ? (JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new()).Checked() : new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>A hand-edited or damaged file must not lead to strange behaviour.</summary>
    public Settings Checked()
    {
        if (MapStyle is not ("classic" or "dark")) MapStyle = "classic";
        if (!Corners.Contains(MapCorner)) MapCorner = "TopRight";
        if (Service is not ("gemini" or "claude")) Service = "gemini";
        if (!Languages.Contains(Language)) Language = "English";
        MapSize = Math.Clamp(MapSize, 15, 55);
        MapOpacity = Math.Clamp(MapOpacity, 20, 100);
        DailyLimit = Math.Clamp(DailyLimit, 10, 5000);
        ChatSeconds = Math.Clamp(ChatSeconds, 5, 300);
        ChatTextSize = Math.Clamp(ChatTextSize, 10, 40);
        if (!ChatArea.IsUsable) ChatArea = default;
        GeminiKey ??= "";
        ClaudeKey ??= "";
        GeminiModel = string.IsNullOrWhiteSpace(GeminiModel) ? GeminiTranslator.DefaultModel : GeminiModel;
        ClaudeModel = string.IsNullOrWhiteSpace(ClaudeModel) ? ClaudeTranslator.DefaultModel : ClaudeModel;
        return this;
    }
}
