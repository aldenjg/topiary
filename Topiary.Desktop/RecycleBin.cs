using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Topiary.Engine;

namespace Topiary.Desktop;

/// <summary>Topiary will not delete this, for a reason worth showing the user.</summary>
public sealed class RecycleRefusedException : Exception
{
    public RecycleRefusedException(string message) : base(message) { }
}

/// <summary>
/// Something the user has been shown and may confirm. Holds which file it was, not
/// just where, so a different item that has since taken the path is not deleted
/// on the strength of a confirmation given for the first one.
/// </summary>
public sealed record RecycleCandidate(
    string Path,
    bool IsDirectory,
    long Bytes,
    long AllocatedBytes,
    long FileCount,
    string? Warning,
    uint VolumeSerial,
    ulong FileId);

/// <summary>
/// Moves one file or folder to the Recycle Bin, and nothing else: there is no path
/// through this class that means to delete permanently.
///
/// That takes some care, because Windows treats recycling as a preference. Asked to
/// silently recycle a file larger than the bin, it tells the progress sink the file
/// will be recycled, deletes it for good, and reports success. (Measured on Windows
/// 10 19045 with an 8 TB sparse file.) So the usual veto in PreDeleteItem is not
/// enough, and there are three things between a file and that outcome:
///
/// 1. The item is measured and refused here if the bin cannot hold it.
/// 2. FOF_WANTNUKEWARNING makes the shell ask, in its own dialog, before destroying
///    anything that check let through. Dismissing the dialog keeps the file.
/// 3. The result counts as recycled only when the shell hands back the item now in
///    the bin; anything else is reported as what it is.
/// </summary>
public static class RecycleBin
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    /// <summary>
    /// Checks and measures an item, so the confirmation shows what is there now
    /// rather than what the scan saw. Throws <see cref="RecycleRefusedException"/>.
    /// </summary>
    public static async Task<RecycleCandidate> PrepareAsync(
        string path, string scanRoot, ProtectedLocations locations, CancellationToken cancellation)
    {
        var item = await Task.Run(() => Inspect(path, scanRoot, locations), cancellation);
        var size = await MeasureAsync(item, cancellation);
        var warnings = new List<string>();
        if (RefuseIfBinCannotHold(item.ResolvedPath, size.InBin))
            warnings.Add("The Recycle Bin is nearly full, so Windows may permanently remove older items from it to make room.");

        if (ProtectedLocations.OneDriveRoots().Any(root => RecycleGuard.IsWithin(item.Path, root)))
        {
            if (item.IsDirectory && await Task.Run(() => ContainsCloudOnlyFiles(item.Path, cancellation), cancellation))
                throw new RecycleRefusedException(
                    "Some files in this folder are stored only in OneDrive. They would not go to this PC's " +
                    "Recycle Bin, so Topiary will not delete the folder.");
            warnings.Add("OneDrive syncs this, so it will also be removed from your other devices.");
        }

        return new RecycleCandidate(
            item.Path, item.IsDirectory, size.Bytes, size.Allocated, size.Files,
            warnings.Count > 0 ? string.Join(" ", warnings) : null,
            item.VolumeSerial, item.FileId);
    }

    /// <summary>
    /// Moves a prepared item to the bin. Everything is checked again: time has
    /// passed while the user was deciding.
    /// </summary>
    /// <param name="owner">Window for the shell's own warning to sit in front of.</param>
    public static async Task RecycleAsync(
        RecycleCandidate candidate, string scanRoot, ProtectedLocations locations, IntPtr owner = default)
    {
        var item = await Task.Run(() => Inspect(candidate.Path, scanRoot, locations));
        if (item.VolumeSerial != candidate.VolumeSerial || item.FileId != candidate.FileId)
            throw new RecycleRefusedException(
                "Something else is at this path now, so nothing was deleted. Scan again to see what changed.");
        // Measured again rather than remembered: a download or a build may have grown it.
        var size = await MeasureAsync(item, CancellationToken.None);
        RefuseIfBinCannotHold(item.ResolvedPath, size.InBin);

        await OnStaThread(() => MoveToBin(item.Path, owner));
    }

    /// <param name="InBin">
    /// The most the shell could count this as. It may count every hard link in full,
    /// where a scan counts the data once.
    /// </param>
    private sealed record Size(long Bytes, long Allocated, long Files, long InBin);

    private static async Task<Size> MeasureAsync(Item item, CancellationToken cancellation)
    {
        if (!item.IsDirectory)
        {
            var listing = await Task.Run(
                () => DirectoryExplorer.List(System.IO.Path.GetDirectoryName(item.Path)!, null, int.MaxValue), cancellation);
            var file = listing.Files.FirstOrDefault(
                f => string.Equals(f.Path, item.Path, StringComparison.OrdinalIgnoreCase))
                ?? throw new RecycleRefusedException("Topiary could not read this file's size, so it will not delete it.");
            return new Size(file.Bytes, file.AllocatedBytes, 1, Math.Max(file.Bytes, file.AllocatedBytes));
        }

        ScanBatch? last = null;
        await foreach (var batch in new Win32WalkerEngine()
                           .ScanAsync(new ScanRequest(item.Path, Array.Empty<string>()), cancellation))
            last = batch;

        if (last is null)
            throw new RecycleRefusedException("Topiary could not measure this folder, so it will not delete it.");
        if (last.Coverage.UnreadableDirectories > 0)
            throw new RecycleRefusedException(
                "Some folders inside this one cannot be read, so Topiary cannot tell whether it would fit in the " +
                "Recycle Bin. It will not delete something it cannot measure.");

        return new Size(last.BytesTotal, last.AllocatedBytesTotal, last.FilesScanned,
            Math.Max(last.BytesTotal, last.AllocatedBytesTotal) + last.Coverage.DeduplicatedBytes);
    }

    // -----------------------------------------------------------------
    // Checks
    // -----------------------------------------------------------------

    private sealed record Item(string Path, string ResolvedPath, bool IsDirectory, uint VolumeSerial, ulong FileId);

    private static Item Inspect(string path, string scanRoot, ProtectedLocations locations)
    {
        if (!RecycleGuard.TryNormalize(path, out var full, out var malformed))
            throw new RecycleRefusedException(malformed!);

        var root = System.IO.Path.GetFullPath(scanRoot);
        if (!RecycleGuard.IsWithin(full, root) || full.Length <= root.TrimEnd('\\').Length)
            throw new RecycleRefusedException("Topiary only deletes things inside the folder it scanned.");

        if (RecycleGuard.Refuse(full, locations) is { } refusal)
            throw new RecycleRefusedException(refusal);

        // The item itself, not what it points at.
        using var handle = Native.CreateFileW(
            full, 0, Native.ShareAll, IntPtr.Zero, Native.OpenExisting,
            Native.BackupSemantics | Native.OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            throw new RecycleRefusedException(error is 2 or 3
                ? "This no longer exists. It may have been moved or deleted since the scan."
                : $"Topiary could not check this item, so it will not delete it. {new Win32Exception(error).Message}");
        }

        if (!Native.GetFileInformationByHandle(handle, out var info) ||
            !Native.GetFileInformationByHandleEx(handle, Native.FileAttributeTagInfo, out var tag, 8))
            throw new RecycleRefusedException("Topiary could not check this item, so it will not delete it.");

        var attributes = (FileAttributes)info.Attributes;
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);

        // Junctions, symbolic links and mounted volumes. OneDrive's reparse points
        // are not name surrogates: those really are the file.
        if (attributes.HasFlag(FileAttributes.ReparsePoint) && (tag.ReparseTag & 0x20000000) != 0)
            throw new RecycleRefusedException(
                "This is a link to another location rather than a file or folder of its own, so Topiary leaves it alone.");

        if (attributes.HasFlag(FileAttributes.System) && (!isDirectory || attributes.HasFlag(FileAttributes.Hidden)))
            throw new RecycleRefusedException("Windows marks this as a system item, so Topiary leaves it alone.");

        if (!isDirectory && IsCloudOnly(attributes))
            throw new RecycleRefusedException(
                "This file is stored only in the cloud. It takes up almost no space here and would not go to " +
                "this PC's Recycle Bin, so Topiary will not delete it.");

        // The same item by its real name. A path through a junction, a short 8.3 name
        // or a substituted drive can reach a protected folder without looking like it.
        var resolved = ResolvedPath(handle);
        if (!RecycleGuard.TryNormalize(resolved, out var real, out var unreachable))
            throw new RecycleRefusedException(unreachable!);
        if (RecycleGuard.Refuse(real, locations) is { } realRefusal)
            throw new RecycleRefusedException(realRefusal);

        return new Item(full, real, isDirectory, info.VolumeSerialNumber,
            ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }

    private static bool IsCloudOnly(FileAttributes attributes) =>
        (attributes & (RecallOnOpen | RecallOnDataAccess)) != 0;

    private static bool ContainsCloudOnlyFiles(string folder, CancellationToken cancellation)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
        };
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
        {
            cancellation.ThrowIfCancellationRequested();
            if (IsCloudOnly(file.Attributes))
                return true;
        }
        return false;
    }

    private static string ResolvedPath(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        var length = Native.GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
        if (length > buffer.Length)
        {
            buffer = new char[length];
            length = Native.GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
        }
        if (length <= 0 || length > buffer.Length)
            throw new RecycleRefusedException("Topiary could not tell where this item really is, so it will not delete it.");

        var path = new string(buffer, 0, length);
        // \\?\UNC\server\share stays as it is and is refused as a network location.
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
               !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            ? path[4..]
            : path;
    }

    /// <summary>
    /// Refuses when the bin is switched off, or too small for this. Returns true when
    /// it fits only by pushing older items out.
    /// </summary>
    private static bool RefuseIfBinCannotHold(string path, long bytes)
    {
        var volumeRoot = new char[261];
        if (!Native.GetVolumePathNameW(path, volumeRoot, volumeRoot.Length))
            throw new RecycleRefusedException("Topiary could not tell which drive this is on, so it will not delete it.");
        var root = new string(volumeRoot).TrimEnd('\0');

        if (Native.GetDriveTypeW(root) != Native.DriveFixed)
            throw new RecycleRefusedException(
                "This drive has no Recycle Bin, so deleting here would be permanent. Topiary will not do that.");

        const string policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        var off = ReadDword(Registry.CurrentUser, policies, "NoRecycleFiles") == 1 ||
                  ReadDword(Registry.LocalMachine, policies, "NoRecycleFiles") == 1;

        // Explorer records a size once the bin has been used. Until then it is the
        // default: 10% of the first 40 GB and 5% of the rest.
        const long gb = 1024L * 1024 * 1024;
        var total = new DriveInfo(root).TotalSize;
        var capacity = Math.Min(total, 40 * gb) / 10 + Math.Max(0, total - 40 * gb) / 20;
        var volumeName = new char[64];
        if (Native.GetVolumeNameForVolumeMountPointW(root, volumeName, volumeName.Length))
        {
            var name = new string(volumeName).TrimEnd('\0');
            var open = name.IndexOf('{');
            var close = name.IndexOf('}');
            if (open >= 0 && close > open)
            {
                var key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[open..(close + 1)];
                off |= ReadDword(Registry.CurrentUser, key, "NukeOnDelete") == 1;
                if (ReadDword(Registry.CurrentUser, key, "MaxCapacity") is { } megabytes)
                    capacity = megabytes * 1024L * 1024L;
            }
        }

        if (off)
            throw new RecycleRefusedException(
                "The Recycle Bin is turned off for this drive, so deleting would be permanent. Topiary will not do that.");
        if (bytes > capacity)
            throw new RecycleRefusedException(
                $"This is larger than the Recycle Bin on this drive can hold ({capacity / (double)gb:0.#} GB), " +
                "so deleting it would be permanent. Topiary will not do that.");

        var bin = new Native.BinInfo { Size = Marshal.SizeOf<Native.BinInfo>() };
        return Native.SHQueryRecycleBinW(root, ref bin) == 0 && bin.Bytes + bytes > capacity;
    }

    private static uint? ReadDword(RegistryKey hive, string key, string name)
    {
        try
        {
            using var opened = hive.OpenSubKey(key);
            return opened?.GetValue(name) is int value ? unchecked((uint)value) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // -----------------------------------------------------------------
    // The shell
    // -----------------------------------------------------------------

    /// <summary>
    /// The shell's file operations need a single-threaded apartment. A foreground
    /// thread, so closing the window mid-move lets the move finish.
    /// </summary>
    private static Task OnStaThread(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        { IsBackground = false, Name = "Recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static void MoveToBin(string path, IntPtr owner)
    {
        var shellItemId = typeof(IShellItem).GUID;
        var hr = Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemId, out var item);
        if (hr < 0)
            throw new RecycleRefusedException(Explain(hr));

        var operation = (IFileOperation)new FileOperation();
        var sink = new Sink();
        try
        {
            const uint silent = 0x0004, noConfirmation = 0x0010, allowUndo = 0x0040, noErrorUi = 0x0400;
            const uint noConnectedElements = 0x2000, addUndoRecord = 0x20000000, recycleOnDelete = 0x00080000;
            const uint earlyFailure = 0x00100000, wantNukeWarning = 0x4000;

            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(
                silent | noConfirmation | allowUndo | noErrorUi | noConnectedElements |
                addUndoRecord | recycleOnDelete | earlyFailure | wantNukeWarning));
            if (owner != IntPtr.Zero)
                operation.SetOwnerWindow(owner);
            Marshal.ThrowExceptionForHR(operation.DeleteItem(item!, sink));

            hr = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var aborted);
            var gone = !File.Exists(path) && !Directory.Exists(path);

            Diagnostics.Log.Info(
                $"Recycle: perform 0x{hr:X8}, item 0x{sink.DeleteResult:X8}, vetoed {sink.Vetoed}, " +
                $"in bin {sink.ReachedBin}, aborted {aborted}, gone {gone}.");

            if (sink.Vetoed)
                throw new RecycleRefusedException(
                    "Windows could not put this in the Recycle Bin and would have deleted it permanently, " +
                    "so Topiary stopped it. Nothing was deleted.");
            if (gone && sink.ReachedBin)
                return;
            if (gone)
                throw new IOException(
                    "This is gone, but Windows did not confirm that it reached the Recycle Bin. Check the bin now.");

            var failure = sink.DeleteResult < 0 ? sink.DeleteResult : hr;
            throw new RecycleRefusedException(Explain(failure));
        }
        finally
        {
            Marshal.FinalReleaseComObject(operation);
            if (item is not null)
                Marshal.FinalReleaseComObject(item);
        }
    }

    private static string Explain(int hr) => unchecked((uint)hr) switch
    {
        0x80270000 => "Cancelled. Nothing was deleted.",
        // The last two are the shell's own codes, seen for an open file and for a
        // folder holding one.
        0x80070020 or 0x80070021 or 0x80270028 or 0x80270027 => "An app is using this, so Windows could not move it. Close the app and try again.",
        0x80070005 => "Your account does not have permission to delete this. Topiary does not use administrator rights to delete.",
        0x80070002 or 0x80070003 => "This no longer exists. It may have been moved or deleted since the scan.",
        _ => $"Windows could not move this to the Recycle Bin (error 0x{hr:X8}). An app may be using it, or your " +
             "account may not have permission to delete it.",
    };

    public static void Open() => Process.Start(new ProcessStartInfo
    {
        FileName = "explorer.exe",
        Arguments = "shell:RecycleBinFolder",
        UseShellExecute = true,
    });

    /// <summary>
    /// Watches the shell decide. The veto stops what the shell admits it will destroy,
    /// which is not everything it will; the record of what reached the bin is.
    /// </summary>
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class Sink : IFileOperationProgressSink
    {
        private const uint RecycleIfPossible = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
        private const int Abort = unchecked((int)0x80004004);

        public bool Vetoed { get; private set; }
        public bool ReachedBin { get; private set; }
        public int DeleteResult { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            // Not set for an item the shell means to destroy.
            if ((flags & RecycleIfPossible) != 0)
                return 0;
            Vetoed = true;
            return Abort;
        }

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? inBin)
        {
            DeleteResult = result;
            ReachedBin = result >= 0 && inBin is not null;
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string? name) => 0;
        public int PostRenameItem(uint flags, IShellItem item, string? name, int result, IShellItem? created) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created) => 0;
        public int PreNewItem(uint flags, IShellItem folder, string? name) => 0;
        public int PostNewItem(uint flags, IShellItem folder, string? name, string? template, uint attributes, int result, IShellItem? created) => 0;
        public int UpdateProgress(uint total, uint soFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation { }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    // Method order is the vtable. Unused members are declared to hold their slots.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr owner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        [PreserveSig] int MoveItems(IntPtr items, IShellItem folder);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        [PreserveSig] int CopyItems(IntPtr items, IShellItem folder);
        [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? inBin);
        [PreserveSig] int PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint soFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    private static class Native
    {
        internal const uint ShareAll = 0x7, OpenExisting = 3;
        internal const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        internal const int FileAttributeTagInfo = 9;
        internal const uint DriveFixed = 3;

        [StructLayout(LayoutKind.Sequential)]
        internal struct FileInformation
        {
            public uint Attributes;
            public FILETIME Created, Accessed, Written;
            public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct AttributeTag
        {
            public uint Attributes, ReparseTag;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(
            string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandleEx(
            SafeFileHandle file, int infoClass, out AttributeTag info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern int GetFinalPathNameByHandleW(
            SafeFileHandle file, [Out] char[] path, int length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetVolumePathNameW(string path, [Out] char[] root, int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetVolumeNameForVolumeMountPointW(string root, [Out] char[] name, int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint GetDriveTypeW(string root);

        [StructLayout(LayoutKind.Sequential)]
        internal struct BinInfo
        {
            public int Size;
            public long Bytes, Items;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHQueryRecycleBinW(string root, ref BinInfo info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHCreateItemFromParsingName(
            string path, IntPtr context, ref Guid interfaceId, out IShellItem? item);
    }
}
