using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern.Core;

/// <summary>Carries short texts between the players. The real one is <see cref="Relay"/>.</summary>
public interface ILobbyWire : IDisposable
{
    event Action<string>? Received;
    event Action<bool>? Connected;
    void Start();
    /// <summary>false when it did not get through; the lobby tries again later.</summary>
    Task<bool> SendAsync(string text);
}

public enum LobbyStatus { Connecting, WaitingForHost, In, Full, Removed, Closed }

/// <param name="Away">Their Lantern is closed or has no connection. The place in the lobby stays theirs.</param>
public sealed record LobbyPlayer(string Id, string Name, bool IsHost, bool IsMe, bool Away = false);

/// <summary>What is kept of a lobby while Lantern is closed, so that everybody is still in it afterwards.</summary>
public sealed record LobbySeat
{
    /// <summary>The invite code. In the settings file it is encrypted by Windows.</summary>
    public string Code { get; init; } = "";
    public bool Host { get; init; }
    public string Me { get; init; } = "";
    /// <summary>Id and name, the host first.</summary>
    public string[][] Players { get; init; } = [];
    public string[] Refused { get; init; } = [];

    /// <summary>A file changed by hand must not lead into a lobby that cannot work.</summary>
    [JsonIgnore]
    public bool IsSound => Code is { Length: > 0 } && Id(Me) && Refused is not null && Refused.All(Id) && Players is { Length: >= 1 and <= Lobby.MaxPlayers } &&
        Players.All(p => p is { Length: 2 } && Id(p[0]) && p[1] is not null) && Players.Count(p => p[0] == Me) == 1 && (Players[0][0] == Me) == Host;

    private static bool Id(string? s) => s is { Length: 16 } && s.All(char.IsAsciiHexDigit);
}

/// <summary>
/// Up to four players see the same map, and stay together until they leave: closing Lantern only makes them away. Whoever
/// makes the lobby runs it: their Lantern keeps the list of players and the current map, everyone else follows it. While
/// it is closed the others go on by themselves, only nobody new can join. All that is ever sent is a name chosen for the lobby, a random id and a map id,
/// and for a 1v1 that somebody shares its times, score and the names of its two players, the maps and bans of a map draw,
/// and the perks somebody rolled.
/// Anything received is checked: unknown maps, long names and foreign or broken messages are dropped.
/// </summary>
public sealed class Lobby : IDisposable
{
    public const int MaxPlayers = 4;
    private static readonly TimeSpan SayHello = TimeSpan.FromMinutes(10), Gone = TimeSpan.FromMinutes(70), Retry = TimeSpan.FromSeconds(30), SendEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SayHelloRarely = TimeSpan.FromMinutes(30), Quiet = TimeSpan.FromHours(1), SeatKept = TimeSpan.FromDays(1), PickCounts = TimeSpan.FromMinutes(2), DuelCounts = TimeSpan.FromHours(6);
    private static readonly TimeSpan HostGone = TimeSpan.FromSeconds(60);      // the host answers every hello
    private const int Burst = 5;

    private readonly Lock _lock = new();
    private readonly ILobbyWire _wire;
    private readonly Func<DateTime> _now;
    private readonly string _me;
    private readonly string _name;
    private readonly List<Member> _members = [];           // host: the truth; guest: what the host last said
    private readonly HashSet<string> _refused = [];
    private string? _host;
    private string? _map, _by;
    private int _round;                                    // counts picks, so the same map twice in a row is still news
    private long _sequence;
    private bool _connected, _disposed, _leaving, _sending;
    private bool _stateDue, _helloDue;
    private string? _pickDue;
    private DateTime _pickAt;
    private DateTime _lively;                              // when a player last did something
    private DateTime? _asked;                              // guest: a hello went out and nothing came back yet
    private DateTime _nextHello, _joining, _refill, _notBefore;
    private double _tokens = Burst;

    private sealed class Member { public required string Id; public required string Name; public DateTime Seen; public bool Away; }

