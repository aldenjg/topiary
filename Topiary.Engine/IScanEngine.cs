using System;
using System.Collections.Generic;
using System.Threading;

namespace Topiary.Engine;

public interface IScanEngine
{
    IAsyncEnumerable<ScanBatch> ScanAsync(ScanRequest request, CancellationToken ct = default);
}

/// <summary>
/// Which size a caller cares about. Both are always measured; this only selects
/// what the UI treats as "the" number.
///
/// <para><b>Logical</b> is the file's length — what Explorer calls "Size" and what
/// you would get by reading the file end to end.</para>
///
/// <para><b>Allocated</b> is the space the volume actually hands to the file — what
/// Explorer calls "Size on disk". It differs from logical size for sparse files
/// (smaller), NTFS-compressed files (smaller), cloud placeholders such as OneDrive
/// Files On-Demand (near zero until hydrated), and small files that fit inside
/// their MFT record (reported as zero, because they consume no clusters), and it
/// rounds every other file up to a whole number of clusters (larger).</para>
/// </summary>
public enum SizeBasis
{
    Logical = 0,
    Allocated = 1,
}

public sealed record ScanRequest(
    string RootPath,
    IReadOnlyList<string> Excludes,
    int MaxDegreeOfParallelism = 0,
    bool IncludeTimestamps = false,
    // Count a file with several hard links only the first time it is seen.
    // Without this the Win32 walker reports C:\Windows\WinSxS as tens of GB that
    // are in truth shared with System32. Costs roughly 40 bytes per file of RAM.
    // The MFT engine is inherently link-aware and ignores this flag.
    bool DeduplicateHardLinks = true,
    // How many individual largest files to retain per size basis. Candidates are
    // kept by logical size AND by allocated size, so switching the UI between them
    // cannot reveal a list that was already filtered by the other measure. The
    // returned list is the union of the two, so it holds up to twice this many.
    int LargestFileCount = 500
);

/// <summary>
/// What the reported totals do and do not cover. Every byte the engine chose not
/// to count lands in exactly one of these buckets, so a caller can always state
/// how complete a scan is instead of implying it saw everything.
/// </summary>
public sealed record ScanCoverage(
    long ExcludedBytes,
    long ExcludedFiles,
    long ExcludedDirectories,
    long UnreadableDirectories,
    long SkippedReparsePoints,
    long DeduplicatedHardLinks,
    long DeduplicatedBytes,
    IReadOnlyList<string> ExcludedRoots,
    IReadOnlyList<string> UnreadableSamples,
    bool CountsHardLinksOnce,
    bool AllocatedSizeMeasured,
    // Space the filesystem spends on its own bookkeeping ($MFT, $LogFile, $Bitmap,
    // $Extend\$UsnJrnl, ...). It is occupied space on the volume but belongs to no
    // file the user can see, so it is disclosed separately rather than folded into
    // ExcludedBytes — an exclusion is something the *caller* asked to leave out.
    // Only meaningful when the scan root was a whole volume and the engine can see
    // the filesystem's internals; the directory walker always reports 0.
    long FilesystemMetadataBytes = 0
)
{
    public static ScanCoverage Empty { get; } = new(
        0, 0, 0, 0, 0, 0, 0,
        Array.Empty<string>(), Array.Empty<string>(),
        CountsHardLinksOnce: false,
        AllocatedSizeMeasured: false);

    /// <summary>
    /// True when nothing the caller asked for was excluded, unreadable, or skipped.
    /// Filesystem metadata is not a gap in what was asked for, so it does not make
    /// a scan incomplete — it is reported through <see cref="FilesystemMetadataBytes"/>.
    /// </summary>
    public bool IsComplete =>
        ExcludedBytes == 0 && ExcludedDirectories == 0 &&
        UnreadableDirectories == 0 && SkippedReparsePoints == 0;
}

public sealed record ScanBatch(
    long FilesScanned,
    long DirsScanned,
    long BytesTotal,
    long AllocatedBytesTotal,
    DateTimeOffset Timestamp,
    IReadOnlyList<FolderStat> TopFolders,
    IReadOnlyList<ExtStat> ByExtensionTopN,
    IReadOnlyList<FileStat> LargestFiles,
    ScanCoverage Coverage,
    // Non-null only on the final batch: the complete folder index that backs
    // drill-down. Intermediate batches leave it null so streaming stays cheap.
    IScanIndex? Index = null
);

/// <summary>
/// A folder's recursive totals.
///
/// <para><paramref name="Measured"/> is false when the scan never reached this
/// folder — it was excluded, unreadable, outside the scan root, or created after
/// the scan. Such a folder has no size, which is a different statement from
/// "this folder is empty", and the UI must not render the two the same way.</para>
/// </summary>
public sealed record FolderStat(
    string Path,
    long Bytes,
    long AllocatedBytes,
    long FileCount,
    bool Measured = true);
public sealed record ExtStat(string Extension, long Bytes, long AllocatedBytes, long FileCount);
public sealed record FileStat(string Path, long Bytes, long AllocatedBytes);

/// <summary>
/// Recursive folder totals for every folder the scan covered. Kept alive after a
/// scan so drill-down can answer "how big is this child subtree?" without
/// re-walking the volume.
/// </summary>
public interface IScanIndex
{
    string RootPath { get; }

    /// <summary>Number of folders in the index.</summary>
    int FolderCount { get; }

    /// <summary>Recursive totals for a folder, or null if the scan never reached it.</summary>
    FolderStat? TryGetFolder(string path);

    /// <summary>
    /// The largest individual files seen, biggest logical size first. Contains the
    /// top entries by both size bases, so a caller ranking by allocated size is not
    /// choosing from a list that was already narrowed by logical size.
    /// </summary>
    IReadOnlyList<FileStat> LargestFiles { get; }

    /// <summary>Every folder in the index. Used to hand the index across a process boundary.</summary>
    IEnumerable<FolderStat> Folders { get; }
}
