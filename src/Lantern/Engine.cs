using System.IO;
using System.Net.Http;
using System.Windows.Threading;

namespace Lantern;

internal enum Light { Off, Waiting, On, Trouble }

/// <summary>
/// The two loops behind the window: one looks for the map name, one looks at the marked chat area. Both read the screen
/// only while the game is the window in front, so nothing else is ever looked at.
/// </summary>
internal sealed class Engine : IDisposable
{
    private static readonly TimeSpan MapEvery = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ChatEvery = TimeSpan.FromMilliseconds(500);

    private readonly Dispatcher _ui;
    private readonly CancellationTokenSource _stop = new();
    private TextReader _reader = new("");
    private GameWords _words = new([]);
    private readonly RecentText _recent = new();
    private readonly MapOverlay _mapOverlay = new();
    private readonly ChatOverlay _chatOverlay = new();
    private readonly DuelOverlay _duelOverlay = new();
    private readonly DispatcherTimer _duelClock = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly TimersOverlay _timersOverlay = new();
    private readonly NoteOverlay _noteOverlay = new();
    private readonly DispatcherTimer _timersClock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DuelWindow? _duelWindow;
    private MapWindow? _mapWindow;
    private readonly ChatWatch _watch = new();
    private readonly InputBar _inputBar = new();
    private readonly ChatHistory _history = new();
    private readonly HttpClient _http;

    private MapInfo? _map;                 // shown now, or shown last when hidden
    private bool _mapShown;
    private bool _picture;                 // there is a picture for it
    private DateTime _previewUntil;
    private (string Id, DateTime Until) _dismissed = ("", default);
    private string? _keyProblem;

    /// <summary>false the very first time Lantern is opened.</summary>
    public bool HadSettings { get; }
    public Settings Settings { get; private set; }
    public NetLog Log { get; } = new();
    public CalloutLibrary Library { get; private set; }
    public RequestBudget Budget { get; }
    private readonly BackupModel _backup;
    public Places Places { get; }
    private string SettingsPath => Places.SettingsFile(Places.SettingsFolder);
    public bool CanRead => _reader.Available;

    // All raised on the window's thread
    public event Action<Light, string>? MapStatus;
    public event Action<Light, string>? ChatStatus;
    public event Action<bool>? GameSeen;
    public bool GameInFront { get; private set; }
    public event Action<ChatMessage>? Message;
    /// <summary>The last picture that was sent and what came of it; null when it no longer says anything. Kept in memory only.</summary>
    public event Action<Shot?, string>? PictureSent;

    public Engine(Dispatcher ui, string home)
    {
        _ui = ui;
        Places = new Places(home);
        HadSettings = File.Exists(SettingsPath);
        Settings = Settings.Load(SettingsPath);
        Library = new CalloutLibrary(Places.PicturesFolder, PictureConverter.ToPng);
        MapCatalog.Learn(Library.Index.Maps);
        Budget = new RequestBudget(TimeSpan.FromSeconds(6.5), Settings.DailyLimit);     // about 9 a minute, inside the free limits
        Budget.Restore(Settings.UsedDay, Settings.UsedCount);
        _backup = new BackupModel(Budget);
        _http = GuardedHandler.CreateClient(Log);
        Art = new GamePictures(_http, Path.Combine(home, "game pictures"));
        Art.Came += () => _ui.BeginInvoke(() => PicturesCame?.Invoke());
        Faces.Use(Art, () => Settings.Boards.Pictures);
        _duelClock.Tick += (_, _) => ShowDuel();
        _timersClock.Tick += (_, _) => ShowTimers();
        Duel.SetPlayers(Settings.DuelPlayers);
        Duel.FirstTo = Settings.DuelFirstTo;
        Duel.CountDown = Settings.DuelCountdown;
        Perks = PerkBook.Load(home);
        WordsChanged();
    }

    public HttpClient Http => _http;
    public GamePictures Art { get; }
    /// <summary>One that an overlay waits for is here.</summary>
    public event Action? PicturesCame;

    public void Start()
    {
        Note("Lantern started");
        _ = Loop(MapEvery, MapLook);
        _ = Loop(ChatEvery, ChatLook);
        _ = Loop(TimeSpan.FromSeconds(1), () =>
        {
            Lobby?.Tick();
            if (_namesDue is { } due && DateTime.Now >= due) SendDuel();
            if (_saveDue) Save();
            return Task.CompletedTask;
        });
    }

