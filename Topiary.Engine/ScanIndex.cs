using System;
using System.Collections.Generic;

namespace Topiary.Engine;

/// <summary>
/// Dictionary-backed folder index shared by both engines. Holds the recursive
/// totals for every folder a scan covered so drill-down is a lookup, not a
/// re-walk. Public because the elevated scan helper rebuilds one from the
/// folder list it receives over the pipe.
/// </summary>
public sealed class ScanIndex : IScanIndex
{
    private readonly Dictionary<string, FolderStat> _folders;

    public ScanIndex(string rootPath, IEnumerable<FolderStat> folders, IReadOnlyList<FileStat> largestFiles)
    {
        RootPath = Normalize(rootPath);
        LargestFiles = largestFiles;
        _folders = new Dictionary<string, FolderStat>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
            _folders[Normalize(folder.Path)] = folder;
    }

    public string RootPath { get; }

    public int FolderCount => _folders.Count;

    public IReadOnlyList<FileStat> LargestFiles { get; }

    public IEnumerable<FolderStat> Folders => _folders.Values;

    public FolderStat? TryGetFolder(string path) =>
        _folders.TryGetValue(Normalize(path), out var stat) ? stat : null;

    /// <summary>
    /// One canonical spelling per folder. A drive root keeps its separator ("C:" and
    /// "C:\" are the same folder and must not be two keys); everything else drops
    /// any trailing separator.
    /// </summary>
    private static string Normalize(string path)
    {
        if (path.Length == 2 && path[1] == ':')
            return path + '\\';
        if (path.Length > 3 && (path.EndsWith('\\') || path.EndsWith('/')))
            return path.TrimEnd('\\', '/');
        return path;
    }
}
