using System.Globalization;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Calendar;

/// <summary>The two kinds of entry on the Twitch schedule (Twitch schedule plan §4.4).</summary>
public enum CalendarTwitchEntryKind
{
    /// <summary>One date. Twitch takes these from Affiliates and Partners only.</summary>
    Single,

    /// <summary>Repeats by itself every week on Twitch; one entry is one day and time of the week.</summary>
    Weekly,
}

/// <summary>
/// What one Twitch schedule entry is sent as (Twitch schedule plan §4.4): the title, the start and its
/// zone, how long it lasts, and the category. Nothing else goes: Twitch entries have no description,
/// picture or link.
/// </summary>
/// <param name="Slot">
/// What the entry is known by in Modbot's own records: a weekly entry's day and time of the week, a single
/// entry's planned start. A weekly entry whose time changes gets another slot, because Twitch cannot move one.
/// </param>
/// <param name="StartsAt">
/// A single entry's start. A weekly entry's first start: the next date of its day, or its last when none is
/// left. Never part of a weekly entry's marker, as Twitch keeps repeating from it.
/// </param>
/// <param name="Minutes">How long it lasts, within Twitch's 30 to 1380.</param>
/// <param name="TimeZone">The IANA zone the times are counted in.</param>
/// <param name="CategoryId">Twitch's id of the category; null for none.</param>
/// <param name="Cancelled">A single entry that is on Twitch marked cancelled.</param>
public sealed record CalendarTwitchBody(
    Guid EventId,
    CalendarTwitchEntryKind Kind,
    string Slot,
    string Title,
    DateTimeOffset StartsAt,
    int Minutes,
    string TimeZone,
    string? CategoryId,
    bool Cancelled)
{
    /// <summary>The most characters Twitch takes in a title.</summary>
    public const int MaxTitleLength = 140;

    /// <summary>The shortest entry Twitch takes, in minutes. A shorter event is sent as this (decision Q4 A).</summary>
    public const int MinMinutes = 30;

    /// <summary>The longest entry Twitch takes, in minutes (23 hours). A longer event is cut to this.</summary>
    public const int MaxMinutes = 1380;

    private const string Ellipsis = "…";

    /// <summary>The entry for one date, or for a weekly entry's day.</summary>
    /// <param name="occurrence">The date as it happens: its own times when it was moved.</param>
    /// <param name="title">The title the date goes out with.</param>
    public static CalendarTwitchBody For(
        CalendarEvent calendarEvent,
        CalendarOccurrence occurrence,
        CalendarTwitchEntryKind kind,
        string slot,
        string title,
        string? categoryId,
        bool cancelled = false)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);

        return new CalendarTwitchBody(
            calendarEvent.Id,
            kind,
            slot,
            TitleOf(title),
            occurrence.StartsAt,
            MinutesOf(occurrence.EndsAt - occurrence.StartsAt),
            CalendarRepeat.ZoneOf(calendarEvent).Id,
            string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim(),
            cancelled);
    }

    /// <summary>A title as Twitch takes it: cut at 140 characters, ending in an ellipsis when it was cut.</summary>
    public static string TitleOf(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        var text = title.Trim();

        if (text.Length <= MaxTitleLength)
            return text;

        var keep = MaxTitleLength - Ellipsis.Length;

        // Never cut a pair of UTF-16 characters in the middle.
        if (char.IsHighSurrogate(text[keep - 1]))
            keep--;

        return text[..keep].TrimEnd() + Ellipsis;
    }

    /// <summary>A length in whole minutes within Twitch's 30 to 1380.</summary>
    public static int MinutesOf(TimeSpan length) =>
        (int)Math.Clamp(Math.Ceiling(length.TotalMinutes), MinMinutes, MaxMinutes);

    /// <summary>The slot of a weekly entry: the day and the wall-clock time in the event's zone.</summary>
    public static string WeeklySlot(NodaTime.IsoDayOfWeek day, NodaTime.LocalTime time) =>
        $"weekly:{CalendarRepeat.DayName(day)}:{time.ToString("HH':'mm", CultureInfo.InvariantCulture)}";

    /// <summary>The slot of a single entry: the date's planned start.</summary>
    public static string SingleSlot(DateTimeOffset plannedStartsAt) =>
        "single:" + plannedStartsAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The start as Twitch takes it: RFC 3339 in UTC.</summary>
    public string StartTime => StartsAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// A hash of everything Twitch is sent: an entry is written only when this changes. A weekly entry's
    /// start is left out (its day and time are in its slot), so the week going by costs no write.
    /// </summary>
    public string Fingerprint() => CalendarFingerprint.Of(
        [
            "twitch", EventId.ToString("D"), Kind.ToString(), Slot, Title,
            Kind == CalendarTwitchEntryKind.Single ? StartsAt : null,
            Minutes, TimeZone, CategoryId, Cancelled,
        ]);
}
