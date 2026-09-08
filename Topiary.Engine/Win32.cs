using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Topiary.Engine;

internal static class Win32
{
    internal const uint FILE_LIST_DIRECTORY = 0x0001;
    internal const uint FILE_SHARE_READ = 0x1;
    internal const uint FILE_SHARE_WRITE = 0x2;
    internal const uint FILE_SHARE_DELETE = 0x4;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_NO_MORE_FILES = 18;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    /// <summary>
    /// Bulk directory enumeration. Unlike FindFirstFileEx this reports
    /// <c>AllocationSize</c> (the clusters the volume actually gave the file) and
    /// <c>FileId</c> (which identifies hard links to the same data), both of which
    /// Topiary needs to report disk usage honestly.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        FILE_INFO_BY_HANDLE_CLASS infoClass,
        IntPtr lpFileInformation,
        uint dwBufferSize);

    internal enum FILE_INFO_BY_HANDLE_CLASS
    {
        FileIdBothDirectoryInfo = 10,
        FileIdBothDirectoryRestartInfo = 11,
    }

    /// <summary>
    /// Field offsets inside FILE_ID_BOTH_DIR_INFO. The struct is variable-length
    /// (the name is a trailing array), so it is read by offset rather than marshalled.
    /// </summary>
    internal static class IdBothDirInfo
    {
        internal const int NextEntryOffset = 0;   // ULONG
        internal const int EndOfFile = 40;        // LARGE_INTEGER  (logical size)
        internal const int AllocationSize = 48;   // LARGE_INTEGER  (size on disk)
        internal const int FileAttributes = 56;   // ULONG
        internal const int FileNameLength = 60;   // ULONG, in bytes
        internal const int FileId = 96;           // LARGE_INTEGER
        internal const int FileName = 104;        // WCHAR[]
        internal const int MinimumSize = 104;
    }

    /// <summary>Prefixes a fully-qualified path with \\?\ so paths longer than MAX_PATH work.</summary>
    internal static string ToExtendedLengthPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + path.Substring(2);
        return @"\\?\" + path;
    }

    /// <summary>Opens a directory for enumeration. Returns an invalid handle on denial.</summary>
    internal static SafeFileHandle OpenDirectory(string path)
    {
        return CreateFileW(
            ToExtendedLengthPath(path),
            FILE_LIST_DIRECTORY,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);
    }
}
