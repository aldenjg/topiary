using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop.Tests;

/// <summary>
/// The unprivileged UI and the elevated scan helper are separate processes, so
/// every scan result crosses a JSON boundary. A silent drop there would show up
/// as quietly wrong totals rather than an error, so the round trip is pinned down.
/// </summary>
public class ElevatedScanWireTests
{
    private static ScanBatch SampleBatch(IScanIndex? index = null) => new(
        FilesScanned: 1_599_616,
        DirsScanned: 412_223,
        BytesTotal: 413_000_000_000,
        AllocatedBytesTotal: 417_000_000_000,
        Timestamp: DateTimeOffset.UtcNow,
        TopFolders: new[] { new FolderStat(@"C:\Windows", 60_000_000_000, 60_500_000_000, 320_871) },
        ByExtensionTopN: new[] { new ExtStat(".dll", 42_000_000_000, 42_100_000_000, 85_230) },
        LargestFiles: new[] { new FileStat(@"C:\pagefile.sys", 6_000_000_000, 6_000_000_000) },
        Coverage: new ScanCoverage(
            ExcludedBytes: 1_500_000_000,
            ExcludedFiles: 12,
            ExcludedDirectories: 3,
            UnreadableDirectories: 0,
            SkippedReparsePoints: 4,
            DeduplicatedHardLinks: 0,
            DeduplicatedBytes: 0,
            ExcludedRoots: new[] { "NTFS metadata ($MFT, $LogFile, $Bitmap, ...)" },
            UnreadableSamples: Array.Empty<string>(),
            CountsHardLinksOnce: true,
            AllocatedSizeMeasured: true),
        Index: index);

    private static ScanWireMessage RoundTrip(ScanWireMessage message)
    {
        var json = JsonSerializer.Serialize(message, ScanWire.Options);
        Assert.DoesNotContain("\n", json); // one message per line, or the reader desynchronises
        return JsonSerializer.Deserialize<ScanWireMessage>(json, ScanWire.Options)!;
    }

    [Fact]
    public void FinalBatch_SurvivesTheProcessBoundaryIntact()
    {
        var original = SampleBatch();

        var received = RoundTrip(ScanWire.Final(original));
        var rebuilt = ScanWire.ToBatch(received, folders: null, index: null);

        Assert.Equal(original.FilesScanned, rebuilt.FilesScanned);
        Assert.Equal(original.DirsScanned, rebuilt.DirsScanned);
        Assert.Equal(original.BytesTotal, rebuilt.BytesTotal);
        Assert.Equal(original.AllocatedBytesTotal, rebuilt.AllocatedBytesTotal);
        Assert.Equal(original.TopFolders[0], rebuilt.TopFolders[0]);
        Assert.Equal(original.ByExtensionTopN[0], rebuilt.ByExtensionTopN[0]);
        Assert.Equal(original.LargestFiles[0], rebuilt.LargestFiles[0]);
    }

    [Fact]
    public void CoverageSurvivesIntact_SoPartialResultsStayLabelled()
    {
        var rebuilt = ScanWire.ToBatch(RoundTrip(ScanWire.Final(SampleBatch())), null, null);

        Assert.Equal(1_500_000_000, rebuilt.Coverage.ExcludedBytes);
        Assert.Equal(4, rebuilt.Coverage.SkippedReparsePoints);
        Assert.True(rebuilt.Coverage.CountsHardLinksOnce);
        Assert.True(rebuilt.Coverage.AllocatedSizeMeasured);
        Assert.False(rebuilt.Coverage.IsComplete);
        Assert.Contains("NTFS metadata", rebuilt.Coverage.ExcludedRoots[0]);
    }

    [Fact]
    public void ProgressMessagesCarryTotalsOnly()
    {
        var received = RoundTrip(ScanWire.Progress(SampleBatch()));

        Assert.Equal(ScanWire.KindProgress, received.Kind);
        Assert.Equal(413_000_000_000, received.BytesTotal);
        // Detail is deliberately absent: streaming it every 100 ms would flood the pipe.
        Assert.Null(received.TopFolders);
        Assert.Null(received.Folders);
    }

    [Fact]
    public void ErrorsCrossAsErrors_NotAsEmptyResults()
    {
        var received = RoundTrip(ScanWire.Error("Cannot open volume \\\\.\\C:"));

        Assert.Equal(ScanWire.KindError, received.Kind);
        Assert.Contains("Cannot open volume", received.Error);
    }

