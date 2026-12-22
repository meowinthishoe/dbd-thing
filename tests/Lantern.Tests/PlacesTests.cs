using Lantern.Core;

namespace Lantern.Tests;

public sealed class PlacesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lantern-test-" + Guid.NewGuid());
    private string At(params string[] p) => Path.Combine([_root, .. p]);
    private readonly string _program;

    public PlacesTests() { _program = At("program"); Directory.CreateDirectory(_program); }
    public void Dispose() => Directory.Delete(_root, true);

    private static string Picture(string folder, string style = "dark", string id = "coal-tower")
    {
        Directory.CreateDirectory(Path.Combine(folder, style));
        var f = Path.Combine(folder, style, id + ".png");
        File.WriteAllText(f, "picture");
        return f;
    }

    [Fact]
    public void Usual_folders_until_others_are_chosen()
    {
        var p = new Places(At("home"));
        Assert.Equal((At("home"), At("home", "callouts")), (p.SettingsFolder, p.PicturesFolder));
        Assert.Empty(p.Missing);
    }

    [Fact]
    public void Pictures_move_and_the_choice_is_remembered()
    {
        var p = new Places(At("home"));
        var old = Picture(p.PicturesFolder);
        File.WriteAllText(Path.Combine(p.PicturesFolder, "note.txt"), "mine");
        new ClockIndex { Files = { ["dark/coal-tower"] = "/x" } }.Save(p.PicturesFolder);
        p.MovePictures(p.Choose(At("new"), true, _program));
        Assert.Single(ClockIndex.Load(At("new")).Files);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(At("new", "dark", "coal-tower.png")));
        Assert.True(File.Exists(At("home", "callouts", "note.txt")));        // not ours: stays
        Assert.Equal(At("new"), new Places(At("home")).PicturesFolder);

        p.MovePictures(p.Choose(p.DefaultPictures, true, _program));
        Assert.True(File.Exists(old));
        Assert.Equal(p.DefaultPictures, new Places(At("home")).PicturesFolder);
    }

    [Fact]
    public void A_folder_with_other_files_gets_one_of_our_own_inside()
    {
        Directory.CreateDirectory(At("photos"));
        File.WriteAllText(At("photos", "settings.json"), """{"other":"program"}""");
        var p = new Places(At("home"));
        Assert.Equal(At("photos", "Lantern clocks"), p.Choose(At("photos"), true, _program));
        Assert.Equal(At("photos", "Lantern settings"), p.Choose(At("photos"), false, _program));
        Assert.False(Places.HasSettings(At("photos")));

        Picture(At("shared"));                                               // clocks from before: used as they are
        Assert.Equal(At("shared"), p.Choose(At("shared"), true, _program));
        new Settings().Save(Places.SettingsFile(At("mine")));
        Assert.Equal(At("mine"), p.Choose(At("mine"), false, _program));
    }

    [Fact]
    public void Folders_that_get_emptied_are_refused()
    {
        var p = new Places(At("home"));
        Assert.Throws<PlaceException>(() => p.Choose(_program, true, _program));
        Assert.Throws<PlaceException>(() => p.Choose(At("program", "clocks"), true, _program + Path.DirectorySeparatorChar));
        Assert.Throws<PlaceException>(() => p.Choose(At("home", "update", "x"), false, _program));
        Assert.Throws<PlaceException>(() => p.Choose("clocks", true, _program));
        Assert.Equal(At("program files"), p.Choose(At("program files"), true, _program));
    }

    [Fact]
    public void An_unplugged_drive_is_not_forgotten()
    {
        var p = new Places(At("home"));
        p.UseForSettings(At("drive", "s"));
        p.MovePictures(At("drive", "p"));
        File.WriteAllText(At("drive"), "a file in the way: the folder cannot be reached");
        var without = new Places(At("home"));
        Assert.Equal((At("home"), At("home", "callouts")), (without.SettingsFolder, without.PicturesFolder));
        Assert.Equal(2, without.Missing.Count);
        File.Delete(At("drive"));
        Assert.Equal(At("drive", "s"), new Places(At("home")).SettingsFolder);
    }

    [Fact]
    public void A_failed_move_changes_nothing()
    {
        var p = new Places(At("home"));
        var old = Picture(p.PicturesFolder);
        Directory.CreateDirectory(At("bad"));
        File.WriteAllText(At("bad", "dark"), "a file where a folder should be");
        Assert.Throws<PlaceException>(() => p.MovePictures(At("bad")));
        Assert.True(File.Exists(old));
        Assert.Equal(p.DefaultPictures, p.PicturesFolder);
        Assert.Equal(p.DefaultPictures, new Places(At("home")).PicturesFolder);
    }

    [Fact]
    public void Damaged_note_means_usual_folders()
    {
        Directory.CreateDirectory(At("home"));
        File.WriteAllText(At("home", "folders.json"), "{ nonsense");
        Assert.Equal(At("home"), new Places(At("home")).SettingsFolder);
        File.WriteAllText(At("home", "folders.json"), """{"Settings":"relative","Pictures":""}""");
        Assert.Equal(At("home"), new Places(At("home")).SettingsFolder);
    }
}
