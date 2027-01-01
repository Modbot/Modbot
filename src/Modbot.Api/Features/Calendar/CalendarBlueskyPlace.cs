using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// The Bluesky line in an event's places. Bluesky posts are not place rows: each date is a
/// <see cref="Post"/> with one Bluesky destination, so the line is worked out from the post of the
/// event's next date, or, before the post exists, from the time it will go.
/// </summary>
internal static class CalendarBlueskyPlace
{
    /// <summary>
    /// The Bluesky line for the event's next date, or null when there is none to show: Bluesky is off on
    /// the event, the event is over or Bluesky is not set up (that one is the list of what is not set up).
    /// </summary>
    /// <param name="post">The Bluesky post made for the next date, with its destinations, or null when none was made yet.</param>
    /// <param name="ready">Bluesky is set up in Settings.</param>
    public static CalendarPlaceView? For(CalendarEvent calendarEvent, Post? post, bool ready)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (!calendarEvent.PublishToBluesky || calendarEvent.DeletedAt is not null)
            return null;

        var destination = post?.Destinations.FirstOrDefault(d => d.Network == PostNetworks.Bluesky);

        if (post is not null && destination is not null)
        {
            return destination.State switch
            {
                PostDestinationStates.Waiting or PostDestinationStates.Sending or PostDestinationStates.Checking =>
                    new CalendarPlaceView(
                        CalendarPlaces.Bluesky, CalendarPlaceStates.Waiting, null, null, post.UpdatedAt, SendAt: post.SendAt),
                PostDestinationStates.Posted =>
                    new CalendarPlaceView(
                        CalendarPlaces.Bluesky, CalendarPlaceStates.Published, null, null, post.UpdatedAt, Link: destination.Link),
                PostDestinationStates.Failed =>
                    new CalendarPlaceView(
                        CalendarPlaces.Bluesky, CalendarPlaceStates.Failed, destination.Error, destination.ErrorAt, post.UpdatedAt),
                _ => null,
            };
        }

        // No post yet: one is made once the date is due, so the line says when.
        if (!ready || !CalendarEventStates.IsLive(calendarEvent.State) || calendarEvent.OccurrenceStartsAt is null)
            return null;

        var sendAt = CalendarBlueskyText.SendAt(calendarEvent, CalendarRepeat.Current(calendarEvent));

        return new CalendarPlaceView(
            CalendarPlaces.Bluesky, CalendarPlaceStates.Waiting, null, null, calendarEvent.UpdatedAt, SendAt: sendAt);
    }
}
