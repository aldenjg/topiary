using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Topiary.Desktop;

/// <summary>
/// Persists user settings in %APPDATA%\Topiary\settings.json. The OpenAI API
/// key is encrypted with Windows DPAPI (current-user scope) before it touches
/// disk, so it can only be decrypted by the same Windows account on the same
/// machine - no plaintext secrets in the profile, nothing for an installer to
/// handle.
/// </summary>
public sealed class SettingsService
{
    private readonly string _settingsDir;
    private readonly string _settingsPath;

    // Not a secret: DPAPI's protection comes from the user's Windows credentials.
    // The entropy just prevents other DPAPI-using apps from decrypting our blob.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Topiary.OpenAIKey.v1");

    /// <param name="settingsDirectory">Override for tests; defaults to %APPDATA%\Topiary.</param>
    public SettingsService(string? settingsDirectory = null)
    {
        _settingsDir = settingsDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Topiary");
        _settingsPath = Path.Combine(_settingsDir, "settings.json");
    }

    /// <summary>Returns the stored API key, or null if absent or undecryptable.</summary>
    public string? LoadApiKey()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return null;

            var settings = JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(_settingsPath));
            if (string.IsNullOrEmpty(settings?.OpenAIKeyProtected)) return null;

            var decrypted = ProtectedData.Unprotect(
                Convert.FromBase64String(settings.OpenAIKeyProtected),
                Entropy,
                DataProtectionScope.CurrentUser);
            var key = Encoding.UTF8.GetString(decrypted);
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }
        catch (Exception ex)
        {
            // Corrupt file, copied from another machine/user, tampered blob, ...
            // Treat as "no key saved" - the UI will simply ask for it again.
            System.Diagnostics.Debug.WriteLine($"Failed to load API key: {ex.Message}");
            return null;
        }
    }

    /// <summary>Stores the API key encrypted, or removes it when null/blank.</summary>
    public void SaveApiKey(string? apiKey)
    {
        Directory.CreateDirectory(_settingsDir);

        string? protectedKey = null;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(apiKey.Trim()),
                Entropy,
                DataProtectionScope.CurrentUser);
            protectedKey = Convert.ToBase64String(encrypted);
        }

        var json = JsonSerializer.Serialize(
            new PersistedSettings { OpenAIKeyProtected = protectedKey },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_settingsPath, json);
    }

    private sealed class PersistedSettings
    {
        public string? OpenAIKeyProtected { get; set; }
    }
}
