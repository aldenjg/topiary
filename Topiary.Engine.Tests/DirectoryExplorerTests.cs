using Topiary.Engine;
using TempDir = Topiary.Engine.Tests.Win32WalkerEngineTests.TempDir;

namespace Topiary.Engine.Tests;

/// <summary>
/// Drill-down is the workflow the app was missing: "this folder is huge" is only
/// useful if you can then ask "which part of it?".
/// </summary>
public class DirectoryExplorerTests
{
    [Fact]
    public async Task List_ReturnsChildFoldersWithRecursiveSizesFromTheScan()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\b.bin", 200);
        tmp.WriteFile(@"sub\deep\c.txt", 300);
        tmp.WriteFile("loose.txt", 50);

        var index = (await Scan(tmp.Path)).Index;

        var listing = DirectoryExplorer.List(tmp.Path, index);

        Assert.Null(listing.Error);
        var sub = Assert.Single(listing.Folders);
        Assert.EndsWith(@"\sub", sub.Path);
        Assert.Equal(500, sub.Bytes); // recursive: includes deep\c.txt
        Assert.Equal(2, sub.FileCount);

        var file = Assert.Single(listing.Files);
        Assert.EndsWith(@"\loose.txt", file.Path);
        Assert.Equal(50, file.Bytes);
        Assert.Equal(50, listing.DirectFileBytes);
    }

    [Fact]
    public async Task List_DrillsIntoAChildAndOffersTheWayBackUp()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\deep\c.txt", 300);

        var index = (await Scan(tmp.Path)).Index;

        var sub = DirectoryExplorer.List(Path.Combine(tmp.Path, "sub"), index);
        Assert.Equal(tmp.Path, sub.ParentPath);
        Assert.Single(sub.Folders);

        // Drill-up stops at the scan root rather than wandering out of the scan.
        var root = DirectoryExplorer.List(tmp.Path, index);
        Assert.Null(root.ParentPath);
    }

    [Fact]
    public async Task List_SortsBySizeDescending()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"small\x.bin", 10);
        tmp.WriteFile(@"large\y.bin", 9000);
        tmp.WriteFile(@"medium\z.bin", 500);
        tmp.WriteFile("tiny.txt", 1);
        tmp.WriteFile("chunky.bin", 4000);

        var index = (await Scan(tmp.Path)).Index;
        var listing = DirectoryExplorer.List(tmp.Path, index);

        Assert.Equal(new[] { 9000L, 500L, 10L }, listing.Folders.Select(f => f.Bytes));
        Assert.Equal(new[] { 4000L, 1L }, listing.Files.Select(f => f.Bytes));
    }

    [Fact]
    public void List_ReportsMissingFolderAsAnErrorRatherThanEmptyResults()
    {
        var listing = DirectoryExplorer.List(@"C:\topiary-does-not-exist-98765", index: null);

        Assert.NotNull(listing.Error);
        Assert.Empty(listing.Folders);
        Assert.Empty(listing.Files);
    }

    [Fact]
    public void List_WithoutAnIndex_MarksEveryFolderUnmeasured()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\b.bin", 200);

        var listing = DirectoryExplorer.List(tmp.Path, index: null);

        Assert.Null(listing.Error);
        var sub = Assert.Single(listing.Folders);
        Assert.Equal(0, sub.Bytes);
        Assert.False(sub.Measured); // unknown — not guessed, and not "empty"
    }

    [Fact]
    public async Task UnscannedFoldersAreMarkedUnmeasuredRatherThanZero()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"scanned\a.bin", 500);

        var index = (await Scan(tmp.Path)).Index;

        // Created after the scan, so the index knows nothing about it.
        tmp.CreateDirectory("appeared-later");

        var listing = DirectoryExplorer.List(tmp.Path, index);

        var scanned = Assert.Single(listing.Folders, f => f.Path.EndsWith(@"\scanned", StringComparison.OrdinalIgnoreCase));
        Assert.True(scanned.Measured);
        Assert.Equal(500, scanned.Bytes);

        // "Not scanned" and "empty" are different statements and the UI renders
        // them differently; reporting zero for both would make the wrong one.
        var unknown = Assert.Single(listing.Folders, f => f.Path.EndsWith(@"\appeared-later", StringComparison.OrdinalIgnoreCase));
        Assert.False(unknown.Measured);
    }

    [Fact]
    public async Task GenuinelyEmptyScannedFolderIsStillMeasured()
    {
        using var tmp = new TempDir();
        tmp.CreateDirectory("empty");
        tmp.WriteFile("a.bin", 10);

        var index = (await Scan(tmp.Path)).Index;
        var listing = DirectoryExplorer.List(tmp.Path, index);

        var empty = Assert.Single(listing.Folders, f => f.Path.EndsWith(@"\empty", StringComparison.OrdinalIgnoreCase));
        Assert.True(empty.Measured); // the scan reached it; it really does hold nothing
        Assert.Equal(0, empty.Bytes);
    }

    [Fact]
    public async Task List_TruncatesHugeDirectoriesAndSaysSo()
    {
        using var tmp = new TempDir();
        // Sizes chosen so each file occupies a different number of clusters: both
        // orderings then agree, and the union of the two is the same ten entries.
        // (Files of a few hundred bytes would all be resident and report zero on
        // disk, which is a real behaviour but not what this test is about.)
        for (var i = 0; i < 30; i++)
            tmp.WriteFile($"f{i}.bin", (i + 1) * 8192);

        var index = (await Scan(tmp.Path)).Index;
        var listing = DirectoryExplorer.List(tmp.Path, index, maxEntries: 10);

        Assert.Equal(10, listing.Files.Count);
        Assert.Equal(20, listing.TruncatedEntries);
        Assert.Equal(30 * 8192L, listing.Files[0].Bytes); // biggest first
    }

    [SkippableFact]
    public async Task List_TruncationKeepsTheBiggestOnDiskToo()
    {
        using var tmp = new TempDir();

        // Long but nearly empty, the way a virtual disk image looks.
        for (var i = 0; i < 12; i++)
            tmp.WriteSparseFile($"sparse{i}.bin", logicalBytes: 8_000_000 + i);

        // Shorter, but genuinely occupying the disk.
        tmp.WriteFile("solid.bin", 900_000);

        var index = (await Scan(tmp.Path)).Index;
        var listing = DirectoryExplorer.List(tmp.Path, index, maxEntries: 4);

        Skip.If(
            listing.Files.All(f => f.Bytes == f.AllocatedBytes),
            "This volume does not support sparse files, so there is nothing to distinguish.");

        // By length alone "solid.bin" ranks 13th and would have been trimmed away
        // before the user could sort by size on disk.
        Assert.Contains(listing.Files, f => f.Path.EndsWith(@"\solid.bin", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<ScanBatch> Scan(string path)
    {
        var engine = new Win32WalkerEngine();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(new ScanRequest(path, Array.Empty<string>()), cts.Token))
            final = batch;

        Assert.NotNull(final);
        return final!;
    }
}
