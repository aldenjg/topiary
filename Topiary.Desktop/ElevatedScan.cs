using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.Json;
using Topiary.Engine;

namespace Topiary.Desktop;

/// <summary>
/// Raw MFT reading needs administrator rights; a WebView does not. Rather than
/// elevate the whole UI — browser engine, network stack, OpenAI client and all —
/// the app runs unprivileged and starts a second, headless copy of itself with
/// only the scan code paths active. That process opens the volume, streams results
/// back over a private named pipe, and exits.
///
/// <para>The elevated side takes no instructions beyond a folder to scan: it never
/// deletes, writes, or launches anything, so a compromised UI cannot use it as a
/// path to privilege.</para>
/// </summary>
public static class ElevatedScan
{
    public const string CommandLineSwitch = "--elevated-scan";

    /// <summary>Windows error code for "the user declined the UAC prompt".</summary>
    private const int ErrorCancelled = 1223;

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    // -----------------------------------------------------------------
    // Child side: runs elevated, writes NDJSON to the pipe, exits.
    // -----------------------------------------------------------------

    public static async Task<int> RunChildAsync(string[] args)
    {
        var options = ChildOptions.Parse(args);
        if (options is null)
            return 2;

        await using var pipe = new NamedPipeClientStream(".", options.PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(15_000);
        }
        catch (Exception)
        {
            return 3; // the parent gave up waiting; nothing useful left to do
        }

        await using var writer = new StreamWriter(pipe) { AutoFlush = false };

        try
        {
            if (!Directory.Exists(options.Path))
                throw new DirectoryNotFoundException($"Scan root not found: '{options.Path}'");

            var engine = new MftScanEngine();
            var request = new ScanRequest(
                options.Path,
                options.Excludes,
                LargestFileCount: options.LargestFileCount);

            ScanBatch? final = null;
            await foreach (var batch in engine.ScanAsync(request))
            {
                if (batch.Index is null)
                {
                    await WriteAsync(writer, ScanWire.Progress(batch));
                }
                else
                {
                    final = batch;
                }
            }

            if (final is null)
                throw new IOException("The scan produced no results.");

            // The folder index can hold hundreds of thousands of entries, so it
            // travels in chunks instead of one enormous line.
            foreach (var chunk in ScanWire.ChunkFolders(final.Index!))
                await WriteAsync(writer, chunk);

            await WriteAsync(writer, ScanWire.Final(final));
        }
        catch (Exception ex)
        {
            await WriteAsync(writer, ScanWire.Error(ex.Message));
        }

        await writer.FlushAsync();
        return 0;
    }

