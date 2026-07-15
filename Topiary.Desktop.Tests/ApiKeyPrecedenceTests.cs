namespace Topiary.Desktop.Tests;

/// <summary>
/// The key the user saves in-app must always beat the OPENAI_API_KEY
/// environment variable — a stale env var silently shadowing a freshly saved
/// key produced 401s that looked like the user's new key was wrong.
/// OpenAIService reads the env var once in its constructor, so these tests set
/// it around construction and restore the original value afterwards.
/// </summary>
[Collection("EnvironmentVariables")]
public class ApiKeyPrecedenceTests
{
    private static OpenAIService CreateWithEnv(string? envKey, string? storedKey)
    {
        var original = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", envKey);
            return new OpenAIService(storedKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", original);
        }
    }

    [Fact]
    public void StoredKey_WinsOverEnvironmentVariable()
    {
        var service = CreateWithEnv(envKey: "sk-stale-env", storedKey: "sk-fresh-stored");

        Assert.True(service.IsAvailable);
        Assert.Equal("stored", service.KeySource);
    }

    [Fact]
    public void EnvironmentVariable_IsFallbackWhenNoStoredKey()
    {
        var service = CreateWithEnv(envKey: "sk-env-only", storedKey: null);

        Assert.True(service.IsAvailable);
        Assert.Equal("environment", service.KeySource);
    }

    [Fact]
    public void NoKeyAnywhere_ReportsNone()
    {
        var service = CreateWithEnv(envKey: null, storedKey: null);

        Assert.False(service.IsAvailable);
        Assert.Equal("none", service.KeySource);
    }

    [Fact]
    public void RemovingStoredKey_FallsBackToEnvironment()
    {
        var service = CreateWithEnv(envKey: "sk-env", storedKey: "sk-stored");

        service.UpdateStoredApiKey(null);

        Assert.True(service.IsAvailable);
        Assert.Equal("environment", service.KeySource);
    }

    [Fact]
    public void SavingKeyAtRuntime_TakesPrecedenceImmediately()
    {
        var service = CreateWithEnv(envKey: "sk-stale-env", storedKey: null);
        Assert.Equal("environment", service.KeySource);

        service.UpdateStoredApiKey("  sk-new-key  ");

        Assert.Equal("stored", service.KeySource);
    }
}

/// <summary>Serializes tests that mutate process environment variables.</summary>
[CollectionDefinition("EnvironmentVariables", DisableParallelization = true)]
public class EnvironmentVariablesCollection;
