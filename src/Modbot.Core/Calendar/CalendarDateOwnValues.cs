using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modbot.Core.Data.Entities;

namespace Modbot.Core.Calendar;

/// <summary>
/// One value a date of a repeating event says for itself. Wrapped, so "the date says nothing" (the
/// member holding it is null: the date follows the series) can be told from "the date says there is
/// none" (<see cref="Value"/> is null: no mention role, no picture).
/// </summary>
public sealed record DateValue<T>(T Value);

/// <summary>
/// What one date of a repeating event says differently from its series (<see cref="CalendarDateChange.OwnValues"/>).
/// Only differences are kept: a null member follows the series, read live, so a later edit of the series
/// reaches every date that did not change that field on its own.
/// </summary>
/// <remarks>
/// <para>
/// A member has the same name and type as the event's own field (<see cref="CalendarEvent"/>); that is how
/// <see cref="CalendarDateValues"/> moves a value between the two. The date's own times, title and
/// description stay the columns of <see cref="CalendarDateChange"/>.
/// </para>
/// <para>
/// <strong>What one date cannot differ in</strong> (so it has no member here): the repeat itself (repeat,
/// days, every, until, times) and the time zone, which are the series' rule; notifying members (VRChat is
/// told once, when the series is made); the draft switch; the five switches for where the series goes
/// (VRChat, Discord event, channel post, Google, Bluesky), because a date that should not go somewhere is
/// cancelled instead; the Modbot categories (filing labels counted per event); and the world list (a date
/// may name its own world, and then it comes from no list). What VRChat said about an event made there
/// is not a form field.
/// </para>
/// </remarks>
public sealed class CalendarDateOwnValues
{
    // The words each site shows. A site's own word wins over the date's all-sites title and
    // description (CalendarDateValues.EventOn); null in the value says "the shared words".
    public DateValue<string?>? VRChatTitle { get; set; }

    public DateValue<string?>? VRChatDescription { get; set; }

    public DateValue<string?>? DiscordTitle { get; set; }

    public DateValue<string?>? DiscordDescription { get; set; }

    public DateValue<string?>? GoogleTitle { get; set; }

    public DateValue<string?>? GoogleDescription { get; set; }

    public DateValue<string?>? BlueskyTitle { get; set; }

    public DateValue<string?>? BlueskyDescription { get; set; }

    // Where.
    public DateValue<string?>? WorldId { get; set; }

    public DateValue<string>? AccessType { get; set; }

    public DateValue<string>? Region { get; set; }

    // Pictures.
    public DateValue<string?>? ImageUrl { get; set; }

    public DateValue<string?>? VRChatImageId { get; set; }

    public DateValue<Guid?>? CoverPictureId { get; set; }

    // VRChat's calendar fields.
    public DateValue<string>? Category { get; set; }

    public DateValue<List<string>>? Languages { get; set; }

    public DateValue<List<string>>? Platforms { get; set; }

    public DateValue<List<string>>? Tags { get; set; }

    public DateValue<string>? Visibility { get; set; }

    public DateValue<bool>? Featured { get; set; }

    // Discord's channel post and Google's colour.
    public DateValue<string?>? ChannelId { get; set; }

    public DateValue<string?>? MentionRoleId { get; set; }

    public DateValue<int?>? PostColour { get; set; }

    public DateValue<string?>? GoogleColour { get; set; }

    public DateValue<string>? GoogleShowAs { get; set; }

    // Bluesky's post.
    public DateValue<int>? BlueskyPostBeforeMinutes { get; set; }

    public DateValue<IReadOnlyList<BlueskyPostPicture>?>? BlueskyPictures { get; set; }

    public DateValue<BlueskyPostVideo?>? BlueskyVideo { get; set; }

    public DateValue<BlueskyPostGif?>? BlueskyGif { get; set; }

    public DateValue<List<string>?>? BlueskyWhoCanReply { get; set; }

    public DateValue<bool>? BlueskyQuotesOff { get; set; }

    public DateValue<List<string>?>? BlueskyLanguages { get; set; }

    // Opening the instance and who is invited.
    public DateValue<bool>? AutoOpen { get; set; }

    public DateValue<int>? OpenMinutesBefore { get; set; }

    public DateValue<Guid?>? InviteHostUserId { get; set; }

    public DateValue<List<Guid>>? InviteStaffUserIds { get; set; }

    public DateValue<Guid?>? InviteListId { get; set; }

    public DateValue<bool>? AnnounceFirstJoinInDiscord { get; set; }

    public DateValue<bool>? AnnounceFirstJoinInVRChat { get; set; }

    public DateValue<bool>? AnnounceFirstJoinOnBluesky { get; set; }

