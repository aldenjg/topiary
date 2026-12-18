using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Topiary.Engine;

/// <summary>
/// The volume opened and answered questions about its own geometry, but refused
/// the raw read a fast scan depends on. Drivers that filter direct disk access
/// do this - on a consumer machine kernel anti-cheat is the usual cause - and
/// they refuse the read however it is aligned, so there is nothing a caller can
/// adjust and retry.
/// </summary>
public sealed class RawVolumeReadRefusedException : IOException
{
    public RawVolumeReadRefusedException()
        : base("This volume refused a direct read, so the fast scan cannot run on this " +
               "machine. Software that filters raw disk access blocks it, which on a " +
               "consumer machine usually means a kernel anti-cheat driver.")
    {
    }
}

/// <summary>
/// Scans by reading the NTFS Master File Table directly from the raw volume
/// (the WizTree technique): one sequential read of $MFT describes every file
/// on the volume, avoiding a FindFirstFile round-trip per directory.
///
/// Requires administrator rights and an NTFS volume — callers should check
/// <see cref="IsSupported"/> and fall back to <see cref="Win32WalkerEngine"/>.
/// </summary>
public sealed class MftScanEngine : IScanEngine
{
    private const uint FileRecordMagic = 0x454C4946; // "FILE", the MFT record signature
    private const int RootRecordNumber = 5;          // "." — the volume root directory
    private const int FirstUserRecordNumber = 16;    // records 0-15 are NTFS metafiles
    private const ulong FrnMask = 0xFFFFFFFFFFFF;    // low 48 bits of a file reference

    private readonly TimeSpan _batchInterval;

    public MftScanEngine(TimeSpan batchInterval = default)
    {
        _batchInterval = batchInterval == default ? TimeSpan.FromMilliseconds(100) : batchInterval;
    }

    /// <summary>True when the path's volume is NTFS and we can open it raw (needs admin).</summary>
    public static bool IsSupported(string rootPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                return false;

            var pathRoot = Path.GetPathRoot(Path.GetFullPath(rootPath));
            if (pathRoot is null || pathRoot.Length < 2 || pathRoot[1] != ':')
                return false; // UNC/relative paths have no raw volume to read

            var drive = new DriveInfo(pathRoot);
            if (!drive.IsReady || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return false;

            // Opening a device and asking it for geometry both succeed on a machine
            // that refuses the reads themselves, so neither is evidence that a scan
            // can run. OpenForReading performs the read the scan begins with, and
            // tries the physical disk when the volume device refuses.
            var result = OpenForReading(pathRoot[0], out var raw, out _);
            raw?.Dispose();
            return result == RawOpenResult.Ok;
        }
        catch
        {
            return false;
        }
    }

