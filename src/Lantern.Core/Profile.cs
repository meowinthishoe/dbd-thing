using System.Reflection;
using System.Text.Json;

namespace Lantern.Core;

/// <summary>
/// A set of settings under a name, to switch between them with one click: what is shown, where and how. Keys, names,
/// the lobby, the service for translating and the marked chat area are no part of it and stay as they are.
/// </summary>
public sealed class Profile
{
    public const int Most = 8;

    private static readonly PropertyInfo[] Parts =
    [
        .. new[]
        {
            nameof(Settings.AutoMap), nameof(Settings.MapStyle), nameof(Settings.MapInWindow), nameof(Settings.MapX), nameof(Settings.MapY), nameof(Settings.MapRotation),
            nameof(Settings.MapNames), nameof(Settings.MapSize), nameof(Settings.MapOpacity), nameof(Settings.HideInMenus), nameof(Settings.HideOldLayouts),
            nameof(Settings.DuelOn), nameof(Settings.DuelPlace), nameof(Settings.DuelSize), nameof(Settings.DuelCountdown),
            nameof(Settings.TimersOn), nameof(Settings.TimersRight), nameof(Settings.TimersSize), nameof(Settings.TimersSound),
            nameof(Settings.ChatOn), nameof(Settings.ChatSeconds), nameof(Settings.ChatTextSize),
        }.Select(n => typeof(Settings).GetProperty(n)!),
    ];

    public string Name { get; set; } = "";
    public Dictionary<string, JsonElement> Values { get; set; } = [];

    /// <summary>Keeps the settings as they are now. One with the same name is replaced.</summary>
    /// <returns>null when it has no name, or there are too many.</returns>
    public static Profile? Keep(Settings settings, string? name)
    {
        var clean = Lobby.CleanName(name);
        var at = settings.Profiles.FindIndex(p => Same(p.Name, clean));
        if (clean.Length == 0 || at < 0 && settings.Profiles.Count >= Most) return null;
        var profile = new Profile { Name = clean, Values = Parts.ToDictionary(p => p.Name, p => JsonSerializer.SerializeToElement(p.GetValue(settings), p.PropertyType)) };
        if (at < 0) settings.Profiles.Add(profile); else settings.Profiles[at] = profile;
        return profile;
    }

    /// <summary>What is not in it, because it was kept by an older version, stays as it is.</summary>
    public void Use(Settings settings)
    {
        foreach (var p in Parts)
            if (Value(p) is { } value) p.SetValue(settings, value);
        settings.Checked();
    }

    /// <summary>The settings are the ones of this profile right now.</summary>
    public bool Fits(Settings settings) => Parts.All(p => Value(p) is not { } value || value.Equals(p.GetValue(settings)));

    private object? Value(PropertyInfo part)
    {
        if (!Values.TryGetValue(part.Name, out var value)) return null;
        try { return value.Deserialize(part.PropertyType); }
        catch (JsonException) { return null; }                 // a file changed by hand
    }

    internal static List<Profile> Checked(List<Profile>? all)
    {
        var good = new List<Profile>();
        foreach (var p in (all ?? []).OfType<Profile>())
        {
            p.Name = Lobby.CleanName(p.Name);
            p.Values ??= [];
            if (p.Name.Length > 0 && good.Count < Most && !good.Any(g => Same(g.Name, p.Name))) good.Add(p);
        }
        return good;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
