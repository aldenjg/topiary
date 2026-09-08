using Topiary.Engine;

namespace Topiary.Engine.Tests;

/// <summary>
/// Drill-down is a lookup in this index, so a path that is spelled two ways must
/// not become two entries — or one of the spellings silently returns "unknown".
/// </summary>
public class ScanIndexTests
{
    [Fact]
    public void DriveRootIsTheSameFolderHoweverItIsSpelled()
    {
        // The MFT reader builds paths with the root trimmed to "C:" so that child
        // paths do not come out as "C:\\Windows"; the walker uses "C:\". Both have
        // to resolve to the same entry.
        var index = new ScanIndex(
            @"C:\",
            new[] { new FolderStat(@"C:", 100, 200, 3) },
            Array.Empty<FileStat>());

        Assert.NotNull(index.TryGetFolder(@"C:\"));
        Assert.NotNull(index.TryGetFolder(@"C:"));
        Assert.Equal(200, index.TryGetFolder(@"C:\")!.AllocatedBytes);
        Assert.Equal(@"C:\", index.RootPath);
    }

    [Fact]
    public void TrailingSeparatorsDoNotCreateDuplicates()
    {
        var index = new ScanIndex(
            @"C:\",
            new[]
            {
                new FolderStat(@"C:\Windows", 10, 20, 1),
                new FolderStat(@"C:\Windows\", 10, 20, 1),
            },
            Array.Empty<FileStat>());

        Assert.Equal(1, index.FolderCount);
        Assert.NotNull(index.TryGetFolder(@"C:\Windows"));
        Assert.NotNull(index.TryGetFolder(@"C:\Windows\"));
    }

    [Fact]
    public void LookupsAreCaseInsensitive()
    {
        var index = new ScanIndex(
            @"C:\",
            new[] { new FolderStat(@"C:\Users\Someone", 1, 2, 3) },
            Array.Empty<FileStat>());

        Assert.NotNull(index.TryGetFolder(@"c:\users\someone"));
    }

    [Fact]
    public void UnscannedFoldersReportNothingRatherThanZero()
    {
        var index = new ScanIndex(@"C:\", Array.Empty<FolderStat>(), Array.Empty<FileStat>());

        // Null means "the scan never reached here", which the caller renders
        // differently from a folder that really is empty.
        Assert.Null(index.TryGetFolder(@"C:\Nowhere"));
    }
}
