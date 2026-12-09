using Modbot.Core.Data.Entities;
using NodaTime;

namespace Modbot.Core.Calendar;

/// <summary>What the sending loop does with the entries Modbot already holds for an event.</summary>
public enum CalendarTwitchMode
{
    /// <summary>Delete every entry of the event from Twitch.</summary>
    Remove,

    /// <summary>Touch nothing: a finished event, or one Twitch will not take entries for.</summary>
    Keep,

    /// <summary>Make the entries match <see cref="CalendarTwitchPlan.Entries"/>: make the missing, update the changed, delete the rest.</summary>
    Sync,
}

/// <summary>What one date of a weekly entry needs from Twitch.</summary>
public enum CalendarTwitchDateAction
{
    /// <summary>Cancel the weekly entry's next date now: this is that date.</summary>
    CancelNow,

    /// <summary>Not the next date yet: Twitch only cancels the next one, so Modbot waits (shown as "Waiting for Twitch", not a failure).</summary>
    Waiting,

    /// <summary>The channel cannot make single entries, so it cannot move one date of a weekly entry. Held, not retried.</summary>
    Held,
}

/// <summary>One entry that should be on Twitch.</summary>
/// <param name="Body">What is sent, and its marker (<see cref="CalendarTwitchBody.Fingerprint"/>).</param>
/// <param name="Started">
/// The start is already past, so Twitch would refuse a new entry: one that is not on Twitch yet is never made,
/// and one that is there is left as it is except for a cancel or a change of words.
/// </param>
public sealed record CalendarTwitchEntry(CalendarTwitchBody Body, bool Started)
{
    public string Slot => Body.Slot;
}

/// <summary>A date of a weekly entry that was cancelled or changed on its own, and what Twitch needs for it.</summary>
/// <param name="PlannedStartsAt">The date, as the repeat plans it.</param>
/// <param name="Slot">The weekly entry it belongs to.</param>
/// <param name="Message">What the date shows when it is not done (null for <see cref="CalendarTwitchDateAction.CancelNow"/>).</param>
public sealed record CalendarTwitchDate(
    DateTimeOffset PlannedStartsAt, string Slot, CalendarTwitchDateAction Action, string? Message);

/// <summary>What should be on Twitch for one event right now.</summary>
/// <param name="Entries">The entries that should exist, earliest first. Used with <see cref="CalendarTwitchMode.Sync"/>.</param>
/// <param name="Dates">The dates of weekly entries that need a cancel on Twitch, or cannot have one.</param>
/// <param name="Problem">A reason the event sends nothing, in plain words; null for none.</param>
public sealed record CalendarTwitchPlan(
    CalendarTwitchMode Mode,
    IReadOnlyList<CalendarTwitchEntry> Entries,
    IReadOnlyList<CalendarTwitchDate> Dates,
    string? Problem = null)
{
    public static CalendarTwitchPlan Remove { get; } = new(CalendarTwitchMode.Remove, [], []);

    public static CalendarTwitchPlan Keep { get; } = new(CalendarTwitchMode.Keep, [], []);
}

/// <summary>
/// Works out which entries an event has on the Twitch schedule (Twitch schedule plan §4.4 to §4.6): weekly
/// entries for an event that repeats every week, single entries for the next 28 days of everything else, and
/// what to do with a date that was cancelled or moved on its own (the table in §4.5). Pure: no clock, no Twitch.
/// </summary>
public static class CalendarTwitchPlanner
{
    /// <summary>Single entries exist only for dates starting in this many days.</summary>
    public const int WindowDays = 28;

    public const string SinglesNeedAffiliate = "Twitch only takes single entries from Affiliates and Partners.";

    public const string CannotChangeOneDate = "Twitch can't change one date of a weekly entry.";

    public const string WaitingForTwitch = "Waiting for Twitch";

    /// <summary>An event that repeats weekly, every week, is sent as weekly entries; everything else as single ones (§4.4).</summary>
    public static bool UsesWeeklyEntries(CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        return calendarEvent.Repeat == CalendarRepeats.Weekly && CalendarRepeat.EveryOf(calendarEvent) == 1;
    }

