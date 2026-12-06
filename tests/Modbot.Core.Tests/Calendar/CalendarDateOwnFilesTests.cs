using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.Core.Tests.Data;
using Modbot.TestSupport;

namespace Modbot.Core.Tests.Calendar;

/// <summary>
/// The kept files a date of a repeating event points at in its own values are in use, so the sweeps and
/// drops leave them alone. The database is shared, so each test looks for its own ids.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CalendarDateOwnFilesTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Evening = new(2026, 10, 17, 21, 0, 0, TimeSpan.Zero);

    private async Task SaveAsync(CalendarDateOwnValues own, DateTimeOffset? deletedAt = null)
    {
        var e = CalendarRepeatTests.Event(Evening, TimeSpan.FromHours(2), CalendarRepeats.Weekly);
        e.Id = Guid.CreateVersion7();
        e.DeletedAt = deletedAt;
        e.CreatedAt = Evening;
        e.UpdatedAt = Evening;
        e.DateChanges.Add(new CalendarDateChange
        {
            Id = Guid.CreateVersion7(),
            EventId = e.Id,
            PlannedStartsAt = Evening.AddDays(7),
            OwnValues = own,
            CreatedAt = Evening,
            UpdatedAt = Evening,
        });

        await using var context = db.NewContext();
        context.CalendarEvents.Add(e);
        await context.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ADatesOwnCoverPicturesAndVideoAreInUse()
    {
        var cover = Guid.CreateVersion7();
        var picture = Guid.CreateVersion7();
        var video = Guid.CreateVersion7();
        await SaveAsync(new CalendarDateOwnValues
        {
            CoverPictureId = new(cover),
            BlueskyPictures = new([new BlueskyPostPicture(picture, "alt")]),
            BlueskyVideo = new(new BlueskyPostVideo(video, null, "")),
        });

        await using var context = db.NewContext();

        var files = await CalendarDateOwnFiles.ReadAsync(context, Ct);

        Assert.Contains(cover, files.Covers);
        Assert.Contains(picture, files.Pictures);
        Assert.Contains(video, files.Videos);
        Assert.Contains(picture, await CalendarBlueskyPicturesInUse.ReadAsync(context, Ct));
        Assert.Contains(video, await CalendarBlueskyVideosInUse.ReadAsync(context, Ct));
    }

    [Fact]
    public async Task TheFilesOfADeletedEventsDatesAreNotInUse()
    {
        var cover = Guid.CreateVersion7();
        await SaveAsync(new CalendarDateOwnValues { CoverPictureId = new(cover) }, deletedAt: Evening);

        await using var context = db.NewContext();

        Assert.DoesNotContain(cover, (await CalendarDateOwnFiles.ReadAsync(context, Ct)).Covers);
    }

    [Fact]
    public async Task OwnValuesComeBackAsTheyWereSaved()
    {
        var cover = Guid.CreateVersion7();
        await SaveAsync(new CalendarDateOwnValues { CoverPictureId = new(cover), MentionRoleId = new(null) });

        await using var context = db.NewContext();

        var own = context.CalendarDateChanges
            .AsEnumerable()
            .Select(c => c.OwnValues)
            .First(o => o?.OwnCover == cover);

        Assert.NotNull(own?.MentionRoleId);
        Assert.Null(own.MentionRoleId.Value);
    }
}
