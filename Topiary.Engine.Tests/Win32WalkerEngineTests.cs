using Topiary.Engine;

namespace Topiary.Engine.Tests;

public class Win32WalkerEngineTests
{
    [Fact]
    public void ScanRequest_WithValidPath_ShouldCreateCorrectly()
    {
        // Arrange
        var path = @"C:\test";
        var excludes = new[] { "node_modules", ".git" };

        // Act
        var request = new ScanRequest(path, excludes);

        // Assert
        Assert.Equal(path, request.RootPath);
        Assert.Equal(excludes, request.Excludes);
        Assert.Equal(0, request.MaxDegreeOfParallelism);
        Assert.False(request.IncludeTimestamps);
    }

    [Fact]
    public void ScanRequest_WithCustomSettings_ShouldSetCorrectly()
    {
        // Arrange
        var path = @"C:\test";
        var excludes = new[] { "temp" };
        var maxDegree = 4;
        var includeTimestamps = true;

        // Act
        var request = new ScanRequest(path, excludes, maxDegree, includeTimestamps);

        // Assert
        Assert.Equal(path, request.RootPath);
        Assert.Equal(excludes, request.Excludes);
        Assert.Equal(maxDegree, request.MaxDegreeOfParallelism);
        Assert.True(request.IncludeTimestamps);
    }

    [Fact]
    public void FolderStat_Creation_ShouldSetPropertiesCorrectly()
    {
        var folderStat = new FolderStat(@"C:\test\folder", 1024L, 5L);

        Assert.Equal(@"C:\test\folder", folderStat.Path);
        Assert.Equal(1024L, folderStat.Bytes);
        Assert.Equal(5L, folderStat.FileCount);
    }

    [Fact]
    public void ExtStat_Creation_ShouldSetPropertiesCorrectly()
    {
        var extStat = new ExtStat(".txt", 2048L, 10L);

        Assert.Equal(".txt", extStat.Extension);
        Assert.Equal(2048L, extStat.Bytes);
        Assert.Equal(10L, extStat.FileCount);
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

    [Fact]
    public async Task ScanAsync_HonorsExcludes()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("a.txt", 100);
        tmp.WriteFile(@"skipme\big.bin", 5000);

        var final = await ScanToCompletion(tmp.Path, excludes: new[] { "skipme" });

        Assert.Equal(1, final.FilesScanned);
        Assert.Equal(0, final.DirsScanned);
        Assert.Equal(100, final.BytesTotal);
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

    private static async Task<ScanBatch> ScanToCompletion(string path, string[]? excludes = null)
    {
        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(path, excludes ?? Array.Empty<string>());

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
    private sealed class TempDir : IDisposable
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

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch { /* best effort */ }
        }
    }
}
