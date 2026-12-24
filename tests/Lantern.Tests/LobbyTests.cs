using System.Net;
using System.Text;
using Lantern.Core;

namespace Lantern.Tests;

public class LobbyTests
{
    private DateTime _now = new(2026, 12, 22, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>A relay in memory. Like the real one it hands every text to everyone, the sender included.</summary>
    private sealed class Room
    {
        public readonly List<Wire> Wires = [];
        public readonly List<string> Sent = [];
        public bool Refuse;
        public void Say(string text) { Sent.Add(text); foreach (var w in Wires.Where(w => w.Up).ToList()) w.Hear(text); }
    }

    private sealed class Wire(Room room) : ILobbyWire
    {
        public bool Up;
        public event Action<string>? Received;
        public event Action<bool>? Connected;
        public bool Slow;
        public void Start() { room.Wires.Add(this); if (!Slow) Set(true); }
        public void Set(bool up) { Up = up; Connected?.Invoke(up); }
        public void Hear(string text) => Received?.Invoke(text);
        public Task<bool> SendAsync(string text) { if (!Up || room.Refuse) return Task.FromResult(false); room.Say(text); return Task.FromResult(true); }
        public void Dispose() => room.Wires.Remove(this);
    }

    private sealed class Friend
    {
        public required Lobby Lobby;
        public required Wire Wire;
        public readonly List<string> Shown = [];
    }

    private Friend Enter(Room room, Invite invite, string name, bool host = false, bool slow = false, LobbySeat? back = null)
    {
        var wire = new Wire(room) { Slow = slow };
        var f = new Friend { Lobby = new Lobby(invite, name, host, wire, () => _now, back), Wire = wire };
        f.Lobby.MapPicked += (m, by) => f.Shown.Add($"{m.Id} by {by}");
        f.Lobby.Start();
        return f;
    }

    private void Pass(int seconds, params Friend[] all)
    {
        for (var i = 0; i < seconds; i++) { _now = _now.AddSeconds(1); foreach (var f in all) f.Lobby.Tick(); }
    }

    private static MapInfo Map(string id) => MapCatalog.ById(id)!;
    private static string Names(Friend f) => string.Join(",", f.Lobby.Players.Select(p => p.Name));

    [Fact]
    public void Everyone_sees_the_map_whoever_picks_it()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Ana", host: true);
        var ben = Enter(room, invite, "Ben");
        var cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        Assert.Equal(LobbyStatus.In, ben.Lobby.Status);
        Assert.All([host, ben, cy], f => Assert.Equal("Ana,Ben,Cy", Names(f)));

        ben.Lobby.Pick(Map("coal-tower"), byHand: false);
        cy.Lobby.Pick(Map("coal-tower"), byHand: false);                    // reads the same name a moment later
        Pass(5, host, ben, cy);
        Assert.Equal(["coal-tower by Ben"], host.Shown);
        Assert.Equal(["coal-tower by Ben"], cy.Shown);

        host.Lobby.MatchOver();
        Pass(5, host, ben, cy);
        Assert.Single(cy.Shown);
        host.Lobby.Pick(Map("coal-tower"), byHand: false);                  // the same map again is news
        Pass(5, host, ben, cy);
        Assert.Equal(["coal-tower by Ben", "coal-tower by Ana"], cy.Shown);
    }

    [Fact]
    public void Four_is_the_limit_and_a_free_place_can_be_taken()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        Friend b = Enter(room, invite, "B"), c = Enter(room, invite, "C"), d = Enter(room, invite, "D");
        Pass(20, host, b, c, d);
        var e = Enter(room, invite, "E");
        Pass(20, host, b, c, d, e);
        Assert.Equal(LobbyStatus.Full, e.Lobby.Status);
        Assert.Equal(4, host.Lobby.Players.Count);
        host.Lobby.Pick(Map("dead-sands"), byHand: true);
        Pass(5, host, b, c, d, e);
        Assert.Empty(e.Shown);

