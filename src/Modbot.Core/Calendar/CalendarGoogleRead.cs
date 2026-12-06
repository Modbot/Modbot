using System.Globalization;
using System.Text.Json.Nodes;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Calendar;

/// <summary>
/// What Google held of an event the last time Modbot wrote or read it: the title, the start and end,
/// and a hash of the rest. Held on the place (<see cref="CalendarEventPlace.GoogleSeenTitle"/> and
/// its neighbours), and made from an event as Google gives it by <see cref="CalendarGoogleRead.SeenOf"/>.
/// </summary>
/// <param name="Title">The title as Google has it; null when Modbot has not seen the event yet.</param>
/// <param name="StartsAt">The start; null for an all-day event, which has no time.</param>
/// <param name="EndsAt">The end; null for an all-day event.</param>
/// <param name="Rest">A hash of everything else Modbot sends and never takes in; null when not seen.</param>
public sealed record CalendarGoogleSeen(string? Title, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? Rest)
{
    /// <summary>Whether Modbot has seen the event on Google before.</summary>
    public bool Known => Title is not null;

    /// <summary>What a place has seen.</summary>
    public static CalendarGoogleSeen Of(CalendarEventPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return new CalendarGoogleSeen(place.GoogleSeenTitle, place.GoogleSeenStartsAt, place.GoogleSeenEndsAt, place.GoogleSeenRest);
    }

    /// <summary>Writes these onto a place.</summary>
    public void WriteTo(CalendarEventPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);

        place.GoogleSeenTitle = Title;
        place.GoogleSeenStartsAt = StartsAt;
        place.GoogleSeenEndsAt = EndsAt;
        place.GoogleSeenRest = Rest;
    }
}

/// <summary>What is different on Google from what Modbot last saw there.</summary>
public readonly record struct CalendarGoogleDiffers(bool Title, bool Time, bool Rest)
{
    public bool Any => Title || Time || Rest;
}

/// <summary>
/// Reading an event Google gives back, to tell what someone changed on Google (Google Calendar
/// changes come back into Modbot, issue #38).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Which fields come in.</strong> The title and the start and end come in. Everything else
/// Modbot sends (the description, the world and place, the colour, busy or free, the repeat and its
/// excluded dates, the time zone) is one-way: a difference is only noticed, through the hash in
/// <see cref="CalendarGoogleSeen.Rest"/>, so that Modbot's own can be written back.
/// </para>
/// <para>
/// <strong>Modbot wins.</strong> A field comes in only when Google changed it and Modbot did not.
/// Google changed it when Google's value differs from the one seen last; Modbot changed it when what
/// Modbot would send now differs from that same seen value.
/// </para>
/// </remarks>
public static class CalendarGoogleRead
{
    /// <summary>The note when a new title came in.</summary>
    public const string TookTitle = "Took in a new title from Google";

    /// <summary>The note when a new time came in.</summary>
    public const string TookTime = "Took in a new time from Google";

    /// <summary>The note when a new title and a new time came in.</summary>
    public const string TookTitleAndTime = "Took in a new title and time from Google";

    /// <summary>The note when a change made on Google was written over.</summary>
    public const string Replaced = "Replaced a change made on Google";

    /// <summary>The note when the event was deleted on Google and made again.</summary>
    public const string MadeAgain = "Made again after it was deleted on Google";

