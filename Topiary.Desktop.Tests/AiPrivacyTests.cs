using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop.Tests;

/// <summary>
/// Topiary's AI feature was documented as never sending file paths while it sent
/// folder paths on every scan, automatically. These tests pin down what actually
/// goes over the wire so the documentation can be checked against the code.
/// </summary>
public class AiPrivacyTests
{
    private static AIAnalysisContext SampleContext() => new(
        ScanPath: @"C:\Users\Someone",
        DriveTotalBytes: 500L * 1024 * 1024 * 1024,
        DriveFreeBytes: 40L * 1024 * 1024 * 1024,
        TopFolders: new[]
        {
            new FolderStat(@"C:\Users\Someone\AppData\Local", 90L * 1024 * 1024 * 1024, 91L * 1024 * 1024 * 1024, 300_000),
        },
        ByExtension: new[]
        {
            new ExtStat(".vhdx", 30L * 1024 * 1024 * 1024, 30L * 1024 * 1024 * 1024, 7),
        },
        Progress: new ScanProgress(1_000_000, 200_000, 300L * 1024 * 1024 * 1024, 305L * 1024 * 1024 * 1024),
        CoverageSummary: ScanCoverage.Empty);

    [Fact]
    public void RequestOptsOutOfRetention()
    {
        var json = OpenAIService.BuildRequestBody("gpt-5.6-luna", SampleContext());

        using var doc = JsonDocument.Parse(json);
        // Omitting "store" means 30-day retention as application state by default.
        Assert.False(doc.RootElement.GetProperty("store").GetBoolean());
    }

    [Fact]
    public void RequestUsesStructuredOutputSoResponsesCannotDrift()
    {
        var json = OpenAIService.BuildRequestBody("gpt-5.6-luna", SampleContext());

        using var doc = JsonDocument.Parse(json);
        var format = doc.RootElement.GetProperty("text").GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("strict").GetBoolean());
    }

    [Fact]
    public void TransmittedTextIsExactlyWhatThePreviewShows()
    {
        var context = SampleContext();

        var previewed = OpenAIService.BuildAnalysisInput(context);

        using var doc = JsonDocument.Parse(OpenAIService.BuildRequestBody("gpt-5.6-luna", context));
        var transmitted = doc.RootElement.GetProperty("input").GetString();

        // The preview cannot drift from the request, because they are the same string.
        Assert.Equal(previewed, transmitted);
    }

    [Fact]
    public void FolderPathsAreSent_AndTheDocumentationMustSaySo()
    {
        var input = OpenAIService.BuildAnalysisInput(SampleContext());

        // This is the honest statement of the trade: an insight that cannot name
        // the folder it is about is useless, so folder paths — user name included —
        // do leave the machine, and the UI says so before sending anything.
        Assert.Contains(@"C:\Users\Someone\AppData\Local", input);
        Assert.Contains(@"Scan root: C:\Users\Someone", input);
    }

    [Fact]
    public void IndividualFileNamesAreNeverSent()
    {
        var context = SampleContext();
        var input = OpenAIService.BuildAnalysisInput(context);

        // Extensions are aggregated; the files themselves are not enumerated.
        Assert.Contains(".vhdx", input);
        Assert.DoesNotContain("Ext4.vhdx", input);
        Assert.DoesNotContain("docker_data.vhdx", input);
    }

    [Fact]
    public void PartialCoverageIsDisclosedToTheModel()
    {
        var context = SampleContext() with
        {
            CoverageSummary = new ScanCoverage(
                ExcludedBytes: 12L * 1024 * 1024 * 1024,
                ExcludedFiles: 100,
                ExcludedDirectories: 5,
                UnreadableDirectories: 3,
                SkippedReparsePoints: 2,
                DeduplicatedHardLinks: 0,
                DeduplicatedBytes: 0,
                ExcludedRoots: new[] { @"C:\Excluded" },
                UnreadableSamples: Array.Empty<string>(),
                CountsHardLinksOnce: true,
                AllocatedSizeMeasured: true),
        };

        var input = OpenAIService.BuildAnalysisInput(context);

        // Advice built on a partial picture has to know it is partial.
        Assert.Contains("Coverage: partial", input);
        Assert.Contains("3 folders could not be read", input);
    }

    [Fact]
    public void CompleteCoverageAddsNoNoise()
    {
        Assert.DoesNotContain("Coverage:", OpenAIService.BuildAnalysisInput(SampleContext()));
    }

    [SkippableFact]
    public async Task UnavailableService_ReportsUnavailableRatherThanCallingOut()
    {
        var service = new OpenAIService(storedApiKey: null);
        Skip.If(service.IsAvailable, "A developer OPENAI_API_KEY is set in this environment.");

        var result = await service.GenerateInsightsAsync(SampleContext());

        Assert.Equal("unavailable", result.Status);
        Assert.Empty(result.Insights);
    }

    [Fact]
    public void CoverageDescription_ReadsAsASentence()
    {
        Assert.StartsWith("complete", ScanCoverage.Empty.Describe());

        var partial = ScanCoverage.Empty with { UnreadableDirectories = 4 };
        Assert.Contains("partial", partial.Describe());
        Assert.Contains("4 folders could not be read", partial.Describe());
    }

    // ------------------------------------------------------------------
    // Ending a request in a state the UI can render
    // ------------------------------------------------------------------

    [Fact]
    public void RequestTimeout_IsReportedAsAFailure_NotSilence()
    {
        // HttpClient reports its own timeout by throwing a cancellation exception,
        // the same type the user's Stop produces. Treating both as "the user
        // cancelled" meant a timed-out request answered nothing at all and the
        // panel span until the app was restarted.
        var timedOut = OpenAIService.ClassifyCancellation(
            new OperationCanceledException(),
            CancellationToken.None);

        Assert.NotNull(timedOut);
        Assert.Equal("error", timedOut!.Status);
        Assert.Contains("did not respond within", timedOut.Error);
        Assert.Contains("90 seconds", timedOut.Error);
    }

    [Fact]
    public void DeliberateCancellation_IsNotReportedAsAFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Null means "rethrow": whoever cancelled decides what the UI shows next.
        Assert.Null(OpenAIService.ClassifyCancellation(new OperationCanceledException(), cts.Token));
    }

    [Fact]
    public void TimeoutMessageSaysTheScanIsUnaffected()
    {
        var timedOut = OpenAIService.ClassifyCancellation(new OperationCanceledException(), CancellationToken.None);

        // Suggestions are optional; a failure here must not read as a lost scan.
        Assert.Contains("scan results are unaffected", timedOut!.Error, StringComparison.OrdinalIgnoreCase);
    }
}