    /// <summary>What should be on Twitch for the event at <paramref name="now"/>.</summary>
    public static CalendarTwitchPlan Plan(
        CalendarEvent calendarEvent, bool publishToTwitch, CalendarTwitchSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(settings);

        var weekly = UsesWeeklyEntries(calendarEvent);

        switch (CalendarTwitch.WantsOf(calendarEvent, publishToTwitch, now))
        {
            case CalendarTwitchWants.Nothing:
                return CalendarTwitchPlan.Remove;

            case CalendarTwitchWants.KeptOnly when weekly:
                // Twitch cannot mark a whole series cancelled, and repeats a finished one for ever: both are deleted.
                return CalendarTwitchPlan.Remove;

            case CalendarTwitchWants.KeptOnly when calendarEvent.State == CalendarEventStates.Finished:
                return CalendarTwitchPlan.Keep;
        }

        if (weekly)
            return WeeklyPlan(calendarEvent, settings, now);

        // A cancelled event is no new entry: one made earlier still has to be marked cancelled, so it goes on below.
        if (settings.ChannelKind == CalendarTwitchChannelKind.Neither && calendarEvent.State != CalendarEventStates.Cancelled)
            return CalendarTwitchPlan.Keep with { Problem = SinglesNeedAffiliate };

        return calendarEvent.State == CalendarEventStates.Cancelled
            ? CancelledSinglesPlan(calendarEvent, settings, now)
            : SinglesPlan(calendarEvent, settings, now);
    }

    // ── Single entries: the next 28 days ─────────────────────────────────────────────────

    private static CalendarTwitchPlan SinglesPlan(CalendarEvent calendarEvent, CalendarTwitchSettings settings, DateTimeOffset now)
    {
        var until = now + TimeSpan.FromDays(WindowDays);
        var entries = new List<CalendarTwitchEntry>();

        foreach (var occurrence in CalendarRepeat.Between(calendarEvent, now, until))
            entries.Add(SingleOf(calendarEvent, occurrence, settings, now, cancelled: false));

        // A date cancelled on its own stays, marked, until a day after it ends.
        foreach (var dropped in CalendarRepeat.CancelledBetween(calendarEvent, now - CalendarTwitch.KeepCancelledFor, until))
            entries.Add(SingleOf(calendarEvent, dropped, settings, now, cancelled: true));

        return Sync(entries, []);
    }

    private static CalendarTwitchPlan CancelledSinglesPlan(CalendarEvent calendarEvent, CalendarTwitchSettings settings, DateTimeOffset now)
    {
        // A cancelled event stops at the date it was cancelled on: that date and the ones after it are cancelled.
        var from = CalendarRepeat.Current(calendarEvent).StartsAt - TimeSpan.FromTicks(1);
        var until = now + TimeSpan.FromDays(WindowDays);
        var entries = new List<CalendarTwitchEntry>();

        foreach (var occurrence in CalendarRepeat.Between(calendarEvent, from, until))
            entries.Add(SingleOf(calendarEvent, occurrence, settings, now, cancelled: true));

        foreach (var dropped in CalendarRepeat.CancelledBetween(calendarEvent, from, until))
            entries.Add(SingleOf(calendarEvent, dropped, settings, now, cancelled: true));

        return Sync(entries, []);
    }

    private static CalendarTwitchEntry SingleOf(
        CalendarEvent calendarEvent, CalendarOccurrence occurrence, CalendarTwitchSettings settings, DateTimeOffset now, bool cancelled) =>
        new(
            CalendarTwitchBody.For(
                calendarEvent,
                occurrence,
                CalendarTwitchEntryKind.Single,
                CalendarTwitchBody.SingleSlot(occurrence.PlannedStartsAt),
                CalendarRepeat.TitleOf(calendarEvent, occurrence),
                settings.CategoryId,
                cancelled),
            occurrence.StartsAt <= now);

    // ── Weekly entries: one per day of the week ──────────────────────────────────────────

    private static CalendarTwitchPlan WeeklyPlan(CalendarEvent calendarEvent, CalendarTwitchSettings settings, DateTimeOffset now)
    {
        // Twitch repeats a weekly entry for ever, so one with an end is deleted once its last date has ended.
        if (SeriesEndsAt(calendarEvent) is { } end && now >= end)
            return CalendarTwitchPlan.Remove;

        var zone = CalendarRepeat.ZoneOf(calendarEvent);
        var length = CalendarRepeat.LengthOf(calendarEvent);
        var time = CalendarRepeat.FirstLocal(calendarEvent, zone).TimeOfDay;
        var entries = new List<CalendarTwitchEntry>();

        // The next date of each weekly entry, by its slot: what a cancel on Twitch would hit.
        var next = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        foreach (var day in CalendarRepeat.WeeklyDays(calendarEvent, zone))
        {
            var slot = CalendarTwitchBody.WeeklySlot(day, time);

            if (StartOfDay(calendarEvent, zone, day, now) is not { } start)
                continue;

            if (start > now)
                next[slot] = start;

            entries.Add(new CalendarTwitchEntry(
                CalendarTwitchBody.For(
                    calendarEvent,
                    new CalendarOccurrence(start, start + length),
                    CalendarTwitchEntryKind.Weekly,
                    slot,
                    calendarEvent.Title,
                    settings.CategoryId),
                start <= now));
        }

        var dates = new List<CalendarTwitchDate>();

        foreach (var change in calendarEvent.DateChanges.OrderBy(c => c.PlannedStartsAt))
        {
            if (DateOf(calendarEvent, change, zone, length, settings, now, next) is not { } date)
                continue;

            dates.Add(date.Date);

            if (date.Single is { } single)
                entries.Add(single);
        }

        return Sync(entries, dates);
    }