    [Fact]
    public void FolderIndexTravelsInChunks()
    {
        var folders = Enumerable.Range(0, 45_000)
            .Select(i => new FolderStat($@"C:\folder{i}", i + 1, i + 1, 1))
            .ToList();
        var index = new ScanIndex(@"C:\", folders, Array.Empty<FileStat>());

        var chunks = ScanWire.ChunkFolders(index).ToList();

        Assert.Equal(3, chunks.Count); // 20k + 20k + 5k
        Assert.All(chunks, chunk => Assert.Equal(ScanWire.KindFolders, chunk.Kind));
        Assert.Equal(45_000, chunks.Sum(chunk => chunk.Folders!.Length));
    }

    [Fact]
    public void EmptyFoldersAreNotShipped()
    {
        var index = new ScanIndex(
            @"C:\",
            new[]
            {
                new FolderStat(@"C:\has-content", 100, 4096, 1),
                new FolderStat(@"C:\empty", 0, 0, 0),
            },
            Array.Empty<FileStat>());

        var shipped = ScanWire.ChunkFolders(index).SelectMany(c => c.Folders!).ToList();

        // An empty folder and an unknown folder both display as zero, so sending
        // them would cost megabytes on a real volume for no visible difference.
        var only = Assert.Single(shipped);
        Assert.Equal(@"C:\has-content", only.Path);
    }

    [Fact]
    public void RebuiltIndexAnswersDrillDownLookups()
    {
        var folders = new[] { new FolderStat(@"C:\Windows\System32", 20_000, 20_480, 5) };
        var chunks = ScanWire.ChunkFolders(new ScanIndex(@"C:\", folders, Array.Empty<FileStat>()))
            .Select(RoundTrip)
            .SelectMany(c => c.Folders!)
            .ToList();

        var rebuilt = new ScanIndex(@"C:\", chunks, Array.Empty<FileStat>());

        var found = rebuilt.TryGetFolder(@"C:\Windows\System32");
        Assert.NotNull(found);
        Assert.Equal(20_480, found!.AllocatedBytes);

        // Trailing separators must not change the answer.
        Assert.NotNull(rebuilt.TryGetFolder(@"C:\Windows\System32\"));
        Assert.Null(rebuilt.TryGetFolder(@"C:\Windows\Fonts"));
    }

    [Fact]
    public void ElevationDeclined_IsATypedOutcome_NotAGenericFailure()
    {
        // Dismissing the UAC prompt is a decision the UI has to explain, so it
        // arrives as its own exception rather than a raw Win32 error.
        var declined = new ElevationDeclinedException();

        Assert.Contains("declined", declined.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------
    // Startup failure paths, exercised through two real processes
    // ------------------------------------------------------------------

    /// <summary>A stand-in helper that never connects to the pipe.</summary>
    private static Process StartFakeChild(string commandLine)
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + commandLine)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        Assert.NotNull(process);
        return process!;
    }

    private static async Task<Exception> RunAndCaptureAsync(
        Func<string, ScanRequest, Process> startChild,
        TimeSpan connectTimeout,
        CancellationToken ct = default)
    {
        var engine = new ElevatedScan.Engine(startChild, connectTimeout);
        var request = new ScanRequest(Path.GetTempPath(), Array.Empty<string>());

        return await Record.ExceptionAsync(async () =>
        {
            await foreach (var _ in engine.ScanAsync(request, ct)) { }
        }) ?? throw new InvalidOperationException("the scan was expected to fail");
    }

    [Fact]
    public async Task HelperThatDiesBeforeConnecting_FailsImmediatelyInsteadOfHanging()
    {
        var stopwatch = Stopwatch.StartNew();

        // The parent used to wait on the pipe with no deadline and no interest in
        // whether the child was still alive, so a helper that failed to start left
        // the app waiting forever and the fallback to the standard scan never ran.
        var error = await RunAndCaptureAsync(
            (_, _) => StartFakeChild("exit 3"),
            connectTimeout: TimeSpan.FromSeconds(30));

        stopwatch.Stop();

        var io = Assert.IsType<IOException>(error);
        Assert.Contains("exited with code 3", io.Message);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed.TotalSeconds:F1} s to notice");
    }

    [Fact]
    public async Task HelperThatNeverConnects_TimesOut()
    {
        var stopwatch = Stopwatch.StartNew();

        var error = await RunAndCaptureAsync(
            (_, _) => StartFakeChild("ping -n 30 127.0.0.1"),
            connectTimeout: TimeSpan.FromMilliseconds(400));

        stopwatch.Stop();

        var io = Assert.IsType<IOException>(error);
        Assert.Contains("did not start within", io.Message);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed.TotalSeconds:F1} s to time out");
    }

    [Fact]
    public async Task CancellingWhileWaiting_StopsPromptlyAndKillsTheHelper()
    {
        var childId = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var error = await RunAndCaptureAsync(
            (_, _) =>
            {
                var child = StartFakeChild("ping -n 30 127.0.0.1");
                childId = child.Id;
                return child;
            },
            connectTimeout: TimeSpan.FromSeconds(30),
            cts.Token);

        Assert.IsAssignableFrom<OperationCanceledException>(error);

        // A cancelled scan must not leave an orphaned helper reading the volume.
        // The engine owns and disposes the Process object, so ask the OS instead.
        Assert.NotEqual(0, childId);
        Assert.True(await WaitForProcessToEndAsync(childId, TimeSpan.FromSeconds(5)),
            "the helper was left running after cancellation");
    }

    private static async Task<bool> WaitForProcessToEndAsync(int processId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited)
                    return true;
            }
            catch (ArgumentException)
            {
                return true; // no such process: it is gone
            }

            await Task.Delay(50);
        }
        return false;
    }

    [Fact]
    public async Task ElevationDeclined_PropagatesSoTheHostCanFallBack()
    {
        var error = await RunAndCaptureAsync(
            (_, _) => throw new ElevationDeclinedException(),
            connectTimeout: TimeSpan.FromSeconds(5));

        Assert.IsType<ElevationDeclinedException>(error);
    }
}
