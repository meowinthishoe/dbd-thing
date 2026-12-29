using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lantern;

public sealed record MessageRow(string Player, string Shown, string Detail);

/// <summary>A map on the Maps page. Its small picture comes a moment later, so that the page never waits for the disk.</summary>
public sealed class MapRow(MapInfo map, string? path, DateTime written) : INotifyPropertyChanged
{
    private bool _tried;
    private Visibility _fits;

    public MapInfo Map => map;
    public string? Path => path;
    public DateTime Written => written;
    public string Name => map.Name;
    public string Realm => map.Realm;
    public Visibility Custom => map.CustomOnly ? Visibility.Visible : Visibility.Collapsed;
    public BitmapSource? Picture { get; private set; }
    public bool Waits => path is not null && !_tried;
    public Visibility Missing => Picture is null && !Waits ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Collapsed while the search looks for something else. Hiding a row is much quicker than making it anew.</summary>
    public Visibility Fits
    {
        get => _fits;
        internal set { if (_fits != value) { _fits = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Fits))); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Loaded(BitmapSource? picture)
    {
        (Picture, _tried) = (picture, true);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Missing)));
    }
}

public sealed record SetupRow(Brush Colour, string Title, string Text);

public sealed record ProfileRow(Profile Profile, string Text);

public sealed record LanguageRow(string Name, bool In);

public sealed record DrawRow(MapInfo Map, string Text, double Strength);

/// <summary>The boxes write into it: the list forgets rows that are scrolled away.</summary>
public sealed class PerkRow(string name, string side, bool own, bool wanted)
{
    public string Name { get; } = name;
    public string Side { get; } = side;
    public bool Own { get; set; } = own;
    public bool Wanted { get; set; } = wanted;
}

public sealed record PoolRow(MapInfo Map, string Name, bool In);

public sealed record PlayerRow(string Id, string Name, string Role, Visibility CanRemove);

public partial class MainWindow : Window
{
    private const int MapKey = 1, ChatKey = 2, SearchKeyId = 3, DuelKey = 4, DuelSwitchKey = 5, DuelClearKey = 6, ReplyKeyId = 7, DuelUndoKey = 8, BigMapKey = 9, TimerKey = 20, PhraseKey = 40, BoardKey = 200;
    private readonly PlacePad _pad = new();
    private readonly DuelBoard _board = new();
    private readonly Engine _engine;
    private readonly ObservableCollection<MessageRow> _messages = [];
    private readonly ObservableCollection<string> _net = [];
    private bool _loading = true;
    private readonly Tray _tray;
    private bool _quitting;
    private CancellationTokenSource? _download;

