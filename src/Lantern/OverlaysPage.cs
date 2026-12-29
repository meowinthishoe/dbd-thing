using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lantern;

public sealed class BoardRow(BoardKind kind) : INotifyPropertyChanged
{
    public BoardKind Kind => kind;
    public string Name => Boards.Name(kind);
    public Brush Dot { get; private set; } = Brushes.Transparent;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void On(bool on)
    {
        var dot = on ? Look.Good : Brushes.Transparent;
        if (Dot == dot) return;
        Dot = dot;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Dot)));
    }
}

/// <summary>The Overlays page: one list of all boards, and on the right what the chosen one shows, how it looks and its keys.</summary>
public partial class MainWindow
{
    private const string BoardKeysHint = "No key is set until you pick one. The keys work while this overlay is on the screen; \"Show or hide\" always does.";
    private static readonly string[] Swatches = ["#F2A33A", "#E4685D", "#FF6FB5", "#B98CFF", "#63B3FF", "#4FD6C4", "#6BBF7B", "#F4E04D"];

    private readonly BoardDesk _desk;
    private readonly (string Id, BoardKind Kind, string Text, Button Button)[] _boardKeys = [.. Boards.Keyed.Select(k => (k.Id, k.Kind, k.Text, new Button { MinWidth = 150 }))];
    private readonly List<BoardRow> _boardRows = [.. Boards.Kinds.Select(k => new BoardRow(k))];
    private readonly BoardView _boardView = new();
    private readonly CrossView _crossView = new() { Zoom = 3, Width = 420, Height = 190 };
    private readonly HashSet<string> _openParts = [];
    private BoardKind _picked;
    private bool _boardFilling;
    private DateTime _wheelStops;

    private string Scoreboards => Path.Combine(_engine.Places.Home, "scoreboards");

    private BoardFrame BoardFrame => _engine.Settings.Boards.Frame(_picked);

