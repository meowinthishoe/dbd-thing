using System.Security.Cryptography;
using System.Text;

namespace Lantern;

/// <summary>API keys are stored encrypted by Windows (DPAPI) for this Windows user; the file is useless elsewhere.</summary>
internal static class Vault
{
    private static readonly byte[] Purpose = "Lantern API key"u8.ToArray();

    public static string Lock(string key) =>
        key.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Purpose, DataProtectionScope.CurrentUser));

    public static string Open(string stored)
    {
        if (stored.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Purpose, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }
}
