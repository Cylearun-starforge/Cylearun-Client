using System.Security.Cryptography;
using System.Text;

namespace Cylearun.Core.Security;

/// <summary>
/// Encrypts per-user local secrets (account tokens, saved room passwords, API keys)
/// using Windows DPAPI (CurrentUser scope), natively supported on Windows 7 SP1 through Windows 11.
/// </summary>
public static class LocalSecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Cylearun.Client.LocalSecret.v1");

    public static string ProtectToBase64(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        var raw = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var protectedBytes = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(protectedBytes);
        }

        return "plain:" + Convert.ToBase64String(raw);
    }

    public static string UnprotectFromBase64(string cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText))
            return string.Empty;

        if (cipherText.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("DPAPI secrets can only be decrypted on Windows.");

            var protectedBytes = Convert.FromBase64String(cipherText["dpapi:".Length..]);
            var raw = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }

        if (cipherText.StartsWith("plain:", StringComparison.Ordinal))
        {
            var raw = Convert.FromBase64String(cipherText["plain:".Length..]);
            return Encoding.UTF8.GetString(raw);
        }

        throw new FormatException("Unknown protected secret format prefix.");
    }
}
