using Modbot.Api.Features.Calendar;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The Bluesky line in an event's places: waiting until the time its post goes, published with the
/// post's address, or failed with Bluesky's error.
/// </summary>
public class CalendarBlueskyPlaceTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 20, 19, 0, 0, TimeSpan.Zero);

    private static CalendarEvent Event(int beforeMinutes = 1440) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Hangout",
        StartsAt = Start,
        EndsAt = Start.AddHours(2),
        TimeZone = "Europe/London",
        Repeat = CalendarRepeats.None,
        State = CalendarEventStates.Scheduled,
        OccurrenceStartsAt = Start,
        PublishToBluesky = true,
        BlueskyPostBeforeMinutes = beforeMinutes,
        UpdatedAt = Start.AddDays(-10),
    };

    private static Post PostWith(string state, string? link = null, string? error = null) => new()
    {
        Id = Guid.NewGuid(),
        Kind = PostKinds.EventDate,
        DateStartsAt = Start,
        SendAt = Start.AddDays(-1),
        UpdatedAt = Start.AddDays(-1),
        Destinations =
        [
            new PostDestination
            {
                Network = PostNetworks.Bluesky,
                State = state,
                Link = link,
                Error = error,
                ErrorAt = error is null ? null : Start.AddDays(-1),
            },
        ],
    };

    [Theory]
    [InlineData(60)]
    [InlineData(1440)]
    [InlineData(4320)]
    [InlineData(10080)]
    public void BeforeItsPostExistsItWaitsUntilTheStartEarlierByThePostItChoice(int minutes)
    {
        var line = CalendarBlueskyPlace.For(Event(minutes), null, ready: true);

        Assert.NotNull(line);
        Assert.Equal(CalendarPlaces.Bluesky, line.Place);
        Assert.Equal(CalendarPlaceStates.Waiting, line.State);
        Assert.Equal(Start - TimeSpan.FromMinutes(minutes), line.SendAt);
    }

    [Theory]
    [InlineData(PostDestinationStates.Waiting)]
    [InlineData(PostDestinationStates.Sending)]
    [InlineData(PostDestinationStates.Checking)]
    public void AMadePostThatHasNotGoneWaitsUntilItsSendTime(string state)
    {
        var post = PostWith(state);

        var line = CalendarBlueskyPlace.For(Event(), post, ready: true);

        Assert.NotNull(line);
        Assert.Equal(CalendarPlaceStates.Waiting, line.State);
        Assert.Equal(post.SendAt, line.SendAt);
    }

    [Fact]
    public void APostedPostIsPublishedWithItsAddress()
    {
        var line = CalendarBlueskyPlace.For(Event(), PostWith(PostDestinationStates.Posted, link: "https://bsky.app/profile/x/post/abc"), ready: true);

        Assert.NotNull(line);
        Assert.Equal(CalendarPlaceStates.Published, line.State);
        Assert.Equal("https://bsky.app/profile/x/post/abc", line.Link);
        Assert.Null(line.SendAt);
    }

    [Fact]
    public void AFailedPostShowsBlueskysError()
    {
        var line = CalendarBlueskyPlace.For(Event(), PostWith(PostDestinationStates.Failed, error: "Bluesky refused the post"), ready: true);

        Assert.NotNull(line);
        Assert.Equal(CalendarPlaceStates.Failed, line.State);
        Assert.Equal("Bluesky refused the post", line.Error);
        Assert.NotNull(line.ErrorAt);
    }

    [Theory]
    [InlineData(PostDestinationStates.Removed)]
    [InlineData(PostDestinationStates.Skipped)]
    public void ARemovedOrSkippedPostHasNoLine(string state) =>
        Assert.Null(CalendarBlueskyPlace.For(Event(), PostWith(state), ready: true));

    [Fact]
    public void WithBlueskyOffOrNotSetUpThereIsNoWaitingLine()
    {
        var off = Event();
        off.PublishToBluesky = false;

        Assert.Null(CalendarBlueskyPlace.For(off, null, ready: true));
        Assert.Null(CalendarBlueskyPlace.For(Event(), null, ready: false));
    }
}
