using System.Globalization;
using Modbot.Core.Bluesky;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// One date of a repeating event in the shape of the series form's request, so the form for a single date
/// can be filled in from it and send its answer back in the same shape.
/// </summary>
internal static class CalendarDateValuesRequest
{
    /// <summary>
    /// What the event says on one date (<see cref="CalendarDateValues.EventOn(CalendarEvent, CalendarDateChange?)"/>)
    /// as a request. The date's own times and words are the request's; what a date cannot differ in (the repeat,
    /// the time zone, notifying members, the draft switch, where the event goes, the categories) is the series'.
    /// </summary>
    public static CalendarEventRequest Of(CalendarEvent series, CalendarEvent effective)
    {
        var zone = CalendarRepeat.ZoneOf(series);
        var e = effective;

        return new CalendarEventRequest(
            Title: e.Title,
            Description: e.Description,
            StartsAt: CalendarEndpoints.LocalText(e.StartsAt, zone),
            EndsAt: CalendarEndpoints.LocalText(e.EndsAt, zone),
            TimeZone: series.TimeZone,
            Repeat: series.Repeat,
            RepeatDays: series.RepeatDays,
            RepeatUntil: series.RepeatUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            WorldId: e.WorldId,
            AccessType: e.AccessType,
            Region: e.Region,
            ImageUrl: e.ImageUrl,
            VRChatImageId: e.VRChatImageId,
            Category: e.Category,
            Languages: e.Languages,
            Platforms: e.Platforms,
            Tags: e.Tags,
            Visibility: e.Visibility,
            NotifyMembers: series.NotifyMembers,
            PublishToVRChat: series.PublishToVRChat,
            PublishToDiscord: series.PublishToDiscord,
            PostToChannel: series.PostToChannel,
            ChannelId: e.ChannelId,
            AutoOpen: e.AutoOpen,
            OpenMinutesBefore: e.OpenMinutesBefore,
            Draft: series.State == CalendarEventStates.Draft,
            WorldListId: e.WorldListId,
            InviteHostUserId: e.InviteHostUserId,
            InviteStaffUserIds: e.InviteStaffUserIds,
            InviteListId: e.InviteListId,
            AnnounceFirstJoinInDiscord: e.AnnounceFirstJoinInDiscord,
            AnnounceFirstJoinInVRChat: e.AnnounceFirstJoinInVRChat,
            MentionRoleId: e.MentionRoleId,
            RepeatEvery: CalendarRepeat.EveryOf(series),
            RepeatTimes: series.RepeatTimes,
            Featured: e.Featured,
            CoverPictureId: e.CoverPictureId,
            PublishToGoogle: series.PublishToGoogle,
            VRChatTitle: e.VRChatTitle,
            VRChatDescription: e.VRChatDescription,
            DiscordTitle: e.DiscordTitle,
            DiscordDescription: e.DiscordDescription,
            GoogleTitle: e.GoogleTitle,
            GoogleDescription: e.GoogleDescription,
            CategoryIds: [.. series.Categories.Select(c => c.Id).Order()],
            PublishToBluesky: series.PublishToBluesky,
            BlueskyTitle: e.BlueskyTitle,
            BlueskyDescription: e.BlueskyDescription,
            BlueskyPostBeforeMinutes: e.BlueskyPostBeforeMinutes,
            AnnounceFirstJoinOnBluesky: e.AnnounceFirstJoinOnBluesky,
            PostColour: e.PostColour,
            BlueskyPictures: e.BlueskyPictures is { } pictures
                ? [.. pictures.Select(p => new CalendarBlueskyPicture(p.PictureId, p.Alt))]
                : null,
            BlueskyWhoCanReply: BlueskyPostGates.Normalize(e.BlueskyWhoCanReply) ?? [BlueskyPostGates.Anyone],
            BlueskyQuotesOff: e.BlueskyQuotesOff,
            BlueskyLanguages: BlueskyLanguages.Clean(e.BlueskyLanguages) ?? [],
            BlueskyVideo: e.BlueskyVideo is { } video ? new CalendarBlueskyVideoChoice(video.VideoId, video.Url, video.Alt) : null,
            BlueskyGif: e.BlueskyGif is { } gif ? new CalendarBlueskyGifChoice(gif.Url, gif.Alt) : null,
            GoogleColour: CalendarGoogleColours.ColourOf(e.GoogleColour),
            GoogleShowAs: e.GoogleShowAs,
            PublishToTwitch: series.PublishToTwitch);
    }

    /// <summary>
    /// A date's values as a person sent them, with everything a date cannot differ in put back to the series':
    /// so only the other fields can raise a problem, and the checks are the series form's own.
    /// </summary>
    /// <remarks>
    /// The world: a series that picks its world from a list has the list, which a date cannot change, and the
    /// current date's pick as its <c>WorldId</c>. A world typed for the date that is not that pick is the
    /// date's own, and then the date comes from no list (no list in the request); a blank world, or the pick,
    /// follows the list.
    /// </remarks>
    public static CalendarEventRequest WithSeries(CalendarEventRequest values, CalendarEvent series)
    {
        var zone = CalendarRepeat.ZoneOf(series);
        var typedWorld = string.IsNullOrWhiteSpace(values.WorldId) ? null : values.WorldId.Trim();
        var ownWorld = series.WorldListId is not null && typedWorld is not null && typedWorld != series.WorldId;

        return values with
        {
            Title = series.Title,
            Description = series.Description,
            StartsAt = CalendarEndpoints.LocalText(series.StartsAt, zone),
            EndsAt = CalendarEndpoints.LocalText(series.EndsAt, zone),
            TimeZone = series.TimeZone,
            Repeat = series.Repeat,
            RepeatDays = series.RepeatDays,
            RepeatEvery = CalendarRepeat.EveryOf(series),
            RepeatUntil = series.RepeatUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            RepeatTimes = series.RepeatTimes,
            Draft = series.State == CalendarEventStates.Draft,
            NotifyMembers = series.NotifyMembers,
            PublishToVRChat = series.PublishToVRChat,
            PublishToDiscord = series.PublishToDiscord,
            PostToChannel = series.PostToChannel,
            PublishToGoogle = series.PublishToGoogle,
            PublishToTwitch = series.PublishToTwitch,
            PublishToBluesky = series.PublishToBluesky,

            // Null keeps the event's categories: nothing to check for a date.
            CategoryIds = null,
            WorldListId = series.WorldListId is not null && !ownWorld ? series.WorldListId : null,
        };
    }
}
