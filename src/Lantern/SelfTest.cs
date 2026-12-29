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
            Directory.CreateDirectory(Path.Combine(data, "game pictures"));
            foreach (var (i, name) in Roster.Killers.Concat(Roster.Survivors).Concat(PerkTimers.All.Select(p => p.Name)).Index())
                if (GamePictures.Of(name) is { } picture) File.WriteAllBytes(Path.Combine(data, "game pictures", picture + ".png"), Somebody(i, GamePictures.IsPerk(name)));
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
            string[] names = ["home", "maps", "lobby", "chat", "1v1", "timers", "overlays", "perks", "servers", "settings", "safety", "updates"];
            main.LookBox.IsExpanded = true;
            for (var i = 0; i < names.Length; i++)
            {
                main.ShowPage(i);
                await Task.Delay(500);
                Save(main.Root, Path.Combine(folder, names[i] + ".png"));
                if (main.Pages.Children[i] is ScrollViewer { Content: FrameworkElement all }) Save(all, Path.Combine(folder, names[i] + "-all.png"));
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
            await Taught();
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

            // a game in another language: its words are read, taught, and work from then on
            async Task Taught()
            {
                var engine = main.Engine;
                (button.Visibility, button.Text) = (Visibility.Collapsed, "BEREIT");
                (name.Text, realm.Text, banner.Visibility) = ("KOHLETURM", "DAS ANWESEN", Visibility.Visible);
                await Until(() => engine.RecentLines.Any(l => NameText.Key(l) == "KOHLETURM"), 15, "not read: " + string.Join(" | ", engine.RecentLines));
                Need(engine.CurrentMap is null, "known without being taught");
                main.ShowPage(9);
                Need(main.ReadList.Items.Cast<string>().Any(l => NameText.Key(l) == "KOHLETURM"), "not offered");
                main.Teach("Kohleturm", "coal-tower");
                main.Teach("Bereit", TaughtWord.Button);
                Need(main.WordList.Items.Count == 2 && !main.ReadList.Items.Cast<string>().Any(l => NameText.Key(l) == "KOHLETURM"), "not remembered: " + main.TeachNote.Text);
                await Task.Delay(300);
                Save((FrameworkElement)main.SettingsPage.Content, Path.Combine(folder, "settings-taught.png"));
                main.ShowPage(0);
                banner.Visibility = Visibility.Collapsed;
                await Match("KOHLETURM II", "DAS ANWESEN", "coal-tower-ii", button, "lobby in another language");
                engine.Settings.GameWords.Clear();
                engine.WordsChanged();
                button.Text = "READY";
            }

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
                Window? Lines() => Application.Current.Windows.OfType<ChatOverlay>().FirstOrDefault(w => w.IsVisible);
                main.SwitchChat(on: false);                     // what the key does
                Need(!engine.Settings.ChatOn && main.ChatOnBox.IsChecked == false && Lines() is not null, "the key does not switch it off, or does not say so");
                await Until(() => main.ChatState.Text == "Off." && Lines() is null, 10, "the note stays: " + main.ChatState.Text);
                main.SwitchChat(on: true);
                Need(engine.Settings.ChatOn && main.ChatOnBox.IsChecked == true && Lines() is not null, "the key does not switch it on again");
                await Until(() => main.ChatState.Text.StartsWith("New text", StringComparison.Ordinal), 15, "not read after it was switched on again: " + main.ChatState.Text);
                main.ChatOnBox.IsChecked = false;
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
            foreach (var look in Settings.DuelLooks)
            {
                engine.Settings.DuelLook = look;
                engine.RefreshDuel(preview: true);
                await Task.Delay(120);
                var over = Clocks()!;
                Need(over.ActualWidth / over.ActualHeight is var a && Math.Abs(a / DuelBoard.Aspect(look) - 1) < 0.05, $"{look}: {over.ActualWidth:F0} x {over.ActualHeight:F0}");
                File.WriteAllBytes(Path.Combine(folder, $"1v1-{look}.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            }
            engine.Settings.DuelLook = Settings.DuelLooks[0];
            engine.ChangeDuel(d => d.StartOrStop());
            Need(engine.Duel.Score(0) == 1 && engine.Duel.Score(1) == 0, "score");
            main.ShowPage(4);
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "1v1-played.png"));
            main.ShowPage(0);
            engine.Settings.LendKeys = true;
            var before = main.WindowState;
            (game!.WindowState, main.WindowState) = (WindowState.Minimized, WindowState.Minimized);
            await Until(() => keys.All(Free), 6, "the keys are not left to the program in front");
            Need(!Free(engine.Settings.MapKeys), "one with Ctrl and Alt is left, too");
            game.WindowState = WindowState.Normal;
            await Until(() => !keys.Any(Free), 6, "the keys do not come back with the game");
            main.WindowState = before;
            engine.Settings.LendKeys = false;
            Switch(on: false);
            Need(Clocks() is null && keys.All(Free), "switched off, and yet there");
            return "shown, counted, gone; while a clock runs: " + cost;
        });

        await Check("1v1 with the lobby", async () =>
        {
            var engine = main.Engine;
            var (room, invite) = (new List<Wire>(), Invite.Create());
            engine.EnterLobby(invite, host: true, new Wire(room));
            using var friend = new Lobby(invite, "Ben", host: false, new Wire(room));
            friend.Start();
            await Until(() => engine.Lobby!.Players.Count == 2 && friend.Status == LobbyStatus.In, 5, "the friend is not in the lobby");
            main.ShowPage(4);
            main.DuelShareClicked(main, new RoutedEventArgs());
            await Until(() => friend.Duel is not null, 5, "not shared");
            Need(engine is { DuelShared: true, Settings.DuelOn: true } && friend.Duel!.Value.State is { NameA.Length: > 0, NameB: "Ben" }, "names: " + friend.Duel);
            engine.ChangeDuel(d => d.Reset());
            var theirs = new Duel();
            await Until(() => friend.Duel!.Value.State.Score.Sum() == 0, 10, "not cleared");
            theirs.Take(friend.Duel!.Value.State);
            theirs.StartOrStop();
            friend.Share(theirs.State(["Ana", "Ben"]));
            await Until(() => engine.Duel.Running, 5, "their key does nothing here");
            await Task.Delay(2500);
            Need(main.DuelNameABox.Text == "Ana" && (string)main.DuelStartButton.Content == "Stop", "not shown on the page");
            engine.ChangeDuel(d => d.StartOrStop());
            await Until(() => friend.Duel!.Value.State is { Running: false, Turn: 1 }, 10, "my key does nothing there");
            engine.ToggleDuelWindow();
            var window = Application.Current.Windows.OfType<DuelWindow>().Single();
            await Task.Delay(400);
            Save((FrameworkElement)window.Content, Path.Combine(folder, "1v1-window.png"));
            Save((FrameworkElement)main.DuelPage.Content, Path.Combine(folder, "1v1-shared.png"));
            engine.LeaveLobby();
            Need(!engine.DuelShared && (string)main.DuelShareButton.Content == "Go to the lobby", "still shared without a lobby");
            main.DuelOnBox.IsChecked = false;
            main.DuelClicked(main, new RoutedEventArgs());
            Need(!Application.Current.Windows.OfType<DuelWindow>().Any(), "its window stays");
            main.ShowPage(0);
            return "keys work both ways";
        });

        await Check("three players, the winner stays", async () =>
        {
            var engine = main.Engine;
            var (room, invite) = (new List<Wire>(), Invite.Create());
            engine.EnterLobby(invite, host: true, new Wire(room));
            using var friend = new Lobby(invite, "Ben", host: false, new Wire(room));
            friend.Start();
            await Until(() => engine.Lobby!.Players.Count == 2, 5, "the friend is not in the lobby");
            main.ShowPage(4);
            main.DuelPlayersBox.SelectedIndex = 1;
            Need(engine.Duel.Players == 3 && main.DuelNameCBox.IsVisible && !main.DuelNameDBox.IsVisible, "no third player");
            (main.DuelNameABox.Text, main.DuelNameBBox.Text, main.DuelNameCBox.Text) = ("Ana", "Ben", "Cy");
            main.DuelShareClicked(main, new RoutedEventArgs());
            engine.ChangeDuel(d => d.Reset());
            foreach (var pause in new[] { 100, 400 })
            {
                engine.ChangeDuel(d => d.StartOrStop());
                await Task.Delay(pause);
                engine.ChangeDuel(d => d.StartOrStop());
            }
            Need(engine.Duel.Change == (2, 0) && main.DuelLine.Text.Contains("Cy comes in for Ana", StringComparison.Ordinal), "line: " + main.DuelLine.Text);
            await Until(() => friend.Duel?.State.Rounds.Length == 2, 20, "the round did not arrive");
            Need(friend.Duel!.Value.State is { Names: ["Ana", "Ben", "Cy"], Order: [0, 1, 2], Wins: [0, 1, 0] }, "arrived as " + friend.Duel);
            await Task.Delay(300);
            Save((FrameworkElement)main.DuelPage.Content, Path.Combine(folder, "1v1-three.png"));
            engine.ChangeDuel(d => d.StartOrStop());
            Need(engine.Duel.On(0) == 2 && engine.Duel.On(1) == 1, "the wrong one left");
            engine.LeaveLobby();
            main.DuelPlayersBox.SelectedIndex = 0;
            Need(engine.Duel.Players == 2 && engine.Settings.DuelPlayers == 2 && !main.DuelNameCBox.IsVisible, "still three");
            main.DuelOnBox.IsChecked = false;
            main.DuelClicked(main, new RoutedEventArgs());
            main.ShowPage(0);
            return "took turns, also for the friend";
        });

        await Check("still in the lobby after closing", async () =>
        {
            var engine = main.Engine;
            var (room, invite) = (new List<Wire>(), Invite.Create());
            engine.EnterLobby(invite, host: true, new Wire(room));
            using var friend = new Lobby(invite, "Ben", host: false, new Wire(room));
            friend.Start();
            await Until(() => friend.Status == LobbyStatus.In && engine.Settings.Seat is { Players.Length: 2 }, 5, "not written down");
            Need(engine.Settings.Seat!.Code != invite.Code && Vault.Open(engine.Settings.Seat.Code) == invite.Code, "the code is not encrypted");
            engine.PauseLobby();
            await Until(() => friend.WithoutHost, 5, "the friend does not see that the host is away");
            engine.Save();
            Need(Settings.Load(Path.Combine(data, "settings.json")).Seat is { Host: true }, "not in the file");
            engine.ReturnToLobby(new Wire(room));
            await Until(() => !friend.WithoutHost && engine.Lobby!.Players is [_, { Name: "Ben", Away: false }], 20, "not back together");
            main.ShowPage(2);
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "lobby-in.png"));
            main.ShowPage(0);
            engine.LeaveLobby();
            await Until(() => friend.Status == LobbyStatus.Closed, 5, "not ended");
            Need(engine.Settings.Seat is null, "would come back to a lobby that is over");
            return "away, and back in the same place";
        });

        await Check("large map", async () =>
        {
            var engine = main.Engine;
            engine.ToggleBigMap();
            var game = GameWindow.From(GameWindow.Stand)!.Bounds;
            var overlay = Overlay();
            Need(engine.IsBig && overlay is { IsVisible: true }, "not shown");
            await Task.Delay(400);
            var at = Spots.Of(overlay!)!.Rect;
            Need(at.Height > game.Height * 0.7 && Math.Abs(at.X + at.Width / 2 - (game.X + game.Width / 2)) < 12, $"not large in the middle: {at} in {game}");
            File.WriteAllBytes(Path.Combine(folder, "map-large.png"), Shot.Take(game)!.ToPng());
            engine.ToggleBigMap();
            Need(!engine.IsBig && engine.CurrentMap is null, "was hidden before, and is not again");
            var none = Settings.UsualMapKeys;
            Need(main.BigMapKeysButton.Content is "No key", "has a key that nobody chose");
            Need(main.NewKeys(main.BigMapKeysButton, Shortcut.Parse(none)).Contains("something else", StringComparison.Ordinal), "the same keys twice");
            main.NewKeys(main.BigMapKeysButton, Shortcut.Parse("Ctrl+Alt+B"));
            Need(engine.Settings.BigMapKeys == "Ctrl+Alt+B", "not taken: " + main.KeysNote.Text);
            main.NoKeys(main.BigMapKeysButton);
            Need(engine.Settings.BigMapKeys.Length == 0 && main.BigMapKeysButton.Content is "No key", "the key stays");
            return "large, and back";
        });

        await Check("setup check and shared words", async () =>
        {
            main.ShowPage(0);
            main.SetupClicked(main, new RoutedEventArgs());
            var rows = main.SetupList.Items.Cast<SetupRow>().ToList();
            Need(rows.Count == 7 && rows[0].Text == "Found." && rows[1].Text.Contains("can see", StringComparison.Ordinal) && rows[4].Text.StartsWith("Read ", StringComparison.Ordinal), string.Join(" | ", rows.Select(r => r.Text)));
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "setup.png"));
            main.SetupClicked(main, new RoutedEventArgs());
            var words = main.Engine.Settings.GameWords;
            words.Add(new TaughtWord("KOHLETURM", "coal-tower"));
            main.ShareWordsClicked(main, new RoutedEventArgs());
            words.Clear();
            main.TakeWordsClicked(main, new RoutedEventArgs());
            Need(words is [{ Means: "coal-tower" }], main.ShareWordsNote.Text);
            words.Clear();
            main.Engine.WordsChanged();
            main.Engine.Ring();                                 // without a sound device nothing may happen
            return "all lines there, words copied and taken";
        });

        await Check("map draw, profiles, shrine", async () =>
        {
            var (engine, s) = (main.Engine, main.Engine.Settings);
            main.ShowPage(4);
            s.DrawPool = ["coal-tower", "dead-sands"];
            main.Ban(MapCatalog.ById("dead-sands")!);
            Need(main.DrawList.Items.Cast<DrawRow>().Count(r => r.Text.StartsWith('✕')) == 1, "ban: " + main.DrawNote.Text);
            main.Ban(MapCatalog.ById("coal-tower")!);
            Need(main.DrawNote.Text == "One map has to be left.", "bans the last one");
            main.DrawClicked(main, new RoutedEventArgs());
            Need(main.DrawnText.Text == "Coal Tower" && engine.CurrentMap?.Id == "coal-tower", "drawn: " + main.DrawnText.Text);
            await Task.Delay(300);
            Save((FrameworkElement)main.DuelPage.Content, Path.Combine(folder, "1v1-draw.png"));
            engine.HideMap(byUser: true);
            s.DrawPool = ["dead-sands"];
            main.ShowPage(0);
            main.ShowPage(4);
            Need(main.DrawNote.Text.StartsWith("All of these", StringComparison.Ordinal) && !main.DrawButton.IsEnabled, "all banned: " + main.DrawNote.Text);
            s.DrawPool = null;

            main.ShowPage(0);
            (s.MapSize, s.MapStyle) = (50, "empty");
            main.ProfileBox.Text = "1v1";
            main.KeepProfileClicked(main, new RoutedEventArgs());
            Need(main.ProfileList.Items.Cast<ProfileRow>().Single().Text == "✓ 1v1", "not kept: " + main.ProfileNote.Text);
            (s.MapSize, s.MapStyle) = (38, "classic");
            main.UseProfile(s.Profiles[0]);
            Need(s is { MapSize: 50, MapStyle: "empty" } && (int)main.SizeSlider.Value == 50 && ((ComboBoxItem)main.StyleBox.SelectedItem).Tag is "empty", "not used");

            s.NewsOn = true;
            main.ShowNews(new News([new("Boil Over", "Kate Denson")], DateTimeOffset.Now.AddDays(3), [new("BONE CHILL", DateTimeOffset.Now.AddDays(-3), DateTimeOffset.Now.AddDays(9))]));
            Need(main.NewsShrine.Text.Contains("Boil Over  (Kate Denson)", StringComparison.Ordinal) && main.NewsEvents.Text.Contains("BONE CHILL, until", StringComparison.Ordinal), main.NewsShrine.Text + main.NewsEvents.Text);
            await Task.Delay(300);
            Save((FrameworkElement)main.HomePage.Content, Path.Combine(folder, "home-profiles.png"));
            s.NewsOn = false;

            main.ShowPage(1);
            s.HideOldLayouts = true;
            main.Search.Text = "coal";
            var hidden = main.MapList.Items.Cast<MapRow>().Where(r => r.Fits == Visibility.Visible).Select(r => r.Map.Id).ToList();
            Need(hidden is ["coal-tower"], "old layouts: " + string.Join(", ", hidden));
            s.HideOldLayouts = false;
            main.Search.Clear();
            await Task.Delay(300);
            Save(main.Root, Path.Combine(folder, "maps-custom.png"));
            (s.MapSize, s.MapStyle) = (38, "classic");
            s.Profiles.Clear();
            engine.RefreshMap();
            main.ShowPage(0);
            return "banned, drawn, switched over and shown";
        });

        await Check("bans in the lobby, countdown, perks", async () =>
        {
            var (engine, s) = (main.Engine, main.Engine.Settings);
            var (room, invite) = (new List<Wire>(), Invite.Create());
            engine.EnterLobby(invite, host: true, new Wire(room));
            using var friend = new Lobby(invite, "Ben", host: false, new Wire(room));
            friend.Start();
            await Until(() => engine.Lobby!.Players.Count == 2 && friend.Status == LobbyStatus.In, 5, "the friend is not in the lobby");
            main.ShowPage(4);
            s.DrawPool = ["coal-tower", "dead-sands", "rancid-abattoir"];
            main.Ban(MapCatalog.ById("dead-sands")!);
            await Until(() => friend.Draw?.AnyBans == true, 10, "the ban did not arrive");
            var me = friend.Players.Single(p => p.IsMe).Id;
            friend.Share(friend.Draw!.Ban(MapCatalog.ById("coal-tower")!, me), anew: false);
            await Until(() => main.DrawList.Items.Cast<DrawRow>().Any(r => r.Text == "✕ Coal Tower  (Ben)"), 10, "their ban is not shown: " + main.DrawNote.Text);
            main.Ban(MapCatalog.ById("coal-tower")!);
            Need(main.DrawNote.Text.Contains("banned by Ben", StringComparison.Ordinal), "takes back what is not mine: " + main.DrawNote.Text);
            main.DrawClicked(main, new RoutedEventArgs());
            await Until(() => friend.Draw!.Drawn == "rancid-abattoir", 10, "the drawn map did not arrive");
            await Task.Delay(300);
            Save((FrameworkElement)main.DuelPage.Content, Path.Combine(folder, "1v1-draw-lobby.png"));
            engine.HideMap(byUser: true);

            main.DuelOnBox.IsChecked = true;
            main.DuelClicked(main, new RoutedEventArgs());
            engine.Duel.Reset();
            engine.Duel.CountDown = true;
            engine.ChangeDuel(d => d.StartOrStop());
            await Task.Delay(300);
            Need(engine.Duel.Count == 3 && (string)main.DuelStartButton.Content == "Cancel", "not counted down: " + engine.Duel.Count);
            File.WriteAllBytes(Path.Combine(folder, "1v1-countdown.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            await Until(() => engine.Duel.Count == 0 && engine.Duel.Time(0) > TimeSpan.Zero, 6, "does not start");
            engine.ChangeDuel(d => d.Reset());
            engine.Duel.CountDown = false;
            main.DuelOnBox.IsChecked = false;
            main.DuelClicked(main, new RoutedEventArgs());

            Build? theirs = null;
            friend.BuildRolled += (_, b) => theirs = b;
            engine.Perks = new PerkBook { Loaded = DateTime.UtcNow, Perks = [.. Enumerable.Range(1, 300).Select(i => new Perk($"Perk {i}", i % 2 == 0)), new Perk("Boil Over", false)] };
            main.ShowPage(7);
            main.Roll();
            await Until(() => theirs?.Perks.Length == 4, 10, "the roll did not arrive");
            Need(main.RollText.Text == string.Join("\n", theirs!.Perks), "shows another roll: " + main.RollText.Text);
            friend.Tell(new Build(true, ["Hubris", "Corrupt Intervention"]));
            await Until(() => main.RollNote.Text.Contains("Ben, killer: Hubris", StringComparison.Ordinal), 10, "their roll is not shown: " + main.RollNote.Text);
            s.PerksWanted.Add("Boil Over");
            main.ShowNews(new News([new("Boil Over", "Kate Denson")], DateTimeOffset.Now.AddDays(3), []));
            var said = main.TellShrine();
            Need(said?.Contains("Boil Over", StringComparison.Ordinal) == true && main.TellShrine() is null, "told: " + said);
            main.PerkSearch.Text = "boil";
            Need(main.PerkList.Items.Cast<PerkRow>().Single() is { Name: "Boil Over", Own: true, Wanted: true }, "search");
            main.PerkSearch.Clear();
            await Task.Delay(300);
            Save((FrameworkElement)main.PerksPage.Content, Path.Combine(folder, "perks-rolled.png"));
            engine.LeaveLobby();
            Need(!main.RollNote.Text.Contains("Ben", StringComparison.Ordinal), "their roll stays without a lobby");
            s.PerksWanted.Clear();
            s.DrawPool = null;
            main.ShowPage(0);
            return "shared both ways, counted down, rolled, told once";
        });

        await Check("servers page", async () =>
        {
            main.ShowPage(8);
            main.ShowServersSample();
            await Task.Delay(100);
            var page = (FrameworkElement)main.ServersPage.Content;
            Save(page, Path.Combine(folder, "servers-filled.png"));
            Need(GameWindow.Number() == Environment.ProcessId, "the number of the window's program: " + GameWindow.Number());
            main.ShowPage(0);
            return "drawn";
        });

        await Check("timers", async () =>
        {
            var engine = main.Engine;
            TimersOverlay? Shown() => Application.Current.Windows.OfType<TimersOverlay>().FirstOrDefault(w => w.IsVisible);
            engine.ToggleTimer(0);
            Need(engine.TimerLeft(0) is null && Shown() is null, "off, and yet there");
            main.TimersOnBox.IsChecked = true;
            main.TimersClicked(main, new RoutedEventArgs());
            Need(Shown() is not null, "not shown for a try");
            (engine.Settings.Timers[0].Name, engine.Settings.Timers[1].Seconds, engine.Settings.Timers[2].Name) = ("Basement", 2, "Decisive Strike");
            engine.ToggleTimer(0);
            engine.ToggleTimer(1);
            await Task.Delay(1200);
            Need(Shown() is not null && engine.TimerLeft(0) < TimeSpan.FromSeconds(59.5), "does not run");
            foreach (var look in Settings.TimerLooks.Reverse())
            {
                engine.Settings.TimersLook = look;
                engine.RefreshTimers(preview: true);
                await Task.Delay(look == "Icons" ? 1200 : 150);
                File.WriteAllBytes(Path.Combine(folder, $"timers-{look}.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            }
            engine.RefreshTimers(preview: false);
            engine.ToggleTimer(0);
            await Until(() => Shown() is null, 8, "stays although none runs");
            main.TimerAddBox.SelectedIndex = 3;
            main.ShowPage(5);
            for (var i = 0; i < Timers.Most; i++) main.AddTimerClicked(main, new RoutedEventArgs());
            Need(engine.Settings.Timers.Count == Timers.Most && engine.Settings.Timers[^1] is { Name: "Decisive Strike", Seconds: 60, Keys: "" } && !main.TimerAddButton.IsEnabled, "not added");
            engine.ToggleTimer(11);
            engine.ToggleTimer(4);
            await Task.Delay(400);
            File.WriteAllBytes(Path.Combine(folder, "timers-many.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            Save((FrameworkElement)main.TimersPage.Content, Path.Combine(folder, "timers-added.png"));
            while (engine.Settings.Timers.Count > Timers.Fewest)
                main.TimerRows.Children.OfType<Button>().Last(b => b.Content is "×").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Need(engine.TimerLeft(4) is null && engine.TimerLeft(11) is null, "a removed timer runs on");
            main.ShowPage(0);
            main.TimersOnBox.IsChecked = false;
            main.TimersClicked(main, new RoutedEventArgs());
            return "shown while they run";
        });

        await Check("overlays", async () =>
        {
            var boards = main.Engine.Settings.Boards;
            BoardWindow[] Windows() => [.. Application.Current.Windows.OfType<BoardWindow>().Where(w => w.IsVisible)];
            Need(Windows().Length == 0, "one is there although all are off");
            var front = Native.GetForegroundWindow();
            main.ShowPage(6);
            main.DoBoard("killer.win");
            main.DoBoard("winloss.win");
            boards.Edit(d =>
            {
                (d.CupA, d.CupB, d.NameA, d.NameB, d.ScoreA) = ("Night Shift", "Pallet Club", "Ana", "Ben", 2);
                d.Rounds = [new("The Nurse", "Coal Tower", 0), new("The Hillbilly", "Dead Dawg Saloon", null)];
                d.Teams = [new("Night Shift", Path.Combine(data, "callouts", "classic", "dead-sands.png")), new("Pallet Club", "")];
                (d.CastA, d.CastB, d.CastKiller, d.CastMap, d.CastHooks, d.CastGens) = ("Night Shift", "Pallet Club", "The Oni", "Ormond", 5, 2);
                (d.LadderName, d.LadderRank, d.LadderRating, d.LadderWins, d.LadderLosses, d.LadderOther) = ("Ana", "Iridescent", 1840, 31, 12, "Ben");
                (d.EventTitle, d.EventAt) = ("Cup night", DateTime.Now.AddDays(2).AddHours(3));
                (d.KillerCount.Best, d.KillerCount.Record) = (12, 40);
            });
            foreach (var (i, kind) in Boards.Kinds.Index())
            {
                main.BoardList.SelectedIndex = i;
                main.BoardOnBox.IsChecked = true;
                main.BoardOnClicked(main, new RoutedEventArgs());
                await Task.Delay(120);
                Need(main.BoardFields.Children.Count > 0 && main.BoardStage.Child is not null, "nothing to set for " + kind);
                Save(main.BoardParts, Path.Combine(folder, $"overlay-{kind}.png"));
            }
            Need(Windows().Length == Boards.Kinds.Length - 1, "not all are shown: " + Windows().Length);
            Need(Application.Current.Windows.OfType<CrossOverlay>().Any(w => w.IsVisible), "no crosshair");
            Need(Native.GetForegroundWindow() == front, "one took the focus");
            foreach (var w in Windows())
            {
                var style = Native.GetWindowLongPtrW(new WindowInteropHelper(w).Handle, Native.ExStyle);
                Need((style & Native.ExToolWindow) == 0 && (style & Native.ExNoActivate) != 0 && (style & Native.ExTransparent) == 0, w.Title + ": style " + style);
                Need(w.ActualWidth > 40 && w.ActualHeight > 20, $"{w.Title}: {w.ActualWidth} x {w.ActualHeight}");
            }
            File.WriteAllBytes(Path.Combine(folder, "overlays-screen.png"), Shot.Take(new PixelRect(0, 0, (int)SystemParameters.PrimaryScreenWidth, (int)SystemParameters.PrimaryScreenHeight))!.ToPng());

            main.DoBoard("killer.win");
            Need(boards.Data.KillerCount.Now == 2, "not counted: " + boards.Data.KillerCount.Now);
            var streak = Windows().Single(w => w.Title == "Lantern Killer streak");
            (boards.Frame(BoardKind.KillerStreak).X, boards.Frame(BoardKind.KillerStreak).Y, boards.Frame(BoardKind.KillerStreak).Locked) = (300, 200, true);
            await Task.Delay(100);
            main.FillBoards();
            Need(streak.PointToScreen(new Point()) == new Point(300, 200), "is somewhere else: " + streak.PointToScreen(new Point()));
            Need((Native.GetWindowLongPtrW(new WindowInteropHelper(streak).Handle, Native.ExStyle) & Native.ExTransparent) != 0, "clicks do not go through");

            main.NewKeys(main.BoardKeyRows.Children.OfType<Button>().First(), Shortcut.Parse("Ctrl+Alt+9"));
            Need(boards.Keys.ContainsValue("Ctrl+Alt+9"), "the key is not kept");
            main.NoKeys(main.BoardKeyRows.Children.OfType<Button>().First());
            Need(boards.Keys.Count == 0, "the key stays");

            main.BoardList.SelectedIndex = Array.IndexOf(Boards.Kinds, BoardKind.KillerWheel);
            await main.SpinBoard(BoardKind.KillerWheel);
            Need(boards.Data.KillerWheel.Picks.Count == 1, "nobody picked");
            await Task.Delay(300);
            Save(main.BoardParts, Path.Combine(folder, "overlay-wheel-picked.png"));

            // every theme, for the kinds that are laid out differently
            var all = new WrapPanel { Width = 1500, Background = new LinearGradientBrush(Color.FromRgb(58, 74, 64), Color.FromRgb(26, 36, 34), 45) };
            foreach (var theme in BoardTheme.All)
                foreach (var kind in new[] { BoardKind.KillerStreak, BoardKind.Broadcast, BoardKind.StreakText, BoardKind.WinLoss })
                {
                    var view = new BoardView { Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left };
                    view.Show(kind, boards.Data, new BoardFrame { Theme = theme.Name }, DateTime.Now);
                    all.Children.Add(view);
                }
            all.Measure(new Size(1500, double.PositiveInfinity));
            all.Arrange(new Rect(all.DesiredSize));
            all.UpdateLayout();
            Save(all, Path.Combine(folder, "themes.png"));

            foreach (var kind in Boards.Kinds) boards.Frame(kind).On = kind == BoardKind.KillerStreak;
            async Task<double> Busy(string? theme)
            {
                boards.Frame(BoardKind.KillerStreak).On = theme is not null;
                boards.Frame(BoardKind.KillerStreak).Theme = theme ?? "Classic";
                main.FillBoards();
                main.ShowPage(0);
                await Task.Delay(500);
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                var from = me.TotalProcessorTime;
                await Task.Delay(3000);
                me.Refresh();
                return (me.TotalProcessorTime - from).TotalMilliseconds / 30;
            }
            var cost = new List<string>();
            foreach (var theme in new[] { null, "Slate", "Classic", "Orbit", "Badges in turn", "Fire" }) cost.Add($"{theme ?? "none"} {await Busy(theme):F1}%");

            boards.Frame(BoardKind.KillerStreak).On = false;
            main.ShowPage(6);
            Need(!Application.Current.Windows.OfType<BoardWindow>().Any() && !Application.Current.Windows.OfType<CrossOverlay>().Any(), "one stays");
            main.ShowPage(0);
            return $"all shown, counted, turned; one overlay costs of a processor core: {string.Join(", ", cost)}";
        });

        await Check("quick phrases and problem report", async () =>
        {
            var s = main.Engine.Settings;
            var phrase = s.Phrases![0];
            phrase.Keep("Polish", s.Language, new Reply("dobra gra", "good game"));
            main.ReplyLanguageBox.SelectedItem = "Polish";
            await main.SayPhrase(phrase);
            Need(Clipboard.GetText() == "dobra gra" && main.ReplyBox.Text == phrase.Text, "phrase: " + main.ReplyNote.Text);
            Need(main.PhraseKeyRows.Children.OfType<Button>().All(b => b.Content is "No key"), "a phrase has a key that nobody chose");
            main.PhraseKeysBox.IsExpanded = true;
            main.NewKeys(main.PhraseKeyRows.Children.OfType<Button>().First(), Shortcut.Parse("Ctrl+Alt+1"));
            Need(phrase.Keys == "Ctrl+Alt+1", "not taken");
            await Task.Delay(200);
            Save((FrameworkElement)main.HomePage.Content, Path.Combine(folder, "home-phrases.png"));
            main.ReplyBox.Text = "something half written";
            Clipboard.SetText("-");
            await main.CopyPhrase(phrase);
            await Task.Delay(200);
            Need(Clipboard.GetText() == "dobra gra" && main.ReplyBox.Text == "something half written", "by its key: " + main.ReplyNote.Text);
            Need(Application.Current.Windows.OfType<NoteOverlay>().Any(w => w.IsVisible), "does not say so over the game");
            File.WriteAllBytes(Path.Combine(folder, "phrase-overlay.png"), Shot.Take(GameWindow.From(GameWindow.Stand)!.Bounds)!.ToPng());
            await Until(() => !Application.Current.Windows.OfType<NoteOverlay>().Any(w => w.IsVisible), 6, "the note stays");
            main.NoKeys(main.PhraseKeyRows.Children.OfType<Button>().First());
            main.PhraseKeysBox.IsExpanded = false;
            main.ReplyBox.Clear();
            s.GeminiKey = Vault.Lock("a-very-secret-key");
            main.ReportClicked(main, new RoutedEventArgs());
            s.GeminiKey = "";
            var report = Clipboard.GetText();
            File.WriteAllText(Path.Combine(folder, "report.txt"), report);
            Need(report.Contains("Lantern: ", StringComparison.Ordinal) && report.Contains("key saved", StringComparison.Ordinal) && !report.Contains("a-very-secret-key", StringComparison.Ordinal), report);
            Need(!report.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase), "the user's name is in it");
            return "copied";
        });

        await Check("bug report is only copied while sending is off", async () =>
        {
            main.ShowPage(1);
            main.ShowPage(9);
            main.TrayBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Need(!main.Engine.Settings.SendReports && main.SendReportsBox.IsChecked == false, "sending is on");
            main.ProblemBox.Clear();
            await main.ReportProblem();
            Need(main.ProblemNote.Text.StartsWith("Write", StringComparison.Ordinal), "empty: " + main.ProblemNote.Text);
            main.ProblemBox.Text = $@"no map in C:\Users\{Environment.UserName}\x.png";
            await main.ReportProblem();
            var copied = Clipboard.GetText();
            File.WriteAllText(Path.Combine(folder, "bug-report.txt"), copied);
            Need(copied.StartsWith("Lantern app bug report: no map in …", StringComparison.Ordinal) && copied.Contains("System: Windows ", StringComparison.Ordinal), copied);
            Need(!copied.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase), "the user's name is in it");
            Need(copied.Contains("page MapsPage", StringComparison.Ordinal) && copied.Contains("TrayBox off", StringComparison.Ordinal), "no actions: " + copied);
            Need(main.ProblemNote.Text.StartsWith("Sending is off", StringComparison.Ordinal) && main.ProblemBox.Text.Length > 0, main.ProblemNote.Text);
            Need(main.Engine.Log.Snapshot().All(c => c.Host != GuardedHandler.Reports), "something was sent");
            main.ProblemBox.Clear();
            return "nothing sent";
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
            const string wrote = "good game, that last chase was great";
            var answer = new Reply("打得好，最后那次追逐太精彩了", "well played, that last chase was so exciting");
            var s = main.Engine.Settings;
            main.ReplyBox.Text = wrote;
            main.ShowReply(answer, wrote, "Chinese (Simplified)", s.Language);
            main.ReplyBox.Text = "something else by now";
            main.KeepPhraseClicked(main, new RoutedEventArgs());
            var kept = s.Phrases![^1];
            Need(kept.Text == wrote && kept.In("Chinese (Simplified)", s.Language) == answer, "kept with the wrong text: " + kept.Text);
            main.DropPhraseClicked(new Button { Tag = kept }, new RoutedEventArgs());
            Need(!s.Phrases.Contains(kept), "not removed");
            main.ReplyBox.Text = wrote;
            main.ShowReply(answer, wrote, "Chinese (Simplified)", s.Language);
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

    /// <summary>A relay in this program. Like the real one it hands every text to everybody, the sender included.</summary>
    private sealed class Wire(List<Wire> room) : ILobbyWire
    {
        public event Action<string>? Received;
        public event Action<bool>? Connected;
        public void Start() { room.Add(this); Connected?.Invoke(true); }
        public async Task<bool> SendAsync(string text) { await Task.Yield(); foreach (var w in room.ToArray()) w.Received?.Invoke(text); return true; }
        public void Dispose() => room.Remove(this);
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

    /// <summary>A figure in place of a picture from the game, so that nothing has to be loaded.</summary>
    private static byte[] Somebody(int number, bool perk)
    {
        using var b = new SKBitmap(256, 256);
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { IsAntialias = true, Color = perk ? SKColors.White : SKColor.FromHsl(number * 47 % 360, 45, 55) })
        {
            c.Clear(SKColors.Transparent);
            c.DrawCircle(128, perk ? 128 : 84, 52, p);
            if (!perk) c.DrawRoundRect(48, 146, 160, 140, 60, 60, p);
        }
        using var data = b.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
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
