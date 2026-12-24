using System.Collections.ObjectModel;
using Lantern.Core;

namespace Lantern.Tests;

/// <summary>Shortcuts, places of the windows, and arithmetic that was made faster but must give the same.</summary>
public class ComfortTests
{
    [Theory]
    [InlineData("Ctrl+Alt+M", 3u, 0x4Du)]
    [InlineData("shift + ctrl + 7", 6u, 0x37u)]
    [InlineData("F9", 0u, 0x78u)]
    [InlineData("Alt+F11", 1u, 0x7Au)]
    public void Shortcuts_are_understood(string text, uint modifiers, uint code)
    {
        var s = Shortcut.Parse(text);
        Assert.NotNull(s);
        Assert.Equal((modifiers, code), (s.Modifiers, s.Code));
        Assert.Equal(s, Shortcut.Parse(s.ToString()));
    }

    [Theory]
    [InlineData("M")]              // would take the letter away from every program
    [InlineData("Ctrl+C")]
    [InlineData("Shift+A")]
    [InlineData("F12")]
    [InlineData("F0")]
    [InlineData("F+1")]
    [InlineData("Ctrl+Alt+")]
    [InlineData("Ctrl+Alt+Ä")]
    [InlineData("Win+Ctrl+M")]
    [InlineData("")]
    [InlineData(null)]
    public void Shortcuts_that_would_be_in_the_way_are_not_taken(string? text) => Assert.Null(Shortcut.Parse(text));

    [Theory]
    [InlineData("F5", true, true, false, false, true)]
    [InlineData("F5", false, true, false, false, false)]        // only for who wants it
    [InlineData("F5", true, false, false, false, false)]        // no game: somebody uses the clocks for something else
    [InlineData("F5", true, true, true, false, false)]
    [InlineData("F5", true, true, false, true, false)]
    [InlineData("Shift+F5", true, true, false, false, false)]
    [InlineData("Ctrl+Alt+M", true, true, false, false, false)]
    public void Only_F_keys_alone_are_left_to_the_program_in_front(string keys, bool wanted, bool gameRuns, bool gameInFront, bool lanternInFront, bool left) =>
        Assert.Equal(left, Shortcut.Parse(keys)!.LeftToOthers(wanted, gameRuns, gameInFront, lanternInFront));

    [Fact]
    public void Settings_never_hold_unusable_or_equal_shortcuts()
    {
        var s = new Settings { MapKeys = "nonsense", ChatKeys = "ctrl+shift+9" }.Checked();
        Assert.Equal(("Ctrl+Alt+M", "Ctrl+Shift+9", "Ctrl+Alt+F"), (s.MapKeys, s.ChatKeys, s.SearchKeys));
        s.ChatKeys = "Ctrl+Alt+F";
        s.Checked();
        Assert.Equal(("Ctrl+Alt+M", "Ctrl+Alt+T", "Ctrl+Alt+F"), (s.MapKeys, s.ChatKeys, s.SearchKeys));
    }

