using System.Security.Cryptography;
using System.Text;
using Ember.Core;

namespace Ember.Features.Ai;

/// <summary>
/// The Anthropic API key, encrypted with DPAPI for the current Windows user before it touches disk.
/// The plaintext is only materialized to set the request header and is never logged or sent to a page.
/// </summary>
public static class ApiKeyStore
{
    private static readonly byte[] Entropy = "Ember.Ai.ApiKey.v1"u8.ToArray();

    public static event EventHandler? Changed;

    public static bool HasKey(EmberSettings settings) => Read(settings) != null;

    public static void Save(EmberSettings settings, string key)
    {
        var plain = Encoding.UTF8.GetBytes(key.Trim());
        try
        {
            settings.AiKeyProtected = plain.Length == 0
                ? ""
                : Convert.ToBase64String(ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
        settings.Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Clear(EmberSettings settings) => Save(settings, "");

    public static string? Read(EmberSettings settings)
    {
        if (settings.AiKeyProtected.Length == 0) return null;
        try
        {
            var plain = ProtectedData.Unprotect(Convert.FromBase64String(settings.AiKeyProtected), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // copied from another account or damaged: ask for it again
        }
    }
}
