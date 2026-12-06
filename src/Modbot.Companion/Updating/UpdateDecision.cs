namespace Modbot.Companion.Updating;

/// <summary>What the start should install.</summary>
public enum UpdateInstall
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>The update that was downloaded earlier.</summary>
    Pending,

    /// <summary>The older version the moderator asked to go back to.</summary>
    GoBack,
}

/// <summary>What one start learns from the update record.</summary>
/// <param name="Trouble">An update that failed, to show, or null.</param>
/// <param name="GoBackTo">The version the window offers to go back to, or null.</param>
/// <param name="Install">What to install before the window opens.</param>
/// <param name="SafeStart">True after two starts in a row that did not last: open only the window.</param>
/// <param name="Write">The record to save now, or null when it stays as it is.</param>
public sealed record UpdateVerdict(
    UpdateTrouble? Trouble,
    string? GoBackTo,
    UpdateInstall Install,
    bool SafeStart,
    UpdateRecord? Write)
{
    /// <summary>A start with no record and nothing waiting.</summary>
    public static UpdateVerdict Nothing { get; } = new(null, null, UpdateInstall.None, false, null);
}

/// <summary>
/// Reads the update record against the version that is running and says what happened to the last
/// update. Pure: no files, no clock, no installer.
/// </summary>
/// <remarks>
/// A version counts as working once it has run for a minute with its window open (<see cref="Confirm"/>).
/// A version that starts twice without that is reported as not starting properly, and a third start
/// opens only the window, so a version that crashes on start can still be gone back from.
/// </remarks>
public static class UpdateDecision
{
    /// <summary>How long after an update the window offers to go back to the version before it.</summary>
    public static readonly TimeSpan GoBackFor = TimeSpan.FromDays(14);

    /// <summary>
    /// What this start should do and show.
    /// </summary>
    /// <param name="record">The saved record, or null when there is none.</param>
    /// <param name="running">The version that is running.</param>
    /// <param name="pending">The version of an update downloaded earlier and waiting, or null.</param>
    /// <param name="now">The time now.</param>
    public static UpdateVerdict Decide(UpdateRecord? record, string running, string? pending, DateTimeOffset now)
    {
        var verdict = Row(record, running, pending, now);

        // A version the moderator went back from is not installed again by a later check.
        if (verdict.Install == UpdateInstall.Pending
            && record?.Skip is { Length: > 0 } skip
            && UpdateVersion.Same(pending, skip))
        {
            verdict = verdict with { Install = UpdateInstall.None };
        }

        return verdict;
    }

    private static UpdateVerdict Row(UpdateRecord? record, string running, string? pending, DateTimeOffset now)
    {
        var waiting = pending is null ? UpdateInstall.None : UpdateInstall.Pending;

        if (record is null)
            return new UpdateVerdict(null, null, waiting, false, null);

        // This version is the one the record was written for: the update installed.
        if (UpdateVersion.Same(record.To, running))
        {
            if (record.Confirmed)
                return new UpdateVerdict(null, GoBackOffer(record, now), waiting, false, null);

            var failedStarts = record.Starts;
            return new UpdateVerdict(
                failedStarts >= 1 ? new UpdateTrouble(UpdateTroubleKind.DidNotStart, running, running) : null,
                failedStarts >= 1 && !record.Back && record.From.Length > 0 ? record.From : null,
                waiting,
                failedStarts >= 2,
                record with { Starts = failedStarts + 1 });
        }

        // Still the version the update started from: it was asked for, or it did not install.
        if (!record.Confirmed && record.From.Length > 0 && UpdateVersion.Same(record.From, running))
        {
            if (record.Tries == 0)
                return new UpdateVerdict(null, null, record.Back ? UpdateInstall.GoBack : waiting, false, null);

            if (record.Back)
                return new UpdateVerdict(
                    new UpdateTrouble(UpdateTroubleKind.GoBackFailed, record.To, running), null, waiting, false, null);

            // The same version is not installed again by itself; a different one may be.
            var other = pending is null || UpdateVersion.Same(pending, record.To) ? UpdateInstall.None : UpdateInstall.Pending;
            return new UpdateVerdict(
                new UpdateTrouble(UpdateTroubleKind.InstallFailed, record.To, running),
                GoBackOffer(record, now),
                other,
                false,
                null);
        }

        // A record from some earlier update that no longer says anything about this version.
        return new UpdateVerdict(null, null, waiting, false, null);
    }

    /// <summary>
    /// The version Go back would return to, or null when there is none or the 14 days are over.
    /// </summary>
    public static string? GoBackOffer(UpdateRecord? record, DateTimeOffset now)
        => record is { Previous: { Length: > 0 } previous, At: { } at } && now - at <= GoBackFor ? previous : null;

    /// <summary>
    /// The record once the running version has run for a minute with its window open, or null when
    /// there is nothing to change.
    /// </summary>
    public static UpdateRecord? Confirm(UpdateRecord? record, string running, DateTimeOffset now)
    {
        if (record is null || record.Confirmed || !UpdateVersion.Same(record.To, running))
            return null;

        return record with
        {
            Confirmed = true,
            Previous = record.Back || record.From.Length == 0 ? null : record.From,
            Starts = 0,
            Tries = 0,
            At = now,
        };
    }

    /// <summary>
    /// The record after the client quit on its own, or null when it stays as it is. A version the
    /// moderator opens and quits again at once did not fail to start, so it is not counted as one.
    /// </summary>
    public static UpdateRecord? AfterCleanExit(UpdateRecord? record, string running)
        => record is { Confirmed: false, Starts: > 0 } && UpdateVersion.Same(record.To, running)
            ? record with { Starts = 0 }
            : null;
}
