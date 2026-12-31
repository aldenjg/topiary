using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Topiary.Desktop.Tests;

/// <summary>
/// These move real files to the real Recycle Bin, because the thing worth knowing is
/// what Windows does. Every file is a throwaway created here, and each test removes
/// its own entries from the bin afterwards and nobody else's.
/// </summary>
public sealed class RecycleBinTests : IDisposable
{
    private readonly string _root;
    private static readonly ProtectedLocations Machine = ProtectedLocations.ForThisMachine();

    public RecycleBinTests()
    {
        // GetTempPath can be a short 8.3 name, as it is on GitHub's runners.
        _root = Path.Combine(Path.GetTempPath(), "topiary-recycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        foreach (var entry in BinEntries())
        {
            File.Delete(entry.Info);
            if (Directory.Exists(entry.Content)) Directory.Delete(entry.Content, recursive: true);
            else File.Delete(entry.Content);
        }
        if (!Directory.Exists(_root))
            return;
        // Links first, and only the links: a recursive delete trips over them.
        foreach (var directory in Directory.GetDirectories(_root))
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(directory);
        }
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task File_IsMovedToTheBinWithItsContentsIntact()
    {
        var path = WriteFile("notes.txt", "keep me");

        var candidate = await Prepare(path);
        Assert.False(candidate.IsDirectory);
        Assert.Equal(7, candidate.Bytes);
        Assert.Equal(1, candidate.FileCount);
        Assert.True(File.Exists(path), "preparing must not delete anything");

        await RecycleBin.RecycleAsync(candidate, _root, Machine);

        Assert.False(File.Exists(path));
        var entry = Assert.Single(BinEntries());
        Assert.Equal("keep me", File.ReadAllText(entry.Content));
    }

    [Fact]
    public async Task Folder_IsMeasuredAndMovedWhole()
    {
        WriteFile(@"project\a.txt", "12345");
        WriteFile(@"project\deep\er\b.txt", "1234567");
        var path = Path.Combine(_root, "project");

        var candidate = await Prepare(path);
        Assert.True(candidate.IsDirectory);
        Assert.Equal(12, candidate.Bytes);
        Assert.Equal(2, candidate.FileCount);

        await RecycleBin.RecycleAsync(candidate, _root, Machine);

        Assert.False(Directory.Exists(path));
        var entry = Assert.Single(BinEntries());
        Assert.Equal("1234567", File.ReadAllText(Path.Combine(entry.Content, "deep", "er", "b.txt")));
    }

    [Fact]
    public async Task FileInUse_StaysWhereItIs()
    {
        var path = WriteFile("open.txt", "busy");
        var candidate = await Prepare(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAsync<RecycleRefusedException>(
                () => RecycleBin.RecycleAsync(candidate, _root, Machine));
            Assert.Contains("using", error.Message);
        }

        Assert.True(File.Exists(path));
        Assert.Empty(BinEntries());
    }

    [Fact]
    public async Task FolderHoldingAFileInUse_LosesNothing()
    {
        WriteFile(@"busy\a.txt", "a");
        var held = WriteFile(@"busy\held.txt", "held");
        WriteFile(@"busy\z.txt", "z");
        var path = Path.Combine(_root, "busy");
        var candidate = await Prepare(path);

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<RecycleRefusedException>(
                () => RecycleBin.RecycleAsync(candidate, _root, Machine));

        Assert.Equal(3, Directory.GetFiles(path).Length);
        Assert.Empty(BinEntries());
    }

    [Fact]
    public async Task LargerThanTheBin_IsRefused()
    {
        // The one that matters most: the shell, asked quietly, destroys this file and
        // reports success. Its fallback is a dialog, so it cannot be tested here.
        var path = WriteHugeSparseFile("huge.bin");

        var error = await Assert.ThrowsAsync<RecycleRefusedException>(() => Prepare(path));

        Assert.Contains("larger than the Recycle Bin", error.Message);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task GrownPastTheBinSinceItWasConfirmed_IsRefused()
    {
        var path = WriteFile(@"growing\small.txt", "x");
        var folder = Path.GetDirectoryName(path)!;
        var candidate = await Prepare(folder);
        WriteHugeSparseFile(@"growing\huge.bin");

        await Assert.ThrowsAsync<RecycleRefusedException>(
            () => RecycleBin.RecycleAsync(candidate, _root, Machine));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task SomethingElseAtThePath_IsNotDeletedOnTheOldConfirmation()
    {
        var path = WriteFile("report.txt", "first");
        var candidate = await Prepare(path);

        File.Move(path, path + ".old");
        File.WriteAllText(path, "second");

        await Assert.ThrowsAsync<RecycleRefusedException>(
            () => RecycleBin.RecycleAsync(candidate, _root, Machine));
        Assert.Equal("second", File.ReadAllText(path));
    }

    [Fact]
    public async Task Junction_IsRefusedAndItsTargetUntouched()
    {
        var target = WriteFile(@"target\inside.txt", "x");
        var link = Path.Combine(_root, "link");
        MakeJunction(link, Path.GetDirectoryName(target)!);

        await Assert.ThrowsAsync<RecycleRefusedException>(() => Prepare(link));
        Assert.True(File.Exists(target));
    }

    [Fact]
    public async Task ProtectedFolderReachedThroughAJunction_IsStillProtected()
    {
        // The path looks like an ordinary temp file. What it names is not.
        var target = WriteFile(@"vault\secret.txt", "x");
        var link = Path.Combine(_root, "innocent");
        MakeJunction(link, Path.GetDirectoryName(target)!);
        var resolvedVault = Path.Combine(LongPath(_root), "vault");
        var locations = Machine with { Trees = Machine.Trees.Append(resolvedVault).ToArray() };

        await Assert.ThrowsAsync<RecycleRefusedException>(() =>
            RecycleBin.PrepareAsync(Path.Combine(link, "secret.txt"), _root, locations, CancellationToken.None));
    }

    [Fact]
    public async Task OutsideTheScan_IsRefused()
    {
        var path = WriteFile("outside.txt", "x");
        var scanned = Directory.CreateDirectory(Path.Combine(_root, "scanned")).FullName;

        await Assert.ThrowsAsync<RecycleRefusedException>(() =>
            RecycleBin.PrepareAsync(path, scanned, Machine, CancellationToken.None));
        // Nor the scanned folder itself.
        await Assert.ThrowsAsync<RecycleRefusedException>(() =>
            RecycleBin.PrepareAsync(scanned, scanned, Machine, CancellationToken.None));
    }

    [Fact]
    public async Task SystemFile_IsRefused()
    {
        var path = WriteFile("driver.dat", "x");
        File.SetAttributes(path, FileAttributes.System);

        await Assert.ThrowsAsync<RecycleRefusedException>(() => Prepare(path));
        File.SetAttributes(path, FileAttributes.Normal);
    }

    [Fact]
    public async Task Missing_IsExplained()
    {
        var error = await Assert.ThrowsAsync<RecycleRefusedException>(() => Prepare(Path.Combine(_root, "gone.txt")));
        Assert.Contains("no longer exists", error.Message);
    }

    // -----------------------------------------------------------------

    private Task<RecycleCandidate> Prepare(string path) =>
        RecycleBin.PrepareAsync(path, _root, Machine, CancellationToken.None);

    private string WriteFile(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>8 TB long, occupying nothing: too big for any bin, free to create.</summary>
    private string WriteHugeSparseFile(string name)
    {
        var path = Path.Combine(_root, name);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        Assert.True(DeviceIoControl(file.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */,
            IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero));
        file.SetLength(8L << 40);
        return path;
    }

    private static void MakeJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static string LongPath(string path)
    {
        var buffer = new StringBuilder(1024);
        return GetLongPathNameW(path, buffer, buffer.Capacity) > 0 ? buffer.ToString() : path;
    }

    /// <summary>
    /// This test's own entries. Each bin entry is a pair: $I… records where the item
    /// came from, $R… is the item.
    /// </summary>
    private List<(string Info, string Content)> BinEntries()
    {
        var mine = new List<(string, string)>();
        var bin = Path.Combine(Path.GetPathRoot(_root)!, "$Recycle.Bin", WindowsIdentity.GetCurrent().User!.Value);
        if (!Directory.Exists(bin))
            return mine;

        var marker = Path.GetFileName(_root);
        foreach (var info in Directory.GetFiles(bin, "$I*"))
        {
            if (!Encoding.Unicode.GetString(File.ReadAllBytes(info)).Contains(marker))
                continue;
            mine.Add((info, Path.Combine(bin, "$R" + Path.GetFileName(info)[2..])));
        }
        return mine;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetLongPathNameW(string path, StringBuilder buffer, int length);
}