    static MainWindow()
    {
        // for all of the window at once, and before the click does its work
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, _) => NoteClick((System.Windows.Controls.Primitives.ButtonBase)s)));
        EventManager.RegisterClassHandler(typeof(ComboBox), System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler((s, _) => NotePick((ComboBox)s)));
        EventManager.RegisterClassHandler(typeof(Slider), System.Windows.Controls.Primitives.Thumb.DragCompletedEvent, new System.Windows.Controls.Primitives.DragCompletedEventHandler((s, _) => NoteOn((Slider)s, $"moved {((Slider)s).Name}")));
    }

    private static void NoteOn(DependencyObject on, string what) { if (GetWindow(on) is MainWindow window) window._engine.Note(what); }

    /// <summary>Only the name a button has in the program, or words written there: a bound text can be a phrase or a player.</summary>
    private static void NoteClick(System.Windows.Controls.Primitives.ButtonBase button)
    {
        if (button.Name == nameof(ProblemButton)) return;
        // parts of a combo box or a scroll bar are buttons, too
        if (button.TemplatedParent is Control) return;
        var name = button.Name.Length > 0 ? button.Name : button.Content is string text && !System.Windows.Data.BindingOperations.IsDataBound(button, ContentControl.ContentProperty) ? $"\"{text}\"" : "one in a list";
        NoteOn(button, button is System.Windows.Controls.Primitives.ToggleButton box ? $"{name} {(box.IsChecked == true ? "on" : "off")}" : "clicked " + name);
    }

    /// <summary>Only by the user, not when the window is filled. The choice itself only where it is one of a few fixed ones.</summary>
    private static void NotePick(ComboBox box)
    {
        if (box.IsKeyboardFocusWithin || box.IsDropDownOpen) NoteOn(box, $"{box.Name} {(box.SelectedItem is ComboBoxItem { Tag: string tag } ? "set to " + tag : "changed")}");
    }

    public MainWindow(string home)
    {
        InitializeComponent();
        Icon = Look.Icon;
        _engine = new Engine(Dispatcher, home);
        _desk = new BoardDesk(_engine);
        MakeBoards();
        _left = _engine.Settings.MainSpot;
        if (Spots.CanReturn(_left)) WindowStartupLocation = WindowStartupLocation.Manual;      // else it is put in the middle after all
        _tray = new Tray(Opened, _engine.ToggleMap, Quit);
        Messages.ItemsSource = _messages;
        NetList.ItemsSource = _net;
        LanguageBox.ItemsSource = Settings.Languages;
        ReplyLanguageBox.ItemsSource = _replyLanguages;
        ReplyLanguageBox.SelectedItem = "English";
        MapList.ItemsSource = _shown;
        PadHost.Child = _pad;
        DuelHost.Child = _board;
        _pad.Moved += PadMoved;
        VersionText.Text = "Version " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");
        Fill();
        FillChangelog();
        _loading = false;
        ShowTexts();
        Nav.SelectedIndex = 0;

        SettingsPage.IsVisibleChanged += (_, _) => { if (SettingsPage.IsVisible) ShowRead(); };
        HomePage.IsVisibleChanged += (_, _) => { if (HomePage.IsVisible) { ShowProfiles(); ShowNews(); } };
        DuelPage.IsVisibleChanged += (_, _) => { if (DuelPage.IsVisible) { ShowDraw(); ShowPool(); } };
        PerksPage.IsVisibleChanged += (_, _) => ShowPerks();
        ServersPage.IsVisibleChanged += (_, _) => { if (ServersPage.IsVisible) { ShowServers(); KeepQueues(); } };
        _queueClock.Tick += (_, _) => KeepQueues();
        _queueClock.Start();
        MapsPage.IsVisibleChanged += (_, _) => { if (MapsPage.IsVisible) ListMaps(); };
        IsVisibleChanged += (_, _) => Away();
        StateChanged += (_, _) => { Away(); KeepSpot(); };
        LocationChanged += (_, _) => KeepSpot();
        SizeChanged += (_, _) => KeepSpot();
        _away.Tick += (_, _) => LetGo();

        _engine.MapStatus += (l, t) => { Status(MapDot, MapState, l, t); TellShrine(); };      // a match that is over
        _engine.ChatStatus += (l, t) => Status(ChatDot, ChatState, l, t);
        _engine.GameSeen += seen =>
        {
            GameDot.Fill = seen ? Look.Good : Look.Quiet;
            GameText.Text = seen ? "Game found" : "Game not running";
            TellShrine();
        };
        _engine.Message += Add;
        _engine.PictureSent += ShowPicture;
        _engine.LobbyChanged += ShowLobby;
        _engine.LobbyChanged += ShowDuelLobby;
        _engine.LobbyChanged += ShowDraw;
        _engine.LobbyChanged += ShowRolls;
        _engine.BuildRolled += Rolled;
        _engine.DuelShown += ShowDuel;
        _engine.DuelTaken += FillDuel;
        _engine.TimersShown += ShowTimers;
        _engine.GameSeen += _ => { if (SetupCard.IsVisible) ShowSetup(); };
        _engine.GameSeen += LendKeys;
        _engine.GameSeen += _ => _desk.Refresh();
        _engine.PicturesCame += () => { _desk.Refresh(); ShowBoardPreview(); };
        _engine.Log.Added += e => Dispatcher.BeginInvoke(() =>
        {
            NoNet.Visibility = Visibility.Collapsed;
            _net.Insert(0, $"{e.Time:HH:mm:ss}   {e.Host}   {e.Purpose}   {Size(e.SentBytes)} sent   {e.Result}");
            while (_net.Count > 100) _net.RemoveAt(_net.Count - 1);
        });
    }

    internal Engine Engine => _engine;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(h)!.AddHook(Hook);
        if (Spots.Return(this, _left) && _left!.Full) WindowState = WindowState.Maximized;
        _placed = true;
        UseKeys();
        _engine.Start();
        _engine.ReturnToLobby();
    }

    private readonly WindowSpot? _left;                         // where it was the last time
    private bool _placed;                                       // before that it only moves because it is being made

    private void KeepSpot()
    {
        if (_quitting || !_placed || Spots.Of(this) is not { } spot || spot == _engine.Settings.MainSpot) return;
        _engine.Settings.MainSpot = spot;
        _engine.SaveSoon();
    }

    // ---------------------------------------------------------------- shortcuts

    /// <param name="Used">The keys of the 1v1 and the timers are left to the game while those are off.</param>
    /// <param name="Page">Where they can be changed.</param>
    /// <param name="Good">Only for those that have no keys until the user picks some: a proposal, never set by itself.</param>
    private sealed record KeyFor(int Id, Button Button, string Keys, Action<string> Set, bool Used = true, string Page = "Settings", string? Good = null);

    private KeyFor[] Shortcuts
    {
        get
        {
            var s = _engine.Settings;
            return
            [
                new(MapKey, MapKeysButton, s.MapKeys, k => s.MapKeys = k), new(ChatKey, ChatKeysButton, s.ChatKeys, k => s.ChatKeys = k),
                new(SearchKeyId, SearchKeysButton, s.SearchKeys, k => s.SearchKeys = k),
                new(ReplyKeyId, ReplyKeysButton, s.ReplyKeys, k => s.ReplyKeys = k),
                new(DuelKey, DuelKeysButton, s.DuelKeys, k => s.DuelKeys = k, s.DuelOn, "1v1"), new(DuelSwitchKey, DuelSwitchKeysButton, s.DuelSwitchKeys, k => s.DuelSwitchKeys = k, s.DuelOn, "1v1"),
                new(DuelClearKey, DuelClearKeysButton, s.DuelClearKeys, k => s.DuelClearKeys = k, s.DuelOn, "1v1"),
                new(DuelUndoKey, DuelUndoKeysButton, s.DuelUndoKeys, k => s.DuelUndoKeys = k, s.DuelOn, "1v1"),
                new(BigMapKey, BigMapKeysButton, s.BigMapKeys, k => s.BigMapKeys = k, Good: "Ctrl+Alt+B"),
                .. _phraseKeys.Select((p, i) => new KeyFor(PhraseKey + i, p.Button, p.Phrase.Keys, k => p.Phrase.Keys = k, Page: "Home", Good: "Ctrl+Alt+1")),
                .. s.Timers.Zip(_timerRows, (t, row) => (t, row)).Select((x, i) => new KeyFor(TimerKey + i, x.row.Keys, x.t.Keys, k => x.t.Keys = k, s.TimersOn, "Timers", i < Timers.Fewest ? null : "Ctrl+Alt+1")),
                .. _boardKeys.Select((k, i) => new KeyFor(BoardKey + i, k.Button, s.Boards.Keys.GetValueOrDefault(k.Id, ""), keys => SetBoardKey(k.Id, keys), k.Id.EndsWith(Boards.Show, StringComparison.Ordinal) || s.Boards.Frame(k.Kind).On, "Overlays", "Ctrl+Alt+1")),
            ];
        }
    }

    private Button? _newKeys;                                   // waits for its keys to be pressed

    /// <summary>Asks Windows for the shortcuts and shows them everywhere.</summary>
    /// <returns>The ones another program has.</returns>
    private List<string> UseKeys()
    {
        DropKeys();
        var h = new WindowInteropHelper(this).Handle;
        var taken = new List<string>();
        var where = new HashSet<string>();
        foreach (var k in Shortcuts)
        {
            k.Button.Content = k.Keys.Length > 0 ? k.Keys : "No key";
            if (k.Keys.Length == 0) continue;
            var s = Shortcut.Parse(k.Keys);
            if (h != 0 && k.Used && (s is null || !Native.RegisterHotKey(h, k.Id, s.Modifiers | Native.ModNoRepeat, s.Code))) { taken.Add(k.Keys); where.Add(k.Page); }
        }
        MapKeysHint.Text = _engine.Settings.MapKeys;
        ChatKeysHint.Text = _engine.Settings.ChatKeys;
        SearchHint.Text = $"Search: a few letters of the map or realm, then Enter  ({_engine.Settings.SearchKeys})";
        if (!_replied) ReplyNote.Text = ReplyHint;
        KeysNote.Text = taken.Count == 0 ? "" : $"{string.Join(" and ", taken)} {(taken.Count == 1 ? "does" : "do")} not work here: another program uses {(taken.Count == 1 ? "it" : "them")}. Pick other keys on the {string.Join(" and ", where)} page.";
        KeysNote.Visibility = taken.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        KeysState.Text = "They work while you play. Click one to change it." + (_engine.Settings.BigMapKeys.Length == 0 ? $" The large map has no key until you pick one. A good one: {Shortcuts.Single(k => k.Id == BigMapKey).Good}." : "");
        PhraseKeysState.Text = where.Contains("Home") ? KeysNote.Text : "A phrase has no key until you pick one. Good ones: Ctrl+Alt+1, Ctrl+Alt+2 and so on. In the game the key copies the phrase in the language picked above, then you press Ctrl+V in the chat.";
        DuelKeysState.Text = where.Contains("1v1") ? KeysNote.Text : "They work while the clocks are switched on. Click one to change it.";
        TimerKeysState.Text = where.Contains("Timers") ? KeysNote.Text : "The keys work while the timers are switched on. Click one to change it.";
        BoardKeysState.Text = where.Contains("Overlays") ? KeysNote.Text : BoardKeysHint;
        _taken = taken;
        if (_lent) foreach (var k in KeysToLend) Native.UnregisterHotKey(h, k.Id);
        return taken;
    }

    private bool _lent;                                         // the F keys alone, to the program in front

    private IEnumerable<KeyFor> KeysToLend => Shortcuts.Where(k => k.Used && Shortcut.Parse(k.Keys) is { Alone: true });

    /// <summary>With every look for the game: gives the F keys to the program in front, or takes them back.</summary>
    private void LendKeys(bool gameRuns)
    {
        if (_newKeys is not null) return;                       // none is taken while new ones are pressed
        var ours = Application.Current.Windows.OfType<Window>().Any(w => w.IsActive);
        var lend = KeysToLend.Any(k => Shortcut.Parse(k.Keys)!.LeftToOthers(_engine.Settings.LendKeys, gameRuns, _engine.GameInFront, ours));
        if (lend == _lent) return;
        _lent = lend;
        var h = new WindowInteropHelper(this).Handle;
        var failed = _taken.Count > 0;
        foreach (var k in KeysToLend)
        {
            var s = Shortcut.Parse(k.Keys)!;
            if (lend) Native.UnregisterHotKey(h, k.Id);
            else failed |= !Native.RegisterHotKey(h, k.Id, s.Modifiers | Native.ModNoRepeat, s.Code);
        }
        if (failed && !lend) UseKeys();                         // says which
    }

    private IReadOnlyList<string> _taken = [];

    private void DropKeys()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        foreach (var k in Shortcuts) Native.UnregisterHotKey(h, k.Id);
        for (var i = 0; i < Phrases.Most; i++) Native.UnregisterHotKey(h, PhraseKey + i);      // also of one that was removed
        for (var i = 0; i < Timers.Most; i++) Native.UnregisterHotKey(h, TimerKey + i);
    }

    private void KeysClicked(object sender, RoutedEventArgs e)
    {
        UseKeys();
        _newKeys = (Button)sender;
        _newKeys.Focus();
        _newKeys.Content = "Press the new keys…";
        var mine = Shortcuts.Single(k => k.Button == _newKeys);
        var used = Shortcuts.Select(k => k.Keys).ToHashSet();
        var good = Enumerable.Range(1, 9).Select(n => $"Ctrl+Alt+{n}").Prepend(mine.Good).FirstOrDefault(k => k is not null && !used.Contains(k));
        SayKeys(mine.Good is null ? "Esc keeps the ones you have." : mine.Keys.Length > 0 ? "Esc keeps the ones you have, Backspace takes them away." : $"{(good is null ? "" : $"{good} is a good one. ")}Esc leaves it without a key.");
        DropKeys();                                             // or the old ones would do their work instead of arriving here
    }

    private void SayKeys(string text) => KeysState.Text = DuelKeysState.Text = TimerKeysState.Text = PhraseKeysState.Text = BoardKeysState.Text = text;

    private void KeysLeft(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) { if (_newKeys == sender) { _newKeys = null; UseKeys(); } }

    /// <summary>Only what is typed into this window, and only after a click on one of the shortcuts.</summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_newKeys is null) return;
        e.Handled = true;
        var key = e.Key switch { Key.System => e.SystemKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, Key.ImeProcessed => e.ImeProcessedKey, var k => k };
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { _newKeys = null; UseKeys(); return; }
        var held = e.KeyboardDevice.Modifiers;
        if (key is Key.Back or Key.Delete && held == ModifierKeys.None && Shortcuts.Single(k => k.Button == _newKeys).Good is not null) { NoKeys(_newKeys); return; }
        SayKeys(NewKeys(_newKeys, Shortcut.From(held.HasFlag(ModifierKeys.Control), held.HasFlag(ModifierKeys.Alt), held.HasFlag(ModifierKeys.Shift),
            key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString())));
    }

    /// <summary>For the ones that need none.</summary>
    internal void NoKeys(Button button)
    {
        Shortcuts.Single(k => k.Button == button).Set("");
        _newKeys = null;
        UseKeys();
        ListPhrases();
        _engine.Save();
    }

    /// <returns>What to say about it.</returns>
    internal string NewKeys(Button button, Shortcut? wanted)
    {
        if (wanted is null) return "Use a letter or a digit with two of Ctrl, Alt and Shift, or F1 to F11.";
        var keys = wanted.ToString();
        if (Shortcuts.Any(s => s.Button != button && s.Keys == keys)) return $"{keys} is used for something else here. Press other ones.";
        var mine = Shortcuts.Single(s => s.Button == button);
        var before = mine.Keys;
        mine.Set(keys);
        _newKeys = null;
        if (UseKeys().Contains(keys))
        {
            mine.Set(before);
            UseKeys();
            return $"Another program uses {keys}. {(before.Length > 0 ? $"Still {before}" : "Still no key")}.";
        }
        ListPhrases();
        _engine.Save();
        return mine.Used ? $"{keys} works from now on." : $"{keys} works once the {mine.Page switch { "1v1" => "clocks are", "Timers" => "timers are", _ => "overlay is" }} switched on.";
    }

    private nint Hook(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != Native.WmHotKey) return 0;
        _engine.Note("shortcut: " + (int)w switch
        {
            MapKey => "map", ChatKey => "chat translation", SearchKeyId => "search", ReplyKeyId => "reply", DuelKey => "1v1 clock", DuelSwitchKey => "1v1 other player",
            DuelClearKey => "1v1 clear", DuelUndoKey => "1v1 undo", BigMapKey => "large map", >= PhraseKey and < PhraseKey + Phrases.Most => "a quick phrase", >= BoardKey => "an overlay", _ => "a timer",
        });
        if (w == MapKey) _engine.ToggleMap();
        if (w == ChatKey) SwitchChat(!_engine.Settings.ChatOn);
        if (w == SearchKeyId) OpenSearch();
        if (w == ReplyKeyId) OpenReply();
        if (w == DuelKey) _engine.ChangeDuel(d => d.StartOrStop());
        if (w == DuelSwitchKey) _engine.ChangeDuel(d => d.Switch());
        if (w == DuelClearKey) _engine.ChangeDuel(d => d.Clear());
        if (w == DuelUndoKey) _engine.ChangeDuel(d => d.Undo());
        if (w == BigMapKey) _engine.ToggleBigMap();
        if (w >= PhraseKey && w < PhraseKey + _phraseKeys.Count) _ = CopyPhrase(_phraseKeys[(int)w - PhraseKey].Phrase);
        if (w >= TimerKey && w < TimerKey + Timers.Most) _engine.ToggleTimer((int)w - TimerKey);
        if (w >= BoardKey && w < BoardKey + _boardKeys.Length) DoBoard(_boardKeys[(int)w - BoardKey].Id);
        handled = true;
        return 0;
    }

    // ---------------------------------------------------------------- open, hidden, closed

    /// <summary>Works without ever showing the window: the handle is enough for the shortcuts and the loops.</summary>
    internal void StartHidden()
    {
        new WindowInteropHelper(this).EnsureHandle();
        ShowTray();
    }

    internal void Reveal()
    {
        if (_quitting) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        ShowTray();
    }

    /// <summary>The user opens Lantern while it already runs. To them that is a start like any other, so an update is looked for.</summary>
    internal async void Opened()
    {
        Reveal();
        await LookForUpdate(TimeSpan.FromMinutes(10));          // GitHub allows 60 questions an hour, shared by everybody behind one address
    }

    internal void LetClose() => _quitting = true;

    internal void Quit() { _quitting = true; Close(); }

    private void ShowTray() => _tray.Visible = _engine.Settings.CloseToTray || !IsVisible && new WindowInteropHelper(this).Handle != 0;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_quitting || !_engine.Settings.CloseToTray) { _quitting = true; return; }
        e.Cancel = true;
        Hide();
        ShowTray();
        if (_engine.Settings.TrayTold) return;
        _engine.Settings.TrayTold = true;
        _engine.Save();
        _tray.Say("Still running here. Right-click the icon to quit.");
    }

    protected override void OnClosed(EventArgs e)
    {
        _hourly.Stop();
        _tray.Dispose();
        _away.Stop();
        DropKeys();
        _download?.Cancel();
        _desk.Dispose();
        _engine.Dispose();
        base.OnClosed(e);
    }

    // ---------------------------------------------------------------- pages

    private void NavChanged(object sender, SelectionChangedEventArgs e) => ShowPage(Nav.SelectedIndex);

    internal void ShowPage(int page)
    {
        if (Nav.SelectedIndex != page) { Nav.SelectedIndex = page; return; }
        UIElement[] pages = [HomePage, MapsPage, LobbyPage, ChatPage, DuelPage, TimersPage, BoardsPage, PerksPage, ServersPage, SettingsPage, SafetyPage, UpdatesPage];
        if (page >= 0 && page < pages.Length) _engine.Note("page " + pages[page].GetValue(NameProperty));
        for (var i = 0; i < pages.Length; i++) pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Status(System.Windows.Shapes.Ellipse dot, TextBlock text, Light light, string what)
    {
        dot.Fill = light switch { Light.On => Look.Good, Light.Waiting => Look.Amber, Light.Trouble => Look.Bad, _ => Look.Quiet };
        text.Text = what;
    }

    internal void Add(ChatMessage m)
    {
        NoMessages.Visibility = Visibility.Collapsed;
        if (m.IsName) _messages.Insert(0, new MessageRow(m.Original, m.Translation, $"{DateTime.Now:HH:mm}   {m.Language}, name of a player"));
        else _messages.Insert(0, new MessageRow(m.Player, m.Foreign ? m.Translation : m.Original,
            m.Foreign ? $"{DateTime.Now:HH:mm}   {m.Language}: {m.Original}" : $"{DateTime.Now:HH:mm}"));
        while (_messages.Count > 200) _messages.RemoveAt(_messages.Count - 1);
        // the next reply most likely goes to whoever wrote last, but not while one is being written
        if (m is { Foreign: true, IsName: false } && (_replied || ReplyBox.Text.Trim().Length == 0) && ReplyPrompt.Language(m.Language) is { } language) ReplyIn(language);
    }

    // ---------------------------------------------------------------- reply

    private readonly ObservableCollection<string> _replyLanguages = [.. Settings.Languages];
    private bool _replied;                                      // the box holds something that is done with
    private bool _replying;

    private string ReplyHint => $"{_engine.Settings.ReplyKeys} opens this while you play. Enter translates and copies it, then you paste it into the game's chat yourself.";

    private void ReplyIn(string language)
    {
        if (!_replyLanguages.Contains(language)) _replyLanguages.Add(language);
        ReplyLanguageBox.SelectedItem = language;
    }

    /// <summary>Brings Lantern to the front, ready to type. Not in the middle of a match, where it would only be in the way.</summary>
    internal void OpenReply()
    {
        if (_engine.Where == Scene.Kind.Match) { ReplyNote.Text = $"{_engine.Settings.ReplyKeys} waits until the match is over."; return; }
        if (_replied) { ReplyBox.Clear(); _replied = false; }
        if (!_replying && ReplyBox.Text.Length == 0) { ReplyResult.Visibility = Visibility.Collapsed; ReplyNote.Text = ReplyHint; }
        ShowPage(0);
        Reveal();
        UpdateLayout();
        ReplyBox.BringIntoView();
        ReplyBox.Focus();
        ReplyBox.SelectAll();
    }

    private void ReplyTyped(object sender, TextChangedEventArgs e) => _replied = false;

    private void ReplyKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ReplyClicked(sender, e);
    }

    private async void ReplyClicked(object sender, RoutedEventArgs e)
    {
        var text = ReplyBox.Text.Trim();
        if (_replying || text.Length == 0 || ReplyLanguageBox.SelectedItem is not string to) return;
        _replying = true;
        ReplyButton.IsEnabled = PhraseList.IsEnabled = false;
        ReplyResult.Visibility = Visibility.Collapsed;
        ReplyNote.Text = "Translating…";
        var own = _engine.Settings.Language;
        try { ShowReply(await _engine.WriteReply(text, to), text, to, own); }
        catch (TranslateException x) { ReplyNote.Text = x.Message; }
        catch (OperationCanceledException) { }                  // Lantern closes
        finally { _replying = false; ReplyButton.IsEnabled = PhraseList.IsEnabled = true; }
    }

    /// <param name="text">What was translated: by now something else may be in the box.</param>
    internal void ShowReply(Reply reply, string text, string to, string own)
    {
        ReplyText.Text = reply.Text;
        ReplyBack.Text = reply.Back.Length > 0 ? $"It says: {reply.Back}" : "";
        ReplyResult.Visibility = Visibility.Visible;
        KeepPhraseButton.Visibility = Phrases.CanAdd(_engine.Settings.Phrases ?? [], text) ? Visibility.Visible : Visibility.Collapsed;
        _replied = ReplyBox.Text.Trim() == text;                // if not, the next one is being written
        _reply = (reply, text, to, own);
        try
        {
            Clipboard.SetText(reply.Text);
            ReplyNote.Text = $"Copied, in {to}. Click into the game's chat and press Ctrl+V.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { ReplyNote.Text = "Another program holds the clipboard. Mark the text above and press Ctrl+C."; }
    }

    private (Reply Reply, string Text, string To, string Own)? _reply;      // the one that is shown, and what it was made from

    private readonly List<(Phrase Phrase, Button Button)> _phraseKeys = [];

    private void ListPhrases()
    {
        PhraseList.ItemsSource = _engine.Settings.Phrases?.ToList();
        PhrasesTitle.Visibility = PhraseKeysBox.Visibility = _engine.Settings.Phrases is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>After one came or went.</summary>
    private void ShowPhrases()
    {
        ListPhrases();
        DropKeys();
        _phraseKeys.Clear();
        PhraseKeyRows.Children.Clear();
        PhraseKeyRows.RowDefinitions.Clear();
        if (PhraseKeyRows.ColumnDefinitions.Count == 0) for (var c = 0; c < 2; c++) PhraseKeyRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var phrase in _engine.Settings.Phrases ?? [])
        {
            var row = PhraseKeyRows.RowDefinitions.Count;
            PhraseKeyRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = phrase.Text, Style = (Style)FindResource("Label"), MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 24, 8) };
            var keys = new Button { MinWidth = 170, Margin = new Thickness(0, 0, 0, 8) };
            keys.Click += KeysClicked;
            keys.LostKeyboardFocus += KeysLeft;
            System.Windows.Automation.AutomationProperties.SetName(keys, "Shortcut: " + phrase.Text);
            Grid.SetRow(text, row);
            Grid.SetRow(keys, row);
            Grid.SetColumn(keys, 1);
            PhraseKeyRows.Children.Add(text);
            PhraseKeyRows.Children.Add(keys);
            _phraseKeys.Add((phrase, keys));
        }
        UseKeys();
    }

    /// <summary>From inside the game: only copies, and says so there. What is being written on the Home page stays as it is.</summary>
    internal async Task CopyPhrase(Phrase phrase)
    {
        if (_replying || ReplyLanguageBox.SelectedItem is not string to) return;
        _replying = true;
        try
        {
            if (phrase.In(to, _engine.Settings.Language) is null) _engine.SayOverGame($"Translating into {to}…");
            var reply = await _engine.SayPhrase(phrase, to);
            Clipboard.SetText(reply.Text);
            Say($"Copied, in {to}: {reply.Text}");
        }
        catch (TranslateException x) { Say(x.Message); }
        catch (System.Runtime.InteropServices.ExternalException) { Say("Another program holds the clipboard. Press the key again."); }
        catch (OperationCanceledException) { }                  // Lantern closes
        finally { _replying = false; }

        void Say(string text) { _engine.SayOverGame(text); if (_replied || ReplyBox.Text.Length == 0) ReplyNote.Text = text; }
    }

    // ---------------------------------------------------------------- is everything ready?

    internal void SetupClicked(object sender, RoutedEventArgs e) => OpenSetup(SetupCard.Visibility != Visibility.Visible);

    private void OpenSetup(bool open)
    {
        SetupCard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SetupButton.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open) ShowSetup();
    }

    private IReadOnlyList<SetupLine> _setup = [];

    /// <summary>Follows by itself while it is open.</summary>
    private void ShowSetup()
    {
        var lines = SetupCheck.Look(_engine.Setup(_taken));
        if (lines.SequenceEqual(_setup)) return;
        _setup = lines;
        SetupList.ItemsSource = lines.Select(l => new SetupRow(l.State switch { SetupState.Good => Look.Good, SetupState.Waiting => Look.Amber, SetupState.Wrong => Look.Bad, _ => Look.Quiet }, l.Title, l.Text)).ToList();
        SetupNote.Text = lines.All(l => l.State is SetupState.Good or SetupState.NotNeeded) ? "Everything is ready."
            : lines.Any(l => l.State == SetupState.Wrong) ? "Red needs you, yellow waits for the game. This list follows by itself." : "Yellow waits for the game. This list follows by itself.";
    }

    internal void KeepPhraseClicked(object sender, RoutedEventArgs e)
    {
        if (_reply is not var (reply, text, to, own) || !Phrases.Add(_engine.Settings.Phrases ??= [], text, to, own, reply)) return;
        KeepPhraseButton.Visibility = Visibility.Collapsed;
        ShowPhrases();
        _engine.Save();
    }

    internal void DropPhraseClicked(object sender, RoutedEventArgs e)
    {
        _engine.Settings.Phrases?.Remove((Phrase)((Button)sender).Tag);
        ShowPhrases();
        _engine.Save();
    }

    private async void PhraseClicked(object sender, RoutedEventArgs e) => await SayPhrase((Phrase)((Button)sender).Tag);

    internal async Task SayPhrase(Phrase phrase)
    {
        if (_replying || ReplyLanguageBox.SelectedItem is not string to) return;
        _replying = true;
        ReplyButton.IsEnabled = PhraseList.IsEnabled = false;
        ReplyResult.Visibility = Visibility.Collapsed;
        ReplyNote.Text = "Translating…";
        try
        {
            var own = _engine.Settings.Language;
            var reply = await _engine.SayPhrase(phrase, to);
            ReplyBox.Text = phrase.Text;
            ShowReply(reply, phrase.Text, to, own);
        }
        catch (TranslateException x) { ReplyNote.Text = x.Message; }
        catch (OperationCanceledException) { }                  // Lantern closes
        finally { _replying = false; ReplyButton.IsEnabled = PhraseList.IsEnabled = true; }
    }

    /// <summary>Exactly what went to the service, so a badly marked area can be seen.</summary>
    internal void ShowPicture(Shot? shot, string note)
    {
        PictureView.Source = shot?.ToImage();
        PictureNote.Text = $"{DateTime.Now:HH:mm}   {note}";
        PictureCard.Visibility = shot is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024} KB";

    // ---------------------------------------------------------------- profiles

    private void ShowProfiles()
    {
        var s = _engine.Settings;
        ProfileList.ItemsSource = s.Profiles.Select(p => new ProfileRow(p, (p.Fits(s) ? "✓ " : "") + p.Name)).ToList();
        ProfileNote.Text = s.Profiles.Count == 0
            ? "Set up Lantern the way you like it for something, like 1v1s or streaming, and save that under a name. Later one click brings it back."
            : "One click switches over: what is shown, its place, size and style. Keys, names, the lobby and the marked chat area stay as they are. Saving under the same name replaces a profile.";
    }

    private void ProfileKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) KeepProfileClicked(sender, e);
    }

    internal void KeepProfileClicked(object sender, RoutedEventArgs e)
    {
        var s = _engine.Settings;
        var kept = Profile.Keep(s, ProfileBox.Text);
        ShowProfiles();
        if (kept is null) { ProfileNote.Text = Lobby.CleanName(ProfileBox.Text).Length == 0 ? "Type a name for it first." : $"There is room for {Profile.Most} profiles. Remove one first."; return; }
        ProfileBox.Clear();
        _engine.Save();
    }

    private void DropProfileClicked(object sender, RoutedEventArgs e)
    {
        _engine.Settings.Profiles.Remove((Profile)((Button)sender).Tag);
        ShowProfiles();
        _engine.Save();
    }

    private void ProfileClicked(object sender, RoutedEventArgs e) => UseProfile((Profile)((Button)sender).Tag);

    internal void UseProfile(Profile profile)
    {
        var s = _engine.Settings;
        var chat = s.ChatOn;
        profile.Use(s);
        _loading = true;                                        // the controls follow the settings here, not the other way round
        try { Fill(); }
        finally { _loading = false; }
        ShowTexts();
        if (chat != s.ChatOn) _engine.ChatChanged(again: false);
        _engine.RefreshMap();
        _engine.Save();
    }

    // ---------------------------------------------------------------- shrine and events

    private News? _news;
    private DateTime _newsLooked;
    private bool _newsLoading;

    private async void NewsClicked(object sender, RoutedEventArgs e)
    {
        _engine.Settings.NewsOn = NewsBox.IsChecked == true;
        _engine.Save();
        ShowNews();
        await LookForNews();
    }

    /// <summary>Only while it is switched on, or the player waits for a perk: twice a day, and when the shrine has changed.</summary>
    private async Task LookForNews()
    {
        if (!_engine.Settings.NewsOn && _engine.Settings.PerksWanted.Count == 0 || _newsLoading || _quitting) return;
        if (_news is { } old && DateTime.UtcNow - _newsLooked < (old.ShrineIsOver(DateTimeOffset.Now) ? TimeSpan.FromMinutes(50) : TimeSpan.FromHours(12))) return;
        _newsLoading = true;
        if (_news is null && _engine.Settings.NewsOn) NewsNote.Text = "Asking dbd.tricky.lol…";
        try
        {
            _news = await News.LoadAsync(_engine.Http, CancellationToken.None);
            _newsLooked = DateTime.UtcNow;
            ShowNews();
            ShowPerkNote();
            TellShrine();
        }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if (_news is null && _engine.Settings.NewsOn) NewsNote.Text = "dbd.tricky.lol did not answer. Lantern asks again within the hour.";
        }
        finally { _newsLoading = false; }
    }

    internal void ShowNews(News news) { _news = news; ShowNews(); }

    private void ShowNews()
    {
        var (on, now) = (_engine.Settings.NewsOn, DateTimeOffset.Now);
        var news = on ? _news : null;
        NewsShrine.Text = news is null ? "" : news.ShrineIsOver(now) || news.Shrine.Count == 0 ? "Shrine of Secrets: the new one is not known yet."
            : $"Shrine of Secrets until {News.Day(news.ShrineEnd)}:\n" + string.Join("\n", news.Shrine.Select(p => (_engine.Settings.PerksWanted.Contains(p.Name) ? "★  " : "•  ") + p.Name + (p.Owner.Length > 0 ? $"  ({p.Owner})" : "")));
        var events = news?.Around(now) ?? [];
        NewsEvents.Text = news is null ? "" : events.Count == 0 ? "No event is known right now." : "Events:\n" + string.Join("\n", events.Select(x => $"•  {x.Name}, {News.When(x, now)}"));
        NewsShrine.Visibility = NewsEvents.Visibility = news is null ? Visibility.Collapsed : Visibility.Visible;
        if (!on) NewsNote.Text = "The perks in the Shrine of Secrets and the events that are on. Lantern asks dbd.tricky.lol, a fan site, for them once you switch this on.";
        else if (news is not null) NewsNote.Text = "From dbd.tricky.lol, a fan site.";
    }

    // ---------------------------------------------------------------- settings

    private void Fill()
    {
        var s = _engine.Settings;
        AutoMapBox.IsChecked = s.AutoMap;
        ChatOnBox.IsChecked = s.ChatOn;
        HideMenusBox.IsChecked = s.HideInMenus;
        HideOldBox.IsChecked = s.HideOldLayouts;
        NewsBox.IsChecked = s.NewsOn;
        Pick(StyleBox, s.MapStyle);
        NamesBox.IsChecked = s.MapNames;
        SendReportsBox.IsChecked = s.SendReports;
        LookBoxUpdates.IsChecked = s.LookForUpdates;
        TrayBox.IsChecked = s.CloseToTray;
        LendKeysBox.IsChecked = s.LendKeys;
        MapsBox.IsChecked = s.LookForMaps;
        UseKeys();
        ShowTray();
        ShowStart();
        ShowFolders();
        Pick(PlaceBox, PlaceTag());
        TurnSlider.Value = s.MapRotation;
        NameBox.Text = s.PlayerName;
        Pick(ServiceBox, s.Service);
        SizeSlider.Value = s.MapSize;
        OpacitySlider.Value = s.MapOpacity;
        TextSizeSlider.Value = s.ChatTextSize;
        SecondsSlider.Value = s.ChatSeconds;
        LimitSlider.Value = s.DailyLimit;
        LanguageBox.SelectedItem = s.Language;
        FillModels(null);
        DuelOnBox.IsChecked = s.DuelOn;
        DuelCountdownBox.IsChecked = _engine.Duel.CountDown = s.DuelCountdown;
        Pick(RollBox, s.RollKiller ? "killer" : "survivor");
        ShowUnderstood();
        DuelFirstToBox.ItemsSource = Enumerable.Range(0, Duel.MostWins + 1).Select(n => n switch { 0 => "Play on without end", 1 => "A single round", _ => $"First to {n}" }).ToList();
        DuelPlayersBox.ItemsSource = new[] { "2 players", "3 players, the winner stays", "4 players, the winner stays" };
        _engine.Duel.SetPlayers(s.DuelPlayers);
        _engine.Duel.FirstTo = s.DuelFirstTo;
        FillDuel();
        FillTimers();
        FillWords();
        ShowPhrases();
        ShowDuelLobby();
        Pick(DuelPlaceBox, s.DuelPlace);
        DuelLookBox.ItemsSource = Settings.DuelLooks;
        (DuelLookBox.SelectedItem, DuelColourBox.Text) = (s.DuelLook, s.DuelColour);
        DuelSizeSlider.Value = s.DuelSize;
        _engine.RefreshDuel(preview: false);
        ShowDuel();
        ShowProfiles();
        ShowNews();
        FillServers();
        FillBoards();
    }

    private string PlaceTag()
    {
        var s = _engine.Settings;
        return s.MapInWindow ? "Window" : OverlayPlacement.Presets.FirstOrDefault(p => p.Value == (s.MapX, s.MapY)).Key ?? "Own";
    }

    private void PadMoved()
    {
        var fromWindow = _engine.Settings.MapInWindow;
        _engine.Settings.MapInWindow = false;
        _placing = true;                                        // the box follows the drag, not the other way round
        Pick(PlaceBox, PlaceTag());
        _placing = false;
        ShowTexts();
        if (fromWindow) _engine.RefreshMap();
        _engine.PreviewPlace();
        _engine.SaveSoon();
    }

    private bool _placing;

    private static void Pick(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag);

    private static string Picked(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

    private void SettingClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _engine.Settings;
        s.AutoMap = AutoMapBox.IsChecked == true;
        s.HideInMenus = HideMenusBox.IsChecked == true;
        s.HideOldLayouts = HideOldBox.IsChecked == true;
        s.MapNames = NamesBox.IsChecked == true;
        s.SendReports = SendReportsBox.IsChecked == true;
        if (!s.SendReports) _engine.StopBugReport();
        s.LookForUpdates = LookBoxUpdates.IsChecked == true;
        s.CloseToTray = TrayBox.IsChecked == true;
        s.LendKeys = LendKeysBox.IsChecked == true;
        s.LookForMaps = MapsBox.IsChecked == true;
        ShowTray();
        if (sender == ChatOnBox)
        {
            SwitchChat(ChatOnBox.IsChecked == true);
            return;
        }
        _engine.Save();
        if (sender == NamesBox) _engine.RefreshMap();
        if (sender == HideOldBox) ShowFound();
        if (HomePage.IsVisible) ShowProfiles();
    }

    /// <summary>By the box or by its key.</summary>
    internal void SwitchChat(bool on)
    {
        var s = _engine.Settings;
        ChatOnBox.IsChecked = s.ChatOn = on;                    // this does not count as a click
        _engine.ChatSwitched();
        ShowTexts();
        if (on && (_engine.StoredKey.Length == 0 || !s.ChatArea.IsUsable)) ShowPage(3);      // straight to the missing step
        _engine.Save();
        if (HomePage.IsVisible) ShowProfiles();
    }

    private void SettingPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _placing || e.AddedItems.Count == 0) return;
        var s = _engine.Settings;
        if (sender == StyleBox) { s.MapStyle = Picked(StyleBox); ListMaps(); }
        if (sender == PlaceBox)
        {
            var where = Picked(PlaceBox);
            s.MapInWindow = where == "Window";
            if (OverlayPlacement.Presets.TryGetValue(where, out var at)) (s.MapX, s.MapY) = at;
        }
        if (sender == LanguageBox) { s.Language = (string)LanguageBox.SelectedItem; ShowUnderstood(); _engine.ChatChanged(); }     // what is on the screen is translated anew
        if (sender == ServiceBox && s.Service != Picked(ServiceBox))
        {
            s.Service = Picked(ServiceBox);
            KeyBox.Clear();
            FillModels(null);
            _engine.ChatChanged(again: false);
        }
        if (sender == ModelBox && ModelBox.SelectedItem is string model)
        {
            if (s.Service == "claude") s.ClaudeModel = model; else s.GeminiModel = model;
            _engine.ChatChanged(again: false);
        }
        _engine.Save();
        _engine.RefreshMap();
        ShowTexts();
    }

    private void SliderMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var s = _engine.Settings;
        s.MapSize = (int)SizeSlider.Value;
        s.MapOpacity = (int)OpacitySlider.Value;
        s.MapRotation = (int)TurnSlider.Value;
        s.ChatTextSize = (int)TextSizeSlider.Value;
        s.ChatSeconds = (int)SecondsSlider.Value;
        s.DailyLimit = (int)LimitSlider.Value;
        ShowTexts();
        _engine.SaveSoon();
        if (sender == SizeSlider || sender == OpacitySlider || sender == TurnSlider)
        {
            if (_engine.CurrentMap is { } map) _engine.PreviewMap(map);
        }
    }

    private void ShowTexts()
    {
        var s = _engine.Settings;
        SizeText.Text = $"Size: {s.MapSize}% of the screen";
        TurnText.Text = $"Turned: {s.MapRotation}°";
        _pad.Show(s);
        var covers = s.MapInWindow ? (Name: false, Menu: false) : _pad.Covers;
        CoverNote.Text = covers.Name ? "Here it covers the map name, so maps can no longer be read while it is shown."
                       : covers.Menu ? "Here it covers the menu button, so it may not hide by itself after the match." : "";
        CoverNote.Visibility = CoverNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpacityText.Text = $"Opacity: {s.MapOpacity}%";
        TextSizeText.Text = $"Text size: {s.ChatTextSize}";
        SecondsText.Text = $"Visible for {s.ChatSeconds} s";
        LimitText.Text = $"At most {s.DailyLimit} requests a day";
        NoMessages.Text = s.ChatOn ? "No messages yet. They show up here when somebody writes in the lobby or after a match." : "Messages show up here once chat translation is on.";
        AreaState.Text = s.ChatArea.IsUsable ? "Marked. Do it again if lines are cut off or you moved the chat." : "Open the game with the chat visible, then drag a box around it.";
        ServiceNote.Text = s.Service == "claude"
            ? "Needs an API key from the Claude Console. The key is billed separately from a Claude plan. Max and Ultra plans include monthly API credit you can link under Settings > Billing on claude.ai; Free and Pro do not."
            : "Free key from Google AI Studio, no card needed. On the free tier Google may use what you send to improve its products. " +
              $"When the model you pick is busy, {GeminiTranslator.BackupFor(s.GeminiModel)} is asked instead, with the same key.";
        KeyState.Text = _engine.StoredKey.Length > 0 ? "A key is saved, encrypted by Windows for your account." : "No key saved yet.";
        KeyState.Foreground = Look.Quiet;
    }

    // ---------------------------------------------------------------- chat page

    private void ShowUnderstood() =>
        UnderstoodList.ItemsSource = Settings.Languages.Where(l => l != _engine.Settings.Language).Select(l => new LanguageRow(l, _engine.Settings.Understood.Contains(l))).ToList();

    private void UnderstoodClicked(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        _engine.Settings.Understood.Remove((string)box.Content);
        if (box.IsChecked == true) _engine.Settings.Understood.Add((string)box.Content);
        _engine.Save();
    }

    private void FillModels(IReadOnlyList<string>? models)
    {
        var s = _engine.Settings;
        var current = s.Service == "claude" ? s.ClaudeModel : s.GeminiModel;
        var list = (models ?? []).ToList();
        if (!list.Contains(current)) list.Insert(0, current);
        ModelBox.ItemsSource = list;
        ModelBox.SelectedItem = current;
    }

    private void GetKeyClicked(object sender, RoutedEventArgs e) =>
        OpenInBrowser(_engine.Settings.Service == "claude" ? "https://platform.claude.com/settings/keys" : "https://aistudio.google.com/apikey");

    private static void OpenInBrowser(string address) => Open(address);

    /// <summary>A page in the browser, a folder in the Explorer.</summary>
    private static void Open(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show("Windows could not open this:\n\n" + what, "Lantern"); }
    }

    private async void TestClicked(object sender, RoutedEventArgs e)
    {
        var typed = KeyBox.Password.Trim();
        var key = typed.Length > 0 ? typed : Vault.Open(_engine.StoredKey);
        if (key.Length == 0) { Say("Paste a key first.", Look.Bad); return; }
        if (key.Any(c => c is < '!' or > '~')) { Say("This does not look like an API key.", Look.Bad); return; }
        TestButton.IsEnabled = false;
        Say("Asking the service…", Look.Quiet);
        var claude = _engine.Settings.Service == "claude";
        try
        {
            var models = await _engine.Translator(key).ModelsAsync(CancellationToken.None);
            if (claude != (_engine.Settings.Service == "claude")) return;          // switched meanwhile
            if (typed.Length > 0)
            {
                if (claude) _engine.Settings.ClaudeKey = Vault.Lock(typed); else _engine.Settings.GeminiKey = Vault.Lock(typed);
                KeyBox.Clear();
            }
            FillModels(models);
            _engine.ChatChanged(again: false);
            _engine.Save();
            Say("The key works and is saved, encrypted by Windows for your account.", Look.Good);
        }
        catch (TranslateException x) { Say(x.Message, Look.Bad); }
        finally { TestButton.IsEnabled = true; }

        void Say(string text, Brush colour) { KeyState.Text = text; KeyState.Foreground = colour; }
    }

    private void MarkAgainClicked(object sender, RoutedEventArgs e)
    {
        ShowPage(3);                                            // says there when the game was not found
        MarkClicked(sender, e);
    }

    private async void MarkClicked(object sender, RoutedEventArgs e)
    {
        var before = WindowState;
        WindowState = WindowState.Minimized;                    // the game comes back to the front by itself
        await Task.Delay(700);
        // nothing else is ever copied: when another window is in front, wait a little for a click into the game
        for (var i = 0; i < 40 && GameWindow.Exists() && GameWindow.Find() is not { InFront: true }; i++) await Task.Delay(200);
        var game = GameWindow.Find();
        var shot = game is { InFront: true } ? Shot.Take(game.Bounds) : null;
        if (game is null || shot is null)
        {
            WindowState = before;
            AreaState.Text = GameWindow.Exists()
                ? "The game was not in front. Press the button again, then click into the game within a few seconds."
                : "The game window was not found. Start the game in borderless or windowed mode, open the chat, and try again.";
            return;
        }
        var picker = new AreaPicker(shot, game.Bounds);
        if (picker.ShowDialog() == true && picker.Picked.IsUsable)
        {
            _engine.Settings.ChatArea = picker.Picked;
            _engine.ChatChanged();
            _engine.Save();
        }
        WindowState = before;
        ShowTexts();
    }

    // ---------------------------------------------------------------- maps page

    private readonly Dictionary<string, MapRow> _rows = [];     // of all maps, by their id
    private readonly ObservableCollection<MapRow> _shown = [];  // the same: first those that fit the search, best first
    private int _found;                                         // how many do
    private bool _arranging;
    private CancellationTokenSource _thumbnails = new();

    /// <summary>Looks at the pictures' folder again. Typing does not: it only picks from what is known here.</summary>
    private void ListMaps()
    {
        var style = _engine.Settings.MapStyle;
        foreach (var m in MapCatalog.All)
        {
            var path = _engine.Library.Find(m, style)?.Path;
            var written = path is null ? default : File.GetLastWriteTimeUtc(path);
            if (!_rows.TryGetValue(m.Id, out var row) || row.Path != path || row.Written != written || row.Name != m.Name || row.Realm != m.Realm) _rows[m.Id] = new MapRow(m, path, written);
        }
        ShowFound();
        LoadThumbnails();
        int classic = _engine.Library.Count("classic"), dark = _engine.Library.Count("dark"), empty = _engine.Library.Count("empty");
        var none = classic + dark + empty == 0;
        MapCount.Text = none
            ? _download is not null ? "Downloading the clocks from hens333.com. They stay on this PC." : "No clocks yet. Lantern downloads them when it starts, or press the button."
            : $"{classic} classic pictures, {dark} dark ones and {empty} without numbers on this PC. Click a map to show it. Map images by Lethia and diesermerlin, from hens333.com/callouts.";
        if (_download is null) DownloadButton.Content = none ? "Download all clocks" : "Check for new maps";
        AgainButton.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
    }

    internal int Fitting(string text) => MapSearch.Find(text).Count;

    /// <summary>A map the game names itself is shown all the same.</summary>
    private bool Listed(MapInfo map) => !(_engine.Settings.HideOldLayouts && map.CustomOnly);

    private void ShowFound()
    {
        var found = MapSearch.Find(Search.Text).Where(Listed).Select(m => _rows.GetValueOrDefault(m.Id)).OfType<MapRow>().ToList();
        // hidden ones stay in the order they are in: putting them in another one takes time and nobody sees it
        var others = _shown.Where(r => _rows.GetValueOrDefault(r.Map.Id) == r).Concat(_rows.Values).Except(found).ToList();
        foreach (var r in found) r.Fits = Visibility.Visible;
        foreach (var r in others) r.Fits = Visibility.Collapsed;
        _found = found.Count;
        _arranging = true;                                      // a row that goes is not a click on another one
        try { _shown.Like([.. found, .. others]); }
        finally { _arranging = false; }
    }

    /// <summary>Reads the small pictures beside the window's thread, those in sight first, and only as big as they are drawn.</summary>
    private void LoadThumbnails()
    {
        if (!MapsPage.IsVisible) return;
        _thumbnails.Cancel();
        _thumbnails = new CancellationTokenSource();
        var stop = _thumbnails.Token;
        var height = (int)Math.Ceiling(122 * VisualTreeHelper.GetDpi(this).DpiScaleY);
        var wanted = _shown.Where(r => r.Waits).ToList();
        if (wanted.Count == 0) return;
        _ = Task.Run(() => Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(wanted, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = 2 }, row =>
        {
            if (stop.IsCancellationRequested) return;
            var picture = Pictures.Load(row.Path!, height);
            Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) row.Loaded(picture); });
        }));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _rows.Clear();                                          // the small pictures have another size there
        if (MapsPage.IsVisible) ListMaps();
    }

    // ---------------------------------------------------------------- out of sight

    private readonly System.Windows.Threading.DispatcherTimer _away = new() { Interval = TimeSpan.FromSeconds(5) };

    /// <summary>Hidden or minimized is how Lantern spends a match: what only the window needs is given back then.</summary>
    private void Away()
    {
        _away.Stop();
        if (!IsVisible || WindowState == WindowState.Minimized) _away.Start();
        else if (MapsPage.IsVisible && _rows.Count == 0) ListMaps();
    }

    private void LetGo()
    {
        _away.Stop();
        _thumbnails.Cancel();
        _rows.Clear();
        ShowFound();
        Tidy();
    }

    /// <summary>Gives memory that is not used any more back to Windows at once, instead of at some later time.</summary>
    private static void Tidy() => _ = Task.Run(() =>
    {
        for (var i = 0; i < 2; i++)                             // the pictures themselves are let go of by the first round
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    });

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        if (_rows.Count == 0) ListMaps(); else ShowFound();
        if (_found > 0) MapList.ScrollIntoView(_shown[0]);
    }

    private void SearchKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) { Search.Clear(); e.Handled = true; }
        if (e.Key == System.Windows.Input.Key.Enter && Search.Text.Trim().Length > 0 && _found > 0)
        {
            MapList.SelectedIndex = -1;
            MapList.SelectedIndex = 0;                          // the best match
            Search.SelectAll();
            e.Handled = true;
        }
    }

    internal void OpenSearch()
    {
        ShowPage(1);
        Reveal();
        Search.Focus();
        Search.SelectAll();
    }

    // ---------------------------------------------------------------- updates

    private Update? _update;
    private bool _updating;

    private static Version Current => Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    private string UpdateFolder => Path.Combine(_engine.Places.Home, "update");

    /// <summary>What happens by itself after opening: missing clocks are fetched, the changes of a new version shown, an update looked for.</summary>
    internal async void AfterStart()
    {
        var s = _engine.Settings;
        if (s.SeenVersion != Current.ToString())
        {
            if (_engine.HadSettings) ShowPage(11);               // updated: here is what changed
            else OpenSetup(true);                               // new here: what is still missing
            s.SeenVersion = Current.ToString();
            _engine.Save();
        }
        try { if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, recursive: true); }       // the setup of the last update
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        await DailyLook();
        Tidy();                                                 // starting up leaves a lot behind
        _hourly.Tick += async (_, _) => await DailyLook();      // Lantern may run for days next to the clock
        _hourly.Start();
    }

    private readonly System.Windows.Threading.DispatcherTimer _queueClock = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly System.Windows.Threading.DispatcherTimer _hourly = new() { Interval = TimeSpan.FromHours(1) };
    private DateTime _updateLooked;
    private bool _looking;

    private async Task DailyLook()
    {
        if (_quitting) return;
        var now = DateTime.UtcNow;
        var update = LookForUpdate(TimeSpan.FromHours(23));     // at the same time: the pictures can take minutes
        var news = LookForNews();
        var none = CalloutLibrary.Styles.Any(style => _engine.Library.Count(style) == 0);
        if (none || (_engine.Settings.LookForMaps && now - _engine.Library.Index.Checked > TimeSpan.FromHours(23))) await Download(everything: false, quiet: !none);
        await update;
        await news;
        TellShrine();
    }

    /// <summary>By itself, unless switched off or GitHub has answered within this time.</summary>
    private async Task LookForUpdate(TimeSpan since)
    {
        if (_quitting || _looking || !_engine.Settings.LookForUpdates || DateTime.UtcNow - _updateLooked <= since) return;
        _looking = true;
        try { if (await Check(quiet: true)) _updateLooked = DateTime.UtcNow; }      // no connection yet: again in an hour, or when opened
        finally { _looking = false; }
    }

    private void FillChangelog()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md");
        if (stream is not null) ChangeList.ItemsSource = Changelog.Read(new StreamReader(stream).ReadToEnd());
        UpdateState.Text = $"You have version {Current}.";
    }

    private async void CheckUpdateClicked(object sender, RoutedEventArgs e) => await Check(quiet: false);

    /// <returns>True when GitHub has answered.</returns>
    private async Task<bool> Check(bool quiet)
    {
        if (_updating) return false;
        CheckButton.IsEnabled = false;
        try
        {
            using var http = GuardedHandler.CreateListener(_engine.Log);
            _update = await new Updater(http, Current).CheckAsync(CancellationToken.None);
            SideUpdate.Visibility = UpdateButton.Visibility = _update is null ? Visibility.Collapsed : Visibility.Visible;
            NewChanges.ItemsSource = _update?.Changes;
            if (_update is not null && !IsVisible) _tray.Say($"Version {_update.Version} is available. Click to open Lantern.");
            SideUpdate.Content = "New version";
            UpdateButton.Content = $"Update to {_update?.Version}";
            UpdateState.Text = _update is null ? $"You have version {Current}, the newest one."
                : $"Version {_update.Version} is available, you have {Current}. Lantern closes for a moment and opens again.";
            return true;
        }
        catch (UpdateException x) { if (!quiet) UpdateState.Text = x.Message; return false; }
        finally { CheckButton.IsEnabled = true; }
    }

    private void ShowUpdateClicked(object sender, RoutedEventArgs e) => ShowPage(11);

    private async void UpdateClicked(object sender, RoutedEventArgs e)
    {
        if (_update is not { } update || _updating) return;
        _updating = true;
        UpdateButton.IsEnabled = CheckButton.IsEnabled = false;
        try
        {
            using var http = GuardedHandler.CreateListener(_engine.Log);
            var setup = await new Updater(http, Current).DownloadAsync(update, UpdateFolder, new Progress<int>(p => UpdateButton.Content = $"Downloading {p}%"), CancellationToken.None);
            // the setup waits until this window is gone, replaces the program and opens it again
            Process.Start(new ProcessStartInfo(setup, "/S /UPDATE") { UseShellExecute = false });
            Quit();
        }
        catch (Exception x) when (x is UpdateException or System.ComponentModel.Win32Exception)
        {
            UpdateState.Text = x is UpdateException ? x.Message : "Windows did not start the setup. Get it from the release page instead.";
            UpdateButton.Content = "Try again";
            UpdateButton.IsEnabled = CheckButton.IsEnabled = true;
            _updating = false;
        }
    }

    private void ReleasePageClicked(object sender, RoutedEventArgs e) => OpenInBrowser(Updater.Page);

    // ---------------------------------------------------------------- 1v1 page

    private void ShowDuel()
    {
        var (s, d) = (_engine.Settings, _engine.Duel);
        _board.Show(d, s.DuelNames, s.DuelLook, s.DuelColour);
        DuelLine.Visibility = d.Players > 2 ? Visibility.Visible : Visibility.Collapsed;
        if (d.Players > 2)
            DuelLine.Text = (d.Change is { } change ? $"Next: {Who(change.In)} comes in for {Who(change.Out)}." : $"Waiting: {string.Join(", then ", d.Waiting.Select(Who))}.") +
                "   Wins: " + string.Join(", ", Enumerable.Range(0, d.Players).Select(p => $"{Who(p)} {d.ScoreOf(p)}"));
        DuelButtons.IsEnabled = s.DuelOn;
        DuelStartButton.Content = d.Count > 0 ? "Cancel" : d.Running ? "Stop" : d.Winner is not null ? "New match" : d.Finished ? "Next round" : "Start";
        DuelUndoButton.IsEnabled = d.CanUndo;
        DuelWindowButton.Content = _engine.DuelWindowOpen ? "Close the window for streaming" : "Window for streaming";
        if (d.Running && DuelRounds.Text.Length > 0 && _roundsShown == d.Rounds.Count) return;          // many times a second while a clock runs
        _roundsShown = d.Rounds.Count;
        DuelCopyButton.IsEnabled = d.Score(0) + d.Score(1) + d.Rounds.Count > 0;
        DuelRounds.Text = d.Rounds.Count == 0 ? "No round is over yet."
            : string.Join("\n", d.Rounds.Select((r, i) => $"{i + 1,2}.  {(d.Players > 2 ? $"{Who(r.PlayerA)} {Duel.Text(r.A)} - {Duel.Text(r.B)} {Who(r.PlayerB)}" : $"{Duel.Text(r.A),8}  {Duel.Text(r.B),8}")}   {(r.Winner is { } w ? Who(w == 0 ? r.PlayerA : r.PlayerB) + " wins" : "nobody wins")}"));
        DuelSizeText.Text = $"Size: {s.DuelSize}% of the screen";

        string Who(int player) => Duel.Name(s.DuelNames[player], player);
    }

    internal void DuelClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.DuelOn = DuelOnBox.IsChecked == true;
        _engine.Save();
        UseKeys();                                              // takes them, or gives them back to the game
        _engine.RefreshDuel(preview: true);
    }

    private void DuelStartClicked(object sender, RoutedEventArgs e) => _engine.ChangeDuel(d => d.StartOrStop());
    private void DuelSwitchClicked(object sender, RoutedEventArgs e) => _engine.ChangeDuel(d => d.Switch());
    private void DuelClearClicked(object sender, RoutedEventArgs e) => _engine.ChangeDuel(d => d.Clear());
    private void DuelScoreClicked(object sender, RoutedEventArgs e) => _engine.ChangeDuel(d => d.ClearScore());

    private void DuelUndoClicked(object sender, RoutedEventArgs e) => _engine.ChangeDuel(d => d.Undo());
    private void DuelWindowClicked(object sender, RoutedEventArgs e) { _engine.ToggleDuelWindow(); ShowDuel(); }

    private int _roundsShown;

    /// <summary>The names and the number of rounds, which may come from another player.</summary>
    private void FillDuel()
    {
        var (s, before) = (_engine.Settings, _loading);
        _loading = true;                                        // this is not somebody typing
        for (var i = 0; i < DuelNameBoxes.Length; i++) if (DuelNameBoxes[i].Text != s.DuelNames[i]) DuelNameBoxes[i].Text = s.DuelNames[i];
        DuelFirstToBox.SelectedIndex = s.DuelFirstTo;
        DuelPlayersBox.SelectedIndex = s.DuelPlayers - 2;
        _loading = before;
        ShowDuelRows();
        ShowDraw();
    }

    private TextBox[] DuelNameBoxes => [DuelNameABox, DuelNameBBox, DuelNameCBox, DuelNameDBox];
    private ComboBox[] DuelPickBoxes => [DuelPickABox, DuelPickBBox, DuelPickCBox, DuelPickDBox];

    private void ShowDuelRows()
    {
        foreach (UIElement e in DuelPlayerRows.Children)
            e.Visibility = Grid.GetRow(e) < _engine.Settings.DuelPlayers && (Grid.GetColumn(e) < 4 || _engine.Lobby is not null) ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void DuelPlayersPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DuelPlayersBox.SelectedIndex < 0) return;
        _engine.Settings.DuelPlayers = DuelPlayersBox.SelectedIndex + 2;
        _engine.Duel.SetPlayers(_engine.Settings.DuelPlayers);
        ShowDuelRows();
        ShowDraw();
        _engine.Save();
        _engine.RefreshDuel(preview: false);
        _roundsShown = -1;
        _engine.ChangeDuel(_ => { });
    }

    private void DuelFirstToPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DuelFirstToBox.SelectedIndex < 0) return;
        _engine.Settings.DuelFirstTo = _engine.Duel.FirstTo = DuelFirstToBox.SelectedIndex;
        _engine.Save();
        _engine.ChangeDuel(_ => { });
    }

    private void DuelCopyClicked(object sender, RoutedEventArgs e)
    {
        var s = _engine.Settings;
        try { Clipboard.SetText(_engine.Duel.Result(s.DuelNames)); DuelCopyButton.Content = "Copied"; }
        catch (System.Runtime.InteropServices.ExternalException) { DuelCopyButton.Content = "Try again"; }      // another program holds the clipboard
        _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.BeginInvoke(() => DuelCopyButton.Content = "Copy result"), TaskScheduler.Default);
    }

    internal void DuelShareClicked(object sender, RoutedEventArgs e)
    {
        if (_engine.Lobby is null) { ShowPage(2); return; }
        if (_engine.DuelShared) { _engine.ShareDuel(false); return; }
        if (!_engine.Settings.DuelOn) { DuelOnBox.IsChecked = true; DuelClicked(sender, e); }
        _engine.ShareDuel(true);
    }

    /// <summary>What the lobby has to do with the 1v1.</summary>
    private void ShowDuelLobby()
    {
        var lobby = _engine.Lobby;
        var there = lobby?.Duel;
        var by = there?.By is { Length: > 0 } name ? name : "Somebody";
        (DuelShareState.Text, DuelShareButton.Content) =
            lobby is null ? ("In a lobby, both players can see the same clocks and score, and friends can watch. Create or join one first.", "Go to the lobby")
            : _engine.DuelShared ? ("Shared. Every key and button works for all who take part. Whoever starts a clock measures it, so the same player should stop it.", "Stop sharing")
            : there is not null ? ($"{by} shares a 1v1 in your lobby. Joining switches the clocks on and shows theirs instead of yours.", "Join the 1v1")
            : ("Shows your names, times and score to everybody in the lobby who joins, and they can use their keys, too.", "Share with the lobby");
        ShowDuelRows();
        var names = lobby?.Players.Select(p => p.Name).Distinct().ToList() ?? [];
        if (DuelPickABox.ItemsSource is not List<string> old || !old.SequenceEqual(names)) foreach (var box in DuelPickBoxes) box.ItemsSource = names;
    }

    private void DuelPlayerPicked(object sender, SelectionChangedEventArgs e)
    {
        var box = (ComboBox)sender;
        if (box.SelectedItem is not string name) return;
        DuelNameBoxes[Array.IndexOf(DuelPickBoxes, box)].Text = name;
        box.SelectedIndex = -1;                                 // it is a list to pick from, the name itself stands beside it
    }

    private void DuelPointClicked(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;                 // the player, and a minus for one less
        _engine.ChangeDuel(d => d.Correct(tag[0] - '0', tag.Length > 1 ? -1 : 1));
    }

    private void DuelNamed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _engine.NameDuel([.. DuelNameBoxes.Select(b => Lobby.CleanName(b.Text))]);
        _engine.RefreshDuel(preview: true);
        _engine.DuelNamed();
        ShowDraw();
        _engine.SaveSoon();
    }

    private void DuelPlaced(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.AddedItems.Count == 0) return;
        _engine.Settings.DuelPlace = Picked(DuelPlaceBox);
        _engine.RefreshDuel(preview: true);
        _engine.Save();
    }

    private void DuelLookPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DuelLookBox.SelectedItem is not string look) return;
        _engine.Settings.DuelLook = look;
        _engine.RefreshDuel(preview: true);
        ShowDuel();
        _engine.Save();
    }

    private void DuelColourTyped(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var good = DuelColourBox.Text.Length == 0 || BoardFrame.IsColour(DuelColourBox.Text);
        DuelColourBox.Foreground = good ? (Brush)FindResource("Ink") : Look.Bad;
        if (!good) return;
        _engine.Settings.DuelColour = DuelColourBox.Text;
        _engine.RefreshDuel(preview: true);
        ShowDuel();
        _engine.SaveSoon();
    }

    private void DuelSized(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _engine.Settings.DuelSize = (int)DuelSizeSlider.Value;
        _engine.RefreshDuel(preview: true);
        _engine.SaveSoon();
    }

    // ---- a map for the 1v1

    private MapDraw _ownDraw = new();                           // without a lobby

    /// <summary>In a lobby the one they share. Until somebody has begun, it is the maps this player has chosen.</summary>
    private MapDraw Draw => _engine.Lobby is { } lobby ? lobby.Draw ?? new MapDraw().With(ChosenMaps) : _ownDraw = _ownDraw.With(ChosenMaps);

    private IEnumerable<MapInfo> ChosenMaps => MapDraw.Choice(_engine.Settings.DrawPool).Where(Listed);

    /// <summary>Who bans: everybody in the lobby who is there, or else the players of the 1v1.</summary>
    private IReadOnlyList<string> Banning => _engine.Lobby is { } lobby ? [.. lobby.Players.Where(p => !p.Away).Select(p => p.Id)] : [.. Enumerable.Range(0, _engine.Settings.DuelPlayers).Select(p => p.ToString())];

    private string BanName(string player) =>
        _engine.Lobby is { } lobby ? lobby.Players.FirstOrDefault(p => p.Id == player) is { } p ? p.IsMe ? "you" : p.Name : "somebody who left"
        : int.TryParse(player, out var n) && n < _engine.Settings.DuelNames.Count ? Duel.Name(_engine.Settings.DuelNames[n], n) : "?";

    private void Change(MapDraw next, bool anew = false)
    {
        if (_engine.Lobby is { } lobby) lobby.Share(next, anew); else _ownDraw = next;
        ShowDraw();
    }

    private void ShowDraw()
    {
        if (!DuelPage.IsVisible) return;
        var (draw, players, together) = (Draw, Banning, _engine.Lobby is not null);
        DrawList.ItemsSource = draw.Maps.Select(m => draw.BannedBy(m) is { } by ? new DrawRow(m, $"✕ {m.Name}  ({BanName(by)})", 0.45) : new DrawRow(m, m.Name, 1)).ToList();
        var (left, next) = (draw.Left.Count, draw.Next(players));
        DrawHelp.Text = together ? "Everybody in the lobby bans on their own PC: click a map to ban it, once more to take that back. Then anybody draws one of the rest, and all of you get it. Everybody needs version 0.20.0 or newer for this."
            : "Click a map to ban it, once more to take that back. The players take turns, and one person clicks for everybody. Then draw one of the rest. In a lobby everybody can ban on their own PC.";
        DrawNote.Text = draw.Maps.Count == 0 ? "No map is ticked under \"Maps to draw from\"." : left == 0 ? "All of these maps are banned. Take a ban back or clear them."
            : $"{left} of {draw.Maps.Count} maps are left." + (left > 1 && next is not null ? $" {(BanName(next) is "you" ? "You ban" : BanName(next) + " bans")} next." : "") +
              (draw.AnyBans ? "   Bans: " + string.Join(", ", players.Select(p => $"{BanName(p)} {draw.BansOf(p)}")) : "");
        DrawButton.IsEnabled = left > 0;
        ClearBansButton.IsEnabled = draw.AnyBans;
        DrawnText.Text = MapCatalog.ById(draw.Drawn)?.Name ?? "";
        if (!draw.Pool.SequenceEqual(_poolShown)) ShowPool();
    }

    private string[] _poolShown = [];

    private void ShowPool()
    {
        var inside = _poolShown = Draw.Pool;
        PoolList.ItemsSource = MapCatalog.All.Where(m => Listed(m) || inside.Contains(m.Id)).Select(m => new PoolRow(m, m.Name, inside.Contains(m.Id))).ToList();
    }

    private void BanClicked(object sender, RoutedEventArgs e) => Ban((MapInfo)((Button)sender).Tag);

    internal void Ban(MapInfo map)
    {
        var draw = Draw;
        var me = _engine.Lobby?.Players.FirstOrDefault(p => p.IsMe)?.Id;
        if (_engine.Lobby is not null && me is null) return;    // not let in yet
        if (draw.BannedBy(map) is { } by)
        {
            if (me is null || by == me) Change(draw.Unban(map));
            else DrawNote.Text = $"{map.Name} was banned by {BanName(by)}. Only they can take that back, or \"Clear the bans\" removes all.";
            return;
        }
        var next = draw.Ban(map, me ?? draw.Next(Banning)!);
        if (next == draw) DrawNote.Text = "One map has to be left."; else Change(next);
    }

    private void ClearBansClicked(object sender, RoutedEventArgs e) => Change(Draw.WithoutBans(), anew: true);

    internal void DrawClicked(object sender, RoutedEventArgs e)
    {
        var (before, next) = (Draw, Draw.Draw());
        if (next == before || MapCatalog.ById(next.Drawn) is not { } map) return;
        _engine.PickMap(map);                                   // also for the lobby
        Change(next);
    }

    private void PoolClicked(object sender, RoutedEventArgs e)
    {
        var (box, ids) = ((CheckBox)sender, Draw.Pool.ToHashSet());
        if (box.IsChecked == true) ids.Add(((MapInfo)box.Tag).Id); else ids.Remove(((MapInfo)box.Tag).Id);
        SetPool([.. ids]);
    }

    private void PoolUsualClicked(object sender, RoutedEventArgs e) => SetPool(null);
    private void PoolNoneClicked(object sender, RoutedEventArgs e) => SetPool([]);

    private void SetPool(List<string>? ids)
    {
        // the one of the lobby is not this player's own choice
        if (_engine.Lobby?.Draw is { } shared) { Change(shared.With(MapDraw.Choice(ids)), anew: true); return; }
        _engine.Settings.DrawPool = ids;
        _engine.Save();
        ShowDraw();
    }

    private void DuelCountdownClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.DuelCountdown = _engine.Duel.CountDown = DuelCountdownBox.IsChecked == true;
        _engine.Save();
    }

    // ---------------------------------------------------------------- perks page

    private readonly Dictionary<string, Build> _rolls = [];     // the last one of everybody else in the lobby
    private Build? _roll;
    private bool _perksLoading;

    private void ShowPerks()
    {
        if (!PerksPage.IsVisible) return;
        var (s, all, words) = (_engine.Settings, _engine.Perks.Perks, PerkSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        PerkPart.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PerksButton.Visibility = all.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        PerkList.ItemsSource = all.Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new PerkRow(p.Name, p.Killer ? "Killer" : "Survivor", !s.PerksMissing.Contains(p.Name), s.PerksWanted.Contains(p.Name))).ToList();
        ShowPerkNote();
        ShowRolls();
    }

    private void ShowPerkNote()
    {
        var (s, now) = (_engine.Settings, DateTimeOffset.Now);
        if (_engine.Perks.Perks.Count == 0) { PerkNote.Text = "The list of all perks comes from dbd.tricky.lol, a fan site. It is asked for when you press this or roll a build, and at most once a week after that."; return; }
        var found = _news?.Found(s.PerksWanted, now) ?? [];
        PerkNote.Text = found.Count > 0 ? $"In the shrine until {News.Day(_news!.ShrineEnd)}: {string.Join(", ", found)}."
            : s.PerksWanted.Count == 0 ? "Untick the perks you do not have, and they are never rolled. For a perk you wait for, Lantern can tell you when it is in the Shrine of Secrets. It then asks dbd.tricky.lol about twice a day."
            : _news is null || _news.ShrineIsOver(now) ? $"Waiting for {string.Join(", ", s.PerksWanted)}. This week's shrine is not known yet."
            : $"Waiting for {string.Join(", ", s.PerksWanted)}. Not in the shrine this week.";
    }

    private void ShowRolls()
    {
        if (_engine.Lobby is null) _rolls.Clear();
        RollText.Text = _roll is null ? "" : string.Join("\n", _roll.Perks);
        RollNote.Text = _rolls.Count > 0 ? "In the lobby:\n" + string.Join("\n", _rolls.Select(r => $"•  {r.Key}, {(r.Value.Killer ? "killer" : "survivor")}: {r.Value}"))
            : _engine.Lobby is null ? "In a lobby the others see what you roll." : "The others in the lobby see what you roll, with version 0.20.0 or newer.";
    }

    internal void Rolled(string by, Build build) { _rolls.Remove(by); _rolls[by] = build; ShowRolls(); }

    private void RollSidePicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.AddedItems.Count == 0) return;
        _engine.Settings.RollKiller = Picked(RollBox) == "killer";
        _engine.Save();
    }

    private async void GetPerksClicked(object sender, RoutedEventArgs e) => await GetPerks();

    private async Task<bool> GetPerks()
    {
        if (_perksLoading) return false;
        _perksLoading = true;
        RollButton.IsEnabled = PerksButton.IsEnabled = false;
        var before = _engine.Perks;
        try { await _engine.GetPerks(); if (_engine.Perks != before) ShowPerks(); return true; }
        catch (System.Net.Http.HttpRequestException) { PerkNote.Text = RollNote.Text = "dbd.tricky.lol did not answer. Try again in a moment."; return false; }
        catch (OperationCanceledException) { return false; }    // Lantern closes
        finally { _perksLoading = false; RollButton.IsEnabled = PerksButton.IsEnabled = true; }
    }

    private async void RollClicked(object sender, RoutedEventArgs e) { if (await GetPerks()) Roll(); }

    internal void Roll()
    {
        var s = _engine.Settings;
        _roll = Build.Roll(_engine.Perks.Perks, s.RollKiller, s.PerksMissing);
        ShowRolls();
        if (_roll is null) RollNote.Text = "You have unticked every perk of this side."; else _engine.Lobby?.Tell(_roll);
    }

    private void PerkSearched(object sender, TextChangedEventArgs e) { if (!_loading) ShowPerks(); }

    private void PerkOwnClicked(object sender, RoutedEventArgs e) => Tick(_engine.Settings.PerksMissing, sender, inside: false);

    private async void PerkWantedClicked(object sender, RoutedEventArgs e)
    {
        Tick(_engine.Settings.PerksWanted, sender, inside: true);
        await LookForNews();
        ShowPerkNote();
    }

    private void Tick(List<string> names, object sender, bool inside)
    {
        var box = (CheckBox)sender;
        var name = (string)box.Tag;
        names.Remove(name);
        if (box.IsChecked == inside) names.Add(name);
        _engine.Save();
        ShowPerkNote();
    }

    /// <summary>Once for every shrine, and not in the middle of a match.</summary>
    /// <returns>What was said.</returns>
    internal string? TellShrine()
    {
        var s = _engine.Settings;
        if (_news is null || s.PerksWanted.Count == 0 || s.ShrineTold == _news.ShrineEnd.ToUnixTimeSeconds() || _engine.Where == Scene.Kind.Match) return null;
        if (_news.Found(s.PerksWanted, DateTimeOffset.Now) is not { Count: > 0 } found) return null;
        s.ShrineTold = _news.ShrineEnd.ToUnixTimeSeconds();
        _engine.Save();
        var text = $"In the Shrine of Secrets until {News.Day(_news.ShrineEnd)}: {string.Join(", ", found)}.";
        _tray.SayAnyway(text, () => { if (!_quitting) ShowTray(); });
        return text;
    }

    // ---------------------------------------------------------------- timers page

    private sealed record TimerRow(TextBox Name, TextBox Seconds, Button Keys, Button Start);
    private readonly List<TimerRow> _timerRows = [];

    private void MakeTimerRows()
    {
        TimerRows.Children.Clear();
        TimerRows.RowDefinitions.Clear();
        _timerRows.Clear();
        if (TimerRows.ColumnDefinitions.Count == 0) foreach (var _ in Enumerable.Range(0, 5)) TimerRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string[] titles = ["Name", "Seconds", "Key"];
        TimerRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < titles.Length; c++) Put(new TextBlock { Text = titles[c], Style = (Style)FindResource("Label") }, 0, c, 6);
        foreach (var (i, t) in _engine.Settings.Timers.Index())
        {
            var timer = i;
            TimerRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = new TimerRow(new TextBox { Width = 200, MaxLength = 20, Text = t.Name }, new TextBox { Width = 80, MaxLength = 4, Text = t.Seconds.ToString() }, new Button { MinWidth = 150, Content = t.Keys.Length > 0 ? t.Keys : "No key" }, new Button { MinWidth = 90 });
            _timerRows.Add(row);
            row.Name.TextChanged += TimerTyped;
            row.Seconds.TextChanged += TimerTyped;
            row.Keys.Click += KeysClicked;
            row.Keys.LostKeyboardFocus += KeysLeft;
            row.Start.Click += (_, _) => _engine.ToggleTimer(timer);
            List<Control> all = [row.Name, row.Seconds, row.Keys, row.Start];
            string[] what = ["Name", "Seconds", "Shortcut", "Start or stop", "Remove"];
            if (i >= Timers.Fewest)
            {
                var gone = new Button { Content = "×", Padding = new Thickness(8, 5, 8, 5), ToolTip = "Remove this timer" };
                gone.Click += (_, _) => DropTimer(timer);
                all.Add(gone);
            }
            for (var c = 0; c < all.Count; c++)
            {
                System.Windows.Automation.AutomationProperties.SetName(all[c], $"{what[c]} of timer {i + 1}");
                Put(all[c], i + 1, c, 8);
            }
        }
        TimerAddButton.IsEnabled = _timerRows.Count < Timers.Most;

        void Put(FrameworkElement e, int row, int column, double below)
        {
            e.Margin = new Thickness(0, 0, 12, below);
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            TimerRows.Children.Add(e);
        }
    }

    private void FillTimers()
    {
        var s = _engine.Settings;
        TimersOnBox.IsChecked = s.TimersOn;
        TimersSoundBox.IsChecked = s.TimersSound;
        MakeTimerRows();
        if (TimerAddBox.Items.Count == 0)
        {
            TimerAddBox.ItemsSource = PerkTimers.All.Select(p => $"{p.Name}, {p.Seconds} s").Prepend("My own").ToList();
            TimerAddBox.SelectedIndex = 0;
        }
        Pick(TimersPlaceBox, s.TimersRight ? "right" : "left");
        TimersLookBox.ItemsSource = Settings.TimerLooks;
        TimersLookBox.SelectedItem = s.TimersLook;
        TimersSizeSlider.Value = s.TimersSize;
        _engine.RefreshTimers(preview: false);
        ShowTimers();
    }

    private void TimerAddPicked(object sender, SelectionChangedEventArgs e) =>
        TimerAddNote.Text = TimerAddBox.SelectedIndex > 0 ? $"Start it {PerkTimers.All[TimerAddBox.SelectedIndex - 1].When}." : "";

    internal void AddTimerClicked(object sender, RoutedEventArgs e)
    {
        var all = _engine.Settings.Timers;
        if (all.Count >= Timers.Most) return;
        all.Add(TimerAddBox.SelectedIndex > 0 && PerkTimers.All[TimerAddBox.SelectedIndex - 1] is var p ? new TimerSetup { Name = p.Name, Seconds = p.Seconds } : new TimerSetup());
        TimersChanged();
    }

    private void DropTimer(int timer) { _engine.RemoveTimer(timer); TimersChanged(); }

    private void TimersChanged()
    {
        MakeTimerRows();
        UseKeys();
        _engine.RefreshTimers(preview: true);
        _engine.Save();
    }

    private void ShowTimers()
    {
        var s = _engine.Settings;
        for (var i = 0; i < _timerRows.Count; i++)
        {
            _timerRows[i].Start.IsEnabled = s.TimersOn;
            _timerRows[i].Start.Content = _engine.TimerLeft(i) is { } left && left > TimeSpan.Zero ? $"Stop  {Timers.Text(left)}" : "Start";
        }
        TimersSizeText.Text = $"Size: {s.TimersSize}% of the screen each";
    }

    internal void TimersClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.TimersOn = TimersOnBox.IsChecked == true;
        _engine.Save();
        UseKeys();                                              // takes them, or gives them back to the game
        _engine.RefreshTimers(preview: true);
    }

    private void TimersSoundClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.TimersSound = TimersSoundBox.IsChecked == true;
        _engine.Save();
        if (_engine.Settings.TimersSound) _engine.Ring();       // so it is known what to listen for
    }

    private void TimerTyped(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        for (var i = 0; i < _timerRows.Count; i++)
        {
            var t = _engine.Settings.Timers[i];
            t.Name = Lobby.CleanName(_timerRows[i].Name.Text);
            var good = int.TryParse(_timerRows[i].Seconds.Text, out var n) && n is >= TimerSetup.Shortest and <= TimerSetup.Longest;
            if (good) t.Seconds = n;
            _timerRows[i].Seconds.Foreground = good ? (Brush)FindResource("Ink") : Look.Bad;
            _timerRows[i].Seconds.ToolTip = good ? null : $"{TimerSetup.Shortest} to {TimerSetup.Longest}. Until then it stays at {t.Seconds}.";
        }
        _engine.RefreshTimers(preview: true);
        _engine.SaveSoon();
    }

    private void TimersPlaced(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.AddedItems.Count == 0) return;
        _engine.Settings.TimersRight = Picked(TimersPlaceBox) == "right";
        _engine.RefreshTimers(preview: true);
        _engine.Save();
    }

    private void TimersLookPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TimersLookBox.SelectedItem is not string look) return;
        _engine.Settings.TimersLook = look;
        _engine.RefreshTimers(preview: true);
        _engine.Save();
    }

    private void TimersSized(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _engine.Settings.TimersSize = (int)TimersSizeSlider.Value;
        _engine.RefreshTimers(preview: true);
        _engine.SaveSoon();
    }

    // ---------------------------------------------------------------- lobby page

    private void CreateLobbyClicked(object sender, RoutedEventArgs e) => EnterLobby(Invite.Create(), host: true);

    private void JoinLobbyClicked(object sender, RoutedEventArgs e)
    {
        if (Invite.Parse(CodeBox.Text) is { } invite) EnterLobby(invite, host: false);
        else SayInLobby("That is not an invite code. It looks like 7K3M-Q9XA-0FTB-W2RC.", Look.Bad);
    }

    private void CodeKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) JoinLobbyClicked(sender, e);
    }

    private void EnterLobby(Invite invite, bool host)
    {
        _engine.Settings.PlayerName = NameBox.Text = Lobby.CleanName(NameBox.Text);
        _engine.Save();
        CodeBox.Clear();
        SayInLobby("", Look.Quiet);
        HideCode();
        _engine.EnterLobby(invite, host);
    }

    private void SayInLobby(string text, Brush colour) { LobbyNote.Text = text; LobbyNote.Foreground = colour; }

    private void ShowLobby()
    {
        var lobby = _engine.Lobby;
        if (lobby is { Status: LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed })
        {
            SayInLobby(lobby.Status switch
            {
                LobbyStatus.Full => $"That lobby is full. It has room for {Lobby.MaxPlayers}.",
                LobbyStatus.Removed => "The host removed you from the lobby.",
                _ => "The host ended the lobby.",
            }, Look.Amber);
            _engine.LeaveLobby();                               // comes back here without a lobby
            return;
        }
        NoLobby.Visibility = lobby is null ? Visibility.Visible : Visibility.Collapsed;
        InLobby.Visibility = lobby is null ? Visibility.Collapsed : Visibility.Visible;
        if (lobby is null) { PlayerList.ItemsSource = null; return; }

        var players = lobby.Players;
        var (light, text) = lobby switch
        {
            { Online: false } => (Light.Waiting, "Connecting…"),
            { Trouble: true } => (Light.Trouble, "The relay does not take messages right now. Trying again by itself."),
            { WithoutHost: true } => (Light.On, "The host is away. You still share maps and the 1v1 with the others who are here."),
            { Status: LobbyStatus.WaitingForHost } => (Light.Waiting, "The host does not answer. Is their Lantern open, and is the code right?"),
            { Status: LobbyStatus.In } => (Light.On, players.Count == 1 ? "Your lobby is open. Send the invite to your friends." : $"{players.Count} of {Lobby.MaxPlayers} players{(players.Count(p => p.Away) is > 0 and var away ? $", {away} away" : "")}"),
            _ => (Light.Waiting, "Asking the host…"),
        };
        Status(LobbyDot, LobbyState, light, text);
        PlayerList.ItemsSource = players.Select(p => new PlayerRow(p.Id, p.Name, (p.IsMe ? "   you" : "") + (p.IsHost ? "   host" : "") + (p.Away ? "   away" : ""),
            lobby.IsHost && !p.IsMe ? Visibility.Visible : Visibility.Collapsed)).ToList();
        LeaveButton.Content = lobby.IsHost ? "End the lobby for everyone" : "Leave the lobby";
    }

    private void CopyInviteClicked(object sender, RoutedEventArgs e)
    {
        if (_engine.Lobby is not { } lobby) return;
        try { Clipboard.SetText($"Join my Lantern lobby: {lobby.Invite.Code}"); CopyButton.Content = "Copied"; }
        catch (System.Runtime.InteropServices.ExternalException) { CodeText.Text = lobby.Invite.Code; }      // another program holds the clipboard
    }

    private void ShowCodeClicked(object sender, RoutedEventArgs e)
    {
        if (CodeText.Text != "hidden") { HideCode(); return; }
        CodeText.Text = _engine.Lobby?.Invite.Code ?? "hidden";
        ShowCodeButton.Content = "Hide code";
    }

    private void HideCode() { CodeText.Text = "hidden"; ShowCodeButton.Content = "Show code"; CopyButton.Content = "Copy invite"; }

    private void RemovePlayerClicked(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string id }) _engine.Lobby?.Remove(id); }

    private void LeaveLobbyClicked(object sender, RoutedEventArgs e) => _engine.LeaveLobby();

    // ---------------------------------------------------------------- maps page, continued

    private void MapPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_arranging || MapList.SelectedItem is not MapRow row) return;
        _engine.PickMap(row.Map);
    }

    /// <summary>The map that is marked already, clicked once more: no change of the selection, but the user wants to see it.</summary>
    private void MapClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject at && ItemsControl.ContainerFromElement(MapList, at) is ListBoxItem { IsSelected: true, Content: MapRow row }) _engine.PickMap(row.Map);
    }

    private void HideMapClicked(object sender, RoutedEventArgs e) { MapList.SelectedItem = null; _engine.HideMap(byUser: true); }

    private async void DownloadClicked(object sender, RoutedEventArgs e)
    {
        if (_download is not null) _download.Cancel(); else await Download(everything: false, quiet: false);
    }

    private async void AgainClicked(object sender, RoutedEventArgs e) => await Download(everything: true, quiet: false);

    private bool _moving;

    /// <param name="quiet">The daily look: only speaks up when there is something new.</param>
    private async Task Download(bool everything, bool quiet)
    {
        if (_download is not null || _moving) return;
        using var download = _download = new CancellationTokenSource();
        AgainButton.IsEnabled = false;
        DownloadButton.Content = "Cancel";
        if (!quiet) MapCount.Text = "Looking at hens333.com…";
        string? say = null;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => { if (_download == download) DownloadButton.Content = $"Cancel ({p.Done} of {p.Total})"; });
            var result = await new CalloutDownloader(_engine.Http, _engine.Library).RunAsync(everything, progress, download.Token);
            if (result.NewMaps.Count > 0) say = (result.NewMaps.Count == 1 ? "New map: " : "New maps: ") + string.Join(", ", result.NewMaps.Select(m => m.Name)) + ".";
            else if (result.Saved > 0) say = result.Saved == 1 ? "1 picture is new." : $"{result.Saved} pictures are new.";
            else if (!quiet) say = "Nothing new.";
            if (result.Failed.Count > 0 && !quiet) say = $"{result.Saved} pictures saved. Not loaded: {string.Join(", ", result.Failed.Take(6))}.";
            if (result.NewMaps.Count > 0 && !IsVisible) _tray.Say(say!);
            if (result.Saved > 0) _engine.RefreshMap();
        }
        catch (OperationCanceledException) { }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or IOException or UnauthorizedAccessException)
        {
            if (!quiet) say = "The download did not work: " + x.Message;
        }
        finally
        {
            _download = null;
            AgainButton.IsEnabled = true;
        }
        ListMaps();
        if (say is not null) MapCount.Text = say + " " + MapCount.Text;
        if (!quiet || say is not null) Tidy();
    }

    private static string StyleName(string style) => style == "empty" ? "no numbers" : style;

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        var style = _engine.Settings.MapStyle;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Folder with callout pictures, {StyleName(style)} (the file names say which map)" };
        if (dialog.ShowDialog(this) != true) return;
        ImportButton.IsEnabled = SettingsPage.IsEnabled = false;        // the pictures' folder must not move meanwhile
        MapCount.Text = "Reading the pictures…";
        try
        {
            var library = _engine.Library;
            var n = await Task.Run(() => library.Import(dialog.FolderName, style));
            ListMaps();
            if (n > 0) _engine.RefreshMap();
            MapCount.Text = n == 0 ? "No file name in that folder matches a map." : $"{n} pictures imported as {StyleName(style)}.";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { MapCount.Text = "That folder cannot be read."; }
        finally { ImportButton.IsEnabled = SettingsPage.IsEnabled = true; }
    }

    // ---------------------------------------------------------------- a game that is not in English

    private sealed record Choice(string Tag, string Name) { public override string ToString() => Name; }

    private void FillWords()
    {
        var s = _engine.Settings;
        var languages = TextReader.Languages.Select(l => new Choice(l.Tag, l.Name)).Where(l => !l.Tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)).Prepend(new Choice("", "English")).ToList();
        if (!languages.Any(l => l.Tag == s.GameLanguage)) languages.Add(new Choice(s.GameLanguage, s.GameLanguage + " (not installed)"));
        GameLanguageBox.ItemsSource = languages;
        GameLanguageBox.SelectedItem = languages.First(l => l.Tag == s.GameLanguage);
        GameLanguageNote.Text = "Yours is not in the list? Add it in Windows under Settings > Time & language > Language, then start Lantern again. " +
            "Languages with Latin letters mostly work with English as well.";
        ShowRead();
    }

    /// <summary>What can be taught, and what was.</summary>
    private void ShowRead()
    {
        var picked = (MeaningBox.SelectedItem as Choice)?.Tag;
        var meanings = new[] { TaughtWord.Button, TaughtWord.Menu }.Select(m => new Choice(m, new TaughtWord("", m).Meaning!)).Concat(MapCatalog.All.Select(m => new Choice(m.Id, m.Name))).ToList();
        MeaningBox.ItemsSource = meanings;
        MeaningBox.SelectedItem = meanings.FirstOrDefault(m => m.Tag == picked);
        var known = _engine.Settings.GameWords.Select(w => NameText.Key(w.Text)).ToHashSet();
        var lines = _engine.RecentLines.Where(l => !known.Contains(NameText.Key(l))).ToList();
        ReadList.ItemsSource = lines;
        TeachNote.Text = lines.Count == 0 ? "Lines that Lantern reads from the game and does not know show up here. You can also type one." : "Read from the game last. Click the right one:";
        WordList.ItemsSource = _engine.Settings.GameWords.Where(w => w.Meaning is not null).ToList();
    }

    private void GameLanguagePicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || GameLanguageBox.SelectedItem is not Choice language) return;
        _engine.Settings.GameLanguage = language.Tag;
        _engine.WordsChanged();
        _engine.Save();
    }

    private void ReadLineClicked(object sender, RoutedEventArgs e) => WordBox.Text = (string)((Button)sender).Tag;

    private void TeachClicked(object sender, RoutedEventArgs e) => Teach(WordBox.Text, (MeaningBox.SelectedItem as Choice)?.Tag);

    internal void Teach(string text, string? means)
    {
        if (!GameWords.Teach(_engine.Settings.GameWords, text, means)) { TeachNote.Text = "Write or click what the game shows, and pick what it means."; return; }
        WordBox.Clear();
        WordsTaught();
        TeachNote.Text = means == TaughtWord.Menu && _engine.Settings.GameWords.Count(w => w.Means == TaughtWord.Menu) < 2 ? "Remembered. One more entry of the main menu is needed before it counts."
            : means is TaughtWord.Button or TaughtWord.Menu ? "Remembered." : "Remembered, for the other layouts of this map as well.";
    }

    private void ForgetClicked(object sender, RoutedEventArgs e)
    {
        _engine.Settings.GameWords.Remove((TaughtWord)((Button)sender).Tag);
        WordsTaught();
    }

    internal void ShareWordsClicked(object sender, RoutedEventArgs e)
    {
        var words = _engine.Settings.GameWords;
        if (words.Count == 0) { ShareWordsNote.Text = "There are no words yet."; return; }
        try { Clipboard.SetText(GameWords.Share(words, _engine.Settings.GameLanguage)); ShareWordsNote.Text = $"Copied {(words.Count == 1 ? "1 word" : $"{words.Count} words")}. Paste the text into a message to your friend."; }
        catch (System.Runtime.InteropServices.ExternalException) { ShareWordsNote.Text = "Another program holds the clipboard. Try again."; }
    }

    /// <summary>The only place where the clipboard is read, and only on this click.</summary>
    internal void TakeWordsClicked(object sender, RoutedEventArgs e)
    {
        string text;
        try { text = Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.ExternalException) { ShareWordsNote.Text = "Another program holds the clipboard. Try again."; return; }
        if (GameWords.Take(_engine.Settings.GameWords, text) is not { } took) { ShareWordsNote.Text = "Those are not words from Lantern. Copy the whole message your friend sent you, then press this again."; return; }
        // the same language, when this PC can read it and nothing else was picked
        if (_engine.Settings.GameLanguage.Length == 0 && GameLanguageBox.Items.Cast<Choice>().FirstOrDefault(l => l.Tag.Length > 0 && l.Tag.Equals(took.Language, StringComparison.OrdinalIgnoreCase)) is { } language) GameLanguageBox.SelectedItem = language;
        WordsTaught();
        ShareWordsNote.Text = $"{(took.New == 1 ? "1 new word" : $"{took.New} new words")}{(took.Known > 0 ? $", {took.Known} known already" : "")}.";
    }

    private void WordsTaught()
    {
        _engine.WordsChanged();
        _engine.Save();
        ShowRead();
    }

    internal void ReportClicked(object sender, RoutedEventArgs e)
    {
        ReportText.Text = _engine.MakeReport(Current.ToString());
        ReportText.Visibility = Visibility.Visible;
        try { Clipboard.SetText(ReportText.Text); ReportButton.Content = "Copied. Copy again"; }
        catch (System.Runtime.InteropServices.ExternalException) { ReportButton.Content = "Mark the text below and press Ctrl+C"; }
    }

    private async void ProblemClicked(object sender, RoutedEventArgs e) => await ReportProblem();

    /// <summary>Sent when that is switched on, otherwise only copied. The text stays until it has arrived.</summary>
    internal async Task ReportProblem()
    {
        var typed = ProblemBox.Text;
        if (string.IsNullOrWhiteSpace(typed)) { ProblemNote.Text = "Write what went wrong first."; ProblemBox.Focus(); return; }
        var report = _engine.MakeBugReport(typed, Current.ToString());
        if (!_engine.Settings.SendReports)
        {
            try { Clipboard.SetText(report.Text()); ProblemNote.Text = "Sending is off, so nothing was sent. The report is copied: paste it wherever you like."; }
            catch (System.Runtime.InteropServices.ExternalException) { ProblemNote.Text = "Sending is off, so nothing was sent. It could not be copied either, because another program holds the clipboard. Try again."; }
            return;
        }
        ProblemButton.IsEnabled = false;
        ProblemNote.Text = "Sending…";
        try
        {
            var problem = await _engine.SendBugReport(report);
            ProblemNote.Text = problem is null ? "Your report has arrived. Thank you!" : $"Not sent: {problem} Your text is still here.";
            if (problem is null && ProblemBox.Text == typed) ProblemBox.Clear();
        }
        finally { ProblemButton.IsEnabled = true; }
    }

    // ---------------------------------------------------------------- settings page

    private void ShowStart()
    {
        var (on, hidden) = Autostart.Read();
        AutostartBox.IsChecked = on;
        StartHiddenBox.IsChecked = hidden;
        StartHiddenBox.IsEnabled = on;
    }

    private void StartClicked(object sender, RoutedEventArgs e)
    {
        try { Autostart.Write(AutostartBox.IsChecked == true, StartHiddenBox.IsChecked == true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Security.SecurityException) { StartNote.Text = "Windows did not allow that change."; }
        ShowStart();
    }

    private void ShowFolders(string? note = null)
    {
        var p = _engine.Places;
        SettingsFolderText.Text = p.SettingsFolder;
        PicturesFolderText.Text = p.PicturesFolder;
        SettingsBack.Visibility = Places.Same(p.SettingsFolder, p.Home) ? Visibility.Collapsed : Visibility.Visible;
        PicturesBack.Visibility = Places.Same(p.PicturesFolder, p.DefaultPictures) ? Visibility.Collapsed : Visibility.Visible;
        FolderNote.Text = note ?? (p.Missing.Count > 0
            ? $"Cannot be reached right now: {string.Join(", ", p.Missing)}. The usual folder is used until Lantern is started with it available."
            : "Your files move along. A folder with other files in it gets a Lantern folder inside. Uninstalling does not delete folders you chose yourself.");
    }

    private async void ChangeFolderClicked(object sender, RoutedEventArgs e)
    {
        var pictures = (string)((Button)sender).Tag == "pictures";
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = pictures ? "Folder for the pictures" : "Folder for the settings" };
        if (dialog.ShowDialog(this) == true) await UseFolder(dialog.FolderName, pictures);
    }

    private async void UsualFolderClicked(object sender, RoutedEventArgs e)
    {
        var pictures = (string)((Button)sender).Tag == "pictures";
        await UseFolder(pictures ? _engine.Places.DefaultPictures : _engine.Places.Home, pictures);
    }

    internal async Task UseFolder(string picked, bool pictures)
    {
        try
        {
            var folder = _engine.Places.Choose(picked, pictures, AppContext.BaseDirectory);
            if (pictures)
            {
                if (_download is not null) throw new PlaceException("The clocks are still downloading. Try again when they are done.");
                ShowFolders("Moving the pictures…");
                SettingsPage.IsEnabled = MapsPage.IsEnabled = false;
                _moving = true;
                try { await _engine.MovePictures(folder); }
                finally { _moving = false; SettingsPage.IsEnabled = MapsPage.IsEnabled = true; }
                ListMaps();
            }
            else
            {
                var use = false;
                if (!Places.Same(folder, _engine.Places.SettingsFolder) && Places.HasSettings(folder))
                {
                    var answer = MessageBox.Show(this, "There are Lantern settings in that folder already. Use those?\n\nYes: use the ones there.\nNo: replace them with the current ones.", "Lantern", MessageBoxButton.YesNoCancel);
                    if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
                    use = answer == MessageBoxResult.Yes;
                }
                _engine.MoveSettings(folder, use);
                if (use) { _loading = true; Fill(); _loading = false; ShowTexts(); }
            }
            ShowFolders("Done: " + folder);
        }
        catch (PlaceException x) { ShowFolders(x.Message); }
    }

    private void FolderClicked(object sender, RoutedEventArgs e)
    {
        var folder = (string)((Button)sender).Tag switch { "pictures" => _engine.Places.PicturesFolder, "scoreboards" => Scoreboards, _ => _engine.Places.SettingsFolder };
        try { Directory.CreateDirectory(folder); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { ShowFolders("That folder cannot be opened."); return; }
        Open(folder);
    }
}
