using System.Buffers.Binary;
using System.Globalization;
using System.Net;

namespace Lantern.Core;

/// <summary>An address the game talks to, and how many packets went there or came from there.</summary>
public readonly record struct Remote(IPAddress Address, int Port, int Packets);

/// <summary>
/// What Windows tells about network packets: which program, how large, from where and to where. Never what is in them.
/// This file is also part of Lantern.Servers.exe, so it needs nothing else.
/// </summary>
public static class ServerTraffic
{
    public const string PipeStart = "lantern-";
    public const int Most = 40;                                 // addresses told at once
    private const int Sent4 = 42, Got4 = 43, Sent6 = 58, Got6 = 59;     // numbers Windows gives to such events

    /// <summary>The line between Lantern and the small program: its name has 32 random signs.</summary>
    public static bool IsPipe(string name) => name.Length == PipeStart.Length + 32 && name.StartsWith(PipeStart, StringComparison.Ordinal) && name.Skip(PipeStart.Length).All(char.IsAsciiHexDigitLower);

    /// <returns>The address on the other side, or null for another kind of event, another program, or nothing of interest.</returns>
    public static (IPAddress Address, int Port)? Read(int id, ReadOnlySpan<byte> data, uint program)
    {
        var size = id is Sent4 or Got4 ? 4 : id is Sent6 or Got6 ? 16 : 0;
        if (size == 0 || data.Length < 12 + 2 * size || program == 0 || BinaryPrimitives.ReadUInt32LittleEndian(data) != program) return null;
        // program, size, to address, from address, to port, from port
        var from = id is Got4 or Got6;
        var address = new IPAddress(data.Slice(from ? 8 + size : 8, size));
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var port = BinaryPrimitives.ReadUInt16BigEndian(data[(8 + 2 * size + (from ? 2 : 0))..]);
        return IsPublic(address) && port is not (0 or 53 or 80 or 123 or 443 or 1900 or 3478 or 3479 or 5353) ? (address, port) : null;
    }

    private static bool IsPublic(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (b.Length == 16) return (b[0] & 0xE0) == 0x20;
        return b[0] is not (0 or 10 or 127 or >= 224) && !(b[0] == 100 && b[1] is >= 64 and < 128) && !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and < 32) && !(b[0] == 192 && b[1] == 168);
    }

    /// <summary>One line, like "3.120.4.5 7777 312;3.121.0.1 7770 4".</summary>
    public static string Write(IEnumerable<Remote> remotes) =>
        string.Join(';', remotes.OrderByDescending(r => r.Packets).Take(Most).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Address} {r.Port} {r.Packets}")));

    public static Remote[] Parse(string line) =>
        [.. line.Split(';', Most + 1).Take(Most).Select(p => p.Split(' ')).Where(p => p.Length == 3).Select(p =>
            IPAddress.TryParse(p[0], out var a) && ushort.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? new Remote(a, port, n) : default).Where(r => r.Address is not null)];
}
