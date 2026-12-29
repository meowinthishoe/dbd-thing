using System.Net;
using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class WatchTests
{
    private const string Addresses = """
        { "prefixes": [
          { "ip_prefix": "3.120.0.0/14", "region": "eu-central-1", "service": "AMAZON" },
          { "ip_prefix": "3.120.0.0/14", "region": "eu-central-1", "service": "EC2" },
          { "ip_prefix": "3.121.0.0/16", "region": "eu-west-2", "service": "EC2" },
          { "ip_prefix": "15.177.0.0/18", "region": "GLOBAL", "service": "EC2" },
          { "ip_prefix": "52.93.0.0/16", "region": "GLOBAL", "service": "EC2" } ],
          "ipv6_prefixes": [ { "ipv6_prefix": "2a05:d014::/36", "region": "eu-central-1", "service": "EC2" } ] }
        """;

    private static byte[] Event(uint program, string to, string from, int toPort, int fromPort) =>
        [.. BitConverter.GetBytes(program), 0, 1, 0, 0, .. IPAddress.Parse(to).GetAddressBytes(), .. IPAddress.Parse(from).GetAddressBytes(), (byte)(toPort >> 8), (byte)toPort, (byte)(fromPort >> 8), (byte)fromPort, 0, 0, 0, 0];

    [Fact]
    public void Reads_the_other_side_of_a_packet_and_only_of_the_game()
    {
        var sent = Event(77, "3.120.4.5", "192.168.1.20", 7781, 50000);
        var got = Event(77, "192.168.1.20", "3.120.4.5", 50000, 7781);
        Assert.Equal((IPAddress.Parse("3.120.4.5"), 7781), ServerTraffic.Read(42, sent, 77));
        Assert.Equal((IPAddress.Parse("3.120.4.5"), 7781), ServerTraffic.Read(43, got, 77));
        Assert.Equal((IPAddress.Parse("2a05:d014::1"), 7781), ServerTraffic.Read(59, Event(77, "fe80::1", "2a05:d014::1", 50000, 7781), 77));
        Assert.Equal((IPAddress.Parse("3.120.4.5"), 7781), ServerTraffic.Read(58, Event(77, "::ffff:3.120.4.5", "::1", 7781, 1), 77));
        Assert.Null(ServerTraffic.Read(42, sent, 78));
        Assert.Null(ServerTraffic.Read(42, sent, 0));
        Assert.Null(ServerTraffic.Read(10, sent, 77));                                   // TCP
        for (var i = 0; i < 20; i++) Assert.Null(ServerTraffic.Read(42, sent.AsSpan(0, i), 77));
        Assert.All(new[] { "10.0.0.1", "127.0.0.1", "172.20.0.1", "192.168.0.1", "100.64.0.1", "169.254.1.1", "224.0.0.1", "255.255.255.255", "0.0.0.0" }, a => Assert.Null(ServerTraffic.Read(42, Event(77, a, "1.1.1.1", 7781, 1), 77)));
        Assert.All(new[] { 0, 53, 443 }, p => Assert.Null(ServerTraffic.Read(42, Event(77, "3.120.4.5", "1.1.1.1", p, 1), 77)));
    }

    [Fact]
    public void Lines_come_back_as_they_were_and_nonsense_is_nothing()
    {
        Remote[] some = [new(IPAddress.Parse("3.120.4.5"), 7781, 300), new(IPAddress.Parse("2a05:d014::1"), 7770, 4)];
        Assert.Equal("3.120.4.5 7781 300;2a05:d014::1 7770 4", ServerTraffic.Write(some.Reverse()));
        Assert.Equal(some, ServerTraffic.Parse(ServerTraffic.Write(some)));
        Assert.Equal(ServerTraffic.Most, ServerTraffic.Parse(ServerTraffic.Write(Enumerable.Range(1, 90).Select(i => new Remote(IPAddress.Parse("3.120.4." + i), 1, i)))).Length);
        Assert.All(new[] { "", ";;", "a b c", "3.120.4.5 70000 1", "3.120.4.5 1 -1", "3.120.4.5 1 1 1" }, l => Assert.Empty(ServerTraffic.Parse(l)));
    }

    [Theory]
    [InlineData("lantern-0123456789abcdef0123456789abcdef", true)]
    [InlineData("lantern-0123456789abcdef0123456789abcde", false)]
    [InlineData("lantern-0123456789abcdef0123456789abcd\\e", false)]
    [InlineData("spoolss", false)]
    public void Only_a_line_of_Lantern_is_used(string name, bool good) => Assert.Equal(good, ServerTraffic.IsPipe(name));

    private static ServerSeen? After(params string[] seconds)
    {
        var watch = new ServerWatch(Addresses);
        ServerSeen? seen = null;
        foreach (var s in seconds) seen = watch.Tell(ServerTraffic.Parse(s));
        return seen;
    }

    [Fact]
    public void The_busiest_address_is_the_server()
    {
        Assert.Null(After("3.120.4.5 7781 3"));
        Assert.Null(After("3.120.4.5 7770 400"));                                         // only asks how far away it is
        var seen = After("3.120.4.5 7781 60;8.8.8.8 4000 30", "3.121.1.1 7770 900;3.120.4.5 7781 60");
        Assert.Equal(new ServerSeen(IPAddress.Parse("3.120.4.5"), 7781, "eu-central-1", false), seen);
        Assert.Equal("eu-west-2", After("3.121.1.1 7781 60")!.Code);                       // the smaller range counts
        Assert.Equal("eu-central-1", After("2a05:d014::9 7781 60")!.Code);
        Assert.Null(After("3.120.4.5 7781 60", "", "", "", "", ""));                      // over
        Assert.Equal("Frankfurt", ServerWatch.Say(seen, null));
        Assert.Equal("Frankfurt, although you blocked it", ServerWatch.Say(seen, ["eu-west-2"]));
        Assert.Equal("Not in a match", ServerWatch.Say(null, null));
        Assert.StartsWith("Not a server of Amazon", ServerWatch.Say(After("8.8.8.8 4000 90"), []), StringComparison.Ordinal);
    }

    [Fact]
    public void Behind_a_relay_the_region_is_an_estimate()
    {
        var seen = After("15.177.33.1 40000 60");
        Assert.Equal(("eu-west-1", true), (seen!.Code, seen.Relay));
        Assert.Equal("Probably Ireland, behind a relay", ServerWatch.Say(seen, ["eu-west-1"]));
        Assert.Contains("nobody knows where", ServerWatch.Say(After("52.93.1.1 40000 60"), ["eu-west-1"]));
    }

    [Fact]
    public void Relays_of_the_other_regions_are_blocked_and_no_more()
    {
        Assert.Equal(104, Relays.All.Count());
        Assert.All(Relays.All, r => { Assert.True(IPNetwork.TryParse(r.Range, out _), r.Range); Assert.Contains(ServerBlock.Regions, x => x.Code == r.Code); });
        Assert.Empty(Relays.Others([.. ServerBlock.Regions.Select(r => r.Code)]));
        var others = Relays.Others(["eu-west-1"]);
        Assert.DoesNotContain("15.177.32.0/21", others);
        Assert.Contains("15.177.0.0/21", others);

        string[] game = [@"C:\Games\DeadByDaylight-Win64-Shipping.exe"];
        Assert.Equal(others, ServerBlock.Checked(JsonSerializer.Serialize(new ServerJob(["eu-west-1"], game, ["3.120.0.0/14"], others)))!.Relays);
        Assert.NotNull(ServerBlock.Checked(JsonSerializer.Serialize(new ServerJob(["eu-west-1"], game, ["3.120.0.0/14"]))));
        Assert.All(new string[][] { [], ["*"], ["0.0.0.0/0"], ["1.2.3.4"] }, r => Assert.Null(ServerBlock.Checked(JsonSerializer.Serialize(new ServerJob(["eu-west-1"], game, ["3.120.0.0/14"], r)))));
    }

    [Fact]
    public void Queue_times_are_read_and_missing_ones_stay_open()
    {
        var times = ServerQueues.Parse("""{"regions":{"eu-west-1":true,"ca-central-1":false,"eu-west-2":true,"mars":true}}""",
            """{"queues":{"live":{"eu-west-1":{"killer":{"time":"240"},"survivor":{"time":"5"}},"eu-west-2":{"killer":{"time":"x"},"survivor":7}}}}""");
        Assert.Equal(new QueueTimes(true, 240, 5), times["eu-west-1"]);
        Assert.Equal(new QueueTimes(false, null, null), times["ca-central-1"]);
        Assert.Equal(new QueueTimes(true, null, null), times["eu-west-2"]);
        Assert.Equal(3, times.Count);
        Assert.Equal(["4:00 min", "5 s", "?"], new int?[] { 240, 5, null }.Select(ServerQueues.Text));
        Assert.All(new[] { "[]", "{}", "", "<html>", """{"regions":3}""" }, r => Assert.ThrowsAny<JsonException>(() => ServerQueues.Parse(r, "{}")));
    }
}
