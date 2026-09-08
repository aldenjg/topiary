using System.IO;
using System.Text;

namespace Topiary.Desktop.Tests;

/// <summary>
/// Storage behaviour is tested against an injected protector so the suite is
/// green on any machine, including CI images whose service account has no usable
/// DPAPI user profile. The real DPAPI round-trip is verified separately and
/// reports as skipped where the platform cannot provide it, rather than failing.
/// </summary>
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"topiary-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private SettingsService Create() => new(_tempDir, new ReversibleTestProtector());

    [Fact]
    public void SaveThenLoad_RoundtripsKey()
    {
        var service = Create();
        service.SaveApiKey("sk-test-roundtrip-12345");

        Assert.Equal("sk-test-roundtrip-12345", service.LoadApiKey());
    }

    [Fact]
    public void SaveApiKey_TrimsWhitespace()
    {
        var service = Create();
        service.SaveApiKey("  sk-padded  ");

        Assert.Equal("sk-padded", service.LoadApiKey());
    }

    [Fact]
    public void SavedKey_IsNotStoredInPlaintext()
    {
        const string key = "sk-super-secret-value";
        Create().SaveApiKey(key);

        var raw = File.ReadAllText(Path.Combine(_tempDir, "settings.json"));
        Assert.DoesNotContain(key, raw);
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_WhenNothingSaved()
    {
        Assert.Null(Create().LoadApiKey());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SaveApiKey_WithBlank_ClearsStoredKey(string? blank)
    {
        var service = Create();
        service.SaveApiKey("sk-will-be-cleared");
        service.SaveApiKey(blank);

        Assert.Null(service.LoadApiKey());
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_OnCorruptFile()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{ not valid json !!");

        Assert.Null(Create().LoadApiKey());
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_WhenTheCiphertextCannotBeDecrypted()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(
            Path.Combine(_tempDir, "settings.json"),
            """{ "OpenAIKeyProtected": "!!!not-decryptable!!!" }""");

        // A blob from another machine or account must degrade to "no key saved",
        // not take the app down on startup.
        Assert.Null(Create().LoadApiKey());
    }

    // ------------------------------------------------------------------
    // AI consent
    // ------------------------------------------------------------------

    [Fact]
    public void AIConsent_IsOffUntilTheUserTurnsItOn()
    {
        Assert.False(Create().LoadAIConsent());
    }

    [Fact]
    public void AIConsent_RoundtripsAndCanBeWithdrawn()
    {
        var service = Create();

        service.SaveAIConsent(true);
        Assert.True(new SettingsService(_tempDir, new ReversibleTestProtector()).LoadAIConsent());

        service.SaveAIConsent(false);
        Assert.False(new SettingsService(_tempDir, new ReversibleTestProtector()).LoadAIConsent());
    }

    [Fact]
    public void AIConsent_SurvivesAnApiKeyChange()
    {
        var service = Create();
        service.SaveAIConsent(true);
        service.SaveApiKey("sk-new-key");

        Assert.True(service.LoadAIConsent());
        Assert.Equal("sk-new-key", service.LoadApiKey());
    }

    [Fact]
    public void ApiKey_SurvivesAConsentChange()
    {
        var service = Create();
        service.SaveApiKey("sk-keep-me");
        service.SaveAIConsent(true);

        Assert.Equal("sk-keep-me", service.LoadApiKey());
    }

    [Fact]
    public void AIConsent_IsOffWhenTheSettingsFileIsUnreadable()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{{{ broken");

        // Failing closed matters here: a corrupt file must never be read as consent.
        Assert.False(Create().LoadAIConsent());
    }

    // ------------------------------------------------------------------
    // The real thing
    // ------------------------------------------------------------------

    [SkippableFact]
    public void DpapiProtector_RoundtripsOnThisMachine()
    {
        var protector = new DpapiSecretProtector();
        Skip.IfNot(protector.IsAvailable, "DPAPI is not usable for the current user profile.");

        var ciphertext = protector.Protect("sk-dpapi-roundtrip");

        Assert.DoesNotContain("sk-dpapi-roundtrip", ciphertext);
        Assert.Equal("sk-dpapi-roundtrip", protector.Unprotect(ciphertext));
    }

    [SkippableFact]
    public void DpapiProtector_IsTheDefaultForRealSettings()
    {
        Skip.IfNot(new DpapiSecretProtector().IsAvailable, "DPAPI is not usable for the current user profile.");

        var service = new SettingsService(_tempDir);
        service.SaveApiKey("sk-real-dpapi");

        Assert.Equal("sk-real-dpapi", service.LoadApiKey());
        Assert.DoesNotContain("sk-real-dpapi", File.ReadAllText(Path.Combine(_tempDir, "settings.json")));
    }

    /// <summary>
    /// Deliberately reversible, not encryption: it exercises the storage paths
    /// (encode on save, decode on load, fail on garbage) without depending on the
    /// host's credential store.
    /// </summary>
    private sealed class ReversibleTestProtector : ISecretProtector
    {
        public bool IsAvailable => true;

        public string Protect(string plaintext) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public string? Unprotect(string ciphertext)
        {
            var plaintext = Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext));
            return string.IsNullOrWhiteSpace(plaintext) ? null : plaintext;
        }
    }
}
