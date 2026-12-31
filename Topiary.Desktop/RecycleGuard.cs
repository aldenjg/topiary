using System.IO;
using System.Runtime.InteropServices;

namespace Topiary.Desktop;

/// <summary>
/// The places on this machine Topiary refuses to delete. Separate from the rules
/// that use them so tests can describe a machine instead of depending on one.
/// </summary>
/// <param name="Trees">Off limits along with everything inside.</param>
/// <param name="Folders">Off limits themselves; what is inside them is not.</param>
/// <param name="UsersRoot">Usually C:\Users.</param>
/// <param name="Profile">The current user's profile.</param>
public sealed record ProtectedLocations(
    IReadOnlyList<string> Trees,
    IReadOnlyList<string> Folders,
    string UsersRoot,
    string Profile)
{
    public static ProtectedLocations ForThisMachine()
    {
        static string Known(Environment.SpecialFolder folder) =>
            Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

        var profile = Known(Environment.SpecialFolder.UserProfile);
        var local = Known(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Known(Environment.SpecialFolder.ApplicationData);
        var usersRoot = Path.GetDirectoryName(profile) ?? string.Empty;
        var publicProfile = Environment.GetEnvironmentVariable("PUBLIC") ?? Path.Combine(usersRoot, "Public");

        var trees = new List<string?>
        {
            Known(Environment.SpecialFolder.Windows),
            Known(Environment.SpecialFolder.ProgramFiles),
            Known(Environment.SpecialFolder.ProgramFilesX86),
            Known(Environment.SpecialFolder.CommonApplicationData),
            // The Start menu, the per-user registry hive's neighbour, the shell's caches.
            Path.Combine(local, "Microsoft", "Windows"),
            Path.Combine(roaming, "Microsoft", "Windows"),
            // Topiary itself, and the WebView2 profile it is running from.
            AppContext.BaseDirectory,
            Diagnostics.DataDirectory,
        };

        var folders = new List<string?>
        {
            usersRoot,
            profile,
            Path.Combine(profile, "AppData"),
            local,
            roaming,
            Path.Combine(profile, "AppData", "LocalLow"),
            Path.Combine(local, "Microsoft"),
            Path.Combine(roaming, "Microsoft"),
            Path.Combine(local, "Packages"),
            Path.Combine(local, "Programs"),
            Path.GetTempPath(),
            publicProfile,
            Known(Environment.SpecialFolder.CommonDesktopDirectory),
            Known(Environment.SpecialFolder.CommonDocuments),
            Known(Environment.SpecialFolder.CommonMusic),
            Known(Environment.SpecialFolder.CommonPictures),
            Known(Environment.SpecialFolder.CommonVideos),
            Path.Combine(publicProfile, "Downloads"),
        };

        // Where these folders are now, which OneDrive backup and the folder's own
        // Location tab both move, and where they were originally.
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.DesktopDirectory,
                     Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.MyMusic,
                     Environment.SpecialFolder.MyPictures,
                     Environment.SpecialFolder.MyVideos,
                 })
            folders.Add(Known(folder));
        foreach (var name in new[]
                 {
                     "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos",
                     "Contacts", "Favorites", "Links", "Saved Games", "Searches", "3D Objects",
                 })
            folders.Add(Path.Combine(profile, name));
        folders.Add(DownloadsFolder());
        folders.AddRange(OneDriveRoots());

        return new ProtectedLocations(Clean(trees), Clean(folders), Trim(usersRoot), Trim(profile));
    }

    /// <summary>Folders OneDrive syncs, where deleting reaches beyond this PC.</summary>
    public static IReadOnlyList<string> OneDriveRoots() =>
        Clean(new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
            .Select(Environment.GetEnvironmentVariable));

    private static string? DownloadsFolder()
    {
        // The one well-known folder Environment.SpecialFolder never learned about.
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        return SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var path) == 0 ? path : null;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        ref Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] out string? path);

    private static string[] Clean(IEnumerable<string?> paths) => paths
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Select(p => Trim(p!))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string Trim(string path) => path.TrimEnd('\\', '/');
}

