using System.Text.Json;
using Topiary.Engine;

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
    public void StartScan_IgnoresAnEngineNameFromAnOlderFrontEnd()
    {
        // The UI used to choose the engine and send mode: "fast". A stale bundle
        // left in the WebView cache must still be able to start a scan - and must
        // not get its way either, because the host decides now.
        const string json = """{ "type": "StartScan", "path": "C:\\", "excludes": [], "mode": "fast" }""";

        var start = Assert.IsType<StartScanMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal("C:\\", start.path);
    }

    [Fact]
    public void ConfirmRecycle_CannotNameAPath()
    {
        // The page confirms something the host already checked. A path smuggled into
        // the confirmation has nowhere to land.
        const string json = """{ "type": "ConfirmRecycle", "requestId": "r1", "path": "C:\\Windows" }""";

        var confirm = Assert.IsType<ConfirmRecycleMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal("r1", confirm.requestId);
        Assert.Single(typeof(ConfirmRecycleMessage).GetConstructors()[0].GetParameters());
    }

    [Fact]
    public void RecyclePrepared_CarriesWhatTheConfirmationShows()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(
            new RecyclePreparedMessage("r1", @"C:\a", true, 10, 4096, 3, null, null), Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("RecyclePrepared", root.GetProperty("type").GetString());
        Assert.True(root.GetProperty("isDirectory").GetBoolean());
        Assert.Equal(4096, root.GetProperty("allocatedBytes").GetInt64());
        Assert.Equal(3, root.GetProperty("fileCount").GetInt64());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("refusal").ValueKind);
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
        var message = JsonSerializer.Deserialize<FromWebMessage>("""{ "type": "GetApiKeyStatus" }""", Options);

        Assert.IsType<GetApiKeyStatusMessage>(message);
    }

    [Fact]
    public void BrowseForFolder_DeserializesFromWebPayload()
    {
        var message = JsonSerializer.Deserialize<FromWebMessage>("""{ "type": "BrowseForFolder" }""", Options);

        Assert.IsType<BrowseForFolderMessage>(message);
    }

    [Fact]
    public void DrillDown_CarriesTheScanItBelongsTo()
    {
        const string json = """{ "type": "DrillDown", "path": "C:\\Windows", "scanId": "abc123" }""";

        var drill = Assert.IsType<DrillDownMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal(@"C:\Windows", drill.path);
        Assert.Equal("abc123", drill.scanId);
    }

    [Fact]
    public void GenerateAIInsights_CarriesScanAndRequestIds()
    {
        const string json = """{ "type": "GenerateAIInsights", "scanId": "scan-1", "requestId": "req-9" }""";

        var generate = Assert.IsType<GenerateAIInsightsMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal("scan-1", generate.scanId);
        Assert.Equal("req-9", generate.requestId);
    }

    [Fact]
    public void SetAIConsent_DeserializesFromWebPayload()
    {
        const string json = """{ "type": "SetAIConsent", "enabled": true }""";

        var consent = Assert.IsType<SetAIConsentMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.True(consent.enabled);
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
            null,
            scanId: "scan-1",
            requestId: "req-1");

        var json = JsonSerializer.Serialize<ToWebMessage>(message, Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("AIInsights", root.GetProperty("type").GetString());
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("scan-1", root.GetProperty("scanId").GetString());
        Assert.Equal("req-1", root.GetProperty("requestId").GetString());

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
    public void ScanProgress_CarriesBothSizeBasesAndItsScanId()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(
            new ScanProgressMessage("scan-7", 1000, 200, 3000, 4096, 125.5), Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("scan-7", root.GetProperty("scanId").GetString());
        Assert.Equal(1000, root.GetProperty("filesScanned").GetInt64());
        Assert.Equal(3000, root.GetProperty("bytesTotal").GetInt64());
        Assert.Equal(4096, root.GetProperty("allocatedBytesTotal").GetInt64());
        Assert.Equal(125.5, root.GetProperty("filesPerSec").GetDouble());
    }

    [Fact]
    public void ScanComplete_ReportsCoverageSoTheUiCanLabelPartialResults()
    {
        var coverage = new CoverageDto(
            ExcludedBytes: 1024, ExcludedFiles: 2, ExcludedDirectories: 1,
            UnreadableDirectories: 3, SkippedReparsePoints: 4,
            DeduplicatedHardLinks: 5, DeduplicatedBytes: 500,
            ExcludedRoots: new[] { @"C:\Excluded" },
            UnreadableSamples: new[] { @"C:\System Volume Information" },
            CountsHardLinksOnce: true, AllocatedSizeMeasured: true, IsComplete: false);

        var json = JsonSerializer.Serialize<ToWebMessage>(new ScanCompleteMessage("scan-3", 1234, coverage), Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("ScanComplete", root.GetProperty("type").GetString());
        Assert.Equal("scan-3", root.GetProperty("scanId").GetString());

        var reported = root.GetProperty("coverage");
        Assert.False(reported.GetProperty("isComplete").GetBoolean());
        Assert.Equal(3, reported.GetProperty("unreadableDirectories").GetInt64());
        Assert.Equal(@"C:\Excluded", reported.GetProperty("excludedRoots")[0].GetString());
    }

    [Fact]
    public void DirectoryListing_SerializesFoldersFilesAndTheWayBackUp()
    {
        var message = new DirectoryListingMessage(
            "scan-2",
            "req-7",
            @"C:\Users\Someone",
            @"C:\Users",
            new[] { new FolderStatDto(@"C:\Users\Someone\AppData", 900, 1000, 40, Measured: true) },
            new[] { new FileStatDto(@"C:\Users\Someone\big.iso", 700, 704) },
            directFileBytes: 700,
            truncatedEntries: 0,
            error: null);

        var json = JsonSerializer.Serialize<ToWebMessage>(message, Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("DirectoryListing", root.GetProperty("type").GetString());
        Assert.Equal(@"C:\Users", root.GetProperty("parentPath").GetString());
        Assert.Equal(900, root.GetProperty("folders")[0].GetProperty("bytes").GetInt64());
        Assert.Equal(704, root.GetProperty("files")[0].GetProperty("allocatedBytes").GetInt64());

        // A scan id alone cannot tell two drill-downs within one scan apart, so the
        // answer has to say which request it belongs to.
        Assert.Equal("req-7", root.GetProperty("requestId").GetString());
    }

    [Fact]
    public void GetTreemap_CarriesItsScanAndRequest()
    {
        const string json = """{ "type": "GetTreemap", "scanId": "s1", "requestId": "r2" }""";

        var request = Assert.IsType<GetTreemapMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal(("s1", "r2"), (request.scanId, request.requestId));
    }

    [Fact]
    public void Treemap_ListsEveryAreaAfterItsFolder()
    {
        static TreemapNode Leaf(string name, TreemapKind kind) => new(name, kind, 10, 16, 2, Array.Empty<TreemapNode>());
        var root = new TreemapNode(@"C:\", TreemapKind.Folder, 30, 48, 5, new[]
        {
            new TreemapNode("Users", TreemapKind.Folder, 20, 32, 3, new[] { Leaf("a.iso", TreemapKind.File) }),
            Leaf(".dll", TreemapKind.Group),
        });

        var json = JsonSerializer.Serialize<ToWebMessage>(new TreemapMessage("s1", "r2", TreemapMessage.Flatten(root)), Options);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Treemap", doc.RootElement.GetProperty("type").GetString());
        var nodes = doc.RootElement.GetProperty("nodes").EnumerateArray().ToArray();
        Assert.Equal(new[] { -1, 0, 1, 0 }, nodes.Select(n => n.GetProperty("parent").GetInt32()));
        Assert.Equal(new[] { "folder", "folder", "file", "group" }, nodes.Select(n => n.GetProperty("kind").GetString()));
        Assert.Equal(16, nodes[2].GetProperty("allocatedBytes").GetInt64());
        Assert.Empty(TreemapMessage.Flatten(null));
    }

    [Fact]
    public void Treemap_SurvivesFoldersDeeperThanTheSerializerNests()
    {
        var node = new TreemapNode("leaf", TreemapKind.File, 1, 1, 1, Array.Empty<TreemapNode>());
        for (var i = 0; i < 200; i++)
            node = new TreemapNode("d", TreemapKind.Folder, 1, 1, 1, new[] { node });

        var json = JsonSerializer.Serialize<ToWebMessage>(new TreemapMessage("s", "r", TreemapMessage.Flatten(node)), Options);

        Assert.Contains("leaf", json);
    }

    [Fact]
    public void DrillDown_CarriesItsOwnRequestId()
    {
        const string json = """{ "type": "DrillDown", "path": "C:\\Users", "scanId": "s1", "requestId": "r9" }""";

        var drill = Assert.IsType<DrillDownMessage>(JsonSerializer.Deserialize<FromWebMessage>(json, Options));

        Assert.Equal("r9", drill.requestId);
    }

    [Fact]
    public void ScanError_DistinguishesTerminalFailuresFromNotices()
    {
        var fatal = JsonSerializer.Serialize<ToWebMessage>(
            new ScanErrorMessage("Scan error: volume disconnected", "scan-1"), Options);
        using (var doc = JsonDocument.Parse(fatal))
        {
            // A failure ends the scan unless the host says otherwise.
            Assert.True(doc.RootElement.GetProperty("terminal").GetBoolean());
        }

        var notice = JsonSerializer.Serialize<ToWebMessage>(
            new ScanErrorMessage("Fell back to the standard scan.", "scan-1", terminal: false), Options);
        using (var doc = JsonDocument.Parse(notice))
        {
            Assert.False(doc.RootElement.GetProperty("terminal").GetBoolean());
            Assert.Equal("scan-1", doc.RootElement.GetProperty("scanId").GetString());
        }
    }

    [Fact]
    public void AppInfo_DescribesTheHostWithoutOfferingAnEngineChoice()
    {
        var json = JsonSerializer.Serialize<ToWebMessage>(
            new AppInfoMessage("1.2.3", isElevated: false, webView2Version: "126.0.1"), Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("1.2.3", root.GetProperty("version").GetString());
        Assert.False(root.GetProperty("isElevated").GetBoolean());

        // fastScanAvailable used to ride along so the UI could decide whether to
        // show a checkbox. There is no checkbox: the host picks the engine from
        // the path, and a field nothing reads is a field that rots.
        Assert.False(root.TryGetProperty("fastScanAvailable", out _));
    }

    [Theory]
    // A whole NTFS volume is the only shape the master file table pays for.
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\\", true)]
    [InlineData("c:/", true)]
    // Any subtree: the table is read whole either way, so a walk is far cheaper.
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"C:\Users\someone\Downloads", false)]
    // No volume to read raw.
    [InlineData(@"\\server\share", false)]
    [InlineData("", false)]
    public void ShouldUseFastScan_FollowsThePathRatherThanAPreference(string path, bool expected)
    {
        // The drive letter in these cases is the one the test host runs from, so
        // the NTFS and fixed-disk checks are exercised for real on the true cases.
        var actual = MainWindow.ShouldUseFastScan(path);

        if (expected && !OperatingSystem.IsWindows())
            return;

        Assert.Equal(expected, actual);
    }
}