    private sealed class Note
    {
        [JsonPropertyName("t")] public string Kind { get; set; } = "";          // hello, bye, away, pick, state, end, duel, draw, build
        [JsonPropertyName("f")] public string From { get; set; } = "";
        [JsonPropertyName("n")] public string? Name { get; set; }
        [JsonPropertyName("m")] public string? Map { get; set; }
        [JsonPropertyName("b")] public string? By { get; set; }
        [JsonPropertyName("r")] public int Round { get; set; }
        [JsonPropertyName("s")] public long Sequence { get; set; }
        [JsonPropertyName("p")] public string[][]? Players { get; set; }        // [id, name], the host first
        [JsonPropertyName("x")] public string[]? Refused { get; set; }
        [JsonPropertyName("w")] public string[]? Away { get; set; }             // ids; not beside the names, where older versions expect only two
        [JsonPropertyName("d")] public DuelState? Duel { get; set; }
        [JsonPropertyName("v")] public long Version { get; set; }               // of the 1v1 or the map draw
        [JsonPropertyName("g")] public MapDraw? Draw { get; set; }
        [JsonPropertyName("q")] public Build? Build { get; set; }
        [JsonPropertyName("o")] public string? Owner { get; set; }              // who made that version
    }

    // names in other scripts as they are: written as numbers they would take three times the room
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public Invite Invite { get; }
    public bool IsHost { get; }
    public LobbyStatus Status { get; private set; } = LobbyStatus.Connecting;
    public bool Online { get { lock (_lock) return _connected; } }
    public bool Trouble { get; private set; }

    /// <summary>Players or status changed. Raised on any thread, like the next one.</summary>
    public event Action? Changed;
    /// <summary>Another player's map, and the name of who picked it.</summary>
    public event Action<MapInfo, string>? MapPicked;
    /// <summary>Another player changed the shared 1v1.</summary>
    public event Action? DuelChanged;
    /// <summary>Another player changed the map draw.</summary>
    public event Action? DrawChanged;
    /// <summary>Another player rolled a build; their name comes with it.</summary>
    public event Action<string, Build>? BuildRolled;

