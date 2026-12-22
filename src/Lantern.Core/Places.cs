using System.Text.Json;

namespace Lantern.Core;

/// <summary>A sentence for the user.</summary>
public sealed class PlaceException(string message) : Exception(message);

/// <summary>
/// Where the settings and the pictures are. Both can be moved to folders of the user's choice; which ones is noted in
/// home/folders.json, home being %LOCALAPPDATA%\Lantern. A chosen folder that cannot be reached (an unplugged drive) is
/// not forgotten: the usual one is used until it is back.
/// </summary>
public sealed class Places
{
    private sealed class Noted { public string? Settings { get; set; } public string? Pictures { get; set; } }

    private readonly string _file;
    private Noted _noted = new();

    public string Home { get; }
    public string DefaultPictures => Path.Combine(Home, "callouts");
    public string SettingsFolder { get; private set; }
    public string PicturesFolder { get; private set; }
    /// <summary>Chosen folders that cannot be reached right now.</summary>
    public IReadOnlyList<string> Missing { get; private set; } = [];

    public Places(string home)
    {
        Home = home;
        _file = Path.Combine(home, "folders.json");
        try { if (File.Exists(_file)) _noted = JsonSerializer.Deserialize<Noted>(File.ReadAllText(_file)) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        var missing = new List<string>();
        SettingsFolder = Reach(_noted.Settings, Home);
        PicturesFolder = Reach(_noted.Pictures, DefaultPictures);
        Missing = missing;

        string Reach(string? chosen, string usual)
        {
            if (string.IsNullOrWhiteSpace(chosen)) return usual;
            if (Path.IsPathFullyQualified(chosen) && Usable(chosen)) return chosen;
            missing.Add(chosen);
            return usual;
        }
    }

    public static bool Usable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".lantern-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// The folder to use for the one that was picked. Other people's files are left alone: a folder that already holds
    /// something else gets a folder of our own inside.
    /// </summary>
    public string Choose(string picked, bool pictures, string programFolder)
    {
        if (!Path.IsPathFullyQualified(picked)) throw new PlaceException("Pick a folder on a drive.");
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
        if (Inside(folder, programFolder)) throw new PlaceException("Not inside the program's own folder: an update replaces everything there.");
        if (Inside(folder, Path.Combine(Home, "update"))) throw new PlaceException("That folder is emptied after every update. Pick another one.");
        var ours = pictures ? HasPictures(folder) || Same(folder, DefaultPictures) : HasSettings(folder) || Same(folder, Home);
        try { if (!ours && Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) folder = Path.Combine(folder, pictures ? "Lantern clocks" : "Lantern settings"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new PlaceException("That folder cannot be opened."); }
        if (!Usable(folder)) throw new PlaceException("Lantern may not write to that folder. Pick another one.");
        return folder;
    }

    public static string SettingsFile(string folder) => Path.Combine(folder, "settings.json");

    /// <summary>true when the folder has settings of Lantern, not just any file of that name.</summary>
    public static bool HasSettings(string folder)
    {
        try
        {
            if (!File.Exists(SettingsFile(folder))) return false;
            using var d = JsonDocument.Parse(File.ReadAllText(SettingsFile(folder)));
            return d.RootElement.TryGetProperty("MapStyle", out _) && d.RootElement.TryGetProperty("GeminiModel", out _);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    private static bool HasPictures(string folder) => CalloutLibrary.Styles.Any(s => Directory.Exists(Path.Combine(folder, s)) && Pictures(folder, s).Any());

    private static IEnumerable<string> Pictures(string folder, string style) =>
        MapCatalog.All.Select(m => Path.Combine(folder, style, m.Id + ".png")).Where(File.Exists);

    /// <summary>From now on the settings are here. Moving the file is up to the caller, who has them in memory.</summary>
    public void UseForSettings(string folder)
    {
        Note(new Noted { Settings = Same(folder, Home) ? null : folder, Pictures = _noted.Pictures });
        SettingsFolder = folder;
    }

    /// <summary>Copies the pictures, then switches, then removes the old ones: stopping half way loses nothing.</summary>
    public void MovePictures(string to)
    {
        var from = PicturesFolder;
        if (Same(from, to)) { Note(new Noted { Settings = _noted.Settings, Pictures = Same(to, DefaultPictures) ? null : to }); return; }
        var old = new List<string>();
        try
        {
            foreach (var style in CalloutLibrary.Styles)
                foreach (var file in Pictures(from, style))
                {
                    var target = Path.Combine(to, style, Path.GetFileName(file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target + ".new", overwrite: true);
                    File.Move(target + ".new", target, overwrite: true);
                    old.Add(file);
                }
            if (Path.Combine(from, ClockIndex.FileName) is var index && File.Exists(index))
            {
                File.Copy(index, Path.Combine(to, ClockIndex.FileName), overwrite: true);
                old.Add(index);
            }
            Note(new Noted { Settings = _noted.Settings, Pictures = Same(to, DefaultPictures) ? null : to });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new PlaceException("The pictures could not be copied there. Nothing was changed."); }
        PicturesFolder = to;
        foreach (var file in old) Try(() => File.Delete(file));
        foreach (var dir in CalloutLibrary.Styles.Select(s => Path.Combine(from, s)).Append(from))
            Try(() => { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); });
    }

    private void Note(Noted n)
    {
        try
        {
            Directory.CreateDirectory(Home);
            File.WriteAllText(_file + ".new", JsonSerializer.Serialize(n));
            File.Move(_file + ".new", _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new PlaceException("The choice could not be saved. Nothing was changed."); }
        _noted = n;
    }

    private static void Try(Action a) { try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    private static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
    public static bool Same(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
    private static bool Inside(string folder, string parent) => Same(folder, parent) || Full(folder).StartsWith(Full(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