    /// <summary>True when the date follows the series in every field.</summary>
    [JsonIgnore]
    public bool IsEmpty => CalendarDateValues.Fields.All(f => f.Own.GetValue(this) is null);

    /// <summary>The kept picture ids this date's own values point at: its cover.</summary>
    [JsonIgnore]
    public Guid? OwnCover => CoverPictureId?.Value;

    /// <summary>The kept picture ids of the date's own Bluesky pictures.</summary>
    [JsonIgnore]
    public IEnumerable<Guid> OwnBlueskyPictures => BlueskyPictures?.Value?.Select(p => p.PictureId) ?? [];

    /// <summary>The kept video id of the date's own Bluesky video, or null.</summary>
    [JsonIgnore]
    public Guid? OwnBlueskyVideo => BlueskyVideo?.Value?.VideoId;
}

/// <summary>
/// The event as it is on one date: the series' fields with the date's own times, words and values laid
/// over them (calendar design §2.2); and the other way round, what a date's own values are once a person
/// has edited a copy of it.
/// </summary>
public static class CalendarDateValues
{
    /// <summary>One field a date may say for itself: the member of the own values and the event's field it stands for.</summary>
    public sealed record Field(string Name, PropertyInfo Own, PropertyInfo Event);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Event properties that are views of other ones, or that a one-date copy does not carry over.
    private static readonly HashSet<string> NotCopied = new(StringComparer.Ordinal)
    {
        nameof(CalendarEvent.BlueskyPictures),
        nameof(CalendarEvent.BlueskyVideo),
        nameof(CalendarEvent.BlueskyGif),
        nameof(CalendarEvent.DateChanges),
    };

