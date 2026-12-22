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

public sealed record LobbyPlayer(string Id, string Name, bool IsHost, bool IsMe);

/// <summary>
/// Up to four players see the same map. Whoever makes the lobby runs it: their Lantern keeps the list of players and the
/// current map, everyone else follows it. All that is ever sent is a name chosen for the lobby, a random id and a map id.
/// Anything received is checked: unknown maps, long names and foreign or broken messages are dropped.
/// </summary>
public sealed class Lobby : IDisposable
{
    public const int MaxPlayers = 4;
    private static readonly TimeSpan SayHello = TimeSpan.FromMinutes(10), Gone = TimeSpan.FromMinutes(25), Retry = TimeSpan.FromSeconds(30), SendEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HostGone = TimeSpan.FromSeconds(60);      // the host answers every hello
    private const int Burst = 5;

    private readonly Lock _lock = new();
    private readonly ILobbyWire _wire;
    private readonly Func<DateTime> _now;
    private readonly string _me = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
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
    private DateTime? _asked;                              // guest: a hello went out and nothing came back yet
    private DateTime _nextHello, _joining, _refill, _notBefore;
    private double _tokens = Burst;

    private sealed class Member { public required string Id; public required string Name; public DateTime Seen; }

    private sealed class Note
    {
        [JsonPropertyName("t")] public string Kind { get; set; } = "";          // hello, bye, pick, state, end
        [JsonPropertyName("f")] public string From { get; set; } = "";
        [JsonPropertyName("n")] public string? Name { get; set; }
        [JsonPropertyName("m")] public string? Map { get; set; }
        [JsonPropertyName("b")] public string? By { get; set; }
        [JsonPropertyName("r")] public int Round { get; set; }
        [JsonPropertyName("s")] public long Sequence { get; set; }
        [JsonPropertyName("p")] public string[][]? Players { get; set; }        // [id, name], the host first
        [JsonPropertyName("x")] public string[]? Refused { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public Invite Invite { get; }
    public bool IsHost { get; }
    public LobbyStatus Status { get; private set; } = LobbyStatus.Connecting;
    public bool Online { get { lock (_lock) return _connected; } }
    public bool Trouble { get; private set; }

    /// <summary>Players or status changed. Raised on any thread, like the next one.</summary>
    public event Action? Changed;
    /// <summary>Another player's map, and the name of who picked it.</summary>
    public event Action<MapInfo, string>? MapPicked;

    public Lobby(Invite invite, string name, bool host, ILobbyWire wire, Func<DateTime>? now = null)
    {
        Invite = invite;
        IsHost = host;
        _name = CleanName(name) is { Length: > 0 } n ? n : host ? "Host" : "Player";
        _wire = wire;
        _now = now ?? (() => DateTime.UtcNow);
        _refill = _now();
        if (host) { _host = _me; _members.Add(new Member { Id = _me, Name = _name, Seen = DateTime.MaxValue }); }
        _wire.Connected += OnConnected;
        _wire.Received += OnReceived;
    }

    public void Start() => _wire.Start();

    public static string CleanName(string? name)
    {
        var s = new string([.. (name ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or '\'')]).Trim();
        return s.Length > 20 ? s[..20].Trim() : s;
    }

    public IReadOnlyList<LobbyPlayer> Players
    {
        get { lock (_lock) return [.. _members.Select(m => new LobbyPlayer(m.Id, m.Name, m.Id == _host, m.Id == _me))]; }
    }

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
            else _pickDue = map.Id;
        }
        _ = Flush();
    }

