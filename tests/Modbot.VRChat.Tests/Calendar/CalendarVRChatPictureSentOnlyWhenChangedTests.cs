using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using Modbot.VRChat.Calendar;
using CalendarEvent = Modbot.Core.Data.Entities.CalendarEvent;

namespace Modbot.VRChat.Tests.Calendar;

/// <summary>
/// 2026-12-31: editing an event changes on VRChat's calendar only what changed. The picture is not sent
/// again unless it changed, one VRChat cannot find goes again without it, an account with no VRChat+
/// sends none, and a date that has started is not edited.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CalendarVRChatPictureSentOnlyWhenChangedTests(PostgresFixture fixture) : CalendarTestBase(fixture)
{
    private static readonly TimeSpan Settle = CalendarVRChatPublisher.SettleFor + TimeSpan.FromSeconds(1);

    private const string Refusal = "Couldn't find the image you wanted to use for your calendar entry.";

    private const string Picture = "file_5c3db95e-0000-4000-8000-000000000001";

    private const string OtherPicture = "file_other";

    private static bool HasImageId(object? sent)
    {
        using var body = JsonDocument.Parse(Assert.IsType<CalendarUpdateBody>(sent).ToJson());
        return body.RootElement.TryGetProperty("imageId", out _);
    }

    private async Task<string?> PictureOnVRChatAsync(Guid id)
    {
        await using var context = Database.NewContext();
        return (await context.CalendarEvents.AsNoTracking().SingleAsync(x => x.Id == id, Ct)).VRChatPictureId;
    }

    private async Task<CalendarEvent> PublishedWithPictureAsync()
    {
        var e = await AddEventAsync(TimeSpan.FromDays(2), x =>
        {
            x.PublishToVRChat = true;
            x.VRChatImageId = Picture;
        });

        Clock.Advance(Settle);
        Assert.Equal(CalendarPublishOutcome.Written, (await PublishAsync()).Outcome);
        Assert.Equal(Picture, Assert.Single(VRChat.Calendar.Creates).ImageId);

        return e;
    }

    [Fact]
    public async Task AnEditOfTheDescriptionAloneSendsNoPicture()
    {
        var e = await PublishedWithPictureAsync();

        await EditAsync(e.Id, x => x.Description = "Bring more snacks");
        Clock.Advance(Settle);
        Assert.Equal(CalendarPublishOutcome.Written, (await PublishAsync()).Outcome);

        var (id, sent) = Assert.Single(VRChat.Calendar.Updates);
        Assert.Equal("cal_1", id);
        Assert.False(HasImageId(sent));
    }

    [Fact]
    public async Task AChangedPictureIsSent()
    {
        var e = await PublishedWithPictureAsync();

        await EditAsync(e.Id, x => x.VRChatImageId = OtherPicture);
        Clock.Advance(Settle);
        Assert.Equal(CalendarPublishOutcome.Written, (await PublishAsync()).Outcome);

        var (_, sent) = Assert.Single(VRChat.Calendar.Updates);
        Assert.Equal(OtherPicture, Assert.IsType<CalendarUpdateBody>(sent).ImageId);
        Assert.Equal(OtherPicture, await PictureOnVRChatAsync(e.Id));
    }

    [Fact]
    public async Task APictureVRChatCannotFindGoesAgainWithoutItAndIsNotAFailure()
    {
        var e = await PublishedWithPictureAsync();

        await EditAsync(e.Id, x => x.VRChatImageId = OtherPicture);
        Clock.Advance(Settle);
        VRChat.Calendar.Refuse(HttpStatusCode.NotFound, Refusal);

        Assert.Equal(CalendarPublishOutcome.Written, (await PublishAsync()).Outcome);

        var place = await PlaceAsync(e.Id, CalendarPlaces.VRChat);
        Assert.Equal(CalendarPlaceStates.Published, place?.State);
        Assert.Equal(CalendarVRChatRequests.PictureNotFoundNote, place?.Error);

        var (_, sent) = Assert.Single(VRChat.Calendar.Updates);
        Assert.False(HasImageId(sent));
        Assert.Equal(e.VRChatImageId, await PictureOnVRChatAsync(e.Id));
    }

    [Fact]
    public async Task AnEditAfterTheStartIsNotSentAndIsNoFailure()
    {
        var e = await AddEventAsync(TimeSpan.FromDays(2), x => x.PublishToVRChat = true);
        Clock.Advance(Settle);
        Assert.Equal(CalendarPublishOutcome.Written, (await PublishAsync()).Outcome);

        // The event is on now: it started, and has not ended.
        Clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromMinutes(30));
        await EditAsync(e.Id, x => x.Title = "Movie night, new title");
        Clock.Advance(Settle);

        Assert.NotEqual(CalendarPublishOutcome.Failed, (await PublishAsync()).Outcome);

        Assert.Empty(VRChat.Calendar.Updates);

        var place = await PlaceAsync(e.Id, CalendarPlaces.VRChat);
        Assert.Equal(CalendarPlaceStates.Published, place?.State);
        Assert.Equal(CalendarVRChatRequests.StartedNote, place?.Error);

        // Not written again on every pass.
        Assert.Equal(CalendarPublishOutcome.NothingToDo, (await PublishAsync()).Outcome);
        Assert.Empty(VRChat.Calendar.Updates);
    }

    [Fact]
    public void AnAccountWithNoVRChatPlusSendsNoPicture()
    {
        var e = new CalendarEvent { Id = Guid.CreateVersion7(), Title = "Movie night", VRChatImageId = Picture };

        Assert.Null(CalendarVRChatRequests.ImageIdToSend(e, false));
        Assert.Null(CalendarVRChatRequests.Create(e, canUsePicture: false).ImageId);
        Assert.False(HasImageId(CalendarVRChatRequests.Update(e, canUsePicture: false)));
    }
}
