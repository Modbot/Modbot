namespace Modbot.Backups;

/// <summary>
/// The folders a backup uses on this machine.
/// </summary>
/// <remarks>
/// Both sit under <c>data</c> in Modbot's own folder, which is <c>/app/data</c> in the image: the
/// <c>modbot-data</c> volume on compose, and the volume a Railway operator mounts there. The work
/// folder holds the backup before it is locked; it is emptied after every run and at every start.
/// </remarks>
/// <param name="Root">Modbot's own folder, that relative folder settings are read against.</param>
/// <param name="DefaultFolder">Where backups go when no folder is set.</param>
/// <param name="WorkFolder">Where a backup is made before it is locked.</param>
public sealed record BackupPaths(string Root, string DefaultFolder, string WorkFolder)
{
    public static BackupPaths Under(string contentRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);

        var root = Path.GetFullPath(contentRoot);

        return new BackupPaths(
            root,
            Path.Combine(root, "data", "backups"),
            Path.Combine(root, "data", "backup-work"));
    }

    /// <summary>
    /// Why a folder typed in for backups is refused, or null when it may be used. Any drive may be
    /// mounted anywhere, so this does not ask for a folder under <c>data</c>; it refuses only the
    /// places where a backup file would be served or mixed up with Modbot's own files: the folder
    /// the web app is served from, Modbot's install folder (outside its <c>data</c> folder, which is
    /// where volumes go), and the work folder. Links are followed first, so a link from elsewhere
    /// into one of those is refused too.
    /// </summary>
    /// <param name="configured">The folder as typed. Null or empty means the default, which is always fine.</param>
    /// <param name="webRoot">The folder the web app's files are served from, when known.</param>
    public string? RefusalFor(string? configured, string? webRoot)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return null;

        var text = configured.Trim();

        if (!Path.IsPathRooted(text))
            return "The folder must be a full path, starting with /.";

        string folder;
        try
        {
            folder = RealPath(Path.GetFullPath(text));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "That folder cannot be read.";
        }

        if (!string.IsNullOrWhiteSpace(webRoot) && Inside(folder, RealPath(Path.GetFullPath(webRoot))))
            return "Backups cannot go in the folder the web app is served from.";

        if (Inside(folder, RealPath(WorkFolder)))
            return "Backups cannot go in the backup work folder.";

        var data = RealPath(Path.Combine(Root, "data"));

        foreach (var install in new[] { Root, AppContext.BaseDirectory })
        {
            if (Inside(folder, RealPath(Path.GetFullPath(install))) && !Inside(folder, data))
                return "Backups cannot go in Modbot's own install folder.";
        }

        return null;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    internal static bool Inside(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var a = Trim(path);
        var b = Trim(folder);

        return string.Equals(a, b, comparison)
               || a.StartsWith(b.EndsWith(Path.DirectorySeparatorChar) ? b : b + Path.DirectorySeparatorChar, comparison);

        static string Trim(string p)
        {
            var root = Path.GetPathRoot(p) ?? string.Empty;
            var trimmed = p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }
    }

    /// <summary>
    /// The full path with every link along it followed to where it really points. Parts that do not
    /// exist yet are kept as they are.
    /// </summary>
    internal static string RealPath(string full, int depth = 0)
    {
        if (depth > 40)
            throw new IOException("Too many links.");

        var root = Path.GetPathRoot(full) ?? string.Empty;
        var current = root;
        var parts = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        foreach (var part in parts)
        {
            var next = Path.Combine(current, part);
            FileSystemInfo info = new DirectoryInfo(next);

            if (info.LinkTarget is null)
                info = new FileInfo(next);

            if (info.LinkTarget is { } target)
            {
                var resolved = Path.GetFullPath(target, current);
                next = RealPath(resolved, depth + 1);
            }

            current = next;
        }

        return current;
    }

    /// <summary>The folder backups go to: the one set, read against Modbot's folder when it is relative, or the default.</summary>
    public string FolderFor(string? configured)
        => string.IsNullOrWhiteSpace(configured)
            ? DefaultFolder
            : Path.GetFullPath(configured.Trim(), Root);
}