    /// <summary>
    /// What Modbot sees of an event as Google gives it (an answer to a write, a get or one item of a
    /// list). Times are read from <c>dateTime</c> only: an all-day event has none.
    /// </summary>
    public static CalendarGoogleSeen SeenOf(JsonObject googleEvent)
    {
        ArgumentNullException.ThrowIfNull(googleEvent);

        var allDay = IsAllDay(googleEvent);

        // Every part is put into one fixed form first (trimmed, missing = empty), so that an answer to a
        // write and a later list item for the same event, which may leave a field out or give it empty,
        // make the same hash.
        var rest = CalendarFingerprint.Of(
            "google-seen",
            Fixed(googleEvent["description"]),
            Fixed(googleEvent["location"]),
            Fixed(googleEvent["colorId"]),
            Fixed(googleEvent["transparency"]) is { Length: > 0 } transparency ? transparency : "opaque",
            googleEvent["recurrence"] is JsonArray lines
                ? lines.Select(Fixed).Where(line => line.Length > 0).ToList()
                : [],
            Fixed(googleEvent["start"]?["timeZone"]),
            allDay);

        return new CalendarGoogleSeen(
            TextOf(googleEvent["summary"]) ?? string.Empty,
            TimeOf(googleEvent["start"]),
            TimeOf(googleEvent["end"]),
            rest);
    }

    /// <summary>What differs on <paramref name="google"/> from <paramref name="seen"/>.</summary>
    public static CalendarGoogleDiffers Compare(CalendarGoogleSeen seen, CalendarGoogleSeen google)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(google);

        return new CalendarGoogleDiffers(
            !string.Equals(google.Title, seen.Title, StringComparison.Ordinal),
            google.StartsAt != seen.StartsAt || google.EndsAt != seen.EndsAt,
            !string.Equals(google.Rest, seen.Rest, StringComparison.Ordinal));
    }

    /// <summary>
    /// The title as Modbot keeps it, from a title typed on Google: the "Cancelled: " in front taken
    /// off. Null when nothing is left, or it is longer than an event's title may be.
    /// </summary>
    public static string? TitleIn(string googleTitle)
    {
        ArgumentNullException.ThrowIfNull(googleTitle);

        var title = googleTitle.Trim();

        // The prefix is matched without its space: the trim above took off a title that is only the prefix.
        var prefix = CalendarGoogle.CancelledTitle.Trim();

        if (title.StartsWith(prefix, StringComparison.Ordinal))
            title = title[prefix.Length..].Trim();

        return title.Length is > 0 and <= CalendarEvent.MaxTitleLength ? title : null;
    }

    /// <summary>
    /// Whether a start and end from Google can be kept as an event's time: both there (not an
    /// all-day event), the end after the start, and no longer than <paramref name="longest"/>.
    /// </summary>
    public static bool CanKeepTime(CalendarGoogleSeen google, TimeSpan longest)
    {
        ArgumentNullException.ThrowIfNull(google);

        return google.StartsAt is { } start
            && google.EndsAt is { } end
            && end > start
            && end - start <= longest;
    }

    /// <summary>Whether Google holds the event as an all-day one (a date, not a time).</summary>
    public static bool IsAllDay(JsonObject googleEvent)
    {
        ArgumentNullException.ThrowIfNull(googleEvent);
        return TextOf(googleEvent["start"]?["dateTime"]) is null && TextOf(googleEvent["start"]?["date"]) is not null;
    }

    /// <summary>When Google last changed the event (<c>updated</c>), or null.</summary>
    public static DateTimeOffset? UpdatedOf(JsonObject googleEvent)
    {
        ArgumentNullException.ThrowIfNull(googleEvent);

        return DateTimeOffset.TryParse(
            TextOf(googleEvent["updated"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }

    /// <summary>The line the event shows for what came in, or null when nothing did.</summary>
    public static string? NoteOf(bool tookTitle, bool tookTime, bool replaced) =>
        replaced ? Replaced
        : tookTitle && tookTime ? TookTitleAndTime
        : tookTitle ? TookTitle
        : tookTime ? TookTime
        : null;

    private static string Fixed(JsonNode? node) => (TextOf(node) ?? string.Empty).Trim();

    /// <summary>A JSON string's text, or null when the node is not a string.</summary>
    public static string? TextOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The moment of a Google <c>start</c>, <c>end</c> or <c>originalStartTime</c> (its <c>dateTime</c>), or null for a date.</summary>
    public static DateTimeOffset? TimeOf(JsonNode? time) =>
        DateTimeOffset.TryParse(TextOf(time?["dateTime"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
}
