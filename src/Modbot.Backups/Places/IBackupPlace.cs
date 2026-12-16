namespace Modbot.Backups.Places;

/// <summary>A place backups are kept: a folder on disk, or a bucket.</summary>
/// <remarks>
/// Every method takes a file name that <see cref="BackupNames.IsBackup"/> accepts and refuses any
/// other, so no mistake here can touch a file that is not a backup.
/// </remarks>
public interface IBackupPlace
{
    /// <summary><c>folder</c> or <c>bucket</c>.</summary>
    string Kind { get; }

    /// <summary>
    /// Copies a locked backup here, then reads it back and compares its size and SHA-256 with what
    /// was sent. Returns the problem in one sentence, or null when it is there and the same.
    /// </summary>
    Task<string?> PutAsync(string name, string lockedFile, byte[] sha256, long bytes, CancellationToken ct);

    /// <summary>The backups here, by name.</summary>
    Task<IReadOnlyList<string>> ListAsync(CancellationToken ct);

    /// <summary>Deletes one backup. A name that is not a backup's is refused.</summary>
    Task DeleteAsync(string name, CancellationToken ct);

    /// <summary>
    /// A local file holding at least the start of a backup, for checking a recovery key. A folder
    /// gives the file itself; a bucket copies the first part into the work folder.
    /// </summary>
    Task<string?> StartOfAsync(string name, string workFolder, CancellationToken ct);
}