    [Fact]
    public void Shortcuts_and_places_are_kept()
    {
        var file = Path.Combine(Path.GetTempPath(), "lantern-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            new Settings { MapKeys = "F9", MapSpot = new WindowSpot(-1900, 20, 800, 900, true) }.Save(file);
            var s = Settings.Load(file);
            Assert.False(s.FileUnusable);
            Assert.Equal(("F9", new WindowSpot(-1900, 20, 800, 900, true), null), (s.MapKeys, s.MapSpot, s.MainSpot));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); }
    }

    [Fact]
    public void A_window_only_goes_back_to_where_it_can_be_reached()
    {
        PixelRect one = new(0, 0, 1920, 1040), left = new(-2560, 0, 2560, 1400);
        var there = new WindowSpot(-1000, 100, 520, 600, false);
        Assert.True(there.CanBeReached([one, left]));
        Assert.False(there.CanBeReached([one]));                                        // the second screen is gone
        Assert.True(new WindowSpot(-8, -8, 1000, 700, false).CanBeReached([one]));      // the frame may stand out a little
        Assert.False(new WindowSpot(100, 1030, 520, 600, false).CanBeReached([one]));
        Assert.False(new WindowSpot(100, -300, 520, 600, false).CanBeReached([one]));
        Assert.False(new WindowSpot(100, 100, 0, 0, false).CanBeReached([one]));
        Assert.False(new WindowSpot(int.MaxValue, 0, 500, 500, false).CanBeReached([one]));
    }

    [Fact]
    public void A_list_becomes_the_wanted_one_and_keeps_what_stays()
    {
        var all = Enumerable.Range(0, 30).Select(i => new string((char)('A' + i), 1)).ToArray();
        var list = new ObservableCollection<string>(all);
        var random = new Random(5);
        for (var i = 0; i < 300; i++)
        {
            var wanted = all.Where(_ => random.Next(3) > 0).OrderBy(_ => random.Next()).ToList();
            var added = 0;
            var before = list.ToHashSet();
            list.CollectionChanged += Count;
            list.Like(wanted);
            list.CollectionChanged -= Count;
            Assert.Equal(wanted, list);
            Assert.Equal(wanted.Count(w => !before.Contains(w)), added);
            void Count(object? _, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add) added++; }
        }
        list.Like([]);
        Assert.Empty(list);

        // the search is cleared: only the ones that were on top move
        list.Like([all[20], all[25], all[9], .. all.Where((_, i) => i is not (20 or 25 or 9))]);
        var steps = 0;
        list.CollectionChanged += (_, _) => steps++;
        list.Like(all);
        Assert.Equal(all, list);
        Assert.InRange(steps, 1, 6);
    }

    [Fact]
    public void The_height_of_a_picture_is_read_without_decoding_it()
    {
        var file = Path.GetTempFileName();
        try
        {
            using (var b = new SkiaSharp.SKBitmap(40, 77)) { b.Erase(SkiaSharp.SKColors.Red); using var d = b.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(file, PictureConverter.ToPng(d.ToArray())!); }
            Assert.Equal(77, PictureConverter.HeightOf(file));
            File.WriteAllText(file, "not a picture, but long enough to be one");
            Assert.Equal(0, PictureConverter.HeightOf(file));
            File.WriteAllText(file, "short");
            Assert.Equal(0, PictureConverter.HeightOf(file));
        }
        finally { File.Delete(file); }
    }

    // --- the fast arithmetic against the plain one it stands for

    [Fact]
    public void Fast_reading_gives_the_same_picture_as_the_plain_one()
    {
        var random = new Random(11);
        GrayImage? old = null, relief = null;
        for (var n = 0; n < 60; n++)
        {
            int w = random.Next(1, n % 3 == 0 ? 30 : 200), h = random.Next(1, n % 4 == 0 ? 20 : 120), stride = w * 4 + 4 * random.Next(3), radius = random.Next(1, 40);
            var bgra = new byte[stride * h];
            random.NextBytes(bgra);
            if (n % 2 == 0) for (var i = 0; i < bgra.Length; i++) bgra[i] = (byte)(90 + 60 * Math.Sin(i / 90.0) + bgra[i] / 10);

            var gray = old = GrayImage.FromBgraMin(bgra, w, h, stride, old);            // used again when the size fits
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++) Assert.Equal(new[] { bgra[y * stride + x * 4], bgra[y * stride + x * 4 + 1], bgra[y * stride + x * 4 + 2] }.Min(), gray.Data[y * w + x]);

            foreach (var (gain, floor) in new[] { (2.0, 0.0), (5.0, 55.0) })
            {
                relief = gray.Relief(radius, gain, floor, relief);
                Assert.Equal(Plain(gray, radius, gain, floor), relief.Data);
            }
            var gameHeight = new[] { 720, 1080, 1440, 1600, 2160 }[n % 5];
            var expected = new GrayImage(w, h, Plain(gray, Math.Max(6, gameHeight / 72), 5, 55)).Scale(Math.Clamp(1600.0 / gameHeight, 0.5, 2));
            Assert.Equal(expected.Data.Select(b => (byte)(255 - b)), GrayImage.ForReading(gray.Data, w, h, gameHeight, hard: true).Data);
        }
    }

    private static byte[] Plain(GrayImage p, int radius, double gain, double floor)
    {
        var result = new byte[p.Data.Length];
        for (var y = 0; y < p.Height; y++)
            for (var x = 0; x < p.Width; x++)
            {
                long sum = 0, count = 0;
                for (var by = Math.Max(0, y - radius); by <= Math.Min(p.Height - 1, y + radius); by++)
                    for (var bx = Math.Max(0, x - radius); bx <= Math.Min(p.Width - 1, x + radius); bx++) { sum += p.Data[by * p.Width + bx]; count++; }
                result[y * p.Width + x] = (byte)Math.Clamp((p.Data[y * p.Width + x] - (double)sum / count - floor) * gain, 0, 255);
            }
        return result;
    }

    [Fact]
    public void Looking_does_not_ask_for_new_memory_every_time()
    {
        const int w = 1200, h = 400;
        var bgra = new byte[w * h * 4];
        new Random(2).NextBytes(bgra);
        var gray = GrayImage.FromBgraMin(bgra, w, h, w * 4);
        var relief = gray.Relief(10, 2);
        for (var i = 0; i < 3; i++) { gray = GrayImage.FromBgraMin(bgra, w, h, w * 4, gray); relief = gray.Relief(10, 2, 0, relief); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++) { gray = GrayImage.FromBgraMin(bgra, w, h, w * 4, gray); relief = gray.Relief(10, 2, 0, relief); }
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20 * 20_000);
    }
}
