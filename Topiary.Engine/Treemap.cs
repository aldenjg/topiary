using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Topiary.Engine;

public enum TreemapKind
{
    Folder,
    File,
    /// <summary>Files of one extension in one folder, each too small to show alone.</summary>
    Group,
}

/// <summary>
/// One area of the treemap. <paramref name="Name"/> is the last part of the path,
/// or the extension for a group. What a folder's children do not account for is
/// left for the UI to show as such: it is small, not missing.
/// </summary>
public sealed record TreemapNode(
    string Name,
    TreemapKind Kind,
    long Bytes,
    long AllocatedBytes,
    long FileCount,
    IReadOnlyList<TreemapNode> Children);

/// <summary>
/// Picks what is big enough to see in a treemap of a finished scan.
///
/// <para>The scan keeps a total for every folder but not a list of every file, so
/// the folders come from the index and the files are read live, in the folders that
/// hold enough of them to be visible. On a full drive that is a few thousand
/// directory reads instead of hundreds of thousands.</para>
/// </summary>
public static class Treemap
{
    /// <summary>
    /// Anything smaller than this fraction of the whole is left out. A map of
    /// 1400 x 300 pixels gives such an entry about ten of them.
    /// </summary>
    public const double DefaultCutoff = 1.0 / 40_000;

    private static readonly IReadOnlyList<TreemapNode> None = Array.Empty<TreemapNode>();

    public static TreemapNode? Build(IScanIndex index, double cutoff = DefaultCutoff, CancellationToken ct = default)
    {
        if (index.TryGetFolder(index.RootPath) is not { } root)
            return null;

        // Both bases, so that switching between them does not need another trip.
        var minBytes = Math.Max(1, (long)(root.Bytes * cutoff));
        var minAllocated = Math.Max(1, (long)(root.AllocatedBytes * cutoff));
        bool IsVisible(long bytes, long allocated) => bytes >= minBytes || allocated >= minAllocated;

        // Totals are recursive, so a visible folder's ancestors are all visible too
        // and one pass is enough to find a connected tree.
        var children = new Dictionary<string, List<FolderStat>>(StringComparer.OrdinalIgnoreCase);
        var visible = new List<FolderStat> { root };
        foreach (var folder in index.Folders)
        {
            if (!IsVisible(folder.Bytes, folder.AllocatedBytes) || ReferenceEquals(folder, root))
                continue;
            if (Path.GetDirectoryName(folder.Path) is not { } parent)
                continue;

            visible.Add(folder);
            if (!children.TryGetValue(parent, out var siblings))
                children[parent] = siblings = new List<FolderStat>();
            siblings.Add(folder);
        }

        var files = new ConcurrentDictionary<string, IReadOnlyList<TreemapNode>>(StringComparer.OrdinalIgnoreCase);
        var known = index.LargestFiles
            .ToLookup(f => Path.GetDirectoryName(f.Path) ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        Parallel.ForEach(
            visible,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct },
            folder =>
            {
                // Only worth opening if what its visible subfolders leave over could
                // hold something visible.
                var inFolders = children.GetValueOrDefault(folder.Path);
                var restBytes = folder.Bytes - (inFolders?.Sum(f => f.Bytes) ?? 0);
                var restAllocated = folder.AllocatedBytes - (inFolders?.Sum(f => f.AllocatedBytes) ?? 0);
                if (IsVisible(restBytes, restAllocated))
                    files[folder.Path] = FilesIn(folder.Path, known[folder.Path], IsVisible);
            });

        return Node(root);

        TreemapNode Node(FolderStat folder)
        {
            var inside = children.TryGetValue(folder.Path, out var folders) ? folders.Select(Node) : None;
            return new TreemapNode(
                Path.GetFileName(folder.Path) is { Length: > 0 } name ? name : folder.Path,
                TreemapKind.Folder,
                folder.Bytes,
                folder.AllocatedBytes,
                folder.FileCount,
                inside.Concat(files.GetValueOrDefault(folder.Path, None)).ToArray());
        }
    }

    private static IReadOnlyList<TreemapNode> FilesIn(
        string path, IEnumerable<FileStat> known, Func<long, long, bool> isVisible)
    {
        var nodes = new List<TreemapNode>();
        var byExtension = new Dictionary<string, (long Bytes, long Allocated, long Count)>(StringComparer.OrdinalIgnoreCase);

        var error = DirectoryExplorer.Read(path, (name, attributes, bytes, allocated) =>
        {
            if ((attributes & FileAttributes.Directory) != 0)
                return;
            if (isVisible(bytes, allocated))
            {
                nodes.Add(new TreemapNode(name, TreemapKind.File, bytes, allocated, 1, None));
                return;
            }
            var extension = Path.GetExtension(name).ToLowerInvariant();
            var sum = byExtension.GetValueOrDefault(extension);
            byExtension[extension] = (sum.Bytes + bytes, sum.Allocated + allocated, sum.Count + 1);
        });

        // The fast scan sees inside folders this process cannot open. The largest
        // files it found there are still worth showing.
        if (error != 0)
        {
            return known
                .Where(f => isVisible(f.Bytes, f.AllocatedBytes))
                .Select(f => new TreemapNode(Path.GetFileName(f.Path), TreemapKind.File, f.Bytes, f.AllocatedBytes, 1, None))
                .ToArray();
        }

        nodes.AddRange(byExtension
            .Where(e => isVisible(e.Value.Bytes, e.Value.Allocated))
            .Select(e => new TreemapNode(e.Key, TreemapKind.Group, e.Value.Bytes, e.Value.Allocated, e.Value.Count, None)));
        return nodes;
    }
}
