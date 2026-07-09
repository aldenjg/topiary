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
        var excludePatterns = CreateExcludePatterns(request.Excludes);
        var stats = new ScanStats();
        var folderStats = new ConcurrentDictionary<string, FolderEntry>();
        var extensionStats = new ConcurrentDictionary<string, ExtensionEntry>();

        var directoryChannel = Channel.CreateUnbounded<string>();
        var writer = directoryChannel.Writer;
        var reader = directoryChannel.Reader;

        // Start processing with root directory
        await writer.WriteAsync(request.RootPath, ct);

        var lastBatchTime = DateTimeOffset.UtcNow;
        var lastItemCount = 0L;

        // Producer tasks
        var tasks = new List<Task>();
        for (int i = 0; i < _maxConcurrency; i++)
        {
            tasks.Add(ProcessDirectoriesAsync(reader, writer, stats, folderStats, extensionStats, excludePatterns, ct));
        }

        // Monitor and emit batches
        var allTasksCompleted = false;
        while (!ct.IsCancellationRequested && !allTasksCompleted)
        {
            var now = DateTimeOffset.UtcNow;
            var currentItemCount = stats.FilesScanned + stats.DirsScanned;

            if (now - lastBatchTime >= _batchInterval || currentItemCount - lastItemCount >= _batchSize)
            {
                yield return CreateBatch(stats, folderStats, extensionStats, now);
                lastBatchTime = now;
                lastItemCount = currentItemCount;
            }

            // Check if all tasks are completed
            allTasksCompleted = tasks.All(t => t.IsCompleted);

            if (!allTasksCompleted)
            {
                await Task.Delay(50, ct);
            }
        }

        // Wait for all tasks to complete
        await Task.WhenAll(tasks);

        // Final batch
        yield return CreateBatch(stats, folderStats, extensionStats, DateTimeOffset.UtcNow);
    }

    private static async Task ProcessDirectoriesAsync(
        ChannelReader<string> reader,
        ChannelWriter<string> writer,
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        HashSet<string> excludePatterns,
        CancellationToken ct)
    {
        try
        {
            await foreach (var directoryPath in reader.ReadAllAsync(ct))
            {
                try
                {
                    await ScanDirectoryAsync(directoryPath, writer, stats, folderStats, extensionStats, excludePatterns, ct);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
                {
                    // Skip inaccessible directories
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Channel was completed
        }
    }

    private static async Task ScanDirectoryAsync(
        string directoryPath,
        ChannelWriter<string> writer,
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        HashSet<string> excludePatterns,
        CancellationToken ct)
    {
        if (ShouldExcludePath(directoryPath, excludePatterns))
            return;

        var searchPath = Path.Combine(directoryPath, "*");
        var findHandle = Win32.FindFirstFileEx(
            searchPath,
            Win32.FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var findData,
            Win32.FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            Win32.FIND_FIRST_EX_LARGE_FETCH);

        if (findHandle.IsInvalid)
            return;

        var folderEntry = folderStats.GetOrAdd(directoryPath, _ => new FolderEntry());
        var localFileCount = 0L;
        var localByteCount = 0L;

        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                if (findData.cFileName == "." || findData.cFileName == "..")
                    continue;

                var fullPath = Path.Combine(directoryPath, findData.cFileName);

                if (findData.IsDirectory && !findData.IsReparsePoint)
                {
                    Interlocked.Increment(ref stats.DirsScanned);
                    try
                    {
                        await writer.WriteAsync(fullPath, ct);
                    }
                    catch (InvalidOperationException)
                    {
                        // Writer is closed, stop processing
                        break;
                    }
                }
                else if (!findData.IsDirectory)
                {
                    Interlocked.Increment(ref stats.FilesScanned);
                    Interlocked.Add(ref stats.BytesTotal, findData.FileSize);

                    localFileCount++;
                    localByteCount += findData.FileSize;

                    // Track extension stats
                    var extension = Path.GetExtension(findData.cFileName).ToLowerInvariant();
                    if (string.IsNullOrEmpty(extension))
                        extension = "<no extension>";

                    extensionStats.AddOrUpdate(
                        extension,
                        new ExtensionEntry { FileCount = 1, Bytes = findData.FileSize },
                        (_, existing) => new ExtensionEntry
                        {
                            FileCount = existing.FileCount + 1,
                            Bytes = existing.Bytes + findData.FileSize
                        });
                }

                // Yield periodically to prevent blocking
                if ((localFileCount % 100) == 0)
                    await Task.Yield();

            } while (Win32.FindNextFile(findHandle, out findData));
        }
        finally
        {
            findHandle.Dispose();
        }

        // Update folder stats
        folderEntry.FileCount += localFileCount;
        folderEntry.Bytes += localByteCount;
    }

    private static ScanBatch CreateBatch(
        ScanStats stats,
        ConcurrentDictionary<string, FolderEntry> folderStats,
        ConcurrentDictionary<string, ExtensionEntry> extensionStats,
        DateTimeOffset timestamp)
    {
        var topFolders = folderStats
            .Where(kvp => kvp.Value.Bytes > 0)
            .OrderByDescending(kvp => kvp.Value.Bytes)
            .Take(100)
            .Select(kvp => new FolderStat(kvp.Key, kvp.Value.Bytes, kvp.Value.FileCount))
            .ToList();

        var topExtensions = extensionStats
            .OrderByDescending(kvp => kvp.Value.Bytes)
            .Take(50)
            .Select(kvp => new ExtStat(kvp.Key, kvp.Value.Bytes, kvp.Value.FileCount))
            .ToList();

        return new ScanBatch(
            stats.FilesScanned,
            stats.DirsScanned,
            stats.BytesTotal,
            timestamp,
            topFolders,
            topExtensions);
    }

    private static HashSet<string> CreateExcludePatterns(IReadOnlyList<string> excludes)
    {
        var patterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Default exclusions
        patterns.Add("WinSxS");
        patterns.Add("Package Cache");
        patterns.Add(".git");
        patterns.Add("node_modules");
        patterns.Add("$Recycle.Bin");
        patterns.Add("System Volume Information");
        patterns.Add("ProgramData\\Microsoft\\Windows\\WER");

        // Add user exclusions
        foreach (var exclude in excludes)
        {
            patterns.Add(exclude);
        }

        return patterns;
    }

    private static bool ShouldExcludePath(string path, HashSet<string> excludePatterns)
    {
        var pathSegments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var segment in pathSegments)
        {
            if (excludePatterns.Contains(segment))
                return true;
        }

        return false;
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