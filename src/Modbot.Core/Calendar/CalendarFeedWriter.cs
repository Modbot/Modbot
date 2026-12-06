using System.Globalization;
using System.Text;
using Modbot.Core.Data.Entities;
using NodaTime;

namespace Modbot.Core.Calendar;

/// <summary>
/// Writes the calendar feed as iCalendar (RFC 5545) (calendar design §6).
/// </summary>
/// <remarks>
/// <para>
/// One <c>VEVENT</c> per event with its repeat as an <c>RRULE</c>, never one per occurrence: a
/// calendar program expands the rule itself, and a stable <c>UID</c> is what lets it update the
/// event it already has instead of adding a copy. A date cancelled on its own is an <c>EXDATE</c>;
/// a date moved or given its own words is one more <c>VEVENT</c> with the same <c>UID</c> and a
/// <c>RECURRENCE-ID</c>, which is how iCalendar says one date of a series differs.
/// </para>
/// <para>
/// <strong>Events stay a while after they end or are cancelled</strong> (calendar design §6, changed
/// 2026-10-01): a finished event for <see cref="KeepEndedFor"/> after its last date, a cancelled one
/// for as long after the cancel, with <c>STATUS:CANCELLED</c>. A program removes an event that leaves
/// its feed without saying anything, so before then a cancelled event simply vanished from members'
/// calendars, and a finished one took its history with it.
/// </para>
/// <para>
/// Times carry the event's <c>TZID</c>, and RFC 5545 requires a <c>VTIMEZONE</c> for every
/// <c>TZID</c> used. Each is written from the time zone database as one observance per change of
/// offset over the years the feed covers, which is valid and needs no rule of its own. A UTC event
/// uses <c>Z</c> times and needs none.
/// </para>
/// </remarks>
public static class CalendarFeedWriter
{
    private const string Crlf = "\r\n";

    /// <summary>The word for everyone, in both <see cref="CalendarEvent.Visibility"/> and <see cref="CalendarEvent.AccessType"/>.</summary>
    private const string PublicWord = "public";

    /// <summary>How far past the later of now and an event's last date a zone's changes are written.</summary>
    public static readonly Period ZoneYearsAhead = Period.FromYears(2);

    /// <summary>
    /// How long a finished event stays in the feed after its last date ended, and a cancelled one
    /// after it was cancelled: long enough for every calendar program to have read the feed many
    /// times over, short enough that the feed does not grow with every event a group ever ran.
    /// </summary>
    public static readonly TimeSpan KeepEndedFor = TimeSpan.FromDays(30);

    /// <summary>
    /// Whether an event belongs in the feed at <paramref name="now"/>: scheduled or open; finished,
    /// with a date that ended in the last <see cref="KeepEndedFor"/>; or cancelled in that time.
    /// Never a draft or a deleted event.
    /// </summary>
    public static bool Belongs(CalendarEvent calendarEvent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (calendarEvent.DeletedAt is not null)
            return false;

        var since = now - KeepEndedFor;

        return calendarEvent.State switch
        {
            CalendarEventStates.Scheduled or CalendarEventStates.Open => true,
            CalendarEventStates.Finished => CalendarRepeat.Between(calendarEvent, since, now).Any(),
            CalendarEventStates.Cancelled => calendarEvent.CancelledAt is { } cancelled && cancelled >= since,
            _ => false,
        };
    }

    /// <summary>
    /// Whether an event may be in the public feed at all (calendar design §6.1): on VRChat's
    /// calendar, visible to everyone there, and not narrowed to some of the group's roles. Whether it
    /// is in it now is <see cref="Belongs"/> as well.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="CalendarEvent.Visibility"/> is only in force while the event goes to VRChat's
    /// calendar: turning the chip off leaves the hidden word as it was. An event made Discord-only
    /// after being set to Everyone, or duplicated from one, still says <c>public</c>; it is left out.
    /// </para>
    /// <para>
    /// Since 2026-10-03 the form shows "Visible to" for the Google Calendar chip too (Google Calendar
    /// design §3.8), and Google goes by the word without the VRChat chip. The public feed still asks
    /// for the VRChat chip: it lists what the group's VRChat calendar shows to everyone (calendar
    /// design §6.1), and an event that goes only to Google is on the Google calendar's own public
    /// links instead.
    /// </para>
    /// <para>
    /// An event VRChat shows only to some roles is for members, whatever its visibility says, so it
    /// is left out too.
    /// </para>
    /// </remarks>
    public static bool IsPublic(CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        return calendarEvent.PublishToVRChat
            && calendarEvent.Visibility == PublicWord
            && calendarEvent.VRChatRoleIds is not { Count: > 0 };
    }