    public async IAsyncEnumerable<ScanBatch> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RootPath))
            throw new ArgumentException("Scan root path must not be empty.", nameof(request));
        if (!Directory.Exists(request.RootPath))
            throw new DirectoryNotFoundException($"Scan root not found: '{request.RootPath}'");

        // All parsing runs on a worker thread; batches stream back through a channel
        // so the consumer (typically the UI thread) is never blocked by volume I/O.
        var channel = Channel.CreateUnbounded<ScanBatch>();
        var worker = Task.Run(() =>
        {
            try
            {
                ScanCore(request, channel.Writer, ct);
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        await foreach (var batch in channel.Reader.ReadAllAsync(ct))
            yield return batch;

        await worker;
    }

    private void ScanCore(ScanRequest request, ChannelWriter<ScanBatch> writer, CancellationToken ct)
    {
        var rootPath = Path.GetFullPath(request.RootPath);
        if (rootPath.Length > 3 && (rootPath.EndsWith('\\') || rootPath.EndsWith('/')))
            rootPath = rootPath.TrimEnd('\\', '/');
        if (rootPath.Length < 2 || rootPath[1] != ':')
            throw new NotSupportedException("MFT scanning requires a local drive path (e.g. C:\\).");

        var opened = OpenForReading(rootPath[0], out var raw, out var vol);
        switch (opened)
        {
            case RawOpenResult.CannotOpen:
                throw new UnauthorizedAccessException(
                    $"Cannot open volume \\\\.\\{rootPath[0]}: — administrator rights are required for MFT scanning.");
            case RawOpenResult.NoVolumeData:
                throw new IOException("Failed to query NTFS volume data (FSCTL_GET_NTFS_VOLUME_DATA).");
            case RawOpenResult.Refused:
                throw new RawVolumeReadRefusedException();
        }

        using var volume = raw!;
        if (volume.ViaPhysicalDisk)
            Debug.WriteLine($"MFT: {rootPath[0]}: refused a direct read; reading disk at +{volume.BaseOffset}.");

        var mftRuns = ReadMftRunList(volume, vol);
        var recordCount = (int)Math.Min(int.MaxValue, vol.MftValidDataLength / vol.RecordSize);
        var records = new MftRecords(recordCount);

        ParseAllRecords(volume, vol, mftRuns, records, writer, ct);
        ct.ThrowIfCancellationRequested();

        var final = Aggregate(records, rootPath, request, ct);
        writer.TryWrite(final);
    }

    // ---------------------------------------------------------------------
    // Phase 1: locate and stream the raw $MFT
    // ---------------------------------------------------------------------

    /// <summary>
    /// Reads the cluster holding MFT record 0. Returns false when the volume
    /// refuses the read rather than throwing, because both callers treat a refusal
    /// as an answer: one reports the feature unavailable, the other names it.
    /// </summary>
    private static bool TryReadFirstRecord(RawVolume raw, VolumeData vol, out byte[] buffer)
    {
        buffer = new byte[Math.Max(vol.BytesPerCluster, vol.RecordSize)];
        try
        {
            return RandomAccess.Read(raw.Handle, buffer,
                       raw.BaseOffset + vol.MftStartLcn * (long)vol.BytesPerCluster)
                   >= vol.RecordSize;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<(long Lcn, long Clusters)> ReadMftRunList(RawVolume volume, VolumeData vol)
    {
        // Record 0 describes $MFT itself; its unnamed $DATA run-list tells us
        // where the table lives on disk (it may be fragmented into extents).
        if (!TryReadFirstRecord(volume, vol, out var buffer))
            throw new RawVolumeReadRefusedException();

        var record = buffer.AsSpan(0, vol.RecordSize);
        if (BitConverter.ToUInt32(record) != FileRecordMagic || !ApplyFixups(record))
            throw new IOException("MFT record 0 is corrupt or not an NTFS FILE record.");

        int offset = BitConverter.ToUInt16(record.Slice(0x14));
        int bytesInUse = Math.Min((int)BitConverter.ToUInt32(record.Slice(0x18)), record.Length);

        while (offset + 16 <= bytesInUse)
        {
            var type = BitConverter.ToUInt32(record.Slice(offset));
            if (type == 0xFFFFFFFF)
                break;
            var attrLen = (int)BitConverter.ToUInt32(record.Slice(offset + 4));
            if (attrLen < 16 || offset + attrLen > bytesInUse)
                break;

            var nonResident = record[offset + 8];
            var nameLength = record[offset + 9];
            if (type == 0x80 && nameLength == 0 && nonResident == 1) // unnamed $DATA
            {
                int runOffset = BitConverter.ToUInt16(record.Slice(offset + 0x20));
                var runs = ParseRunList(record, offset + runOffset, offset + attrLen);
                if (runs.Count == 0)
                    throw new IOException("The $MFT data attribute has no run list.");
                return runs;
            }

            offset += attrLen;
        }

        throw new IOException("Could not find the $MFT data attribute.");
    }

    private void ParseAllRecords(
        RawVolume volume,
        VolumeData vol,
        List<(long Lcn, long Clusters)> runs,
        MftRecords records,
        ChannelWriter<ScanBatch> writer,
        CancellationToken ct)
    {
        var recordSize = vol.RecordSize;
        var buffer = new byte[4 * 1024 * 1024 / recordSize * recordSize];
        var carry = new byte[recordSize];
        var carryLen = 0;
        var recordIndex = 0;
        long remaining = (long)records.Count * recordSize;
        var progressClock = Stopwatch.StartNew();

        foreach (var (lcn, clusters) in runs)
        {
            if (remaining <= 0)
                break;

            var runBytes = clusters * vol.BytesPerCluster;
            if (lcn < 0)
            {
                // Sparse run — $MFT is never sparse in practice; treat as empty records.
                var skipped = Math.Min(runBytes, remaining);
                recordIndex += (int)(skipped / recordSize);
                remaining -= skipped;
                carryLen = 0;
                continue;
            }

            long consumed = 0;
            while (consumed < runBytes && remaining > 0)
            {
                ct.ThrowIfCancellationRequested();

                var toRead = (int)Math.Min(buffer.Length, runBytes - consumed);
                var read = RandomAccess.Read(volume.Handle, buffer.AsSpan(0, toRead),
                    volume.BaseOffset + lcn * vol.BytesPerCluster + consumed);
                if (read <= 0)
                    throw new IOException("Unexpected end of volume while reading the MFT.");
                consumed += read;

                var pos = 0;
                if (carryLen > 0)
                {
                    // A record straddled the previous chunk boundary (possible when
                    // cluster size < record size and an extent ends mid-record).
                    var need = Math.Min(recordSize - carryLen, read);
                    Buffer.BlockCopy(buffer, 0, carry, carryLen, need);
                    carryLen += need;
                    pos = need;
                    if (carryLen == recordSize && remaining > 0)
                    {
                        if (recordIndex < records.Count)
                            ParseRecord(carry, recordIndex, records);
                        recordIndex++;
                        remaining -= recordSize;
                        carryLen = 0;
                    }
                }

                while (remaining > 0 && pos + recordSize <= read)
                {
                    if (recordIndex < records.Count)
                        ParseRecord(buffer.AsSpan(pos, recordSize), recordIndex, records);
                    recordIndex++;
                    remaining -= recordSize;
                    pos += recordSize;
                }

                if (pos < read && remaining > 0)
                {
                    carryLen = read - pos;
                    Buffer.BlockCopy(buffer, pos, carry, 0, carryLen);
                }

                if (progressClock.Elapsed >= _batchInterval)
                {
                    // Raw parse-time progress; folder/extension detail arrives with the final batch.
                    writer.TryWrite(new ScanBatch(
                        records.ParsedFiles, records.ParsedDirs, records.ParsedBytes, records.ParsedAllocatedBytes,
                        DateTimeOffset.UtcNow,
                        Array.Empty<FolderStat>(), Array.Empty<ExtStat>(), Array.Empty<FileStat>(),
                        ScanCoverage.Empty));
                    progressClock.Restart();
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Phase 2: record parsing (byte-level, unit-tested)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Applies the NTFS update sequence (fixup) array: the last two bytes of each
    /// sector-sized stride hold a sequence number and must be restored from the USA.
    /// Returns false if the record is torn/corrupt.
    /// </summary>
    internal static bool ApplyFixups(Span<byte> record)
    {
        int usaOffset = BitConverter.ToUInt16(record.Slice(4));
        int usaCount = BitConverter.ToUInt16(record.Slice(6));
        if (usaCount <= 1)
            return true;
        if (usaOffset + usaCount * 2 > record.Length || record.Length % (usaCount - 1) != 0)
            return false;

        var stride = record.Length / (usaCount - 1);
        var usn0 = record[usaOffset];
        var usn1 = record[usaOffset + 1];

        for (var i = 1; i < usaCount; i++)
        {
            var end = stride * i - 2;
            if (record[end] != usn0 || record[end + 1] != usn1)
                return false;
            record[end] = record[usaOffset + i * 2];
            record[end + 1] = record[usaOffset + i * 2 + 1];
        }

        return true;
    }

    /// <summary>
    /// Decodes an NTFS run list: each run header nibble-encodes the byte widths of a
    /// cluster count and a signed delta from the previous run's LCN. A zero offset
    /// width denotes a sparse run (returned with Lcn = -1).
    /// </summary>
    internal static List<(long Lcn, long Clusters)> ParseRunList(ReadOnlySpan<byte> data, int offset, int end)
    {
        var runs = new List<(long, long)>();
        long lcn = 0;
        end = Math.Min(end, data.Length);

        while (offset < end)
        {
            var header = data[offset++];
            if (header == 0)
                break;
            var lengthSize = header & 0xF;
            var offsetSize = header >> 4;
            if (lengthSize == 0 || offset + lengthSize + offsetSize > end)
                break;

            long clusters = 0;
            for (var i = 0; i < lengthSize; i++)
                clusters |= (long)data[offset + i] << (8 * i);
            offset += lengthSize;

            if (offsetSize == 0)
            {
                runs.Add((-1, clusters)); // sparse
                continue;
            }

            long delta = 0;
            for (var i = 0; i < offsetSize; i++)
                delta |= (long)data[offset + i] << (8 * i);
            if ((data[offset + offsetSize - 1] & 0x80) != 0)
                delta |= -1L << (8 * offsetSize); // sign-extend
            offset += offsetSize;

            lcn += delta;
            runs.Add((lcn, clusters));
        }

        return runs;
    }

    internal static void ParseRecord(Span<byte> record, int recordIndex, MftRecords records)
    {
        if (record.Length < 0x30 || BitConverter.ToUInt32(record) != 0x454C4946 /* "FILE" */)
            return;
        if (!ApplyFixups(record))
            return;

        var flags = BitConverter.ToUInt16(record.Slice(0x16));
        if ((flags & 0x1) == 0)
            return; // not in use
        var isDirectory = (flags & 0x2) != 0;
        var baseRecord = (long)(BitConverter.ToUInt64(record.Slice(0x20)) & FrnMask);

        int offset = BitConverter.ToUInt16(record.Slice(0x14));
        var bytesInUse = Math.Min((int)BitConverter.ToUInt32(record.Slice(0x18)), record.Length);

        string? bestName = null;
        var bestNamespace = byte.MaxValue;
        var parentFrn = 0L;
        long dataSize = -1;
        long allocatedSize = -1;

        // Every non-DOS $FILE_NAME is a distinct directory entry for this same file
        // — in other words, a hard link. Keeping only the "best" one loses the file
        // entirely when the scan root contains one of the other links.
        List<(int Parent, string Name)>? links = null;

        while (offset + 16 <= bytesInUse)
        {
            var type = BitConverter.ToUInt32(record.Slice(offset));
            if (type == 0xFFFFFFFF)
                break;
            var attrLen = (int)BitConverter.ToUInt32(record.Slice(offset + 4));
            if (attrLen < 16 || offset + attrLen > bytesInUse)
                break;

            var nonResident = record[offset + 8];
            var nameLength = record[offset + 9];
            var attributeFlags = BitConverter.ToUInt16(record.Slice(offset + 0x0C));

            if (type == 0x30 && nonResident == 0) // $FILE_NAME
            {
                int valueOffset = BitConverter.ToUInt16(record.Slice(offset + 0x14));
                var v = offset + valueOffset;
                if (v + 0x42 <= record.Length)
                {
                    var fileNameLength = record[v + 0x40];
                    var ns = record[v + 0x41];
                    if (v + 0x42 + fileNameLength * 2 <= record.Length)
                    {
                        var name = Encoding.Unicode.GetString(record.Slice(v + 0x42, fileNameLength * 2));
                        var parent = (long)(BitConverter.ToUInt64(record.Slice(v)) & FrnMask);

                        // Prefer Win32/POSIX names; use the 8.3 DOS name only if nothing else exists.
                        var rank = ns == 2 ? (byte)200 : ns;
                        if (rank < bestNamespace)
                        {
                            bestNamespace = rank;
                            bestName = name;
                            parentFrn = parent;
                        }

                        // A DOS name is an alias for a Win32 name in the same
                        // directory, not another link, so it is not a candidate.
                        if (ns != 2)
                        {
                            // Every entry is kept, including a second link in a
                            // directory that already has one. Collapsing those was
                            // harmless while this list only had to find *a* parent
                            // inside the scan, but it is also the hard-link count
                            // now, and a walk would have seen both entries.
                            links ??= new List<(int, string)>(2);
                            links.Add(((int)parent, name));
                        }
                    }
                }
            }
            else if (type == 0x80) // $DATA
            {
                // The unnamed stream is the file's content — its length is the
                // "Size" Explorer shows. Named streams are alternate data streams:
                // they occupy real clusters, so they count towards allocated size.
                if (nonResident == 0)
                {
                    if (nameLength == 0)
                        dataSize = BitConverter.ToUInt32(record.Slice(offset + 0x10));
                    // Resident data lives inside this MFT record and occupies no
                    // clusters of its own, so it adds nothing to allocated size.
                    allocatedSize = Math.Max(allocatedSize, 0);
                }
                else if (BitConverter.ToUInt64(record.Slice(offset + 0x10)) == 0) // LowestVcn == 0 carries the totals
                {
                    allocatedSize = Math.Max(allocatedSize, 0) + ReadAllocatedSize(record, offset, attrLen, attributeFlags);
                    if (nameLength == 0)
                        dataSize = (long)BitConverter.ToUInt64(record.Slice(offset + 0x30));
                }
            }

            offset += attrLen;
        }

        if (baseRecord != 0)
        {
            // Extension record: attributes overflowed the base record. A file's
            // streams can be split across several records, so the sizes found here
            // ADD to the base record's rather than replacing them — overwriting
            // dropped whichever streams were parsed first.
            if (baseRecord < records.Count)
            {
                if (dataSize >= 0)
                    records.Size[baseRecord] = dataSize;
                if (allocatedSize > 0)
                {
                    records.Alloc[baseRecord] += allocatedSize;
                    records.ParsedAllocatedBytes += allocatedSize;
                }
            }
            return;
        }

        records.Flags[recordIndex] = (byte)(MftRecords.InUse | (isDirectory ? MftRecords.Directory : 0));
        records.Parent[recordIndex] = (int)parentFrn;
        records.Name[recordIndex] = bestName;
        if (dataSize >= 0)
            records.Size[recordIndex] = dataSize;
        if (allocatedSize > 0)
            records.Alloc[recordIndex] += allocatedSize;

        // Only files with more than one link cost anything to remember, and they
        // are a small fraction of a volume.
        if (links is { Count: > 1 })
            records.SetLinks(recordIndex, links);

        if (isDirectory)
        {
            records.ParsedDirs++;
        }
        else
        {
            records.ParsedFiles++;
            if (dataSize > 0)
                records.ParsedBytes += dataSize;
            if (allocatedSize > 0)
                records.ParsedAllocatedBytes += allocatedSize;
        }
    }

    /// <summary>
    /// The clusters a non-resident stream actually occupies.
    ///
    /// <para>For an ordinary stream that is the <c>AllocatedSize</c> field. For a
    /// sparse or compressed stream that field describes the range the stream covers,
    /// not what is on disk — the real figure is the <c>TotalAllocatedSize</c> that
    /// NTFS appends to the header for exactly these cases. Reading the wrong one
    /// reports a 64 KB sparse file as tens of megabytes.</para>
    /// </summary>
    internal static long ReadAllocatedSize(ReadOnlySpan<byte> record, int offset, int attrLen, ushort attributeFlags)
    {
        const ushort AttributeCompressed = 0x0001;
        const ushort AttributeSparse = 0x8000;

        var isExtended = (attributeFlags & (AttributeCompressed | AttributeSparse)) != 0;
        if (isExtended && attrLen >= 0x48 && offset + 0x48 <= record.Length)
            return (long)BitConverter.ToUInt64(record.Slice(offset + 0x40)); // TotalAllocatedSize

        if (offset + 0x30 <= record.Length)
            return (long)BitConverter.ToUInt64(record.Slice(offset + 0x28)); // AllocatedSize

        return 0;
    }

    // ---------------------------------------------------------------------
    // Phase 3: in-memory aggregation
    // ---------------------------------------------------------------------

    internal static ScanBatch Aggregate(MftRecords records, string rootPath, ScanRequest request, CancellationToken ct)
    {
        var count = records.Count;
        var driveRoot = rootPath.Substring(0, 3); // "C:\"
        var rootFrn = ResolveRootFrn(records, rootPath, driveRoot);
        var scanningWholeVolume = rootFrn == RootRecordNumber;

        // No exclusions are applied by default: one MFT record is one file, so
        // hard-linked content (WinSxS above all) is already counted exactly once
        // and there is nothing to hide. Only what the caller asks for is excluded,
        // and even that is measured and reported.
        var excludeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exclude in request.Excludes)
        {
            if (!string.IsNullOrWhiteSpace(exclude))
                excludeNames.Add(exclude.Trim());
        }

        // Outside  = not under the scan root at all (not "missing" — simply not asked for).
        // Ruled    = under the root but removed by a caller-supplied exclusion, so it
        //            still has to be measured and disclosed.
        // Metafile = the filesystem's own bookkeeping. Not a file the user owns, but
        //            real occupied space, so it is measured and reported separately.
        const byte Unknown = 0, Included = 1, Outside = 2, Ruled = 3, Metafile = 4;
        var status = new byte[count];
        for (var i = 0; i < Math.Min(FirstUserRecordNumber, count); i++)
            status[i] = Metafile; // NTFS metafiles ($MFT, $LogFile, $Extend, ...)
        if (RootRecordNumber < count)
            status[RootRecordNumber] = Outside; // the volume root is a real directory, not metadata
        status[rootFrn] = Included;

        var chain = new List<int>(64);
        byte Resolve(int index)
        {
            chain.Clear();
            byte result = Outside;
            var current = index;
            for (var guard = 0; guard < 4096; guard++)
            {
                if ((uint)current >= (uint)count)
                    break;
                if (status[current] != Unknown)
                {
                    result = status[current];
                    break;
                }
                if ((records.Flags[current] & MftRecords.InUse) == 0)
                    break;
                var name = records.Name[current];
                if (name is null)
                    break;
                if (excludeNames.Contains(name))
                {
                    result = Ruled;
                    break;
                }
                chain.Add(current);
                var parent = records.Parent[current];
                if (parent == current)
                    break; // orphaned self-reference (the real root, record 5, is pre-seeded)
                current = parent;
            }
            foreach (var c in chain)
                status[c] = result;
            return result;
        }

        var dirBytes = new long[count];
        var dirAllocated = new long[count];
        var dirFiles = new long[count];
        var extensionStats = new Dictionary<string, (long Bytes, long Allocated, long Files)>();
        long totalFiles = 0, totalDirs = 0, totalBytes = 0, totalAllocated = 0;
        long excludedBytes = 0, excludedFiles = 0, excludedDirs = 0;
        long dedupHardLinks = 0, dedupBytes = 0;
        long metadataBytes = 0;

        // Bounded "largest files" collectors: min-priority queues keep the top N
        // without sorting millions of records. Two of them, because a list chosen
        // on logical size alone cannot later be re-ranked by size on disk.
        var largestCapacity = Math.Max(0, request.LargestFileCount);
        var largestByLogical = new PriorityQueue<int, long>(Math.Min(largestCapacity, 1024));
        var largestByAllocated = new PriorityQueue<int, long>(Math.Min(largestCapacity, 1024));

        // Only hard-linked files appear here, so this stays small.
        var chosenLinks = new Dictionary<int, (int Parent, string Name)>();

        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFFF) == 0)
                ct.ThrowIfCancellationRequested();

            var flags = records.Flags[i];
            if ((flags & MftRecords.InUse) == 0)
                continue;

            if ((flags & MftRecords.Directory) != 0)
            {
                if (i == rootFrn)
                    continue;
                var dirStatus = Resolve(i);
                if (dirStatus == Included)
                    totalDirs++;
                else if (dirStatus == Ruled)
                    excludedDirs++;
                continue;
            }

            var name = records.Name[i];
            if (name is null)
                continue;

            var size = records.Size[i];
            var allocated = records.Alloc[i];

            if (i < FirstUserRecordNumber || (records.Parent[i] == RootRecordNumber && name.Length > 0 && name[0] == '$'))
            {
                // NTFS's own metadata ($MFT, $LogFile, $Bitmap, $Secure, ...). It is
                // real occupied space on the volume, so it is reported — but only
                // when the whole volume is what was asked for. It is not "missing"
                // from a scan of C:\Users, it was never part of it.
                //
                // Only the allocated figure may be used here. Falling back to the
                // logical size when nothing is allocated counted $BadClus — a sparse
                // stream that spans the entire volume and occupies no clusters at all
                // — as if the whole disk were metadata, which reported a 465 GB
                // volume as having ~469 GB of "excluded" bytes. A metafile with no
                // allocation is either sparse (no clusters) or resident inside $MFT,
                // whose own allocation is already counted here.
                if (scanningWholeVolume && allocated > 0)
                    metadataBytes += allocated;
                continue;
            }

            // A hard-linked file is reachable through several directories. Attribute
            // it to a link that lies inside the scan, otherwise scanning a folder
            // that holds one of the other links would drop the file entirely and
            // still call the result complete.
            var parent = records.Parent[i];
            if (records.HasMultipleLinks(i))
            {
                var chosen = ChooseLink(records, i, Resolve, Included);
                if (chosen is null)
                {
                    // No link inside the scan; is any of them merely excluded by rule?
                    if (records.GetLinks(i).Any(link => Resolve(link.Parent) == Ruled))
                    {
                        excludedFiles++;
                        excludedBytes += size;
                    }
                    continue;
                }
                parent = chosen.Value.Parent;
                name = chosen.Value.Name;
                // Remember it: the reported path has to name the link the file was
                // counted under, not whichever link the parser happened to prefer.
                chosenLinks[i] = chosen.Value;

                // This file is about to be counted once, under the link just chosen.
                // Its other links inside the scan are the sightings a directory walk
                // would have had to discard, and they are what the walker reports as
                // deduplicated. A bare 0 made describeCoverage skip the disclosure
                // altogether - it only speaks above zero - so a fast scan said
                // nothing about links where a walk reports tens of thousands.
                var linksInScan = 0;
                foreach (var link in records.GetLinks(i))
                {
                    if (Resolve(link.Parent) == Included)
                        linksInScan++;
                }

                if (linksInScan > 1)
                {
                    dedupHardLinks += linksInScan - 1;
                    dedupBytes += (linksInScan - 1) * size;   // logical, as the walker counts it
                }
            }

            var parentStatus = Resolve(parent);
            if (parentStatus == Ruled)
            {
                excludedFiles++;
                excludedBytes += size;
                continue;
            }
            if (parentStatus == Metafile)
            {
                // Files inside a metadata directory — above all $Extend\$UsnJrnl,
                // whose change journal is routinely a gigabyte or more. They used to
                // fall through the "not under the scan root" branch and disappear
                // from every total, which widened the unexplained gap between the
                // scan and the volume's used space.
                if (scanningWholeVolume && allocated > 0)
                    metadataBytes += allocated;
                continue;
            }
            if (parentStatus != Included)
                continue;

            totalFiles++;
            totalBytes += size;
            totalAllocated += allocated;

            if (largestCapacity > 0)
            {
                OfferLargest(largestByLogical, i, size, largestCapacity);
                OfferLargest(largestByAllocated, i, allocated, largestCapacity);
            }

            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension.Length == 0)
                extension = "<no extension>";
            extensionStats[extension] = extensionStats.TryGetValue(extension, out var e)
                ? (e.Bytes + size, e.Allocated + allocated, e.Files + 1)
                : (size, allocated, 1);

            // Recursive folder totals: credit every ancestor up to the scan root.
            var current = parent;
            for (var guard = 0; guard < 4096 && (uint)current < (uint)count; guard++)
            {
                dirBytes[current] += size;
                dirAllocated[current] += allocated;
                dirFiles[current]++;
                if (current == rootFrn)
                    break;
                var next = records.Parent[current];
                if (next == current)
                    break;
                current = next;
            }
        }

        var pathCache = new Dictionary<int, string>();
        string BuildPath(int index)
        {
            if (index == RootRecordNumber)
                return driveRoot.TrimEnd('\\');
            if (pathCache.TryGetValue(index, out var cached))
                return cached;
            var parent = records.Parent[index];
            var path = (uint)parent < (uint)count && parent != index
                ? BuildPath(parent) + "\\" + records.Name[index]
                : driveRoot.TrimEnd('\\') + "\\" + records.Name[index];
            pathCache[index] = path;
            return path;
        }

        // BuildPath keeps drive roots trimmed ("C:") so that appending a separator
        // for children does not produce "C:\\Windows". The paths handed out must use
        // the canonical form instead, or an index lookup for "C:\" misses.
        string OutputPath(int index) => index == RootRecordNumber ? driveRoot : BuildPath(index);

        // The full folder index backs drill-down: every folder inside the scan,
        // with the recursive totals already computed above.
        var allFolders = new List<FolderStat>(Math.Min(count, 1 << 16));
        for (var i = 0; i < count; i++)
        {
            if (status[i] != Included)
                continue;
            if ((records.Flags[i] & MftRecords.Directory) == 0)
                continue;
            allFolders.Add(new FolderStat(OutputPath(i), dirBytes[i], dirAllocated[i], dirFiles[i]));
        }

        // A hard-linked file was counted under whichever link falls inside the scan,
        // so that is the path to report. Reconstructing it from the parser's
        // preferred name would show — and open — a path outside the scanned folder.
        string FilePath(int index) =>
            chosenLinks.TryGetValue(index, out var link)
                ? OutputPath(link.Parent) + "\\" + link.Name
                : OutputPath(index);

        var topFolders = Largest.ByBothBases(
            allFolders.Where(f => !string.Equals(f.Path, rootPath, StringComparison.OrdinalIgnoreCase)).ToList(),
            f => f.Bytes,
            f => f.AllocatedBytes,
            f => f.Path,
            100);

        var topExtensions = Largest.ByBothBases(
            extensionStats
                .Select(kvp => new ExtStat(kvp.Key, kvp.Value.Bytes, kvp.Value.Allocated, kvp.Value.Files))
                .ToList(),
            e => e.Bytes,
            e => e.AllocatedBytes,
            e => e.Extension,
            50);

        var largestFiles = Largest.ByBothBases(
            largestByLogical.UnorderedItems
                .Select(item => item.Element)
                .Concat(largestByAllocated.UnorderedItems.Select(item => item.Element))
                .Distinct()
                .Select(index => new FileStat(FilePath(index), records.Size[index], records.Alloc[index]))
                .ToList(),
            f => f.Bytes,
            f => f.AllocatedBytes,
            f => f.Path,
            largestCapacity);

        // Only caller-supplied exclusions belong here. NTFS's own structures are not
        // an "excluded folder" — they are reported through FilesystemMetadataBytes.
        var excludedRoots = excludeNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(25).ToList();

        var coverage = new ScanCoverage(
            ExcludedBytes: excludedBytes,
            ExcludedFiles: excludedFiles,
            ExcludedDirectories: excludedDirs,
            UnreadableDirectories: 0,   // the MFT is read whole; nothing is skipped for permissions
            SkippedReparsePoints: 0,    // junctions have their own records and are never followed
            DeduplicatedHardLinks: dedupHardLinks,
            DeduplicatedBytes: dedupBytes,
            ExcludedRoots: excludedRoots,
            UnreadableSamples: Array.Empty<string>(),
            CountsHardLinksOnce: true,  // one MFT record is one file, however many links point at it
            AllocatedSizeMeasured: true,
            FilesystemMetadataBytes: metadataBytes);

        var index = new ScanIndex(rootPath, allFolders, largestFiles);

        return new ScanBatch(
            totalFiles, totalDirs, totalBytes, totalAllocated,
            DateTimeOffset.UtcNow,
            topFolders, topExtensions, largestFiles,
            coverage, index);
    }

    private static void OfferLargest(PriorityQueue<int, long> heap, int index, long size, int capacity)
    {
        if (heap.Count < capacity)
            heap.Enqueue(index, size);
        else if (heap.TryPeek(out _, out var smallest) && size > smallest)
            heap.DequeueEnqueue(index, size);
    }

    /// <summary>
    /// Picks the directory entry to attribute a hard-linked file to: the first link
    /// whose parent is inside the scan. Returns null when none of them is.
    /// </summary>
    private static (int Parent, string Name)? ChooseLink(
        MftRecords records,
        int recordIndex,
        Func<int, byte> resolve,
        byte included)
    {
        foreach (var link in records.GetLinks(recordIndex))
        {
            if (resolve(link.Parent) == included)
                return link;
        }
        return null;
    }

    private static int ResolveRootFrn(MftRecords records, string rootPath, string driveRoot)
    {
        if (string.Equals(rootPath, driveRoot, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rootPath + "\\", driveRoot, StringComparison.OrdinalIgnoreCase))
            return RootRecordNumber;

        var segments = rootPath.Substring(driveRoot.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var lastSegment = segments[^1];

        for (var i = FirstUserRecordNumber; i < records.Count; i++)
        {
            if ((records.Flags[i] & (MftRecords.InUse | MftRecords.Directory)) != (MftRecords.InUse | MftRecords.Directory))
                continue;
            if (!string.Equals(records.Name[i], lastSegment, StringComparison.OrdinalIgnoreCase))
                continue;

            // Candidate: verify the full ancestor chain spells out the requested path.
            var current = i;
            var matched = true;
            for (var s = segments.Length - 1; s >= 0; s--)
            {
                if ((uint)current >= (uint)records.Count ||
                    !string.Equals(records.Name[current], segments[s], StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
                current = records.Parent[current];
            }
            if (matched && current == RootRecordNumber)
                return i;
        }

        throw new DirectoryNotFoundException($"Could not locate '{rootPath}' in the MFT.");
    }

    // ---------------------------------------------------------------------
    // Raw volume access
    // ---------------------------------------------------------------------

    internal sealed class MftRecords
    {
        public const byte InUse = 0x1;
        public const byte Directory = 0x2;

        public readonly int Count;
        /// <summary>Logical length of the unnamed $DATA stream — Explorer's "Size".</summary>
        public readonly long[] Size;
        /// <summary>Clusters allocated to all $DATA streams — Explorer's "Size on disk".</summary>
        public readonly long[] Alloc;
        public readonly int[] Parent;
        public readonly string?[] Name;
        public readonly byte[] Flags;

        /// <summary>
        /// Every directory entry pointing at a multiply-linked file, keyed by record.
        /// Only hard-linked files appear here, so on a typical volume this holds a
        /// few tens of thousands of entries out of millions of records.
        /// </summary>
        private Dictionary<int, List<(int Parent, string Name)>>? _links;

        // Raw counters for parse-time progress reporting
        public long ParsedFiles;
        public long ParsedDirs;
        public long ParsedBytes;
        public long ParsedAllocatedBytes;

        public MftRecords(int count)
        {
            Count = count;
            Size = new long[count];
            Alloc = new long[count];
            Parent = new int[count];
            Name = new string?[count];
            Flags = new byte[count];
        }

        public void SetLinks(int recordIndex, List<(int Parent, string Name)> links)
        {
            _links ??= new Dictionary<int, List<(int, string)>>();
            _links[recordIndex] = links;
        }

        /// <summary>
        /// All directory entries for a record, primary first. A file with a single
        /// link returns just that one, allocating nothing.
        /// </summary>
        public IReadOnlyList<(int Parent, string Name)> GetLinks(int recordIndex)
        {
            if (_links is not null && _links.TryGetValue(recordIndex, out var links))
                return links;
            return new[] { (Parent[recordIndex], Name[recordIndex] ?? string.Empty) };
        }

        public bool HasMultipleLinks(int recordIndex) => _links?.ContainsKey(recordIndex) == true;
    }

    private readonly record struct VolumeData(int BytesPerCluster, int RecordSize, long MftValidDataLength, long MftStartLcn);

    /// <summary>
    /// Where the raw reads go. Normally the volume device. Where that device
    /// refuses them, the physical disk underneath, with <see cref="BaseOffset"/>
    /// set to the byte offset at which the volume's partition starts.
    /// </summary>
    private sealed class RawVolume : IDisposable
    {
        public RawVolume(SafeFileHandle handle, long baseOffset, bool viaPhysicalDisk)
        {
            Handle = handle;
            BaseOffset = baseOffset;
            ViaPhysicalDisk = viaPhysicalDisk;
        }

        public SafeFileHandle Handle { get; }
        public long BaseOffset { get; }
        public bool ViaPhysicalDisk { get; }

        public void Dispose() => Handle.Dispose();
    }

    private enum RawOpenResult
    {
        Ok,
        CannotOpen,     // no handle at all, which on a volume device means no admin rights
        NoVolumeData,   // opened, but not an NTFS volume we can describe
        Refused,        // both devices opened and described themselves, and both refused to be read
    }

    /// <summary>
    /// Opens something the master file table can actually be read from.
    ///
    /// The volume device is tried first. On some machines it accepts the handle and
    /// answers every FSCTL, yet fails each read with ERROR_NOT_SUPPORTED - a filter
    /// driver on the volume stack, and nothing in the refusal says which or why.
    /// The physical disk is a different device stack and is frequently not filtered,
    /// so the same bytes can be read from there instead, offset by where the
    /// partition starts. Treating the volume's refusal as the end of the story cost
    /// this scanner its headline feature on every machine with such a driver.
    /// </summary>
    private static RawOpenResult OpenForReading(char driveLetter, out RawVolume? raw, out VolumeData vol)
    {
        raw = null;
        vol = default;

        var volume = OpenVolume(driveLetter);
        if (volume.IsInvalid)
        {
            volume.Dispose();
            return RawOpenResult.CannotOpen;
        }

        if (!TryGetVolumeData(volume, out vol))
        {
            volume.Dispose();
            return RawOpenResult.NoVolumeData;
        }

        var direct = new RawVolume(volume, 0, viaPhysicalDisk: false);
        if (ReadsRecordZero(direct, vol))
        {
            raw = direct;
            return RawOpenResult.Ok;
        }

        // Only the read was blocked, so the volume handle can still say which disk
        // and which partition this is.
        var located = TryGetSingleDiskExtent(volume, out var diskNumber, out var partitionOffset);
        volume.Dispose();
        if (!located)
            return RawOpenResult.Refused;

        var disk = CreateFile($@"\\.\PhysicalDrive{diskNumber}", 0x80000000, 0x3,
            IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (disk.IsInvalid)
        {
            disk.Dispose();
            return RawOpenResult.Refused;
        }

        var viaDisk = new RawVolume(disk, partitionOffset, viaPhysicalDisk: true);
        if (ReadsRecordZero(viaDisk, vol))
        {
            raw = viaDisk;
            return RawOpenResult.Ok;
        }

        viaDisk.Dispose();
        return RawOpenResult.Refused;
    }

    /// <summary>
    /// A read that lands on a real MFT record. Reading the right number of bytes is
    /// not enough on the physical-disk path: a wrong partition offset reads
    /// something, just not the file table.
    /// </summary>
    private static bool ReadsRecordZero(RawVolume raw, VolumeData vol)
    {
        return TryReadFirstRecord(raw, vol, out var first)
            && BitConverter.ToUInt32(first.AsSpan(0, vol.RecordSize)) == FileRecordMagic;
    }

    /// <summary>
    /// The disk and byte offset the volume occupies. A volume spanning several
    /// extents has no single offset, so it gets no physical-disk fallback.
    /// </summary>
    private static bool TryGetSingleDiskExtent(SafeFileHandle volume, out int diskNumber, out long startingOffset)
    {
        const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        diskNumber = 0;
        startingOffset = 0;

        var buffer = new byte[1024];
        if (!DeviceIoControl(volume, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0,
                buffer, buffer.Length, out var returned, IntPtr.Zero) || returned < 32)
            return false;

        // VOLUME_DISK_EXTENTS: the count at 0, then DISK_EXTENT[] from offset 8,
        // each one a DWORD disk number padded out to an 8-byte-aligned offset pair.
        if (BitConverter.ToInt32(buffer, 0) != 1)
            return false;

        diskNumber = BitConverter.ToInt32(buffer, 8);
        startingOffset = BitConverter.ToInt64(buffer, 16);
        return diskNumber >= 0 && startingOffset >= 0;
    }

    private static SafeFileHandle OpenVolume(char driveLetter)
    {
        return CreateFile(
            $@"\\.\{char.ToUpperInvariant(driveLetter)}:",
            0x80000000, // GENERIC_READ
            0x3,        // FILE_SHARE_READ | FILE_SHARE_WRITE
            IntPtr.Zero,
            3,          // OPEN_EXISTING
            0,
            IntPtr.Zero);
    }

    private static bool TryGetVolumeData(SafeFileHandle volume, out VolumeData data)
    {
        const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;
        var buffer = new byte[96];
        if (!DeviceIoControl(volume, FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, buffer, buffer.Length, out var returned, IntPtr.Zero)
            || returned < buffer.Length)
        {
            data = default;
            return false;
        }

        data = new VolumeData(
            BytesPerCluster: BitConverter.ToInt32(buffer, 44),
            RecordSize: BitConverter.ToInt32(buffer, 48),
            MftValidDataLength: BitConverter.ToInt64(buffer, 56),
            MftStartLcn: BitConverter.ToInt64(buffer, 64));
        return data.BytesPerCluster > 0 && data.RecordSize > 0 && data.MftValidDataLength > 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);
}
