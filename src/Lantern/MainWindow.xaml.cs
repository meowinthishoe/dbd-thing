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

public sealed record PlayerRow(string Id, string Name, string Role, Visibility CanRemove);

public partial class MainWindow : Window
{
    private const int MapKey = 1, ChatKey = 2, SearchKeyId = 3, DuelKey = 4, DuelSwitchKey = 5, DuelClearKey = 6, ReplyKeyId = 7;
    private readonly PlacePad _pad = new();
    private readonly DuelBoard _board = new();
    private readonly Engine _engine;
    private readonly ObservableCollection<MessageRow> _messages = [];
    private readonly ObservableCollection<string> _net = [];
    private bool _loading = true;
    private readonly Tray _tray;
    private bool _quitting;
    private CancellationTokenSource? _download;

    public MainWindow(string home)
    {
        InitializeComponent();
        Icon = Look.Icon;
        _engine = new Engine(Dispatcher, home);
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

        MapsPage.IsVisibleChanged += (_, _) => { if (MapsPage.IsVisible) ListMaps(); };
        IsVisibleChanged += (_, _) => Away();
        StateChanged += (_, _) => { Away(); KeepSpot(); };
        LocationChanged += (_, _) => KeepSpot();
        SizeChanged += (_, _) => KeepSpot();
        _away.Tick += (_, _) => LetGo();

        _engine.MapStatus += (l, t) => Status(MapDot, MapState, l, t);
        _engine.ChatStatus += (l, t) => Status(ChatDot, ChatState, l, t);
        _engine.GameSeen += seen =>
        {
            GameDot.Fill = seen ? Look.Good : Look.Quiet;
            GameText.Text = seen ? "Game found" : "Game not running";
        };
        _engine.Message += Add;
        _engine.PictureSent += ShowPicture;
        _engine.LobbyChanged += ShowLobby;
        _engine.DuelShown += ShowDuel;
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

    /// <param name="Used">The keys of the 1v1 are left to the game while it is off.</param>
    private sealed record KeyFor(int Id, Button Button, string Keys, Action<string> Set, bool Used = true);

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
                new(DuelKey, DuelKeysButton, s.DuelKeys, k => s.DuelKeys = k, s.DuelOn), new(DuelSwitchKey, DuelSwitchKeysButton, s.DuelSwitchKeys, k => s.DuelSwitchKeys = k, s.DuelOn),
                new(DuelClearKey, DuelClearKeysButton, s.DuelClearKeys, k => s.DuelClearKeys = k, s.DuelOn),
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
        foreach (var k in Shortcuts)
        {
            k.Button.Content = k.Keys;
            var s = Shortcut.Parse(k.Keys);
            if (h != 0 && k.Used && (s is null || !Native.RegisterHotKey(h, k.Id, s.Modifiers | Native.ModNoRepeat, s.Code))) taken.Add(k.Keys);
        }
        MapKeysHint.Text = _engine.Settings.MapKeys;
        ChatKeysHint.Text = _engine.Settings.ChatKeys;
        SearchHint.Text = $"Search: a few letters of the map or realm, then Enter  ({_engine.Settings.SearchKeys})";
        if (!_replied) ReplyNote.Text = ReplyHint;
        KeysNote.Text = taken.Count == 0 ? "" : $"{string.Join(" and ", taken)} {(taken.Count == 1 ? "does" : "do")} not work here: another program uses {(taken.Count == 1 ? "it" : "them")}. Pick other keys on the {(taken.Any(DuelHas) ? "1v1" : "Settings")} page.";
        KeysNote.Visibility = taken.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        KeysState.Text = "They work while you play. Click one to change it.";
        DuelKeysState.Text = taken.Any(DuelHas) ? KeysNote.Text : "They work while the clocks are switched on. Click one to change it.";
        return taken;

        bool DuelHas(string keys) => keys == _engine.Settings.DuelKeys || keys == _engine.Settings.DuelSwitchKeys || keys == _engine.Settings.DuelClearKeys;
    }

