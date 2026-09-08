using System.Diagnostics;
using Topiary.Engine;
using TempDir = Topiary.Engine.Tests.Win32WalkerEngineTests.TempDir;

namespace Topiary.Engine.Tests;

/// <summary>
/// The desktop host consumes the scan on its UI thread. Anything the engine does
/// on the caller's thread is time the window cannot repaint, report progress, or
/// react to Stop — so "it is an async method" is not enough. These tests assert
/// that the caller's thread is genuinely released.
/// </summary>
public class ScanResponsivenessTests
{
    /// <summary>A tree big enough that walking it cannot be mistaken for instantaneous.</summary>
    private static TempDir BuildTree(int directories = 40, int filesPerDirectory = 40)
    {
        var tmp = new TempDir();
        for (var d = 0; d < directories; d++)
            for (var f = 0; f < filesPerDirectory; f++)
                tmp.WriteFile($@"d{d}\f{f}.bin", 512);
        return tmp;
    }

    [Fact]
    public async Task ScanAsync_DoesNotWalkTheTreeOnTheCallersThread()
    {
        using var tmp = BuildTree();
        var engine = new Win32WalkerEngine();

        await using var enumerator = engine
            .ScanAsync(new ScanRequest(tmp.Path, Array.Empty<string>()))
            .GetAsyncEnumerator();

        var first = enumerator.MoveNextAsync();

        // The defect this guards against: the workers used to be invoked directly,
        // so the first MoveNextAsync ran the entire walk inline and came back with
        // a completed result and a fully scanned tree. A batch cannot legitimately
        // be ready in the microseconds since the enumerator was created.
        Assert.False(
            first.IsCompleted,
            "the scan ran on the calling thread instead of being handed to the thread pool");

        Assert.True(await first);
    }

    [Fact]
    public async Task ScanAsync_ChargesAlmostNothingToTheCallersContext()
    {
        // Stands in for the WPF dispatcher. Two ways the engine could steal the UI
        // thread: doing the work in the synchronous part of MoveNextAsync, or
        // letting its own continuations resume on the captured context. This
        // measures both and requires their sum to be negligible.
        var context = new TimingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);

        TimeSpan synchronous;
        var batches = 0;
        var total = Stopwatch.StartNew();

        try
        {
            using var tmp = BuildTree(60, 60);
            var engine = new Win32WalkerEngine();

            await using var enumerator = engine
                .ScanAsync(new ScanRequest(tmp.Path, Array.Empty<string>()))
                .GetAsyncEnumerator();

            synchronous = TimeSpan.Zero;
            while (true)
            {
                var step = Stopwatch.StartNew();
                var pending = enumerator.MoveNextAsync();
                synchronous += step.Elapsed; // whatever ran before the caller got control back

                if (!await pending)
                    break;
                batches++;
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        total.Stop();

        var charged = synchronous + context.TimeOnContext;
        Assert.True(batches > 0);
        Assert.True(
            charged < TimeSpan.FromMilliseconds(100),
            $"the caller's context spent {charged.TotalMilliseconds:F0} ms inside the scan " +
            $"({synchronous.TotalMilliseconds:F0} ms synchronous, " +
            $"{context.TimeOnContext.TotalMilliseconds:F0} ms in continuations) " +
            $"out of {total.ElapsedMilliseconds} ms total");
    }

    [Fact]
    public async Task ScanAsync_StopsPromptlyWhenCancelled()
    {
        using var tmp = BuildTree(80, 80);
        var engine = new Win32WalkerEngine();
        using var cts = new CancellationTokenSource();

        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in engine.ScanAsync(new ScanRequest(tmp.Path, Array.Empty<string>()), cts.Token))
            {
                // Cancel the way the Stop button does: from the consumer, mid-scan.
                if (batch.FilesScanned > 0)
                    cts.Cancel();
            }
        });

        stopwatch.Stop();
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"cancellation took {stopwatch.Elapsed.TotalSeconds:F1} s to take effect");
    }

    /// <summary>
    /// Records how long posted continuations occupy the captured context. Real work
    /// resuming on a UI context shows up here; a bare resumption costs nothing.
    /// </summary>
    private sealed class TimingSynchronizationContext : SynchronizationContext
    {
        private long _ticks;

        public TimeSpan TimeOnContext => TimeSpan.FromTicks(Volatile.Read(ref _ticks));

        public override void Post(SendOrPostCallback callback, object? state) =>
            ThreadPool.QueueUserWorkItem(_ => Run(callback, state));

        public override void Send(SendOrPostCallback callback, object? state) => Run(callback, state);

        private void Run(SendOrPostCallback callback, object? state)
        {
            var stopwatch = Stopwatch.StartNew();
            callback(state);
            Interlocked.Add(ref _ticks, stopwatch.ElapsedTicks);
        }
    }
}
