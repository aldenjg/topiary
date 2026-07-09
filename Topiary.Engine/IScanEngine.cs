using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Topiary.Engine;

public interface IScanEngine
{
    IAsyncEnumerable<ScanBatch> ScanAsync(ScanRequest request, CancellationToken ct = default);
}

public sealed record ScanRequest(
    string RootPath,
    IReadOnlyList<string> Excludes,
    int MaxDegreeOfParallelism = 0,
    bool IncludeTimestamps = false
);

public sealed record ScanBatch(
    long FilesScanned,
    long DirsScanned,
    long BytesTotal,
    DateTimeOffset Timestamp,
    IReadOnlyList<FolderStat> TopFolders,
    IReadOnlyList<ExtStat> ByExtensionTopN
);

public sealed record FolderStat(string Path, long Bytes, long FileCount);
public sealed record ExtStat(string Extension, long Bytes, long FileCount);