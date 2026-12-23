using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Lantern;

/// <summary>
/// Lantern.exe --selftest folder: checks the finished program on a real Windows (used by the build before a release).
/// A window of its own plays the game: it shows a map name, then a menu button. No network, no real game.
/// </summary>
internal static class SelfTest
{
    public static async Task<bool> Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var results = new Dictionary<string, string>();
        var good = true;

        async Task Check(string name, Func<Task<string>> what)
        {
            try { results[name] = "ok: " + await what(); }
            catch (Exception e) { results[name] = "FAILED: " + e; good = false; }
        }

        var data = Path.Combine(folder, "data");
        await Check("keys are encrypted by Windows", () =>
        {
            const string key = "test-key-123";
            var stored = Vault.Lock(key);
            Need(!stored.Contains(key) && Vault.Open(stored) == key, "round trip");
            Need(Vault.Open("bm9uc2Vuc2U=") == "", "damaged entry");
            return Task.FromResult("round trip");
        });

        MainWindow? main = null;
        Window? game = null;
        await Check("window opens", async () =>
        {
            foreach (var (id, colour) in new[] { ("coal-tower", SKColors.MediumPurple), ("dead-sands", SKColors.SandyBrown), ("rancid-abattoir", SKColors.SeaGreen) })
                foreach (var style in CalloutLibrary.Styles)
                    new CalloutLibrary(Path.Combine(data, "callouts"), PictureConverter.ToPng).Save(style, MapCatalog.ById(id)!, Drawing(colour));
            // as many as there really are, so that the costs below are real ones; one map stays without
            var classic = Path.Combine(data, "callouts", "classic");
            foreach (var m in MapCatalog.All)
                if (m.Id is not ("the-game" or "coal-tower-ii") && !File.Exists(Path.Combine(classic, m.Id + ".png")))
                    File.Copy(Path.Combine(classic, "dead-sands.png"), Path.Combine(classic, m.Id + ".png"));
            main = new MainWindow(data);
            main.Show();
            await Task.Delay(1500);
            return main.VersionText.Text;
        });
        if (main is null) return Done();

        await Check("cost of the maps page", async () =>
        {
            double Took(Action what) { var w = System.Diagnostics.Stopwatch.StartNew(); what(); main.UpdateLayout(); return w.Elapsed.TotalMilliseconds; }
            var open = Took(() => main.ShowPage(1));
            await Until(() => main.MapList.Items.Count == MapCatalog.All.Count && main.MapList.Items.Cast<MapRow>().All(r => !r.Waits), 20, "small pictures are missing");
            Need(main.MapList.Items.Cast<MapRow>().Single(r => r.Picture is null).Map.Id == "the-game", "a map without its small picture");
            var typed = new List<double>();
            var parts = new Dictionary<string, (double Own, double All)>();
            for (var i = 0; i < 5; i++)
                foreach (var text in new[] { "r", "ra", "ran", "" })
                {
                    var own = 0.0;
                    typed.Add(Took(() => { var w = System.Diagnostics.Stopwatch.StartNew(); main.Search.Text = text; own = w.Elapsed.TotalMilliseconds; }));
                    if (i > 0) parts[text] = (parts.GetValueOrDefault(text).Own + own / 4, parts.GetValueOrDefault(text).All + typed[^1] / 4);
                    await Task.Delay(50);
                }
            results["parts of typing"] = "ok: " + string.Join("; ", parts.Select(p => $"'{p.Key}' {p.Value.Own:F1} of {p.Value.All:F1} ms, {main.Fitting(p.Key)} maps"));
            main.ShowPage(0);
            return $"opens in {open:F0} ms, a typed letter takes {typed.Average():F1} ms (at most {typed.Max():F0}); {Memory()}";
        });

