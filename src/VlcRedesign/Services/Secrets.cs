using System.Security.Cryptography;
using System.Text;

namespace VlcRedesign.Services;

/// <summary>
/// Keeps links that carry a login unreadable in the settings file: encrypted for this Windows account. The Linux and
/// macOS build has a class of the same name with a key file of its own.
/// </summary>
internal static class Secrets
{
    public static string Protect(string text) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    public static string? Reveal(string secret)
    {
        if (secret.Length == 0) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}
