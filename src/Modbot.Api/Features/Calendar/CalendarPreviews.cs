using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Posts;
using Modbot.Core.Bluesky;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Google;
using Modbot.VRChat.Calendar;
using NodaTime;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// The event form's Preview: the event as it is filled in, drawn the way each place would show it
/// (calendar design §14.2).
/// </summary>
/// <remarks>
/// <para>
/// <strong>One set of rules.</strong> Every part is drawn by the code that sends it: the Discord
/// event and the channel post by the Discord publisher's own builders (through
/// <see cref="ICalendarDiscordPreview"/>), VRChat's by the request the VRChat publisher sends, the
/// phone calendar by the feed writer, and Google Calendar's by the body the Google loop sends. A second copy of those rules in the browser would be a
/// second answer that could disagree with the first.
/// </para>
/// <para>
/// Nothing is saved and nothing is asked of VRChat or Discord. The event is checked and filled in as
/// a save would, except that a piece not filled in yet is let through (<c>Apply</c>'s preview), and
/// its state and current occurrence are worked out as a save would.
/// </para>
/// </remarks>
public static class CalendarPreviews
{
    /// <summary>The <see cref="CalendarPreviewRequest.BlueskyPost"/> that draws the post made when the event goes live.</summary>
    public const string AnnouncementPost = "announcement";

    /// <summary>The <see cref="CalendarPreviewRequest.BlueskyPost"/> that draws the post made near the start.</summary>
    public const string ReminderPost = "reminder";

    public static async Task<CalendarPreviewResult> BuildAsync(
        ModbotContext db,
        ICalendarDiscordPreview? discord,
        DateTimeOffset now,
        CalendarPreviewRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Event);

        CalendarEvent? saved = null;

