using System.Text.Json;

namespace Lantern.Core;

public sealed record LearnedMap(string Name, string Realm);

/// <summary>clocks.json beside the pictures: maps newer than this version of Lantern, and which file of the site each picture came from.</summary>
public sealed class ClockIndex
{
    public const string FileName = "clocks.json";

    public List<LearnedMap> Maps { get; set; } = [];
    /// <summary>"dark/coal-tower" to its address. The site gives a redrawn picture a new address.</summary>
    public Dictionary<string, string> Files { get; set; } = [];
    public DateTime Checked { get; set; }

    public static ClockIndex Load(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            var index = File.Exists(path) ? JsonSerializer.Deserialize<ClockIndex>(File.ReadAllText(path)) ?? new() : new();
            index.Maps ??= [];
            index.Files ??= [];
            return index;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this));
        File.Move(path + ".new", path, overwrite: true);
    }
}