    public static readonly IReadOnlyList<Field> Fields = [.. typeof(CalendarDateOwnValues)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DateValue<>))
        .Select(p => new Field(p.Name, p, typeof(CalendarEvent).GetProperty(p.Name)
            ?? throw new InvalidOperationException($"CalendarEvent has no {p.Name}.")))];

    private static readonly IReadOnlyList<PropertyInfo> CopiedProperties = [.. typeof(CalendarEvent)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p is { CanRead: true, CanWrite: true } && !NotCopied.Contains(p.Name))];

    /// <summary>Reads stored own values. Anything that cannot be read is no own values, so a bad row never stops a date.</summary>
    public static CalendarDateOwnValues? Read(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;

        try
        {
            return JsonSerializer.Deserialize<CalendarDateOwnValues>(stored, Options) is { IsEmpty: false } own ? own : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The stored form of own values, or null for none (null or every field following the series).</summary>
    public static string? Write(CalendarDateOwnValues? own) =>
        own is null or { IsEmpty: true } ? null : JsonSerializer.Serialize(own, Options);

    /// <summary>
    /// A date has own values to keep: the row is more than its times and words, so it stays when the series
    /// is edited, and the date follows the series' time change by day.
    /// </summary>
    public static bool HasOwn(CalendarDateChange change) => change.OwnValues is { IsEmpty: false };

    /// <summary>
    /// The event as it is on the date of <paramref name="change"/> (null: no change of its own), for a date
    /// that keeps the series' first times when it has none of its own. A copy: the series is not touched.
    /// </summary>
    public static CalendarEvent EventOn(CalendarEvent series, CalendarDateChange? change)
    {
        ArgumentNullException.ThrowIfNull(series);

        if (change is null)
            return Build(series, null, series.StartsAt, series.EndsAt);

        var occurrence = CalendarRepeat.Changed(change, CalendarRepeat.LengthOf(series));
        return Build(series, change, occurrence.StartsAt, occurrence.EndsAt);
    }

    /// <summary>The event as it is on <paramref name="occurrence"/>, a date of the series' repeat: its times, and its change when it has one.</summary>
    public static CalendarEvent EventOn(CalendarEvent series, CalendarOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(series);

        return Build(series, occurrence.Change, occurrence.StartsAt, occurrence.EndsAt);
    }

    /// <summary>
    /// What a place says for the date of <paramref name="occurrence"/>: <see cref="EventOn(CalendarEvent, CalendarOccurrence)"/>
    /// when the date has values of its own, the series itself when it has none, so a date that follows the
    /// series is sent exactly as it was before dates could have values of their own.
    /// </summary>
    public static CalendarEvent OnDate(CalendarEvent series, CalendarOccurrence occurrence) =>
        occurrence.Change is { } change && HasOwn(change) ? EventOn(series, occurrence) : series;

    /// <summary>
    /// <see cref="OnDate"/> for the date that starts at <paramref name="startsAt"/> (as a row kept per date
    /// names it); the series itself when the repeat has no date starting then.
    /// </summary>
    public static CalendarEvent OnDateAt(CalendarEvent series, DateTimeOffset startsAt) =>
        CalendarRepeat.StartingAt(series, startsAt) is { } occurrence ? OnDate(series, occurrence) : series;

    /// <summary>
    /// What <paramref name="effective"/>, an edited copy of the event on one date, says differently from the
    /// series on that date; null when nothing. Only differences are kept, compared by what they say when
    /// written out, so lists and records compare the same way as text. The date's own times, title and
    /// description are the change's columns and are not read here.
    /// </summary>
    /// <param name="change">
    /// The date's change as it stands, when it has one: its all-sites title and description are what the sites'
    /// words are measured against, since they take the place of the series' site words (<see cref="EventOn(CalendarEvent, CalendarDateChange?)"/>).
    /// Its own values are left out of the measure.
    /// </param>
    public static CalendarDateOwnValues? OwnValuesOf(CalendarEvent series, CalendarEvent effective, CalendarDateChange? change = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(effective);

        var wordsOnly = change is null
            ? null
            : new CalendarDateChange { PlannedStartsAt = change.PlannedStartsAt, Title = change.Title, Description = change.Description };
        var baseline = Build(series, wordsOnly, series.StartsAt, series.EndsAt);
        var own = new CalendarDateOwnValues();

        foreach (var field in Fields)
        {
            var now = field.Event.GetValue(effective);

            if (Same(field.Event.GetValue(baseline), now, field.Event.PropertyType))
                continue;

            field.Own.SetValue(own, Wrap(field.Own.PropertyType, Copy(now, field.Event.PropertyType)));
        }

        return own.IsEmpty ? null : own;
    }

    private static CalendarEvent Build(CalendarEvent series, CalendarDateChange? change, DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        var copy = new CalendarEvent();

        foreach (var property in CopiedProperties)
            property.SetValue(copy, Copy(property.GetValue(series), property.PropertyType));

        copy.AutoLinks = series.AutoLinks;
        copy.DateChanges = [];
        copy.Repeat = CalendarRepeats.None;
        copy.RepeatDays = [];
        copy.RepeatEvery = 1;
        copy.RepeatUntil = null;
        copy.RepeatTimes = null;
        copy.StartsAt = startsAt;
        copy.EndsAt = endsAt;
        copy.OccurrenceStartsAt = startsAt;

        var own = change?.OwnValues;

        if (own is not null)
        {
            foreach (var field in Fields)
            {
                if (field.Own.GetValue(own) is { } wrapped)
                    field.Event.SetValue(copy, Copy(wrapped.GetType().GetProperty(nameof(DateValue<int>.Value))!.GetValue(wrapped), field.Event.PropertyType));
            }
        }

        // A date with a world of its own comes from no list.
        if (own?.WorldId is not null)
            copy.WorldListId = null;

        SayWords(copy, change, own);
        return copy;
    }

    // The date's own site words win; then the date's all-sites title and description, which every site
    // says in place of the series' site words; then the series' own, the shared ones last.
    private static void SayWords(CalendarEvent copy, CalendarDateChange? change, CalendarDateOwnValues? own)
    {
        if (change?.Title is { Length: > 0 } title)
        {
            copy.Title = title;
            copy.VRChatTitle = own?.VRChatTitle is { } v ? v.Value : null;
            copy.DiscordTitle = own?.DiscordTitle is { } d ? d.Value : null;
            copy.GoogleTitle = own?.GoogleTitle is { } g ? g.Value : null;
            copy.BlueskyTitle = own?.BlueskyTitle is { } b ? b.Value : null;
        }

        if (change?.Description is { Length: > 0 } description)
        {
            copy.Description = description;
            copy.VRChatDescription = own?.VRChatDescription is { } v ? v.Value : null;
            copy.DiscordDescription = own?.DiscordDescription is { } d ? d.Value : null;
            copy.GoogleDescription = own?.GoogleDescription is { } g ? g.Value : null;
            copy.BlueskyDescription = own?.BlueskyDescription is { } b ? b.Value : null;
        }
    }

    // A separate list for a copy, so editing the copy never edits the series. The elements are texts, ids
    // and records that are never edited in place (and the categories, which are shared).
    private static object? Copy(object? value, Type type) =>
        value is not null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
            ? Activator.CreateInstance(type, value)
            : value;

    private static bool Same(object? a, object? b, Type type) =>
        string.Equals(JsonSerializer.Serialize(a, type, Options), JsonSerializer.Serialize(b, type, Options), StringComparison.Ordinal);

    private static object Wrap(Type dateValueType, object? value) =>
        Activator.CreateInstance(dateValueType, value)!;
}