    private void DropKeys()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h != 0) foreach (var k in Shortcuts) Native.UnregisterHotKey(h, k.Id);
    }

    private void KeysClicked(object sender, RoutedEventArgs e)
    {
        UseKeys();
        _newKeys = (Button)sender;
        _newKeys.Focus();
        _newKeys.Content = "Press the new keys…";
        KeysState.Text = DuelKeysState.Text = "Esc keeps the ones you have.";
        DropKeys();                                             // or the old ones would do their work instead of arriving here
    }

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
        KeysState.Text = DuelKeysState.Text = NewKeys(_newKeys, Shortcut.From(held.HasFlag(ModifierKeys.Control), held.HasFlag(ModifierKeys.Alt), held.HasFlag(ModifierKeys.Shift),
            key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString()));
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
            return $"Another program uses {keys}. Still {before}.";
        }
        _engine.Save();
        return mine.Used ? $"{keys} works from now on." : $"{keys} works once the clocks are switched on.";
    }

    private nint Hook(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != Native.WmHotKey) return 0;
        if (w == MapKey) _engine.ToggleMap();
        if (w == ChatKey) _engine.ToggleChat();
        if (w == SearchKeyId) OpenSearch();
        if (w == ReplyKeyId) OpenReply();
        if (w == DuelKey) _engine.ChangeDuel(d => d.StartOrStop());
        if (w == DuelSwitchKey) _engine.ChangeDuel(d => d.Switch());
        if (w == DuelClearKey) _engine.ChangeDuel(d => d.Clear());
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
        _engine.Dispose();
        base.OnClosed(e);
    }

    // ---------------------------------------------------------------- pages

    private void NavChanged(object sender, SelectionChangedEventArgs e) => ShowPage(Nav.SelectedIndex);

    internal void ShowPage(int page)
    {
        if (Nav.SelectedIndex != page) { Nav.SelectedIndex = page; return; }
        UIElement[] pages = [HomePage, MapsPage, LobbyPage, ChatPage, DuelPage, SettingsPage, SafetyPage, UpdatesPage];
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
        ReplyButton.IsEnabled = false;
        ReplyResult.Visibility = Visibility.Collapsed;
        ReplyNote.Text = "Translating…";
        try { ShowReply(await _engine.WriteReply(text, to), to); }
        catch (TranslateException x) { ReplyNote.Text = x.Message; }
        catch (OperationCanceledException) { }                  // Lantern closes
        finally { _replying = false; ReplyButton.IsEnabled = true; }
    }

    internal void ShowReply(Reply reply, string to)
    {
        ReplyText.Text = reply.Text;
        ReplyBack.Text = reply.Back.Length > 0 ? $"It says: {reply.Back}" : "";
        ReplyResult.Visibility = Visibility.Visible;
        _replied = true;
        try
        {
            Clipboard.SetText(reply.Text);
            ReplyNote.Text = $"Copied, in {to}. Click into the game's chat and press Ctrl+V.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { ReplyNote.Text = "Another program holds the clipboard. Mark the text above and press Ctrl+C."; }
    }

    /// <summary>Exactly what went to the service, so a badly marked area can be seen.</summary>
    internal void ShowPicture(Shot? shot, string note)
    {
        PictureView.Source = shot?.ToImage();
        PictureNote.Text = $"{DateTime.Now:HH:mm}   {note}";
        PictureCard.Visibility = shot is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024} KB";

    // ---------------------------------------------------------------- settings

    private void Fill()
    {
        var s = _engine.Settings;
        AutoMapBox.IsChecked = s.AutoMap;
        ChatOnBox.IsChecked = s.ChatOn;
        HideMenusBox.IsChecked = s.HideInMenus;
        Pick(StyleBox, s.MapStyle);
        NamesBox.IsChecked = s.MapNames;
        LookBoxUpdates.IsChecked = s.LookForUpdates;
        TrayBox.IsChecked = s.CloseToTray;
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
        DuelNameABox.Text = s.DuelNameA;
        DuelNameBBox.Text = s.DuelNameB;
        Pick(DuelPlaceBox, s.DuelPlace);
        DuelSizeSlider.Value = s.DuelSize;
        _engine.RefreshDuel(preview: false);
        ShowDuel();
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
        s.MapNames = NamesBox.IsChecked == true;
        s.LookForUpdates = LookBoxUpdates.IsChecked == true;
        s.CloseToTray = TrayBox.IsChecked == true;
        s.LookForMaps = MapsBox.IsChecked == true;
        ShowTray();
        if (sender == ChatOnBox)
        {
            s.ChatOn = ChatOnBox.IsChecked == true;
            _engine.ChatChanged(again: false);
            ShowTexts();
            if (s.ChatOn && (_engine.StoredKey.Length == 0 || !s.ChatArea.IsUsable)) ShowPage(3);      // straight to the missing step
        }
        _engine.Save();
        if (sender == NamesBox) _engine.RefreshMap();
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
        if (sender == LanguageBox) { s.Language = (string)LanguageBox.SelectedItem; _engine.ChatChanged(); }     // what is on the screen is translated anew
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
        int classic = _engine.Library.Count("classic"), dark = _engine.Library.Count("dark");
        MapCount.Text = classic + dark == 0
            ? _download is not null ? "Downloading the clocks from hens333.com. They stay on this PC." : "No clocks yet. Lantern downloads them when it starts, or press the button."
            : $"{classic} classic and {dark} dark pictures on this PC. Click a map to show it. Map images by Lethia and diesermerlin, from hens333.com/callouts.";
        if (_download is null) DownloadButton.Content = classic + dark == 0 ? "Download all clocks" : "Check for new maps";
        AgainButton.Visibility = classic + dark == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal int Fitting(string text) => MapSearch.Find(text).Count;

    private void ShowFound()
    {
        var found = MapSearch.Find(Search.Text).Select(m => _rows.GetValueOrDefault(m.Id)).OfType<MapRow>().ToList();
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
            if (_engine.HadSettings) ShowPage(7);               // updated: here is what changed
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

    private readonly System.Windows.Threading.DispatcherTimer _hourly = new() { Interval = TimeSpan.FromHours(1) };
    private DateTime _updateLooked;
    private bool _looking;

    private async Task DailyLook()
    {
        if (_quitting) return;
        var now = DateTime.UtcNow;
        var update = LookForUpdate(TimeSpan.FromHours(23));     // at the same time: the pictures can take minutes
        var none = CalloutLibrary.Styles.Any(style => _engine.Library.Count(style) == 0);
        if (none || (_engine.Settings.LookForMaps && now - _engine.Library.Index.Checked > TimeSpan.FromHours(23))) await Download(everything: false, quiet: !none);
        await update;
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

    private void ShowUpdateClicked(object sender, RoutedEventArgs e) => ShowPage(7);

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
        _board.Show(d, s.DuelNameA, s.DuelNameB);
        DuelButtons.IsEnabled = s.DuelOn;
        DuelStartButton.Content = d.Running ? "Stop" : d.Finished ? "Next round" : "Start";
        DuelSizeText.Text = $"Size: {s.DuelSize}% of the screen";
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

    private void DuelPointClicked(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;                 // the player, and a minus for one less
        _engine.ChangeDuel(d => d.Correct(tag[0] - '0', tag.Length > 1 ? -1 : 1));
    }

    private void DuelNamed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.DuelNameA = Lobby.CleanName(DuelNameABox.Text);
        _engine.Settings.DuelNameB = Lobby.CleanName(DuelNameBBox.Text);
        _engine.RefreshDuel(preview: true);
        _engine.SaveSoon();
    }

    private void DuelPlaced(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.AddedItems.Count == 0) return;
        _engine.Settings.DuelPlace = Picked(DuelPlaceBox);
        _engine.RefreshDuel(preview: true);
        _engine.Save();
    }

    private void DuelSized(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _engine.Settings.DuelSize = (int)DuelSizeSlider.Value;
        _engine.RefreshDuel(preview: true);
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
                _ => "The host closed the lobby.",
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
            { Status: LobbyStatus.WaitingForHost } => (Light.Waiting, "The host does not answer. Is their Lantern open, and is the code right?"),
            { Status: LobbyStatus.In } => (Light.On, players.Count == 1 ? "Your lobby is open. Send the invite to your friends." : $"{players.Count} of {Lobby.MaxPlayers} players"),
            _ => (Light.Waiting, "Asking the host…"),
        };
        Status(LobbyDot, LobbyState, light, text);
        PlayerList.ItemsSource = players.Select(p => new PlayerRow(p.Id, p.Name, (p.IsMe ? "   you" : "") + (p.IsHost ? "   host" : ""),
            lobby.IsHost && !p.IsMe ? Visibility.Visible : Visibility.Collapsed)).ToList();
        LeaveButton.Content = lobby.IsHost ? "Close lobby" : "Leave";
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

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        var style = _engine.Settings.MapStyle;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Folder with {style} callout pictures (the file names say which map)" };
        if (dialog.ShowDialog(this) != true) return;
        ImportButton.IsEnabled = SettingsPage.IsEnabled = false;        // the pictures' folder must not move meanwhile
        MapCount.Text = "Reading the pictures…";
        try
        {
            var library = _engine.Library;
            var n = await Task.Run(() => library.Import(dialog.FolderName, style));
            ListMaps();
            if (n > 0) _engine.RefreshMap();
            MapCount.Text = n == 0 ? "No file name in that folder matches a map." : $"{n} pictures imported as {style}.";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { MapCount.Text = "That folder cannot be read."; }
        finally { ImportButton.IsEnabled = SettingsPage.IsEnabled = true; }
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
        var folder = (string)((Button)sender).Tag == "pictures" ? _engine.Places.PicturesFolder : _engine.Places.SettingsFolder;
        try { Directory.CreateDirectory(folder); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { ShowFolders("That folder cannot be opened."); return; }
        Open(folder);
    }
}
