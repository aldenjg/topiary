using Topiary.Engine;
using TempDir = Topiary.Engine.Tests.Win32WalkerEngineTests.TempDir;

namespace Topiary.Engine.Tests;

public class TreemapTests
{
    [Fact]
    public async Task Build_NestsFoldersAndFilesAsTheyAreOnDisk()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"sub\deep\big.iso", 60_000);
        tmp.WriteFile("loose.bin", 30_000);

        var root = Treemap.Build(await Scan(tmp.Path), cutoff: 0.1)!;

        Assert.Equal(90_000, root.Bytes);
        var sub = Assert.Single(root.Children, c => c.Kind == TreemapKind.Folder);
        Assert.Equal("sub", sub.Name);
        var big = Assert.Single(Assert.Single(sub.Children).Children);
        Assert.Equal(("big.iso", TreemapKind.File, 60_000L), (big.Name, big.Kind, big.Bytes));
        Assert.Contains(root.Children, c => c is { Kind: TreemapKind.File, Name: "loose.bin" });
    }

    [Fact]
    public async Task Build_GroupsFilesTooSmallToShowAloneByExtension()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("main.iso", 80_000);
        for (var i = 0; i < 10; i++)
            tmp.WriteFile($"part{i}.DLL", 2_000);
        tmp.WriteFile("readme.txt", 100);

        var root = Treemap.Build(await Scan(tmp.Path), cutoff: 0.15)!;

        var group = Assert.Single(root.Children, c => c.Kind == TreemapKind.Group);
        Assert.Equal((".dll", 20_000L, 10L), (group.Name, group.Bytes, group.FileCount));
        // Too small even together, so it stays in what the folder leaves over.
        Assert.DoesNotContain(root.Children, c => c.Name.Contains("txt"));
    }

    [Fact]
    public async Task Build_NeverClaimsMoreFoldersThanTheScanMeasured()
    {
        using var tmp = new TempDir();
        tmp.WriteFile(@"scanned\a.bin", 50_000);
        var index = await Scan(tmp.Path);
        tmp.WriteFile(@"later\b.bin", 50_000);

        var root = Treemap.Build(index)!;

        Assert.Equal("scanned", Assert.Single(root.Children).Name);
    }

    [Fact]
    public void Build_ShowsKnownFilesInAFolderItCannotOpen()
    {
        const string root = @"C:\topiary-does-not-exist-98765";
        var index = new ScanIndex(
            root,
            new[] { new FolderStat(root, 1_000, 1_000, 3) },
            new[] { new FileStat(root + @"\secret.db", 900, 900) });

        var map = Treemap.Build(index)!;

        Assert.Equal(("secret.db", 900L), (map.Children.Single().Name, map.Children.Single().Bytes));
    }

    [Fact]
    public void Build_KeepsADriveRootAsTheParentOfItsFolders()
    {
        // Z: is only a spelling here; nothing on it is opened successfully.
        var index = new ScanIndex(
            @"Z:\",
            new[] { new FolderStat(@"Z:\", 1_000, 1_000, 3), new FolderStat(@"Z:\Games", 900, 900, 2) },
            Array.Empty<FileStat>());

        var map = Treemap.Build(index)!;

        Assert.Equal(@"Z:\", map.Name);
        Assert.Equal("Games", Assert.Single(map.Children).Name);
    }

    private static async Task<IScanIndex> Scan(string path)
    {
        IScanIndex? index = null;
        await foreach (var batch in new Win32WalkerEngine().ScanAsync(new ScanRequest(path, Array.Empty<string>())))
            index = batch.Index ?? index;
        return index!;
    }
}
