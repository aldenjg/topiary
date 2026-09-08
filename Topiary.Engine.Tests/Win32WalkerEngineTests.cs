using System.Diagnostics;
using Topiary.Engine;

namespace Topiary.Engine.Tests;

public class Win32WalkerEngineTests
{
    [Fact]
    public void ScanRequest_WithValidPath_ShouldCreateCorrectly()
    {
        var path = @"C:\test";
        var excludes = new[] { "node_modules", ".git" };

        var request = new ScanRequest(path, excludes);

        Assert.Equal(path, request.RootPath);
        Assert.Equal(excludes, request.Excludes);
        Assert.Equal(0, request.MaxDegreeOfParallelism);
        Assert.False(request.IncludeTimestamps);
        Assert.True(request.DeduplicateHardLinks);
    }

    [Fact]
    public void ScanRequest_WithCustomSettings_ShouldSetCorrectly()
    {
        var request = new ScanRequest(@"C:\test", new[] { "temp" }, 4, true, DeduplicateHardLinks: false, LargestFileCount: 25);

        Assert.Equal(4, request.MaxDegreeOfParallelism);
        Assert.True(request.IncludeTimestamps);
        Assert.False(request.DeduplicateHardLinks);
        Assert.Equal(25, request.LargestFileCount);
    }

    [Fact]
    public void FolderStat_Creation_ShouldSetPropertiesCorrectly()
    {
        var folderStat = new FolderStat(@"C:\test\folder", 1024L, 4096L, 5L);

        Assert.Equal(@"C:\test\folder", folderStat.Path);
        Assert.Equal(1024L, folderStat.Bytes);
        Assert.Equal(4096L, folderStat.AllocatedBytes);
        Assert.Equal(5L, folderStat.FileCount);
    }

    [Fact]
    public void ExtStat_Creation_ShouldSetPropertiesCorrectly()
    {
        var extStat = new ExtStat(".txt", 2048L, 4096L, 10L);

        Assert.Equal(".txt", extStat.Extension);
        Assert.Equal(2048L, extStat.Bytes);
        Assert.Equal(4096L, extStat.AllocatedBytes);
        Assert.Equal(10L, extStat.FileCount);
    }

    [Fact]
    public void ScanCoverage_Empty_IsComplete()
    {
        Assert.True(ScanCoverage.Empty.IsComplete);
    }

