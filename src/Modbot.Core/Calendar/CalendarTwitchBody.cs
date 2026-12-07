using System.Globalization;

namespace Modbot.Core.Calendar;

/// <summary>The two kinds of schedule entry Modbot makes (calendar-on-Twitch plan §4.4).</summary>
public enum CalendarTwitchKind
{
    /// <summary>One date. Twitch takes these from Affiliates and Partners only.</summary>
    Single,

    /// <summary>One weekday and time that Twitch repeats by itself every week. Any channel may make these.</summary>
    Weekly,
}

/// <summary>
/// What one entry on the Twitch schedule says (calendar-on-Twitch plan §4.4): the title, when it
/// starts, how long it is, the time zone and the category. Twitch holds nothing more of an event.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The title is cut at 140 characters</strong> with an ellipsis, Twitch's longest.
/// <strong>The length is at least 30 and at most 1380 minutes</strong>, Twitch's own limits: a shorter
/// event is sent as 30 (owner's answer to question 4, 2026-12-05) and a longer one is cut.
/// </para>
/// <para>
/// A weekly entry's <see cref="StartsAt"/> is the next date of its weekday, which moves on every week,
/// so it is not part of its <see cref="Marker"/>: Twitch cannot change a weekly entry's start, and the
/// entry repeats by itself.
/// </para>
/// </remarks>
/// <param name="Kind">Single or weekly.</param>
/// <param name="Key">
/// What the entry is known by within its event: <c>date:</c> and the date's planned start for a single
/// entry, <c>weekly:</c>, the weekday and the wall-clock time for a weekly one. A weekly entry whose
/// weekday or time changes is a different entry: Twitch cannot move one.
/// </param>
/// <param name="Title">The title, at most <see cref="LongestTitle"/> characters.</param>
/// <param name="StartsAt">When it starts; for a weekly entry, the next date of the weekday.</param>
/// <param name="DurationMinutes">Minutes, from <see cref="ShortestMinutes"/> to <see cref="LongestMinutes"/>.</param>
/// <param name="TimeZone">The IANA zone the event's times are counted in.</param>
/// <param name="CategoryId">Twitch's id of the category chosen in Settings, or null for none.</param>
public sealed record CalendarTwitchBody(
    CalendarTwitchKind Kind,
    string Key,
    string Title,
    DateTimeOffset StartsAt,
    int DurationMinutes,
    string TimeZone,
    string? CategoryId)
{
    /// <summary>Twitch's longest entry title, in characters.</summary>
    public const int LongestTitle = 140;

    /// <summary>Twitch's shortest entry, in minutes.</summary>
    public const int ShortestMinutes = 30;

    /// <summary>Twitch's longest entry, in minutes: 23 hours.</summary>
    public const int LongestMinutes = 1380;

    private const string Ellipsis = "…";

    /// <summary>
    /// A hash of everything Twitch is sent for the entry: it is written only when this changes. The event's
    /// state is not in it, so a date opening costs no write.
    /// </summary>
    public string Marker(Guid eventId) => CalendarFingerprint.Of(
        "twitch",
        Kind.ToString(),
        eventId.ToString("D"),
        Key,
        Title,
        Kind == CalendarTwitchKind.Single ? StartsAt : null,
        DurationMinutes,
        TimeZone,
        CategoryId);

    /// <summary>The start as Twitch takes it: RFC 3339 in UTC.</summary>
    public string StartTime => StartsAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>A title as Twitch takes it: trimmed, and cut at <see cref="LongestTitle"/> characters with an ellipsis.</summary>
    public static string TitleOf(string? title)
    {
        var text = (title ?? string.Empty).Trim();

        if (text.Length <= LongestTitle)
            return text;

        var keep = LongestTitle - Ellipsis.Length;

        // Never cut a pair of surrogate halves apart: that is one character.
        if (char.IsHighSurrogate(text[keep - 1]))
            keep--;

        return text[..keep].TrimEnd() + Ellipsis;
    }

    /// <summary>A length as Twitch takes it: whole minutes, rounded up, at least 30 and at most 1380.</summary>
    public static int MinutesOf(TimeSpan length) =>
        (int)Math.Clamp(Math.Ceiling(length.TotalMinutes), ShortestMinutes, LongestMinutes);

    /// <summary>The key of a single entry: the date's planned start, which stays the same when the date is moved.</summary>
    public static string DateKey(DateTimeOffset plannedStartsAt) =>
        "date:" + plannedStartsAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The key of a weekly entry: its weekday (<c>MO</c> to <c>SU</c>) and the wall-clock time in the event's zone.</summary>
    public static string WeekKey(string dayName, NodaTime.LocalTime time) =>
        "weekly:" + dayName + "@" + time.ToString("HH':'mm", CultureInfo.InvariantCulture);
}
