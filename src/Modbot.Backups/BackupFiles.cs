using Microsoft.EntityFrameworkCore;
using Modbot.Backups.Places;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;

namespace Modbot.Backups;

/// <summary>
/// The places backups are kept, as the settings row says right now.
/// </summary>
public sealed class BackupFiles
{
    private readonly ModbotContext _db;
    private readonly ISecretProtector _protector;
    private readonly BackupPaths _paths;

    public BackupFiles(ModbotContext db, ISecretProtector protector, BackupPaths paths)
    {
        _db = db;
        _protector = protector;
        _paths = paths;
    }

    /// <summary>
    /// The places the next backup goes, or the sentence that says why one of them cannot be used.
    /// The caller disposes the places that are disposable.
    /// </summary>
    public (IReadOnlyList<IBackupPlace> Places, string? Problem) PlacesFor(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var bucket = BackupBuckets.For(settings, _protector);
        var writesTo = BackupBuckets.WritesTo(settings.BackupsWhere, bucket is not null);
        var places = new List<IBackupPlace>();

        if (BackupBuckets.IncludesFolder(writesTo))
            places.Add(new FolderPlace(_paths.FolderFor(settings.BackupsFolder)));

        if (BackupBuckets.IncludesBucket(writesTo))
        {
            if (bucket is null)
                return (places, "No bucket is set up for backups.");

            places.Add(BucketPlace.Create(bucket));
        }

        return (places, null);
    }

    /// <summary>
    /// A local file holding the start of the newest backup, for Check my recovery key. Null when
    /// there is no backup yet.
    /// </summary>
    public async Task<string?> NewestLockedStartAsync(CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        var (places, _) = PlacesFor(settings);

        try
        {
            foreach (var place in places)
            {
                var names = await place.ListAsync(ct).ConfigureAwait(false);

                if (BackupNames.OldestFirst(names).LastOrDefault() is { } newest)
                {
                    Directory.CreateDirectory(_paths.WorkFolder);
                    return await place.StartOfAsync(newest, _paths.WorkFolder, ct).ConfigureAwait(false);
                }
            }

            return null;
        }
        finally
        {
            foreach (var place in places.OfType<IDisposable>())
                place.Dispose();
        }
    }
}