    /// <summary>The settings live in another folder from now on: the ones in use, or the ones that are already there.</summary>
    public void MoveSettings(string folder, bool useThoseThere)
    {
        var old = SettingsPath;
        if (Places.Same(Places.SettingsFolder, folder)) return;
        if (useThoseThere)
        {
            Places.UseForSettings(folder);                      // throws when the choice cannot be saved: then nothing has changed
            Settings = Settings.Load(Places.SettingsFile(folder));
            Budget.PerDay = Settings.DailyLimit;
            Budget.Restore(Settings.UsedDay, Settings.UsedCount);
            ChatChanged();
            WordsChanged();
            KeepSeat(anew: true);
        }
        else
        {
            try { Settings.Save(Places.SettingsFile(folder)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new PlaceException("The settings could not be saved there. Nothing was changed."); }
            Places.UseForSettings(folder);
        }
        try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        RefreshMap();
    }

    public async Task MovePictures(string folder)
    {
        await Task.Run(() => Places.MovePictures(folder));
        Library = new CalloutLibrary(Places.PicturesFolder, PictureConverter.ToPng);
        MapCatalog.Learn([.. MapCatalog.Learned, .. Library.Index.Maps]);       // the folder may have clocks from before
        RefreshMap();
    }

    private bool _saveDue;

    /// <summary>For sliders and dragging: once a second instead of on every step.</summary>
    public void SaveSoon() => _saveDue = true;

    public void Save()
    {
        _saveDue = false;
        Budget.PerDay = Settings.DailyLimit;
        (Settings.UsedDay, Settings.UsedCount) = (Budget.Day, Budget.Used);
        try { Settings.Save(SettingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Runs on the window's thread between looks; the reading itself happens on others.</summary>
    private async Task Loop(TimeSpan every, Func<Task> look)
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await look(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Trace(e); }
            try { await Task.Delay(every, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private int _traced;
    internal void Trace(Exception e)
    {
        if (_traced++ > 50) return;
        try { File.AppendAllText(Path.Combine(Places.Home, "errors.txt"), $"{DateTime.Now:s} {e}\n\n"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    // ---------------------------------------------------------------- map

    private readonly MapVote _vote = new();
    private bool _hard;
    private int _look;
    private readonly Scene _scene = new();
    private int _outside;                  // looks with the map up and no menu
    private bool SeenOutside => _outside >= 5;                  // that was a match: once a menu comes, it is over
    private bool _busyReading;
    private bool _gameThere;

    private async Task MapLook()
    {
        var game = GameWindow.Find();
        var there = game is not null || GameWindow.Exists();
        GameInFront = game is { InFront: true };
        if (there != _gameThere) Note((_gameThere = there) ? "game found" : "game closed");
        GameSeen?.Invoke(there);
        Place(game);
        if (_busyReading) return;
        if (!there) { _scene.GameClosed(); _look = 0; }        // a match goes on while the game is only minimized
        if (!Settings.AutoMap)
        {
            MapStatus?.Invoke(Light.Off, "Off. Pick maps by hand on the Maps page.");
            if (!Settings.ChatOn) { _scene.GameClosed(); return; }      // then the screen is never read, and nobody knows where the game is
        }
        else if (!_reader.Available) { MapStatus?.Invoke(Light.Trouble, "Windows text recognition is missing. Add English under Windows Settings > Language."); }
        else if (!there) MapStatus?.Invoke(Light.Waiting, "Waiting for the game window.");
        else if (game is not { InFront: true }) MapStatus?.Invoke(Light.Waiting, "Paused while the game is in the background.");
        if (game is not { InFront: true }) return;
        SeeIfVisible(game);
        if (!_reader.Available) return;

        _busyReading = true;
        try
        {
            // reading is what costs the most by far, and a match is when the PC has the least to spare
            var settled = _scene.Settled(DateTime.Now);
            var forName = !settled || _look % 4 == 0;
            IReadOnlyList<string> lines = [];
            MapInfo? map = null;
            if (forName)
            {
                _hard = !_hard;
                lines = await ReadArea(game, Area.MapName, _hard);
                var match = _words.Map(lines);
                if (match is null) _recent.Add(lines);
                if (match is not null) _scene.Hint(DateTime.Now);
                map = _vote.Push(match);
                if (map is not null) MapRead = map.Name;
            }
            var signs = new Signs(map is not null, false, false);
            if (map is null && (_mapShown || Settings.ChatOn || _scene.Now == Scene.Kind.Match || NotEnglish || _nothingYet > 150))
            {
                // one of the two places per look
                var forButton = settled ? !forName : _look % 2 == 0;
                _look++;
                if (forButton || !_words.Main(lines))
                {
                    var read = await ReadArea(game, forButton ? Area.MenuButton : Area.MainMenu, hard: false);
                    signs = forButton ? signs with { Button = _words.Button(read) } : signs with { MainMenu = _words.Main(read) };
                    if (!signs.Button && !signs.MainMenu) _recent.Add(read);
                }
                else signs = signs with { MainMenu = true };
            }
            // gone to the back or minimized meanwhile? Then this may have been read from another window: it says nothing
            if (GameWindow.Find()?.InFront != true) return;
            _nothingYet = signs != default ? 0 : _nothingYet + 1;
            var before = _scene.Now;
            if (_scene.See(signs, DateTime.Now))
            {
                Budget.NewScreen();
                // a map picked while still in the menu waits for the match; one that was up during a match is done
                if (before == Scene.Kind.Match || _mapShown && SeenOutside)
                {
                    if (_mapShown && Settings.HideInMenus) HideMap(byUser: false);
                    Lobby?.MatchOver();                         // also when this player had hidden the map or keeps it in menus
                }
            }
            if (_scene.Now != before) Note("screen: " + _scene.Now);
            var begins = before != Scene.Kind.Match && _scene.Now == Scene.Kind.Match;
            if (!SeenOutside) _outside = _scene.Now != Scene.Kind.Menu && _mapShown && !signs.Button && !signs.MainMenu ? _outside + 1 : 0;

            if (Settings.AutoMap && map is not null && !(map.Id == _dismissed.Id && DateTime.Now < _dismissed.Until))
            {
                var other = !_mapShown || map.Id != _map?.Id;
                if (other) { Note("map read: " + map.Name); ShowMap(map); }
                if (other || begins) Lobby?.Pick(map, byHand: false);       // the picture may be up already, picked by hand or kept from before
            }
            Place(GameWindow.Find());
            if (!Settings.AutoMap) return;
            if (!_mapShown && _scene.Now != Scene.Kind.Match && _nothingYet * MapEvery > TimeSpan.FromMinutes(5)) MapStatus?.Invoke(Light.Waiting, "No map name for a while. If the game is not in English, teach Lantern its words on the Settings page.");
            else if (!_mapShown) MapStatus?.Invoke(Light.On, "Watching for the map name.");
            else if (InMenu) MapStatus?.Invoke(Light.On, $"{_map!.Name}: hidden until the match starts.");
            else MapStatus?.Invoke(Light.On, _picture ? $"{_map!.Name}, {_map.Realm}" : $"{_map!.Name}: no callout picture yet.");
        }
        finally { _busyReading = false; }
    }

    private Task<IReadOnlyList<string>> ReadArea(GameWindow game, Area area, bool hard) => Task.Run(async () =>
    {
        return Shot.TakeForReading(area.On(game.Bounds), game.Bounds.Height, hard) is { } picture ? await _reader.ReadAsync(picture) : [];
    });

    // ---- for the check of the setup

    /// <summary>The last map that was read from the game since the start.</summary>
    public string? MapRead { get; private set; }
    private bool? _visible;
    private int _black;

    /// <summary>In a true full screen Windows only hands out black. Looked at until something was seen once.</summary>
    private void SeeIfVisible(GameWindow game)
    {
        if (_visible == true) return;
        var middle = Shot.Take(new Area(0.3, 0.3, 0.4, 0.4).On(game.Bounds));
        if (middle is null) return;
        for (var i = 0; i < middle.Bgra.Length; i++)
            if (i % 4 != 3 && middle.Bgra[i] > 24) { _visible = true; return; }
        if (++_black >= 5) _visible = false;                    // a loading screen is black, too, but not for so long
    }

    public SetupFacts Setup(IReadOnlyList<string> keysTaken) => new()
    {
        GameThere = GameWindow.Exists(), Minimized = GameWindow.Exists() && GameWindow.Find() is null, PictureSeen = _visible, CanRead = CanRead, English = !NotEnglish, AutoMap = Settings.AutoMap,
        MapRead = MapRead, Pictures = CalloutLibrary.Styles.Sum(Library.Count), KeysTaken = keysTaken, ChatOn = Settings.ChatOn, KeySaved = StoredKey.Length > 0,
        ChatProblem = _keyProblem ?? _trouble, ChatMarked = Settings.ChatArea.IsUsable,
    };

    private int _nothingYet;               // looks in a row without a word Lantern knows

    /// <summary>Then the lobby and the menu are always looked at, or there would be no words to pick from.</summary>
    private bool NotEnglish => Settings.GameLanguage.Length > 0 || Settings.GameWords.Count > 0;

    /// <summary>What was read from the game last, to be taught.</summary>
    public IReadOnlyList<string> RecentLines => _recent.Lines;

    /// <summary>Another language of the game, or another word that was taught.</summary>
    public void WordsChanged()
    {
        _words = new GameWords(Settings.GameWords);
        _reader = new TextReader(Settings.GameLanguage);
        _nothingYet = 0;
    }

    private bool InMenu => Settings.HideInMenus && _scene.Now == Scene.Kind.Menu;

    internal Scene.Kind Where => _scene.Now;
    public MapInfo? CurrentMap => _mapShown ? _map : null;

    public void ShowMap(MapInfo map)
    {
        if (!_mapShown || _map?.Id != map.Id) _outside = 0;
        if (_map?.Id != map.Id) _big = false;
        _map = map;
        _mapShown = true;
        Draw(map);
        if (_mapWindow is { IsVisible: false }) _mapWindow.Show();
        Place(GameWindow.Find());
    }

    private void Draw(MapInfo map)
    {
        var callout = Library.Find(map, Settings.MapStyle);
        _drawnFor = Math.Max(GameWindow.Find()?.Bounds.Height ?? 0, PrimaryScreen().Height);
        // the own window can be pulled to any size; over the game only so much of the picture can be seen
        var picture = callout is null ? null : Load(callout.Path, Settings.MapInWindow ? int.MaxValue : (_drawnFor * (_big ? BigSize : Settings.MapSize) / 100 / 100 + 1) * 100);
        _picture = picture is not null;
        // only the classic pictures carry their name
        var note = callout is null ? "" : !callout.Exact ? $"{map.Name}: only the first layout has a picture" : callout.Style != "classic" && Settings.MapNames ? map.Name : "";
        if (picture is not null) _mapOverlay.Set(picture, note, _big ? 100 : Settings.MapOpacity, Settings.MapRotation);
        if (!Settings.MapInWindow) return;
        if (_mapWindow is null)
        {
            var window = _mapWindow = new MapWindow(Settings.MapSpot);
            window.Moved += spot => { Settings.MapSpot = spot; SaveSoon(); };
            // closed by the user: the same as hiding the map, so that it does not come back with the next change of a setting
            window.Closed += (_, _) => { if (_mapWindow == window) { _mapWindow = null; if (_mapShown) HideMap(byUser: true); } };
        }
        _mapWindow.Set(picture, map.Name, Settings.MapRotation);
    }

    private int _drawnFor;                 // height of the screen the picture is sharp enough for
    private (string Path, DateTime Written, int Height, System.Windows.Media.Imaging.BitmapSource? Picture) _loaded;

    /// <summary>The last picture stays in memory: the sliders draw it again on every step.</summary>
    private System.Windows.Media.Imaging.BitmapSource? Load(string path, int height)
    {
        var written = File.GetLastWriteTimeUtc(path);
        if (_loaded.Picture is null || _loaded.Path != path || _loaded.Written != written || _loaded.Height < height) _loaded = (path, written, height, Pictures.Load(path, height));
        return _loaded.Picture;
    }

    public void HideMap(bool byUser)
    {
        if (_mapShown) Note(byUser ? "map hidden" : "map hidden after the match");
        if (byUser && _map is not null) _dismissed = (_map.Id, DateTime.Now.AddSeconds(45));
        _mapShown = _big = false;
        _previewUntil = default;
        if (byUser) _mapWindow?.Hide();                         // after a match it stays: it is in nobody's way there
        Place(GameWindow.Find());
    }

    public void ToggleMap()
    {
        if (InSight) HideMap(byUser: true);
        else if (_map is not null)
        {
            _scene.Asked(DateTime.Now);
            if (InMenu) PreviewMap(_map); else ShowMap(_map);
        }
    }

    private const int BigSize = 88;                             // percent of the game's height
    private bool _big, _hiddenBefore;

    public bool IsBig => _big;

    /// <summary>Its key: the map large in the middle, also when it was hidden or has a window of its own. The same key puts everything back.</summary>
    public void ToggleBigMap()
    {
        if (_map is not { } map) return;
        if (_big)
        {
            _big = false;
            if (_hiddenBefore) HideMap(byUser: true); else { _previewUntil = default; Draw(map); Place(GameWindow.Find()); }
            return;
        }
        if (GameWindow.Find() is not { InFront: true }) return;                    // there would be nothing to see until much later
        _hiddenBefore = !_mapShown;
        if (_hiddenBefore) { _scene.Asked(DateTime.Now); ShowMap(map); }
        _big = true;
        Draw(map);
        Place(GameWindow.Find());
    }

    /// <summary>Not so for a map that waits for the match while a menu is up: there the shortcut shows it.</summary>
    private bool InSight => Settings.MapInWindow ? _mapWindow?.IsVisible == true : _mapShown && (!InMenu || DateTime.Now < _previewUntil);

    /// <summary>A click or the search: shown here and in the lobby.</summary>
    public void PickMap(MapInfo map)
    {
        Note("map picked: " + map.Name);
        _scene.Asked(DateTime.Now);
        PreviewMap(map);
        Lobby?.Pick(map, byHand: true);
    }

    /// <summary>Shows the overlay for a few seconds even without the game, to try size and place.</summary>
    public void PreviewMap(MapInfo map)
    {
        ShowMap(map);
        _previewUntil = DateTime.Now.AddSeconds(8);
        Place(GameWindow.Find());
    }

    /// <summary>While the place is dragged: only moves the picture, without loading it again.</summary>
    public void PreviewPlace()
    {
        if (!_mapShown) return;
        _previewUntil = DateTime.Now.AddSeconds(8);
        Place(GameWindow.Find());
    }

    /// <summary>After a change in the settings.</summary>
    public void RefreshMap()
    {
        if (!Settings.MapInWindow && _mapWindow is { } window) { _mapWindow = null; window.Close(); }
        if (_map is null) return;
        if (_mapShown) ShowMap(_map); else if (_mapWindow is not null) Draw(_map);
    }

    private void Place(GameWindow? game)
    {
        var preview = DateTime.Now < _previewUntil;
        var area = game?.Bounds ?? (preview ? PrimaryScreen() : default);
        var visible = !area.IsEmpty && (game?.InFront == true || preview);
        if (_mapShown && _picture && visible && _big)
        {
            if (area.Height > _drawnFor) Draw(_map!);
            _mapOverlay.ShowAt(OverlayPlacement.Map(area, 50, 50, BigSize, _mapOverlay.Aspect, Settings.MapRotation, area.Height / 60));
        }
        else if (_mapShown && _picture && !Settings.MapInWindow && visible && (preview || !InMenu))
        {
            if (area.Height > _drawnFor) Draw(_map!);           // the game went to a bigger screen
            _mapOverlay.ShowAt(OverlayPlacement.Map(area, Settings.MapX, Settings.MapY, Settings.MapSize, _mapOverlay.Aspect, Settings.MapRotation, area.Height / 60));
        }
        else if (_mapOverlay.IsVisible) _mapOverlay.Hide();
        if (preview && (game?.InFront != true || InMenu) && _previewUntil != default)
            _ = Task.Delay(8200).ContinueWith(_ => _ui.BeginInvoke(() => { if (DateTime.Now >= _previewUntil) Place(GameWindow.Find()); }), TaskScheduler.Default);

        if (Settings.DuelOn && (game?.InFront == true || DateTime.Now < _duelPreview))
            _duelOverlay.ShowAt(OverlayPlacement.Duel(game?.Bounds ?? PrimaryScreen(), Settings.DuelPlace, DuelBoard.HeightOf(Settings.DuelLook, Settings.DuelSize), DuelBoard.Aspect(Settings.DuelLook)));
        else if (_duelOverlay.IsVisible) _duelOverlay.Hide();

        var trying = DateTime.Now < _timersPreview;
        if (Settings.TimersOn && (_timers.Any && game?.InFront == true || trying))
            _timersOverlay.ShowAt(OverlayPlacement.Timers(game?.Bounds ?? PrimaryScreen(), Settings.TimersRight, Settings.TimersSize, TimersOverlay.HeightOf(Settings.TimersLook, TimerRows), TimersOverlay.Aspect(Settings.TimersLook, TimerRows)));
        else if (_timersOverlay.IsVisible) _timersOverlay.Hide();

        if (_chatOverlay.HasLines && Settings.ChatArea.IsUsable && game?.InFront == true)
            _chatOverlay.ShowAt(OverlayPlacement.Chat(game.Bounds, Settings.ChatArea.On(game.Bounds)));
        else if (_chatOverlay.IsVisible) _chatOverlay.Hide();
    }

    private static PixelRect PrimaryScreen()
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? default;
        return new PixelRect(b.X, b.Y, b.Width, b.Height);
    }

    // ---------------------------------------------------------------- 1v1

    private DateTime _duelPreview;

    public Duel Duel { get; } = new();
    /// <summary>Something else to show, many times a second while a clock runs.</summary>
    public event Action? DuelShown;

    /// <summary>One of its keys or buttons. Without the 1v1 switched on nothing happens.</summary>
    public void ChangeDuel(Action<Duel> what)
    {
        if (!Settings.DuelOn) return;
        what(Duel);
        _countMine = Duel.Count > 0;
        _duelClock.IsEnabled = Duel.Running;                    // a clock that stands costs nothing
        ShowDuel();
        SendDuel();
    }

    /// <summary>The lobby plays along: every key and button works for all who share it.</summary>
    public bool DuelShared { get; private set; }

    /// <summary>The names or the number of rounds came from somebody else.</summary>
    public event Action? DuelTaken;

    private DateTime? _namesDue;           // names are typed letter by letter: sent once when that is done

    /// <summary>Joins the 1v1 of the lobby, or shares this one when there is none yet.</summary>
    public void ShareDuel(bool on)
    {
        DuelShared = on && Lobby is not null && Settings.DuelOn;
        if (DuelShared)
        {
            if (Lobby!.Duel is { } there) TakeDuel(there.State);
            else
            {
                var players = Lobby.Players;
                if (Settings.DuelNames.All(n => n.Length == 0) && players.Count > 0)
                {
                    NameDuel([.. players.Take(Duel.Players).Select(p => p.Name)]);
                    SaveSoon();
                    ShowDuel();
                    DuelTaken?.Invoke();
                }
                SendDuel();
            }
        }
        LobbyChanged?.Invoke();
    }

    /// <summary>The players beyond the ones given keep their names.</summary>
    public void NameDuel(IReadOnlyList<string> names)
    {
        var n = names.Concat(Settings.DuelNames.Skip(names.Count)).ToList();
        (Settings.DuelNameA, Settings.DuelNameB, Settings.DuelNameC, Settings.DuelNameD) = (n[0], n[1], n[2], n[3]);
    }

    public void DuelNamed() { if (DuelShared) _namesDue = DateTime.Now.AddSeconds(1.5); }

    private void SendDuel()
    {
        _namesDue = null;
        if (DuelShared) Lobby?.Share(Duel.State(Settings.DuelNames));
    }

    private void TakeDuel(DuelState state)
    {
        Duel.Take(state);
        NameDuel(state.Names ?? [state.NameA, state.NameB]);
        (Settings.DuelFirstTo, Settings.DuelPlayers) = (Duel.FirstTo, Duel.Players);
        _namesDue = null;
        _duelClock.IsEnabled = Duel.Running;
        SaveSoon();
        ShowDuel();
        DuelTaken?.Invoke();
    }

    /// <summary>The clocks in an ordinary window, which programs for streaming can show on their own.</summary>
    public void ToggleDuelWindow()
    {
        if (_duelWindow is { } open) { open.Close(); return; }
        if (!Settings.DuelOn) return;
        var window = _duelWindow = new DuelWindow(Settings.DuelSpot);
        window.Moved += spot => { Settings.DuelSpot = spot; SaveSoon(); };
        window.Closed += (_, _) => { if (_duelWindow == window) _duelWindow = null; DuelShown?.Invoke(); };
        window.Show();
        ShowDuel();
    }

    public bool DuelWindowOpen => _duelWindow is not null;

    /// <summary>After a change in the settings: shown for a few seconds even without the game, to try size and place.</summary>
    public void RefreshDuel(bool preview)
    {
        if (!Settings.DuelOn)
        {
            var shared = DuelShared;
            DuelShared = false;                                 // the others play on
            Duel.Clear();
            _duelClock.Stop();
            _duelWindow?.Close();
            if (shared) LobbyChanged?.Invoke();
        }
        _duelPreview = preview ? DateTime.Now.AddSeconds(8) : default;     // the next look after that hides it
        ShowDuel();
        Place(GameWindow.Find());
    }

    private int _counted;                  // the number that was shown last
    private bool _countMine;

    /// <summary>A sound for each number, and once more when the clock starts. Whoever pressed the key then tells the lobby again: versions before 0.20 do not know of the countdown.</summary>
    private void CountDuel()
    {
        var count = Duel.Count;
        if (count == _counted) return;
        var starts = count == 0 && Duel.Running;
        _counted = count;
        if (count > 0 || starts) Beep(starts);
        if (starts && _countMine) SendDuel();
        if (count == 0) _countMine = false;
    }

    private void ShowDuel()
    {
        CountDuel();
        _duelOverlay.Board.Show(Duel, Settings.DuelNames, Settings.DuelLook, Settings.DuelColour);
        _duelWindow?.Board.Show(Duel, Settings.DuelNames, Settings.DuelLook, Settings.DuelColour);
        DuelShown?.Invoke();
    }

    // ---------------------------------------------------------------- timers

    private readonly Timers _timers = new();
    private DateTime _timersPreview;

    /// <summary>One of their keys or buttons. While they are switched off nothing happens.</summary>
    public void ToggleTimer(int timer)
    {
        if (!Settings.TimersOn || timer >= Settings.Timers.Count) return;
        _timers.StartOrStop(timer, Settings.Timers[timer].Seconds);
        _timersPreview = default;
        ShowTimers();
        Place(GameWindow.Find());
    }

    private int TimerRows => Math.Min(Settings.Timers.Count, Timers.Rows);

    public TimeSpan? TimerLeft(int timer) => _timers.Left(timer);

    public void RemoveTimer(int timer)
    {
        Settings.Timers.RemoveAt(timer);
        _timers.Remove(timer);
        RefreshTimers(preview: false);
    }
    public event Action? TimersShown;

    /// <summary>After a change in the settings: shown for a few seconds even without the game, to try size and place.</summary>
    public void RefreshTimers(bool preview)
    {
        if (!Settings.TimersOn) _timers.Clear();
        _timersPreview = preview && Settings.TimersOn ? DateTime.Now.AddSeconds(8) : default;
        ShowTimers();
        Place(GameWindow.Find());
    }

    private void ShowTimers()
    {
        var trying = DateTime.Now < _timersPreview;
        _timersOverlay.Show(_timers, Settings.Timers, Settings.TimersRight, all: trying, Settings.TimersLook);
        _timersClock.IsEnabled = _timers.Any || trying;
        if (_timers.RanOut() && Settings.TimersSound) Ring();
        TimersShown?.Invoke();
    }

    private System.Media.SoundPlayer? _chime, _beep, _go;

    private void Beep(bool go)
    {
        try { (go ? _go ??= new(new MemoryStream(Chime.Beep(true))) : _beep ??= new(new MemoryStream(Chime.Beep(false)))).Play(); }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException) { }
    }

    /// <summary>Goes on beside the program; a PC without a sound device stays silent.</summary>
    public void Ring()
    {
        try { (_chime ??= new System.Media.SoundPlayer(new MemoryStream(Chime.Wav()))).Play(); }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException) { }
    }

    /// <summary>Over the game for a moment. Without the game in front there is nobody to read it there.</summary>
    public void SayOverGame(string text) { if (GameWindow.Find() is { InFront: true } game) _noteOverlay.Say(text, OverlayPlacement.Note(game.Bounds)); }

    // ---------------------------------------------------------------- perks

    /// <summary>Empty until the user wants it for the first time.</summary>
    public PerkBook Perks { get; internal set; }

    /// <summary>Asks for the list when there is none or it is old. An old one is better than none.</summary>
    /// <exception cref="HttpRequestException">There is none, and the site did not give one.</exception>
    public async Task GetPerks()
    {
        if (Perks.Perks.Count > 0 && DateTime.UtcNow - Perks.Loaded < PerkBook.GoodFor) return;
        try { Perks = await PerkBook.AskAsync(_http, _stop.Token); }
        catch (HttpRequestException) when (Perks.Perks.Count > 0) { return; }
        try { Perks.Save(Places.Home); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public event Action<string, Build>? BuildRolled;

    // ---------------------------------------------------------------- lobby

    public Lobby? Lobby { get; private set; }
    public event Action? LobbyChanged;

    /// <param name="wire">Only for the self-test: something else than the relay.</param>
    /// <param name="back">The place this player had before Lantern was closed.</param>
    public void EnterLobby(Invite invite, bool host, ILobbyWire? wire = null, LobbySeat? back = null)
    {
        LeaveLobby();
        // the listener is made and closed with the lobby: without one there is no connection to the relay
        var lobby = new Lobby(invite, Settings.PlayerName, host, wire ?? new Relay(_http, GuardedHandler.CreateListener(Log), invite.Channel), back: back);
        Lobby = lobby;
        lobby.Changed += () => _ui.BeginInvoke(() => { if (Lobby == lobby) { NoteLobby(lobby); KeepSeat(); LobbyChanged?.Invoke(); } });
        lobby.MapPicked += (map, by) => _ui.BeginInvoke(() =>
        {
            if (Lobby != lobby || (_mapShown && _map?.Id == map.Id)) return;
            _scene.Asked(DateTime.Now);
            Note("map from the lobby: " + map.Name);
            ShowMap(map);
        });
        lobby.DuelChanged += () => _ui.BeginInvoke(() =>
        {
            if (Lobby != lobby) return;
            if (DuelShared && lobby.Duel is { } now) TakeDuel(now.State);
            LobbyChanged?.Invoke();
        });
        lobby.DrawChanged += () => _ui.BeginInvoke(() => { if (Lobby == lobby) LobbyChanged?.Invoke(); });
        lobby.BuildRolled += (by, build) => _ui.BeginInvoke(() => { if (Lobby == lobby) BuildRolled?.Invoke(by, build); });
        lobby.Start();
        if (host && CurrentMap is { } now) lobby.Pick(now, byHand: false);
        KeepSeat();
        LobbyChanged?.Invoke();
    }

    private string _lobbyNoted = "";
    private void NoteLobby(Lobby lobby)
    {
        var now = $"lobby: {lobby.Status}, {lobby.Players.Count} players, {(lobby.Online ? "connected" : "not connected")}";
        if (now != _lobbyNoted) Note(_lobbyNoted = now);
    }

    /// <summary>Into the lobby this player was in when Lantern was closed. Nobody leaves a lobby by closing Lantern.</summary>
    public void ReturnToLobby(ILobbyWire? wire = null)
    {
        if (Lobby is not null || Settings.Seat is not { } seat) return;
        if (Invite.Parse(Vault.Open(seat.Code)) is { } invite) EnterLobby(invite, seat.Host, wire, seat);
        else { Settings.Seat = null; SaveSoon(); }              // the settings come from another PC or user
    }

    private (string Code, string Locked) _locked;

    /// <summary>Writes down who is in the lobby, when that has changed.</summary>
    private void KeepSeat(bool anew = false)
    {
        if (Lobby?.Seat is not { } seat) return;
        if (_locked.Code != seat.Code) _locked = (seat.Code, Vault.Lock(seat.Code));
        seat = seat with { Code = _locked.Locked };
        if (!anew && Settings.Seat is { } old && old.Code == seat.Code && old.Me == seat.Me && old.Refused.SequenceEqual(seat.Refused) &&
            old.Players.Select(p => p[0] + p[1]).SequenceEqual(seat.Players.Select(p => p[0] + p[1]))) return;
        Settings.Seat = seat;
        SaveSoon();
    }

    /// <summary>Closes the connection, but not the place in the lobby.</summary>
    internal void PauseLobby()
    {
        if (Lobby is not { } lobby) return;
        KeepSeat();
        Lobby = null;
        DuelShared = false;
        _namesDue = null;
        _leaving = lobby.PauseAsync();
    }

    public void LeaveLobby()
    {
        if (Lobby is not { } lobby) return;
        Lobby = null;
        DuelShared = false;
        _namesDue = null;
        _leaving = lobby.LeaveAsync();
        Note("lobby left");
        _lobbyNoted = "";
        Settings.Seat = null;
        SaveSoon();
        LobbyChanged?.Invoke();
    }

    private Task _leaving = Task.CompletedTask;

    // ---------------------------------------------------------------- chat

    private Shot? _around;                 // memory of the last look at the chat, used again for the next
    private bool _asking;
    private int _round;                    // counts changes of the chat settings: a problem from before says nothing any more
    private int _memory;                   // counts how often everything was forgotten: an answer from before is not wanted any more
    private int? _found;                   // messages in the last answer

    public string StoredKey => Settings.Service == "claude" ? Settings.ClaudeKey : Settings.GeminiKey;

    public IChatTranslator Translator(string key) => Settings.Service == "claude"
        ? new ClaudeTranslator(_http, key, Settings.ClaudeModel)
        : new GeminiTranslator(_http, key, Settings.GeminiModel);

    /// <summary>Only for Gemini: Claude's next model costs more, and that is not decided here.</summary>
    private string? BackupName => Settings.Service == "claude" ? null : GeminiTranslator.BackupFor(Settings.GeminiModel);

    /// <param name="again">Another area or language: what is on the screen is read again. Otherwise it is not paid for twice.</param>
    public void ChatChanged(bool again = true)
    {
        _round++;
        _keyProblem = _trouble = null;
        _backup.Reset();
        Budget.NewScreen();
        if (!again) return;
        _memory++;
        _found = null;
        PictureSent?.Invoke(null, "");
        _watch.Reset();
        _inputBar.Reset();
        _history.Clear();
    }

    /// <summary>What the player typed on the Home page, in the language of the others. Works without the chat being watched.</summary>
    /// <exception cref="TranslateException">With a sentence for the user.</exception>
    public async Task<Reply> WriteReply(string text, string to)
    {
        if (StoredKey.Length == 0) throw new TranslateException(TranslateProblem.BadKey, "Add an API key on the Chat page first.");
        if (Budget.DayIsUsedUp(DateTime.Now)) throw new TranslateException(TranslateProblem.Limit, $"Daily limit of {Settings.DailyLimit} reached. Continues tomorrow.");
        var (key, own) = (Vault.Open(StoredKey), Settings.Language);
        var (first, second) = (Translator(key), BackupName is { } backup ? new GeminiTranslator(_http, key, backup) : null);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        Budget.Sent(DateTime.Now);
        try { return (await _backup.AskAsync(first, second, t => t.WriteAsync(text, to, own, limit.Token), () => true, () => DateTime.Now)).Answer; }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { throw new TranslateException(TranslateProblem.NoConnection, "The service took too long."); }
        finally { SaveSoon(); }
    }

    /// <summary>One of the saved phrases. Only the first time in a language it is translated by the service.</summary>
    /// <exception cref="TranslateException">With a sentence for the user.</exception>
    public async Task<Reply> SayPhrase(Phrase phrase, string to)
    {
        var own = Settings.Language;
        if (phrase.In(to, own) is { } known) return known;
        var reply = await WriteReply(phrase.Text, to);
        phrase.Keep(to, own, reply);
        SaveSoon();
        return reply;
    }

    // ---------------------------------------------------------------- problem report

    /// <summary>Text the user copies and passes on. It goes nowhere by itself.</summary>
    public string MakeReport(string version)
    {
        var errors = Errors();
        var game = GameWindow.Find();
        var screen = PrimaryScreen();
        var s = Settings;
        (string, string)[] facts =
        [
            ("Lantern", version), ("Windows", Environment.OSVersion.Version.ToString()), ("Main screen", $"{screen.Width} x {screen.Height}"),
            ("Game", game is null ? GameWindow.Exists() ? "minimized" : "not found" : $"{game.Bounds.Width} x {game.Bounds.Height} at {game.Bounds.X}, {game.Bounds.Y}"),
            ("Last seen", _scene.Now.ToString()), ("Map", _map is null ? "none" : $"{_map.Name}, {(_mapShown ? "shown" : "hidden")}"),
            ("Maps", $"automatic {s.AutoMap}, own window {s.MapInWindow}, place {s.MapX}/{s.MapY}, size {s.MapSize}, hidden in menus {s.HideInMenus}, pictures {string.Join(" and ", CalloutLibrary.Styles.Select(Library.Count))}"),
            ("Text recognition", $"{_reader.Language}, {s.GameWords.Count} words taught"),
            ("Chat", $"on {s.ChatOn}, {s.Service}, key {(StoredKey.Length > 0 ? "saved" : "missing")}, area {(s.ChatArea.IsUsable ? $"{s.ChatArea.X:F3} {s.ChatArea.Y:F3} {s.ChatArea.Width:F3} {s.ChatArea.Height:F3}" : "not marked")}, {Budget.Used} of {s.DailyLimit} requests today, problem: {_keyProblem ?? _trouble ?? "none"}"),
            ("Lobby", Lobby is null ? "none" : $"{Lobby.Status}, {Lobby.Players.Count} players, {Lobby.Players.Count(p => p.Away)} away, connected {Lobby.Online}, 1v1 shared {DuelShared}"),
            ("1v1 and timers", $"{s.DuelOn} with {s.DuelPlayers} players, {s.TimersOn}"),
            ("Picture of the game", _visible switch { true => "seen", false => "black", _ => "not looked at" }),
        ];
        return Report.Make(facts, _recent.Lines, Log.Snapshot().Take(10), errors, [.. Secrets(), Environment.UserName]);
    }

    private string Errors()
    {
        try { return File.ReadAllText(Path.Combine(Places.Home, "errors.txt")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private string[] Secrets() =>
        [Vault.Open(Settings.GeminiKey), Vault.Open(Settings.ClaudeKey), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Lobby?.Invite.Code ?? "", Lobby?.Invite.Channel ?? ""];

    /// <summary>What the user wrote, with what was done in Lantern in the last minutes. Of what is read from the game only the name of the map can be in it.</summary>
    public BugReport MakeBugReport(string what, string version) =>
        new(what, version, BugReport.Windows(Environment.OSVersion.Version), BugReport.LogLines(_actions.Snapshot(), Log.Snapshot(), Errors()), DateTime.Now, Secrets(),
            [Environment.UserName, Environment.MachineName, Settings.PlayerName, .. Settings.DuelNames, .. Lobby?.Players.Select(p => p.Name) ?? []]);

    private readonly ActionLog _actions = new();

    /// <param name="what">Only fixed words and names of maps: it can end up in a bug report.</param>
    public void Note(string what) => _actions.Add(DateTime.Now, what);

    private CancellationTokenSource? _sending;

    /// <returns>null when it arrived, otherwise what to tell the user.</returns>
    public async Task<string?> SendBugReport(BugReport report)
    {
        using var sending = _sending = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try { return await report.SendAsync(_http, Settings, sending.Token); }
        finally { _sending = null; }
    }

    /// <summary>The switch was turned off while one was on its way.</summary>
    public void StopBugReport() => _sending?.Cancel();

    /// <summary>The user switched the translation on or off, maybe in the middle of the game: said there for a moment.</summary>
    public void ChatSwitched()
    {
        ChatChanged(again: false);
        if (!Settings.ChatOn) _chatOverlay.Clear();
        _chatOverlay.Say(!Settings.ChatOn ? "Chat translation off" : StoredKey.Length == 0 ? "Chat translation needs an API key first" : "Chat translation on", Settings.ChatTextSize);
        Place(GameWindow.Find());
    }

    private async Task ChatLook()
    {
        if (!Settings.ChatOn || !_scene.ChatPossible(DateTime.Now)) (_around, _chatGray) = (null, null);      // not needed for a whole match
        if (!Settings.ChatOn) { ChatStatus?.Invoke(Light.Off, "Off."); return; }
        if (StoredKey.Length == 0) { ChatStatus?.Invoke(Light.Trouble, "Add an API key first."); return; }
        if (!Settings.ChatArea.IsUsable) { ChatStatus?.Invoke(Light.Trouble, "Mark the chat area first."); return; }
        if (_keyProblem is not null) { ChatStatus?.Invoke(Light.Trouble, _keyProblem); return; }
        if (Budget.DayIsUsedUp(DateTime.Now)) { ChatStatus?.Invoke(Light.Trouble, $"Daily limit of {Settings.DailyLimit} reached. Continues tomorrow."); return; }
        var game = GameWindow.Find();
        if (game is null && !GameWindow.Exists()) { ChatStatus?.Invoke(Light.Waiting, "Waiting for the game window."); return; }
        if (game is not { InFront: true }) { ChatStatus?.Invoke(Light.Waiting, "Paused while the game is in the background."); return; }
        if (_reader.Available && _look < 3) return;             // which screen this is comes first
        if (!_scene.ChatPossible(DateTime.Now))
        {
            ChatStatus?.Invoke(Light.Waiting, _scene.Now == Scene.Kind.Match ? "Paused during the match. Nothing is sent." : "Paused in the main menu. Nothing is sent.");
            return;
        }
        if (_asking) return;

        var marked = Settings.ChatArea;
        var area = marked.On(game.Bounds);
        var around = InputBar.Around(area, game.Bounds);
        var old = _around;
        _around = null;
        var (all, rows, changed) = await Task.Run<(Shot?, int, bool)>(() =>
        {
            // no bar for typing, no chat: tomes, store and other screens have text, too
            if (Shot.Take(around, old) is not { } all) return (null, 0, false);
            if (_inputBar.Top(all.Bgra, all.Width, all.Height, all.Stride, area.Height / 2) is not { } bar) return (all, 0, false);
            var rows = Math.Min(area.Height, bar);                                     // what the player types is neither looked at nor sent
            _chatGray = GrayImage.FromBgraMin(all.Bgra.AsSpan((area.X - around.X) * 4), area.Width, Math.Min(area.Height, all.Height), all.Stride, _chatGray);
            return (all, rows, _watch.Look(_chatGray, rows));
        });
        _around = all;
        if (!Settings.ChatOn || Settings.ChatArea != marked) return;        // switched off or marked anew while the picture was taken
        var trouble = _trouble is null ? null : ChatNotes.Trouble(_trouble, changed, Budget.Wait(DateTime.Now));
        if (trouble is null) _trouble = null;                               // the wait is over and nothing is left to send
        if (trouble is not null) ChatStatus?.Invoke(Light.Trouble, trouble);
        else if (rows == 0) ChatStatus?.Invoke(Light.Waiting, "Waiting for the chat. Nothing is sent while its bar for typing is not on the screen.");
        else ChatStatus?.Invoke(_found == 0 ? Light.Waiting : Light.On, ChatNotes.Reading(_watch.HasText, _found, changed ? Budget.Wait(DateTime.Now) : null, Budget.Used));
        // Looked away while the picture was taken? Then it may show something else: never send it.
        if (all is null || !changed || !Budget.MaySend(DateTime.Now) || GameWindow.Find()?.InFront != true || !_scene.ChatPossible(DateTime.Now)) return;
        // a party keeps its chat: lines that were translated before are cut off
        var from = _watch.NewFrom < rows ? _watch.NewFrom : 0;
        var onlyNew = from > 0 && _watch.OnlyNew;
        _watch.MarkSent();
        _ = Ask(all.Part(area.X - around.X, from, area.Width, rows - from).AtLeast(area.Width / 4), onlyNew);
    }

    private string? _trouble;
    private GrayImage? _chatGray;          // memory, as above

    private async Task Ask(Shot shot, bool onlyNew)
    {
        _asking = true;
        var (round, memory) = (_round, _memory);
        var service = Settings.Service == "claude" ? "Claude" : "Gemini";
        try
        {
            Budget.Sent(DateTime.Now);
            var key = Vault.Open(StoredKey);
            var translator = Translator(key);
            var (model, backup) = (Settings.Service == "claude" ? Settings.ClaudeModel : Settings.GeminiModel, BackupName);
            var second = backup is null ? null : new GeminiTranslator(_http, key, backup);
            var png = await Task.Run(shot.ToPng);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            IReadOnlyList<ChatMessage> seen;
            bool byBackup;
            try
            {
                (seen, byBackup) = await _backup.ReadAsync(translator, second, png, Settings.Language,
                    () => round == _round && _scene.ChatPossible(DateTime.Now), () => DateTime.Now, limit.Token);
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                throw new TranslateException(TranslateProblem.NoConnection, "The service took too long.");
            }
            if (memory != _memory) return;                      // the same text is sent again for the new settings
            _trouble = null;
            _found = seen.Count;
            PictureSent?.Invoke(shot, ChatNotes.Picture(service, seen.Count(m => !m.IsName), seen.Count(m => m.IsName)) + " " +
                ChatNotes.ReadBy(byBackup ? backup! : model, byBackup ? model : null));
            var fresh = _history.Add(seen, onlyNew);
            Budget.Answered(DateTime.Now, fresh.Count > 0);
            foreach (var read in fresh)
            {
                var m = read.For(Settings.Understood);
                if (m is { IsName: true, Foreign: false }) continue;
                Message?.Invoke(m);
                if (m.Foreign && Settings.ChatOn) _chatOverlay.Add(m, Settings.ChatTextSize, Settings.ChatSeconds);
            }
            Place(GameWindow.Find());
        }
        catch (TranslateException e)
        {
            if (memory != _memory) return;
            // read the same text again after the wait, unless the service will not answer this picture anyway
            if (e.Problem is not (TranslateProblem.Refused or TranslateProblem.BadAnswer)) _watch.TakeBack();
            if (round != _round) return;                        // another key or service by now
            _trouble = e.Message;
            Note("translation: " + e.Message);
            PictureSent?.Invoke(shot, e.Message);
            if (e.Problem is TranslateProblem.BadKey or TranslateProblem.BadModel) _keyProblem = e.Message;
            else Budget.Refused(DateTime.Now, e.RetryAfter);
            ChatStatus?.Invoke(Light.Trouble, e.Message);       // the next look says when it is tried again
        }
        catch (OperationCanceledException) { }                  // Lantern closes
        catch (Exception e) { Trace(e); }
        finally
        {
            _asking = false;
            Save();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        PauseLobby();
        _leaving.Wait(TimeSpan.FromSeconds(2));                 // so the others see at once that this player is away
        Save();
        _duelClock.Stop();
        _timersClock.Stop();
        _timersOverlay.Close();
        _noteOverlay.Close();
        _chime?.Dispose();
        _beep?.Dispose();
        _go?.Dispose();
        _duelWindow?.Close();
        _duelOverlay.Close();
        _mapOverlay.Close();
        _chatOverlay.Close();
        if (_mapWindow is { } window) { _mapWindow = null; window.Close(); }
        _http.Dispose();
    }
}
