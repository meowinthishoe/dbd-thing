using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern.Core;

/// <summary>
/// Where Dead by Daylight is installed, for the firewall rules. Looks only at the usual places on the disks and into the
/// lists Steam and Epic keep there; the game itself is not opened.
/// </summary>
public static partial class GameFolder
{
    /// <param name="drives">Like C:\</param>
    /// <param name="shared">The folder ProgramData, where Epic keeps its lists.</param>
    public static string[] Find(IEnumerable<string> drives, string shared)
    {
        var folders = new List<string>();
        foreach (var drive in drives)
        {
            foreach (var steam in new[] { "Program Files (x86)/Steam", "Program Files/Steam", "Steam", "SteamLibrary", "Games/Steam", "Games/SteamLibrary" })
            {
                var library = Path.Combine(drive, Path.Combine(steam.Split('/')));
                folders.Add(InSteam(library));
                folders.AddRange(Libraries(Read(Path.Combine(library, "steamapps", "libraryfolders.vdf"))).Select(InSteam));
            }
            folders.Add(Path.Combine(drive, "XboxGames", "Dead by Daylight"));
        }
        folders.AddRange(Epic(Path.Combine(shared, "Epic", "EpicGamesLauncher", "Data", "Manifests")));
        return [.. folders.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(In).Distinct(StringComparer.OrdinalIgnoreCase)];

        static string InSteam(string library) => Path.Combine(library, "steamapps", "common", "Dead by Daylight");
    }

    /// <summary>The game's programs in a folder somebody picked: the one of the game, or one inside it.</summary>
    public static string[] In(string folder)
    {
        string[] inside = ["", "Win64", "WinGDK", "Binaries", "DeadByDaylight", "Content"];
        try
        {
            var found = new List<string>();
            var look = new Queue<(string Folder, int Depth)>([(folder, 0)]);
            while (look.TryDequeue(out var f))
            {
                found.AddRange(ServerBlock.GamePrograms.Select(p => Path.Combine(f.Folder, p)).Where(File.Exists));
                if (f.Depth < 4) foreach (var name in inside.Skip(1).Select(n => Path.Combine(f.Folder, n)).Where(Directory.Exists)) look.Enqueue((name, f.Depth + 1));
            }
            return [.. found.Distinct()];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    internal static IEnumerable<string> Libraries(string steamList) => LibraryPath().Matches(steamList).Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    private static IEnumerable<string> Epic(string lists)
    {
        string[] files;
        try { files = Directory.Exists(lists) ? Directory.GetFiles(lists, "*.item") : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var file in files)
        {
            string? where = null;
            try
            {
                using var item = JsonDocument.Parse(Read(file));
                if (item.RootElement.TryGetProperty("InstallLocation", out var l) && l.GetString() is { Length: > 0 } path && path.Replace(" ", "").Contains("DeadByDaylight", StringComparison.OrdinalIgnoreCase)) where = path;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            if (where is not null) yield return where;
        }
    }

    private static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();
}
