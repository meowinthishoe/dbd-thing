using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lantern.Core;

/// <summary>
/// The invite code is the lobby's only secret. The name of the relay channel and the key for the messages are both
/// derived from it, so the relay can neither read a message nor work out the code.
/// </summary>
public sealed partial class Invite
{
    private const string Letters = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";       // no I L O U: easy to read out loud
    private const int Length = 16;                                           // 80 random bits
    private readonly byte[] _key;
    private readonly byte[] _channel;

    public string Code { get; }
    public string Channel { get; }

    private Invite(string code)
    {
        Code = code;
        var secret = Encoding.ASCII.GetBytes(code.Replace("-", "", StringComparison.Ordinal));
        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, info: "lantern lobby 1 key"u8.ToArray());
        Channel = "lantern-" + Convert.ToHexStringLower(HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 20, info: "lantern lobby 1 channel"u8.ToArray()));
        _channel = Encoding.ASCII.GetBytes(Channel);
    }

    public static Invite Create() => new(Group(string.Concat(RandomNumberGenerator.GetItems<char>(Letters, Length))));

    /// <summary>Finds the code in whatever was pasted, for example a whole chat message.</summary>
    public static Invite? Parse(string text)
    {
        // four ordinary words of four letters look like a code, too: one with dashes is meant first, then the last one
        text = text.ToUpperInvariant();
        var found = new List<(string Code, bool Dashes)>();
        for (var m = Pattern().Match(text); m.Success; m = Pattern().Match(text, m.Index + 1))
        {
            var code = new string([.. m.Value.Where(char.IsAsciiLetterOrDigit).Select(c => c switch { 'O' => '0', 'I' or 'L' => '1', _ => c })]);
            if (code.All(Letters.Contains)) found.Add((code, m.Groups[1].Value == "-"));
        }
        if (found.Count == 0) return null;
        return new Invite(Group(found.Find(f => f.Dashes).Code ?? found[^1].Code));
    }

    private static string Group(string s) => $"{s[..4]}-{s[4..8]}-{s[8..12]}-{s[12..]}";

    public string Seal(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        var box = new byte[12 + plain.Length + 16];
        RandomNumberGenerator.Fill(box.AsSpan(0, 12));
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(box.AsSpan(0, 12), plain, box.AsSpan(12, plain.Length), box.AsSpan(12 + plain.Length), _channel);
        return Convert.ToBase64String(box);
    }

    /// <summary>null for anything that was not sealed with this code.</summary>
    public string? Open(string sealedText)
    {
        try
        {
            var box = Convert.FromBase64String(sealedText);
            if (box.Length < 28) return null;
            var plain = new byte[box.Length - 28];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(box.AsSpan(0, 12), box.AsSpan(12, plain.Length), box.AsSpan(12 + plain.Length), plain, _channel);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return null; }
    }

    [GeneratedRegex(@"(?<![0-9A-Z])[0-9A-Z]{4}([- ]?)[0-9A-Z]{4}\1[0-9A-Z]{4}\1[0-9A-Z]{4}(?![0-9A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
