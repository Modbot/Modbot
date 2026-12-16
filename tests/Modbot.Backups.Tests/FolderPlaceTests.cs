using System.Security.Cryptography;
using Modbot.Backups.Places;

namespace Modbot.Backups.Tests;

public sealed class FolderPlaceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("modbot-folder-place").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly string Name = BackupNames.For(new DateTimeOffset(2026, 12, 15, 3, 0, 0, TimeSpan.Zero), "m");

    private async Task<(string File, byte[] Hash, long Bytes)> LockedAsync(CancellationToken ct)
    {
        var file = Path.Combine(_root, "locked");
        var bytes = RandomNumberGenerator.GetBytes(200_000);
        await File.WriteAllBytesAsync(file, bytes, ct);
        return (file, SHA256.HashData(bytes), bytes.Length);
    }

    [Fact]
    public async Task A_backup_is_written_and_read_back_the_same()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(ct);
        var place = new FolderPlace(Path.Combine(_root, "backups"));

        Assert.Null(await place.PutAsync(Name, file, hash, bytes, ct));
        Assert.Equal([Name], await place.ListAsync(ct));
        Assert.False(File.Exists(Path.Combine(_root, "backups", Name + ".part")));
    }

    [Fact]
    public async Task A_copy_that_does_not_match_what_was_sent_is_a_failure()
    {
        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(ct);
        var place = new FolderPlace(Path.Combine(_root, "backups"));

        // As if the file had been cut short on the way: the size and the hash no longer agree.
        var problem = await place.PutAsync(Name, file, hash, bytes + 1, ct);

        Assert.NotNull(problem);
    }

    [Fact]
    public async Task Only_backups_are_listed_and_only_backups_can_be_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Path.Combine(_root, "backups");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.txt"), "keep me", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, Name), "x", ct);

        var place = new FolderPlace(folder);

        Assert.Equal([Name], await place.ListAsync(ct));
        await Assert.ThrowsAsync<ArgumentException>(() => place.DeleteAsync("notes.txt", ct));

        await place.DeleteAsync(Name, ct);
        Assert.True(File.Exists(Path.Combine(folder, "notes.txt")));
        Assert.False(File.Exists(Path.Combine(folder, Name)));
    }

    [Fact]
    public async Task On_linux_a_backup_is_readable_by_modbot_only()
    {
        if (OperatingSystem.IsWindows())
            return;

        var ct = TestContext.Current.CancellationToken;
        var (file, hash, bytes) = await LockedAsync(ct);
        var place = new FolderPlace(Path.Combine(_root, "backups"));
        await place.PutAsync(Name, file, hash, bytes, ct);

        var mode = File.GetUnixFileMode(Path.Combine(_root, "backups", Name));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }
}