        await Check("pages", async () =>
        {
            main.Add(new ChatMessage("Yuki", "ハロー、よろしく", "Japanese", "hello, nice to meet you"));
            main.Add(new ChatMessage("", "会吃鱼的猫", "Chinese", "cat that eats fish") { IsName = true });
            main.Add(new ChatMessage("Piotr", "dobra gra, dzięki", "Polish", "good game, thanks"));
            var sent = Shot.Take(new PixelRect(0, 0, 520, 200)) ?? throw new InvalidOperationException("no picture of the screen");
            main.ShowPicture(sent, ChatNotes.Picture("Gemini", 0, 0));
            Need(main.PictureCard.IsVisible && main.PictureView.Source is not null, "last picture sent");
            string[] names = ["home", "maps", "lobby", "chat", "1v1", "settings", "safety", "updates"];
            main.LookBox.IsExpanded = true;
            for (var i = 0; i < names.Length; i++)
            {
                main.ShowPage(i);
                await Task.Delay(500);
                Save(main.Root, Path.Combine(folder, names[i] + ".png"));
            }
            Need(main.ChangeList.Items.Count > 0, "changelog");
            main.Search.Text = "ranc";
            var hits = main.MapList.Items.Cast<MapRow>().Where(r => r.Fits == Visibility.Visible).ToList();
            Need(hits is [{ Map.Id: "rancid-abattoir" }] && main.MapList.Items[0] == hits[0], "search");
            main.Search.Clear();
            main.ShowPage(0);
            main.Engine.ChatChanged();
            Need(!main.PictureCard.IsVisible && main.PictureView.Source is null, "the picture of another area stays");
            return "drawn, search works";
        });

        await Check("text recognition is there", () => { Need(main.Engine.CanRead, "Windows has no recognition language installed"); return Task.FromResult("yes"); });

