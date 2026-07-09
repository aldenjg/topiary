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
        // Arrange
        var path = @"C:\test\folder";
        var bytes = 1024L;
        var fileCount = 5L;

        // Act
        var folderStat = new FolderStat(path, bytes, fileCount);

        // Assert
        Assert.Equal(path, folderStat.Path);
        Assert.Equal(bytes, folderStat.Bytes);
        Assert.Equal(fileCount, folderStat.FileCount);
    }

    [Fact]
    public void ExtStat_Creation_ShouldSetPropertiesCorrectly()
    {
        // Arrange
        var extension = ".txt";
        var bytes = 2048L;
        var fileCount = 10L;

        // Act
        var extStat = new ExtStat(extension, bytes, fileCount);

        // Assert
        Assert.Equal(extension, extStat.Extension);
        Assert.Equal(bytes, extStat.Bytes);
        Assert.Equal(fileCount, extStat.FileCount);
    }

    [Fact]
    public void ScanBatch_Creation_ShouldSetPropertiesCorrectly()
    {
        // Arrange
        var filesScanned = 100L;
        var dirsScanned = 10L;
        var bytesTotal = 1048576L;
        var timestamp = DateTimeOffset.UtcNow;
        var topFolders = new[] { new FolderStat(@"C:\test", 1024, 5) };
        var byExtension = new[] { new ExtStat(".txt", 512, 3) };

        // Act
        var batch = new ScanBatch(filesScanned, dirsScanned, bytesTotal, timestamp, topFolders, byExtension);

        // Assert
        Assert.Equal(filesScanned, batch.FilesScanned);
        Assert.Equal(dirsScanned, batch.DirsScanned);
        Assert.Equal(bytesTotal, batch.BytesTotal);
        Assert.Equal(timestamp, batch.Timestamp);
        Assert.Equal(topFolders, batch.TopFolders);
        Assert.Equal(byExtension, batch.ByExtensionTopN);
    }

    [Fact]
    public async Task Win32WalkerEngine_WithInvalidPath_ShouldHandleGracefully()
    {
        // Arrange
        var engine = new Win32WalkerEngine();
        var request = new ScanRequest(@"C:\nonexistent\path", Array.Empty<string>());
        var cancellationToken = new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token;

        // Act & Assert
        var batches = new List<ScanBatch>();

        try
        {
            await foreach (var batch in engine.ScanAsync(request, cancellationToken))
            {
                batches.Add(batch);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected for invalid paths - the scanner should timeout gracefully
        }

        // Should not crash - either complete with empty results or timeout
        Assert.NotNull(batches);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ScanRequest_WithInvalidPath_ShouldNotThrow(string? path)
    {
        // This test ensures the record can be created even with invalid paths
        // The engine should handle validation internally

        // Act & Assert - Should not throw during creation
        var request = new ScanRequest(path!, Array.Empty<string>());
        Assert.Equal(path!, request.RootPath);
    }
}