    [Fact]
    public async Task ScanAsync_WithInvalidPath_ThrowsDirectoryNotFound()
    {
        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(@"C:\topiary-test-nonexistent-path-12345", Array.Empty<string>());

        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () =>
        {
            await foreach (var _ in engine.ScanAsync(request)) { }
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ScanAsync_WithEmptyPath_ThrowsArgumentException(string path)
    {
        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(path, Array.Empty<string>());

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in engine.ScanAsync(request)) { }
        });
    }

    [Fact]
    public async Task ScanAsync_CompletesWithoutCancellation_AndReportsExactTotals()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);
        tmp.WriteFile(@"sub\b.bin", 200);
        tmp.WriteFile(@"sub\deep\c.txt", 300);

        var final = await ScanToCompletion(tmp.Path);

        Assert.Equal(3, final.FilesScanned);
        Assert.Equal(2, final.DirsScanned); // sub, sub\deep
        Assert.Equal(600, final.BytesTotal);
    }

    [Fact]
    public async Task ScanAsync_FolderSizesAreRecursive()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\b.bin", 200);
        tmp.WriteFile(@"sub\deep\c.txt", 300);

        var final = await ScanToCompletion(tmp.Path);

        // "sub" must include its descendant "deep", and the scan root itself is excluded.
        var sub = Assert.Single(final.TopFolders, f => f.Path.EndsWith(@"\sub", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(500, sub.Bytes);
        Assert.Equal(2, sub.FileCount);

        var deep = Assert.Single(final.TopFolders, f => f.Path.EndsWith(@"\deep", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(300, deep.Bytes);

        Assert.DoesNotContain(final.TopFolders, f => string.Equals(f.Path, tmp.Path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_AggregatesExtensions()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);
        tmp.WriteFile(@"sub\c.TXT", 300); // extension matching is case-insensitive
        tmp.WriteFile(@"sub\b.bin", 200);
        tmp.WriteFile("noext", 50);

        var final = await ScanToCompletion(tmp.Path);

        var txt = Assert.Single(final.ByExtensionTopN, e => e.Extension == ".txt");
        Assert.Equal(400, txt.Bytes);
        Assert.Equal(2, txt.FileCount);

        var noext = Assert.Single(final.ByExtensionTopN, e => e.Extension == "<no extension>");
        Assert.Equal(50, noext.Bytes);
    }

    // ------------------------------------------------------------------
    // Coverage: nothing is dropped without being reported
    // ------------------------------------------------------------------

    [Fact]
    public async Task ScanAsync_AppliesNoExclusionsByDefault()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"node_modules\dep.js", 400);
        tmp.WriteFile(@"WinSxS\thing.dll", 700);
        tmp.WriteFile("a.txt", 100);

        var final = await ScanToCompletion(tmp.Path);

        // Historically these names were hard-coded exclusions, which quietly made
        // "scan complete" a lie. A scan with no exclusions must now count everything.
        Assert.Equal(3, final.FilesScanned);
        Assert.Equal(1200, final.BytesTotal);
        Assert.True(final.Coverage.IsComplete);
        Assert.Equal(0, final.Coverage.ExcludedBytes);
    }

    [Fact]
    public async Task ScanAsync_ExcludedContentIsMeasuredAndReported()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);
        tmp.WriteFile(@"skipme\big.bin", 5000);
        tmp.WriteFile(@"skipme\nested\also.bin", 700);

        var final = await ScanToCompletion(tmp.Path, excludes: new[] { "skipme" });

        // Excluded content is left out of the totals...
        Assert.Equal(1, final.FilesScanned);
        Assert.Equal(0, final.DirsScanned);
        Assert.Equal(100, final.BytesTotal);

        // ...but it is still walked and disclosed, so the UI can say how much is missing.
        Assert.Equal(5700, final.Coverage.ExcludedBytes);
        Assert.Equal(2, final.Coverage.ExcludedFiles);
        Assert.Equal(2, final.Coverage.ExcludedDirectories);
        Assert.False(final.Coverage.IsComplete);
        Assert.Contains(final.Coverage.ExcludedRoots, r => r.EndsWith(@"\skipme", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_ReportsHardLinkAwarenessAndAllocatedSizes()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);

        var final = await ScanToCompletion(tmp.Path);

        Assert.True(final.Coverage.AllocatedSizeMeasured);
        Assert.True(final.Coverage.CountsHardLinksOnce);
    }

    [Fact]
    public async Task ScanAsync_MeasuresAllocatedSizeSeparatelyFromLogicalSize()
    {
        using var tmp = new TempDir();
        const int size = 300_000; // large enough that NTFS cannot keep it resident
        tmp.WriteFile("big.bin", size);

        var final = await ScanToCompletion(tmp.Path);

        Assert.Equal(size, final.BytesTotal);
        // "Size on disk" rounds up to whole clusters, so it is at least the logical
        // size and never equal by accident for a non-cluster-aligned file.
        Assert.True(final.AllocatedBytesTotal >= size,
            $"allocated {final.AllocatedBytesTotal} < logical {size}");
        Assert.True(final.AllocatedBytesTotal % 512 == 0,
            $"allocated size {final.AllocatedBytesTotal} is not a whole number of sectors");
    }

    [SkippableFact]
    public async Task ScanAsync_CountsHardLinkedFileOnce()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("original.bin", 200_000);
        Skip.IfNot(tmp.TryCreateHardLink(@"copy\linked.bin", "original.bin"),
            "This volume does not support hard links.");

        var deduplicated = await ScanToCompletion(tmp.Path);
        var raw = await ScanToCompletion(tmp.Path, deduplicateHardLinks: false);

        // One file's worth of data, reachable through two paths.
        Assert.Equal(1, deduplicated.FilesScanned);
        Assert.Equal(200_000, deduplicated.BytesTotal);
        Assert.Equal(1, deduplicated.Coverage.DeduplicatedHardLinks);
        Assert.Equal(200_000, deduplicated.Coverage.DeduplicatedBytes);

        // Without dedup the same bytes are counted twice — which is exactly why
        // WinSxS used to look enormous and had to be hidden behind an exclusion.
        Assert.Equal(2, raw.FilesScanned);
        Assert.Equal(400_000, raw.BytesTotal);
        Assert.False(raw.Coverage.CountsHardLinksOnce);
    }

    [SkippableFact]
    public async Task ScanAsync_SkippedJunctionsAreCounted()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"real\data.bin", 1000);
        Skip.IfNot(tmp.TryCreateJunction("link", Path.Combine(tmp.Path, "real")),
            "Directory junctions cannot be created in this environment.");

        var final = await ScanToCompletion(tmp.Path);

        // The junction's target is counted once, through its real path only.
        Assert.Equal(1, final.FilesScanned);
        Assert.Equal(1000, final.BytesTotal);
        Assert.Equal(1, final.Coverage.SkippedReparsePoints);
        Assert.False(final.Coverage.IsComplete);
    }

    // ------------------------------------------------------------------
    // Results the investigation workflow needs
    // ------------------------------------------------------------------

    [Fact]
    public async Task ScanAsync_ReportsLargestIndividualFiles()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("small.bin", 100);
        tmp.WriteFile(@"sub\huge.bin", 90_000);
        tmp.WriteFile(@"sub\medium.bin", 5_000);

        var final = await ScanToCompletion(tmp.Path);

        Assert.Equal(3, final.LargestFiles.Count);
        Assert.EndsWith(@"\huge.bin", final.LargestFiles[0].Path);
        Assert.Equal(90_000, final.LargestFiles[0].Bytes);
        Assert.EndsWith(@"\medium.bin", final.LargestFiles[1].Path);
        Assert.EndsWith(@"\small.bin", final.LargestFiles[2].Path);
    }

    [Fact]
    public async Task ScanAsync_LargestFilesRespectsCap()
    {
        using var tmp = new TempDir();
        for (var i = 0; i < 20; i++)
            tmp.WriteFile($"f{i}.bin", 1000 + i);

        var final = await ScanToCompletion(tmp.Path, largestFileCount: 5);

        // The cap is per size basis; the result is the union of both lists, so it
        // holds at most twice the cap and never fewer than the cap.
        Assert.InRange(final.LargestFiles.Count, 5, 10);
        Assert.Equal(1019, final.LargestFiles[0].Bytes); // biggest logical size first

        var topFive = final.LargestFiles.Take(5).Select(f => f.Bytes).ToArray();
        Assert.Equal(new long[] { 1019, 1018, 1017, 1016, 1015 }, topFive);
    }

    [SkippableFact]
    public async Task ScanAsync_LargestFilesKeepsTheBiggestOnDiskEvenWhenTheyAreNotTheLongest()
    {
        using var tmp = new TempDir();

        // Files whose length is large but which occupy very little: exactly what a
        // sparse virtual disk looks like. Ranking candidates by length alone would
        // let these crowd out the file that actually consumes the disk.
        for (var i = 0; i < 8; i++)
            tmp.WriteSparseFile($"sparse{i}.bin", logicalBytes: 4_000_000 + i);

        // The real disk consumer: shorter, but fully allocated.
        tmp.WriteFile("solid.bin", 1_000_000);

        var final = await ScanToCompletion(tmp.Path, largestFileCount: 4);

        Skip.If(
            final.LargestFiles.All(f => f.Bytes == f.AllocatedBytes),
            "This volume does not support sparse files, so there is nothing to distinguish.");

        // Ranked by length, "solid.bin" is 9th and would have been discarded.
        var solid = Assert.Single(final.LargestFiles, f => f.Path.EndsWith(@"\solid.bin", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1_000_000, solid.Bytes);

        var biggestOnDisk = final.LargestFiles.OrderByDescending(f => f.AllocatedBytes).First();
        Assert.Equal(solid.Path, biggestOnDisk.Path);
    }

    [SkippableFact]
    public async Task ScanAsync_TopFoldersAndTypesKeepTheBiggestOnDiskToo()
    {
        using var tmp = new TempDir();

        // Twelve folders holding long-but-empty sparse files, and one holding a
        // file that genuinely occupies the disk.
        for (var i = 0; i < 12; i++)
            tmp.WriteSparseFile($@"sparse{i}\image.vhdx", logicalBytes: 8_000_000 + i);
        tmp.WriteFile(@"solid\payload.bin", 900_000);

        var final = await ScanToCompletion(tmp.Path);

        Skip.If(
            final.LargestFiles.All(f => f.Bytes == f.AllocatedBytes),
            "This volume does not support sparse files, so there is nothing to distinguish.");

        // The top-folder and file-type lists are re-sorted by the UI when the user
        // switches to "size on disk", so they too have to be selected on both
        // measures — otherwise the real disk consumer is filtered out first.
        Assert.Contains(final.TopFolders, f => f.Path.EndsWith(@"\solid", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(final.ByExtensionTopN, e => e.Extension == ".bin");

        var biggestFolderOnDisk = final.TopFolders.OrderByDescending(f => f.AllocatedBytes).First();
        Assert.EndsWith(@"\solid", biggestFolderOnDisk.Path);
    }

    [Fact]
    public async Task ScanAsync_FinalBatchCarriesFolderIndexForDrillDown()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\b.bin", 200);
        tmp.WriteFile(@"sub\deep\c.txt", 300);
        tmp.CreateDirectory("empty");

        var final = await ScanToCompletion(tmp.Path);

        Assert.NotNull(final.Index);
        var index = final.Index!;

        var sub = index.TryGetFolder(Path.Combine(tmp.Path, "sub"));
        Assert.NotNull(sub);
        Assert.Equal(500, sub!.Bytes);

        // Empty folders are indexed too, so drill-down can show them at zero
        // rather than pretending they do not exist.
        Assert.NotNull(index.TryGetFolder(Path.Combine(tmp.Path, "empty")));

        Assert.Null(index.TryGetFolder(@"C:\some\folder\never\scanned"));
        Assert.Equal(tmp.Path, index.RootPath);
    }

    [Fact]
    public async Task ScanAsync_IntermediateBatchesOmitTheIndex()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);

        var engine = new Win32WalkerEngine();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var batches = new List<ScanBatch>();
        await foreach (var batch in engine.ScanAsync(new ScanRequest(tmp.Path, Array.Empty<string>()), cts.Token))
            batches.Add(batch);

        Assert.NotEmpty(batches);
        Assert.NotNull(batches[^1].Index);
        Assert.All(batches.Take(batches.Count - 1), b => Assert.Null(b.Index));
    }

    [Fact]
    public async Task ScanAsync_Cancellation_ThrowsOperationCanceled()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 10);

        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(tmp.Path, Array.Empty<string>());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in engine.ScanAsync(request, cts.Token)) { }
        });
    }

    private static async Task<ScanBatch> ScanToCompletion(
        string path,
        string[]? excludes = null,
        bool deduplicateHardLinks = true,
        int largestFileCount = 500)
    {
        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(
            path,
            excludes ?? Array.Empty<string>(),
            DeduplicateHardLinks: deduplicateHardLinks,
            LargestFileCount: largestFileCount);

        // Safety net: a correct engine finishes a tiny tree in well under 30 seconds.
        // If this times out, scan termination is broken.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
        {
            final = batch;
        }

        Assert.NotNull(final);
        return final!;
    }

    /// <summary>Creates an isolated temp directory tree, deleted on dispose.</summary>
    internal sealed class TempDir : IDisposable
    {
        public string Path { get; }

        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "topiary-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public void WriteFile(string relativePath, int sizeBytes)
        {
            var fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, new byte[sizeBytes]);
        }

        public void CreateDirectory(string relativePath) =>
            Directory.CreateDirectory(System.IO.Path.Combine(Path, relativePath));

        /// <summary>
        /// Creates a file that is long but occupies almost no clusters — the shape of
        /// a virtual disk image. Falls back to a normal file where sparse files are
        /// unsupported, which the caller detects by comparing the two sizes.
        /// </summary>
        public void WriteSparseFile(string relativePath, long logicalBytes)
        {
            var fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);

            using (var stream = File.Create(fullPath))
            {
                MarkSparse(stream.SafeFileHandle);
                stream.SetLength(logicalBytes);
            }
        }

        private static void MarkSparse(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
        {
            const uint FSCTL_SET_SPARSE = 0x000900C4;
            try
            {
                DeviceIoControl(handle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
            catch (EntryPointNotFoundException)
            {
                // Not Windows, or the call is unavailable; the caller skips instead.
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out int lpBytesReturned,
            IntPtr lpOverlapped);

        /// <summary>Hard-links <paramref name="relativeLink"/> to an existing file. False if unsupported.</summary>
        public bool TryCreateHardLink(string relativeLink, string relativeTarget)
        {
            var link = System.IO.Path.Combine(Path, relativeLink);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(link)!);
            return RunCmd($"mklink /H \"{link}\" \"{System.IO.Path.Combine(Path, relativeTarget)}\"")
                   && File.Exists(link);
        }

        /// <summary>Creates a directory junction. False if unsupported.</summary>
        public bool TryCreateJunction(string relativeLink, string target)
        {
            var link = System.IO.Path.Combine(Path, relativeLink);
            return RunCmd($"mklink /J \"{link}\" \"{target}\"") && Directory.Exists(link);
        }

        private static bool RunCmd(string command)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                if (process is null) return false;
                process.WaitForExit(10_000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch { /* best effort */ }
        }
    }
}
