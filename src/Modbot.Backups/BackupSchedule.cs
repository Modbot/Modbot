using Modbot.Core.Data.Entities;

namespace Modbot.Backups;

/// <summary>
/// When the next backup is due.
/// </summary>
/// <remarks>
/// <para>
/// Worked out from the last good backup rather than from a timer, so a Modbot that was down at the
/// hour catches up as soon as it starts, and a backup made by hand counts. The next one is due at
/// the set hour one period after the slot the last good one belongs to: a backup made at 03:05 is
/// the 03:00 slot's, and the next is due at 03:00 the next day (or week), not at 03:05, so the time
/// does not creep later each day.
/// </para>
/// <para>
/// The very first backup is due at once: a deployment that has just turned backups on should not
/// wait until tomorrow night to have one.
/// </para>
/// <para>
/// A failed run is not tried again for <see cref="RetryAfterFailure"/>: a dump can take hours, and
/// one that fails every hour would spend the machine on failing.
/// </para>
/// </remarks>
public static class BackupSchedule
{
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(3);

    /// <summary>The last scheduled slot at or before <paramref name="at"/>: that day at the hour, or the day before.</summary>
    public static DateTimeOffset SlotOf(DateTimeOffset at, int atHour)
    {
        var utc = at.ToUniversalTime();
        var slot = new DateTimeOffset(utc.Year, utc.Month, utc.Day, Math.Clamp(atHour, 0, 23), 0, 0, TimeSpan.Zero);
        return slot > utc ? slot.AddDays(-1) : slot;
    }

    /// <summary>When the next backup is due, given the last good one.</summary>
    public static DateTimeOffset NextDue(DateTimeOffset? lastGood, DateTimeOffset now, string every, int atHour)
        => lastGood is { } last
            ? SlotOf(last, atHour) + BackupPeriods.Length(every)
            : SlotOf(now, atHour);

    /// <summary>Whether a backup should be made now.</summary>
    public static bool IsDue(
        DateTimeOffset now,
        string every,
        int atHour,
        DateTimeOffset? lastGood,
        DateTimeOffset? lastFailed)
    {
        if (lastFailed is { } failed && (lastGood is null || failed > lastGood) && now - failed < RetryAfterFailure)
            return false;

        return now >= NextDue(lastGood, now, every, atHour);
    }
}
