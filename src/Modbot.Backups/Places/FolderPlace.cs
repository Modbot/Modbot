using System.Security.Cryptography;

namespace Modbot.Backups.Places;

/// <summary>
/// Backups in a folder on disk: <c>/app/data/backups</c> unless another is set.
/// </summary>
/// <remarks>
/// A folder on the same drive as PostgreSQL does not survive that drive dying; it protects against
/// mistakes, not a dead disk. The docs say so, and Health says "same disk" while it is the only
/// place. A file is written under a temporary name and renamed into place, so a half-written file
/// never carries a backup's name. On Linux it is readable by Modbot's own user only.
/// </remarks>
public sealed class FolderPlace : IBackupPlace
{
    private readonly string _folder;

    public FolderPlace(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
    }

    public string Kind => "folder";

    public string Folder => _folder;

    public async Task<string?> PutAsync(string name, string lockedFile, byte[] sha256, long bytes, CancellationToken ct)
    {
        Refuse(name);

        try
        {
            Directory.CreateDirectory(_folder);

            var final = Path.Combine(_folder, name);
            var part = final + ".part";

            await using (var source = File.OpenRead(lockedFile))
            await using (var target = OwnerOnly(part))
                await source.CopyToAsync(target, ct).ConfigureAwait(false);

            File.Move(part, final, overwrite: true);

            var (hash, length) = await HashAsync(final, ct).ConfigureAwait(false);

            if (length != bytes || !CryptographicOperations.FixedTimeEquals(hash, sha256))
                return $"The backup read back from {_folder} was not the same as the one written.";

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not write to {_folder}: {e.Message}";
        }
    }

    public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_folder))
            return Task.FromResult<IReadOnlyList<string>>([]);

        IReadOnlyList<string> names = [.. Directory.EnumerateFiles(_folder)
            .Select(Path.GetFileName)
            .Where(BackupNames.IsBackup)
            .Select(n => n!)];

        return Task.FromResult(names);
    }

    public Task DeleteAsync(string name, CancellationToken ct)
    {
        Refuse(name);

        var path = Path.Combine(_folder, name);
        if (File.Exists(path))
            File.Delete(path);

        return Task.CompletedTask;
    }

    public Task<string?> StartOfAsync(string name, string workFolder, CancellationToken ct)
    {
        Refuse(name);

        var path = Path.Combine(_folder, name);
        return Task.FromResult(File.Exists(path) ? path : null);
    }

    /// <summary>The size and SHA-256 of a file, read as a stream.</summary>
    public static async Task<(byte[] Hash, long Bytes)> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return (hash, stream.Length);
    }

    /// <summary>A new file only Modbot's own user can read, on systems that have such a thing.</summary>
    public static FileStream OwnerOnly(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };

        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        return new FileStream(path, options);
    }

    private static void Refuse(string name)
    {
        if (!BackupNames.IsBackup(name))
            throw new ArgumentException("That is not a backup's name.", nameof(name));
    }
}
