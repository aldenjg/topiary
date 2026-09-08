using Topiary.Engine;

namespace Topiary.Desktop.Tests;

public class OpenAIResponseParsingTests
{
    [Fact]
    public void ExtractOutputText_ReadsTextFromMessageItem()
    {
        // Realistic Responses API shape: a reasoning item precedes the message.
        const string response = """
        {
          "id": "resp_123",
          "object": "response",
          "status": "completed",
          "error": null,
          "output": [
            { "type": "reasoning", "id": "rs_1", "summary": [] },
            {
              "type": "message",
              "id": "msg_1",
              "role": "assistant",
              "status": "completed",
              "content": [
                { "type": "output_text", "text": "{\"insights\":[]}", "annotations": [] }
              ]
            }
          ]
        }
        """;

        Assert.Equal("{\"insights\":[]}", OpenAIService.ExtractOutputText(response));
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("failed")]
    [InlineData("in_progress")]
    public void ExtractOutputText_ReturnsNull_WhenNotCompleted(string status)
    {
        var response = $$"""{ "status": "{{status}}", "output": [] }""";
        Assert.Null(OpenAIService.ExtractOutputText(response));
    }

    [Fact]
    public void ExtractOutputText_ReturnsNull_WhenNoMessageItem()
    {
        const string response = """
        { "status": "completed", "output": [ { "type": "reasoning", "summary": [] } ] }
        """;
        Assert.Null(OpenAIService.ExtractOutputText(response));
    }

    [Fact]
    public void ExtractOutputText_ReturnsNull_WhenOutputMissing()
    {
        Assert.Null(OpenAIService.ExtractOutputText("""{ "status": "completed" }"""));
    }

    [Fact]
    public void ExtractApiError_ReadsErrorMessage()
    {
        const string body = """
        { "error": { "message": "Incorrect API key provided", "type": "invalid_request_error" } }
        """;
        Assert.Equal("Incorrect API key provided", OpenAIService.ExtractApiError(body));
    }

    [Fact]
    public void ExtractApiError_FallsBack_OnNonJsonBody()
    {
        Assert.Equal("unknown error", OpenAIService.ExtractApiError("<html>502 Bad Gateway</html>"));
    }

    [Fact]
    public void BuildAnalysisInput_IncludesScanDriveAndTopEntries()
    {
        var context = new AIAnalysisContext(
            ScanPath: @"C:\",
            DriveTotalBytes: 500L * 1024 * 1024 * 1024,
            DriveFreeBytes: 50L * 1024 * 1024 * 1024,
            TopFolders: new[] { new FolderStat(@"C:\Windows\Installer", 40L * 1024 * 1024 * 1024, 41L * 1024 * 1024 * 1024, 2000) },
            ByExtension: new[] { new ExtStat(".msi", 30L * 1024 * 1024 * 1024, 30L * 1024 * 1024 * 1024, 300) },
            Progress: new ScanProgress(1_000_000, 200_000, 400L * 1024 * 1024 * 1024, 405L * 1024 * 1024 * 1024),
            CoverageSummary: ScanCoverage.Empty);

        var input = OpenAIService.BuildAnalysisInput(context);

        Assert.Contains(@"Scan root: C:\", input);
        Assert.Contains("50.0 GB free (10% free)", input);
        Assert.Contains(@"C:\Windows\Installer", input);
        Assert.Contains("10.0%", input); // folder share of the 400 GB scan
        Assert.Contains(".msi", input);
        Assert.Contains("1,000,000 files", input);
    }

    [Fact]
    public void BuildAnalysisInput_OmitsDriveLine_WhenCapacityUnknown()
    {
        var context = new AIAnalysisContext(
            ScanPath: @"D:\data",
            DriveTotalBytes: 0,
            DriveFreeBytes: 0,
            TopFolders: Array.Empty<FolderStat>(),
            ByExtension: Array.Empty<ExtStat>(),
            Progress: new ScanProgress(10, 2, 1024),
            CoverageSummary: ScanCoverage.Empty);

        Assert.DoesNotContain("Drive capacity", OpenAIService.BuildAnalysisInput(context));
    }
}