    /// <summary>Host: the match is over, so the next map counts as new even if it is the same one. Nobody's picture is hidden by this.</summary>
    public void MatchOver()
    {
        lock (_lock)
        {
            if (!IsHost || _map is null) return;
            _map = null;
            _stateDue = true;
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

    /// <summary>Tells the others, at most for a moment, then stops.</summary>
    public async Task LeaveAsync()
    {
        bool tell;
        lock (_lock) { tell = !_disposed && _connected && Status is LobbyStatus.In or LobbyStatus.WaitingForHost; _leaving = true; }
        if (tell) await Task.WhenAny(_wire.SendAsync(Seal(new Note { Kind = IsHost ? "end" : "bye", From = _me })), Task.Delay(2000)).ConfigureAwait(false);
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
                if (_members.RemoveAll(m => m.Id != _me && now - m.Seen > Gone) > 0) changed = _stateDue = true;
            }
            else if (Status is LobbyStatus.Connecting or LobbyStatus.WaitingForHost or LobbyStatus.In && now >= _nextHello)
            {
                _helloDue = true;
                // after a quarter of an hour without a host, ask less often
                _nextHello = now + (Status == LobbyStatus.In || now - _joining > TimeSpan.FromMinutes(15) ? SayHello : Retry);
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
        lock (_lock)
        {
            if (_disposed || _leaving) return;                // an update sent because this player leaves must not bring them back
            if (IsHost) picked = HostHears(note); else picked = GuestHears(note);
        }
        Changed?.Invoke();
        if (picked is { } p) MapPicked?.Invoke(p.Map, p.By);
        _ = Flush();
    }

    private (MapInfo, string)? HostHears(Note note)
    {
        var member = _members.Find(m => m.Id == note.From);
        switch (note.Kind)
        {
            case "hello":
                if (member is not null) { member.Seen = _now(); member.Name = NameOf(note.Name); }
                else if (_refused.Contains(note.From)) { }
                else if (_members.Count < MaxPlayers) _members.Add(new Member { Id = note.From, Name = NameOf(note.Name), Seen = _now() });
                else { _full.Remove(note.From); _full.Add(note.From); if (_full.Count > 8) _full.RemoveAt(0); }
                _stateDue = true;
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

    private readonly List<string> _full = [];               // told once that there was no room

    private void Accept(string map, string by)
    {
        (_map, _by) = (map, by);
        _round++;
        _stateDue = true;
    }

    private (MapInfo, string)? GuestHears(Note note)
    {
        if (Status is LobbyStatus.Full or LobbyStatus.Removed or LobbyStatus.Closed) return null;
        if (note.Kind == "end" && note.From == _host) { Status = LobbyStatus.Closed; _members.Clear(); return null; }
        if (note.Kind != "state" || note.Players is not { Length: >= 1 and <= MaxPlayers } players) return null;
        if (players.Any(p => p is not { Length: 2 } || p[0] is not { Length: 16 }) || players[0][0] != note.From) return null;
        if (_host is not null && (note.From != _host || note.Sequence <= _sequence)) return null;

        if (!players.Any(p => p[0] == _me))
        {
            if (note.Refused?.Contains(_me) == true) { Status = Status == LobbyStatus.In ? LobbyStatus.Removed : LobbyStatus.Full; _members.Clear(); }
            else if (Status == LobbyStatus.In) { _helloDue = true; Status = LobbyStatus.WaitingForHost; }      // dropped after a long silence
            return null;
        }
        _host = note.From;
        _sequence = note.Sequence;
        _asked = null;
        var joined = Status != LobbyStatus.In;
        Status = LobbyStatus.In;
        _nextHello = _now() + SayHello;
        _members.Clear();
        _members.AddRange(players.Select(p => new Member { Id = p[0], Name = NameOf(p[1]) }));

        var news = note.Round != _round;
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
                if (_helloDue) { note = new Note { Kind = "hello", From = _me, Name = _name }; _helloDue = false; _asked ??= now; }
                else if (_pickDue is not null && Status == LobbyStatus.In) { note = new Note { Kind = "pick", From = _me, Map = _pickDue }; _pickDue = null; }
                else if (_stateDue)
                {
                    note = new Note
                    {
                        Kind = "state", From = _me, Map = _map, By = _by, Round = _round, Sequence = ++_sequence,
                        Players = [.. _members.Select(m => new[] { m.Id, m.Name })], Refused = [.. _refused.TakeLast(8), .. _full],
                    };
                    _stateDue = false;
                }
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
