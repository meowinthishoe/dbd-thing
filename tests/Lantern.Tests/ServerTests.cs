using System.Net;
using System.Text.Json;
using Lantern.Core;

namespace Lantern.Tests;

public class ServerTests
{
    private const string Windows = "# Copyright (c) 1993-2009 Microsoft Corp.\r\n#\t127.0.0.1       localhost\r\n10.0.0.2 nas # caf\u00e9\r\n";

    [Theory]
    [InlineData(Windows)]
    [InlineData("127.0.0.1 localhost\n")]
    [InlineData("")]
    [InlineData("\r\n\r\n1.2.3.4 a\r\n\r\n")]
    public void Allowing_all_again_gives_back_the_same_file(string hosts)
    {
        var first = ServerBlock.Write(hosts, ["eu-central-1"], true);
        Assert.StartsWith(hosts, first);
        Assert.Equal(hosts, ServerBlock.Write(first, null, false));
        var other = ServerBlock.Write(first, ["us-east-1", "us-east-2"], false);       // replaced, not added
        Assert.Equal(ServerBlock.Write(hosts, ["us-east-1", "us-east-2"], false), other);
        Assert.Equal(hosts, ServerBlock.Write(other, null, false));
        Assert.Equal(hosts.Contains('\n') && !hosts.Contains("\r\n"), !other.Contains('\r'));
    }

    [Fact]
    public void A_file_without_an_end_of_line_gets_one_and_what_is_written_below_stays()
    {
        var text = ServerBlock.Write("1.2.3.4 a", ["eu-west-1"], false);
        Assert.StartsWith("1.2.3.4 a\r\n# >>> Lantern", text);
        Assert.Equal("1.2.3.4 a\r\n5.6.7.8 b\r\n", ServerBlock.Write(text + "5.6.7.8 b\r\n", null, false));
    }

    [Fact]
    public void The_picked_regions_stay_free_and_the_others_lead_nowhere()
    {
        var text = ServerBlock.Write(Windows, ["eu-west-2", "eu-central-1"], true);
        var state = ServerBlock.Read(text)!;
        Assert.Equal(["eu-west-2", "eu-central-1"], state.Allowed);
        Assert.True(state.Firewall);
        Assert.Contains("\r\n0.0.0.0 gamelift.us-east-1.amazonaws.com\r\n", text);
        Assert.Contains("\r\n0.0.0.0 gamelift-ping.eu-west-3.api.aws\r\n", text);      // not one of the game, blocked all the same
        Assert.DoesNotContain("0.0.0.0 gamelift.eu-west-2.", text);
        Assert.Null(ServerBlock.Read(Windows));
        Assert.Throws<ArgumentException>(() => ServerBlock.Write(Windows, [], true));
        Assert.Equal((15, 30), (ServerBlock.Regions.Length, ServerBlock.Regions.SelectMany(r => r.Hosts).Distinct().Count()));
    }

    [Fact]
    public void Without_its_last_line_only_what_is_Lanterns_is_taken_out()
    {
        var text = ServerBlock.Write(Windows, ["eu-west-2"], true).Replace(ServerBlock.Last + "\r\n", "9.9.9.9 mine\r\n");
        Assert.Equal(["eu-west-2"], ServerBlock.Read(text)!.Allowed);
        Assert.Equal(Windows + "9.9.9.9 mine\r\n", ServerBlock.Write(text, null, false));
    }

    [Theory]
    [InlineData("0.0.0.0  gamelift.us-east-1.amazonaws.com", true)]
    [InlineData("0.0.0.0\tother GameLift-ping.eu-west-1.api.aws # x", true)]
    [InlineData("#        gamelift.us-east-1.amazonaws.com", false)]
    [InlineData("0.0.0.0 example.com", false)]
    public void Another_blocker_is_noticed(string line, bool there)
    {
        Assert.Equal(there, ServerBlock.OthersBlock(Windows + line + "\r\n"));
        Assert.Equal(there, ServerBlock.OthersBlock(ServerBlock.Write(Windows + line + "\r\n", ["eu-west-2"], true)));
    }

    [Fact]
    public void Addresses_are_those_of_the_other_regions_without_doubles()
    {
        static object P(string ip, string region, string service) => new { ip_prefix = ip, region, service };
        var json = JsonSerializer.Serialize(new { prefixes = new[]
        {
            P("52.0.0.0/11", "us-east-1", "AMAZON"), P("52.0.0.0/11", "us-east-1", "EC2"), P("52.1.0.0/16", "us-east-1", "EC2"), P("3.5.140.0/22", "ap-northeast-2", "EC2"),
            P("18.130.0.0/16", "eu-west-2", "EC2"), P("15.0.0.0/8", "GLOBAL", "EC2"), P("13.36.0.0/14", "eu-west-3", "EC2"), P("9.9.9.0/24", "us-east-2", "S3"), P("0.0.0.0/0", "us-east-2", "EC2"),
        } });
        Assert.Equal(["3.5.140.0/22", "13.36.0.0/14", "52.0.0.0/11"], ServerBlock.Ranges(json, ["eu-west-2"]));
    }

    private const string Game = @"D:\SteamLibrary\steamapps\common\Dead by Daylight\DeadByDaylight\Binaries\Win64\DeadByDaylight-Win64-Shipping.exe";

