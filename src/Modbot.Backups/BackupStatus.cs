using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Backups;

/// <summary>The states the Health page's Last backup line can be in.</summary>
public static class BackupStates
{
    public const string Off = "off";

    /// <summary>On, and no backup has passed yet.</summary>
    public const string NoneYet = "noneYet";

    public const string Ok = "ok";

    /// <summary>On, and the newest good backup is too old.</summary>
    public const string Old = "old";

    /// <summary>The last run failed and nothing newer passed.</summary>
    public const string Failed = "failed";
}

/// <summary>How backups are doing, as the Health page and the health emails both read it.</summary>
/// <param name="State"><see cref="BackupStates"/>.</param>
/// <param name="LastGoodAt">When the newest good backup was started.</param>
/// <param name="LastGoodBytes">Its size.</param>
/// <param name="Error">Why the last run failed, when it did and nothing newer passed.</param>
/// <param name="SameDisk">Backups go only to a folder on this machine.</param>
/// <param name="Problem">Whether the health check should say something.</param>
/// <param name="Detail">The one sentence the health check says. Empty when there is no problem.</param>
public sealed record BackupStatus(
    string State,
    DateTimeOffset? LastGoodAt,
    long? LastGoodBytes,
    string? Error,
    bool SameDisk,
    bool Problem,
    string Detail)
{
    /// <summary>
    /// How old the newest good backup may get before it is a problem: a period and half a day, so
    /// one missed night shows the next afternoon and one missed week the same day.
    /// </summary>
    public static TimeSpan OldAfter(string? every) => BackupPeriods.Length(every) + TimeSpan.FromHours(12);

    public static async Task<BackupStatus> ReadAsync(ModbotContext db, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);

        var lastGood = await db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Ok)
            .OrderByDescending(r => r.StartedAt)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var lastFinished = await db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome != BackupOutcomes.Running)
            .OrderByDescending(r => r.StartedAt)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        return From(settings, lastGood, lastFinished, now);
    }

    /// <summary>The same, from rows already read.</summary>
    public static BackupStatus From(Settings? settings, BackupRun? lastGood, BackupRun? lastFinished, DateTimeOffset now)
    {
        var on = settings?.BackupsOn ?? false;
        var sameDisk = settings is not null
                       && BackupBuckets.WritesTo(settings.BackupsWhere, BackupBuckets.Ready(settings)) == BackupPlaces.Folder;

        var failed = lastFinished is { Outcome: BackupOutcomes.Failed } && (lastGood is null || lastFinished.StartedAt > lastGood.StartedAt)
            ? lastFinished
            : null;

        string state;

        if (!on)
            state = BackupStates.Off;
        else if (failed is not null)
            state = BackupStates.Failed;
        else if (lastGood is null)
            state = BackupStates.NoneYet;
        else if (now - lastGood.StartedAt > OldAfter(settings!.BackupsEvery))
            state = BackupStates.Old;
        else
            state = BackupStates.Ok;

        // Off is a choice, not a problem: a deployment that chose no backups is not nagged. "None
        // yet" becomes one once the first backup is as late as a missed one would be.
        var waitedTooLong = state == BackupStates.NoneYet
                            && settings?.BackupsOnSince is { } since
                            && now - since > OldAfter(settings.BackupsEvery);

        var problem = state is BackupStates.Old or BackupStates.Failed || waitedTooLong;

        var detail = !problem
            ? string.Empty
            : state == BackupStates.Failed
                ? (lastGood is null
                    ? $"The last backup failed: {failed!.Error}"
                    : $"The last backup failed: {failed!.Error} The last good one was {Ago(now - lastGood.StartedAt)} ago.")
                : lastGood is null
                    ? "No backup has been made since backups were turned on."
                    : $"The last good backup was {Ago(now - lastGood.StartedAt)} ago.";

        return new BackupStatus(
            state,
            lastGood?.StartedAt,
            lastGood?.Bytes,
            failed?.Error,
            sameDisk,
            problem,
            detail);
    }

    private static string Ago(TimeSpan span) => Core.Time.TimeWords.Length(span);
}