    private static async Task WriteAsync(StreamWriter writer, ScanWireMessage message)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(message, ScanWire.Options));
        await writer.FlushAsync();
    }

    private sealed record ChildOptions(string PipeName, string Path, string[] Excludes, int LargestFileCount)
    {
        public static ChildOptions? Parse(string[] args)
        {
            string? pipe = null, path = null;
            var excludes = new List<string>();
            var largest = 500;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--pipe" when i + 1 < args.Length: pipe = args[++i]; break;
                    case "--path" when i + 1 < args.Length: path = args[++i]; break;
                    case "--exclude" when i + 1 < args.Length: excludes.Add(args[++i]); break;
                    case "--largest" when i + 1 < args.Length && int.TryParse(args[i + 1], out var n): largest = n; i++; break;
                }
            }

            return pipe is null || path is null ? null : new ChildOptions(pipe, path, excludes.ToArray(), largest);
        }
    }

    // -----------------------------------------------------------------
    // Parent side: an IScanEngine that happens to run out of process.
    // -----------------------------------------------------------------

    public sealed class Engine : IScanEngine
    {
        /// <summary>
        /// Generous, because the wait includes the user reading a UAC prompt. It is
        /// a backstop against a helper that never arrives, not a responsiveness
        /// budget — a child that dies is detected immediately, without waiting.
        /// </summary>
        private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMinutes(2);

        private readonly Func<string, ScanRequest, Process> _startChild;
        private readonly TimeSpan _connectTimeout;

        public Engine() : this(StartElevatedChild, DefaultConnectTimeout) { }

        /// <summary>Test seam: lets a fake child exercise the startup failure paths.</summary>
        internal Engine(Func<string, ScanRequest, Process> startChild, TimeSpan connectTimeout)
        {
            _startChild = startChild;
            _connectTimeout = connectTimeout;
        }

        public async IAsyncEnumerable<ScanBatch> ScanAsync(
            ScanRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var pipeName = "topiary-scan-" + Guid.NewGuid().ToString("N");

            // Default pipe security already limits this to the creating user, and
            // an elevated process of the same user can still connect.
            using var server = new NamedPipeServerStream(
                pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

            using var process = _startChild(pipeName, request);

            await WaitForChildAsync(server, process, ct);

            using var reader = new StreamReader(server);
            var folders = new List<FolderStat>();
            ScanWireMessage? final = null;

            while (await ReadLineOrKillAsync(reader, process, ct) is { } line)
            {
                if (line.Length == 0)
                    continue;

                ScanWireMessage message;
                try
                {
                    message = JsonSerializer.Deserialize<ScanWireMessage>(line, ScanWire.Options)
                              ?? throw new IOException("Malformed message from the elevated scan.");
                }
                catch (JsonException ex)
                {
                    throw new IOException($"Malformed message from the elevated scan: {ex.Message}");
                }

                switch (message.Kind)
                {
                    case ScanWire.KindProgress:
                        yield return ScanWire.ToBatch(message, folders: null, index: null);
                        break;
                    case ScanWire.KindFolders:
                        folders.AddRange(message.Folders ?? Array.Empty<FolderStat>());
                        break;
                    case ScanWire.KindFinal:
                        final = message;
                        break;
                    case ScanWire.KindError:
                        throw new IOException(message.Error ?? "The elevated scan failed.");
                }
            }

            TryWaitForExit(process);

            if (final is null)
                throw new IOException("The elevated scan ended without producing results.");

            var index = new ScanIndex(request.RootPath, folders, final.LargestFiles ?? Array.Empty<FileStat>());
            yield return ScanWire.ToBatch(final, folders, index);
        }

        /// <summary>
        /// Waits for the helper to connect, but never indefinitely.
        ///
        /// <para>Three things can happen and each needs its own answer: the child
        /// connects and the scan proceeds; the child dies before connecting, which
        /// must surface at once so the host can fall back to the standard scan; or
        /// nothing happens at all, which the timeout turns into the same fallback
        /// instead of a window that waits forever.</para>
        /// </summary>
        private async Task WaitForChildAsync(NamedPipeServerStream server, Process process, CancellationToken ct)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(_connectTimeout);

            var connected = server.WaitForConnectionAsync(attempt.Token);
            // No token here: this task must be allowed to complete on its own when
            // the process exits, rather than faulting unobserved on timeout.
            var exited = process.WaitForExitAsync();

            await Task.WhenAny(connected, exited).ConfigureAwait(false);

            if (connected.IsCompletedSuccessfully)
                return;

            if (exited.IsCompleted && !connected.IsCompleted)
            {
                throw new IOException(
                    $"The elevated scan helper exited with code {TryGetExitCode(process)} before it could " +
                    "connect, so it produced no results.");
            }

            try
            {
                await connected.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                TryKill(process);
                throw new IOException(
                    $"The elevated scan helper did not start within {_connectTimeout.TotalSeconds:F0} seconds.");
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }
        }

        private static string TryGetExitCode(Process process)
        {
            try { return process.ExitCode.ToString(); }
            catch (Exception) { return "unknown"; }
        }

        private static Process StartElevatedChild(string pipeName, ScanRequest request)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName,
                UseShellExecute = true, // required for the "runas" verb
                Verb = "runas",         // this is what raises the UAC prompt
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            startInfo.ArgumentList.Add(CommandLineSwitch);
            startInfo.ArgumentList.Add("--pipe");
            startInfo.ArgumentList.Add(pipeName);
            startInfo.ArgumentList.Add("--path");
            startInfo.ArgumentList.Add(request.RootPath);
            startInfo.ArgumentList.Add("--largest");
            startInfo.ArgumentList.Add(request.LargestFileCount.ToString());
            foreach (var exclude in request.Excludes)
            {
                startInfo.ArgumentList.Add("--exclude");
                startInfo.ArgumentList.Add(exclude);
            }

            try
            {
                return Process.Start(startInfo)
                       ?? throw new IOException("Could not start the elevated scan helper.");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                throw new ElevationDeclinedException();
            }
        }

        /// <summary>
        /// Reads one line, killing the helper if the caller cancels. Without this a
        /// cancelled scan would leave an elevated process reading the volume with
        /// nothing listening.
        /// </summary>
        private static async Task<string?> ReadLineOrKillAsync(StreamReader reader, Process process, CancellationToken ct)
        {
            try
            {
                return await reader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }
        }

        private static void TryKill(Process process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* already gone */ }
        }

        private static void TryWaitForExit(Process process)
        {
            try { process.WaitForExit(5_000); }
            catch { /* already gone */ }
        }
    }
}

