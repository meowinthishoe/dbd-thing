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
    private readonly TextReader _reader = new();
    private readonly MapOverlay _mapOverlay = new();
    private readonly ChatOverlay _chatOverlay = new();
    private MapWindow? _mapWindow;
    private readonly ChatWatch _watch = new();
    private readonly ChatHistory _history = new();
    private readonly HttpClient _http;

    private MapInfo? _map;                 // shown now, or shown last when hidden
    private bool _mapShown;
    private bool _picture;                 // there is a picture for it
    private DateTime _previewUntil;
    private (string Id, DateTime Until) _dismissed = ("", default);
    private bool _chatHidden;
    private string? _keyProblem;

    /// <summary>false the very first time Lantern is opened.</summary>
    public bool HadSettings { get; }
    public Settings Settings { get; private set; }
    public NetLog Log { get; } = new();
    public CalloutLibrary Library { get; private set; }
    public RequestBudget Budget { get; }
    public Places Places { get; }
    private string SettingsPath => Places.SettingsFile(Places.SettingsFolder);
    public bool CanRead => _reader.Available;

    // All raised on the window's thread
    public event Action<Light, string>? MapStatus;
    public event Action<Light, string>? ChatStatus;
    public event Action<bool>? GameSeen;
    public event Action<ChatMessage>? Message;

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
        _http = GuardedHandler.CreateClient(Log);
    }

    public HttpClient Http => _http;

    public void Start()
    {
        _ = Loop(MapEvery, MapLook);
        _ = Loop(ChatEvery, ChatLook);
        _ = Loop(TimeSpan.FromSeconds(1), () =>
        {
            Lobby?.Tick();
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
            Settings = Settings.Load(Places.SettingsFile(folder));
            Budget.PerDay = Settings.DailyLimit;
            Budget.Restore(Settings.UsedDay, Settings.UsedCount);
            ChatChanged();
        }
        else
        {
            try { Settings.Save(Places.SettingsFile(folder)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new PlaceException("The settings could not be saved there. Nothing was changed."); }
        }
        Places.UseForSettings(folder);
        try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        RefreshMap();
    }

    public async Task MovePictures(string folder)
    {
        await Task.Run(() => Places.MovePictures(folder));
        Library = new CalloutLibrary(Places.PicturesFolder, PictureConverter.ToPng);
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
    private void Trace(Exception e)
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

    private async Task MapLook()
    {
        var game = GameWindow.Find();
        GameSeen?.Invoke(game is not null);
        Place(game);
        if (_busyReading) return;
        if (game is null) _scene.GameClosed();
        if (!Settings.AutoMap)
        {
            MapStatus?.Invoke(Light.Off, "Off. Pick maps by hand on the Maps page.");
            if (!Settings.ChatOn) return;                       // then the screen is never read
        }
        else if (!_reader.Available) { MapStatus?.Invoke(Light.Trouble, "Windows text recognition is missing. Add English under Windows Settings > Language."); }
        else if (game is null) MapStatus?.Invoke(Light.Waiting, "Waiting for the game window.");
        else if (!game.InFront) MapStatus?.Invoke(Light.Waiting, "Paused while the game is in the background.");
        if (!_reader.Available || game is not { InFront: true }) return;

        _busyReading = true;
        try
        {
            _hard = !_hard;
            var hard = _hard;
            var lines = await ReadArea(game, Area.MapName, hard);
            var map = _vote.Push(MapMatcher.Find(lines));
            var signs = new Signs(map is not null, false, false);
            if (map is null && (_mapShown || Settings.ChatOn || _scene.Now == Scene.Kind.Match))
            {
                // one of the two places per look
                if (_look++ % 2 == 0) signs = signs with { Button = MenuWords.Any(await ReadArea(game, Area.MenuButton, hard: false)) };
                else signs = signs with { MainMenu = MenuWords.Main(lines) || MenuWords.Main(await ReadArea(game, Area.MainMenu, hard: false)) };
            }
            var before = _scene.Now;
            if (_scene.See(signs, DateTime.Now))
            {
                Budget.NewScreen();
                // a map picked while still in the menu waits for the match; one that was up during a match is done
                if (_mapShown && Settings.HideInMenus && (SeenOutside || before == Scene.Kind.Match)) { HideMap(byUser: false); Lobby?.MatchOver(); }
            }
            if (!SeenOutside) _outside = _scene.Now != Scene.Kind.Menu && _mapShown && !signs.Button && !signs.MainMenu ? _outside + 1 : 0;

            if (Settings.AutoMap && map is not null && !(map.Id == _dismissed.Id && DateTime.Now < _dismissed.Until) && (!_mapShown || map.Id != _map?.Id))
            {
                ShowMap(map);
                Lobby?.Pick(map, byHand: false);
            }
            Place(GameWindow.Find());
            if (!Settings.AutoMap) return;
            if (!_mapShown) MapStatus?.Invoke(Light.On, "Watching for the map name.");
            else if (InMenu) MapStatus?.Invoke(Light.On, $"{_map!.Name}: hidden until the match starts.");
            else MapStatus?.Invoke(Light.On, _picture ? $"{_map!.Name}, {_map.Realm}" : $"{_map!.Name}: no callout picture yet.");
        }
        finally { _busyReading = false; }
    }

    private Task<IReadOnlyList<string>> ReadArea(GameWindow game, Area area, bool hard) => Task.Run(async () =>
    {
        if (Shot.Take(area.On(game.Bounds)) is not { } shot) return [];
        return await _reader.ReadAsync(GrayImage.ForReading(shot.Bgra, shot.Width, shot.Height, shot.Stride, game.Bounds.Height, hard));
    });

    private bool InMenu => Settings.HideInMenus && _scene.Now == Scene.Kind.Menu;

    public MapInfo? CurrentMap => _mapShown ? _map : null;

    public void ShowMap(MapInfo map)
    {
        if (!_mapShown || _map?.Id != map.Id) _outside = 0;
        _map = map;
        _mapShown = true;
        var callout = Library.Find(map, Settings.MapStyle);
        var picture = callout is null ? null : Pictures.Load(callout.Path);
        _picture = picture is not null;
        if (picture is not null)
        {
            // the classic pictures carry their name, the dark ones do not
            var note = !callout!.Exact ? $"{map.Name}: only the first layout has a picture" : callout.Style == "dark" && Settings.MapNames ? map.Name : "";
            _mapOverlay.Set(picture, note, Settings.MapOpacity, Settings.MapRotation);
            if (Settings.MapInWindow)
            {
                if (_mapWindow is null)
                {
                    _mapWindow = new MapWindow();
                    _mapWindow.Closed += (_, _) => _mapWindow = null;
                }
                _mapWindow.Set(picture, map.Name, Settings.MapRotation);
                if (!_mapWindow.IsVisible) _mapWindow.Show();
            }
        }
        Place(GameWindow.Find());
    }

    public void HideMap(bool byUser)
    {
        if (byUser && _map is not null) _dismissed = (_map.Id, DateTime.Now.AddSeconds(45));
        _mapShown = false;
        _previewUntil = default;
        Place(GameWindow.Find());
    }

    public void ToggleMap()
    {
        if (_mapShown) HideMap(byUser: true);
        else if (_map is not null)
        {
            _scene.Asked(DateTime.Now);
            if (InMenu) PreviewMap(_map); else ShowMap(_map);
        }
    }

    /// <summary>A click or the search: shown here and in the lobby.</summary>
    public void PickMap(MapInfo map)
    {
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
        if (!Settings.MapInWindow) { _mapWindow?.Close(); _mapWindow = null; }
        if (_mapShown && _map is not null) ShowMap(_map);
    }

    private void Place(GameWindow? game)
    {
        var preview = DateTime.Now < _previewUntil;
        var area = game?.Bounds ?? (preview ? PrimaryScreen() : default);
        var visible = !area.IsEmpty && (game?.InFront == true || preview);
        if (_mapShown && _picture && !Settings.MapInWindow && visible && (preview || !InMenu))
            _mapOverlay.ShowAt(OverlayPlacement.Map(area, Settings.MapX, Settings.MapY, Settings.MapSize, _mapOverlay.Aspect, Settings.MapRotation, area.Height / 60));
        else if (_mapOverlay.IsVisible) _mapOverlay.Hide();
        if (preview && (game?.InFront != true || InMenu) && _previewUntil != default)
            _ = Task.Delay(8200).ContinueWith(_ => _ui.BeginInvoke(() => { if (DateTime.Now >= _previewUntil) Place(GameWindow.Find()); }), TaskScheduler.Default);

        if (!_chatHidden && _chatOverlay.HasLines && Settings.ChatArea.IsUsable && game?.InFront == true)
            _chatOverlay.ShowAt(OverlayPlacement.Chat(game.Bounds, Settings.ChatArea.On(game.Bounds)));
        else if (_chatOverlay.IsVisible) _chatOverlay.Hide();
    }

    private static PixelRect PrimaryScreen()
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? default;
        return new PixelRect(b.X, b.Y, b.Width, b.Height);
    }

    // ---------------------------------------------------------------- lobby

    public Lobby? Lobby { get; private set; }
    public event Action? LobbyChanged;

    public void EnterLobby(Invite invite, bool host)
    {
        LeaveLobby();
        // the listener is made and closed with the lobby: without one there is no connection to the relay
        var lobby = new Lobby(invite, Settings.PlayerName, host, new Relay(_http, GuardedHandler.CreateListener(Log), invite.Channel));
        Lobby = lobby;
        lobby.Changed += () => _ui.BeginInvoke(() => { if (Lobby == lobby) LobbyChanged?.Invoke(); });
        lobby.MapPicked += (map, by) => _ui.BeginInvoke(() =>
        {
            if (Lobby != lobby || (_mapShown && _map?.Id == map.Id)) return;
            _scene.Asked(DateTime.Now);
            ShowMap(map);
        });
        lobby.Start();
        if (host && CurrentMap is { } now) lobby.Pick(now, byHand: false);
        LobbyChanged?.Invoke();
    }

    public void LeaveLobby()
    {
        if (Lobby is not { } lobby) return;
        Lobby = null;
        _leaving = lobby.LeaveAsync();
        LobbyChanged?.Invoke();
    }

    private Task _leaving = Task.CompletedTask;

    // ---------------------------------------------------------------- chat

    private bool _asking;

    public string StoredKey => Settings.Service == "claude" ? Settings.ClaudeKey : Settings.GeminiKey;

    public IChatTranslator Translator(string key) => Settings.Service == "claude"
        ? new ClaudeTranslator(_http, key, Settings.ClaudeModel)
        : new GeminiTranslator(_http, key, Settings.GeminiModel);

    public void ChatChanged()
    {
        _keyProblem = null;
        _watch.Reset();
        Budget.NewScreen();
    }

    public void ToggleChat()
    {
        _chatHidden = !_chatHidden;
        Place(GameWindow.Find());
    }

    private async Task ChatLook()
    {
        if (!Settings.ChatOn) { ChatStatus?.Invoke(Light.Off, "Off."); return; }
        if (StoredKey.Length == 0) { ChatStatus?.Invoke(Light.Trouble, "Add an API key first."); return; }
        if (!Settings.ChatArea.IsUsable) { ChatStatus?.Invoke(Light.Trouble, "Mark the chat area first."); return; }
        if (_keyProblem is not null) { ChatStatus?.Invoke(Light.Trouble, _keyProblem); return; }
        if (Budget.DayIsUsedUp(DateTime.Now)) { ChatStatus?.Invoke(Light.Trouble, $"Daily limit of {Settings.DailyLimit} reached. Continues tomorrow."); return; }
        var game = GameWindow.Find();
        if (game is null) { ChatStatus?.Invoke(Light.Waiting, "Waiting for the game window."); return; }
        if (!game.InFront) { ChatStatus?.Invoke(Light.Waiting, "Paused while the game is in the background."); return; }
        if (_reader.Available && _look < 3) return;             // which screen this is comes first
        if (!_scene.ChatPossible(DateTime.Now))
        {
            ChatStatus?.Invoke(Light.Waiting, _scene.Now == Scene.Kind.Match ? "Paused during the match. Nothing is sent." : "Paused in the main menu. Nothing is sent.");
            return;
        }
        if (_asking) return;

        var area = Settings.ChatArea.On(game.Bounds);
        var (shot, changed) = await Task.Run(() =>
        {
            var s = Shot.Take(area);
            return (s, s is not null && _watch.Look(GrayImage.FromBgraMin(s.Bgra, s.Width, s.Height, s.Stride)));
        });
        if (_trouble is null) ChatStatus?.Invoke(Light.On, _watch.HasText ? $"Reading the chat. {Budget.Used} pictures sent today." : $"No chat text in the marked area. {Budget.Used} pictures sent today.");
        // Looked away while the picture was taken? Then it may show something else: never send it.
        if (shot is null || !changed || !Budget.MaySend(DateTime.Now) || GameWindow.Find()?.InFront != true || !_scene.ChatPossible(DateTime.Now)) return;
        _watch.MarkSent();
        _ = Ask(shot);
    }

    private string? _trouble;

    private async Task Ask(Shot shot)
    {
        _asking = true;
        try
        {
            Budget.Sent(DateTime.Now);
            var translator = Translator(Vault.Open(StoredKey));
            var png = await Task.Run(shot.ToPng);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            IReadOnlyList<ChatMessage> seen;
            try { seen = await translator.ReadAsync(png, Settings.Language, limit.Token); }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                throw new TranslateException(TranslateProblem.NoConnection, "The service took too long.");
            }
            _trouble = null;
            var fresh = _history.Add(seen);
            Budget.Answered(DateTime.Now, seen.Count > 0, fresh.Count > 0);
            foreach (var m in fresh)
            {
                Message?.Invoke(m);
                if (m.Foreign) _chatOverlay.Add(m, Settings.ChatTextSize, Settings.ChatSeconds);
            }
            Place(GameWindow.Find());
        }
        catch (TranslateException e)
        {
            _trouble = e.Message;
            // read the same text again after the wait, unless the service will not answer this picture anyway
            if (e.Problem is not (TranslateProblem.Refused or TranslateProblem.BadAnswer)) _watch.TakeBack();
            if (e.Problem is TranslateProblem.BadKey or TranslateProblem.BadModel) _keyProblem = e.Message;
            else Budget.Refused(DateTime.Now, e.RetryAfter);
            ChatStatus?.Invoke(Light.Trouble, e.Message);
        }
        finally
        {
            _asking = false;
            Save();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        LeaveLobby();
        _leaving.Wait(TimeSpan.FromSeconds(2));                 // so the others see at once that this player left
        Save();
        _mapOverlay.Close();
        _chatOverlay.Close();
        _mapWindow?.Close();
        _http.Dispose();
    }
}
