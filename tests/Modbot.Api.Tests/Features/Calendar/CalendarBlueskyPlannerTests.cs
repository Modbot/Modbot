using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Calendar;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.Core.Posts;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The pass that keeps an event's Bluesky posts in line with the event (calendar design, Bluesky
/// step): one post for each date made when its time comes, an event made inside its lead time posted
/// at once, a changed event rewritten or deleted and posted again, and a cancelled one taken down.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class CalendarBlueskyPlannerTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 10, 14, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeBlueskyPosts _bluesky = new();

    /// <summary>Stands in for Bluesky's delete: records what was asked and answers as told.</summary>
    private sealed class FakeBlueskyPosts : IBlueskyPostActions
    {
        public List<(string Did, string Key)> Deletes { get; } = [];

        /// <summary>The keys deleted with their reply and quote settings.</summary>
        public List<string> WithGates { get; } = [];

        public PostSiteOutcome Answer { get; set; } = PostSiteOutcome.Ok;

        public Task<PostSiteOutcome> DeleteAsync(string did, string recordKey, bool withGates = false, CancellationToken ct = default)
        {
            Deletes.Add((did, recordKey));
            if (withGates)
                WithGates.Add(recordKey);
            return Task.FromResult(Answer);
        }
    }

    /// <summary>A checked Bluesky account with Posting on, and no events or posts.</summary>
    private async Task SetUpAsync(Action<Modbot.Core.Data.Entities.Settings>? change = null)
    {
        await using var context = db.NewContext();
        await context.Posts.ExecuteDeleteAsync(Ct);
        await context.CalendarDateChanges.ExecuteDeleteAsync(Ct);
        await context.CalendarEventPlaces.ExecuteDeleteAsync(Ct);
        await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

        var settings = await context.GetSettingsAsync(Ct);
        settings.PostsPaused = false;
        settings.BlueskyHandle = FakeBluesky.Handle;
        settings.BlueskyDid = FakeBluesky.Did;
        settings.BlueskyServer = FakeBluesky.Server;
        settings.BlueskyAppPasswordEncrypted = "sealed";
        settings.BlueskyCheckedAt = DateTimeOffset.UnixEpoch;
        settings.BlueskyProblem = null;
        settings.BlueskySignInRefused = false;
        settings.BlueskyStoppedUntil = null;
        settings.BlueskyPostingOn = true;
        change?.Invoke(settings);

        await context.SaveChangesAsync(Ct);
    }

    private async Task<CalendarBlueskyPass> PassAsync()
    {
        await using var context = db.NewContext();
        return await new CalendarBlueskyPlanner(
                context,
                _clock,
                new FactWriter(context, _clock),
                new EventPartitionMaintainer(context, _clock),
                _bluesky)
            .RunOnceAsync(Ct);
    }

    /// <summary>An event with Bluesky on that starts <paramref name="startsIn"/> from now, last saved five minutes ago.</summary>
    private async Task<CalendarEvent> AddEventAsync(TimeSpan startsIn, Action<CalendarEvent>? shape = null)
    {
        var now = _clock.UtcNow;
        var e = new CalendarEvent
        {
            Id = Guid.CreateVersion7(),
            Title = "Movie night",
            Description = "Bring snacks",
            StartsAt = now + startsIn,
            EndsAt = now + startsIn + TimeSpan.FromHours(2),
            TimeZone = "Europe/London",
            Visibility = "public",
            PublishToBluesky = true,
            BlueskyPostBeforeMinutes = 1440,

            // These tests are about the reminder; the announcement has its own.
            BlueskyAnnounce = false,
            State = CalendarEventStates.Scheduled,
            CreatedAt = now.AddMinutes(-5),
            UpdatedAt = now.AddMinutes(-5),
        };

        shape?.Invoke(e);

        await using var context = db.NewContext();
        context.CalendarEvents.Add(e);
        await context.SaveChangesAsync(Ct);
        return e;
    }

    /// <summary>An event with Bluesky and the announcement on, a reminder an hour before, and the same shape as the others.</summary>
    private Task<CalendarEvent> AddAnnouncedEventAsync(TimeSpan startsIn, Action<CalendarEvent>? shape = null) =>
        AddEventAsync(startsIn, e =>
        {
            e.BlueskyAnnounce = true;
            e.BlueskyPostBeforeMinutes = 60;
            shape?.Invoke(e);
        });

    /// <summary>Cancels the one date of an event that starts at <paramref name="plannedStartsAt"/>.</summary>
    private async Task CancelDateAsync(Guid eventId, DateTimeOffset plannedStartsAt)
    {
        await using var context = db.NewContext();
        context.CalendarDateChanges.Add(new CalendarDateChange
        {
            Id = Guid.CreateVersion7(),
            EventId = eventId,
            PlannedStartsAt = plannedStartsAt,
            Cancelled = true,
            CreatedAt = _clock.UtcNow.AddMinutes(-5),
            UpdatedAt = _clock.UtcNow.AddMinutes(-5),
        });

        await context.SaveChangesAsync(Ct);
    }

    private async Task EditAsync(Guid id, Action<CalendarEvent> change)
    {
        await using var context = db.NewContext();
        var e = await context.CalendarEvents.SingleAsync(x => x.Id == id, Ct);
        change(e);
        e.Version++;
        e.UpdatedAt = _clock.UtcNow.AddMinutes(-5);
        await context.SaveChangesAsync(Ct);
    }

    private async Task<List<Post>> PostsAsync(Guid eventId)
    {
        await using var context = db.NewContext();
        return await context.Posts.AsNoTracking().Include(p => p.Destinations)
            .Where(p => p.EventId == eventId)
            .OrderBy(p => p.DateStartsAt)
            .ToListAsync(Ct);
    }

    private async Task PostedAsync(Post post, string key = "3l4pqjzzyde2a")
    {
        await using var context = db.NewContext();
        var destination = await context.PostDestinations.SingleAsync(d => d.PostId == post.Id, Ct);
        destination.State = PostDestinationStates.Posted;
        destination.ClientKey = key;
        destination.PostedAt = _clock.UtcNow;
        await context.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ADateIsNotPostedBeforeItsPostTime()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromDays(3));

        var pass = await PassAsync();

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), pass);
        Assert.Empty(await PostsAsync(e.Id));
    }

    [Fact]
    public async Task ADateIsPostedOnceItsPostTimeComes_AndOnlyOnce()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromDays(3));

        _clock.Advance(TimeSpan.FromDays(2).Add(TimeSpan.FromMinutes(1)));

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(0, (await PassAsync()).Made);

        var post = Assert.Single(await PostsAsync(e.Id));
        var destination = Assert.Single(post.Destinations);
        Assert.Equal(PostKinds.EventDate, post.Kind);
        Assert.Equal(PostStatuses.Scheduled, post.Status);
        Assert.Equal(e.StartsAt, post.DateStartsAt);
        Assert.Equal(e.StartsAt.AddDays(-1), post.SendAt);
        Assert.Equal(PostNetworks.Bluesky, destination.Network);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.Equal(FakeBluesky.Did, destination.Target);
        Assert.Contains("Movie night", post.Text, StringComparison.Ordinal);
    }

    private async Task<Guid> AddPictureAsync()
    {
        var id = Guid.CreateVersion7();
        await using var context = db.NewContext();
        context.CalendarCoverPictures.Add(new CalendarCoverPicture { Id = id, Bytes = [1, 2, 3], ContentType = "image/png", CreatedAt = _clock.UtcNow });
        await context.SaveChangesAsync(Ct);
        return id;
    }

    [Fact]
    public async Task AnEventsListOfPicturesGoesWithThePost_FirstPictureFirst_BlankAltTextTheTitle()
    {
        await SetUpAsync();
        var first = await AddPictureAsync();
        var second = await AddPictureAsync();
        var e = await AddEventAsync(
            TimeSpan.FromHours(3),
            x => x.BlueskyPictures = [new BlueskyPostPicture(second, "The cabin"), new BlueskyPostPicture(first, " ")]);

        await PassAsync();

        var destination = Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations);
        var options = PostTexts.BlueskyOptionsOf(destination);
        Assert.Equal(second, options.PictureId);
        Assert.Equal(second, destination.SitePictureId);
        Assert.Equal([second, first], options.Pictures!.Select(p => p.PictureId));
        Assert.Equal(["The cabin", "Movie night"], options.Pictures!.Select(p => p.Alt));
    }

    [Fact]
    public async Task AnEventWithNoListOfPicturesGoesWithTheCoverAlone_AndKeepsTheFingerprintFromBefore()
    {
        await SetUpAsync();
        var cover = await AddPictureAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.CoverPictureId = cover);

        await PassAsync();

        var destination = Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations);
        var options = PostTexts.BlueskyOptionsOf(destination);
        Assert.Equal(cover, options.PictureId);
        Assert.Null(options.Pictures);
        Assert.Equal(CalendarBlueskyText.Fingerprint(destination.TextOverride!, cover), options.Fingerprint);
    }

    [Fact]
    public async Task ChangingAPicturesAltTextRewritesThePostThatWentOut()
    {
        await SetUpAsync();
        var picture = await AddPictureAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.BlueskyPictures = [new BlueskyPostPicture(picture, "Before")]);
        await PassAsync();
        var post = Assert.Single(await PostsAsync(e.Id));
        await PostedAsync(post, "oldkey");

        await EditAsync(e.Id, x => x.BlueskyPictures = [new BlueskyPostPicture(picture, "After")]);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal([(FakeBluesky.Did, "oldkey")], _bluesky.Deletes);
    }

    [Fact]
    public async Task AnEventWithNoReplyQuoteOrLanguageChoiceKeepsTheFingerprintFromBefore_AndHasNoGates()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));

        await PassAsync();

        var destination = Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations);
        var options = PostTexts.BlueskyOptionsOf(destination);
        Assert.Equal(CalendarBlueskyText.Fingerprint(destination.TextOverride!, null), options.Fingerprint);
        Assert.False(options.HasGates);
        Assert.Null(options.WhoCanReply);
        Assert.False(options.QuotesOff);
        Assert.Null(options.Languages);
    }

    [Fact]
    public async Task TheChoicesGoIntoThePostsOptions_InTheFormsOrder()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x =>
        {
            x.BlueskyWhoCanReply = ["mentioned", "followers"];
            x.BlueskyQuotesOff = true;
            x.BlueskyLanguages = ["en", " de ", "EN"];
        });

        await PassAsync();

        var options = PostTexts.BlueskyOptionsOf(Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations));
        Assert.Equal(["followers", "mentioned"], options.WhoCanReply);
        Assert.True(options.QuotesOff);
        Assert.Equal(["en", "de"], options.Languages);
        Assert.True(options.HasGates);
    }

    [Theory]
    [InlineData("reply")]
    [InlineData("quote")]
    [InlineData("language")]
    public async Task ChangingWhoCanReplyQuotesOrLanguagesRewritesThePostThatWentOut_AndTakesItsGatesDown(string change)
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.BlueskyWhoCanReply = ["nobody"]);
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "oldkey");

        await EditAsync(e.Id, x =>
        {
            if (change == "reply")
                x.BlueskyWhoCanReply = ["followers"];
            else if (change == "quote")
                x.BlueskyQuotesOff = true;
            else
                x.BlueskyLanguages = ["en"];
        });
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal([(FakeBluesky.Did, "oldkey")], _bluesky.Deletes);

        // The old post had a reply setting, so its threadgate goes with it.
        Assert.Equal(["oldkey"], _bluesky.WithGates);
    }

    [Fact]
    public async Task APostWithNoGatesIsDeletedWithoutAskingForThem()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "oldkey");

        await EditAsync(e.Id, x => x.BlueskyLanguages = ["en"]);
        await PassAsync();

        Assert.Equal([(FakeBluesky.Did, "oldkey")], _bluesky.Deletes);
        Assert.Empty(_bluesky.WithGates);
    }

    [Fact]
    public async Task AnEventMadeInsideItsLeadTimeIsPostedRightAway_WithTheSendTimeSetToNow()
    {
        await SetUpAsync();

        // Starts in three hours, and "one day before" went by long ago.
        var e = await AddEventAsync(TimeSpan.FromHours(3));

        var pass = await PassAsync();

        Assert.Equal(1, pass.Made);
        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(_clock.UtcNow, post.SendAt);
        Assert.Equal(PostDestinationStates.Waiting, post.Destinations.Single().State);
    }

    [Fact]
    public async Task ALatePostIsNotRewrittenOnEveryPass()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));

        await PassAsync();
        var first = Assert.Single(await PostsAsync(e.Id));

        _clock.Advance(TimeSpan.FromMinutes(10));
        var second = await PassAsync();

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), second);
        var after = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(first.SendAt, after.SendAt);
        Assert.Equal(first.Version, after.Version);
    }

    [Fact]
    public async Task ADateThatHasStartedGetsNoPost()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromMinutes(-30));

        var pass = await PassAsync();

        Assert.Equal(0, pass.Made);
        Assert.Empty(await PostsAsync(e.Id));
    }

    [Fact]
    public async Task AnEventSavedInTheLastThirtySecondsWaits()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.UpdatedAt = _clock.UtcNow.AddSeconds(-10));

        Assert.Equal(0, (await PassAsync()).Made);

        _clock.Advance(TimeSpan.FromSeconds(25));

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Single(await PostsAsync(e.Id));
    }

    [Fact]
    public async Task ARepeatingEventGetsOnePostForEachDateAsItsTimeComes()
    {
        await SetUpAsync();

        // Daily, the first date in three hours: its post is due at once, the next date's three hours from now.
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.Repeat = CalendarRepeats.Daily);

        await PassAsync();
        var first = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(e.StartsAt, first.DateStartsAt);

        _clock.Advance(TimeSpan.FromHours(4));
        await PassAsync();
        await PassAsync();

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(e.StartsAt.AddDays(1), posts[1].DateStartsAt);
        Assert.Equal(e.StartsAt, posts[1].SendAt);
    }

    [Fact]
    public async Task AWaitingPostIsRewrittenWhenTheEventChanges()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        var before = Assert.Single(await PostsAsync(e.Id));

        await EditAsync(e.Id, x => x.Title = "Movie night, new film");
        var pass = await PassAsync();

        Assert.Equal(1, pass.Changed);
        var after = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(before.Id, after.Id);
        Assert.Contains("new film", after.Text, StringComparison.Ordinal);
        Assert.Equal(PostDestinationStates.Waiting, after.Destinations.Single().State);
        Assert.Empty(_bluesky.Deletes);
    }

    [Fact]
    public async Task APostedPostIsDeletedAndMadeAgainWhenTheEventChanges()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "oldkey");

        await EditAsync(e.Id, x => x.Description = "Different words");
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal([(FakeBluesky.Did, "oldkey")], _bluesky.Deletes);

        var destination = Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.Null(destination.ClientKey);
    }

    [Fact]
    public async Task APostedPostWhoseEventHasNotChangedIsLeftAlone()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)));

        var pass = await PassAsync();

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), pass);
        Assert.Empty(_bluesky.Deletes);
    }

    [Fact]
    public async Task ACancelledEventWithTheAnnouncementOffTakesItsPostedReminderDown_AndPostsOneCancelled()
    {
        // A cancel is always said, even when only a reminder went out (user, 2026-12-31).
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "gonekey");

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(1, pass.Made);
        Assert.Equal([(FakeBluesky.Did, "gonekey")], _bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(PostDestinationStates.Removed, Of(posts, PostKinds.EventDate).Destinations.Single().State);
        var cancelled = Of(posts, PostKinds.Cancelled);
        Assert.Equal(e.StartsAt, cancelled.DateStartsAt);
        Assert.StartsWith("Cancelled\nMovie night\n", cancelled.Text, StringComparison.Ordinal);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Equal(2, (await PostsAsync(e.Id)).Count);
    }

    [Fact]
    public async Task TurningTheAnnouncementOffIsNotACancel_SoItPostsNothing()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        await EditAsync(e.Id, x => x.BlueskyAnnounce = false);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(0, pass.Made);
        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostKinds.Announced, post.Kind);
    }

    [Fact]
    public async Task ACancelledEventSkipsAPostThatWasNotSentYet()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        await PassAsync();

        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostDestinationStates.Skipped, post.Destinations.Single().State);
        Assert.Equal(PostStatuses.Cancelled, post.Status);
        Assert.Empty(_bluesky.Deletes);

        // Nothing went out, so there is nothing to say: no Cancelled post.
        Assert.DoesNotContain(await PostsAsync(e.Id), p => p.Kind == PostKinds.Cancelled);
    }

    [Fact]
    public async Task TurningBlueskyOffOnTheEventTakesItsPostDown()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "offkey");

        await EditAsync(e.Id, x => x.PublishToBluesky = false);
        await PassAsync();

        Assert.Equal([(FakeBluesky.Did, "offkey")], _bluesky.Deletes);
    }

    [Fact]
    public async Task ADeleteBlueskyRefusesStopsTheOthersInTheSamePass()
    {
        await SetUpAsync();
        var first = await AddEventAsync(TimeSpan.FromHours(3));
        var second = await AddEventAsync(TimeSpan.FromHours(4));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(first.Id)), "key-one");
        await PostedAsync(Assert.Single(await PostsAsync(second.Id)), "key-two");

        await EditAsync(first.Id, x => x.State = CalendarEventStates.Cancelled);
        await EditAsync(second.Id, x => x.State = CalendarEventStates.Cancelled);
        _bluesky.Answer = PostSiteOutcome.Failed("Bluesky is busy.");

        var pass = await PassAsync();

        Assert.Single(_bluesky.Deletes);
        Assert.Equal(1, pass.Deleted);
    }

    [Fact]
    public async Task NothingHappensWhileThePostingSwitchIsOff()
    {
        await SetUpAsync(s => s.BlueskyPostingOn = false);
        var e = await AddEventAsync(TimeSpan.FromHours(3));

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));
    }

    [Fact]
    public async Task NothingHappensWhileAllPostingIsPaused()
    {
        await SetUpAsync(s => s.PostsPaused = true);
        var e = await AddEventAsync(TimeSpan.FromHours(3));

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));
    }

    [Fact]
    public async Task AnEventWithBlueskyOffGetsNoPost()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3), x => x.PublishToBluesky = false);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));
    }

    // ── The reminder's lead line ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1440, 180, "Reminder")]
    [InlineData(60, 30, "Starting soon")]
    [InlineData(0, 1, "Starting now")]
    public async Task AReminderStartsWithTheLeadItsChoiceGives(int before, int startsInMinutes, string lead)
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromMinutes(startsInMinutes), x => x.BlueskyPostBeforeMinutes = before);

        Assert.Equal(1, (await PassAsync()).Made);

        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostKinds.EventDate, post.Kind);
        Assert.StartsWith(lead + "\nMovie night", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReminderIsKnownByItsWordsWithoutTheLead_SoOneAlreadyPostedIsNotRepostedForIt()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();

        var post = Assert.Single(await PostsAsync(e.Id));
        var withoutLead = post.Text![(post.Text.IndexOf('\n', StringComparison.Ordinal) + 1)..];

        Assert.StartsWith("Reminder\n", post.Text, StringComparison.Ordinal);
        Assert.Equal(
            CalendarBlueskyText.Fingerprint(withoutLead, null),
            PostTexts.BlueskyOptionsOf(post.Destinations.Single()).Fingerprint);
    }

    // ── The announcement ─────────────────────────────────────────────────────────────────

    private static Post Of(IEnumerable<Post> posts, string kind) => posts.Single(p => p.Kind == kind);

    [Fact]
    public async Task AnEventGoingLiveIsAnnouncedAtOnce_AndOnlyOnce()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));

        Assert.Equal(1, (await PassAsync()).Made);

        // Another pass, as after a restart: the planner holds nothing between passes.
        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());

        var post = Assert.Single(await PostsAsync(e.Id));
        var destination = Assert.Single(post.Destinations);
        Assert.Equal(PostKinds.Announced, post.Kind);
        Assert.Equal(PostStatuses.Scheduled, post.Status);
        Assert.Equal(e.StartsAt, post.DateStartsAt);
        Assert.Equal(_clock.UtcNow, post.SendAt);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.StartsWith("Coming soon\nMovie night", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADraftIsAnnouncedOnceItIsPublished()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.State = CalendarEventStates.Draft);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Scheduled);

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(PostKinds.Announced, Assert.Single(await PostsAsync(e.Id)).Kind);
    }

    [Fact]
    public async Task AnEventIsAnnouncedOnceBlueskyIsSwitchedOnForIt()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.PublishToBluesky = false);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());

        await EditAsync(e.Id, x => x.PublishToBluesky = true);

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(PostKinds.Announced, Assert.Single(await PostsAsync(e.Id)).Kind);
    }

    [Fact]
    public async Task AnAnnouncementAndTheReminderAreTwoPostsForTheSameDate()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();

        // The reminder's time comes: an hour before the start.
        _clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await PassAsync()).Made);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(e.StartsAt, Of(posts, PostKinds.Announced).DateStartsAt);
        Assert.Equal(e.StartsAt, Of(posts, PostKinds.EventDate).DateStartsAt);
        Assert.Equal(e.StartsAt.AddHours(-1), Of(posts, PostKinds.EventDate).SendAt);
        Assert.StartsWith("Starting soon\n", Of(posts, PostKinds.EventDate).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEventWithNoAnnouncementGetsOnlyItsReminder()
    {
        // An event from before the announcement existed keeps its one post and gets no surprise.
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromDays(2), x => x.BlueskyPostBeforeMinutes = 60);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));

        _clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await PassAsync()).Made);

        Assert.Equal(PostKinds.EventDate, Assert.Single(await PostsAsync(e.Id)).Kind);
    }

    [Fact]
    public async Task AnAnnouncementForADateTooCloseToItsReminderIsKeptSkipped_AndNotMadeAgain()
    {
        await SetUpAsync();

        // Starts in two hours; the reminder goes in one: inside the three-hour gap.
        var e = await AddAnnouncedEventAsync(TimeSpan.FromHours(2));

        var first = await PassAsync();

        Assert.Equal(0, first.Made);
        var post = Assert.Single(await PostsAsync(e.Id));
        var destination = Assert.Single(post.Destinations);
        Assert.Equal(PostKinds.Announced, post.Kind);
        Assert.Equal(PostDestinationStates.Skipped, destination.State);
        Assert.Equal(CalendarBlueskyPlanner.TooCloseError, destination.Error);
        Assert.Equal(PostStatuses.Cancelled, post.Status);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());

        // The reminder goes alone when its time comes.
        _clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(1, (await PassAsync()).Made);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(PostDestinationStates.Skipped, Of(posts, PostKinds.Announced).Destinations.Single().State);
        Assert.Equal(PostDestinationStates.Waiting, Of(posts, PostKinds.EventDate).Destinations.Single().State);
    }

    [Fact]
    public async Task ASkippedAnnouncementComesBackWhenItsDateIsFarEnoughAwayAgain()
    {
        await SetUpAsync();

        // Starts in three and a half hours, the reminder an hour before it: two and a half hours away.
        var e = await AddAnnouncedEventAsync(TimeSpan.FromMinutes(210));
        await PassAsync();
        Assert.Equal(PostDestinationStates.Skipped, Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations).State);

        // The reminder moves to the start: its time is now the date's own, three and a half hours off.
        await EditAsync(e.Id, x => x.BlueskyPostBeforeMinutes = 0);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Changed);
        var post = Assert.Single(await PostsAsync(e.Id));
        var destination = Assert.Single(post.Destinations);
        Assert.Equal(PostStatuses.Scheduled, post.Status);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.Null(destination.Error);
    }

    [Fact]
    public async Task APostedAnnouncementStaysUpWhenItsDateGetsClose_AndTheReminderGoesBesideIt()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        _clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        var pass = await PassAsync();

        Assert.Equal(1, pass.Made);
        Assert.Equal(0, pass.Deleted);
        Assert.Empty(_bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(PostDestinationStates.Posted, Of(posts, PostKinds.Announced).Destinations.Single().State);
        Assert.Equal(PostDestinationStates.Waiting, Of(posts, PostKinds.EventDate).Destinations.Single().State);
    }

    [Fact]
    public async Task ARepeatingEventAnnouncesEachDateOnceTheOneBeforeItHasEnded()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.Repeat = CalendarRepeats.Daily);

        // Made: the first date only, though a date a day later is in the series too.
        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Equal(e.StartsAt, Assert.Single(await PostsAsync(e.Id)).DateStartsAt);

        // The first date is running (it lasts two hours): the next one waits.
        _clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromHours(1));
        Assert.Equal(0, (await PassAsync()).Made);
        Assert.Single(await PostsAsync(e.Id));

        // It has ended: the next date is announced, once.
        _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(0, (await PassAsync()).Made);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.All(posts, p => Assert.Equal(PostKinds.Announced, p.Kind));
        Assert.Equal(e.StartsAt.AddDays(1), posts[1].DateStartsAt);
    }

    // ── Edits after posting ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task AWordEditDeletesAPostedAnnouncementAndPostsItAgain()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        var before = Assert.Single(await PostsAsync(e.Id));
        await PostedAsync(before, "annkey");

        await EditAsync(e.Id, x => x.Description = "Different words");
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal([(FakeBluesky.Did, "annkey")], _bluesky.Deletes);

        var after = Assert.Single(await PostsAsync(e.Id));
        var destination = Assert.Single(after.Destinations);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(PostKinds.Announced, after.Kind);
        Assert.Equal(PostDestinationStates.Waiting, destination.State);
        Assert.Null(destination.ClientKey);
        Assert.Contains("Different words", after.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWordEditRewritesAnAnnouncementThatWasNotSentYet()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();

        await EditAsync(e.Id, x => x.Title = "Movie night, new film");
        var pass = await PassAsync();

        Assert.Equal(1, pass.Changed);
        Assert.Equal(0, pass.Deleted);
        Assert.Empty(_bluesky.Deletes);
        Assert.Contains("new film", Assert.Single(await PostsAsync(e.Id)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWordEditDeletesBothPostedPostsOfADate()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Of(await PostsAsync(e.Id), PostKinds.Announced), "annkey");
        _clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        await PassAsync();
        await PostedAsync(Of(await PostsAsync(e.Id), PostKinds.EventDate), "remkey");

        await EditAsync(e.Id, x => x.Description = "Different words");
        var pass = await PassAsync();

        Assert.Equal(2, pass.Deleted);
        Assert.Equal(["annkey", "remkey"], _bluesky.Deletes.Select(d => d.Key).Order());

        var posts = await PostsAsync(e.Id);
        Assert.All(posts, p => Assert.Contains("Different words", p.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMovedTimeDeletesThePostedAnnouncementAndAnnouncesTheNewTime()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        var moved = e.StartsAt.AddDays(1);
        await EditAsync(e.Id, x =>
        {
            x.StartsAt = moved;
            x.EndsAt = moved.AddHours(2);
        });
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(1, pass.Made);
        Assert.Equal([(FakeBluesky.Did, "annkey")], _bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(e.StartsAt, posts[0].DateStartsAt);
        Assert.Equal(PostDestinationStates.Removed, posts[0].Destinations.Single().State);
        Assert.Equal(moved, posts[1].DateStartsAt);
        Assert.Equal(PostKinds.Announced, posts[1].Kind);
        Assert.Equal(PostDestinationStates.Waiting, posts[1].Destinations.Single().State);
    }

    [Fact]
    public async Task AMovedTimeDeletesThePostedReminderAndPostsForTheNewTime()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(3));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "remkey");

        var moved = e.StartsAt.AddHours(1);
        await EditAsync(e.Id, x =>
        {
            x.StartsAt = moved;
            x.EndsAt = moved.AddHours(2);
        });
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(1, pass.Made);
        Assert.Equal([(FakeBluesky.Did, "remkey")], _bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(PostDestinationStates.Removed, posts[0].Destinations.Single().State);
        Assert.Equal(moved, posts[1].DateStartsAt);
        Assert.Equal(PostDestinationStates.Waiting, posts[1].Destinations.Single().State);
    }

    // ── Cancel and delete ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACancelledEventTakesItsPostedAnnouncementDown_AndPostsCancelled()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(1, pass.Made);
        Assert.Equal([(FakeBluesky.Did, "annkey")], _bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        Assert.Equal(2, posts.Count);
        Assert.Equal(PostDestinationStates.Removed, Of(posts, PostKinds.Announced).Destinations.Single().State);

        var cancelled = Of(posts, PostKinds.Cancelled);
        Assert.Equal(e.StartsAt, cancelled.DateStartsAt);
        Assert.Equal(PostStatuses.Scheduled, cancelled.Status);
        Assert.Equal(_clock.UtcNow, cancelled.SendAt);
        Assert.Equal(PostDestinationStates.Waiting, cancelled.Destinations.Single().State);
        Assert.StartsWith("Cancelled\nMovie night\n", cancelled.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Bring snacks", cancelled.Text, StringComparison.Ordinal);

        // Once: a further pass, as after a restart, makes no second one.
        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Equal(2, (await PostsAsync(e.Id)).Count);
    }

    [Fact]
    public async Task ACancelledEventTakesBothPostedPostsDown_AndPostsOneCancelled()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Of(await PostsAsync(e.Id), PostKinds.Announced), "annkey");
        _clock.Advance(TimeSpan.FromDays(2) - TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        await PassAsync();
        await PostedAsync(Of(await PostsAsync(e.Id), PostKinds.EventDate), "remkey");

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        var pass = await PassAsync();

        Assert.Equal(2, pass.Deleted);
        Assert.Equal(1, pass.Made);
        Assert.Equal(["annkey", "remkey"], _bluesky.Deletes.Select(d => d.Key).Order());

        var posts = await PostsAsync(e.Id);
        Assert.Equal(3, posts.Count);
        Assert.Equal(1, posts.Count(p => p.Kind == PostKinds.Cancelled));
    }

    [Fact]
    public async Task ACancelledEventSkipsAnAnnouncementThatWasNotSentYet_AndSaysNothing()
    {
        // Nothing went out, so there is nothing to take back and nothing to say.
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        await PassAsync();

        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostKinds.Announced, post.Kind);
        Assert.Equal(PostDestinationStates.Skipped, post.Destinations.Single().State);
        Assert.Equal(PostStatuses.Cancelled, post.Status);
        Assert.Empty(_bluesky.Deletes);
    }

    [Fact]
    public async Task ACancelledDateOfASeriesIsTakenDownAndSaidOnce_AndTheNextDateIsAnnounced()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.Repeat = CalendarRepeats.Daily);
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        await CancelDateAsync(e.Id, e.StartsAt);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal([(FakeBluesky.Did, "annkey")], _bluesky.Deletes);

        var posts = await PostsAsync(e.Id);
        var cancelled = Assert.Single(posts, p => p.Kind == PostKinds.Cancelled);
        Assert.Equal(e.StartsAt, cancelled.DateStartsAt);
        Assert.StartsWith("Cancelled\nMovie night\n", cancelled.Text, StringComparison.Ordinal);

        var next = Assert.Single(posts, p => p.Kind == PostKinds.Announced && p.DateStartsAt == e.StartsAt.AddDays(1));
        Assert.Equal(PostDestinationStates.Waiting, next.Destinations.Single().State);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("bluesky off")]
    public async Task ADeletedEventOrOneWithBlueskyOffTakesItsPostDown_AndSaysNothing(string change)
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        await EditAsync(e.Id, x =>
        {
            switch (change)
            {
                case "deleted":
                    x.DeletedAt = _clock.UtcNow;
                    break;
                default:
                    x.PublishToBluesky = false;
                    x.State = CalendarEventStates.Cancelled;
                    break;
            }
        });
        var pass = await PassAsync();

        Assert.Equal(1, pass.Deleted);
        Assert.Equal(0, pass.Made);
        Assert.Equal([(FakeBluesky.Did, "annkey")], _bluesky.Deletes);

        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostDestinationStates.Removed, post.Destinations.Single().State);
    }

    // ── A reminder at the start ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AReminderAtTheStartIsMadeJustBeforeItsTime_AndGoesAtTheStart()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(1), x => x.BlueskyPostBeforeMinutes = 0);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());

        _clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(1, (await PassAsync()).Made);

        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostKinds.EventDate, post.Kind);
        Assert.Equal(e.StartsAt, post.SendAt);
        Assert.Equal(PostDestinationStates.Waiting, post.Destinations.Single().State);
        Assert.StartsWith("Starting now\n", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReminderAtTheStartStillWaitingAfterTheStartIsKept()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(1), x => x.BlueskyPostBeforeMinutes = 0);
        _clock.Advance(TimeSpan.FromMinutes(59));
        await PassAsync();

        _clock.Advance(TimeSpan.FromMinutes(6));

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostDestinationStates.Waiting, post.Destinations.Single().State);
        Assert.Equal(PostStatuses.Scheduled, post.Status);
    }

    [Fact]
    public async Task AReminderAtTheStartWaitingWhenTheDateIsCancelledLateIsSkipped()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromHours(1), x => x.BlueskyPostBeforeMinutes = 0);
        _clock.Advance(TimeSpan.FromMinutes(59));
        await PassAsync();

        // Five minutes after the start, and it was not sent: the date is cancelled.
        _clock.Advance(TimeSpan.FromMinutes(6));
        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        var pass = await PassAsync();

        Assert.Equal(1, pass.Changed);
        var post = Assert.Single(await PostsAsync(e.Id));
        Assert.Equal(PostDestinationStates.Skipped, post.Destinations.Single().State);
        Assert.Equal(PostStatuses.Cancelled, post.Status);
        Assert.Empty(_bluesky.Deletes);
    }

    [Fact]
    public async Task AShortEventsReminderAtTheStartIsNotTurnedOffWhenTheDateEndsBeforeItGoes()
    {
        await SetUpAsync();

        // Five minutes long: it ends before the fifteen minutes a reminder at the start may be late.
        var e = await AddEventAsync(TimeSpan.FromHours(1), x =>
        {
            x.BlueskyPostBeforeMinutes = 0;
            x.EndsAt = x.StartsAt.AddMinutes(5);
        });
        _clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(1, (await PassAsync()).Made);

        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Equal(PostDestinationStates.Waiting, Assert.Single(Assert.Single(await PostsAsync(e.Id)).Destinations).State);
    }

    [Fact]
    public async Task AReminderAtTheStartIsNotMadeForADateThatHasStarted()
    {
        await SetUpAsync();
        var e = await AddEventAsync(TimeSpan.FromMinutes(-5), x => x.BlueskyPostBeforeMinutes = 0);

        Assert.Equal(new CalendarBlueskyPass(0, 0, 0), await PassAsync());
        Assert.Empty(await PostsAsync(e.Id));
    }

    // ── The hour ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewAnnouncementWaitsForALaterPassWhileTheHourIsNearlyFull()
    {
        await SetUpAsync();

        // Seven reminders waiting: the most new posts an hour, counting what waits.
        for (var i = 0; i < CalendarBlueskyPlanner.MostNewAnHour; i++)
            await AddEventAsync(TimeSpan.FromHours(3));

        Assert.Equal(CalendarBlueskyPlanner.MostNewAnHour, (await PassAsync()).Made);

        var announced = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));

        Assert.Equal(0, (await PassAsync()).Made);
        Assert.Empty(await PostsAsync(announced.Id));

        // They go out ten minutes ago: still in the hour.
        await MarkAllSentAsync(TimeSpan.FromMinutes(-10));

        Assert.Equal(0, (await PassAsync()).Made);
        Assert.Empty(await PostsAsync(announced.Id));

        // Two hours ago: the hour has room.
        await MarkAllSentAsync(TimeSpan.FromHours(-2));

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(PostKinds.Announced, Assert.Single(await PostsAsync(announced.Id)).Kind);
    }

    [Fact]
    public async Task AReminderIsNotHeldBackByAFullHour()
    {
        await SetUpAsync();
        for (var i = 0; i < CalendarBlueskyPlanner.MostNewAnHour; i++)
            await AddEventAsync(TimeSpan.FromHours(3));

        await PassAsync();
        var another = await AddEventAsync(TimeSpan.FromHours(3));

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(PostKinds.EventDate, Assert.Single(await PostsAsync(another.Id)).Kind);
    }

    [Fact]
    public async Task DraftsAndPostsSetForLaterDoNotFillTheHour()
    {
        await SetUpAsync();

        // Seven waiting Bluesky posts that are not going out this hour: drafts, and posts set for weeks ahead.
        for (var i = 0; i < CalendarBlueskyPlanner.MostNewAnHour; i++)
            await AddWaitingBlueskyPostAsync(i % 2 == 0 ? null : _clock.UtcNow.AddDays(21));

        var announced = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));

        Assert.Equal(1, (await PassAsync()).Made);
        Assert.Equal(PostKinds.Announced, Assert.Single(await PostsAsync(announced.Id)).Kind);
    }

    /// <summary>A Bluesky post waiting to go: a draft when <paramref name="sendAt"/> is null, else scheduled for then.</summary>
    private async Task AddWaitingBlueskyPostAsync(DateTimeOffset? sendAt)
    {
        var now = _clock.UtcNow;
        var post = new Post
        {
            Id = Guid.CreateVersion7(),
            Title = "Marketing",
            Text = "Marketing",
            Status = sendAt is null ? PostStatuses.Draft : PostStatuses.Scheduled,
            SendAt = sendAt,
            TimeZone = "UTC",
            CreatedAt = now,
            UpdatedAt = now,
        };

        post.Destinations.Add(new PostDestination
        {
            Id = Guid.CreateVersion7(),
            PostId = post.Id,
            Network = PostNetworks.Bluesky,
            State = PostDestinationStates.Waiting,
        });

        await using var context = db.NewContext();
        context.Posts.Add(post);
        await context.SaveChangesAsync(Ct);
    }

    // ── A moved date that is then cancelled ──────────────────────────────────────────────

    [Fact]
    public async Task AMovedThenCancelledEventSaysCancelledOnce_AtTheNewTime()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2));
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        // The time moves: the old announcement is taken down and one is made for the new time.
        var moved = e.StartsAt.AddDays(1);
        await EditAsync(e.Id, x =>
        {
            x.StartsAt = moved;
            x.EndsAt = moved + TimeSpan.FromHours(2);
        });
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id), p => p.DateStartsAt == moved), "newkey");

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        await PassAsync();

        var cancelled = Assert.Single(await PostsAsync(e.Id), p => p.Kind == PostKinds.Cancelled);
        Assert.Equal(moved, cancelled.DateStartsAt);
    }

    [Fact]
    public async Task ASeriesWhoseTimeChangedAndIsThenCancelledSaysCancelledOnce_AtTheNewTime()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.Repeat = CalendarRepeats.Daily);
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        // Every date of the series moves three hours on.
        var moved = e.StartsAt.AddHours(3);
        await EditAsync(e.Id, x =>
        {
            x.StartsAt = moved;
            x.EndsAt = moved + TimeSpan.FromHours(2);
        });
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id), p => p.DateStartsAt == moved && p.Kind == PostKinds.Announced), "newkey");

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        await PassAsync();

        var cancelled = Assert.Single(await PostsAsync(e.Id), p => p.Kind == PostKinds.Cancelled);
        Assert.Equal(moved, cancelled.DateStartsAt);
    }

    [Fact]
    public async Task ADateMovedThenCancelledOnItsOwnSaysCancelledOnce_AtTheNewTime()
    {
        await SetUpAsync();
        var e = await AddAnnouncedEventAsync(TimeSpan.FromDays(2), x => x.Repeat = CalendarRepeats.Daily);
        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id)), "annkey");

        // The first date moves three hours on, on its own.
        var moved = e.StartsAt.AddHours(3);
        var changeId = Guid.CreateVersion7();
        await using (var context = db.NewContext())
        {
            context.CalendarDateChanges.Add(new CalendarDateChange
            {
                Id = changeId,
                EventId = e.Id,
                PlannedStartsAt = e.StartsAt,
                StartsAt = moved,
                CreatedAt = _clock.UtcNow.AddMinutes(-5),
                UpdatedAt = _clock.UtcNow.AddMinutes(-5),
            });
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();
        await PostedAsync(Assert.Single(await PostsAsync(e.Id), p => p.DateStartsAt == moved && p.Kind == PostKinds.Announced), "newkey");

        // Then that date is cancelled, keeping the time it was moved to.
        await using (var context = db.NewContext())
        {
            var change = await context.CalendarDateChanges.SingleAsync(c => c.Id == changeId, Ct);
            change.Cancelled = true;
            change.UpdatedAt = _clock.UtcNow.AddMinutes(-1);
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();

        var cancelled = Assert.Single(await PostsAsync(e.Id), p => p.Kind == PostKinds.Cancelled);
        Assert.Equal(moved, cancelled.DateStartsAt);
    }

    /// <summary>Marks every waiting Bluesky post as sent <paramref name="ago"/> from now (a negative span).</summary>
    private async Task MarkAllSentAsync(TimeSpan ago)
    {
        var at = _clock.UtcNow + ago;
        await using var context = db.NewContext();
        await context.PostDestinations
            .Where(d => d.State == PostDestinationStates.Waiting)
            .ExecuteUpdateAsync(
                s => s.SetProperty(d => d.State, PostDestinationStates.Posted).SetProperty(d => d.SentAt, at),
                Ct);
    }
}
