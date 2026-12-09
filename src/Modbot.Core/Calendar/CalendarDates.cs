using Modbot.Core.Data.Entities;
using NodaTime;

namespace Modbot.Core.Calendar;

/// <summary>A date of a series that a change to the whole series could not keep: what it had of its own is lost.</summary>
/// <param name="PlannedStartsAt">The date's planned start before the change.</param>
/// <param name="Cancelled">The date was cancelled.</param>
/// <param name="OwnChanges">The date had its own times, title, description or values.</param>
public sealed record DroppedDate(DateTimeOffset PlannedStartsAt, bool Cancelled, bool OwnChanges);

/// <summary>
/// Keeps the dates of a repeating event that were cancelled or changed on their own in line with the
/// event's repeat (calendar design §2.2).
/// </summary>
public static class CalendarDates
{
    /// <summary>
    /// After the event's times, time zone or repeat were changed for every date: each date's own
    /// change moves to the event's date on the same day, and is dropped when the repeat has no date
    /// that day any more.
    /// </summary>
    /// <remarks>
    /// By the day rather than the exact time, so moving the whole series an hour later keeps the
    /// dates cancelled in it cancelled. A date given its own times keeps them; one that only had its
    /// own title, description or values (<see cref="CalendarDateChange.OwnValues"/>) follows the series to its new time. A change that has been matched
    /// to a different date is sent to VRChat again (§3.1). A date that is over is left as it was: it
    /// is what happened, and Past events counts it as it ran.
    /// </remarks>
    /// <param name="zoneBefore">The event's time zone before the change, which the days were counted in.</param>
    /// <param name="dayShift">
    /// How many days the whole series moved (<see cref="DayShift"/>). Each date's own change moves with
    /// it, so a series dragged to another weekday keeps its cancelled dates cancelled and its dates'
    /// own times and words. A date's own start and end move by the same days.
    /// </param>
    /// <returns>
    /// The changes that were dropped and that had something of their own to lose: a cancelled date or
    /// a date with its own times, words or values. A date that was only held on VRChat or Google as it
    /// was planned is not listed.
    /// </returns>
    public static IReadOnlyList<DroppedDate> Rematch(
        CalendarEvent calendarEvent, DateTimeZone zoneBefore, DateTimeOffset now, int dayShift = 0)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(zoneBefore);

        List<DroppedDate> dropped = [];

        if (calendarEvent.DateChanges.Count == 0)
            return dropped;

        var zone = CalendarRepeat.ZoneOf(calendarEvent);
        var length = CalendarRepeat.LengthOf(calendarEvent);
        var taken = new HashSet<DateTimeOffset>();

        foreach (var change in calendarEvent.DateChanges.OrderBy(c => c.PlannedStartsAt).ToList())
        {
            if (change.PlannedStartsAt + length <= now && (change.EndsAt is not { } ends || ends <= now))
            {
                taken.Add(change.PlannedStartsAt);
                continue;
            }

            // Asked before anything below clears it: whether VRChat or Google may hold this date as
            // changed.
            var sentToVRChat = MayBeOnVRChat(change);
            var sentToGoogle = MayBeOnGoogle(change);

            var day = Instant.FromDateTimeOffset(change.PlannedStartsAt).InZone(zoneBefore).Date.PlusDays(dayShift);
            var planned = calendarEvent.Repeat == CalendarRepeats.None ? null : DateOn(calendarEvent, zone, day);

            // A date that the move would put in the past is not carried there.
            if (planned is { } over && dayShift != 0 && over + length <= now)
                planned = null;

            if (planned is not { } starts || !taken.Add(starts))
            {
                if (!IsPlain(change, length))
                    dropped.Add(new DroppedDate(change.PlannedStartsAt, change.Cancelled, HasOwnChanges(change, length)));

                calendarEvent.DateChanges.Remove(change);
                continue;
            }

            if (dayShift != 0)
            {
                change.StartsAt = MovedByDays(change.StartsAt, zone, dayShift);
                change.EndsAt = MovedByDays(change.EndsAt, zone, dayShift);
            }

            if (starts != change.PlannedStartsAt)
            {
                change.PlannedStartsAt = starts;
                change.VRChatId = null;
                change.VRChatSentFingerprint = null;
                change.VRChatFailedFingerprint = null;
                change.VRChatError = null;
                change.VRChatErrorAt = null;
                ForgetOnGoogle(change);
            }

            if (IsPlain(change, length) && !sentToVRChat && !sentToGoogle)
                calendarEvent.DateChanges.Remove(change);
        }

