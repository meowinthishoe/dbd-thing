using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Lantern.Core;

/// <param name="Hosts">The names the game looks up to find out how far away the servers are.</param>
public sealed record ServerRegion(string Code, string Name, string Part, string[] Hosts);

/// <summary>What the small program with administrator rights is asked to do. It checks all of it again.</summary>
/// <param name="Allowed">Codes of the regions the game may use.</param>
/// <param name="Programs">The game's programs, for the firewall. Empty leaves the firewall alone.</param>
/// <param name="Ranges">Addresses of the other regions, like 3.5.140.0/22.</param>
/// <param name="Relays">Addresses in between, through which a match in another region can run.</param>
public sealed record ServerJob(string[] Allowed, string[] Programs, string[] Ranges, string[]? Relays = null);

/// <param name="Allowed">Regions without a blocked name.</param>
/// <param name="Firewall">The rules were made, too.</param>
public sealed record ServerState(IReadOnlyList<string> Allowed, bool Firewall);

/// <summary>
/// Which regions Dead by Daylight may play in. The game asks a server of each region how far away it is and takes a near
/// one; a region whose names lead nowhere in the hosts file of Windows does not answer and is not taken.
/// This file is also part of Lantern.Servers.exe, the only part of Lantern with administrator rights, so it needs nothing else.
/// </summary>
public static class ServerBlock
{
    public const string First = "# >>> Lantern: servers of Dead by Daylight", Last = "# <<< Lantern";
    private const string Allows = "# allowed: ", FirewallOn = "# firewall: on", FirewallOff = "# firewall: off", Nowhere = "0.0.0.0 ";
    public const string Ports = "7770-7820";
    public const string RulesName = "Lantern servers";

    public static readonly string[] GamePrograms = ["DeadByDaylight-Win64-Shipping.exe", "DeadByDaylight-EGS-Shipping.exe", "DeadByDaylight-WinGDK-Shipping.exe"];

    public static readonly ServerRegion[] Regions =
    [
        Aws("eu-west-2", "London", "Europe"), Aws("eu-west-1", "Ireland", "Europe"), Aws("eu-central-1", "Frankfurt", "Europe"),
        Aws("us-east-1", "N. Virginia", "Americas"), Aws("us-east-2", "Ohio", "Americas"), Aws("us-west-1", "N. California", "Americas"), Aws("us-west-2", "Oregon", "Americas"),
        Aws("ca-central-1", "Canada", "Americas"), Aws("sa-east-1", "São Paulo", "Americas"),
        Aws("ap-northeast-1", "Tokyo", "Asia"), Aws("ap-northeast-2", "Seoul", "Asia"), Aws("ap-south-1", "Mumbai", "Asia"), Aws("ap-southeast-1", "Singapore", "Asia"),
        new("ap-east-1", "Hong Kong", "Asia", ["ec2.ap-east-1.amazonaws.com", "gamelift-ping.ap-east-1.api.aws"]),
        Aws("ap-southeast-2", "Sydney", "Oceania"),
    ];

    /// <summary>The game offers no servers there, but could be sent there once the near ones are blocked. Never shown.</summary>
    private static readonly ServerRegion[] Others =
    [
        .. new[] { "af-south-1", "ap-northeast-3", "eu-north-1", "eu-west-3", "eu-south-1", "me-south-1", "ap-southeast-5", "ap-southeast-7" }.Select(c => Aws(c, c, "")),
        .. new[] { "cn-north-1", "cn-northwest-1" }.Select(c => new ServerRegion(c, c, "", [$"gamelift.{c}.amazonaws.com.cn", $"gamelift-ping.{c}.api.aws"])),
    ];

    private static readonly HashSet<string> Names = new(Regions.Concat(Others).SelectMany(r => r.Hosts), StringComparer.OrdinalIgnoreCase);

    private static ServerRegion Aws(string code, string name, string part) => new(code, name, part, [$"gamelift.{code}.amazonaws.com", $"gamelift-ping.{code}.api.aws"]);

    /// <summary>Only known ones, each once, in the order of the list.</summary>
    public static string[] Known(IEnumerable<string?>? codes)
    {
        var wanted = (codes ?? []).ToHashSet();
        return [.. Regions.Select(r => r.Code).Where(wanted.Contains)];
    }

    private static IEnumerable<ServerRegion> Blocked(IReadOnlyCollection<string> allowed) => Regions.Concat(Others).Where(r => !allowed.Contains(r.Code));

    // ---------------------------------------------------------------- hosts file

    /// <summary>The hosts file with Lantern's part in it, or without it for null. Nothing else in it changes.</summary>
    public static string Write(string hosts, IReadOnlyCollection<string>? allowed, bool firewall)
    {
        var line = hosts.Contains("\r\n") || !hosts.Contains('\n') ? "\r\n" : "\n";
        var (before, _, after) = Split(hosts);
        var rest = before + after;
        if (allowed is null) return rest;
        if (allowed.Count == 0) throw new ArgumentException("no region left to play in");
        if (rest.Length > 0 && !rest.EndsWith('\n')) rest += line;
        string[] part = [First, Allows + string.Join(' ', allowed), firewall ? FirewallOn : FirewallOff, .. Blocked(allowed).SelectMany(r => r.Hosts).Select(h => Nowhere + h), Last];
        return rest + string.Join(line, part) + line;
    }

