using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Topiary.Engine;

/// <summary>
/// Walks the directory tree with bulk <c>GetFileInformationByHandleEx</c>
/// enumeration, which — unlike <c>FindFirstFileEx</c> — reports each entry's
/// allocated size and file id. That is what lets this engine report both
/// <see cref="SizeBasis.Logical"/> and <see cref="SizeBasis.Allocated"/> totals and
/// count a hard-linked file only once.
///
/// <para>Works on any volume and needs no privileges. Directories the caller
/// cannot open are counted in <see cref="ScanCoverage.UnreadableDirectories"/>
/// rather than silently dropped.</para>
/// </summary>
public sealed class Win32WalkerEngine : IScanEngine
{
    private const int EnumerationBufferBytes = 64 * 1024;
    private const int MaxSampledPaths = 25;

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

        // Directory enumeration is blocking Win32 I/O, and batch construction walks
        // the whole folder dictionary. Neither may happen on the caller's thread:
        // the desktop host consumes this enumerable on its UI thread, and work done
        // there is time the window cannot repaint or handle a Stop click.
        var batches = Channel.CreateUnbounded<ScanBatch>(new UnboundedChannelOptions
        {
            SingleReader = true,
        });

        var producer = Task.Run(async () =>
        {
            try
            {
                await ProduceAsync(request, rootPath, batches.Writer, ct).ConfigureAwait(false);
                batches.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                batches.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        await foreach (var batch in batches.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            yield return batch;

        await producer.ConfigureAwait(false);
    }

    /// <summary>Runs the whole scan on the thread pool, publishing batches as it goes.</summary>
    private async Task ProduceAsync(
        ScanRequest request,
        string rootPath,
        ChannelWriter<ScanBatch> writer,
        CancellationToken ct)
    {
        var state = new ScanState(rootPath, request);

        var directories = Channel.CreateUnbounded<PendingDirectory>();
        var work = new WorkTracker(directories.Writer);
        work.Enqueue(new PendingDirectory(rootPath, IsExcluded: false));

        var concurrency = request.MaxDegreeOfParallelism > 0 ? request.MaxDegreeOfParallelism : _maxConcurrency;
        var workers = new List<Task>(concurrency);
        for (int i = 0; i < concurrency; i++)
            workers.Add(Task.Run(() => ProcessDirectoriesAsync(directories.Reader, work, state, ct), CancellationToken.None));

        var lastBatchTime = DateTimeOffset.UtcNow;
        var lastItemCount = 0L;

        var allWorkersCompleted = false;
        while (!ct.IsCancellationRequested && !allWorkersCompleted)
        {
            var now = DateTimeOffset.UtcNow;
            var currentItemCount = Interlocked.Read(ref state.FilesScanned) + Interlocked.Read(ref state.DirsScanned);

            if (now - lastBatchTime >= _batchInterval || currentItemCount - lastItemCount >= _batchSize)
            {
                writer.TryWrite(state.CreateBatch(now, includeIndex: false));
                lastBatchTime = now;
                lastItemCount = currentItemCount;
            }

            allWorkersCompleted = workers.All(t => t.IsCompleted);

            if (!allWorkersCompleted)
                await Task.Delay(50, ct).ConfigureAwait(false);
        }

        // Propagate worker failures (including cancellation).
        await Task.WhenAll(workers).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        // Final batch: exact totals plus the folder index that backs drill-down.
        writer.TryWrite(state.CreateBatch(DateTimeOffset.UtcNow, includeIndex: true));
    }

    private static async Task ProcessDirectoriesAsync(
        ChannelReader<PendingDirectory> reader,
        WorkTracker work,
        ScanState state,
        CancellationToken ct)
    {
        // One pinned enumeration buffer per worker, reused for every directory.
        var buffer = Marshal.AllocHGlobal(EnumerationBufferBytes);
        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var pending))
                {
                    try
                    {
                        ScanDirectory(pending, buffer, work, state, ct);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
                    {
                        state.RecordUnreadable(pending.Path);
                    }
                    finally
                    {
                        work.Complete();
                    }
                }
            }
        }
        catch (ChannelClosedException)
        {
            // All queued work finished while this worker was waiting.
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Enumerates one directory. Deliberately synchronous: every call underneath is
    /// blocking Win32 I/O, so an <c>async</c> signature here would only have
    /// scheduled continuations back onto whatever context started the scan.
    /// </summary>
    private static void ScanDirectory(
        PendingDirectory pending,
        IntPtr buffer,
        WorkTracker work,
        ScanState state,
        CancellationToken ct)
    {
        using var handle = Win32.OpenDirectory(pending.Path);
        if (handle.IsInvalid)
        {
            state.RecordUnreadable(pending.Path);
            return;
        }

        if (!pending.IsExcluded)
            state.EnsureFolder(pending.Path);

        var localBytes = 0L;
        var localAllocated = 0L;
        var localFiles = 0L;
        var infoClass = Win32.FILE_INFO_BY_HANDLE_CLASS.FileIdBothDirectoryRestartInfo;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (!Win32.GetFileInformationByHandleEx(handle, infoClass, buffer, EnumerationBufferBytes))
            {
                var error = Marshal.GetLastWin32Error();
                if (error is Win32.ERROR_NO_MORE_FILES or 0)
                    break;
                // A directory that starts enumerating and then fails is still
                // partially unknown; report it rather than pretending it is done.
                state.RecordUnreadable(pending.Path);
                break;
            }
            infoClass = Win32.FILE_INFO_BY_HANDLE_CLASS.FileIdBothDirectoryInfo;

            var offset = 0;
            while (true)
            {
                var entry = buffer + offset;
                var next = (int)(uint)Marshal.ReadInt32(entry, Win32.IdBothDirInfo.NextEntryOffset);
                var attributes = (FileAttributes)Marshal.ReadInt32(entry, Win32.IdBothDirInfo.FileAttributes);
                var nameLength = Marshal.ReadInt32(entry, Win32.IdBothDirInfo.FileNameLength);
                var name = Marshal.PtrToStringUni(entry + Win32.IdBothDirInfo.FileName, nameLength / 2) ?? string.Empty;

                if (name is not ("." or ".."))
                {
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        HandleDirectoryEntry(pending, name, attributes, work, state);
                    }
                    else
                    {
                        var logical = Marshal.ReadInt64(entry, Win32.IdBothDirInfo.EndOfFile);
                        var allocated = Marshal.ReadInt64(entry, Win32.IdBothDirInfo.AllocationSize);
                        var fileId = Marshal.ReadInt64(entry, Win32.IdBothDirInfo.FileId);

                        if (pending.IsExcluded)
                        {
                            state.RecordExcludedFile(logical);
                        }
                        else if (state.TryClaimFile(fileId, logical))
                        {
                            state.RecordFile(pending.Path, name, logical, allocated);
                            localBytes += logical;
                            localAllocated += allocated;
                            localFiles++;
                        }
                    }
                }

                if (next == 0)
                    break;
                offset += next;
            }
        }

        if (!pending.IsExcluded)
        {
            // Add this directory's own file totals to itself and every ancestor up to
            // the scan root, so folder sizes are recursive (like WizTree/WinDirStat).
            state.PropagateToAncestors(pending.Path, localBytes, localAllocated, localFiles);
        }
    }

