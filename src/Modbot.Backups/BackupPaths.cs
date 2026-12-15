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

    /// <summary>The folder backups go to: the one set, read against Modbot's folder when it is relative, or the default.</summary>
    public string FolderFor(string? configured)
        => string.IsNullOrWhiteSpace(configured)
            ? DefaultFolder
            : Path.GetFullPath(configured.Trim(), Root);
}
