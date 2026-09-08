using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Topiary.Desktop;

/// <summary>
/// Encrypts and decrypts a secret at rest. Abstracted so the storage logic can be
/// tested on machines and CI images where DPAPI has no usable user profile.
/// </summary>
public interface ISecretProtector
{
    bool IsAvailable { get; }
    string Protect(string plaintext);
    string? Unprotect(string ciphertext);
}

/// <summary>
/// Windows DPAPI, current-user scope: only the same Windows account on the same
/// machine can decrypt. The entropy is not a secret — it just stops other
/// DPAPI-using apps from reading our blob.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Topiary.OpenAIKey.v1");

    public bool IsAvailable
    {
        get
        {
            try
            {
                ProtectedData.Protect(new byte[] { 1 }, Entropy, DataProtectionScope.CurrentUser);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public string Protect(string plaintext) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), Entropy, DataProtectionScope.CurrentUser));

    public string? Unprotect(string ciphertext)
    {
        var plaintext = Encoding.UTF8.GetString(
            ProtectedData.Unprotect(Convert.FromBase64String(ciphertext), Entropy, DataProtectionScope.CurrentUser));
        return string.IsNullOrWhiteSpace(plaintext) ? null : plaintext;
    }
}

/// <summary>
/// Persists user settings in %APPDATA%\Topiary\settings.json: the OpenAI API key
/// (encrypted, never plaintext) and whether the user has agreed to send scan
/// summaries to OpenAI. Consent defaults to off and is only ever changed by an
/// explicit user action.
/// </summary>
public sealed class SettingsService
{
    private readonly string _settingsDir;
    private readonly string _settingsPath;
    private readonly ISecretProtector _protector;

    /// <param name="settingsDirectory">Override for tests; defaults to %APPDATA%\Topiary.</param>
    /// <param name="protector">Override for tests; defaults to Windows DPAPI.</param>
    public SettingsService(string? settingsDirectory = null, ISecretProtector? protector = null)
    {
        _settingsDir = settingsDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Topiary");
        _settingsPath = Path.Combine(_settingsDir, "settings.json");
        _protector = protector ?? new DpapiSecretProtector();
    }

    public string SettingsPath => _settingsPath;

    /// <summary>Returns the stored API key, or null if absent or undecryptable.</summary>
    public string? LoadApiKey()
    {
        var settings = Read();
        if (string.IsNullOrEmpty(settings.OpenAIKeyProtected))
            return null;

        try
        {
            return _protector.Unprotect(settings.OpenAIKeyProtected);
        }
        catch (Exception ex)
        {
            // Corrupt file, copied from another machine/user, tampered blob, ...
            // Treat as "no key saved" - the UI will simply ask for it again.
            Diagnostics.Log.Warn("Stored API key could not be decrypted; treating as absent.", ex);
            return null;
        }
    }

    /// <summary>Stores the API key encrypted, or removes it when null/blank.</summary>
    public void SaveApiKey(string? apiKey)
    {
        var settings = Read();
        settings.OpenAIKeyProtected = string.IsNullOrWhiteSpace(apiKey)
            ? null
            : _protector.Protect(apiKey.Trim());
        Write(settings);
    }

    /// <summary>
    /// Whether the user has agreed to send scan summaries to OpenAI. Off until the
    /// user turns it on, and nothing is transmitted while it is off.
    /// </summary>
    public bool LoadAIConsent() => Read().AIConsent;

    public void SaveAIConsent(bool enabled)
    {
        var settings = Read();
        settings.AIConsent = enabled;
        Write(settings);
    }

    private PersistedSettings Read()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new PersistedSettings();
            return JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(_settingsPath))
                   ?? new PersistedSettings();
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Warn($"Settings file at {_settingsPath} is unreadable; starting from defaults.", ex);
            return new PersistedSettings();
        }
    }

    private void Write(PersistedSettings settings)
    {
        Directory.CreateDirectory(_settingsDir);
        File.WriteAllText(
            _settingsPath,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class PersistedSettings
    {
        public string? OpenAIKeyProtected { get; set; }
        public bool AIConsent { get; set; }
    }
}