    /// <summary>
    /// The table in plan §4.5, for one date of a weekly entry that was cancelled or changed on its own. Series
    /// changes (title, length, zone: update; start time or days: delete and make anew) need no rule here: the
    /// slot holds day and time, so a changed time is a new slot and the old one is no longer wanted.
    /// </summary>
    private static (CalendarTwitchDate Date, CalendarTwitchEntry? Single)? DateOf(
        CalendarEvent calendarEvent,
        CalendarDateChange change,
        DateTimeZone zone,
        TimeSpan length,
        CalendarTwitchSettings settings,
        DateTimeOffset now,
        Dictionary<string, DateTimeOffset> next)
    {
        var planned = change.PlannedStartsAt;

        // A date that has started needs nothing: the weekly entry has run it, or Twitch cannot be asked now.
        if (planned <= now || !CalendarRepeat.IsPlannedDate(calendarEvent, planned))
            return null;

        var local = Instant.FromDateTimeOffset(planned).InZone(zone).LocalDateTime;
        var slot = CalendarTwitchBody.WeeklySlot(local.DayOfWeek, local.TimeOfDay);

        if (change.Cancelled)
            return (WaitOrCancel(planned, slot, next), null);

        var moved = CalendarRepeat.Changed(change, length);

        // Only a new time or length is something Twitch could show; a date's own words are not sent for a weekly entry.
        if (moved.StartsAt == planned && moved.EndsAt == planned + length)
            return null;

        if (settings.ChannelKind == CalendarTwitchChannelKind.Neither)
            return (new CalendarTwitchDate(planned, slot, CalendarTwitchDateAction.Held, CannotChangeOneDate), null);

        // A single entry for the new time, and the week's weekly date cancelled when it is the next one.
        var single = moved.EndsAt > now && moved.StartsAt < now + TimeSpan.FromDays(WindowDays)
            ? SingleOf(calendarEvent, moved, settings, now, cancelled: false)
            : null;

        return (WaitOrCancel(planned, slot, next), single);
    }

    private static CalendarTwitchDate WaitOrCancel(DateTimeOffset planned, string slot, Dictionary<string, DateTimeOffset> next) =>
        next.TryGetValue(slot, out var nextDate) && nextDate == planned
            ? new CalendarTwitchDate(planned, slot, CalendarTwitchDateAction.CancelNow, null)
            : new CalendarTwitchDate(planned, slot, CalendarTwitchDateAction.Waiting, WaitingForTwitch);

    /// <summary>
    /// The start a weekly entry for <paramref name="day"/> is made from: the next date on that day, or the running
    /// one, or the last one when none is left; null when the repeat never has a date on that day.
    /// </summary>
    private static DateTimeOffset? StartOfDay(CalendarEvent calendarEvent, DateTimeZone zone, IsoDayOfWeek day, DateTimeOffset now)
    {
        DateTimeOffset? running = null;

        foreach (var occurrence in CalendarRepeat.PlannedBetween(calendarEvent, now))
        {
            if (Instant.FromDateTimeOffset(occurrence.StartsAt).InZone(zone).DayOfWeek != day)
                continue;

            if (occurrence.StartsAt > now)
                return occurrence.StartsAt;

            running ??= occurrence.StartsAt;
        }

        if (running is not null)
            return running;

        DateTimeOffset? last = null;

        foreach (var occurrence in CalendarRepeat.PlannedBetween(calendarEvent, DateTimeOffset.MinValue))
        {
            if (Instant.FromDateTimeOffset(occurrence.StartsAt).InZone(zone).DayOfWeek == day)
                last = occurrence.StartsAt;
        }

        return last;
    }

    /// <summary>When the last date of a repeat with an end has ended, a moved date counted; null when it repeats for ever.</summary>
    public static DateTimeOffset? SeriesEndsAt(CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (CalendarRepeat.LastPlanned(calendarEvent) is not { } last)
            return null;

        var length = CalendarRepeat.LengthOf(calendarEvent);
        var end = last.EndsAt;

        foreach (var change in calendarEvent.DateChanges.Where(c => !c.Cancelled))
        {
            var movedEnd = CalendarRepeat.Changed(change, length).EndsAt;

            if (movedEnd > end)
                end = movedEnd;
        }

        return end;
    }

    private static CalendarTwitchPlan Sync(List<CalendarTwitchEntry> entries, List<CalendarTwitchDate> dates) =>
        new(
            CalendarTwitchMode.Sync,
            [.. entries.OrderBy(e => e.Body.StartsAt).ThenBy(e => e.Slot, StringComparer.Ordinal)],
            dates);
}
