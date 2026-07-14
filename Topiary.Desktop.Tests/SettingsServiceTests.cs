using System.IO;

namespace Topiary.Desktop.Tests;

/// <summary>
/// Exercises the DPAPI-backed key storage against a temp directory. DPAPI
/// current-user scope works in test processes, so the roundtrip is real.
/// </summary>
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"topiary-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void SaveThenLoad_RoundtripsKey()
    {
        var service = new SettingsService(_tempDir);
        service.SaveApiKey("sk-test-roundtrip-12345");

        Assert.Equal("sk-test-roundtrip-12345", service.LoadApiKey());
    }

    [Fact]
    public void SaveApiKey_TrimsWhitespace()
    {
        var service = new SettingsService(_tempDir);
        service.SaveApiKey("  sk-padded  ");

        Assert.Equal("sk-padded", service.LoadApiKey());
    }

    [Fact]
    public void SavedKey_IsNotStoredInPlaintext()
    {
        const string key = "sk-super-secret-value";
        new SettingsService(_tempDir).SaveApiKey(key);

        var raw = File.ReadAllText(Path.Combine(_tempDir, "settings.json"));
        Assert.DoesNotContain(key, raw);
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_WhenNothingSaved()
    {
        Assert.Null(new SettingsService(_tempDir).LoadApiKey());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SaveApiKey_WithBlank_ClearsStoredKey(string? blank)
    {
        var service = new SettingsService(_tempDir);
        service.SaveApiKey("sk-will-be-cleared");
        service.SaveApiKey(blank);

        Assert.Null(service.LoadApiKey());
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_OnCorruptFile()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{ not valid json !!");

        Assert.Null(new SettingsService(_tempDir).LoadApiKey());
    }

    [Fact]
    public void LoadApiKey_ReturnsNull_OnTamperedCiphertext()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(
            Path.Combine(_tempDir, "settings.json"),
            """{ "OpenAIKeyProtected": "bm90LXJlYWwtZHBhcGktZGF0YQ==" }""");

        Assert.Null(new SettingsService(_tempDir).LoadApiKey());
    }
}