    /// <summary>
    /// Whether an event belongs in the public feed at <paramref name="now"/>: <see cref="IsPublic"/>,
    /// and in the time window and states of the secret feed (<see cref="Belongs"/>).
    /// </summary>
    public static bool BelongsInPublic(CalendarEvent calendarEvent, DateTimeOffset now) =>
        IsPublic(calendarEvent) && Belongs(calendarEvent, now);

    /// <summary>
    /// The address that sends a person on to an event's open instance, for an event anyone can join;
    /// null for one only members (or their friends) can join, or without a public address. The same
    /// address a Discord event carries; it answers 404 while no instance is open.
    /// </summary>
    public static string? JoinLink(string? publicAddress, CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (calendarEvent.AccessType != PublicWord || string.IsNullOrWhiteSpace(publicAddress))
            return null;

        return $"{publicAddress.Trim().TrimEnd('/')}/api/calendar/join/{calendarEvent.Id:D}";
    }

    /// <param name="calendarName">Shown by calendar programs as the calendar's name.</param>
    /// <param name="events">The events that <see cref="Belongs"/> in the feed; the caller picks them.</param>
    /// <param name="worldNames">World names by id, for <c>LOCATION</c>.</param>
    /// <param name="now">From <c>IModbotClock</c>. Decides how far ahead repeating events' zones are written.</param>
    /// <param name="publicAddress">
    /// Modbot's public address. Each event's <c>URL</c> opens it on the calendar page there; without
    /// an address there is none.
    /// </param>
    public static string Write(
        string calendarName,
        IReadOnlyList<CalendarEvent> events,
        IReadOnlyDictionary<string, string> worldNames,
        DateTimeOffset now,
        string? publicAddress = null)
    {
        var address = string.IsNullOrWhiteSpace(publicAddress) ? null : publicAddress.Trim().TrimEnd('/');

        return WriteFeed(calendarName, events, worldNames, now, e => address is null ? null : $"{address}/calendar?event={e.Id:D}");
    }

    /// <summary>
    /// The public feed (calendar design §6.1): the same entries as the secret feed's, for the events
    /// that <see cref="IsPublic"/> only, and a <c>URL</c> only where it is a <see cref="JoinLink"/>.
    /// </summary>
    /// <remarks>
    /// The secret feed's link to Modbot's calendar page is left out: it asks for a sign-in nobody
    /// reading a public feed has. An event that is not public is dropped here even if the caller
    /// passed it, so a mistake in picking the events cannot put a members-only event on a public
    /// address.
    /// </remarks>
    /// <param name="events">The events that <see cref="BelongsInPublic"/>; the caller picks them.</param>
    public static string WritePublic(
        string calendarName,
        IReadOnlyList<CalendarEvent> events,
        IReadOnlyDictionary<string, string> worldNames,
        DateTimeOffset now,
        string? publicAddress)
    {
        ArgumentNullException.ThrowIfNull(events);

        return WriteFeed(calendarName, [.. events.Where(IsPublic)], worldNames, now, e => JoinLink(publicAddress, e));
    }

    private static string WriteFeed(
        string calendarName,
        IReadOnlyList<CalendarEvent> events,
        IReadOnlyDictionary<string, string> worldNames,
        DateTimeOffset now,
        Func<CalendarEvent, string?> linkOf)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(worldNames);

        var output = new StringBuilder();

        Line(output, "BEGIN:VCALENDAR");
        Line(output, "VERSION:2.0");
        Line(output, "PRODID:-//Modbot//Calendar//EN");
        Line(output, "CALSCALE:GREGORIAN");
        Line(output, "METHOD:PUBLISH");
        Line(output, "X-WR-CALNAME:" + Escape(calendarName));

        var ordered = events.OrderBy(e => e.StartsAt).ThenBy(e => e.Id).ToList();

        foreach (var group in ordered
                     .Select(e => (Event: e, Zone: CalendarRepeat.ZoneOf(e)))
                     .Where(e => !IsUtc(e.Zone))
                     .GroupBy(e => e.Zone.Id, StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var zone = group.First().Zone;
            var from = Instant.FromDateTimeOffset(group.Min(e => EarliestOf(e.Event)));
            var to = group.Max(e => CoversUntil(e.Event, zone, now));

            WriteZone(output, zone, from, to);
        }

        foreach (var calendarEvent in ordered)
            WriteEvent(output, calendarEvent, worldNames, linkOf(calendarEvent));

        Line(output, "END:VCALENDAR");

        return output.ToString();
    }

