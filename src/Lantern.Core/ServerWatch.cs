using System.Net;
using System.Text.Json;

namespace Lantern.Core;

/// <param name="Code">The region; null when the address is not one of Amazon's, or of a relay nobody knows the place of.</param>
/// <param name="Relay">The match runs through a relay, so the region is an estimate.</param>
public sealed record ServerSeen(IPAddress Address, int Port, string? Code, bool Relay);

/// <summary>Finds out which region the game plays in, from the addresses it talks to in the last few seconds.</summary>
/// <param name="json">Amazon's own list of its addresses.</param>
public sealed class ServerWatch(string json)
{
    public const int Pings = 7770;                              // here the game only asks how far away a region is
    private const int Lines = 5, Fewest = 25;                   // seconds looked back on, and packets in them; a match has hundreds
    private const string Everywhere = "GLOBAL";
    private readonly Dictionary<IPAddress, string?> _known = [];
    private readonly Queue<Remote[]> _last = new();
    private readonly List<(IPNetwork Range, string Code)> _ranges = Read(json);

    private static List<(IPNetwork, string)> Read(string json)
    {
        using var all = JsonDocument.Parse(json);
        var found = new List<(IPNetwork, string)>();
        foreach (var (list, field) in new[] { ("prefixes", "ip_prefix"), ("ipv6_prefixes", "ipv6_prefix") })
            if (all.RootElement.TryGetProperty(list, out var entries))
                foreach (var p in entries.EnumerateArray())
                    if (p.GetProperty("service").GetString() == "EC2" && IPNetwork.TryParse(p.GetProperty(field).GetString(), out var range)) found.Add((range, p.GetProperty("region").GetString() ?? ""));
        return found;
    }

    /// <summary>The region Amazon says, "GLOBAL" for a relay, null for an address that is not from there.</summary>
    private string? Place(IPAddress address)
    {
        if (_known.TryGetValue(address, out var code)) return code;
        if (_known.Count > 5000) _known.Clear();
        return _known[address] = _ranges.Where(r => r.Range.BaseAddress.AddressFamily == address.AddressFamily && r.Range.Contains(address)).OrderByDescending(r => r.Range.PrefixLength).Select(r => r.Code).FirstOrDefault();
    }

    public void Forget() => _last.Clear();

    /// <summary>What went on in the last second. Null while the game is not in a match.</summary>
    public ServerSeen? Tell(Remote[] second)
    {
        _last.Enqueue(second);
        if (_last.Count > Lines) _last.Dequeue();
        var most = _last.SelectMany(s => s).GroupBy(r => (r.Address, r.Port)).Select(g => (g.Key.Address, g.Key.Port, Packets: g.Sum(r => (long)r.Packets)))
            .Where(r => r.Packets >= Fewest && !(r.Port == Pings && Place(r.Address) is not (null or Everywhere))).OrderByDescending(r => r.Packets).FirstOrDefault();
        if (most.Address is null) return null;
        var code = Place(most.Address);
        var relay = Relays.All.FirstOrDefault(r => IPNetwork.Parse(r.Range).Contains(most.Address)).Code;
        return code == Everywhere || relay is not null ? new(most.Address, most.Port, relay, true) : new(most.Address, most.Port, code, false);
    }

    /// <param name="allowed">Null while nothing is blocked.</param>
    public static string Say(ServerSeen? seen, IReadOnlyCollection<string>? allowed)
    {
        if (seen is null) return "Not in a match";
        var name = ServerBlock.Regions.FirstOrDefault(r => r.Code == seen.Code)?.Name ?? seen.Code;
        if (name is null) return seen.Relay ? "Behind a relay of Amazon; nobody knows where" : "Not a server of Amazon. A VPN or another program may be in between";
        return (seen.Relay ? $"Probably {name}, behind a relay" : name) + (Blocked(seen, allowed) ? ", although you blocked it" : "");
    }

    public static bool Blocked(ServerSeen? seen, IReadOnlyCollection<string>? allowed) => seen?.Code is { } code && allowed is not null && !allowed.Contains(code);
}
