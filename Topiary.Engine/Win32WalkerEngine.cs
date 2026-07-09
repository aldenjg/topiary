using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Topiary.Engine;

public sealed class Win32WalkerEngine : IScanEngine
{
    private readonly int _maxConcurrency;
    private readonly TimeSpan _batchInterval;
    private readonly int _batchSize;

    public Win32WalkerEngine(int maxConcurrency = 0, TimeSpan batchInterval = default, int batchSize = 10000)
    {
        _maxConcurrency = maxConcurrency <= 0 ? Environment.ProcessorCount : maxConcurrency;
        _batchInterval = batchInterval == default ? TimeSpan.FromMilliseconds(100) : batchInterval;
        _batchSize = batchSize;
    }

    public async IAsyncEnumerable<ScanBatch> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RootPath))
            throw new ArgumentException("Scan root path must not be empty.", nameof(request));
        if (!Directory.Exists(request.RootPath))
            throw new DirectoryNotFoundException($"Scan root not found: '{request.RootPath}'");

        // Normalize the root so ancestor propagation can compare paths by string.
        // Keep the trailing separator only for drive roots ("C:\").
        var rootPath = Path.GetFullPath(request.RootPath);
        if (rootPath.Length > 3 && (rootPath.EndsWith('\\') || rootPath.EndsWith('/')))
            rootPath = rootPath.TrimEnd('\\', '/');

        var excludeNames = CreateExcludeNames(request.Excludes);
        var stats = new ScanStats();
        var folderStats = new ConcurrentDictionary<string, FolderEntry>(StringComparer.OrdinalIgnoreCase);
        var extensionStats = new ConcurrentDictionary<string, ExtensionEntry>();

        var channel = Channel.CreateUnbounded<string>();
        var work = new WorkTracker(channel.Writer);

        // Seed with the root; the writer completes when the pending count returns to zero.
        work.Enqueue(rootPath);

        var concurrency = request.MaxDegreeOfParallelism > 0 ? request.MaxDegreeOfParallelism : _maxConcurrency;
        var tasks = new List<Task>(concurrency);
        for (int i = 0; i < concurrency; i++)
        {
            tasks.Add(ProcessDirectoriesAsync(channel.Reader, work, rootPath, stats, folderStats, extensionStats, excludeNames, ct));
        }

        var lastBatchTime = DateTimeOffset.UtcNow;
        var lastItemCount = 0L;

        var allTasksCompleted = false;
        while (!ct.IsCancellationRequested && !allTasksCompleted)
        {
            var now = DateTimeOffset.UtcNow;
            var currentItemCount = Interlocked.Read(ref stats.FilesScanned) + Interlocked.Read(ref stats.DirsScanned);

            if (now - lastBatchTime >= _batchInterval || currentItemCount - lastItemCount >= _batchSize)
            {
                yield return CreateBatch(stats, folderStats, extensionStats, rootPath, now);
                lastBatchTime = now;
                lastItemCount = currentItemCount;
            }

            allTasksCompleted = tasks.All(t => t.IsCompleted);

            if (!allTasksCompleted)
            {
                await Task.Delay(50, ct);
            }
        }

        // Propagate worker failures (including cancellation).
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();

        // Final batch with complete totals.
        yield return CreateBatch(stats, folderStats, extensionStats, rootPath, DateTimeOffset.UtcNow);
    }

    private static async Task ProcessDirectoriesAsync(
        ChannelReader<string> reader,
        WorkTracker work,
        string rootPath,
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        HashSet<string> excludeNames,
        CancellationToken ct)
    {
        await foreach (var directoryPath in reader.ReadAllAsync(ct))
        {
            try
            {
                await ScanDirectoryAsync(directoryPath, work, rootPath, stats, folderStats, extensionStats, excludeNames, ct);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
            {
                // Skip inaccessible directories
            }
            finally
            {
                work.Complete();
            }
        }
    }

    private static async Task ScanDirectoryAsync(
        string directoryPath,
        WorkTracker work,
        string rootPath,
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        HashSet<string> excludeNames,
        CancellationToken ct)
    {
        var searchPath = ToExtendedLengthPath(directoryPath) + @"\*";
        var findHandle = Win32.FindFirstFileEx(
            searchPath,
            Win32.FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var findData,
            Win32.FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            Win32.FIND_FIRST_EX_LARGE_FETCH);

        if (findHandle.IsInvalid)
            return;

        var localFileCount = 0L;
        var localByteCount = 0L;
        var entriesSeen = 0L;

        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                if (findData.cFileName == "." || findData.cFileName == "..")
                    continue;

                if (findData.IsDirectory)
                {
                    // Skip reparse points (junctions/symlinks) to avoid cycles and double-counting;
                    // skip excluded directories entirely, before they enter the queue.
                    if (!findData.IsReparsePoint && !excludeNames.Contains(findData.cFileName))
                    {
                        Interlocked.Increment(ref stats.DirsScanned);
                        work.Enqueue(Path.Combine(directoryPath, findData.cFileName));
                    }
                }
                else
                {
                    Interlocked.Increment(ref stats.FilesScanned);
                    Interlocked.Add(ref stats.BytesTotal, findData.FileSize);

                    localFileCount++;
                    localByteCount += findData.FileSize;

                    var extension = Path.GetExtension(findData.cFileName).ToLowerInvariant();
                    if (string.IsNullOrEmpty(extension))
                        extension = "<no extension>";

                    extensionStats.AddOrUpdate(
                        extension,
                        static (_, size) => new ExtensionEntry { FileCount = 1, Bytes = size },
                        static (_, existing, size) => new ExtensionEntry
                        {
                            FileCount = existing.FileCount + 1,
                            Bytes = existing.Bytes + size
                        },
                        findData.FileSize);
                }

                // Yield periodically so a huge directory can't monopolize a worker.
                if ((++entriesSeen & 511) == 0)
                    await Task.Yield();

            } while (Win32.FindNextFile(findHandle, out findData));
        }
        finally
        {
            findHandle.Dispose();
        }

        // Add this directory's own file totals to itself and every ancestor up to the
        // scan root, so folder sizes are recursive (like WizTree/WinDirStat).
        PropagateToAncestors(directoryPath, rootPath, localByteCount, localFileCount, folderStats);
    }

    private static void PropagateToAncestors(
        string directoryPath,
        string rootPath,
        long bytes,
        long fileCount,
        ConcurrentDictionary<string, FolderEntry> folderStats)
    {
        if (bytes == 0 && fileCount == 0)
            return;

        var current = directoryPath;
        while (current is not null && current.Length >= rootPath.Length)
        {
            var entry = folderStats.GetOrAdd(current, static _ => new FolderEntry());
            Interlocked.Add(ref entry.Bytes, bytes);
            Interlocked.Add(ref entry.FileCount, fileCount);

            if (string.Equals(current, rootPath, StringComparison.OrdinalIgnoreCase))
                break;

            current = Path.GetDirectoryName(current);
        }
    }

    /// <summary>Prefixes a fully-qualified path with \\?\ so paths longer than MAX_PATH work.</summary>
    private static string ToExtendedLengthPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + path.Substring(2);
        return @"\\?\" + path;
    }

    private static ScanBatch CreateBatch(
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        string rootPath,
        DateTimeOffset timestamp)
    {
        var topFolders = folderStats
            .Select(kvp => new FolderStat(kvp.Key, Interlocked.Read(ref kvp.Value.Bytes), Interlocked.Read(ref kvp.Value.FileCount)))
            .Where(f => f.Bytes > 0 && !string.Equals(f.Path, rootPath, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Bytes)
            .Take(100)
            .ToList();

        var topExtensions = extensionStats
            .OrderByDescending(kvp => kvp.Value.Bytes)
            .Take(50)
            .Select(kvp => new ExtStat(kvp.Key, kvp.Value.Bytes, kvp.Value.FileCount))
            .ToList();

        return new ScanBatch(
            Interlocked.Read(ref stats.FilesScanned),
            Interlocked.Read(ref stats.DirsScanned),
            Interlocked.Read(ref stats.BytesTotal),
            timestamp,
            topFolders,
            topExtensions);
    }

    private static HashSet<string> CreateExcludeNames(IReadOnlyList<string> excludes)
    {
        // Matched against individual directory names, not full paths.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WinSxS",
            "Package Cache",
            ".git",
            "node_modules",
            "$Recycle.Bin",
            "System Volume Information",
        };

        foreach (var exclude in excludes)
        {
            if (!string.IsNullOrWhiteSpace(exclude))
                names.Add(exclude.Trim());
        }

        return names;
    }

    /// <summary>
    /// Tracks outstanding directories; completes the channel when all queued work is done.
    /// This is what lets the scan terminate: without it the workers would wait on the
    /// channel forever.
    /// </summary>
    private sealed class WorkTracker
    {
        private readonly ChannelWriter<string> _writer;
        private long _pending;

        public WorkTracker(ChannelWriter<string> writer) => _writer = writer;

        public void Enqueue(string directoryPath)
        {
            Interlocked.Increment(ref _pending);
            if (!_writer.TryWrite(directoryPath))
                Complete();
        }

        public void Complete()
        {
            if (Interlocked.Decrement(ref _pending) == 0)
                _writer.TryComplete();
        }
    }

    private sealed class ScanStats
    {
        public long FilesScanned;
        public long DirsScanned;
        public long BytesTotal;
    }

    private sealed class FolderEntry
    {
        public long FileCount;
        public long Bytes;
    }

    private sealed class ExtensionEntry
    {
        public long FileCount;
        public long Bytes;
    }
}