    [Fact]
    public void The_part_with_administrator_rights_takes_only_a_sound_job()
    {
        static string Job(string[]? allowed, string[]? programs, string[]? ranges) => JsonSerializer.Serialize(new ServerJob(allowed!, programs!, ranges!));
        Assert.NotNull(ServerBlock.Checked(Job(["eu-west-2"], [Game], ["3.5.140.0/22"])));
        Assert.NotNull(ServerBlock.Checked(Job(["eu-west-2", "us-east-1"], [], [])));
        string[] bad =
        [
            "", "null", "[]", "{", "{}", Job([], [], []), Job(null, [], []), Job(["mars-1"], [], []), Job(["eu-west-2", "eu-west-2"], [], []), Job(["eu-west-2"], [Game], []), Job(["eu-west-2"], [null!], ["3.5.140.0/22"]),
            Job(["eu-west-2"], [@"C:\Windows\System32\svchost.exe"], ["3.5.140.0/22"]), Job(["eu-west-2"], [@"\\server\x\DeadByDaylight-Win64-Shipping.exe"], ["3.5.140.0/22"]),
            Job(["eu-west-2"], ["DeadByDaylight-Win64-Shipping.exe"], ["3.5.140.0/22"]), Job(["eu-west-2"], [Game.Replace("Win64\\", "a|b\\")], ["3.5.140.0/22"]),
            .. new[] { "0.0.0.0/0", "10.0.0.0/7", "3.5.140.1/22", "3.5.140.0", "*", "LocalSubnet", "3.5.140.0/22,*", "::/0", "3.5.140.0/33", " 3.5.140.0/22", null! }.Select(r => Job(["eu-west-2"], [Game], [r])),
        ];
        Assert.All(bad, b => Assert.Null(ServerBlock.Checked(b)));
    }

    [Fact]
    public void The_game_is_found_in_the_usual_places()
    {
        var root = Directory.CreateTempSubdirectory("lantern-game").FullName;
        try
        {
            string Put(params string[] path) { var f = Path.Combine([root, .. path]); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, ""); return f; }
            var steam = Put("c", "Program Files (x86)", "Steam", "steamapps", "common", "Dead by Daylight", "DeadByDaylight", "Binaries", "Win64", ServerBlock.GamePrograms[0]);
            var other = Put("far", "steamapps", "common", "Dead by Daylight", "DeadByDaylight", "Binaries", "Win64", ServerBlock.GamePrograms[0]);
            var epic = Put("epic", "DeadByDaylight", "DeadByDaylight", "Binaries", "Win64", ServerBlock.GamePrograms[1]);
            var xbox = Put("d", "XboxGames", "Dead by Daylight", "Content", "DeadByDaylight", "Binaries", "WinGDK", ServerBlock.GamePrograms[2]);
            File.WriteAllText(Path.Combine(root, "c", "Program Files (x86)", "Steam", "steamapps", "libraryfolders.vdf"), $"\"libraryfolders\" {{ \"1\" {{ \"path\"\t\t\"{Path.Combine(root, "far")}\" }} }}");
            var lists = Path.Combine(root, "shared", "Epic", "EpicGamesLauncher", "Data", "Manifests");
            Directory.CreateDirectory(lists);
            File.WriteAllText(Path.Combine(lists, "a.item"), JsonSerializer.Serialize(new { InstallLocation = Path.Combine(root, "epic", "DeadByDaylight") }));
            File.WriteAllText(Path.Combine(lists, "b.item"), "broken");
            string[] drives = [Path.Combine(root, "c"), Path.Combine(root, "d")];
            Assert.Equal(new[] { steam, other, epic, xbox }.Order(), GameFolder.Find(drives, Path.Combine(root, "shared")).Order());
            Assert.Equal([steam], GameFolder.In(Path.Combine(root, "c", "Program Files (x86)", "Steam", "steamapps", "common", "Dead by Daylight")));
            Assert.Equal([steam], GameFolder.In(Path.GetDirectoryName(steam)!));
            Assert.Empty(GameFolder.In(Path.Combine(root, "nowhere")));
        }
        finally { Directory.Delete(root, true); }
        Assert.Equal([@"D:\Steam Library"], GameFolder.Libraries("\"path\"\t\t\"D:\\\\Steam Library\""));
    }

    private sealed class Answers(HttpStatusCode code) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Asked.Add(request.RequestUri!); return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("healthy") }); }
    }

    [Fact]
    public async Task The_ping_leaves_out_the_first_answer_and_goes_only_to_known_addresses()
    {
        var good = new Answers(HttpStatusCode.OK);
        using var http = new HttpClient(new GuardedHandler(new NetLog(), good));
        foreach (var r in ServerBlock.Regions) Assert.InRange((await ServerPing.Measure(http, r.Code, default))!.Value, 1, 5000);
        Assert.Equal(45, good.Asked.Count);
        using var bad = new HttpClient(new GuardedHandler(new NetLog(), new Answers(HttpStatusCode.ServiceUnavailable)));
        Assert.Null(await ServerPing.Measure(bad, "eu-west-2", default));
        Assert.Null(await ServerPing.Measure(http, "eu-west-3", default));             // not on the list: refused before it goes out
    }

    [Fact]
    public void Settings_keep_only_regions_that_exist()
    {
        var s = new Settings { ServersAllowed = ["us-east-1", "mars-1", null!, "eu-west-2", "us-east-1"], GamePlace = null! }.Checked();
        Assert.Equal(["eu-west-2", "us-east-1"], s.ServersAllowed);
        Assert.Equal("", s.GamePlace);
        Assert.Empty(new Settings { ServersAllowed = null! }.Checked().ServersAllowed);
    }
}