    private void MakeBoards()
    {
        BoardList.ItemsSource = _boardRows;
        BoardThemeBox.ItemsSource = BoardTheme.All.Select(t => t.Name).ToList();
        foreach (var k in _boardKeys) { k.Button.Click += KeysClicked; k.Button.LostKeyboardFocus += KeysLeft; AutomationProperties.SetName(k.Button, $"Shortcut: {Boards.Name(k.Kind)}, {k.Text}"); }
        foreach (var colour in Swatches)
        {
            var b = new Button { Width = 26, Height = 26, Padding = new Thickness(), Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)), ToolTip = colour };
            AutomationProperties.SetName(b, "Colour " + colour);
            b.Click += (_, _) => BoardColourBox.Text = colour;
            BoardColours.Children.Add(b);
        }
        BoardList.SelectedIndex = 0;
        _desk.Ticked += () => { if (_desk.Watched) ShowBoardPreview(); };
        BoardsPage.IsVisibleChanged += (_, _) => { if (BoardsPage.IsVisible) FillBoards(); else Watch(); };
    }

    private void NoteBoard(string text) => (BoardNote.Text, BoardNote.Visibility) = (text, text.Length > 0 ? Visibility.Visible : Visibility.Collapsed);

    private void SetBoardKey(string id, string keys)
    {
        var all = _engine.Settings.Boards.Keys;
        if (keys.Length > 0) all[id] = keys; else all.Remove(id);
    }

    // ---------------------------------------------------------------- what is counted

    /// <summary>One of the buttons or keys.</summary>
    internal void DoBoard(string id)
    {
        var (b, kind) = (_engine.Settings.Boards, _boardKeys.First(k => k.Id == id).Kind);
        NoteBoard("");
        if (id is Boards.SpinKillers or Boards.SpinSurvivors) { _ = SpinBoard(kind); return; }
        if (id == Boards.TakePicture) { KeepScoreboard(); return; }
        if (id.EndsWith(Boards.Show, StringComparison.Ordinal)) { TurnBoard(kind, !b.Frame(kind).On); return; }
        b.Do(id);
        BoardsChanged();
    }

    private void TurnBoard(BoardKind kind, bool on)
    {
        _engine.Settings.Boards.Frame(kind).On = on;
        if (kind == BoardKind.Crosshair) _desk.TryCross();
        UseKeys();                                              // takes its keys, or gives them back
        BoardsChanged();
    }

    /// <summary>More than a word: the fields are made anew, too.</summary>
    private void BoardsChanged()
    {
        _engine.Save();
        FillBoards();
    }

    internal async Task SpinBoard(BoardKind kind)
    {
        if (DateTime.Now < _wheelStops) return;
        var b = _engine.Settings.Boards;
        // both show the names as they are now, and turn from there
        ShowBoards();
        if (b.Spin(kind == BoardKind.KillerWheel, Random.Shared) is not { } spun) { NoteBoard("Nobody is left on the wheel. Put some back below."); return; }
        _wheelStops = DateTime.Now + BoardView.Turning;
        if (_picked == kind) _boardView.Spin(spun.From, spun.Name);
        _desk.Spin(kind, spun.From, spun.Name);
        _engine.Save();
        await Task.Delay(BoardView.Turning + TimeSpan.FromMilliseconds(300));
        if (_quitting) return;
        if (kind == BoardKind.KillerWheel && b.Data is { WheelFromAll: true, WheelDuel: false }) b.Edit(d => d.Killer = spun.Name);
        BoardsChanged();
    }

    /// <summary>What the screen shows of the game, as a file on this PC. Copycat runs need the scoreboard of the match before.</summary>
    private void KeepScoreboard()
    {
        if (GameWindow.Find() is not { InFront: true } game || Shot.Take(game.Bounds) is not { } shot) { NoteBoard("The game is not in front. Give this a key and press it on the scoreboard after a match."); return; }
        try
        {
            Directory.CreateDirectory(Scoreboards);
            File.WriteAllBytes(Path.Combine(Scoreboards, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".png"), shot.ToPng());
            _engine.SayOverGame("Picture of the scoreboard kept");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { NoteBoard("The picture could not be saved."); }
    }

    // ---------------------------------------------------------------- the page

    private void Watch() { _desk.Watched = BoardsPage.IsVisible && _picked == BoardKind.Countdown; _desk.Refresh(); }

    /// <summary>Everything that only shows; nothing somebody may be typing in.</summary>
    private void ShowBoards()
    {
        foreach (var r in _boardRows) r.On(_engine.Settings.Boards.Frame(r.Kind).On);
        ShowBoardPreview();
        Watch();
    }

    private void ShowBoardPreview()
    {
        if (!BoardsPage.IsVisible) return;
        var b = _engine.Settings.Boards;
        if (_picked == BoardKind.Crosshair) _crossView.Set(b.Data.Cross); else _boardView.Show(_picked, b.Data, BoardFrame, DateTime.Now);
    }

    internal void FillBoards()
    {
        ShowBoards();
        if (!BoardsPage.IsVisible) return;
        _boardFilling = true;
        var (b, f) = (_engine.Settings.Boards, BoardFrame);
        BoardsInGameBox.IsChecked = b.OnlyInGame;
        BoardTitle.Text = Boards.Name(_picked);
        BoardHelp.Text = Help(_picked);
        BoardOnBox.IsChecked = f.On;
        BoardStage.Child = _picked == BoardKind.Crosshair ? _crossView : _boardView;
        BoardButtons.Children.Clear();
        foreach (var a in Boards.Actions.Where(a => a.Kind == _picked)) BoardButtons.Children.Add(Press(a.Text, () => DoBoard(a.Id), main: BoardButtons.Children.Count == 0));
        if (BoardButtons.Children.Count > 0)
        {
            var undo = Press("Undo", () => { b.Undo(); BoardsChanged(); });
            undo.IsEnabled = b.CanUndo;
            BoardButtons.Children.Add(undo);
        }
        BoardFields.Children.Clear();
        MakeFields(b.Data);
        BoardThemePart.Visibility = BoardPlacePart.Visibility = _picked == BoardKind.Crosshair ? Visibility.Collapsed : Visibility.Visible;
        BoardThemeBox.SelectedItem = f.Theme;
        BoardColourBox.Text = f.Colour;
        (BoardSizeSlider.Value, BoardOpacitySlider.Value, BoardLockBox.IsChecked) = (f.Size, f.Opacity, f.Locked);
        SayBoardSize();
        var who = Who(b.Data);
        BoardPicturePart.Visibility = who is not null || _picked is BoardKind.KillerWheel or BoardKind.SurvivorWheel ? Visibility.Visible : Visibility.Collapsed;
        BoardPictureBox.IsChecked = f.Picture;
        BoardPictureBox.Content = who is not null ? "Show the picture of the killer or survivor" : "Show pictures while at most 16 are on the wheel";
        BoardOwnPictureButton.Visibility = who is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        BoardOwnPictureButton.Content = $"Own picture for {who}";
        BoardUsualPictureButton.Visibility = who is { Length: > 0 } && b.Pictures.ContainsKey(who) ? Visibility.Visible : Visibility.Collapsed;
        FillBoardKeys();
        _boardFilling = false;
    }

    private void FillBoardKeys()
    {
        BoardKeyRows.Children.Clear();
        BoardKeyRows.RowDefinitions.Clear();
        if (BoardKeyRows.ColumnDefinitions.Count == 0) foreach (var _ in Enumerable.Range(0, 2)) BoardKeyRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var (i, k) in _boardKeys.Where(k => k.Kind == _picked).Index())
        {
            BoardKeyRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = k.Text, Style = (Style)FindResource("Label"), Margin = new Thickness(0, 0, 24, 8) };
            k.Button.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(label, i);
            Grid.SetRow(k.Button, i);
            Grid.SetColumn(k.Button, 1);
            BoardKeyRows.Children.Add(label);
            BoardKeyRows.Children.Add(k.Button);
        }
    }

    private void SayBoardSize() => (BoardSizeText.Text, BoardOpacityText.Text) = ($"Size: {BoardFrame.Size}%", $"Opacity: {BoardFrame.Opacity}%");

    private void BoardPicked(object sender, SelectionChangedEventArgs e)
    {
        if (BoardList.SelectedItem is not BoardRow row || row.Kind == _picked && _boardView.Child is not null) return;
        _picked = row.Kind;
        NoteBoard("");
        FillBoards();
        BoardScroll.ScrollToTop();
    }

    private void BoardsInGameClicked(object sender, RoutedEventArgs e) { _engine.Settings.Boards.OnlyInGame = BoardsInGameBox.IsChecked == true; BoardsChanged(); }
    internal void BoardOnClicked(object sender, RoutedEventArgs e) => TurnBoard(_picked, BoardOnBox.IsChecked == true);
    private void BoardLockClicked(object sender, RoutedEventArgs e) { BoardFrame.Locked = BoardLockBox.IsChecked == true; BoardsChanged(); }
    private void BoardPutBackClicked(object sender, RoutedEventArgs e) { (BoardFrame.X, BoardFrame.Y) = (null, null); BoardsChanged(); }
    private void BoardThemePicked(object sender, SelectionChangedEventArgs e) => Dress(f => f.Theme = BoardTheme.Named(BoardThemeBox.SelectedItem as string).Name);

    /// <summary>Whose picture the board shows; null when it is not about somebody.</summary>
    private string? Who(BoardData d) => _picked switch { BoardKind.KillerStreak or BoardKind.AllKillers => d.Killer, BoardKind.SurvivorStreak => d.Survivor, BoardKind.Broadcast => d.CastKiller, _ => null };

    private void BoardPictureClicked(object sender, RoutedEventArgs e) { BoardFrame.Picture = BoardPictureBox.IsChecked == true; BoardsChanged(); }

    private void BoardOwnPictureClicked(object sender, RoutedEventArgs e)
    {
        if (Who(_engine.Settings.Boards.Data) is not { Length: > 0 } who) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Picture for " + who, Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog(this) != true) return;
        if (Pictures.Load(dialog.FileName, 64) is null) { NoteBoard("That file is not a picture Windows can show."); return; }
        _engine.Settings.Boards.Pictures[who] = dialog.FileName;
        BoardsChanged();
    }

    private void BoardUsualPictureClicked(object sender, RoutedEventArgs e)
    {
        if (Who(_engine.Settings.Boards.Data) is { } who) _engine.Settings.Boards.Pictures.Remove(who);
        BoardsChanged();
    }

    private void BoardColourTyped(object sender, TextChangedEventArgs e)
    {
        var good = BoardColourBox.Text.Length == 0 || BoardFrame.IsColour(BoardColourBox.Text);
        BoardColourBox.Foreground = good ? (Brush)FindResource("Ink") : Look.Bad;
        if (good) Dress(f => f.Colour = BoardColourBox.Text);
    }

    private void BoardSlid(object sender, RoutedPropertyChangedEventArgs<double> e) => Dress(f => (f.Size, f.Opacity) = ((int)BoardSizeSlider.Value, (int)BoardOpacitySlider.Value));

    private void Dress(Action<BoardFrame> what)
    {
        if (_boardFilling || _loading) return;
        what(BoardFrame);
        if (_picked == BoardKind.Crosshair) _desk.TryCross();
        SayBoardSize();
        _engine.SaveSoon();
        ShowBoards();
    }

    private void BoardLookForAllClicked(object sender, RoutedEventArgs e)
    {
        foreach (var f in Boards.Kinds.Select(_engine.Settings.Boards.Frame)) (f.Theme, f.Colour) = (BoardFrame.Theme, BoardFrame.Colour);
        BoardsChanged();
    }

    // ---------------------------------------------------------------- the fields, made for each board

    private WrapPanel NewRow() { var row = new WrapPanel(); BoardFields.Children.Add(row); return row; }

    private T Labelled<T>(WrapPanel row, string label, T field) where T : FrameworkElement
    {
        AutomationProperties.SetName(field, label);
        field.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 16, 12), Children = { new TextBlock { Text = label, Style = (Style)FindResource("Label"), Margin = new Thickness(0, 0, 0, 6) }, field } });
        return field;
    }

    private void Say(string text) => BoardFields.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Body"), FontSize = 13, Margin = new Thickness(0, 0, 0, 12) });

    /// <summary>Written, not counted: the board follows with every letter.</summary>
    private TextBox Words(WrapPanel row, string label, string now, Action<BoardData, string> set, int most = 30, double width = 190)
    {
        var box = Labelled(row, label, new TextBox { Text = now, MaxLength = most, Width = width });
        box.TextChanged += (_, _) => { _engine.Settings.Boards.Edit(d => set(d, Boards.Clean(box.Text, most))); _engine.SaveSoon(); ShowBoards(); };
        return box;
    }

    private void Number(WrapPanel row, string label, int now, Action<BoardData, int> set, int most = Boards.Most, int fewest = 0)
    {
        var box = Labelled(row, label, new TextBox { Text = now.ToString(CultureInfo.InvariantCulture), MaxLength = 5, Width = 76 });
        box.TextChanged += (_, _) =>
        {
            var good = int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= fewest && n <= most;
            box.Foreground = good ? (Brush)FindResource("Ink") : Look.Bad;
            box.ToolTip = good ? null : $"{fewest} to {most}";
            if (!good) return;
            _engine.Settings.Boards.Change(d => set(d, n));
            _engine.SaveSoon();
            ShowBoards();
        };
    }

    private void Choose(WrapPanel row, string label, IEnumerable<string> all, string now, Action<BoardData, string> set, double width = 190, bool counts = false)
    {
        var box = Labelled(row, label, new ComboBox { ItemsSource = all.ToList(), SelectedItem = now, Width = width });
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is not string picked) return;
            if (counts) _engine.Settings.Boards.Change(d => set(d, picked)); else _engine.Settings.Boards.Edit(d => set(d, picked));
            Dispatcher.BeginInvoke(BoardsChanged);              // the box itself is made anew, so not while it is still at work
        };
    }

    private CheckBox TickBox(string label, bool now, Action<BoardData, bool> set)
    {
        var box = new CheckBox { Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = now, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(box, label);
        box.Click += (_, _) => { _engine.Settings.Boards.Change(d => set(d, box.IsChecked == true)); BoardsChanged(); };
        return box;
    }

    private static Button Press(string label, Action what, bool main = false)
    {
        var b = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8) };
        if (main) b.SetResourceReference(StyleProperty, "Main");
        b.Click += (_, _) => what();
        return b;
    }

    private void Slide(WrapPanel row, string label, int now, int from, int to, Func<Crosshair, int, Crosshair> with)
    {
        var text = new TextBlock { Text = $"{label}: {now}", Style = (Style)FindResource("Label"), Margin = new Thickness(0, 0, 0, 6) };
        var slider = new Slider { Minimum = from, Maximum = to, Value = now, IsSnapToTickEnabled = true, TickFrequency = 1 };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, _) => { text.Text = $"{label}: {(int)slider.Value}"; SetCross(with(_engine.Settings.Boards.Data.Cross, (int)slider.Value)); };
        row.Children.Add(new StackPanel { Width = 150, Margin = new Thickness(0, 0, 16, 12), Children = { text, slider } });
    }

    private void Names(string header, IEnumerable<string> all, Func<string, bool> now, Action<BoardData, string, bool> set)
    {
        var list = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var name in all) { var box = TickBox(name, now(name), (d, on) => set(d, name, on)); box.Width = 168; list.Children.Add(box); }
        Part(header, list);
    }

    /// <summary>Stays open when the fields are made anew.</summary>
    private void Part(string header, UIElement content)
    {
        var part = new Expander { Header = header, IsExpanded = _openParts.Contains(_picked + header), Margin = new Thickness(0, 0, 0, 8), Content = content };
        part.Expanded += (_, _) => _openParts.Add(_picked + header);
        part.Collapsed += (_, _) => _openParts.Remove(_picked + header);
        BoardFields.Children.Add(part);
    }

    private void AddName(string label, int most, Action<BoardData, string> add)
    {
        var row = NewRow();
        var box = Labelled(row, label, new TextBox { MaxLength = most, Width = 190 });
        var button = Press("Add", () => { if (Boards.Clean(box.Text, most) is { Length: > 0 } name) { _engine.Settings.Boards.Edit(d => add(d, name)); BoardsChanged(); } });
        (button.VerticalAlignment, button.Margin) = (VerticalAlignment.Bottom, new Thickness(0, 0, 0, 12));
        row.Children.Add(button);
    }

    private static void InOrOut(List<string> names, string name, bool inside) { names.Remove(name); if (inside) names.Add(name); }

    private void Counts(StreakCount c, Func<BoardData, StreakCount> of)
    {
        var row = NewRow();
        Number(row, "Now", c.Now, (d, n) => (of(d).Now, of(d).Best) = (n, Math.Max(of(d).Best, n)));
        Number(row, "Best", c.Best, (d, n) => of(d).Best = Math.Max(n, of(d).Now));
        Number(row, "World record", c.Record, (d, n) => of(d).Record = n);
        Say("Lantern does not know the world records: type the one you chase, or leave 0 and it is not shown.");
    }

    private static string Help(BoardKind kind) => kind switch
    {
        BoardKind.KillerStreak => "Wins in a row with one killer. Each killer has numbers of its own.",
        BoardKind.SurvivorStreak => "Escapes in a row, for each way to count: alone, as a team, with 3 or 4 out, or ways of your own.",
        BoardKind.AllKillers => "Win once with every killer without losing. A lost match starts it over.",
        BoardKind.Copycat => "Win as survivor against a build, then win as killer with the same one, in turns.",
        BoardKind.StreakText => "Only a word and a number, to go with your own design in OBS.",
        BoardKind.WinLoss => "How the evening goes.",
        BoardKind.Scoreboard => "Two names and two scores, for anything you play against each other.",
        BoardKind.Tournament => "A match over several rounds, with killer, map and winner of each.",
        BoardKind.Scrims => "Practice matches between two teams who change sides.",
        BoardKind.Broadcast => "For casting a match: teams with logos, the score, and the round that is played now.",
        BoardKind.Ladder => "Your rank and rating on a ladder. Lantern cannot load them: type them after a match.",
        BoardKind.Countdown => "Counts down to a stream or an event, by the clock of this PC.",
        BoardKind.KillerWheel => "Picks a killer at random. Whoever was picked is off the wheel until you put them back.",
        BoardKind.SurvivorWheel => "Picks a survivor at random. Whoever was picked is off the wheel until you put them back.",
        _ => "A crosshair in the middle of the game, only while the game is in front. Clicks go through it.",
    };

    private void MakeFields(BoardData d)
    {
        var row = NewRow();
        switch (_picked)
        {
            case BoardKind.KillerStreak:
                Choose(row, "Killer", d.KillerNames, d.Killer, (x, v) => x.Killer = v);
                Words(row, "Title", d.KillerTitle, (x, v) => x.KillerTitle = v, 40);
                Counts(d.KillerCount, x => x.KillerCount);
                AddName("A killer that is missing here", 40, (x, v) => { if (!x.KillerNames.Contains(v)) x.MoreKillers.Add(v); x.Killer = v; });
                break;
            case BoardKind.SurvivorStreak:
                Choose(row, "What counts", d.WayNames, d.Way, (x, v) => x.Way = v);
                Choose(row, "Survivor", d.SurvivorNames, d.Survivor, (x, v) => x.Survivor = v);
                Counts(d.SurvivorCount, x => x.SurvivorCount);
                if (d.OwnWays.Count < Boards.MostWays) AddName("A way to count of your own", 40, (x, v) => { if (!x.WayNames.Contains(v)) x.OwnWays.Add(v); x.Way = v; });
                if (d.OwnWays.Contains(d.Way)) BoardFields.Children.Add(AtLeft(Press("Remove this way to count", () => { _engine.Settings.Boards.Change(x => { x.OwnWays.Remove(x.Way); x.Survivors.Remove(x.Way); x.Way = Boards.Ways[0]; }); BoardsChanged(); })));
                AddName("A survivor that is missing here", 40, (x, v) => { if (!x.SurvivorNames.Contains(v)) x.MoreSurvivors.Add(v); x.Survivor = v; });
                break;
            case BoardKind.AllKillers:
                Choose(row, "Now playing", d.KillerNames, d.Killer, (x, v) => x.Killer = v);
                Number(row, "Best", d.AllBest, (x, n) => x.AllBest = n);
                Number(row, "Tries", d.AllTries, (x, n) => x.AllTries = n, fewest: 1);
                Names("Killers that are done", d.AllTarget, d.AllDone.Contains, (x, name, on) => InOrOut(x.AllDone, name, on));
                Names("Killers that count", d.KillerNames, n => !d.KillerWheel.Out.Contains(n), (x, name, on) => InOrOut(x.KillerWheel.Out, name, !on));
                Say("Untick the killers you do not have. They are off the killer wheel, too.");
                break;
            case BoardKind.Copycat:
                Choose(row, "Next match", ["Survivor", "Killer"], d.CopyKiller ? "Killer" : "Survivor", (x, v) => x.CopyKiller = v == "Killer");
                Words(row, "Killer and build", d.CopyWhat, (x, v) => x.CopyWhat = v, 200, 320);
                Counts(d.Copycat, x => x.Copycat);
                Say($"The key for the picture keeps what the game shows, so you can look up the build later. The pictures stay on this PC, in {Scoreboards}.");
                var folder = new Button { Content = "Open that folder", Tag = "scoreboards", HorizontalAlignment = HorizontalAlignment.Left };
                folder.Click += FolderClicked;
                BoardFields.Children.Add(folder);
                break;
            case BoardKind.StreakText:
                (string Id, string Text)[] sources = [("killer", "Killer streak"), ("survivor", "Survivor streak"), ("all", "All killers"), ("copycat", "Copycat"), ("winloss", "Wins and losses")];
                Words(row, "Words before it", d.TextWords, (x, v) => x.TextWords = v, 40);
                Choose(row, "Number", sources.Select(s => s.Text), sources.First(s => s.Id == d.TextOf).Text, (x, v) => x.TextOf = sources.First(s => s.Text == v).Id);
                BoardFields.Children.Add(TickBox("The best one, too", d.TextBest, (x, on) => x.TextBest = on));
                Say("It counts along with the overlay it takes the number from.");
                break;
            case BoardKind.WinLoss:
                Words(row, "Title", d.WinTitle, (x, v) => x.WinTitle = v, 40);
                Number(row, "Won", d.Wins, (x, n) => x.Wins = n);
                Number(row, "Lost", d.Losses, (x, n) => x.Losses = n);
                break;
            case BoardKind.Scoreboard:
                Words(row, "Title", d.ScoreTitle, (x, v) => x.ScoreTitle = v, 60);
                Number(row, "First to", d.FirstTo, (x, n) => x.FirstTo = n, 20);
                Versus(("Left", d.NameA, (x, v) => x.NameA = v, d.ScoreA, (x, n) => x.ScoreA = n), ("Right", d.NameB, (x, v) => x.NameB = v, d.ScoreB, (x, n) => x.ScoreB = n));
                Say("First to 0 plays on without end.");
                break;
            case BoardKind.Tournament: CupFields(row, d); break;
            case BoardKind.Scrims:
                Words(row, "Rules", d.ScrimRules, (x, v) => x.ScrimRules = v, 80, 320);
                Choose(row, "Our side", ["Killer", "Survivors"], d.ScrimKiller ? "Killer" : "Survivors", (x, v) => x.ScrimKiller = v == "Killer");
                Versus(("Us", d.ScrimTeam, (x, v) => x.ScrimTeam = v, d.ScrimA, (x, n) => x.ScrimA = n), ("Them", d.ScrimOther, (x, v) => x.ScrimOther = v, d.ScrimB, (x, n) => x.ScrimB = n));
                break;
            case BoardKind.Broadcast: CastFields(row, d); break;
            case BoardKind.Ladder:
                Words(row, "Your name", d.LadderName, (x, v) => x.LadderName = v);
                Words(row, "Rank", d.LadderRank, (x, v) => x.LadderRank = v, 20, 110);
                Number(row, "Rating", d.LadderRating, (x, n) => x.LadderRating = n);
                Number(row, "Won", d.LadderWins, (x, n) => x.LadderWins = n);
                Number(row, "Lost", d.LadderLosses, (x, n) => x.LadderLosses = n);
                row = NewRow();
                Words(row, "Opponent", d.LadderOther, (x, v) => x.LadderOther = v);
                Words(row, "Rank of the opponent", d.LadderOtherRank, (x, v) => x.LadderOtherRank = v, 20, 150);
                Words(row, "Last matches, like WWLW", d.LadderLast, (x, v) => x.LadderLast = Boards.Lately(v.ToUpperInvariant()), 10, 150);
                break;
            case BoardKind.Countdown: EventFields(row, d); break;
            case BoardKind.KillerWheel:
                BoardFields.Children.Add(TickBox("Killers for a 1v1 instead of all", d.WheelDuel, (x, on) => x.WheelDuel = on));
                if (!d.WheelDuel) BoardFields.Children.Add(TickBox("Only those that are not done yet in All killers", d.WheelFromAll, (x, on) => x.WheelFromAll = on));
                WheelFields(d.KillersNow, x => x.KillersNow);
                if (d.WheelDuel) Names("Killers for a 1v1", d.KillerNames, d.KillerPool.Contains, (x, name, on) => { x.DuelPool ??= [.. Roster.Duelists]; InOrOut(x.DuelPool, name, on); });
                else Names("Killers on the wheel", d.KillerNames, n => !d.KillerWheel.Out.Contains(n), (x, name, on) => InOrOut(x.KillerWheel.Out, name, !on));
                break;
            case BoardKind.SurvivorWheel:
                WheelFields(d.SurvivorWheel, x => x.SurvivorWheel, "Escaped", "Did not escape");
                Names("Survivors on the wheel", d.SurvivorNames, n => !d.SurvivorWheel.Out.Contains(n), (x, name, on) => InOrOut(x.SurvivorWheel.Out, name, !on));
                break;
            case BoardKind.Crosshair: CrossFields(row, d.Cross); break;
        }
    }

    private static T AtLeft<T>(T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Left; return e; }

    private void Versus(params (string Side, string Name, Action<BoardData, string> SetName, int Score, Action<BoardData, int> SetScore)[] sides)
    {
        foreach (var s in sides)
        {
            var row = NewRow();
            Words(row, s.Side, s.Name, s.SetName);
            Number(row, "Score", s.Score, s.SetScore);
        }
    }

    private static readonly string NoName = "-";

    private void CupFields(WrapPanel row, BoardData d)
    {
        Words(row, "Title", d.CupTitle, (x, v) => x.CupTitle = v, 60);
        Choose(row, "Best of", ["1", "3", "5", "7", "9"], d.BestOf.ToString(CultureInfo.InvariantCulture), (x, v) => { x.BestOf = int.Parse(v, CultureInfo.InvariantCulture); if (x.Rounds.Count > x.BestOf) x.Rounds.RemoveRange(x.BestOf, x.Rounds.Count - x.BestOf); }, 80, counts: true);
        row = NewRow();
        Words(row, "Left", d.CupA, (x, v) => x.CupA = v);
        Words(row, "Right", d.CupB, (x, v) => x.CupB = v);
        string left = Side(d.CupA, "Left"), right = Side(d.CupB, "Right");
        for (var i = 0; i < d.BestOf; i++)
        {
            var (n, r) = (i, i < d.Rounds.Count ? d.Rounds[i] : new BoardRound("", "", null));
            row = NewRow();
            Choose(row, $"Killer of round {i + 1}", d.KillerNames.Prepend(NoName), Or(r.Killer), (x, v) => Round(x, n, q => q with { Killer = Bare(v) }), 150);
            Choose(row, "Map", MapNames(r.Map), Or(r.Map), (x, v) => Round(x, n, q => q with { Map = Bare(v) }), 170);
            Choose(row, "Winner", [NoName, left, right], r.Winner switch { 0 => left, 1 => right, _ => NoName }, (x, v) => Round(x, n, q => q with { Winner = v == left ? 0 : v == right ? 1 : null }), 130, counts: true);
        }

        static string Side(string name, string otherwise) => name.Length > 0 ? $"{otherwise}: {name}" : otherwise;
        static void Round(BoardData x, int n, Func<BoardRound, BoardRound> with)
        {
            while (x.Rounds.Count <= n) x.Rounds.Add(new("", "", null));
            x.Rounds[n] = with(x.Rounds[n]);
        }
    }

    private static string Or(string name) => name.Length > 0 ? name : NoName;
    private static string Bare(string picked) => picked == NoName ? "" : picked;
    private static IEnumerable<string> MapNames(string now) => MapCatalog.All.Where(m => !m.CustomOnly).Select(m => m.Name).Append(now).Where(n => n.Length > 0).Distinct().Order(StringComparer.InvariantCulture).Prepend(NoName);

    private void CastFields(WrapPanel row, BoardData d)
    {
        Words(row, "Title", d.CastTitle, (x, v) => x.CastTitle = v, 60, 140);
        Choose(row, "Killer", d.KillerNames.Prepend(NoName), Or(d.CastKiller), (x, v) => x.CastKiller = Bare(v), 150);
        Choose(row, "Map", MapNames(d.CastMap), Or(d.CastMap), (x, v) => x.CastMap = Bare(v), 160);
        row = NewRow();
        Choose(row, "Left team", Teams(d.CastA), Or(d.CastA), (x, v) => x.CastA = Bare(v));
        Number(row, "Score", d.CastScoreA, (x, n) => x.CastScoreA = n);
        row = NewRow();
        Choose(row, "Right team", Teams(d.CastB), Or(d.CastB), (x, v) => x.CastB = Bare(v));
        Number(row, "Score", d.CastScoreB, (x, n) => x.CastScoreB = n);
        row = NewRow();
        Choose(row, "Killer side", ["Left", "Right"], d.CastAKills ? "Left" : "Right", (x, v) => x.CastAKills = v == "Left", 110);
        Number(row, "Generators left", d.CastGens, (x, n) => x.CastGens = n, 5);
        Number(row, "Hooks", d.CastHooks, (x, n) => x.CastHooks = n, 12);
        Number(row, "Kills", d.CastKills, (x, n) => x.CastKills = n, 4);
        AddName("Add a team", 30, (x, v) => { if (x.Teams.All(t => t.Name != v)) x.Teams.Add(new(v, "")); if (x.CastA.Length == 0) x.CastA = v; else if (x.CastB.Length == 0 && x.CastA != v) x.CastB = v; });
        if (d.Teams.Count == 0) { Say("Add your teams once with a name and a logo, and pick them above for each match."); return; }
        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var team in d.Teams)
        {
            var logo = Press(team.Logo.Length > 0 ? "Other logo" : "Pick a logo", () => PickLogo(team.Name));
            var gone = Press("Remove", () => { _engine.Settings.Boards.Change(x => { x.Teams.RemoveAll(t => t.Name == team.Name); if (x.CastA == team.Name) x.CastA = ""; if (x.CastB == team.Name) x.CastB = ""; }); BoardsChanged(); });
            list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = team.Name, Width = 190, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)FindResource("Label"), Margin = new Thickness(0, 0, 10, 8) }, logo, gone } });
        }
        Part("Teams", list);

        IEnumerable<string> Teams(string now) => d.Teams.Select(t => t.Name).Append(now).Where(n => n.Length > 0).Distinct().Prepend(NoName);
    }

    private void PickLogo(string team)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Logo of " + team, Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog(this) != true) return;
        if (Pictures.Load(dialog.FileName, 64) is null) { NoteBoard("That file is not a picture Windows can show."); return; }
        _engine.Settings.Boards.Edit(d => { var at = d.Teams.FindIndex(t => t.Name == team); if (at >= 0) d.Teams[at] = new(team, dialog.FileName); });
        BoardsChanged();
    }

    private void EventFields(WrapPanel row, BoardData d)
    {
        Words(row, "Title", d.EventTitle, (x, v) => x.EventTitle = v, 60);
        Words(row, "When it is time", d.EventLive, (x, v) => x.EventLive = v, 40);
        row = NewRow();
        var day = Labelled(row, "Day", new DatePicker { SelectedDate = d.EventAt?.Date, Width = 150 });
        var time = Labelled(row, "Time, like 20:00", new TextBox { Text = d.EventAt?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", MaxLength = 5, Width = 110 });
        day.SelectedDateChanged += (_, _) => Set();
        time.TextChanged += (_, _) => Set();

        void Set()
        {
            var good = TimeOnly.TryParseExact(time.Text.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at);
            time.Foreground = good || time.Text.Length == 0 ? (Brush)FindResource("Ink") : Look.Bad;
            if (day.SelectedDate is not { } date || !good) return;
            _engine.Settings.Boards.Edit(x => x.EventAt = date.Date + at.ToTimeSpan());
            _engine.SaveSoon();
            ShowBoards();
        }
    }

    private void WheelFields(Wheel now, Func<BoardData, Wheel> of, params string[] results)
    {
        if (now.Picks.Count == 0) return;
        var (row, last) = (NewRow(), now.Picks[0].Name);
        foreach (var r in results) row.Children.Add(Press(r, () => { _engine.Settings.Boards.Change(d => of(d).Note(last, r)); BoardsChanged(); }));
        if (results.Length == 0) Words(row, $"Note on {last}", now.Picks[0].Result, (d, v) => of(d).Note(last, v), 40, 260);
        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        list.Children.Add(AtLeft(Press("Put everybody back", () => { _engine.Settings.Boards.Change(d => of(d).Picks.Clear()); BoardsChanged(); })));
        foreach (var p in now.Picks)
        {
            var line = new DockPanel { Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
            var back = Press("Put back", () => { _engine.Settings.Boards.Change(d => of(d).PutBack(p.Name)); BoardsChanged(); });
            DockPanel.SetDock(back, Dock.Right);
            line.Children.Add(back);
            line.Children.Add(new TextBlock { Text = p.Result.Length > 0 ? $"{p.Name}: {p.Result}" : p.Name, Style = (Style)FindResource("Label"), TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(line);
        }
        Part($"Picked so far: {now.Picks.Count}", list);
    }

    private TextBox? _crossCode;

    private void SetCross(Crosshair cross)
    {
        var good = cross.Checked();
        _engine.Settings.Boards.Edit(d => d.Cross = good);
        if (_crossCode is not null) _crossCode.Text = good.Code;
        _desk.TryCross();
        _engine.SaveSoon();
        ShowBoards();
    }

    private void CrossFields(WrapPanel row, Crosshair c)
    {
        foreach (var (name, cross) in Crosshair.Usual) row.Children.Add(Press(name, () => { SetCross(cross with { Colour = _engine.Settings.Boards.Data.Cross.Colour }); FillBoards(); }));
        row = NewRow();
        row.Margin = new Thickness(0, 6, 0, 0);
        Slide(row, "Length", c.Length, 0, 60, (x, n) => x with { Length = n });
        Slide(row, "Gap", c.Gap, 0, 60, (x, n) => x with { Gap = n });
        Slide(row, "Thickness", c.Thick, 1, 12, (x, n) => x with { Thick = n });
        Slide(row, "Dot", c.Dot, 0, 20, (x, n) => x with { Dot = n });
        BoardFields.Children.Add(TickBox("Dark edge, to see it on bright ground", c.Edge, (d, on) => d.Cross = d.Cross with { Edge = on }));
        BoardFields.Children.Add(TickBox("A circle instead of lines", c.Circle, (d, on) => d.Cross = d.Cross with { Circle = on }));
        row = NewRow();
        row.Margin = new Thickness(0, 6, 0, 0);
        foreach (var colour in Swatches.Prepend("#4DFF7C").Prepend("#FFFFFF"))
        {
            var b = new Button { Width = 26, Height = 26, Padding = new Thickness(), Margin = new Thickness(0, 0, 6, 12), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)), ToolTip = colour };
            AutomationProperties.SetName(b, "Colour " + colour);
            b.Click += (_, _) => SetCross(_engine.Settings.Boards.Data.Cross with { Colour = colour });
            row.Children.Add(b);
        }
        row = NewRow();
        _crossCode = Labelled(row, "Code to pass on", new TextBox { Text = c.Code, IsReadOnly = true, Width = 230 });
        var theirs = Labelled(row, "Code of somebody else", new TextBox { MaxLength = 40, Width = 230 });
        theirs.TextChanged += (_, _) =>
        {
            var cross = Crosshair.From(theirs.Text);
            theirs.Foreground = cross is not null || theirs.Text.Length == 0 ? (Brush)FindResource("Ink") : Look.Bad;
            if (cross is null) return;
            SetCross(cross);
            Dispatcher.BeginInvoke(FillBoards);
        };
        Say("It is only drawn on the screen, as every overlay is. Nobody outside Behaviour can promise that a crosshair is allowed, so decide for yourself.");
    }
}
