using Modbot.Core.Data.Entities;
using NodaTime;

namespace Modbot.Core.Calendar;

/// <summary>Whether an entry stands or is marked cancelled on Twitch.</summary>
public enum CalendarTwitchState
{
    /// <summary>The entry is on the schedule.</summary>
    Active,

    /// <summary>
    /// A single entry that is marked cancelled while it is there. Never made when it is not there yet.
    /// </summary>
    Cancelled,
}

/// <summary>One entry the event wants on the Twitch schedule.</summary>
/// <param name="Body">What Twitch is sent.</param>
/// <param name="State">Active, or cancelled (single entries only).</param>
/// <param name="CanMake">
/// Whether the entry may be made on Twitch now: it is active and its start is still ahead. Twitch refuses a
/// start in the past, so an entry that has started is never made and one that is there is left as it is.
/// </param>
public sealed record CalendarTwitchEntry(CalendarTwitchBody Body, CalendarTwitchState State, bool CanMake);

/// <summary>What Modbot does about one date of a weekly entry that was cancelled or moved on its own (plan §4.5).</summary>
public enum CalendarTwitchDateAction
{
    /// <summary>Cancel that week's occurrence of the weekly entry now: it is the next one.</summary>
    CancelNext,

    /// <summary>Not yet: Twitch cancels only the next occurrence, and an earlier one is still to come. Shown as "Waiting for Twitch".</summary>
    Wait,

    /// <summary>Held: the channel cannot make the single entry that would show the moved date.</summary>
    Held,
}

/// <summary>One date of a weekly entry that needs something done on its own.</summary>
/// <param name="PlannedStartsAt">The date, by when the repeat says it starts.</param>
/// <param name="WeeklyKey">The key of the weekly entry the date belongs to.</param>
/// <param name="Action">What to do.</param>
/// <param name="Held">The sentence for the event when the date is held; null otherwise.</param>
public sealed record CalendarTwitchDate(
    DateTimeOffset PlannedStartsAt, string WeeklyKey, CalendarTwitchDateAction Action, string? Held = null);

