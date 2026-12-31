using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Topiary.Engine;

/// <summary>
/// What a folder contains one level down: child folders with their recursive
/// totals (looked up in the scan index) and the files that live directly inside.
/// </summary>
public sealed record DirectoryListing(
    string Path,
    string? ParentPath,
    IReadOnlyList<FolderStat> Folders,
    IReadOnlyList<FileStat> Files,
    long DirectFileBytes,
    long DirectFileAllocatedBytes,
    long TruncatedEntries,
    string? Error
);

/// <summary>
/// Answers drill-down requests. Child folder sizes come from the scan index —
/// the recursive totals already computed — while the files are enumerated live,
/// which costs one directory read and keeps the results current even if the disk
/// changed since the scan.
/// </summary>
public static class DirectoryExplorer
{
    private const int BufferBytes = 64 * 1024;

    public static DirectoryListing List(string path, IScanIndex? index, int maxEntries = 400)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Empty(path, "No folder specified.");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Empty(path, $"Not a valid folder path: {ex.Message}");
        }

        if (fullPath.Length > 3 && (fullPath.EndsWith('\\') || fullPath.EndsWith('/')))
            fullPath = fullPath.TrimEnd('\\', '/');

        if (!Directory.Exists(fullPath))
            return Empty(fullPath, "That folder no longer exists.");

        var folders = new List<FolderStat>();
        var files = new List<FileStat>();
        long directBytes = 0, directAllocated = 0;

        var error = Read(fullPath, (name, attributes, logical, allocated) =>
        {
            var childPath = Path.Combine(fullPath, name);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                // Recursive size comes from the scan. A folder the scan never
                // reached is reported as unmeasured rather than as zero bytes,
                // which would read as "this folder is empty".
                folders.Add(index?.TryGetFolder(childPath)
                    ?? new FolderStat(childPath, 0, 0, 0, Measured: false));
            }
            else
            {
                files.Add(new FileStat(childPath, logical, allocated));
                directBytes += logical;
                directAllocated += allocated;
            }
        });
        if (error != 0)
        {
            return Empty(fullPath, error == Win32.ERROR_ACCESS_DENIED
                ? "Access denied — this folder needs administrator rights to read."
                : $"Could not open this folder (Windows error {error}).");
        }

        var totalEntries = folders.Count + files.Count;
        // Trimmed on both size bases, so a huge directory does not lose its
        // biggest disk consumers before the caller can rank by "size on disk".
        var trimmedFolders = Largest.ByBothBases(folders, f => f.Bytes, f => f.AllocatedBytes, f => f.Path, maxEntries);
        var trimmedFiles = Largest.ByBothBases(files, f => f.Bytes, f => f.AllocatedBytes, f => f.Path, maxEntries);
        var truncated = totalEntries - trimmedFolders.Count - trimmedFiles.Count;

        return new DirectoryListing(
            fullPath,
            ParentOf(fullPath, index?.RootPath),
            trimmedFolders,
            trimmedFiles,
            directBytes,
            directAllocated,
            truncated,
            Error: null);
    }

    /// <summary>
    /// Hands every entry directly inside a folder to <paramref name="onEntry"/> as
    /// (name, attributes, logical size, allocated size). Returns 0, or the Windows
    /// error that kept the folder from being opened.
    /// </summary>
    internal static int Read(string path, Action<string, FileAttributes, long, long> onEntry)
    {
        using var handle = Win32.OpenDirectory(path);
        if (handle.IsInvalid)
            return Marshal.GetLastWin32Error();

        var buffer = Marshal.AllocHGlobal(BufferBytes);
        try
        {
            var infoClass = Win32.FILE_INFO_BY_HANDLE_CLASS.FileIdBothDirectoryRestartInfo;
            while (Win32.GetFileInformationByHandleEx(handle, infoClass, buffer, BufferBytes))
            {
                infoClass = Win32.FILE_INFO_BY_HANDLE_CLASS.FileIdBothDirectoryInfo;

                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    var next = (int)(uint)Marshal.ReadInt32(entry, Win32.IdBothDirInfo.NextEntryOffset);
                    var nameLength = Marshal.ReadInt32(entry, Win32.IdBothDirInfo.FileNameLength);
                    var name = Marshal.PtrToStringUni(entry + Win32.IdBothDirInfo.FileName, nameLength / 2) ?? string.Empty;

                    if (name is not ("." or ".." or ""))
                    {
                        onEntry(
                            name,
                            (FileAttributes)Marshal.ReadInt32(entry, Win32.IdBothDirInfo.FileAttributes),
                            Marshal.ReadInt64(entry, Win32.IdBothDirInfo.EndOfFile),
                            Marshal.ReadInt64(entry, Win32.IdBothDirInfo.AllocationSize));
                    }

                    if (next == 0)
                        break;
                    offset += next;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return 0;
    }

    /// <summary>The folder one level up, or null at the scan root (drill-up stops there).</summary>
    private static string? ParentOf(string path, string? scanRoot)
    {
        if (scanRoot is not null && string.Equals(Trim(path), Trim(scanRoot), StringComparison.OrdinalIgnoreCase))
            return null;
        var parent = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(parent) ? null : parent;

        static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\', '/') : p;
    }

    private static DirectoryListing Empty(string path, string error) =>
        new(path, null, Array.Empty<FolderStat>(), Array.Empty<FileStat>(), 0, 0, 0, error);
}