    private static void WriteEvent(
        StringBuilder output, CalendarEvent calendarEvent, IReadOnlyDictionary<string, string> worldNames, string? link)
    {
        var zone = CalendarRepeat.ZoneOf(calendarEvent);

        Line(output, "BEGIN:VEVENT");
        Line(output, $"UID:{calendarEvent.Id:D}@modbot");
        Line(output, "DTSTAMP:" + Utc(calendarEvent.UpdatedAt));
        Line(output, "SEQUENCE:" + calendarEvent.Version.ToString(CultureInfo.InvariantCulture));
        Line(output, "DTSTART" + Time(calendarEvent.StartsAt, zone));
        Line(output, "DTEND" + Time(calendarEvent.EndsAt, zone));

        var rule = Rule(calendarEvent, zone);

        if (rule is not null)
        {
            Line(output, "RRULE:" + rule);

            // A date cancelled on its own is taken out of the repeat (calendar design §6).
            foreach (var dropped in calendarEvent.DateChanges.Where(c => c.Cancelled).OrderBy(c => c.PlannedStartsAt))
                Line(output, CalendarICalText.ExDate(dropped.PlannedStartsAt, zone));
        }

        var entry = Entry(calendarEvent, worldNames);
        var cancelled = calendarEvent.State == CalendarEventStates.Cancelled;

        WriteText(output, entry.Title, entry.Notes, entry.Location, link, cancelled);
        Line(output, "END:VEVENT");

        if (rule is null)
            return;

        // A date moved, or given its own title or description, is its own VEVENT with the same UID,
        // naming the date it replaces in RECURRENCE-ID: how a calendar program learns that one date
        // of a series differs from the rest.
        foreach (var change in calendarEvent.DateChanges.Where(c => !c.Cancelled && !CalendarDates.IsPlain(c, CalendarRepeat.LengthOf(calendarEvent))).OrderBy(c => c.PlannedStartsAt))
        {
            var occurrence = CalendarRepeat.Changed(change, CalendarRepeat.LengthOf(calendarEvent));
            var description = CalendarRepeat.DescriptionOf(calendarEvent, occurrence, ofADate: true);

            Line(output, "BEGIN:VEVENT");
            Line(output, $"UID:{calendarEvent.Id:D}@modbot");
            Line(output, "DTSTAMP:" + Utc(change.UpdatedAt > calendarEvent.UpdatedAt ? change.UpdatedAt : calendarEvent.UpdatedAt));
            Line(output, "SEQUENCE:" + calendarEvent.Version.ToString(CultureInfo.InvariantCulture));
            Line(output, "RECURRENCE-ID" + Time(change.PlannedStartsAt, zone));
            Line(output, "DTSTART" + Time(occurrence.StartsAt, zone));
            Line(output, "DTEND" + Time(occurrence.EndsAt, zone));
            WriteText(
                output,
                CalendarRepeat.TitleOf(calendarEvent, occurrence),
                string.IsNullOrWhiteSpace(description) ? null : description,
                Entry(CalendarDateValues.OnDate(calendarEvent, occurrence), worldNames).Location,
                link,
                cancelled);
            Line(output, "END:VEVENT");
        }
    }

    /// <summary>The title, description, world, link and status of one VEVENT.</summary>
    /// <remarks>
    /// In the secret feed the link is to the event on Modbot's calendar page, which asks for a
    /// sign-in: nothing about the group's members is in the feed, and following the link shows nobody
    /// anything they could not already see in Modbot. In the public feed it is the join link, for an
    /// event anyone can join, and nothing otherwise.
    /// </remarks>
    private static void WriteText(StringBuilder output, string title, string? notes, string? location, string? link, bool cancelled)
    {
        Line(output, "SUMMARY:" + Escape(title));

        if (notes is not null)
            Line(output, "DESCRIPTION:" + Escape(notes));

        if (location is not null)
            Line(output, "LOCATION:" + Escape(location));

        if (link is not null)
            Line(output, "URL:" + link);

        // A cancelled event says so rather than leaving the feed, so a calendar program can show it
        // as cancelled instead of quietly dropping it.
        Line(output, cancelled ? "STATUS:CANCELLED" : "STATUS:CONFIRMED");
    }

    /// <summary>The earliest instant an event's zone has to be described from: its first start, or a date moved before it.</summary>
    private static DateTimeOffset EarliestOf(CalendarEvent calendarEvent)
    {
        var earliest = calendarEvent.StartsAt;

        foreach (var change in calendarEvent.DateChanges)
        {
            if (change.StartsAt is { } starts && starts < earliest)
                earliest = starts;
        }

        return earliest;
    }