    private static void HandleDirectoryEntry(
        PendingDirectory parent,
        string name,
        FileAttributes attributes,
        WorkTracker work,
        ScanState state)
    {
        var childPath = Path.Combine(parent.Path, name);

        // Reparse points (junctions, symlinks, OneDrive roots) would create cycles
        // and double-count their target, so they are not followed — but the caller
        // is told how many were skipped instead of silently losing them.
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            if (!parent.IsExcluded)
                state.RecordSkippedReparsePoint();
            return;
        }

        if (parent.IsExcluded)
        {
            state.RecordExcludedDirectory();
            work.Enqueue(new PendingDirectory(childPath, IsExcluded: true));
            return;
        }

        if (state.IsExcludedName(name))
        {
            // Excluded subtrees are still walked, so their size can be reported as
            // "excluded" rather than quietly vanishing from the total.
            state.RecordExcludedRoot(childPath);
            work.Enqueue(new PendingDirectory(childPath, IsExcluded: true));
            return;
        }

        Interlocked.Increment(ref state.DirsScanned);
        work.Enqueue(new PendingDirectory(childPath, IsExcluded: false));
    }

    private readonly record struct PendingDirectory(string Path, bool IsExcluded);

    /// <summary>
    /// Tracks outstanding directories; completes the channel when all queued work is done.
    /// This is what lets the scan terminate: without it the workers would wait on the
    /// channel forever.
    /// </summary>
    private sealed class WorkTracker
    {
        private readonly ChannelWriter<PendingDirectory> _writer;
        private long _pending;

        public WorkTracker(ChannelWriter<PendingDirectory> writer) => _writer = writer;

        public void Enqueue(PendingDirectory directory)
        {
            Interlocked.Increment(ref _pending);
            if (!_writer.TryWrite(directory))
                Complete();
        }

        public void Complete()
        {
            if (Interlocked.Decrement(ref _pending) == 0)
                _writer.TryComplete();
        }
    }

    /// <summary>All mutable scan state, shared by the workers.</summary>
    private sealed class ScanState
    {
        public long FilesScanned;
        public long DirsScanned;
        public long BytesTotal;
        public long AllocatedTotal;

        private long _excludedBytes;
        private long _excludedFiles;
        private long _excludedDirectories;
        private long _unreadableDirectories;
        private long _skippedReparsePoints;
        private long _deduplicatedHardLinks;
        private long _deduplicatedBytes;

        private readonly string _rootPath;
        private readonly HashSet<string> _excludeNames;
        private readonly ConcurrentDictionary<string, FolderEntry> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ExtensionEntry> _extensions = new();
        private readonly TopFiles _largestFiles;
        private readonly HardLinkFilter? _hardLinks;
        private readonly SampleList _excludedRoots = new(MaxSampledPaths);
        private readonly SampleList _unreadableSamples = new(MaxSampledPaths);

        public ScanState(string rootPath, ScanRequest request)
        {
            _rootPath = rootPath;
            _excludeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var exclude in request.Excludes)
            {
                if (!string.IsNullOrWhiteSpace(exclude))
                    _excludeNames.Add(exclude.Trim());
            }
            _largestFiles = new TopFiles(Math.Max(0, request.LargestFileCount));
            _hardLinks = request.DeduplicateHardLinks ? new HardLinkFilter() : null;
        }

        public bool IsExcludedName(string name) => _excludeNames.Contains(name);

        public void EnsureFolder(string path) => _folders.GetOrAdd(path, static _ => new FolderEntry());

        /// <summary>
        /// False when this file's data was already counted through another hard link.
        /// </summary>
        public bool TryClaimFile(long fileId, long logicalBytes)
        {
            if (_hardLinks is null || fileId == 0)
                return true;
            if (_hardLinks.TryClaim(fileId))
                return true;

            Interlocked.Increment(ref _deduplicatedHardLinks);
            Interlocked.Add(ref _deduplicatedBytes, logicalBytes);
            return false;
        }

        public void RecordFile(string directoryPath, string name, long logical, long allocated)
        {
            Interlocked.Increment(ref FilesScanned);
            Interlocked.Add(ref BytesTotal, logical);
            Interlocked.Add(ref AllocatedTotal, allocated);

            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension))
                extension = "<no extension>";

            _extensions.AddOrUpdate(
                extension,
                static (_, size) => new ExtensionEntry { FileCount = 1, Bytes = size.Logical, AllocatedBytes = size.Allocated },
                static (_, existing, size) => new ExtensionEntry
                {
                    FileCount = existing.FileCount + 1,
                    Bytes = existing.Bytes + size.Logical,
                    AllocatedBytes = existing.AllocatedBytes + size.Allocated,
                },
                (Logical: logical, Allocated: allocated));

            if (_largestFiles.MightAccept(logical, allocated))
                _largestFiles.Offer(Path.Combine(directoryPath, name), logical, allocated);
        }

        public void RecordExcludedFile(long logical)
        {
            Interlocked.Increment(ref _excludedFiles);
            Interlocked.Add(ref _excludedBytes, logical);
        }

        public void RecordExcludedDirectory() => Interlocked.Increment(ref _excludedDirectories);

        public void RecordExcludedRoot(string path)
        {
            Interlocked.Increment(ref _excludedDirectories);
            _excludedRoots.Add(path);
        }

        public void RecordUnreadable(string path)
        {
            Interlocked.Increment(ref _unreadableDirectories);
            _unreadableSamples.Add(path);
        }

        public void RecordSkippedReparsePoint() => Interlocked.Increment(ref _skippedReparsePoints);

        public void PropagateToAncestors(string directoryPath, long bytes, long allocated, long fileCount)
        {
            if (bytes == 0 && allocated == 0 && fileCount == 0)
                return;

            var current = directoryPath;
            while (current is not null && current.Length >= _rootPath.Length)
            {
                var entry = _folders.GetOrAdd(current, static _ => new FolderEntry());
                Interlocked.Add(ref entry.Bytes, bytes);
                Interlocked.Add(ref entry.AllocatedBytes, allocated);
                Interlocked.Add(ref entry.FileCount, fileCount);

                if (string.Equals(current, _rootPath, StringComparison.OrdinalIgnoreCase))
                    break;

                current = Path.GetDirectoryName(current);
            }
        }

        /// <summary>
        /// The biggest folders, by both size bases, chosen with bounded heaps.
        /// Sorting the whole dictionary would allocate one record per folder on
        /// every batch — ten times a second, for hundreds of thousands of folders —
        /// so candidates travel as structs and only the survivors become records.
        /// </summary>
        private List<FolderStat> SelectTopFolders(int count)
        {
            var byLogical = new PriorityQueue<Candidate, long>(count);
            var byAllocated = new PriorityQueue<Candidate, long>(count);

            foreach (var kvp in _folders)
            {
                if (string.Equals(kvp.Key, _rootPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                var bytes = Interlocked.Read(ref kvp.Value.Bytes);
                var allocated = Interlocked.Read(ref kvp.Value.AllocatedBytes);
                if (bytes <= 0 && allocated <= 0)
                    continue;

                // The file count is only read for folders that make it in: this loop
                // runs over every folder on the volume, ten times a second.
                if (!Accepts(byLogical, bytes, count) && !Accepts(byAllocated, allocated, count))
                    continue;

                var candidate = new Candidate(kvp.Key, bytes, allocated, Interlocked.Read(ref kvp.Value.FileCount));
                Offer(byLogical, candidate, bytes, count);
                Offer(byAllocated, candidate, allocated, count);
            }

            var merged = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
            foreach (var (candidate, _) in byLogical.UnorderedItems)
                merged[candidate.Path] = candidate;
            foreach (var (candidate, _) in byAllocated.UnorderedItems)
                merged[candidate.Path] = candidate;

            return merged.Values
                .OrderByDescending(c => c.Bytes)
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
                .Select(c => new FolderStat(c.Path, c.Bytes, c.AllocatedBytes, c.FileCount))
                .ToList();

            static bool Accepts(PriorityQueue<Candidate, long> heap, long value, int capacity) =>
                heap.Count < capacity || (heap.TryPeek(out _, out var smallest) && value > smallest);

            static void Offer(PriorityQueue<Candidate, long> heap, Candidate candidate, long value, int capacity)
            {
                if (heap.Count < capacity)
                    heap.Enqueue(candidate, value);
                else if (heap.TryPeek(out _, out var smallest) && value > smallest)
                    heap.DequeueEnqueue(candidate, value);
            }
        }

        /// <summary>A folder's totals without the allocation of a record per folder.</summary>
        private readonly record struct Candidate(string Path, long Bytes, long AllocatedBytes, long FileCount);

        private List<FolderStat> MaterializeFolders()
        {
            var folders = new List<FolderStat>(_folders.Count);
            foreach (var kvp in _folders)
                folders.Add(Snapshot(kvp.Key, kvp.Value));
            return folders;
        }

        private static FolderStat Snapshot(string path, FolderEntry entry) => new(
            path,
            Interlocked.Read(ref entry.Bytes),
            Interlocked.Read(ref entry.AllocatedBytes),
            Interlocked.Read(ref entry.FileCount));

        public ScanBatch CreateBatch(DateTimeOffset timestamp, bool includeIndex)
        {
            var topFolders = SelectTopFolders(100);

            var topExtensions = Largest.ByBothBases(
                _extensions
                    .Select(kvp => new ExtStat(kvp.Key, kvp.Value.Bytes, kvp.Value.AllocatedBytes, kvp.Value.FileCount))
                    .ToList(),
                e => e.Bytes,
                e => e.AllocatedBytes,
                e => e.Extension,
                50);

            var largestFiles = _largestFiles.Snapshot();

            var coverage = new ScanCoverage(
                ExcludedBytes: Interlocked.Read(ref _excludedBytes),
                ExcludedFiles: Interlocked.Read(ref _excludedFiles),
                ExcludedDirectories: Interlocked.Read(ref _excludedDirectories),
                UnreadableDirectories: Interlocked.Read(ref _unreadableDirectories),
                SkippedReparsePoints: Interlocked.Read(ref _skippedReparsePoints),
                DeduplicatedHardLinks: Interlocked.Read(ref _deduplicatedHardLinks),
                DeduplicatedBytes: Interlocked.Read(ref _deduplicatedBytes),
                ExcludedRoots: _excludedRoots.Snapshot(),
                UnreadableSamples: _unreadableSamples.Snapshot(),
                CountsHardLinksOnce: _hardLinks is not null,
                AllocatedSizeMeasured: true);

            // The full folder list is only built once, for the final batch. Doing it
            // on every intermediate batch would rebuild a several-hundred-thousand
            // entry list ten times a second for the whole scan.
            IScanIndex? index = includeIndex
                ? new ScanIndex(_rootPath, MaterializeFolders(), largestFiles)
                : null;

            return new ScanBatch(
                Interlocked.Read(ref FilesScanned),
                Interlocked.Read(ref DirsScanned),
                Interlocked.Read(ref BytesTotal),
                Interlocked.Read(ref AllocatedTotal),
                timestamp,
                topFolders,
                topExtensions,
                largestFiles,
                coverage,
                index);
        }
    }

    /// <summary>
    /// Remembers which file ids have already been counted. Sharded so the workers
    /// rarely contend; roughly 40 bytes per distinct file.
    /// </summary>
    private sealed class HardLinkFilter
    {
        private const int Shards = 64;
        private readonly HashSet<long>[] _sets = new HashSet<long>[Shards];

        public HardLinkFilter()
        {
            for (var i = 0; i < Shards; i++)
                _sets[i] = new HashSet<long>();
        }

        public bool TryClaim(long fileId)
        {
            var shard = _sets[(int)((ulong)fileId % Shards)];
            lock (shard)
                return shard.Add(fileId);
        }
    }

    /// <summary>
    /// Bounded "largest N files" collector, retaining the top N by <b>both</b> size
    /// bases.
    ///
    /// <para>Keeping only the largest by logical size would silently decide the
    /// question the user is about to ask: a volume with a few hundred sparse virtual
    /// disks would fill the list with files that occupy almost no disk, and the
    /// genuinely space-consuming files would already have been discarded by the time
    /// the UI switched to "size on disk". Two heaps cost a few hundred extra entries
    /// and remove the possibility.</para>
    /// </summary>
    private sealed class TopFiles
    {
        private readonly SizeHeap _byLogical;
        private readonly SizeHeap _byAllocated;
        private readonly int _capacity;

        public TopFiles(int capacity)
        {
            _capacity = capacity;
            _byLogical = new SizeHeap(capacity, static f => f.Bytes);
            _byAllocated = new SizeHeap(capacity, static f => f.AllocatedBytes);
        }

        /// <summary>Lock-free pre-check so the hot path skips most files.</summary>
        public bool MightAccept(long bytes, long allocated) =>
            _capacity > 0 && (_byLogical.MightAccept(bytes) || _byAllocated.MightAccept(allocated));

        public void Offer(string path, long bytes, long allocated)
        {
            if (_capacity == 0)
                return;
            var stat = new FileStat(path, bytes, allocated);
            _byLogical.Offer(stat);
            _byAllocated.Offer(stat);
        }

        /// <summary>The union of both heaps, biggest logical size first.</summary>
        public IReadOnlyList<FileStat> Snapshot()
        {
            var merged = new Dictionary<string, FileStat>(StringComparer.OrdinalIgnoreCase);
            foreach (var stat in _byLogical.Snapshot())
                merged[stat.Path] = stat;
            foreach (var stat in _byAllocated.Snapshot())
                merged[stat.Path] = stat;

            return merged.Values.OrderByDescending(f => f.Bytes).ToList();
        }

        /// <summary>A min-heap of the largest entries by one chosen measure.</summary>
        private sealed class SizeHeap
        {
            private readonly int _capacity;
            private readonly Func<FileStat, long> _measure;
            private readonly List<FileStat> _heap;
            private long _threshold; // smallest retained value, once full

            public SizeHeap(int capacity, Func<FileStat, long> measure)
            {
                _capacity = capacity;
                _measure = measure;
                _heap = new List<FileStat>(Math.Min(capacity, 1024));
            }

            public bool MightAccept(long value) =>
                _capacity > 0 && (_heap.Count < _capacity || value > Interlocked.Read(ref _threshold));

            public void Offer(FileStat stat)
            {
                var value = _measure(stat);
                lock (_heap)
                {
                    if (_heap.Count < _capacity)
                    {
                        _heap.Add(stat);
                        SiftUp(_heap.Count - 1);
                    }
                    else if (value > _measure(_heap[0]))
                    {
                        _heap[0] = stat;
                        SiftDown(0);
                    }
                    Interlocked.Exchange(ref _threshold, _heap.Count > 0 ? _measure(_heap[0]) : 0);
                }
            }

            public List<FileStat> Snapshot()
            {
                lock (_heap)
                    return _heap.ToList();
            }

            private void SiftUp(int index)
            {
                while (index > 0)
                {
                    var parent = (index - 1) / 2;
                    if (_measure(_heap[parent]) <= _measure(_heap[index]))
                        break;
                    (_heap[parent], _heap[index]) = (_heap[index], _heap[parent]);
                    index = parent;
                }
            }

            private void SiftDown(int index)
            {
                while (true)
                {
                    var smallest = index;
                    var left = 2 * index + 1;
                    var right = left + 1;
                    if (left < _heap.Count && _measure(_heap[left]) < _measure(_heap[smallest])) smallest = left;
                    if (right < _heap.Count && _measure(_heap[right]) < _measure(_heap[smallest])) smallest = right;
                    if (smallest == index)
                        break;
                    (_heap[smallest], _heap[index]) = (_heap[index], _heap[smallest]);
                    index = smallest;
                }
            }
        }
    }

    /// <summary>A bounded, thread-safe list of example paths for the coverage report.</summary>
    private sealed class SampleList
    {
        private readonly int _capacity;
        private readonly List<string> _items;

        public SampleList(int capacity)
        {
            _capacity = capacity;
            _items = new List<string>(capacity);
        }

        public void Add(string path)
        {
            lock (_items)
            {
                if (_items.Count < _capacity)
                    _items.Add(path);
            }
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_items)
                return _items.ToArray();
        }
    }

    private sealed class FolderEntry
    {
        public long FileCount;
        public long Bytes;
        public long AllocatedBytes;
    }

    private sealed class ExtensionEntry
    {
        public long FileCount;
        public long Bytes;
        public long AllocatedBytes;
    }
}