        if (request.EventId is { } id)
        {
            // Read without tracking: everything below changes it, and none of it is saved.
            saved = await db.CalendarEvents.AsNoTracking().Include(e => e.Categories).FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);
            if (saved is null)
                return CalendarPreviewResult.NotFound;
        }

        var calendarEvent = saved ?? new CalendarEvent { Id = Guid.Empty, CreatedAt = now, UpdatedAt = now };

        if (CalendarEndpoints.Apply(request.Event, calendarEvent, preview: true) is { } problem)
            return new CalendarPreviewResult(null, problem);

        // The categories picked on the form, for the Discord card; none picked yet keeps the event's own.
        if (request.Event.CategoryIds is { } categoryIds)
        {
            calendarEvent.Categories = await db.CalendarCategories.AsNoTracking()
                .Where(c => categoryIds.Contains(c.Id))
                .ToListAsync(ct);
        }

        // As a save leaves it: a draft or a finished event starts again, and the current occurrence
        // is worked out from the rule as it is now.
        if (calendarEvent.State is CalendarEventStates.Draft or CalendarEventStates.Finished)
            calendarEvent.State = CalendarEventStates.Scheduled;

        if (calendarEvent.State != CalendarEventStates.Cancelled)
        {
            calendarEvent.OccurrenceStartsAt = null;
            CalendarTimeline.Advance(calendarEvent, now);
        }

        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

        // The links as the sites will be sent them: an event not yet on Google or Discord has none of its own.
        if (settings is not null)
            await CalendarAutoLinks.ResolveAsync(db, settings, [calendarEvent], ct);

        var world = calendarEvent.WorldId is { } worldId
            ? await db.VRChatWorlds.AsNoTracking().FirstOrDefaultAsync(w => w.WorldId == worldId, ct)
            : null;

        var joinLink = saved is not null && calendarEvent.State == CalendarEventStates.Open
            ? await CalendarEndpoints.JoinLinkAsync(db, saved.Id, ct)
            : null;

        var onVRChat = saved is not null && await db.CalendarEventPlaces.AsNoTracking()
            .AnyAsync(p => p.EventId == saved.Id && p.Place == CalendarPlaces.VRChat && p.ExternalId != null, ct);

        var groupName = string.IsNullOrWhiteSpace(settings?.ManagedGroupName) ? "Modbot" : settings.ManagedGroupName;
        var discordPreview = discord?.Preview(
            calendarEvent, world, new CalendarPreviewContext(settings?.PublicAddress, settings?.ManagedGroupName, joinLink, now));

        // The role mentioned above the card (§3.3.1), by its name in Modbot's copy of the role list.
        // The same rule as the post: never @everyone, whose id is the server's.
        var guildId = settings?.DiscordGuildId?.Trim();
        var roleId = calendarEvent.MentionRoleId?.Trim();

        if (discordPreview is not null && !string.IsNullOrEmpty(roleId) && !string.Equals(roleId, guildId, StringComparison.Ordinal))
        {
            var role = await db.DiscordRoles.AsNoTracking().FirstOrDefaultAsync(r => r.RoleId == roleId && r.GuildId == guildId, ct);

            if (role is not { Everyone: true })
            {
                discordPreview = discordPreview with
                {
                    ChannelPost = discordPreview.ChannelPost with
                    {
                        MentionRole = role?.Name ?? roleId,
                        MentionRoleColour = role?.Color ?? 0,
                    },
                };
            }
        }

        var names = world?.Name is { Length: > 0 } name
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [world.WorldId] = name }
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var entry = CalendarFeedWriter.Entry(calendarEvent, names);
        var blueskyPicture = CalendarBlueskyText.PicturesOf(calendarEvent, null) is { } own
                ? own.FirstOrDefault()?.PictureId
                : calendarEvent.CoverPictureId;
        var blueskyPictureKept = blueskyPicture is { } coverId
            && await db.CalendarCoverPictures.AsNoTracking()
                .Where(c => c.Id == coverId)
                .Select(c => c.BlueskyBytes != null || c.Bytes.Length <= BlueskyText.PictureMaxBytes)
                .FirstOrDefaultAsync(ct);

        return new CalendarPreviewResult(
            new CalendarPreviewView(
                discordPreview?.DiscordEvent,
                discordPreview?.ChannelPost,
                VRChat(calendarEvent, onVRChat),
                new CalendarFeedPreviewView(
                    groupName,
                    entry.Title,
                    entry.Notes,
                    entry.Location,
                    calendarEvent.StartsAt,
                    calendarEvent.EndsAt,
                    calendarEvent.TimeZone,
                    entry.Repeat),
                Google(calendarEvent, names, settings),
                Bluesky(calendarEvent, names, settings, blueskyPictureKept, request.BlueskyPost == AnnouncementPost)),
            null);
    }

    /// <summary>The address the cover picture is served from, as the form's other previews use it.</summary>
    public const string CoverPath = "/api/calendar/covers/";

    /// <summary>
    /// The Bluesky post for the event's current date, made by the code that makes the real ones
    /// (<see cref="CalendarBlueskyText"/>). The cover shows in full, in place of the link card, when
    /// the sender has a copy of it small enough for Bluesky.
    /// </summary>
    /// <param name="hasPicture">Whether the event has a cover Bluesky can be sent.</param>
    /// <param name="announcement">
    /// Draw the announcement (the lead the planner gives it) and not the reminder, whose lead follows the
    /// event's reminder choice, as the planner's does.
    /// </param>
    public static BlueskyPostPreview Bluesky(
        CalendarEvent calendarEvent,
        IReadOnlyDictionary<string, string> worldNames,
        Modbot.Core.Data.Entities.Settings? settings,
        bool hasPicture,
        bool announcement = false)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(worldNames);

        var occurrence = CalendarRepeat.Current(calendarEvent);
        var onDate = CalendarDateValues.OnDate(calendarEvent, occurrence);
        var world = onDate.WorldListId is null && onDate.WorldId is { } id ? worldNames.GetValueOrDefault(id) : null;
        var lead = announcement ? CalendarBlueskyText.AnnounceLead : CalendarBlueskyText.ReminderLeadFor(onDate.BlueskyPostBeforeMinutes);
        var text = CalendarBlueskyText.For(calendarEvent, occurrence, world, CalendarBlueskyText.TagsOf(calendarEvent, settings?.BlueskyPostTags), lead);
        var card = BlueskyPostRecord.CardFor(CalendarBlueskyText.TitleOf(calendarEvent, occurrence), text);

        var title = CalendarBlueskyText.TitleOf(calendarEvent, occurrence);
        var pictures = CalendarBlueskyText.PicturesOf(onDate, title);
        var first = pictures is null ? onDate.CoverPictureId : pictures.FirstOrDefault()?.PictureId;

        // With a video the post has no pictures and no link card.
        var video = CalendarBlueskyText.VideoOf(onDate, title);
        // The same for a GIF, which is shown from Klipy.
        var gif = CalendarBlueskyText.GifOf(onDate, title);
        var picture = video is null && gif is null && hasPicture && first is { } cover ? CoverPath + cover : null;

        return new BlueskyPostPreview(
            text,
            [.. BlueskyText.Parts(text).Select(p => new BlueskyTextPartView(p.Kind, p.Text))],
            BlueskyText.Graphemes(text),
            BlueskyText.Bytes(text),
            BlueskyText.GraphemeLimit,
            card is null || picture is not null || video is not null || gif is not null ? null : new BlueskyCardPreview(card.Uri, card.Title, card.Description, BlueskyText.CardHost(card.Uri)),
            picture,
            picture is null ? null : pictures?.FirstOrDefault()?.Alt ?? title ?? string.Empty,
            settings?.BlueskyHandle,
            settings?.BlueskyDisplayName,
            video is null
                ? null
                : new BlueskyVideoPreview(
                    video.VideoId is { } fileId ? "/api/calendar/bluesky-video/" + fileId : null, video.Url, video.Alt),
            gif is null ? null : new BlueskyGifPreview(gif.Url, gif.Alt));
    }

    /// <summary>
    /// What the Google calendar is sent, read back out of the body the Google loop sends
    /// (<see cref="CalendarGoogleBody"/>): the same words, times and repeat line.
    /// </summary>
    public static CalendarGooglePreviewView Google(
        CalendarEvent calendarEvent, IReadOnlyDictionary<string, string> worldNames, Modbot.Core.Data.Entities.Settings? settings)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(worldNames);

        var body = CalendarGoogleBody.For(calendarEvent, worldNames, settings?.ManagedGroupName);

        var calendarName = !string.IsNullOrWhiteSpace(settings?.GoogleCalendarName)
            ? settings.GoogleCalendarName.Trim()
            : string.IsNullOrWhiteSpace(settings?.GoogleCalendarId) ? null : settings.GoogleCalendarId.Trim();

        var shut = settings?.GooglePublic is GooglePublic.No or GooglePublic.FreeBusy;

        return new CalendarGooglePreviewView(
            calendarName,
            body.Summary,
            body.Description is null ? null : CalendarGoogleLinks.Shown(body.Description),
            body.Location,
            body.StartsAt,
            body.EndsAt,
            body.TimeZone,
            GoogleRepeat(body.Recurrence, body.TimeZone),
            shut || body.Visibility == "private",
            body.ColourId,
            body.Transparency == "opaque" ? CalendarGoogleColours.Busy : CalendarGoogleColours.Free);
    }

    /// <summary>
    /// The <c>RRULE</c> line among <paramref name="recurrence"/>, in its parts: the line Google is
    /// sent, not a second reading of the event. <c>UNTIL</c> is the last moment of the last day in
    /// UTC, so it is turned back into that day in the event's zone.
    /// </summary>
    public static CalendarGoogleRepeatView? GoogleRepeat(IReadOnlyList<string> recurrence, string timeZone)
    {
        ArgumentNullException.ThrowIfNull(recurrence);

        var line = recurrence.FirstOrDefault(r => r.StartsWith("RRULE:", StringComparison.Ordinal));
        if (line is null)
            return null;

        var parts = line["RRULE:".Length..]
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);

        if (!parts.TryGetValue("FREQ", out var frequency))
            return null;

        string? until = null;

        if (parts.TryGetValue("UNTIL", out var untilText)
            && DateTimeOffset.TryParseExact(
                untilText, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var untilAt))
        {
            var zone = CalendarRepeat.FindZone(timeZone) ?? DateTimeZone.Utc;
            until = Instant.FromDateTimeOffset(untilAt).InZone(zone).Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return new CalendarGoogleRepeatView(
            frequency.ToLowerInvariant(),
            parts.TryGetValue("INTERVAL", out var interval) && int.TryParse(interval, CultureInfo.InvariantCulture, out var every) && every > 0
                ? every
                : 1,
            parts.TryGetValue("BYDAY", out var days) ? days.Split(',', StringSplitOptions.RemoveEmptyEntries) : [],
            until,
            parts.TryGetValue("COUNT", out var count) && int.TryParse(count, CultureInfo.InvariantCulture, out var times)
                ? times
                : null);
    }

    /// <summary>
    /// What VRChat's calendar is sent, read back out of the request itself. The words VRChat uses
    /// for a category, a platform or a day come from the request as the SDK writes it, so they are
    /// VRChat's own and not a second list of them.
    /// </summary>
    public static CalendarVRChatPreviewView VRChat(CalendarEvent calendarEvent, bool update)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        string json;
        string title;
        string description;
        DateTime startsAt;
        DateTime endsAt;
        string? imageId;
        List<string>? languages;
        List<string>? tags;
        bool notify;

        if (update)
        {
            var request = CalendarVRChatRequests.Update(calendarEvent);
            (json, title, description, startsAt, endsAt, imageId, languages, tags, notify) = (
                request.ToJson(), request.Title, request.Description, request.StartsAt, request.EndsAt,
                request.ImageId, request.Languages, request.Tags, request.SendCreationNotification);
        }
        else
        {
            var request = CalendarVRChatRequests.Create(calendarEvent);
            (json, title, description, startsAt, endsAt, imageId, languages, tags, notify) = (
                request.ToJson(), request.Title, request.Description, request.StartsAt, request.EndsAt,
                request.ImageId, request.Languages, request.Tags, request.SendCreationNotification);
        }

        var sent = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        var recurrence = sent["recurrence"] as JsonObject;

        return new CalendarVRChatPreviewView(
            update,
            title,
            description,
            Utc(startsAt),
            Utc(endsAt),
            Text(sent["category"]),
            Text(sent["accessType"]),
            languages ?? [],
            Texts(sent["platforms"]),
            tags ?? [],
            string.IsNullOrWhiteSpace(imageId) ? null : imageId,
            recurrence is null || Text(recurrence["frequency"]) is not { } frequency
                ? null
                : new CalendarVRChatRepeatView(
                    frequency,
                    Texts(recurrence["daysOfWeek"]),
                    Text((recurrence["end"] as JsonObject)?["date"]),
                    Text(recurrence["timezone"]),
                    Number(recurrence["interval"]) ?? 1,
                    Text((recurrence["end"] as JsonObject)?["type"]) == "afterOccurrences"
                        ? Number((recurrence["end"] as JsonObject)?["count"])
                        : null),
            notify,
            sent["featured"] is JsonValue featured && featured.TryGetValue<bool>(out var on) && on);
    }

    private static int? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static DateTimeOffset Utc(DateTime value) =>
        new(DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc));

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static List<string> Texts(JsonNode? node) =>
        node is JsonArray array ? [.. array.Select(Text).OfType<string>()] : [];
}

/// <summary>A preview, or what is wrong with the event, or that the event was not found.</summary>
public sealed record CalendarPreviewResult(CalendarPreviewView? View, string? Problem, bool Missing = false)
{
    public static CalendarPreviewResult NotFound { get; } = new(null, null, Missing: true);
}