    /// <summary>
    /// What a calendar program shows for an event, before it is escaped into the feed: the event
    /// form's preview of the phone calendar is drawn from this (calendar design §14).
    /// </summary>
    public static CalendarFeedEntry Entry(CalendarEvent calendarEvent, IReadOnlyDictionary<string, string> worldNames)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(worldNames);

        string? location = null;

        if (calendarEvent.WorldId is { Length: > 0 } worldId)
            location = worldNames.TryGetValue(worldId, out var name) && !string.IsNullOrWhiteSpace(name) ? name : worldId;

        return new CalendarFeedEntry(
            calendarEvent.Title,
            string.IsNullOrWhiteSpace(calendarEvent.Description) ? null : CalendarAutoLinks.Fill(calendarEvent.Description, calendarEvent.AutoLinks),
            location,
            Rule(calendarEvent, CalendarRepeat.ZoneOf(calendarEvent)));
    }

    /// <summary>The <c>RRULE</c> value, or null for an event that does not repeat.</summary>
    /// <param name="endsOn">
    /// Cut the repeat short after this day, in place of the event's own end: Google Calendar's copy
    /// of a cancelled event stops at the date it was cancelled on (Google Calendar design §3.6).
    /// </param>
    public static string? Rule(CalendarEvent calendarEvent, DateTimeZone zone, DateOnly? endsOn = null)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        var rule = calendarEvent.Repeat switch
        {
            CalendarRepeats.Daily => "FREQ=DAILY",
            CalendarRepeats.Weekly => "FREQ=WEEKLY;BYDAY="
                + string.Join(',', CalendarRepeat.WeeklyDays(calendarEvent, zone).Select(CalendarRepeat.DayName)),
            CalendarRepeats.Monthly => "FREQ=MONTHLY",
            _ => null,
        };

        if (rule is null)
            return null;

        // Every N days, weeks or months. Weeks are counted Monday to Sunday, which is iCalendar's
        // default; it is written out for a weekly repeat anyway, so a program that defaults to
        // Sunday counts the same weeks Modbot does.
        if (CalendarRepeat.EveryOf(calendarEvent) is var every and > 1)
        {
            rule += ";INTERVAL=" + every.ToString(CultureInfo.InvariantCulture);

            if (calendarEvent.Repeat == CalendarRepeats.Weekly)
                rule += ";WKST=MO";
        }

        // UTC whatever DTSTART carries: RFC 5545 requires it when DTSTART has a TZID, and when it
        // is UTC. The last moment of the last day an occurrence may start on.
        if (endsOn is { } cut)
            rule += ";UNTIL=" + Utc(LastMomentOf(cut, zone).ToDateTimeOffset());
        else if (calendarEvent.RepeatUntil is { } until)
            rule += ";UNTIL=" + Utc(LastMomentOf(until, zone).ToDateTimeOffset());
        else if (calendarEvent.RepeatTimes is { } times)
            rule += ";COUNT=" + Math.Clamp(times, 1, CalendarRepeats.MaxTimes).ToString(CultureInfo.InvariantCulture);

        return rule;
    }

    private static void WriteZone(StringBuilder output, DateTimeZone zone, Instant from, Instant to)
    {
        Line(output, "BEGIN:VTIMEZONE");
        Line(output, "TZID:" + zone.Id);

        foreach (var interval in zone.GetZoneIntervals(from, to <= from ? from + Duration.FromDays(1) : to))
        {
            var offsetTo = interval.WallOffset;
            Offset offsetFrom;
            LocalDateTime start;

            if (interval.HasStart)
            {
                offsetFrom = zone.GetZoneInterval(interval.Start - Duration.Epsilon).WallOffset;
                start = interval.Start.WithOffset(offsetFrom).LocalDateTime;
            }
            else
            {
                offsetFrom = offsetTo;
                start = new LocalDateTime(1970, 1, 1, 0, 0);
            }

            var kind = interval.Savings != Offset.Zero ? "DAYLIGHT" : "STANDARD";

            Line(output, "BEGIN:" + kind);
            Line(output, "DTSTART:" + Local(start));
            Line(output, "TZOFFSETFROM:" + OffsetText(offsetFrom));
            Line(output, "TZOFFSETTO:" + OffsetText(offsetTo));

            if (!string.IsNullOrWhiteSpace(interval.Name))
                Line(output, "TZNAME:" + Escape(interval.Name));

            Line(output, "END:" + kind);
        }

        Line(output, "END:VTIMEZONE");
    }

    /// <summary>The latest instant an event's zone has to be described up to, a date moved past its last one included.</summary>
    private static Instant CoversUntil(CalendarEvent calendarEvent, DateTimeZone zone, DateTimeOffset now)
    {
        var until = RepeatCoversUntil(calendarEvent, zone, now);

        foreach (var change in calendarEvent.DateChanges)
        {
            if (change.EndsAt is { } ends && Instant.FromDateTimeOffset(ends) > until)
                until = Instant.FromDateTimeOffset(ends);
        }

        return until;
    }

    private static Instant RepeatCoversUntil(CalendarEvent calendarEvent, DateTimeZone zone, DateTimeOffset now)
    {
        var end = Instant.FromDateTimeOffset(calendarEvent.EndsAt > now ? calendarEvent.EndsAt : now);

        if (calendarEvent.Repeat is CalendarRepeats.None or "")
            return Instant.FromDateTimeOffset(calendarEvent.EndsAt);

        if (calendarEvent.RepeatUntil is { } until)
        {
            var last = LastMomentOf(until, zone) + Duration.FromTimeSpan(calendarEvent.EndsAt - calendarEvent.StartsAt);
            return last > end ? last : end;
        }

        if (calendarEvent.RepeatTimes is not null && CalendarRepeat.LastPlanned(calendarEvent) is { } lastDate)
        {
            var last = Instant.FromDateTimeOffset(lastDate.EndsAt);
            return last > end ? last : end;
        }

        return end.InUtc().LocalDateTime.Plus(ZoneYearsAhead).InUtc().ToInstant();
    }

    /// <summary>The last second of <paramref name="day"/> in <paramref name="zone"/>: where an <c>UNTIL</c> ends.</summary>
    public static Instant LastMomentOf(DateOnly day, DateTimeZone zone) =>
        zone.AtStartOfDay(new LocalDate(day.Year, day.Month, day.Day).PlusDays(1)).ToInstant() - Duration.FromSeconds(1);

    // Time written the way Google Calendar is sent it too (CalendarICalText), so the two agree.
    private static bool IsUtc(DateTimeZone zone) => CalendarICalText.IsUtc(zone);

    private static string Time(DateTimeOffset at, DateTimeZone zone) => CalendarICalText.Time(at, zone);

    private static string Utc(DateTimeOffset at) => CalendarICalText.Utc(at);

    private static string Local(LocalDateTime at) => CalendarICalText.Local(at);

    private static string OffsetText(Offset offset)
    {
        var seconds = offset.Seconds;
        var sign = seconds < 0 ? '-' : '+';
        seconds = Math.Abs(seconds);

        var text = string.Create(CultureInfo.InvariantCulture, $"{sign}{seconds / 3600:00}{seconds / 60 % 60:00}");
        return seconds % 60 == 0 ? text : text + (seconds % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>RFC 5545 §3.3.11: backslash, semicolon, comma and line breaks.</summary>
    public static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var escaped = new StringBuilder(text.Length + 8);

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            switch (c)
            {
                case '\\': escaped.Append(@"\\"); break;
                case ';': escaped.Append(@"\;"); break;
                case ',': escaped.Append(@"\,"); break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    escaped.Append(@"\n");
                    break;
                case '\n': escaped.Append(@"\n"); break;
                default:
                    // Other control characters are not allowed in a value at all.
                    if (!char.IsControl(c))
                        escaped.Append(c);
                    break;
            }
        }

        return escaped.ToString();
    }

    /// <summary>
    /// Appends one content line, folded at 75 octets (RFC 5545 §3.1): each continuation starts with
    /// a space, and a character is never split across lines.
    /// </summary>
    private static void Line(StringBuilder output, string line)
    {
        const int limit = 75;
        var used = 0;

        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;

            if (used + size > limit)
            {
                output.Append(Crlf).Append(' ');
                used = 1;
            }

            output.Append(rune.ToString());
            used += size;
        }

        output.Append(Crlf);
    }
}

/// <summary>One event as the calendar feed carries it, before escaping.</summary>
/// <param name="Title">The <c>SUMMARY</c>.</param>
/// <param name="Notes">The <c>DESCRIPTION</c>; null when there is none.</param>
/// <param name="Location">The <c>LOCATION</c>: the world's name, or its id when Modbot has no name for it.</param>
/// <param name="Repeat">The <c>RRULE</c> value; null for an event that does not repeat.</param>
public sealed record CalendarFeedEntry(string Title, string? Notes, string? Location, string? Repeat);
