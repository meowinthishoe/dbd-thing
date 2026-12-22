using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lantern;

public sealed record MessageRow(string Player, string Shown, string Detail);

public sealed record MapRow(MapInfo Map, BitmapSource? Picture)
{
    public string Name => Map.Name;
    public string Realm => Map.Realm;
    public Visibility Missing => Picture is null ? Visibility.Visible : Visibility.Collapsed;
}

public partial class MainWindow : Window
{
    private const int MapKey = 1, ChatKey = 2;
    private readonly Engine _engine;
    private readonly ObservableCollection<MessageRow> _messages = [];
    private readonly ObservableCollection<string> _net = [];
    private readonly bool _loading = true;
    private CancellationTokenSource? _download;

    public MainWindow(string dataFolder)
    {
        InitializeComponent();
        Icon = Look.Icon;
        _engine = new Engine(Dispatcher, dataFolder);
        Messages.ItemsSource = _messages;
        NetList.ItemsSource = _net;
        LanguageBox.ItemsSource = Settings.Languages;
        VersionText.Text = "Version " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");
        FolderText.Text = "Settings and pictures: " + dataFolder;
        Fill();
        _loading = false;
        ShowTexts();
        Nav.SelectedIndex = 0;

        _engine.MapStatus += (l, t) => Status(MapDot, MapState, l, t);
        _engine.ChatStatus += (l, t) => Status(ChatDot, ChatState, l, t);
        _engine.GameSeen += seen =>
        {
            GameDot.Fill = seen ? Look.Good : Look.Quiet;
            GameText.Text = seen ? "Game found" : "Game not running";
        };
        _engine.Message += Add;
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
        const uint keys = Native.ModControl | Native.ModAlt | Native.ModNoRepeat;
        Native.RegisterHotKey(h, MapKey, keys, 'M');
        Native.RegisterHotKey(h, ChatKey, keys, 'T');
        _engine.Start();
    }