    /// <returns>Null while nothing is blocked by Lantern.</returns>
    public static ServerState? Read(string hosts)
    {
        if (Split(hosts).Part is not { } part) return null;
        var lines = part.Split('\n').Select(l => l.Trim()).ToList();
        var blocked = lines.SelectMany(BlockedNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new([.. Regions.Where(r => !r.Hosts.Any(blocked.Contains)).Select(r => r.Code)], lines.Contains(FirewallOn));
    }

    /// <summary>The game's servers are also named outside Lantern's part: another program blocks them, or somebody by hand.</summary>
    public static bool OthersBlock(string hosts)
    {
        var (before, _, after) = Split(hosts);
        return (before + after).Split('\n').Any(l => BlockedNames(l).Any());
    }

    private static IEnumerable<string> BlockedNames(string line) =>
        line.Split('#')[0].Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).Skip(1).Where(Names.Contains);

    /// <summary>Without its last line, only what is certainly Lantern's counts: whatever somebody wrote below it stays.</summary>
    private static (string Before, string? Part, string After) Split(string hosts)
    {
        var lines = hosts.Split('\n');                          // each but the last had an end of line
        var from = Array.FindIndex(lines, l => l.Trim() == First);
        if (from < 0) return (hosts, null, "");
        var to = Array.FindIndex(lines, from, l => l.Trim() == Last);
        if (to < 0)
            for (to = from; to + 1 < lines.Length && IsOurs(lines[to + 1].Trim());) to++;
        var after = to + 1 < lines.Length ? string.Join('\n', lines[(to + 1)..]) : "";
        return (string.Concat(lines[..from].Select(l => l + "\n")), string.Join('\n', lines[from..(to + 1)]), after);

        static bool IsOurs(string line) => line.StartsWith(Allows, StringComparison.Ordinal) || line is FirewallOn or FirewallOff
            || line.StartsWith(Nowhere, StringComparison.Ordinal) && Names.Contains(line[Nowhere.Length..]);
    }

    // ---------------------------------------------------------------- addresses, for the firewall

    /// <summary>From Amazon's own list: the addresses of the regions that are not allowed, without those inside another one.</summary>
    public static string[] Ranges(string json, IReadOnlyCollection<string> allowed)
    {
        var codes = Blocked(allowed).Select(r => r.Code).ToHashSet();
        using var all = JsonDocument.Parse(json);
        var found = new List<(uint From, int Bits)>();
        foreach (var p in all.RootElement.GetProperty("prefixes").EnumerateArray())
            if (p.GetProperty("service").GetString() == "EC2" && codes.Contains(p.GetProperty("region").GetString() ?? "") && Range(p.GetProperty("ip_prefix").GetString()) is { } r) found.Add(r);
        found.Sort();
        var kept = new List<(uint From, int Bits)>();
        foreach (var r in found)
            if (kept.Count == 0 || (r.From & Mask(kept[^1].Bits)) != kept[^1].From) kept.Add(r);
        return [.. kept.Select(r => $"{new IPAddress([(byte)(r.From >> 24), (byte)(r.From >> 16), (byte)(r.From >> 8), (byte)r.From])}/{r.Bits}")];
    }

    private static uint Mask(int bits) => uint.MaxValue << (32 - bits);

    /// <summary>Null for anything but a plain range, and for one so large that it cannot be a region.</summary>
    private static (uint From, int Bits)? Range(string? text)
    {
        var parts = (text ?? "").Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var bits) || bits is < 8 or > 32) return null;
        var numbers = parts[0].Split('.');
        if (numbers.Length != 4) return null;
        var from = 0u;
        foreach (var n in numbers)
        {
            if (!byte.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var b)) return null;
            from = from << 8 | b;
        }
        return (from & Mask(bits)) == from ? (from, bits) : null;
    }

    // ---------------------------------------------------------------- the job

    /// <summary>
    /// Whatever wrote the file: regions from the list, programs of the game, and plain addresses. Anything else is no job.
    /// </summary>
    public static ServerJob? Checked(string json)
    {
        ServerJob? job;
        try { job = JsonSerializer.Deserialize<ServerJob>(json); }
        catch (JsonException) { return null; }
        if (job is not { Allowed: { Length: > 0 } allowed, Programs: { Length: <= 10 } programs, Ranges: { Length: <= 20000 } ranges }) return null;
        if (Known(allowed).Length != allowed.Length) return null;
        if (programs.Any(p => p is null || !IsGame(p)) || ranges.Any(r => Range(r) is null)) return null;
        if (job.Relays is { } relays && (relays.Length is 0 or > 2000 || relays.Any(r => Range(r) is null))) return null;
        return programs.Length > 0 && ranges.Length == 0 ? null : job;      // no addresses would mean all of them
    }

    /// <summary>A full path to one of the game's programs. The firewall keeps its rules as text with | in between.</summary>
    public static bool IsGame(string path) =>
        path.Length is > 3 and < 260 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path.Contains('|') && !path.Contains("..", StringComparison.Ordinal)
        && GamePrograms.Contains(path[(path.LastIndexOf('\\') + 1)..], StringComparer.OrdinalIgnoreCase);
}
