namespace Modbot.Core.Data.Entities;

/// <summary>Where a backup is written. Stored as text.</summary>
public static class BackupPlaces
{
    /// <summary>The bucket when there is one, the folder until then.</summary>
    public const string Automatic = "automatic";

    public const string Folder = "folder";

    public const string Bucket = "bucket";

    /// <summary>Both the folder and the bucket.</summary>
    public const string Both = "both";

    public static IReadOnlyList<string> All { get; } = [Automatic, Folder, Bucket, Both];

    public static bool IsKnown(string? place) => place is not null && All.Contains(place, StringComparer.Ordinal);
}

/// <summary>How often a backup is made. Stored as text.</summary>
public static class BackupPeriods
{
    public const string Day = "day";

    public const string Week = "week";

    public static bool IsKnown(string? period) => period is Day or Week;

    public static TimeSpan Length(string? period) => period == Week ? TimeSpan.FromDays(7) : TimeSpan.FromDays(1);
}

/// <summary>How a backup run ended. Stored as text.</summary>
public static class BackupOutcomes
{
    public const string Running = "running";

    /// <summary>Made, written and checked.</summary>
    public const string Ok = "ok";

    public const string Failed = "failed";
}

/// <summary>
/// One backup run: when it ran, what it wrote, and whether its checks passed.
/// </summary>
/// <remarks>
/// <para>
/// Kept in the database, so it is lost with the database. At restore time the truth about which
/// backups exist is the folder or the bucket itself; these rows are only what the Health page and
/// the Backups card read while Modbot is running.
/// </para>
/// <para>
/// Never holds anything secret: no key, no password, no part of the backup.
/// </para>
/// </remarks>
public class BackupRun
{
    public long Id { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary><see cref="BackupOutcomes"/>.</summary>
    public string Outcome { get; set; } = BackupOutcomes.Running;

    /// <summary>Started with Back up now rather than by the schedule.</summary>
    public bool Manual { get; set; }

    /// <summary>The backup's file name, the same in the folder and the bucket.</summary>
    public string? FileName { get; set; }

    /// <summary><see cref="BackupPlaces"/> other than automatic: where this one was written.</summary>
    public string? Place { get; set; }

    /// <summary>The size of the locked file.</summary>
    public long? Bytes { get; set; }

    /// <summary>When every check that applies to this run had passed.</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>What the checks found, in a few words: "142 tables, read back".</summary>
    public string? CheckResult { get; set; }

    /// <summary>
    /// What the full test restore found, when this run made one: "restored, 142 tables, row counts
    /// match", or why it could not be made. Null when this run did not try.
    /// </summary>
    public string? RestoreTestResult { get; set; }

    /// <summary>True when the full test restore passed, false when it failed, null when it was not tried or not possible.</summary>
    public bool? RestoreTestPassed { get; set; }

    /// <summary>Why the run failed, in one sentence. Null when it did not.</summary>
    public string? Error { get; set; }

    /// <summary>The newest database migration in the backup, so it is clear which Modbot can restore it.</summary>
    public string? MigrationId { get; set; }

    /// <summary>The Modbot version that made it.</summary>
    public string? AppVersion { get; set; }
}