    private nint Hook(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != Native.WmHotKey) return 0;
        if (w == MapKey) _engine.ToggleMap();
        if (w == ChatKey) _engine.ToggleChat();
        handled = true;
        return 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        var h = new WindowInteropHelper(this).Handle;
        Native.UnregisterHotKey(h, MapKey);
        Native.UnregisterHotKey(h, ChatKey);
        _download?.Cancel();
        _engine.Dispose();
        base.OnClosed(e);
    }

    // ---------------------------------------------------------------- pages

    private void NavChanged(object sender, SelectionChangedEventArgs e) => ShowPage(Nav.SelectedIndex);

    internal void ShowPage(int page)
    {
        if (Nav.SelectedIndex != page) { Nav.SelectedIndex = page; return; }
        UIElement[] pages = [HomePage, MapsPage, ChatPage, SafetyPage];
        for (var i = 0; i < pages.Length; i++) pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == 1) ListMaps();
    }

    private static void Status(System.Windows.Shapes.Ellipse dot, TextBlock text, Light light, string what)
    {
        dot.Fill = light switch { Light.On => Look.Good, Light.Waiting => Look.Amber, Light.Trouble => Look.Bad, _ => Look.Quiet };
        text.Text = what;
    }

    internal void Add(ChatMessage m)
    {
        NoMessages.Visibility = Visibility.Collapsed;
        _messages.Insert(0, new MessageRow(m.Player, m.Foreign ? m.Translation : m.Original,
            m.Foreign ? $"{DateTime.Now:HH:mm}   {m.Language}: {m.Original}" : $"{DateTime.Now:HH:mm}"));
        while (_messages.Count > 200) _messages.RemoveAt(_messages.Count - 1);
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
        Pick(CornerBox, s.MapInWindow ? "Window" : s.MapCorner);
        Pick(ServiceBox, s.Service);
        SizeSlider.Value = s.MapSize;
        OpacitySlider.Value = s.MapOpacity;
        TextSizeSlider.Value = s.ChatTextSize;
        SecondsSlider.Value = s.ChatSeconds;
        LimitSlider.Value = s.DailyLimit;
        LanguageBox.SelectedItem = s.Language;
        FillModels(null);
    }

    private static void Pick(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag);

    private static string Picked(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

    private void SettingClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _engine.Settings;
        s.AutoMap = AutoMapBox.IsChecked == true;
        s.HideInMenus = HideMenusBox.IsChecked == true;
        if (sender == ChatOnBox)
        {
            s.ChatOn = ChatOnBox.IsChecked == true;
            _engine.ChatChanged();
            if (s.ChatOn && (_engine.StoredKey.Length == 0 || !s.ChatArea.IsUsable)) ShowPage(2);      // straight to the missing step
        }
        _engine.Save();
    }

    private void SettingPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || e.AddedItems.Count == 0) return;
        var s = _engine.Settings;
        if (sender == StyleBox) { s.MapStyle = Picked(StyleBox); ListMaps(); }
        if (sender == CornerBox)
        {
            var where = Picked(CornerBox);
            s.MapInWindow = where == "Window";
            if (!s.MapInWindow) s.MapCorner = where;
        }
        if (sender == LanguageBox) s.Language = (string)LanguageBox.SelectedItem;
        if (sender == ServiceBox && s.Service != Picked(ServiceBox))
        {
            s.Service = Picked(ServiceBox);
            KeyBox.Clear();
            FillModels(null);
            _engine.ChatChanged();
        }
        if (sender == ModelBox && ModelBox.SelectedItem is string model)
        {
            if (s.Service == "claude") s.ClaudeModel = model; else s.GeminiModel = model;
            _engine.ChatChanged();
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
        s.ChatTextSize = (int)TextSizeSlider.Value;
        s.ChatSeconds = (int)SecondsSlider.Value;
        s.DailyLimit = (int)LimitSlider.Value;
        ShowTexts();
        _engine.Save();
        if (sender == SizeSlider || sender == OpacitySlider)
        {
            if (_engine.CurrentMap is { } map) _engine.PreviewMap(map);
        }
    }

    private void ShowTexts()
    {
        var s = _engine.Settings;
        SizeText.Text = $"Size: {s.MapSize}% of the screen";
        OpacityText.Text = $"Opacity: {s.MapOpacity}%";
        TextSizeText.Text = $"Text size: {s.ChatTextSize}";
        SecondsText.Text = $"Visible for {s.ChatSeconds} s";
        LimitText.Text = $"At most {s.DailyLimit} requests a day";
        AreaState.Text = s.ChatArea.IsUsable ? "Marked. Do it again if lines are cut off or you moved the chat." : "Open the game with the chat visible, then drag a box around it.";
        ServiceNote.Text = s.Service == "claude"
            ? "Needs an API key from the Claude Console. The key is billed separately from a Claude plan. Max and Ultra plans include monthly API credit you can link under Settings > Billing on claude.ai; Free and Pro do not."
            : "Free key from Google AI Studio, no card needed. On the free tier Google may use what you send to improve its products.";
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

    private static void OpenInBrowser(string address) => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });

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
            _engine.ChatChanged();
            _engine.Save();
            Say("The key works and is saved, encrypted by Windows for your account.", Look.Good);
        }
        catch (TranslateException x) { Say(x.Message, Look.Bad); }
        finally { TestButton.IsEnabled = true; }

        void Say(string text, Brush colour) { KeyState.Text = text; KeyState.Foreground = colour; }
    }

    private async void MarkClicked(object sender, RoutedEventArgs e)
    {
        var before = WindowState;
        WindowState = WindowState.Minimized;                    // the game comes back to the front by itself
        await Task.Delay(700);
        var game = GameWindow.Find();
        var shot = game is null ? null : Shot.Take(game.Bounds);
        if (game is null || shot is null)
        {
            WindowState = before;
            AreaState.Text = "The game window was not found. Start the game in borderless or windowed mode, open the chat, and try again.";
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

    private void ListMaps()
    {
        var s = _engine.Settings;
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        MapList.ItemsSource = MapCatalog.All
            .Where(m => words.All(w => m.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || m.Realm.Contains(w, StringComparison.OrdinalIgnoreCase) || m.Aliases.Any(a => a.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Select(m => new MapRow(m, _engine.Library.Find(m, s.MapStyle) is { } c ? Pictures.Load(c.Path, 260) : null)).ToList();
        int classic = _engine.Library.Count("classic"), dark = _engine.Library.Count("dark");
        MapCount.Text = classic + dark == 0
            ? "No callout pictures yet. Download them once; they stay on this PC."
            : $"{classic} classic and {dark} dark pictures on this PC. Click a map to show it. Map images by Lethia and diesermerlin, from hens333.com/callouts.";
        DownloadButton.Content = classic + dark == 0 ? "Download all clocks" : "Download again";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) { if (!_loading) ListMaps(); }

    private void MapPicked(object sender, SelectionChangedEventArgs e)
    {
        if (MapList.SelectedItem is not MapRow row) return;
        _engine.PreviewMap(row.Map);
    }

    private void HideMapClicked(object sender, RoutedEventArgs e) { MapList.SelectedItem = null; _engine.HideMap(byUser: true); }

    private async void DownloadClicked(object sender, RoutedEventArgs e)
    {
        if (_download is not null) { _download.Cancel(); return; }
        _download = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => DownloadButton.Content = $"Cancel ({p.Done} of {p.Total})");
            DownloadButton.Content = "Cancel";
            var result = await new CalloutDownloader(_engine.Http, _engine.Library).RunAsync(progress, _download.Token);
            ListMaps();
            if (result.Failed.Count > 0) MapCount.Text = $"{result.Saved} pictures saved. Not loaded: {string.Join(", ", result.Failed.Take(6))}.";
            else if (result.Saved > 0) _engine.RefreshMap();
        }
        catch (OperationCanceledException) { ListMaps(); }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or IOException or UnauthorizedAccessException)
        {
            ListMaps();
            MapCount.Text = "The download did not work: " + x.Message;
        }
        finally { _download = null; }
    }

    private void ImportClicked(object sender, RoutedEventArgs e)
    {
        var style = _engine.Settings.MapStyle;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Folder with {style} callout pictures (the file names say which map)" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var n = _engine.Library.Import(dialog.FolderName, style);
            ListMaps();
            MapCount.Text = n == 0 ? "No file name in that folder matches a map." : $"{n} pictures imported as {style}.";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { MapCount.Text = "That folder cannot be read."; }
    }

    private void FolderClicked(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_engine.DataFolder);
        Process.Start(new ProcessStartInfo(_engine.DataFolder) { UseShellExecute = true });
    }
}