    /// <param name="back">The place this player had before Lantern was closed.</param>
    public Lobby(Invite invite, string name, bool host, ILobbyWire wire, Func<DateTime>? now = null, LobbySeat? back = null)
    {
        _me = back?.Me ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        Invite = invite;
        IsHost = host;
        _name = CleanName(name) is { Length: > 0 } n ? n : host ? "Host" : "Player";
        _wire = wire;
        _now = now ?? (() => DateTime.UtcNow);
        _refill = _now();
        _lively = _refill;
        // the others only follow higher numbers, also those of a host that was closed in between
        if (host) _sequence = new DateTimeOffset(DateTime.SpecifyKind(_now(), DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        if (host) _round = (int)(_sequence / 1000 % 1_000_000_000);
        if (host) { _host = _me; _members.Add(new Member { Id = _me, Name = _name, Seen = DateTime.MaxValue }); }
        if (back is null) return;
        if (!host) _host = back.Players[0][0];
        _refused.UnionWith(back.Refused);
        // nobody counts as there until they say so
        _members.AddRange(back.Players.Where(p => !host || p[0] != _me).Select(p => new Member { Id = p[0], Name = p[0] == _me ? _name : NameOf(p[1]), Seen = _now(), Away = p[0] != _me }));
    }

    /// <summary>To come back with later; null when there is no place in this lobby any more, or not yet.</summary>
    public LobbySeat? Seat
    {
        get
        {
            lock (_lock)
                return Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed || _host is null || !_members.Any(m => m.Id == _me) ? null
                    : new LobbySeat { Code = Invite.Code, Host = IsHost, Me = _me, Players = [.. _members.Select(m => new[] { m.Id, m.Name })], Refused = [.. _refused] };
        }
    }

    public void Start()
    {
        _wire.Connected += OnConnected;
        _wire.Received += OnReceived;
        _wire.Start();
    }

    public static string CleanName(string? name)
    {
        var s = new string([.. (name ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or '\'')]).Trim();
        return s.Length > 20 ? s[..20].Trim() : s;
    }

    public IReadOnlyList<LobbyPlayer> Players
    {
        get { lock (_lock) return [.. _members.Select(m => new LobbyPlayer(m.Id, m.Name, m.Id == _host, m.Id == _me, m.Away || m.Id == _host && !IsHost && Status != LobbyStatus.In))]; }
    }

    /// <summary>The host's Lantern is closed or cannot be reached. The others hear each other all the same.</summary>
    public bool WithoutHost { get { lock (_lock) return Alone; } }

    private bool Alone => !IsHost && Status == LobbyStatus.WaitingForHost && _host is not null && _members.Any(m => m.Id == _me);

    // ---------------------------------------------------------------- what this player does

    /// <summary>
    /// This player's map, read from the screen or clicked. Nothing is sent when the lobby has it already. Before the
    /// connection stands or the host has answered, it waits.
    /// </summary>
    public void Pick(MapInfo map, bool byHand)
    {
        lock (_lock)
        {
            if (Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed || (map.Id == _map && !byHand)) return;
            if (IsHost) Accept(map.Id, _name);
            else (_pickDue, _pickAt) = (map.Id, _now());
        }
        _ = Flush();
    }

    // ---- a shared 1v1: whoever pressed a key last is right, and whoever knows of something newer tells the others

    private DuelState? _duel;
    private long _duelVersion;
    private string _duelOwner = "";
    private DateTime _duelAt;                              // when the clock showed what the state says
    private bool _duelDue;

    /// <summary>The 1v1 somebody shares here, with the running clock as it is now, and who changed it last.</summary>
    public (DuelState State, string By)? Duel
    {
        get
        {
            lock (_lock) { ForgetDuel(); return _duel is null ? null : (Aged(), _members.Find(m => m.Id == _duelOwner)?.Name ?? ""); }
        }
    }

    /// <summary>This player shares a 1v1, or changed the one that is shared.</summary>
    public void Share(DuelState state)
    {
        lock (_lock)
        {
            if (!state.IsSound || Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed) return;
            (_duel, _duelOwner, _duelAt, _duelDue) = (state, _me, _now(), true);
            _lively = _now();
            _duelVersion++;
        }
        _ = Flush();
    }

    /// <summary>A message may wait before it is sent, and somebody may come later: the clock went on meanwhile.</summary>
    private DuelState Aged() => !_duel!.Running ? _duel
        : _duel with { Elapsed = Math.Clamp(_duel.Elapsed + (long)(_now() - _duelAt).TotalMilliseconds, -(long)Core.Duel.CountFrom.TotalMilliseconds, (long)Core.Duel.Longest.TotalMilliseconds) };

    /// <summary>People stay in a lobby for days, but the 1v1 of yesterday is over.</summary>
    private void ForgetDuel()
    {
        if (_duel is not null && _now() - _duelAt > DuelCounts) (_duel, _duelDue) = (null, false);      // its number is kept, so that the same one does not come back
    }

    private bool HearDuel(Note note)
    {
        ForgetDuel();
        if (note.Duel is not { IsSound: true } state || note.Owner is not { Length: 16 } owner || note.Version is < 1 or > 1_000_000) return false;
        if (!Known(note.From)) return false;
        var order = note.Version != _duelVersion ? note.Version.CompareTo(_duelVersion) : string.CompareOrdinal(owner, _duelOwner);
        if (_duel is null && order != 0) order = 1;        // whoever restarted since then counts from 1 again
        if (order < 0) _duelDue = true;                    // they missed something
        if (order <= 0) return false;
        _lively = _now();
        (_duel, _duelVersion, _duelOwner, _duelAt, _duelDue) = (state with { NameA = CleanName(state.NameA), NameB = CleanName(state.NameB), Names = state.Names?.Select(CleanName).ToArray() }, note.Version, owner, _now(), false);
        return true;
    }

    // ---- the map draw: everybody bans on their own PC. A new pool or no bans begins a new version; bans and drawn maps are put together

    private MapDraw? _draw;
    private long _drawVersion;
    private string _drawOwner = "";
    private DateTime _drawAt;
    private bool _drawDue;

    public MapDraw? Draw { get { lock (_lock) { ForgetDraw(); return _draw; } } }

    /// <param name="anew">Something was taken away, like all bans: older news from the others must not bring it back.</param>
    public void Share(MapDraw draw, bool anew)
    {
        lock (_lock)
        {
            if (!draw.IsSound || Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed) return;
            if (anew || _draw is null) (_drawVersion, _drawOwner) = (_drawVersion + 1, _me);
            (_draw, _drawAt, _drawDue) = (draw, _now(), true);
            _lively = _now();
        }
        _ = Flush();
    }

    private void ForgetDraw()
    {
        if (_draw is not null && _now() - _drawAt > DuelCounts) (_draw, _drawDue) = (null, false);
    }

    private bool HearDraw(Note note)
    {
        ForgetDraw();
        if (note.Draw is not { IsSound: true } theirs || note.Owner is not { Length: 16 } owner || note.Version is < 1 or > 1_000_000 || !Known(note.From)) return false;
        var order = note.Version != _drawVersion ? note.Version.CompareTo(_drawVersion) : string.CompareOrdinal(owner, _drawOwner);
        if (_draw is null && order != 0) order = 1;        // as with the 1v1: whoever restarted since then counts from 1 again
        if (order < 0 || order == 0 && _draw is null) { _drawDue |= _draw is not null; return false; }
        var all = order > 0 ? theirs : _draw!.And(theirs);
        var news = order > 0 || !all.Same(_draw!);
        _drawDue = !all.Same(theirs);                        // they missed something
        if (!news) return false;
        (_draw, _drawVersion, _drawOwner, _drawAt, _lively) = (all, note.Version, owner, _now(), _now());
        return true;
    }

    /// <summary>A message of a player who is in the lobby, and so is not away.</summary>
    private bool Known(string from)
    {
        if (_members.Find(m => m.Id == from) is not { } member) return false;
        if (IsHost) { member.Seen = _now(); if (member.Away) { member.Away = false; _stateDue = true; } }
        return true;
    }

    // ---- rolled builds: only news, nobody keeps them

    private Build? _buildDue;

    public void Tell(Build build)
    {
        lock (_lock)
        {
            if (!build.IsSound || Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed) return;
            (_buildDue, _lively) = (build, _now());
        }
        _ = Flush();
    }

    /// <summary>Host: the match is over, so the next map counts as new even if it is the same one. Nobody's picture is hidden by this.</summary>
    public void MatchOver()
    {
        lock (_lock)
        {
            if (_map is null || !IsHost && !Alone) return;
            _map = null;
            _stateDue = IsHost;
        }
        _ = Flush();
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            if (!IsHost || id == _me || _members.RemoveAll(m => m.Id == id) == 0) return;
            _refused.Add(id);
            _stateDue = true;
        }
        Changed?.Invoke();
        _ = Flush();
    }

    /// <summary>For good. Without the host there is no lobby, so it ends for everybody then.</summary>
    public Task LeaveAsync() => Stop(IsHost ? "end" : "bye");

    /// <summary>Lantern is closed: this player stays in the lobby, and so do the others.</summary>
    public Task PauseAsync() => Stop("away");

    /// <summary>Tells the others, at most for a moment, then stops.</summary>
    private async Task Stop(string word)
    {
        bool tell;
        lock (_lock) { tell = !_disposed && _connected && Status is LobbyStatus.In or LobbyStatus.WaitingForHost; _leaving = true; }
        if (tell) await Task.WhenAny(_wire.SendAsync(Seal(new Note { Kind = word, From = _me })), Task.Delay(2000)).ConfigureAwait(false);
        Dispose();
    }

    /// <summary>Call about once a second.</summary>
    public void Tick()
    {
        var changed = false;
        lock (_lock)
        {
            if (_disposed || _leaving || !_connected) return;
            var now = _now();
            if (IsHost)
            {
                foreach (var m in _members.Where(m => !m.Away && m.Id != _me && now - m.Seen > Gone)) m.Away = changed = _stateDue = true;
            }
            else if (Status is LobbyStatus.Connecting or LobbyStatus.WaitingForHost or LobbyStatus.In && now >= _nextHello)
            {
                _helloDue = true;
                // after a quarter of an hour without a host, or an hour in which nobody did anything, ask less often:
                // people stay in a lobby for days, and the relay takes 250 messages a day
                _nextHello = now + (Status != LobbyStatus.In && now - _joining < TimeSpan.FromMinutes(15) ? Retry : now - _lively > Quiet ? SayHelloRarely : SayHello);
            }
            if (Status == LobbyStatus.In && !IsHost && now - _asked > HostGone) { Status = LobbyStatus.WaitingForHost; _joining = now; _nextHello = now; changed = true; }
            if (Status == LobbyStatus.Connecting && !IsHost && now - _joining > TimeSpan.FromSeconds(8)) { Status = LobbyStatus.WaitingForHost; changed = true; }
        }
        if (changed) Changed?.Invoke();
        _ = Flush();
    }

    // ---------------------------------------------------------------- what comes in

    private void OnConnected(bool connected)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _connected = connected;
            if (connected)
            {
                if (IsHost) { Status = LobbyStatus.In; _stateDue = true; }
                else if (Status is LobbyStatus.Connecting or LobbyStatus.WaitingForHost or LobbyStatus.In)
                {
                    if (Status == LobbyStatus.Connecting) _joining = _now();
                    _asked = null;
                    _helloDue = true;                       // the answer also brings whatever was missed
                    _nextHello = _now() + Retry;
                }
            }
        }
        Changed?.Invoke();
        _ = Flush();
    }

    private void OnReceived(string text)
    {
        if (text.Length > 4096 || Invite.Open(text) is not { } plain) return;
        Note? note;
        try { note = JsonSerializer.Deserialize<Note>(plain, Json); }
        catch (JsonException) { return; }
        if (note?.From is not { Length: 16 } || note.From == _me) return;

        (MapInfo Map, string By)? picked = null;
        var (duel, draw) = (false, false);
        (string By, Build Build)? rolled = null;
        lock (_lock)
        {
            if (_disposed || _leaving) return;                // an update sent because this player leaves must not bring them back
            if (note.Kind == "duel") duel = HearDuel(note);
            else if (note.Kind == "draw") draw = HearDraw(note);
            else if (note.Kind == "build") { if (note.Build is { IsSound: true } build && Known(note.From)) rolled = (_members.Find(m => m.Id == note.From)!.Name, build); }
            else if (IsHost) picked = HostHears(note);
            else picked = GuestHears(note);
        }
        Changed?.Invoke();
        if (picked is { } p) MapPicked?.Invoke(p.Map, p.By);
        if (duel) DuelChanged?.Invoke();
        if (draw) DrawChanged?.Invoke();
        if (rolled is { } r) BuildRolled?.Invoke(r.By, r.Build);
        _ = Flush();
    }

    private (MapInfo, string)? HostHears(Note note)
    {
        var member = _members.Find(m => m.Id == note.From);
        if (note.Kind == "away")
        {
            if (member is { Away: false }) { member.Away = _stateDue = true; member.Seen = _now(); }
            return null;
        }
        if (member is { Away: true }) { member.Away = false; _stateDue = true; }
        switch (note.Kind)
        {
            case "hello":
                if (member is not null) { member.Seen = _now(); member.Name = NameOf(note.Name); }
                else if (_refused.Contains(note.From)) { }
                else if (Room(NameOf(note.Name))) _members.Add(new Member { Id = note.From, Name = NameOf(note.Name), Seen = _now() });
                else { _full.Remove(note.From); _full.Add(note.From); if (_full.Count > 8) _full.RemoveAt(0); }
                _stateDue = true;
                _duelDue |= _duel is not null;             // after the players, or they would not know who it comes from
                _drawDue |= _draw is not null;
                return null;
            case "bye" when member is not null:
                _members.Remove(member);
                _stateDue = true;
                return null;
            case "pick" when member is not null && MapCatalog.ById(note.Map) is { } map:
                member.Seen = _now();
                if (map.Id == _map) return null;             // two players read the same name at the same time
                Accept(map.Id, member.Name);
                return (map, member.Name);
            default:
                return null;
        }
    }

    /// <summary>
    /// A place that is free. Somebody who comes back as a stranger (new PC, settings gone) gets the one they had, and one
    /// whose player was away for a day is given to whoever needs it.
    /// </summary>
    private bool Room(string name)
    {
        if (_members.Find(m => m.Away && m.Name == name && name is not "Player") is { } same) _members.Remove(same);
        else if (_members.Count >= MaxPlayers && _members.Where(m => m.Away && _now() - m.Seen > SeatKept).MinBy(m => m.Seen) is { } old) _members.Remove(old);
        return _members.Count < MaxPlayers;
    }

    private readonly List<string> _full = [];               // told once that there was no room

    private void Accept(string map, string by)
    {
        (_map, _by, _lively) = (map, by, _now());
        _round++;
        _stateDue = true;
    }

    private (MapInfo, string)? GuestHears(Note note)
    {
        if (Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed) return null;
        if (note.Kind == "end" && note.From == _host) { Status = LobbyStatus.Closed; _members.Clear(); return null; }
        if (note.Kind == "away")
        {
            if (note.From != _host) { if (Alone && _members.Find(m => m.Id == note.From) is { } gone) gone.Away = true; return null; }      // else the host tells
            // says so itself when it is back: no need to ask every half minute
            (Status, _joining, _asked, _nextHello) = (LobbyStatus.WaitingForHost, _now() - TimeSpan.FromMinutes(15), null, _now() + SayHello);
            return null;
        }
        if (Alone && note.Kind is "pick" or "hello" or "bye" && _members.Find(m => m.Id == note.From) is { } other)
        {
            other.Away = note.Kind == "bye";
            _duelDue |= note.Kind == "hello" && _duel is not null;      // the host is not there to tell them
            _drawDue |= note.Kind == "hello" && _draw is not null;
            if (note.Kind != "pick" || MapCatalog.ById(note.Map) is not { } theirs || theirs.Id == _map) return null;
            (_map, _lively) = (theirs.Id, _now());
            if (_pickDue == _map) _pickDue = null;
            return (theirs, other.Name);
        }
        if (note.Kind != "state" || note.Players is not { Length: >= 1 and <= MaxPlayers } players) return null;
        if (players.Any(p => p is not { Length: 2 } || p[0] is not { Length: 16 }) || players[0][0] != note.From) return null;
        if (_host is not null && (note.From != _host || note.Sequence <= _sequence)) return null;

        if (!players.Any(p => p[0] == _me))
        {
            if (note.Refused?.Contains(_me) == true) { Status = Status == LobbyStatus.In || _members.Any(m => m.Id == _me) ? LobbyStatus.Removed : LobbyStatus.Full; _members.Clear(); }
            else if (Status == LobbyStatus.In) { _helloDue = true; Status = LobbyStatus.WaitingForHost; }      // dropped after a long silence
            return null;
        }
        _host = note.From;
        _sequence = note.Sequence;
        _asked = null;
        var joined = Status != LobbyStatus.In;
        Status = LobbyStatus.In;
        _duelDue |= joined && _duel is not null;             // a host that was closed no longer knows of it
        _drawDue |= joined && _draw is not null;
        _nextHello = _now() + SayHello;
        _members.Clear();
        _members.AddRange(players.Select(p => new Member { Id = p[0], Name = NameOf(p[1]), Away = note.Away?.Contains(p[0]) == true }));

        _helloDue |= note.Away?.Contains(_me) == true;       // but I am here
        var news = note.Round != _round;
        if (news) _lively = _now();
        _round = note.Round;
        _map = note.Map;
        if (!news || MapCatalog.ById(note.Map) is not { } map) return null;
        if (_pickDue == note.Map || joined) _pickDue = null;     // the lobby had its map before this player was in it
        return (map, NameOf(note.By));
    }

    private static string NameOf(string? s) => CleanName(s) is { Length: > 0 } n ? n : "Player";

    // ---------------------------------------------------------------- what goes out

    private string Seal(Note n) => Invite.Seal(JsonSerializer.Serialize(n, Json));

    /// <summary>
    /// Sends what is due, one at a time and never more than a few in a row: only the newest state matters, so bursts
    /// melt into one message and the free relay's limits are far away.
    /// </summary>
    private async Task Flush()
    {
        while (true)
        {
            Note note;
            lock (_lock)
            {
                var now = _now();
                _tokens = Math.Min(Burst, _tokens + (now - _refill) / SendEvery);
                _refill = now;
                if (_disposed || _leaving || _sending || !_connected || _tokens < 1 || now < _notBefore) return;
                if (now - _pickAt > PickCounts) _pickDue = null;            // that match is long over
                ForgetDuel();
                ForgetDraw();
                if (_helloDue) { note = new Note { Kind = "hello", From = _me, Name = _name }; _helloDue = false; _asked ??= now; }
                else if (_pickDue is not null && (Status == LobbyStatus.In || Alone)) { if (Alone) _map = _pickDue; note = new Note { Kind = "pick", From = _me, Map = _pickDue }; _pickDue = null; }
                else if (_stateDue)
                {
                    note = new Note
                    {
                        Kind = "state", From = _me, Map = _map, By = _by, Round = _round, Sequence = ++_sequence,
                        Players = [.. _members.Select(m => new[] { m.Id, m.Name })], Refused = [.. _refused.TakeLast(8), .. _full],
                        Away = _members.Any(m => m.Away) ? [.. _members.Where(m => m.Away).Select(m => m.Id)] : null,
                    };
                    _stateDue = false;
                }
                else if (_duelDue && _duel is not null && (Status == LobbyStatus.In || Alone)) { note = new Note { Kind = "duel", From = _me, Duel = Aged(), Version = _duelVersion, Owner = _duelOwner }; _duelDue = false; }
                else if (_drawDue && _draw is not null && (Status == LobbyStatus.In || Alone)) { note = new Note { Kind = "draw", From = _me, Draw = _draw, Version = _drawVersion, Owner = _drawOwner }; _drawDue = false; }
                else if (_buildDue is not null && (Status == LobbyStatus.In || Alone)) { note = new Note { Kind = "build", From = _me, Build = _buildDue }; _buildDue = null; }
                else return;
                _tokens--;
                _sending = true;
            }
            var ok = await _wire.SendAsync(Seal(note)).ConfigureAwait(false);
            lock (_lock)
            {
                _sending = false;
                if (note.Kind == "state" && ok) _full.Clear();
                if (!ok)
                {
                    if (note.Kind == "hello") { _helloDue = true; _asked = null; }
                    else if (note.Kind == "pick") _pickDue ??= note.Map;
                    else if (note.Kind == "duel") _duelDue = true;
                    else if (note.Kind == "draw") _drawDue = true;
                    else if (note.Kind == "build") _buildDue ??= note.Build;
                    else _stateDue = true;
                    _notBefore = _now() + TimeSpan.FromSeconds(20);
                }
            }
            if (Trouble == ok) { Trouble = !ok; Changed?.Invoke(); }
            if (!ok) return;
        }
    }

    public void Dispose()
    {
        lock (_lock) { if (_disposed) return; _disposed = true; }
        _wire.Dispose();
    }
}