/// <summary>
/// What an event should be on the Twitch schedule, worked out from the event alone
/// (calendar-on-Twitch plan §4.4 and §4.5). Pure: nothing here asks Twitch, the database or the clock.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Weekly entries</strong> are used when the event repeats weekly, every 1 week, on any days:
/// one entry per day, which Twitch repeats by itself. The entry stays until the last date of its day has
/// ended, then it is no longer listed, so the sending loop takes it off.
/// </para>
/// <para>
/// <strong>Single entries</strong> are used for everything else: one per date starting in the next
/// <see cref="Days"/> days. A date cancelled on its own is listed as cancelled for a day after it ends.
/// </para>
/// <para>
/// <strong>The reading of a plan:</strong> an entry in <see cref="Entries"/> is made when it is not there,
/// changed when its marker changed and, when cancelled, cancelled when it is there. An entry the event holds
/// that is not listed and whose date has not ended is taken off Twitch; one whose date has ended is left,
/// and a cancelled one is taken off a day after its date ends (<see cref="CalendarTwitch.KeepCancelledFor"/>).
/// </para>
/// </remarks>
/// <param name="Wants">Whether the event is on the schedule, left alone or off it.</param>
/// <param name="Entries">What the event should have on the schedule; empty unless <paramref name="Wants"/> is There.</param>
/// <param name="Dates">The dates of weekly entries that were cancelled or moved on their own.</param>
/// <param name="Held">A sentence for the whole event when nothing can be sent; null when something can.</param>
public sealed record CalendarTwitchPlan(
    CalendarTwitchWants Wants,
    IReadOnlyList<CalendarTwitchEntry> Entries,
    IReadOnlyList<CalendarTwitchDate> Dates,
    string? Held)
{
    /// <summary>How many days ahead single entries are made: only dates starting in this long are on Twitch.</summary>
    public const int Days = 28;

    /// <summary>What a date of an event shows while it waits to be the next one.</summary>
    public const string WaitingForTwitch = "Waiting for Twitch";

    /// <summary>The sentence for an event of single entries on a channel that is neither an Affiliate nor a Partner.</summary>
    public const string SinglesNeedAnAffiliate = "Twitch only takes single entries from Affiliates and Partners.";

    /// <summary>The sentence for a moved date of a weekly entry, on a channel that cannot make single entries.</summary>
    public const string CannotChangeADate = "Twitch can't change one date of a weekly entry.";

    /// <summary>How far past the first start a weekly entry's days are looked for: a week, and a day over.</summary>
    private static readonly TimeSpan WeekAndADay = TimeSpan.FromDays(8);

    /// <summary>Weekly for an event that repeats weekly every 1 week; single for every other event.</summary>
    public static CalendarTwitchKind KindOf(CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        return calendarEvent.Repeat == CalendarRepeats.Weekly && CalendarRepeat.EveryOf(calendarEvent) == 1
            ? CalendarTwitchKind.Weekly
            : CalendarTwitchKind.Single;
    }

    /// <summary>The plan for an event at <paramref name="now"/>.</summary>
    /// <param name="publishToTwitch">The event's own tick for Twitch.</param>
    /// <param name="categoryId">Twitch's id of the category chosen in Settings, or null for none.</param>
    /// <param name="canMakeSingles">
    /// Whether the channel may make single entries: true for an Affiliate or a Partner, false for a channel
    /// known to be neither, null when that is not known (then Twitch's own refusal is shown).
    /// </param>
    public static CalendarTwitchPlan For(
        CalendarEvent calendarEvent, bool publishToTwitch, DateTimeOffset now, string? categoryId, bool? canMakeSingles)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        var wants = CalendarTwitch.WantsOf(calendarEvent, publishToTwitch, now);

        if (wants != CalendarTwitchWants.There)
            return new CalendarTwitchPlan(wants, [], [], null);

        return KindOf(calendarEvent) == CalendarTwitchKind.Weekly
            ? WeeklyPlan(calendarEvent, now, categoryId, canMakeSingles)
            : SinglePlan(calendarEvent, now, categoryId, canMakeSingles);
    }

    // ── Single entries (plan §4.4) ────────────────────────────────────────────────────────

    private static CalendarTwitchPlan SinglePlan(
        CalendarEvent calendarEvent, DateTimeOffset now, string? categoryId, bool? canMakeSingles)
    {
        if (canMakeSingles == false)
            return new CalendarTwitchPlan(CalendarTwitchWants.There, [], [], SinglesNeedAnAffiliate);

        var zone = CalendarRepeat.ZoneOf(calendarEvent);
        var windowEnd = now + TimeSpan.FromDays(Days);
        var cancelledFrom = now - CalendarTwitch.KeepCancelledFor;
        var entries = new List<CalendarTwitchEntry>();

        // A cancelled event stops at the date it was cancelled on, and every date up to it is marked cancelled.
        DateTimeOffset? stopAfter = calendarEvent.State == CalendarEventStates.Cancelled
            ? CalendarGoogle.CancelledDate(calendarEvent).PlannedStartsAt
            : null;

        var whole = stopAfter is not null;
        var alive = CalendarRepeat.Between(calendarEvent, whole ? cancelledFrom : now, windowEnd);

        foreach (var date in alive.Where(d => stopAfter is not { } stop || d.PlannedStartsAt <= stop))
        {
            entries.Add(SingleEntry(calendarEvent, date, whole ? CalendarTwitchState.Cancelled : CalendarTwitchState.Active, zone, now, categoryId));
        }

        foreach (var date in CalendarRepeat.CancelledBetween(calendarEvent, cancelledFrom, windowEnd).Where(d => stopAfter is not { } stop || d.PlannedStartsAt <= stop))
            entries.Add(SingleEntry(calendarEvent, date, CalendarTwitchState.Cancelled, zone, now, categoryId));

        return new CalendarTwitchPlan(CalendarTwitchWants.There, Sorted(entries), [], null);
    }

    private static CalendarTwitchEntry SingleEntry(
        CalendarEvent calendarEvent, CalendarOccurrence date, CalendarTwitchState state, DateTimeZone zone, DateTimeOffset now, string? categoryId)
    {
        var body = new CalendarTwitchBody(
            CalendarTwitchKind.Single,
            CalendarTwitchBody.DateKey(date.PlannedStartsAt),
            CalendarTwitchBody.TitleOf(CalendarRepeat.TitleOf(calendarEvent, date)),
            date.StartsAt,
            CalendarTwitchBody.MinutesOf(date.EndsAt - date.StartsAt),
            zone.Id,
            categoryId);

        return new CalendarTwitchEntry(body, state, state == CalendarTwitchState.Active && date.StartsAt > now);
    }

    private static List<CalendarTwitchEntry> Sorted(List<CalendarTwitchEntry> entries) =>
        [.. entries.OrderBy(e => e.Body.Kind).ThenBy(e => e.Body.StartsAt).ThenBy(e => e.Body.Key, StringComparer.Ordinal)];

    // ── Weekly entries and the dates changed on their own (plan §4.4, §4.5) ──────────────

    private static CalendarTwitchPlan WeeklyPlan(
        CalendarEvent calendarEvent, DateTimeOffset now, string? categoryId, bool? canMakeSingles)
    {
        var zone = CalendarRepeat.ZoneOf(calendarEvent);
        var length = CalendarRepeat.LengthOf(calendarEvent);
        var time = CalendarRepeat.FirstLocal(calendarEvent, zone).TimeOfDay;
        var windowEnd = now + TimeSpan.FromDays(Days);

        // Every day of the repeat shows up within a week of "now", or of the first start when that is still to come.
        var horizon = (calendarEvent.StartsAt > now ? calendarEvent.StartsAt : now) + WeekAndADay;
        var slots = new SortedDictionary<IsoDayOfWeek, List<CalendarOccurrence>>();

        foreach (var date in CalendarRepeat.PlannedBetween(calendarEvent, DateTimeOffset.MinValue, horizon))
        {
            if (date.EndsAt <= now)
                continue;

            var day = DayOf(date.StartsAt, zone);

            if (!slots.TryGetValue(day, out var list))
                slots[day] = list = [];

            list.Add(date);
        }

        var entries = new List<CalendarTwitchEntry>();
        var nextOfSlot = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        foreach (var (day, dates) in slots)
        {
            var key = CalendarTwitchBody.WeekKey(CalendarRepeat.DayName(day), time);
            var ahead = dates.Where(d => d.StartsAt > now).ToList();

            // With no date ahead, the last one is still running: the entry stays until it ends, and is not made again.
            var shown = ahead.Count > 0 ? ahead[0] : dates[0];

            if (ahead.Count > 0)
                nextOfSlot[key] = ahead[0].StartsAt;

            var body = new CalendarTwitchBody(
                CalendarTwitchKind.Weekly,
                key,
                CalendarTwitchBody.TitleOf(calendarEvent.Title),
                shown.StartsAt,
                CalendarTwitchBody.MinutesOf(length),
                zone.Id,
                categoryId);

            entries.Add(new CalendarTwitchEntry(body, CalendarTwitchState.Active, ahead.Count > 0));
        }

        var steps = new List<CalendarTwitchDate>();

        foreach (var change in calendarEvent.DateChanges.OrderBy(c => c.PlannedStartsAt))
        {
            var planned = change.PlannedStartsAt;
            var moved = CalendarRepeat.Changed(change, length);
            var hasMoved = moved.StartsAt != planned || moved.EndsAt != planned + length;

            // A date given only its own words changes nothing on Twitch, which shows the title alone and the
            // series' title for a weekly entry.
            if ((!change.Cancelled && !hasMoved) || !CalendarRepeat.IsPlannedDate(calendarEvent, planned))
                continue;

            var weeklyKey = CalendarTwitchBody.WeekKey(CalendarRepeat.DayName(DayOf(planned, zone)), time);

            if (!change.Cancelled)
            {
                if (moved.EndsAt <= now)
                    continue;

                // A date moved on its own is a single entry of its own; a channel that cannot make those keeps the series' time.
                if (canMakeSingles == false)
                {
                    steps.Add(new CalendarTwitchDate(planned, weeklyKey, CalendarTwitchDateAction.Held, CannotChangeADate));
                    continue;
                }

                if (moved.StartsAt < windowEnd)
                    entries.Add(SingleEntry(calendarEvent, moved, CalendarTwitchState.Active, zone, now, categoryId));
            }

            // Twitch cancels only the next date of a weekly entry, so a date is cancelled once it is the next one.
            if (planned > now)
            {
                var isNext = nextOfSlot.TryGetValue(weeklyKey, out var nextStart) && nextStart == planned;
                steps.Add(new CalendarTwitchDate(
                    planned, weeklyKey, isNext ? CalendarTwitchDateAction.CancelNext : CalendarTwitchDateAction.Wait));
            }
        }

        return new CalendarTwitchPlan(CalendarTwitchWants.There, Sorted(entries), steps, null);
    }

    private static IsoDayOfWeek DayOf(DateTimeOffset at, DateTimeZone zone) =>
        Instant.FromDateTimeOffset(at).InZone(zone).DayOfWeek;
}
