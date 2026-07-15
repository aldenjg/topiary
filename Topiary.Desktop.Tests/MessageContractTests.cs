using System.Text.Json;

namespace Topiary.Desktop.Tests;

/// <summary>
/// The React UI and the WPF host communicate through these JSON contracts;
/// a drift in the type discriminator or property casing breaks the bridge
/// silently, so pin the wire format down.
/// </summary>
public class MessageContractTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    [Fact]
    public void StartScan_DeserializesFromWebPayload()
    {
        const string json = """{ "type": "StartScan", "path": "C:\\", "excludes": ["node_modules"] }""";

        var message = JsonSerializer.Deserialize<FromWebMessage>(json, Options);

        var start = Assert.IsType<StartScanMessage>(message);
        Assert.Equal("C:\\", start.path);
        Assert.Equal(new[] { "node_modules" }, start.excludes);
    }

    [Fact]
    public void SetApiKey_DeserializesFromWebPayload()
    {
        const string json = """{ "type": "SetApiKey", "apiKey": "sk-abc" }""";

        var message = JsonSerializer.Deserialize<FromWebMessage>(json, Options);

        var setKey = Assert.IsType<SetApiKeyMessage>(message);
        Assert.Equal("sk-abc", setKey.apiKey);
    }

    [Fact]
    public void GetApiKeyStatus_DeserializesFromWebPayload()
    {
        const string json = """{ "type": "GetApiKeyStatus" }""";

        var message = JsonSerializer.Deserialize<FromWebMessage>(json, Options);

        Assert.IsType<GetApiKeyStatusMessage>(message);
    }

    [Fact]
    public void BrowseForFolder_DeserializesFromWebPayload()
    {
        const string json = """{ "type": "BrowseForFolder" }""";

        var message = JsonSerializer.Deserialize<FromWebMessage>(json, Options);

        Assert.IsType<BrowseForFolderMessage>(message);
    }

    [Fact]
    public void FolderPicked_SerializesWithDiscriminatorAndNullablePath()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(new FolderPickedMessage(@"D:\Games"), Options);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal("FolderPicked", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(@"D:\Games", doc.RootElement.GetProperty("path").GetString());
        }

        var cancelled = JsonSerializer.Serialize<ToWebMessage>(new FolderPickedMessage(null), Options);
        using (var doc = JsonDocument.Parse(cancelled))
        {
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("path").ValueKind);
        }
    }

    [Fact]
    public void UnknownType_ThrowsInsteadOfSilentlyMisrouting()
    {
        const string json = """{ "type": "NotARealMessage" }""";
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<FromWebMessage>(json, Options));
    }

    [Fact]
    public void AIInsights_SerializesWithDiscriminatorAndCamelCase()
    {
        var message = new AIInsightsMessage(
            "ok",
            new[] { new AIInsightDto("Title", "Desc", "cache", 1.5, "high", "Do it.", @"C:\Temp") },
            null);

        var json = JsonSerializer.Serialize<ToWebMessage>(message, Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("AIInsights", root.GetProperty("type").GetString());
        Assert.Equal("ok", root.GetProperty("status").GetString());

        var insight = root.GetProperty("insights")[0];
        Assert.Equal("Title", insight.GetProperty("title").GetString());
        Assert.Equal(1.5, insight.GetProperty("potentialSavingsGB").GetDouble());
        Assert.Equal(@"C:\Temp", insight.GetProperty("path").GetString());
    }

    [Fact]
    public void ApiKeyStatus_SerializesWithDiscriminatorAndSource()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(new ApiKeyStatusMessage(true, "stored"), Options);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("ApiKeyStatus", doc.RootElement.GetProperty("type").GetString());
        Assert.True(doc.RootElement.GetProperty("hasKey").GetBoolean());
        Assert.Equal("stored", doc.RootElement.GetProperty("source").GetString());
    }

    [Fact]
    public void ScanProgress_SerializesNumbersUnquoted()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(
            new ScanProgressMessage(1000, 200, 3000, 125.5), Options);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1000, doc.RootElement.GetProperty("filesScanned").GetInt64());
        Assert.Equal(125.5, doc.RootElement.GetProperty("filesPerSec").GetDouble());
    }
}