        await Check("map appears and goes away by itself", async () =>
        {
            var name = new TextBlock { Text = "COAL TOWER II", FontFamily = new FontFamily("Segoe UI Light"), FontSize = 34, Foreground = new SolidColorBrush(Color.FromRgb(215, 215, 215)) };
            var realm = new TextBlock { Text = "THE MACMILLAN ESTATE", FontSize = 18, Foreground = new SolidColorBrush(Color.FromRgb(120, 120, 120)) };
            var banner = new StackPanel { Children = { name, new Border { Height = 1, Width = 460, Background = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Left }, realm }, Margin = new Thickness(60, 0, 0, 90), VerticalAlignment = VerticalAlignment.Bottom };
            var button = new TextBlock { Text = "CONTINUE", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 60, 60), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
            var list = new StackPanel { Margin = new Thickness(60, 290, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
            foreach (var entry in new[] { "RIFT PASS", "QUESTS", "STORE", "QUIT [ESC]" })
                list.Children.Add(new TextBlock { Text = entry, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(190, 190, 190)), Margin = new Thickness(0, 0, 0, 62) });
            game = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 0, Top = 0, Width = 1000, Height = 700, Topmost = true, Background = Scenery(), Content = new Grid { Children = { banner, button, list } } };
            game.Show();
            var handle = new WindowInteropHelper(game).Handle;
            GameWindow.Stand = handle;

            await Until(() => main.Engine.CurrentMap?.Id == "coal-tower-ii", 15, "map was not recognised");
            await Until(() => Overlay() is { IsVisible: true }, 5, "overlay is not visible");
            var overlay = Overlay()!;
            var h = new WindowInteropHelper(overlay).Handle;
            var ex = Native.GetWindowLongPtrW(h, Native.ExStyle);
            Need((ex & Native.ExTransparent) != 0 && (ex & Native.ExNoActivate) != 0, "overlay must let clicks through");
            await Task.Delay(600);
            File.WriteAllBytes(Path.Combine(folder, "overlay.png"), Shot.Take(GameWindow.From(handle)!.Bounds)!.ToPng());

            main.Engine.ToggleMap();
            Need(!overlay.IsVisible, "shortcut hides");
            await Task.Delay(2500);
            Need(main.Engine.CurrentMap is null, "stays hidden after the shortcut although the name is still on screen");
            main.Engine.ToggleMap();
            Need(overlay.IsVisible, "shortcut shows again");

            banner.Visibility = Visibility.Collapsed;
            await Task.Delay(2500);
            Need(main.Engine.CurrentMap is not null, "stays during the match");
            await Task.Delay(16000);                            // well into the match
            results["cost during a match"] = "ok: " + await Cost(12);
            Need(main.Engine.CurrentMap is not null && overlay.IsVisible, "stays later in the match");
            game.WindowState = WindowState.Minimized;
            var gone = System.Diagnostics.Stopwatch.StartNew();
            await Until(() => !overlay.IsVisible, 10, "minimized: the overlay stays");
            results["overlay goes with a minimized game"] = $"ok: after {gone.ElapsedMilliseconds} ms";
            await Task.Delay(2500);
            Need(main.Engine.Where == Scene.Kind.Match, $"minimized: it is still a match, not {main.Engine.Where}; {main.MapState.Text}");
            Need(!overlay.IsVisible, "minimized: the overlay comes back");
            game.WindowState = WindowState.Normal;
            await Until(() => overlay.IsVisible, 5, "overlay did not come back with the game");
            button.Visibility = Visibility.Visible;
            await Until(() => main.Engine.CurrentMap is null, 15, "map did not go away in the menu");
            Need(!overlay.IsVisible, "overlay hidden");

            // the next match, left early to the main menu; then one that ends in the lobby
            button.Visibility = Visibility.Collapsed;
            await Match("DEAD SANDS", "FORSAKEN BONEYARD", "dead-sands", list, "main menu");
            button.Text = "READY";
            await Match("RANCID ABATTOIR", "COLDWIND FARM", "rancid-abattoir", button, "lobby");
            main.Engine.PickMap(MapCatalog.ById("coal-tower")!);
            await Task.Delay(9500);
            Need(main.Engine.CurrentMap is not null && Overlay() is not { IsVisible: true }, "a map picked in the lobby waits for the match");
            main.Engine.ToggleMap();
            Need(main.Engine.CurrentMap is not null && Overlay() is { IsVisible: true }, "the shortcut shows a map that waits");
            main.Engine.ToggleMap();
            Need(main.Engine.CurrentMap is null && Overlay() is not { IsVisible: true }, "and hides it again");
            await Chat();
            button.Visibility = Visibility.Collapsed;
            return "recognised, shown, hidden after the match, in the main menu and in the lobby";

            // the chat is looked at like in the game, but the pause before the next picture is an hour: nothing can be sent
            async Task Chat()
            {
                var engine = main.Engine;
                static T At<T>(T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }
                static SolidColorBrush Grey(byte v) => new(Color.FromRgb(v, v, v));
                static TextBlock Line(string text) => new() { Text = text, FontSize = 15, Foreground = Grey(215) };
                var bar = new Canvas
                {
                    Children =
                    {
                        At(new Border { Width = 348, Height = 41, Background = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)) }, 626, 282),
                        At(new System.Windows.Shapes.Ellipse { Width = 28, Height = 20, Stroke = Grey(150), StrokeThickness = 2.5 }, 640, 292),
                        new System.Windows.Shapes.Line { X1 = 645, Y1 = 309, X2 = 643, Y2 = 314, Stroke = Grey(150), StrokeThickness = 2.5 },
                        At(new TextBlock { Text = "Enter text...", FontSize = 15, Foreground = Grey(150) }, 678, 292),
                    },
                };
                var chat = new Canvas
                {
                    Children =
                    {
                        At(new Border { Width = 360, Height = 270, Background = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0)) }, 620, 60), bar,
                        At(Line("Ana: hello everyone"), 634, 210), At(Line("Bo: have a good day"), 634, 232),
                    },
                };
                ((Grid)game!.Content).Children.Add(chat);
                (engine.Settings.ChatOn, engine.Settings.GeminiKey, engine.Settings.ChatArea) = (true, Vault.Lock("not a real key"), new Area(0.62, 60 / 700.0, 0.36, 240 / 700.0));
                engine.ChatChanged();
                engine.Budget.Refused(DateTime.Now, TimeSpan.FromHours(1));
                await Until(() => main.ChatState.Text.StartsWith("New text", StringComparison.Ordinal), 15, "the chat was not read");
                results["cost in a lobby with chat"] = "ok: " + await Cost(8);
                bar.Visibility = Visibility.Collapsed;
                await Until(() => main.ChatState.Text.StartsWith("Waiting for the chat", StringComparison.Ordinal), 15, "without the bar for typing it is no chat");
                bar.Visibility = Visibility.Visible;
                await Until(() => main.ChatState.Text.StartsWith("New text", StringComparison.Ordinal), 15, "the chat was not read again");
                (engine.Settings.ChatOn, engine.Settings.GeminiKey, engine.Settings.ChatArea) = (false, "", default);
                engine.ChatChanged();
                chat.Visibility = Visibility.Collapsed;
            }

            async Task Match(string title, string place, string id, UIElement menu, string where)
            {
                (name.Text, realm.Text, banner.Visibility) = (title, place, Visibility.Visible);
                await Until(() => main.Engine.CurrentMap?.Id == id && Overlay() is { IsVisible: true }, 15, title + " was not shown");
                banner.Visibility = Visibility.Collapsed;
                await Task.Delay(2500);
                Need(main.Engine.CurrentMap is not null, "stays during the match");
                menu.Visibility = Visibility.Visible;
                await Until(() => main.Engine.CurrentMap is null, 15, "map did not go away in the " + where);
                if (menu != button) menu.Visibility = Visibility.Collapsed;
            }
        });

        await Check("1v1 clocks", async () =>
        {
            var engine = main.Engine;
            DuelOverlay? Clocks() => Application.Current.Windows.OfType<DuelOverlay>().FirstOrDefault(w => w.IsVisible);
            var other = new WindowInteropHelper(new Window());
            other.EnsureHandle();
            bool Free(string keys)
            {
                var k = Shortcut.Parse(keys)!;
                if (!Native.RegisterHotKey(other.Handle, 9, k.Modifiers, k.Code)) return false;
                Native.UnregisterHotKey(other.Handle, 9);
                return true;
            }
            void Switch(bool on) { main.DuelOnBox.IsChecked = on; main.DuelClicked(main, new RoutedEventArgs()); }

            string[] keys = [engine.Settings.DuelKeys, engine.Settings.DuelSwitchKeys, engine.Settings.DuelClearKeys];
            engine.ChangeDuel(d => d.StartOrStop());
            Need(!engine.Duel.Running && Clocks() is null && keys.All(Free), "off, and yet there");
            Switch(on: true);
            Need(!keys.Any(Free), "the keys are not taken: " + main.DuelKeysState.Text);
            await Until(() => Clocks() is not null, 5, "not shown over the game");
            var h = new WindowInteropHelper(Clocks()!).Handle;
            var ex = Native.GetWindowLongPtrW(h, Native.ExStyle);
            Need((ex & Native.ExTransparent) != 0 && (ex & Native.ExNoActivate) != 0, "must let clicks through");
            engine.ChangeDuel(d => d.StartOrStop());
            await Task.Delay(1200);
            var cost = await Cost(4);
            engine.ChangeDuel(d => d.StartOrStop());
            Need(engine.Duel.Time(0) > TimeSpan.FromSeconds(5) && engine.Duel is { Turn: 1, Running: false }, "first run: " + engine.Duel.Time(0));
            engine.ChangeDuel(d => d.StartOrStop());
            await Task.Delay(700);
            File.WriteAllBytes(Path.Combine(folder, "1v1-overlay.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            engine.ChangeDuel(d => d.StartOrStop());
            Need(engine.Duel.Score(0) == 1 && engine.Duel.Score(1) == 0, "score");
            main.ShowPage(4);
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "1v1-played.png"));
            main.ShowPage(0);
            Switch(on: false);
            Need(Clocks() is null && keys.All(Free), "switched off, and yet there");
            return "shown, counted, gone; while a clock runs: " + cost;
        });

        await Check("reply", async () =>
        {
            game!.WindowState = WindowState.Minimized;
            main.Add(new ChatMessage("Mika", "hyvä peli", "Finnish", "good game"));
            Need((string)main.ReplyLanguageBox.SelectedItem == "Finnish", "language of the last message");
            main.Add(new ChatMessage("Lin", "你好", "Chinese", "hello"));
            Need((string)main.ReplyLanguageBox.SelectedItem == "Chinese (Simplified)", "language by another name");
            main.ShowPage(4);
            main.WindowState = WindowState.Minimized;
            await Task.Delay(300);
            main.OpenReply();
            await Task.Delay(500);
            Need(main.WindowState == WindowState.Normal && main.HomePage.IsVisible && main.ReplyBox.IsKeyboardFocused, $"not ready to type: {main.WindowState}, {main.HomePage.IsVisible}, {main.ReplyBox.IsKeyboardFocused}, {main.Engine.Where}");
            main.ReplyBox.Text = "good game, that last chase was great";
            main.ShowReply(new Reply("打得好，最后那次追逐太精彩了", "well played, that last chase was so exciting"), "Chinese (Simplified)");
            Need(Clipboard.GetText() == main.ReplyText.Text, "not copied: " + main.ReplyNote.Text);
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "reply.png"));
            main.OpenReply();
            Need(main.ReplyBox.Text.Length == 0 && !main.ReplyResult.IsVisible, "the last one is still there");
            try { await main.Engine.WriteReply("hi", "Russian"); Need(false, "without a key"); }
            catch (TranslateException e) { Need(e.Problem == TranslateProblem.BadKey, e.Message); }
            game.WindowState = WindowState.Normal;
            return "opened by its shortcut, copied";
        });

        await Check("nothing went online", () =>
        {
            var log = main.Engine.Log.Snapshot();
            Need(log.Length == 0, string.Join(", ", log.Select(l => l.Host)));
            return Task.FromResult("no connection");
        });

        game?.Close();
        GameWindow.Stand = 0;
        await Check("map in its own window", async () =>
        {
            main.Engine.Settings.MapInWindow = true;
            main.Engine.ShowMap(MapCatalog.ById("coal-tower")!);
            var window = Application.Current.Windows.OfType<MapWindow>().Single();
            Need(window.IsVisible && window.HasPicture, "picture");
            main.Engine.ShowMap(MapCatalog.ById("the-game")!);
            Need(!window.HasPicture, "the picture of another map stays");
            main.Engine.ToggleMap();
            Need(!window.IsVisible && main.Engine.CurrentMap is null, "shortcut hides");
            main.Engine.ToggleMap();
            Need(window.IsVisible, "shortcut shows again");
            window.WindowState = WindowState.Maximized;
            await Task.Delay(500);
            var room = Spots.Room(window);
            Need(window.WindowState == WindowState.Normal && Spots.Of(window)!.Rect == room, "as big as the screen: " + Spots.Of(window));
            main.Engine.ToggleMap();
            main.Engine.ToggleMap();
            Need(window.IsVisible, "a big one does not come back");
            var place = new PixelRect(room.X + 90, room.Y + 40, 430, 380);
            Native.Move(new WindowInteropHelper(window).Handle, place);
            await Task.Delay(300);
            window.Close();
            Need(main.Engine.CurrentMap is null, "closing is hiding");
            main.Engine.RefreshMap();
            await Task.Delay(300);
            Need(!Application.Current.Windows.OfType<MapWindow>().Any(), "comes back by itself");
            main.Engine.ShowMap(MapCatalog.ById("coal-tower")!);
            window = Application.Current.Windows.OfType<MapWindow>().Single();
            Need(Spots.Of(window)?.Rect == place, $"left at {place}, came back at {Spots.Of(window)}");
            window.Close();
            main.Engine.Settings.MapInWindow = false;
            return "shown, hidden, closed";
        });
        await Check("folders can be moved", async () =>
        {
            var engine = main.Engine;
            string settings = Path.Combine(folder, "my settings"), pictures = Path.Combine(folder, "my pictures");
            var before = engine.Library.Count("dark");
            await main.UseFolder(settings, pictures: false);
            await main.UseFolder(pictures, pictures: true);
            Need(File.Exists(Path.Combine(settings, "settings.json")) && !File.Exists(Path.Combine(data, "settings.json")), "settings");
            Need(before > 0 && engine.Library.Count("dark") == before && engine.Library.Folder == pictures && !Directory.Exists(Path.Combine(data, "callouts")), "pictures");
            Need(new Places(data).PicturesFolder == pictures, "not remembered");
            await main.UseFolder(engine.Places.DefaultPictures, pictures: true);
            await main.UseFolder(data, pictures: false);
            Need(File.Exists(Path.Combine(data, "settings.json")) && engine.Library.Count("dark") == before, "and back");
            return "there and back";
        });

        await Check("shortcuts can be changed", async () =>
        {
            var s = main.Engine.Settings;
            var other = new WindowInteropHelper(new Window());
            other.EnsureHandle();
            var used = Shortcut.Parse("Ctrl+Shift+F8")!;
            Need(Native.RegisterHotKey(other.Handle, 1, used.Modifiers, used.Code), "test shortcut");
            var said = main.NewKeys(main.MapKeysButton, used);
            Need(s.MapKeys == Settings.UsualMapKeys && said.StartsWith("Another program", StringComparison.Ordinal), "one that is taken: " + said);
            Need(!Native.RegisterHotKey(other.Handle, 2, 3, 'M'), "the old one is given up");
            Native.UnregisterHotKey(other.Handle, 1);
            said = main.NewKeys(main.MapKeysButton, used);
            Need(s.MapKeys == "Ctrl+Shift+F8" && !Native.RegisterHotKey(other.Handle, 1, used.Modifiers, used.Code), said);
            Need(Native.RegisterHotKey(other.Handle, 2, 3, 'M'), "the old one is still held");
            Native.UnregisterHotKey(other.Handle, 2);
            Need(main.MapKeysHint.Text == "Ctrl+Shift+F8", "not shown");
            Need(main.NewKeys(main.ChatKeysButton, used).Contains("something else") && s.ChatKeys == Settings.UsualChatKeys, "the same one twice");
            main.NewKeys(main.MapKeysButton, Shortcut.Parse(Settings.UsualMapKeys));
            await Task.CompletedTask;
            return "changed, refused when taken, and back";
        });

        await Check("start with Windows", () =>
        {
            const string name = "Lantern self-test";
            Autostart.Write(true, true, name);
            var on = Autostart.Read(name);
            Autostart.Write(false, false, name);
            Need(on == (true, true) && Autostart.Read(name) == (false, false), "entry");
            return Task.FromResult("on and off");
        });

        await Check("closing keeps it running by the clock", async () =>
        {
            main.Engine.Settings.CloseToTray = true;
            main.Close();
            await Task.Delay(500);
            Need(!main.IsVisible, "still visible");
            await Task.Delay(8000);
            var hidden = Memory();
            main.Reveal();
            Need(main.IsVisible, "does not come back");
            return "hidden and back; hidden: " + hidden;
        });
        await Check("opens where it was left", async () =>
        {
            Native.Move(new WindowInteropHelper(main).Handle, new PixelRect(20, 10, 900, 600));
            await Task.Delay(300);
            var left = Spots.Of(main);
            main.Quit();
            var w = System.Diagnostics.Stopwatch.StartNew();
            var again = new MainWindow(data);
            again.Show();
            var took = w.ElapsedMilliseconds;
            await Task.Delay(500);
            var there = Spots.Of(again);
            again.Quit();
            Need(left is not null && there == left, $"left at {left}, opened at {there}");
            return $"{there!.Rect}, opened in {took} ms";
        });
        await Check("no errors in the background", () =>
        {
            var file = Path.Combine(data, "errors.txt");
            Need(!File.Exists(file), File.Exists(file) ? File.ReadAllText(file) : "");
            return Task.FromResult("none");
        });
        return Done();

        bool Done()
        {
            File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return good;
        }
    }

    private static string Memory()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return $"{Environment.WorkingSet >> 20} MB in memory, {me.PrivateMemorySize64 >> 20} MB private, {GC.GetGCMemoryInfo().TotalCommittedBytes >> 20} MB of it managed";
    }

    private static async Task<string> Cost(int seconds)
    {
        var (cpu, bytes, full) = (Environment.CpuUsage.TotalTime, GC.GetTotalAllocatedBytes(), GC.CollectionCount(2));
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        return $"{(Environment.CpuUsage.TotalTime - cpu).TotalMilliseconds / seconds:F0} ms of processor time and {(GC.GetTotalAllocatedBytes() - bytes) / 1048576.0 / seconds:F1} MB of garbage a second, " +
            $"{GC.CollectionCount(2) - full} full collections in {seconds} s; {Memory()}";
    }

    private static MapOverlay? Overlay() => Application.Current.Windows.OfType<MapOverlay>().FirstOrDefault();

    private static void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }

    private static async Task Until(Func<bool> ready, int seconds, string otherwise)
    {
        for (var i = 0; i < seconds * 10; i++) { if (ready()) return; await Task.Delay(100); }
        throw new InvalidOperationException(otherwise);
    }

    /// <summary>A restless dark background, so the reading is tested on more than flat colour.</summary>
    private static ImageBrush Scenery()
    {
        const int w = 500, h = 350;
        var random = new Random(7);
        var p = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = 38 + 22 * Math.Sin(x / 17.0) * Math.Cos(y / 11.0) + random.Next(22);
                var i = (y * w + x) * 4;
                (p[i], p[i + 1], p[i + 2], p[i + 3]) = ((byte)(v * 0.6), (byte)v, (byte)(v * 0.8), 255);
            }
        return new ImageBrush(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, p, w * 4)) { Stretch = Stretch.Fill };
    }

    private static byte[] Drawing(SKColor colour)
    {
        using var b = new SKBitmap(1090, 1200);
        b.Erase(new SKColor(40, 42, 66));
        using (var c = new SKCanvas(b)) using (var paint = new SKPaint { Color = colour }) c.DrawRect(145, 145, 800, 873, paint);
        using var image = SKImage.FromBitmap(b);
        using var d = image.Encode(SKEncodedImageFormat.Png, 100);
        return d.ToArray();
    }

    private static void Save(FrameworkElement e, string path)
    {
        var target = new RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(e);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using var f = File.Create(path);
        png.Save(f);
    }
}