/// <summary>Thrown when the user dismisses the UAC prompt — a choice, not a failure.</summary>
public sealed class ElevationDeclinedException : Exception
{
    public ElevationDeclinedException()
        : base("Administrator rights were declined, so the fast scan is unavailable.") { }
}

// ---------------------------------------------------------------------------
// Wire format between the two processes: one JSON object per line.
// ---------------------------------------------------------------------------

internal sealed record ScanWireMessage(
    string Kind,
    long FilesScanned = 0,
    long DirsScanned = 0,
    long BytesTotal = 0,
    long AllocatedBytesTotal = 0,
    FolderStat[]? TopFolders = null,
    ExtStat[]? ByExtension = null,
    FileStat[]? LargestFiles = null,
    FolderStat[]? Folders = null,
    ScanCoverage? Coverage = null,
    string? Error = null);

internal static class ScanWire
{
    public const string KindProgress = "progress";
    public const string KindFolders = "folders";
    public const string KindFinal = "final";
    public const string KindError = "error";

    private const int FolderChunkSize = 20_000;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static ScanWireMessage Progress(ScanBatch batch) => new(
        KindProgress,
        batch.FilesScanned, batch.DirsScanned, batch.BytesTotal, batch.AllocatedBytesTotal);

    public static ScanWireMessage Final(ScanBatch batch) => new(
        KindFinal,
        batch.FilesScanned, batch.DirsScanned, batch.BytesTotal, batch.AllocatedBytesTotal,
        TopFolders: batch.TopFolders.ToArray(),
        ByExtension: batch.ByExtensionTopN.ToArray(),
        LargestFiles: batch.LargestFiles.ToArray(),
        Coverage: batch.Coverage);

    public static ScanWireMessage Error(string message) => new(KindError, Error: message);

    /// <summary>
    /// Only folders that actually hold something travel across the pipe. An empty
    /// folder is indistinguishable from a missing one at drill-down time — both
    /// show zero — so sending them would cost megabytes for no visible difference.
    /// </summary>
    public static IEnumerable<ScanWireMessage> ChunkFolders(IScanIndex index)
    {
        var chunk = new List<FolderStat>(FolderChunkSize);
        foreach (var folder in index.Folders)
        {
            if (folder.Bytes == 0 && folder.FileCount == 0)
                continue;
            chunk.Add(folder);
            if (chunk.Count == FolderChunkSize)
            {
                yield return new ScanWireMessage(KindFolders, Folders: chunk.ToArray());
                chunk.Clear();
            }
        }
        if (chunk.Count > 0)
            yield return new ScanWireMessage(KindFolders, Folders: chunk.ToArray());
    }

    public static ScanBatch ToBatch(ScanWireMessage message, IReadOnlyList<FolderStat>? folders, IScanIndex? index) => new(
        message.FilesScanned,
        message.DirsScanned,
        message.BytesTotal,
        message.AllocatedBytesTotal,
        DateTimeOffset.UtcNow,
        message.TopFolders ?? Array.Empty<FolderStat>(),
        message.ByExtension ?? Array.Empty<ExtStat>(),
        message.LargestFiles ?? Array.Empty<FileStat>(),
        message.Coverage ?? ScanCoverage.Empty,
        index);
}