        _ = b.Lobby.LeaveAsync();
        var f = Enter(room, invite, "F");
        Pass(20, host, c, d, f);
        Assert.Equal("A,C,D,F", Names(host));
        Assert.Equal(LobbyStatus.In, f.Lobby.Status);
    }

    [Fact]
    public void Removed_closed_and_vanished()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        Friend b = Enter(room, invite, "B"), c = Enter(room, invite, "C"), d = Enter(room, invite, "D");
        Pass(20, host, b, c, d);
        host.Lobby.Remove(host.Lobby.Players.Single(p => p.Name == "B").Id);
        Pass(5, host, b, c, d);
        Assert.Equal(LobbyStatus.Removed, b.Lobby.Status);
        Pass(60, host, b, c, d);
        Assert.Equal("A,C,D", Names(host));

        c.Wire.Dispose();                                                    // crashed: no goodbye
        Pass(71 * 60, host, d);
        Assert.Equal("A,C,D", Names(host));                                  // the place stays C's
        Assert.Equal("C", string.Join(",", host.Lobby.Players.Where(p => p.Away).Select(p => p.Name)));      // and D, who only sat there, is still in
        Assert.Equal("C", string.Join(",", d.Lobby.Players.Where(p => p.Away).Select(p => p.Name)));

        _ = host.Lobby.LeaveAsync();
        Assert.Equal(LobbyStatus.Closed, d.Lobby.Status);
    }

    [Fact]
    public void Nobody_there_says_so_and_recovers()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var guest = Enter(room, invite, "B");
        Pass(12, guest);
        Assert.Equal(LobbyStatus.WaitingForHost, guest.Lobby.Status);
        var host = Enter(room, invite, "A", host: true);
        Pass(40, host, guest);
        Assert.Equal(LobbyStatus.In, guest.Lobby.Status);
    }

    [Fact]
    public void A_break_in_the_line_loses_nothing_that_matters()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        var guest = Enter(room, invite, "B");
        Pass(20, host, guest);
        guest.Wire.Set(false);
        host.Lobby.Pick(Map("coal-tower"), byHand: false);
        Pass(10, host, guest);
        Assert.Empty(guest.Shown);
        guest.Wire.Set(true);
        Pass(10, host, guest);
        Assert.Equal(["coal-tower by A"], guest.Shown);

        room.Refuse = true;
        guest.Lobby.Pick(Map("dead-sands"), byHand: true);
        Pass(5, host, guest);
        Assert.True(guest.Lobby.Trouble);
        room.Refuse = false;
        Pass(30, host, guest);
        Assert.False(guest.Lobby.Trouble);
        Assert.Equal(["dead-sands by B"], host.Shown);
    }

    [Fact]
    public void A_map_picked_before_the_connection_stands_is_not_lost()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true, slow: true);
        host.Lobby.Pick(Map("coal-tower"), byHand: false);                  // on the screen already when the lobby is made
        host.Wire.Set(true);
        var guest = Enter(room, invite, "B");
        Pass(20, host, guest);
        Assert.Equal(["coal-tower by A"], guest.Shown);

        // a guest who waits for the host: the map counts when the lobby has none, and gives way when it has one
        var (room2, invite2) = (new Room(), Invite.Create());
        var early = Enter(room2, invite2, "B");
        Pass(12, early);
        early.Lobby.Pick(Map("dead-sands"), byHand: false);
        var late = Enter(room2, invite2, "A", host: true);
        Pass(40, late, early);
        Assert.Equal(["dead-sands by B"], late.Shown);

        var third = Enter(room2, invite2, "C", slow: true);
        third.Lobby.Pick(Map("coal-tower"), byHand: false);
        third.Wire.Set(true);
        Pass(20, late, early, third);
        Assert.Equal(["dead-sands by B"], third.Shown);
        Assert.Single(late.Shown);
    }

    [Fact]
    public void A_host_that_crashed_is_noticed_and_welcome_back()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        var guest = Enter(room, invite, "B");
        Pass(20, host, guest);
        host.Wire.Set(false);                                               // no goodbye
        Pass(12 * 60, guest);
        Assert.Equal(LobbyStatus.WaitingForHost, guest.Lobby.Status);
        host.Wire.Set(true);
        Pass(40, host, guest);
        Assert.Equal(LobbyStatus.In, guest.Lobby.Status);
        Pass(60 * 60, host, guest);
        Assert.Equal(LobbyStatus.In, guest.Lobby.Status);
    }

    [Fact]
    public void Clicking_wildly_or_an_evening_of_play_stays_far_below_the_relays_limits()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        var guest = Enter(room, invite, "B");
        Pass(20, host, guest);
        room.Sent.Clear();
        for (var i = 0; i < 60; i++) { host.Lobby.Pick(MapCatalog.All[i % 40], byHand: true); Pass(1, host, guest); }
        Assert.InRange(room.Sent.Count, 1, 30);
        Pass(20, host, guest);
        Assert.EndsWith("by A", guest.Shown[^1]);
        Assert.StartsWith(MapCatalog.All[59 % 40].Id, guest.Shown[^1]);     // the last click wins

        room.Sent.Clear();
        for (var match = 0; match < 25; match++)
        {
            guest.Lobby.Pick(MapCatalog.All[match], byHand: false);
            Pass(12 * 60, host, guest);
            host.Lobby.MatchOver();
        }
        Assert.InRange(room.Sent.Count, 50, 200);                           // five hours, both players together; the relay allows 250 a day each
    }

    [Fact]
    public void Rubbish_and_forgeries_are_ignored()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "A", host: true);
        var guest = Enter(room, invite, "B");
        Pass(20, host, guest);
        string[] bad =
        [
            "", "hello", Convert.ToBase64String(new byte[64]), Invite.Create().Seal("""{"t":"pick","f":"0123456789abcdef","m":"coal-tower"}"""),
            invite.Seal("null"), invite.Seal("[]"), invite.Seal("{"), invite.Seal("""{"t":"state"}"""), invite.Seal(new string('x', 2000)),
            invite.Seal("""{"t":"pick","f":"0123456789abcdef","m":"coal-tower"}"""),                                        // not a player
            invite.Seal("""{"t":"state","f":"0123456789abcdef","s":99,"r":99,"m":"coal-tower","p":[["0123456789abcdef","X"]]}"""),   // not the host
            invite.Seal("""{"t":"state","f":"0123456789abcdef","s":99,"p":[null,["a"]]}"""),
            invite.Seal("""{"t":"end","f":"0123456789abcdef"}"""), invite.Seal("""{"t":"hello","f":null}"""),
        ];
        foreach (var b in bad) room.Say(b);
        Pass(10, host, guest);
        Assert.Empty(host.Shown);
        Assert.Empty(guest.Shown);
        Assert.Equal(LobbyStatus.In, guest.Lobby.Status);
        Assert.Equal("A,B", Names(host));

        // an old message played back by the relay changes nothing
        host.Lobby.Pick(Map("coal-tower"), byHand: true);
        Pass(5, host, guest);
        var old = room.Sent[^1];
        host.Lobby.Pick(Map("dead-sands"), byHand: true);
        Pass(5, host, guest);
        room.Say(old);
        Assert.Equal(["coal-tower by A", "dead-sands by A"], guest.Shown);
    }

    [Fact]
    public void The_relay_sees_neither_names_nor_maps_nor_the_code()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Anastasia", host: true);
        host.Lobby.Pick(Map("coal-tower"), byHand: true);
        Pass(10, host);
        Assert.NotEmpty(room.Sent);
        foreach (var text in room.Sent)
        {
            var raw = Encoding.Latin1.GetString(Convert.FromBase64String(text));
            Assert.DoesNotContain("Anastasia", raw);
            Assert.DoesNotContain("coal", raw);
        }
        Assert.DoesNotContain(invite.Code.Replace("-", ""), invite.Channel, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("^[-_A-Za-z0-9]{1,64}$", invite.Channel);
    }

    [Fact]
    public void Codes_survive_being_pasted_or_read_out()
    {
        var invite = Invite.Create();
        Assert.Equal(invite.Channel, Invite.Parse($"Join my Lantern lobby: {invite.Code}")!.Channel);
        Assert.Equal(invite.Channel, Invite.Parse("  " + invite.Code.ToLowerInvariant().Replace("-", " ") + "\n")!.Channel);
        Assert.Equal(invite.Channel, Invite.Parse(invite.Code.Replace("-", "").Replace('0', 'O').Replace('1', 'l'))!.Channel);
        Assert.Equal(invite.Channel, Invite.Parse($"come join this game {invite.Code}")!.Channel);          // four words that look like a code
        Assert.Equal(invite.Channel, Invite.Parse($"play dead your turn {invite.Code.Replace("-", " ")}")!.Channel);
        Assert.Null(Invite.Parse("7K3M-Q9XA-0FTB"));
        Assert.Null(Invite.Parse(""));
        Assert.NotEqual(Invite.Create().Code, invite.Code);
    }

    /// <summary>Answers like the relay's documentation describes, in pieces that do not end where lines end.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Address, string Cache, string Body)> Seen = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Seen) Seen.Add((r.Method, r.RequestUri!.ToString(), r.Headers.TryGetValues("Cache", out var c) ? c.First() : "", r.Content is null ? "" : r.Content.ReadAsStringAsync(ct).Result));
            if (r.Method == HttpMethod.Post) return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            var pipe = new System.IO.Pipelines.Pipe();
            _ = Task.Run(async () =>
            {
                var all = """{"id":"1","time":1,"event":"open","topic":"t"}""" + "\n" + "not json\n" + """{"id":"2","time":2,"event":"keepalive","topic":"t"}""" + "\n" + """{"id":"3","time":3,"event":"message","topic":"t","message":"abc"}""" + "\n";
                foreach (var part in all.Chunk(17)) { await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(part), ct); await Task.Delay(1, ct); }
            }, ct);
            await Task.Yield();
            return new(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
        }
    }

    [Fact]
    public async Task Relay_reads_the_stream_and_asks_for_nothing_to_be_stored()
    {
        var server = new Server();
        using var http = new HttpClient(new GuardedHandler(new NetLog(), server));
        using var relay = new Relay(http, new HttpClient(new GuardedHandler(new NetLog(), server)), "lantern-x");
        var heard = new TaskCompletionSource<string>();
        var up = false;
        relay.Connected += c => up |= c;
        relay.Received += t => heard.TrySetResult(t);
        relay.Start();
        Assert.Equal("abc", await heard.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(up);
        Assert.True(await relay.SendAsync("xyz"));
        Assert.Contains((HttpMethod.Get, "https://ntfy.sh/lantern-x/json", "", ""), server.Seen);
        Assert.Contains((HttpMethod.Post, "https://ntfy.sh/lantern-x", "no", "xyz"), server.Seen);
    }

    /// <summary>Two players over the real relay. Only when asked for: LANTERN_LIVE_RELAY=1.</summary>
    [Fact]
    public async Task Live_relay_carries_a_lobby()
    {
        if (Environment.GetEnvironmentVariable("LANTERN_LIVE_RELAY") != "1") return;
        var log = new NetLog();
        using var http = GuardedHandler.CreateClient(log);
        var invite = Invite.Create();
        using var host = new Lobby(invite, "One", true, new Relay(http, GuardedHandler.CreateListener(log), invite.Channel));
        using var guest = new Lobby(invite, "Two", false, new Relay(http, GuardedHandler.CreateListener(log), invite.Channel));
        var shown = new TaskCompletionSource<string>();
        guest.MapPicked += (m, by) => shown.TrySetResult($"{m.Id} by {by}");
        host.Start();
        guest.Start();
        async Task Until(Func<bool> ready)
        {
            for (var i = 0; i < 40 && !ready(); i++) { await Task.Delay(1000); host.Tick(); guest.Tick(); }
            Assert.True(ready(), string.Join("; ", log.Snapshot().Select(e => $"{e.Host} {e.Result}")) + $" host {host.Status} guest {guest.Status}");
        }
        await Until(() => guest.Status == LobbyStatus.In && host.Players.Count == 2);
        host.Pick(MapCatalog.ById("coal-tower")!, byHand: true);
        await Until(() => shown.Task.IsCompleted);
        Assert.Equal("coal-tower by One", await shown.Task);
        await host.LeaveAsync();
        await Until(() => guest.Status == LobbyStatus.Closed);
    }

    // ---------------------------------------------------------------- a shared 1v1

    private static DuelState Clock(bool running = false, long elapsed = 0, int score = 0, string a = "Ana") =>
        new() { Running = running, Elapsed = elapsed, Times = [0, 0], Done = [false, false], Score = [score, 0], NameA = a, NameB = "Ben" };

    [Fact]
    public void A_shared_1v1_reaches_everyone_whoever_changes_it()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        var heard = 0;
        cy.Lobby.DuelChanged += () => heard++;
        Pass(20, host, ben, cy);
        Assert.Null(cy.Lobby.Duel);
        ben.Lobby.Share(Clock(running: true, elapsed: 500));
        Assert.All([host, cy], f => Assert.Equal((true, 500, "Ben"), (f.Lobby.Duel!.Value.State.Running, f.Lobby.Duel.Value.State.Elapsed, f.Lobby.Duel.Value.By)));
        Pass(3, host, ben, cy);
        Assert.Equal(3500, cy.Lobby.Duel!.Value.State.Elapsed);
        host.Lobby.Share(Clock(score: 1));
        Assert.All([ben, cy], f => Assert.Equal((1, "Ana"), (f.Lobby.Duel!.Value.State.Score[0], f.Lobby.Duel.Value.By)));
        Assert.Equal(2, heard);
        Assert.All(room.Sent, t => Assert.DoesNotContain("Ana", t));
    }

    [Fact]
    public void Who_comes_later_sees_the_running_clock()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        ben.Lobby.Share(Clock(running: true));
        Pass(60, host, ben);
        var cy = Enter(room, invite, "Cy");
        Pass(2, host, ben, cy);
        Assert.InRange(cy.Lobby.Duel!.Value.State.Elapsed, 60_000, 62_000);
        Assert.Equal("Ben", cy.Lobby.Duel.Value.By);
    }

    [Fact]
    public void What_was_missed_without_a_connection_is_made_up_for()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        host.Lobby.Share(Clock(score: 1));
        ben.Wire.Set(false);
        host.Lobby.Share(Clock(score: 2));
        host.Lobby.Share(Clock(score: 3));
        Pass(5, host, ben);
        Assert.Equal(1, ben.Lobby.Duel!.Value.State.Score[0]);
        ben.Wire.Set(true);
        Pass(10, host, ben);
        Assert.Equal(3, ben.Lobby.Duel!.Value.State.Score[0]);

        room.Refuse = true;                                                  // and the relay takes nothing for a while
        ben.Lobby.Share(Clock(running: true, score: 4));
        room.Refuse = false;
        Pass(25, host, ben);
        Assert.Equal(4, host.Lobby.Duel!.Value.State.Score[0]);
        Assert.InRange(host.Lobby.Duel!.Value.State.Elapsed, 24_000, 26_000);  // the clock went on while the message waited
    }

    [Fact]
    public void Two_keys_at_the_same_moment_end_the_same_for_all()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        room.Refuse = true;                                                  // both are on their way before either arrives
        host.Lobby.Share(Clock(score: 5));
        ben.Lobby.Share(Clock(score: 6));
        room.Refuse = false;
        Pass(60, host, ben, cy);
        Assert.Single(new[] { host, ben, cy }.Select(f => f.Lobby.Duel!.Value.State.Score[0]).Distinct());
    }

    [Fact]
    public void Nobody_outside_the_lobby_and_nothing_broken_changes_the_1v1()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        host.Lobby.Share(Clock(score: 1));
        host.Lobby.Remove(host.Lobby.Players.Single(p => p.Name == "Ben").Id);
        ben.Lobby.Share(Clock(score: 9));
        Pass(30, host, ben);
        Assert.Equal(1, host.Lobby.Duel!.Value.State.Score[0]);
        var id = host.Lobby.Players[0].Id;
        foreach (var note in new[]
                 {
                     """{"t":"duel","f":"0123456789abcdef","v":9,"o":"0123456789abcdef","d":{"c":[0,0],"d":[false,false],"s":[7,0]}}""",
                     """{"t":"duel","f":"0123456789abcdef"}""", """{"t":"duel","f":"0123456789abcdef","d":{"c":null}}""", """{"t":"duel","f":"0123456789abcdef","d":7}""",
                 })
            room.Say(invite.Seal(note));
        Assert.Equal(1, host.Lobby.Duel!.Value.State.Score[0]);

        var cy = Enter(room, invite, "Cy");
        Pass(20, host, cy);
        foreach (var d in new[] { """{"c":[0,0],"d":[false,false],"s":[700,0]}""", """{"c":[0],"d":[false,false],"s":[7,0]}""", """{"t":5,"c":[0,0],"d":[false,false],"s":[7,0]}""" })
            room.Say(invite.Seal($$"""{"t":"duel","f":"{{id}}","v":99,"o":"{{id}}","d":{{d}}}"""));
        Assert.Equal(1, cy.Lobby.Duel!.Value.State.Score[0]);
        cy.Lobby.Share(Clock(a: "Zed\u0007 <b>"));
        Assert.Equal("Zed b", host.Lobby.Duel!.Value.State.NameA);
    }

    [Fact]
    public void The_longest_1v1_still_fits_into_one_message()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        host.Lobby.Share(new() { Running = true, Elapsed = 5_998_999, Times = [5_998_999, 0], Done = [false, true], Score = [99, 99], Rounds = [.. Enumerable.Repeat(5_998_999L, 60)], NameA = new string('W', 20), NameB = new string('ж', 20) });
        Assert.Equal(60, ben.Lobby.Duel!.Value.State.Rounds.Length);
        Assert.InRange(room.Sent[^1].Length, 1, 4000);
    }

    [Fact]
    public void The_longest_of_four_players_still_fits_into_one_message()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        var wide = new string('漢', 20);
        host.Lobby.Share(new() { Running = true, Elapsed = 5_998_999, Times = [5_998_999, 0], Done = [false, true], Score = [99, 99], Rounds = [.. Enumerable.Repeat(5_998_999L, 60)], NameA = wide, NameB = wide,
            Names = [wide, wide, wide, wide], Order = [3, 2, 1, 0], Wins = [99, 99, 99, 99], Who = [.. Enumerable.Repeat(3, 60)] });
        Assert.Equal(4, ben.Lobby.Duel!.Value.State.Order!.Length);
        Assert.InRange(room.Sent[^1].Length, 1, 4000);
    }

    // ---------------------------------------------------------------- everybody stays until they leave

    private static string There(Friend f) => string.Join(",", f.Lobby.Players.Select(p => p.Name + (p.Away ? "?" : "")));

    /// <summary>As the settings file keeps it.</summary>
    private static LobbySeat Close(Friend f)
    {
        var seat = System.Text.Json.JsonSerializer.Deserialize<LobbySeat>(System.Text.Json.JsonSerializer.Serialize(f.Lobby.Seat))!;
        Assert.True(seat.IsSound);
        _ = f.Lobby.PauseAsync();
        return seat;
    }

    [Fact]
    public void Closing_Lantern_is_not_leaving()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        var bens = Close(ben);
        Pass(5, host, cy);
        Assert.All([host, cy], f => Assert.Equal("Ana,Ben?,Cy", There(f)));
        _now = _now.AddHours(20);
        ben = Enter(room, invite, "Ben", back: bens);
        Pass(10, host, ben, cy);
        Assert.All([host, ben, cy], f => Assert.Equal("Ana,Ben,Cy", There(f)));

        var anas = Close(host);                                              // the host closes Lantern and comes back, too
        Pass(5, ben, cy);
        Assert.All([ben, cy], f => Assert.Equal((true, "Ana?,Ben,Cy"), (f.Lobby.WithoutHost, There(f))));
        _now = _now.AddHours(9);
        host = Enter(room, invite, "Ana", host: true, back: anas);
        Assert.Equal(anas.Me, host.Lobby.Players[0].Id);
        Pass(20, host, ben, cy);
        Assert.All([host, ben, cy], f => Assert.Equal((LobbyStatus.In, "Ana,Ben,Cy"), (f.Lobby.Status, There(f))));
        ben.Lobby.Pick(Map("coal-tower"), byHand: false);
        Pass(5, host, ben, cy);
        Assert.All([host, cy], f => Assert.Equal(["coal-tower by Ben"], f.Shown));

        _ = cy.Lobby.LeaveAsync();                                           // this is leaving
        Pass(5, host, ben);
        Assert.All([host, ben], f => Assert.Equal("Ana,Ben", There(f)));
    }

    [Fact]
    public void All_closed_and_back_in_any_order()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        LobbySeat anas = Close(host), bens = Close(ben), cys = Close(cy);
        Assert.Empty(room.Wires);
        _now = _now.AddDays(3);
        cy = Enter(room, invite, "Cy", back: cys);
        Pass(600, cy);
        ben = Enter(room, invite, "Ben", back: bens);
        Pass(20, ben, cy);
        Assert.Equal("Ana?,Ben,Cy", There(cy));
        host = Enter(room, invite, "Ana", host: true, back: anas);
        Pass(20, host, ben, cy);
        Assert.All([host, ben, cy], f => Assert.Equal((LobbyStatus.In, "Ana,Ben,Cy"), (f.Lobby.Status, There(f))));
    }

    [Fact]
    public void Without_the_host_the_others_go_on()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        var anas = Close(host);
        ben.Lobby.Pick(Map("coal-tower"), byHand: false);
        cy.Lobby.Pick(Map("coal-tower"), byHand: false);
        Pass(10, ben, cy);
        Assert.Equal(["coal-tower by Ben"], cy.Shown);
        Assert.Empty(ben.Shown);
        ben.Lobby.MatchOver();
        cy.Lobby.MatchOver();
        cy.Lobby.Pick(Map("dead-sands"), byHand: false);
        Pass(5, ben, cy);
        Assert.Equal(["dead-sands by Cy"], ben.Shown);
        ben.Lobby.Share(Clock(score: 2));
        Pass(5, ben, cy);
        Assert.Equal((2, "Ben"), (cy.Lobby.Duel!.Value.State.Score[0], cy.Lobby.Duel.Value.By));
        foreach (var kind in new[] { "pick", "duel" }) room.Say(invite.Seal($$"""{"t":"{{kind}}","f":"0123456789abcdef","m":"the-game"}"""));
        Assert.Single(ben.Shown);

        host = Enter(room, invite, "Ana", host: true, back: anas);
        Pass(30, host, ben, cy);
        Assert.Equal(2, host.Lobby.Duel!.Value.State.Score[0]);              // the others tell what happened meanwhile
        host.Lobby.Pick(Map("the-game"), byHand: false);
        Pass(5, host, ben, cy);
        Assert.All([ben, cy], f => Assert.Equal("the-game by Ana", f.Shown[^1]));
    }

    [Fact]
    public void Clocks_that_differ_between_two_PCs_do_no_harm()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        var bens = Close(ben);
        var wire = new Wire(room);
        var ahead = new Lobby(invite, "Ben", false, wire, () => _now.AddMinutes(40), bens);
        ahead.Start();
        Pass(10, host);
        ahead.Tick();
        Assert.Equal(LobbyStatus.In, ahead.Status);
    }

    [Fact]
    public void A_place_can_be_given_to_somebody_else()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "A", host: true), b = Enter(room, invite, "B"), c = Enter(room, invite, "C"), d = Enter(room, invite, "D");
        Pass(20, host, b, c, d);
        var bs = Close(b);
        var again = Enter(room, invite, "B");                                // the same friend on a new PC, with the code
        Pass(20, host, again, c, d);
        Assert.Equal("A,C,D,B", There(host));
        var cs = Close(c);
        var e = Enter(room, invite, "E");
        Pass(20, host, again, d, e);
        Assert.Equal(LobbyStatus.Full, e.Lobby.Status);                      // C was here a moment ago
        Pass(25 * 60 * 60, host, again, d);
        e = Enter(room, invite, "E");
        Pass(20, host, again, d, e);
        Assert.Equal((LobbyStatus.In, "A,D,B,E"), (e.Lobby.Status, There(host)));
        host.Lobby.Remove(host.Lobby.Players.Single(p => p.Name == "E").Id);
        Pass(5, host, again, d, e);
        Assert.Null(e.Lobby.Seat);                                           // nothing to come back to
        c = Enter(room, invite, "C", back: cs);
        Pass(20, host, again, c, d);
        Assert.Equal("A,D,B,C", There(host));
    }

    [Fact]
    public void Removed_or_ended_while_Lantern_was_closed()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "A", host: true), b = Enter(room, invite, "B");
        Pass(20, host, b);
        var bs = Close(b);
        host.Lobby.Remove(host.Lobby.Players.Single(p => p.Name == "B").Id);
        var hosts = Close(host);
        host = Enter(room, invite, "A", host: true, back: hosts);            // still knows who is not wanted
        b = Enter(room, invite, "B", back: bs);
        Pass(20, host, b);
        Assert.Equal(LobbyStatus.Removed, b.Lobby.Status);
        _ = host.Lobby.LeaveAsync();
        Assert.Null(host.Lobby.Status == LobbyStatus.In ? null : host.Lobby.Seat);
    }

    [Fact]
    public void A_1v1_from_long_ago_is_over()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        host.Lobby.Share(Clock(score: 5));
        Pass(5, host, ben);
        _now = _now.AddHours(7);
        Pass(5, host, ben);
        Assert.Null(ben.Lobby.Duel);
        ben.Lobby.Share(Clock(score: 1));
        Pass(5, host, ben);
        Assert.Equal(1, host.Lobby.Duel!.Value.State.Score[0]);
    }

    [Fact]
    public void A_new_1v1_counts_also_after_a_long_one_of_yesterday()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        for (var i = 1; i <= 20; i++) { ben.Lobby.Share(Clock(score: i)); Pass(4, host, ben); }
        var bens = Close(ben);                                               // Ben restarts, Ana's Lantern stays open next to the clock
        _now = _now.AddHours(9);
        ben = Enter(room, invite, "Ben", back: bens);
        Pass(20, host, ben);
        Assert.Null(ben.Lobby.Duel);
        ben.Lobby.Share(Clock(score: 1));
        Pass(5, host, ben);
        Assert.Equal(1, host.Lobby.Duel?.State.Score[0]);
        host.Lobby.Share(Clock(score: 2));
        Pass(5, host, ben);
        Assert.Equal(2, ben.Lobby.Duel?.State.Score[0]);
    }

    [Fact]
    public void Who_comes_back_while_the_host_is_away_hears_of_the_1v1()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        for (var i = 1; i <= 3; i++) { ben.Lobby.Share(Clock(score: i)); Pass(4, host, ben, cy); }
        _ = Close(host);
        var cys = Close(cy);
        Pass(60, ben);
        cy = Enter(room, invite, "Cy", back: cys);
        Pass(20, ben, cy);
        Assert.Equal(3, cy.Lobby.Duel?.State.Score[0]);
    }

    [Fact]
    public void Days_in_a_lobby_stay_below_the_relays_limit()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "A", host: true), b = Enter(room, invite, "B"), c = Enter(room, invite, "C"), d = Enter(room, invite, "D");
        Pass(20, host, b, c, d);
        var from = new Dictionary<string, int>();
        room.Sent.Clear();
        Pass(24 * 60 * 60, host, b, c, d);
        foreach (var text in room.Sent)
        {
            using var note = System.Text.Json.JsonDocument.Parse(invite.Open(text)!);
            var id = note.RootElement.GetProperty("f").GetString()!;
            from[id] = from.GetValueOrDefault(id) + 1;
        }
        Assert.All(from.Values, n => Assert.InRange(n, 1, 200));             // 250 a day are allowed for each address
        Assert.All([host, b, c, d], f => Assert.Equal("A,B,C,D", There(f)));
    }

    [Fact]
    public void A_seat_changed_by_hand_is_not_used()
    {
        var good = new LobbySeat { Code = "x", Me = "0123456789abcdef", Host = true, Players = [["0123456789abcdef", "A"]] };
        Assert.True(good.IsSound);
        foreach (var bad in new[] { good with { Code = "" }, good with { Me = "x" }, good with { Host = false }, good with { Players = [] }, good with { Players = null! }, good with { Players = [null!] }, good with { Players = [["0123456789abcdef"]] },
                     good with { Refused = null! }, good with { Refused = ["x"] }, good with { Me = "fedcba9876543210" } })
            Assert.False(bad.IsSound);
        Assert.Null(new Settings { Seat = good with { Me = "" } }.Checked().Seat);
    }

    // ---------------------------------------------------------------- map draw and builds

    private static MapDraw Pool(params string[] ids) => new MapDraw().With(MapDraw.Choice(ids));
    private static string Bans(Friend f) => string.Join(",", f.Lobby.Draw!.Maps.Select(m => f.Lobby.Draw!.BannedBy(m) is { } by ? f.Lobby.Players.Single(p => p.Id == by).Name : "-"));
    private static void Ban(Friend f, string map) => f.Lobby.Share(f.Lobby.Draw!.Ban(Map(map), f.Lobby.Players.Single(p => p.IsMe).Id), anew: false);

    [Fact]
    public void Everybody_bans_for_themselves_also_at_the_same_time()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Ana", host: true);
        Friend ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        ben.Lobby.Share(Pool("coal-tower", "dead-sands", "gas-heaven", "the-game"), anew: false);
        Pass(10, host, ben, cy);
        Assert.Equal("-,-,-,-", Bans(host));

        room.Wires.ForEach(w => w.Up = false);                              // none of them hears of the others in time
        Ban(host, "coal-tower"); Ban(ben, "gas-heaven"); Ban(cy, "dead-sands");
        room.Wires.ToList().ForEach(w => w.Set(true));
        Pass(40, host, ben, cy);
        Assert.All([host, ben, cy], f => Assert.Equal(["Ana", "Ben", "Cy"], Bans(f).Split(',').Where(n => n != "-").Order()));

        var late = Enter(room, invite, "Dee");
        Pass(20, host, ben, cy, late);
        Assert.Equal(Bans(host), Bans(late));
        late.Lobby.Share(late.Lobby.Draw!.Draw(), anew: false);
        Pass(10, host, ben, cy, late);
        Assert.All([host, ben, cy], f => Assert.Equal(late.Lobby.Draw!.Drawn, f.Lobby.Draw!.Drawn));

        cy.Lobby.Share(cy.Lobby.Draw!.WithoutBans(), anew: true);
        Pass(10, host, ben, cy, late);
        Assert.All([host, ben, late], f => Assert.False(f.Lobby.Draw!.AnyBans));

        var sent = room.Sent.Count;                                         // and then it is quiet
        Pass(300, host, ben, cy, late);
        Assert.InRange(room.Sent.Count - sent, 0, 8);
    }

    [Fact]
    public void Two_who_begin_a_draw_at_once_agree_and_stop_talking()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Ana", host: true);
        var ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        room.Wires.ForEach(w => w.Up = false);
        host.Lobby.Share(Pool("coal-tower", "dead-sands"), anew: false);
        ben.Lobby.Share(Pool("gas-heaven", "the-game"), anew: false);
        room.Wires.ToList().ForEach(w => w.Set(true));
        Pass(60, host, ben);
        Assert.Equal(host.Lobby.Draw!.Pool, ben.Lobby.Draw!.Pool);
        var sent = room.Sent.Count;
        Pass(300, host, ben);
        Assert.InRange(room.Sent.Count - sent, 0, 4);

        _now = _now.AddHours(7);                                            // that evening is over
        Assert.Null(host.Lobby.Draw);
    }

    [Fact]
    public void A_draw_of_all_maps_with_every_ban_fits_through_the_relay()
    {
        var draw = new MapDraw { Draws = 1_000_000, Drawn = "raccoon-city-police-station-east-wing" }.With(MapCatalog.All);
        for (var i = 0; draw.Left.Count > 1; i++) draw = draw.Ban(draw.Left[0], $"{i % 4:x16}");
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Ana", host: true);
        var ben = Enter(room, invite, "Ben");
        Pass(20, host, ben);
        host.Lobby.Share(draw, anew: false);
        Pass(5, host, ben);
        Assert.Single(ben.Lobby.Draw!.Left);
        Assert.InRange(room.Sent.Max(t => t.Length), 1, 4000);
    }

    [Fact]
    public void Builds_are_told_to_the_others_and_odd_ones_dropped()
    {
        var (room, invite) = (new Room(), Invite.Create());
        var host = Enter(room, invite, "Ana", host: true);
        var ben = Enter(room, invite, "Ben");
        var heard = new List<string>();
        host.Lobby.BuildRolled += (by, b) => heard.Add($"{by}: {b}");
        ben.Lobby.BuildRolled += (by, b) => heard.Add("own or from the host");
        Pass(20, host, ben);
        ben.Lobby.Tell(new Build(true, ["Hubris", "Hex: Ruin"]));
        ben.Lobby.Tell(new Build(true, ["<b>"]));
        Pass(5, host, ben);
        Assert.Equal(["Ben: Hubris, Hex: Ruin"], heard);
        room.Say(invite.Seal("""{"t":"build","f":"0123456789abcdef","q":{"k":true,"p":["Hubris"]}}"""));      // nobody knows them
        room.Say(invite.Seal("""{"t":"build","f":"0123456789abcdef","q":{"k":true,"p":null}}"""));
        room.Say(invite.Seal("""{"t":"draw","f":"0123456789abcdef","v":5,"o":"0123456789abcdef","g":{"l":null}}"""));
        Assert.Single(heard);
        Assert.Null(host.Lobby.Draw);
    }

    [Fact]
    public void A_new_draw_counts_after_the_one_of_yesterday_and_reaches_whoever_comes_back()
    {
        var (room, invite) = (new Room(), Invite.Create());
        Friend host = Enter(room, invite, "Ana", host: true), ben = Enter(room, invite, "Ben"), cy = Enter(room, invite, "Cy");
        Pass(20, host, ben, cy);
        for (var i = 0; i < 5; i++) { ben.Lobby.Share(Pool("coal-tower", "dead-sands"), anew: true); Pass(4, host, ben, cy); }
        var bens = Close(ben);
        _now = _now.AddHours(9);
        ben = Enter(room, invite, "Ben", back: bens);
        Pass(20, host, ben, cy);
        Assert.Null(ben.Lobby.Draw);
        ben.Lobby.Share(Pool("gas-heaven", "the-game"), anew: false);
        Pass(5, host, ben, cy);
        Assert.All([host, cy], f => Assert.Equal(["gas-heaven", "the-game"], f.Lobby.Draw!.Pool));

        _ = Close(host);
        var cys = Close(cy);
        Pass(60, ben);
        Ban(ben, "gas-heaven");
        cy = Enter(room, invite, "Cy", back: cys);
        Pass(20, ben, cy);
        Assert.True(cy.Lobby.Draw?.AnyBans);
    }
}