/// <summary>
/// Decides, from the path alone, whether Topiary may move something to the
/// Recycle Bin. Pure functions: nothing here touches the disk.
///
/// The bin makes most mistakes recoverable, but not all of them. Windows without
/// its own files does not start, and then there is no bin to restore from.
/// </summary>
public static class RecycleGuard
{
    /// <summary>Names at the top of any drive that belong to Windows or its boot process.</summary>
    private static readonly HashSet<string> DriveRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "RECYCLER", "System Volume Information", "Recovery", "Boot", "EFI",
        "$WinREAgent", "$SysReset", "Config.Msi", "Documents and Settings",
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp",
        "bootmgr", "BOOTNXT", "BOOTSECT.BAK", "ntldr", "boot.ini",
    };

    /// <summary>
    /// Puts a path in the one spelling the rules compare, or explains why it cannot.
    /// Anything Windows would quietly rewrite is refused instead: "notes." and
    /// "notes " both open "notes", which may be a different file.
    /// </summary>
    public static bool TryNormalize(string? path, out string normalized, out string? reason)
    {
        normalized = string.Empty;
        reason = "That is not a path Topiary can delete safely.";

        if (string.IsNullOrWhiteSpace(path))
            return false;

        var candidate = path.Replace('/', '\\');
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "Network locations have no Recycle Bin, so deleting there would be permanent.";
            return false;
        }

        if (candidate.Length < 3 || !char.IsAsciiLetter(candidate[0]) || candidate[1] != ':' || candidate[2] != '\\')
            return false;
        if (candidate.IndexOf(':', 2) >= 0)
            return false; // an alternate data stream, not a file

        if (candidate.Length > 3)
            candidate = candidate.TrimEnd('\\');

        string full;
        try { full = Path.GetFullPath(candidate); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!string.Equals(full, candidate, StringComparison.Ordinal))
            return false;

        normalized = full;
        reason = null;
        return true;
    }

    /// <summary>
    /// Why this path is off limits, or null if it is not. Expects a path from
    /// <see cref="TryNormalize"/>.
    /// </summary>
    public static string? Refuse(string path, ProtectedLocations locations)
    {
        if (path.Length <= 3)
            return "This is a whole drive. Topiary does not delete drives.";

        var segments = path[3..].Split('\\');
        if (DriveRootNames.Contains(segments[0]))
            return $"{segments[0]} belongs to Windows, so Topiary leaves it alone.";

        foreach (var tree in locations.Trees)
        {
            if (IsWithin(path, tree))
                return $"This is inside {tree}. Windows or installed apps depend on what is there, " +
                       "so Topiary leaves it alone. To remove an app, use Installed apps in Windows Settings.";
        }

        foreach (var folder in locations.Folders)
        {
            if (Same(path, folder))
                return "Windows expects this folder to exist, so Topiary does not delete it. " +
                       "You can delete things inside it.";
        }

        // Deleting a parent deletes the child, whatever the child's own rule says.
        var contained = locations.Trees.Concat(locations.Folders).FirstOrDefault(p => IsWithin(p, path));
        if (contained is not null)
            return $"This contains {contained}, which Topiary does not delete.";

        if (locations.UsersRoot.Length > 0 && IsWithin(path, locations.UsersRoot))
        {
            var inPublic = IsWithin(path, Path.Combine(locations.UsersRoot, "Public"));
            if (!inPublic && !IsWithin(path, locations.Profile))
                return "This belongs to another account on this PC, so Topiary leaves it alone.";
        }

        // The registry hive for this account, and its logs.
        if (Same(Path.GetDirectoryName(path) ?? string.Empty, locations.Profile) &&
            Path.GetFileName(path).StartsWith("NTUSER.", StringComparison.OrdinalIgnoreCase))
            return "This file holds your Windows account settings, so Topiary leaves it alone.";

        return null;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or lies inside it.</summary>
    public static bool IsWithin(string path, string root)
    {
        path = path.TrimEnd('\\', '/');
        root = root.TrimEnd('\\', '/');
        if (root.Length == 0)
            return false;
        return Same(path, root) || path.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase);
    }

    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
