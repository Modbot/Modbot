using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// The Bluesky lines in an event's places. Bluesky posts are not place rows: each date is a
/// <see cref="Post"/> with one Bluesky destination, so a line is worked out from the post of the
/// event's next date (the reminder and the announcement) or of a cancelled date, or, before the
/// reminder's post exists, from the time it will go.
/// </summary>
internal static class CalendarBlueskyPlace
{
    /// <summary>
    /// The Bluesky reminder line for the event's next date, or null when there is none to show: Bluesky is off on
    /// the event, the event is over or Bluesky is not set up (that one is the list of what is not set up).
    /// </summary>
    /// <param name="post">The reminder post made for the next date, with its destinations, or null when none was made yet.</param>
    /// <param name="ready">Bluesky is set up in Settings.</param>
    public static CalendarPlaceView? For(CalendarEvent calendarEvent, Post? post, bool ready)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (!calendarEvent.PublishToBluesky || calendarEvent.DeletedAt is not null)
            return null;

        if (post?.Destinations.Any(d => d.Network == PostNetworks.Bluesky) == true)
            return Line(CalendarPlaces.Bluesky, post);

        // No post yet: one is made once the date is due, so the line says when.
        if (!ready || !CalendarEventStates.IsLive(calendarEvent.State) || calendarEvent.OccurrenceStartsAt is null)
            return null;

        var sendAt = CalendarBlueskyText.SendAt(calendarEvent, CalendarRepeat.Current(calendarEvent));

        return new CalendarPlaceView(
            CalendarPlaces.Bluesky, CalendarPlaceStates.Waiting, null, null, calendarEvent.UpdatedAt, SendAt: sendAt);
    }

    /// <summary>The Bluesky announcement line: the post of kind announced for the event's next date, or null when none was made.</summary>
    public static CalendarPlaceView? Announcement(CalendarEvent calendarEvent, Post? post)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        return !calendarEvent.PublishToBluesky || calendarEvent.DeletedAt is not null
            ? null
            : Line(CalendarPlaces.BlueskyAnnouncement, post);
    }

    /// <summary>The Bluesky cancelled line: the post of kind cancelled made for a cancelled date, or null when none was made.</summary>
    public static CalendarPlaceView? Cancelled(CalendarEvent calendarEvent, Post? post)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        return !calendarEvent.PublishToBluesky || calendarEvent.DeletedAt is not null
            ? null
            : Line(CalendarPlaces.BlueskyCancelled, post);
    }

    /// <summary>A post's line: waiting until its time, published with its address, failed with the error, or not sent for being too close to the start.</summary>
    private static CalendarPlaceView? Line(string place, Post? post)
    {
        var destination = post?.Destinations.FirstOrDefault(d => d.Network == PostNetworks.Bluesky);

        if (post is null || destination is null)
            return null;

        return destination.State switch
        {
            PostDestinationStates.Waiting or PostDestinationStates.Sending or PostDestinationStates.Checking =>
                new CalendarPlaceView(place, CalendarPlaceStates.Waiting, null, null, post.UpdatedAt, SendAt: post.SendAt),
            PostDestinationStates.Posted =>
                new CalendarPlaceView(place, CalendarPlaceStates.Published, null, null, post.UpdatedAt, Link: destination.Link),
            PostDestinationStates.Failed =>
                new CalendarPlaceView(place, CalendarPlaceStates.Failed, destination.Error, destination.ErrorAt, post.UpdatedAt),
            PostDestinationStates.Skipped when destination.Error == CalendarBlueskyPlanner.TooCloseError =>
                new CalendarPlaceView(place, CalendarPlaceStates.Skipped, null, null, post.UpdatedAt, Note: destination.Error),
            _ => null,
        };
    }
}