        return dropped;
    }

    /// <summary>
    /// How many days the series moved when its first start went from <paramref name="firstBefore"/> (in
    /// <paramref name="zoneBefore"/>) to where the event has it now: the difference of the two days; for a
    /// monthly repeat, the difference of the day of the month, so a date stays in its own month. A daily or
    /// weekly series that moved by whole repeats (a week for weekly, a day for daily, times Every) has the
    /// same dates, so that gives 0; any other move is the shortest way round the repeat, and half a repeat
    /// counts forward. 0 when the event does not repeat.
    /// </summary>
    public static int DayShift(CalendarEvent calendarEvent, DateTimeOffset firstBefore, DateTimeZone zoneBefore)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(zoneBefore);

        if (calendarEvent.Repeat == CalendarRepeats.None)
            return 0;

        var was = Instant.FromDateTimeOffset(firstBefore).InZone(zoneBefore).Date;
        var now = Instant.FromDateTimeOffset(calendarEvent.StartsAt).InZone(CalendarRepeat.ZoneOf(calendarEvent)).Date;

        if (calendarEvent.Repeat == CalendarRepeats.Monthly)
            return now.Day - was.Day;

        var days = Period.DaysBetween(was, now);
        var length = (calendarEvent.Repeat == CalendarRepeats.Weekly ? 7 : 1) * CalendarRepeat.EveryOf(calendarEvent);
        var rest = ((days % length) + length) % length;
        return rest * 2 > length ? rest - length : rest;
    }

    private static DateTimeOffset? MovedByDays(DateTimeOffset? at, DateTimeZone zone, int days) =>
        at is not { } value
            ? null
            : zone.AtLeniently(Instant.FromDateTimeOffset(value).InZone(zone).LocalDateTime.PlusDays(days)).ToDateTimeOffset();

    /// <summary>
    /// Whether VRChat may still hold this date as it was changed: something was sent for it, or its
    /// VRChat id was found. A date put back as planned keeps its row until VRChat has been sent the
    /// planned time and words; the publisher removes it then (calendar design §2.2).
    /// </summary>
    public static bool MayBeOnVRChat(CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return (change.VRChatSentFingerprint is not null && change.VRChatSentFingerprint != VRChatHasPlannedDate)
            || change.VRChatId is not null
            || change.VRChatSentStartsAt is not null;
    }

    /// <summary>
    /// The store marker for a date put back as planned that VRChat has been sent back (added
    /// 2026-10-03): VRChat holds it as planned, not as changed. Kept in
    /// <see cref="CalendarDateChange.VRChatSentFingerprint"/> only while another place (Google) still
    /// holds the date and so keeps the row; VRChat is not sent it again until a write of the series
    /// clears it, as every other date's sent state is cleared then.
    /// </summary>
    public const string VRChatHasPlannedDate = "planned";

    /// <summary>VRChat was sent the planned date back: it holds nothing of this date as changed.</summary>
    public static void PlannedOnVRChat(CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        change.VRChatId = null;
        change.VRChatSentStartsAt = null;
        change.VRChatSentFingerprint = VRChatHasPlannedDate;
        change.VRChatFailedFingerprint = null;
        change.VRChatError = null;
        change.VRChatErrorAt = null;
    }

    /// <summary>
    /// Whether Google Calendar may still hold this date as it was changed: something was sent for it
    /// on its own (Google Calendar design §3.5). Like VRChat, a date put back as planned keeps its
    /// row until Google has been sent the planned time and words; the Google publisher clears this
    /// then.
    /// </summary>
    public static bool MayBeOnGoogle(CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.GoogleSentFingerprint is not null;
    }

    /// <summary>
    /// A change that can be forgotten: it changes nothing, and neither VRChat nor Google holds it as
    /// changed. Every place that keeps a date of its own asks this before the row goes, so one
    /// place dropping the row cannot leave the other's moved copy behind for good (Google Calendar
    /// design §3.5; until 2026-10-03 VRChat removed the row as soon as it had the plain date).
    /// </summary>
    public static bool CanForget(CalendarDateChange change, TimeSpan length) =>
        IsPlain(change, length) && !MayBeOnVRChat(change) && !MayBeOnGoogle(change);

    /// <summary>Google holds nothing of this date of its own any more.</summary>
    public static void ForgetOnGoogle(CalendarDateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        change.GoogleSentFingerprint = null;
        change.GoogleFailedFingerprint = null;
        change.GoogleError = null;
        change.GoogleErrorAt = null;
    }

    /// <summary>A change that changes nothing: the planned time, the event's own words and no value of its own.</summary>
    public static bool IsPlain(CalendarDateChange change, TimeSpan length) =>
        !change.Cancelled && !HasOwnChanges(change, length);

    /// <summary>A date with its own times, title, description or values, whether or not it is cancelled.</summary>
    public static bool HasOwnChanges(CalendarDateChange change, TimeSpan length)
    {
        ArgumentNullException.ThrowIfNull(change);

        var starts = change.StartsAt ?? change.PlannedStartsAt;
        var ends = change.EndsAt ?? starts + length;

        return starts != change.PlannedStartsAt
            || ends != change.PlannedStartsAt + length
            || change.Title is not null
            || change.Description is not null
            || CalendarDateValues.HasOwn(change);
    }

    /// <summary>The start of the event's date on <paramref name="day"/> in its zone, or null when it has none that day.</summary>
    private static DateTimeOffset? DateOn(CalendarEvent calendarEvent, DateTimeZone zone, LocalDate day)
    {
        var from = zone.AtStartOfDay(day).ToDateTimeOffset();
        var to = zone.AtStartOfDay(day.PlusDays(1)).ToDateTimeOffset();

        foreach (var occurrence in CalendarRepeat.PlannedBetween(calendarEvent, from - TimeSpan.FromTicks(1), to))
        {
            if (Instant.FromDateTimeOffset(occurrence.StartsAt).InZone(zone).Date == day)
                return occurrence.StartsAt;
        }

        return null;
    }
}
