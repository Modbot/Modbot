using System.Net;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Calendar;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Twitch;
using Modbot.TestSupport;
using Modbot.VRChat.Calendar;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The Twitch schedule sending loop (Twitch schedule plan §4.4 to §4.6) against a scripted Twitch: weekly and
/// single entries are made, changed, cancelled and deleted; a limit stops every call; a refused entry is held until
/// its event changes; a create with no answer is read back and never sent twice; and no write carries an app token.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class CalendarTwitchPublisherTests(PostgresFixture db)
{
    private const string CategoryId = "509660";
    private const string UserToken = "user-access-1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Monday 5 October 2026, noon UTC. An event two days on is a Wednesday.
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeTwitch _twitch = new();

    /// <summary>Twitch set up, checked, the owner signed in and the schedule on, with no events and no entries.</summary>
    private async Task SetUpAsync(Action<Modbot.Core.Data.Entities.Settings>? change = null)
    {
        await using var context = db.NewContext();
        await context.CalendarTwitchEntries.ExecuteDeleteAsync(Ct);
        await context.CalendarDateChanges.ExecuteDeleteAsync(Ct);
        await context.CalendarEventPlaces.ExecuteDeleteAsync(Ct);
        await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

        var settings = await context.GetSettingsAsync(Ct);
        settings.ManagedGroupName = "Test group";
        settings.TwitchClientId = FakeTwitch.ClientId;
        settings.TwitchClientSecretEncrypted = FakeTwitch.ClientSecret;
        settings.TwitchChannelLogin = FakeTwitch.Login;
        settings.TwitchChannelId = FakeTwitch.ChannelId;
        settings.TwitchChannelName = FakeTwitch.DisplayName;
        settings.TwitchChannelKind = "affiliate";
        settings.TwitchCheckedAt = _clock.UtcNow.AddHours(-1);
        settings.TwitchProblem = null;
        settings.TwitchUserTokenEncrypted = UserToken;
        settings.TwitchRefreshTokenEncrypted = "user-refresh-1";
        settings.TwitchTokenExpiresAt = _clock.UtcNow.AddDays(30);
        settings.TwitchSignedInLogin = FakeTwitch.Login;
        settings.TwitchScheduleProblem = null;
        settings.TwitchScheduleOn = true;
        settings.TwitchScheduleRemoving = false;
        settings.TwitchScheduleCategoryId = null;
        settings.TwitchScheduleCategoryName = null;
        settings.TwitchStoppedUntil = null;
        change?.Invoke(settings);

        await context.SaveChangesAsync(Ct);

        _twitch.AcceptedUserToken = UserToken;
        _twitch.Requests.Clear();
    }

    private async Task<CalendarTwitchResult> PassAsync()
    {
        await using var context = db.NewContext();
        var facts = new CalendarFacts(new FactWriter(context, _clock), new EventPartitionMaintainer(context, _clock), _clock);
        var clients = new OneHandlerClients(_twitch);
        var client = new TwitchClient(clients);

        return await new CalendarTwitchPublisher(
            context,
            _clock,
            new PlainProtector(),
            client,
            new TwitchUserSignIn(client, new PlainProtector(), _clock),
            facts,
            delay: (_, _) => Task.CompletedTask)
            .RunOnceAsync(Ct);
    }

    private async Task<CalendarEvent> AddEventAsync(Action<CalendarEvent>? shape = null)
    {
        var now = _clock.UtcNow;
        var e = new CalendarEvent
        {
            Id = Guid.CreateVersion7(),
            Title = "Movie night",
            Description = "Bring snacks",
            StartsAt = now.AddDays(2),
            EndsAt = now.AddDays(2).AddHours(2),
            TimeZone = "UTC",
            Visibility = "public",
            PublishToTwitch = true,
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

    private Task<CalendarEvent> AddWeeklyAsync() =>
        AddEventAsync(e =>
        {
            e.Repeat = CalendarRepeats.Weekly;
            e.RepeatDays = ["WE"];
        });

    private async Task EditAsync(Guid id, Action<CalendarEvent> change)
    {
        await using var context = db.NewContext();
        var e = await context.CalendarEvents.SingleAsync(x => x.Id == id, Ct);
        change(e);
        e.Version++;
        e.UpdatedAt = _clock.UtcNow;
        await context.SaveChangesAsync(Ct);
    }

    private async Task<List<CalendarTwitchEntryRow>> RowsAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarTwitchEntries.AsNoTracking().Where(r => r.EventId == id).OrderBy(r => r.Slot).ToListAsync(Ct);
    }

    private async Task<CalendarEventPlace?> PlaceAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarEventPlaces.AsNoTracking()
            .SingleOrDefaultAsync(p => p.EventId == id && p.Place == CalendarPlaces.TwitchSchedule, Ct);
    }

    private async Task<Modbot.Core.Data.Entities.Settings> SettingsAsync()
    {
        await using var context = db.NewContext();
        return await context.Settings.AsNoTracking().SingleAsync(s => s.Id == 1, Ct);
    }

    private IEnumerable<FakeTwitch.Recorded> EntryCalls() =>
        _twitch.Requests.Where(r => r.Uri.AbsolutePath == "/helix/schedule/segment");

    /// <summary>The writes sent to the schedule so far, as their methods.</summary>
    private List<string> Writes() => [.. EntryCalls().Where(r => r.Method != HttpMethod.Get).Select(r => r.Method.Method)];

    private void Settle() => _clock.Advance(CalendarTwitchPublisher.SettleFor + TimeSpan.FromSeconds(1));

    /// <summary>Every write to the schedule carried the owner's token, and none carried an app token.</summary>
    private void AssertNoWriteCarriedAnAppToken()
    {
        foreach (var write in EntryCalls().Where(r => r.Method != HttpMethod.Get))
            Assert.Equal("Bearer " + UserToken, write.Authorization);

        Assert.DoesNotContain(_twitch.Requests, r => r.Authorization?.StartsWith("Bearer token-", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task AWeeklyEventIsMadeOnceAsARecurringEntry()
    {
        await SetUpAsync();
        var e = await AddWeeklyAsync();

        var result = await PassAsync();

        Assert.Equal(CalendarTwitchOutcome.Written, result.Outcome);
        Assert.Equal(["POST"], Writes());

        var entry = Assert.Single(_twitch.Entries);
        Assert.True(entry.IsRecurring);
        Assert.Equal("Movie night", entry.Title);
        Assert.Equal(120, entry.Minutes);

        var row = Assert.Single(await RowsAsync(e.Id));
        Assert.Equal(CalendarTwitchEntryKind.Weekly, row.Kind);
        Assert.Equal(entry.Id, row.TwitchId);
        Assert.Equal(CalendarPlaceStates.Published, row.State);
        Assert.NotNull(row.SentMarker);
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);

        // Nothing changed, and a week going by changes nothing either: nothing more is sent.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(CalendarTwitchOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Equal(["POST"], Writes());
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task ASingleEventIsMadeAsASingleEntryWithTheChosenCategory_OnAnAffiliateChannel()
    {
        await SetUpAsync(s => s.TwitchScheduleCategoryId = CategoryId);
        var e = await AddEventAsync();

        var result = await PassAsync();

        Assert.Equal(CalendarTwitchOutcome.Written, result.Outcome);

        var entry = Assert.Single(_twitch.Entries);
        Assert.False(entry.IsRecurring);
        Assert.Equal(e.StartsAt, entry.StartsAt);
        Assert.Equal(CategoryId, entry.CategoryId);

        var row = Assert.Single(await RowsAsync(e.Id));
        Assert.Equal(CalendarTwitchEntryKind.Single, row.Kind);
        Assert.Equal(entry.Id, row.TwitchId);
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task AChangedTitleIsSentAsOneUpdate_OnceTheEditHasSettled()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        var before = Assert.Single(await RowsAsync(e.Id)).SentMarker;

        await EditAsync(e.Id, x => x.Title = "Quiet night");

        // Still being edited: nothing goes yet.
        Assert.Equal(CalendarTwitchOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Equal(["POST"], Writes());

        Settle();
        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "PATCH"], Writes());
        Assert.Equal("Quiet night", Assert.Single(_twitch.Entries).Title);

        var row = Assert.Single(await RowsAsync(e.Id));
        Assert.NotEqual(before, row.SentMarker);
        Assert.Equal(CalendarPlaceStates.Published, row.State);

        // The same marker again: nothing more.
        Assert.Equal(CalendarTwitchOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Equal(["POST", "PATCH"], Writes());
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task ACancelledSingleEventIsMarkedCancelledOnTwitch()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.State = CalendarEventStates.Cancelled);
        Settle();

        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "PATCH"], Writes());
        Assert.NotNull(Assert.Single(_twitch.Entries).CanceledUntil);
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task ACancelledDateThatIsNotTheNextOneWaits_ThenIsCancelledOnceItIs()
    {
        await SetUpAsync();
        var e = await AddWeeklyAsync();
        await PassAsync();

        // The date after the next one (14 October) is cancelled: Twitch could only cancel the next one (7 October).
        var planned = e.StartsAt.AddDays(7);
        await AddCancelledDateAsync(e.Id, planned);

        Assert.Equal(CalendarTwitchOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Equal(["POST"], Writes());
        Assert.Equal(CalendarTwitchPlanner.WaitingForTwitch, (await PlaceAsync(e.Id))!.Error);
        Assert.Equal(CalendarPlaceStates.Waiting, (await PlaceAsync(e.Id))!.State);

        // The 7 October date has been and gone: 14 October is the next one, as Twitch's entry shows it.
        _clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromHours(1));
        _twitch.Entries[0] = _twitch.Entries[0] with { StartsAt = planned };

        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "PATCH"], Writes());

        var date = Assert.Single(await RowsAsync(e.Id), r => r.Slot.StartsWith(CalendarTwitchPublisher.DatePrefix, StringComparison.Ordinal));
        Assert.Equal(CalendarTwitchPublisher.CancelledMarker, date.SentMarker);
        Assert.NotNull(Assert.Single(_twitch.Entries).CanceledUntil);

        // Done once: not sent again.
        Assert.Equal(CalendarTwitchOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Equal(["POST", "PATCH"], Writes());
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task AnEntryIsDeleted_WhenTheEventIsUnticked()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.PublishToTwitch = false);

        await AssertDeletedAsync(e.Id);
    }

    [Fact]
    public async Task AnEntryIsDeleted_WhenTheEventIsDeleted()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.DeletedAt = _clock.UtcNow);

        await AssertDeletedAsync(e.Id);
    }

    [Fact]
    public async Task AnEntryIsDeleted_WhenTheEventBecomesMembersOnly()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.Visibility = "group");

        await AssertDeletedAsync(e.Id);
    }

    /// <summary>A delete does not wait for an edit to settle, and the row is kept, marked removed.</summary>
    private async Task AssertDeletedAsync(Guid id)
    {
        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "DELETE"], Writes());
        Assert.Empty(_twitch.Entries);

        var row = Assert.Single(await RowsAsync(id));
        Assert.NotNull(row.RemovedAt);
        Assert.Null(row.TwitchId);
        Assert.Equal(CalendarPlaceStates.Removed, row.State);
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task ALimitStopsEveryCall_AndNothingIsSentUntilItEnds()
    {
        await SetUpAsync();
        await AddEventAsync();
        await AddEventAsync(x =>
        {
            x.Title = "Game night";
            x.StartsAt = _clock.UtcNow.AddDays(3);
            x.EndsAt = _clock.UtcNow.AddDays(3).AddHours(2);
        });

        _twitch.ApiStatus = HttpStatusCode.TooManyRequests;
        _twitch.ResetAt = _clock.UtcNow.AddMinutes(10).ToUnixTimeSeconds();

        Assert.Equal(CalendarTwitchOutcome.Stopped, (await PassAsync()).Outcome);

        // One call was limited, and the second event was not even tried.
        Assert.Equal(1, _twitch.LimitedRequests);
        Assert.Single(EntryCalls());
        Assert.NotNull((await SettingsAsync()).TwitchStoppedUntil);

        // Before it ends nothing of any kind goes to Twitch.
        _clock.Advance(TimeSpan.FromMinutes(5));
        var sent = _twitch.Requests.Count;

        Assert.Equal(CalendarTwitchOutcome.Stopped, (await PassAsync()).Outcome);
        Assert.Equal(sent, _twitch.Requests.Count);
        Assert.Equal(1, _twitch.LimitedRequests);

        // After it, one call as a probe; it goes through and the lane is open again.
        _twitch.ApiStatus = null;
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);
        Assert.Single(_twitch.Entries);
        Assert.Null((await SettingsAsync()).TwitchStoppedUntil);
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task ARefusedEntryIsHeldAndNotSentAgain_UntilItsEventChanges()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _twitch.RefusedTitleText = "Movie";

        Assert.Equal(CalendarTwitchOutcome.Failed, (await PassAsync()).Outcome);

        var row = Assert.Single(await RowsAsync(e.Id));
        Assert.Equal(CalendarPlaceStates.Failed, row.State);
        Assert.NotNull(row.FailedMarker);
        Assert.NotNull(row.Error);
        Assert.Equal(CalendarPlaceStates.Failed, (await PlaceAsync(e.Id))!.State);
        Assert.Equal(["POST"], Writes());

        // Pass after pass, nothing more is sent.
        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await PassAsync();
        }

        Assert.Equal(["POST"], Writes());

        // Changed to something Twitch takes: sent again, and the failure is gone.
        await EditAsync(e.Id, x => x.Title = "Quiet night");
        Settle();

        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "POST"], Writes());
        Assert.Equal("Quiet night", Assert.Single(_twitch.Entries).Title);
        Assert.Equal(CalendarPlaceStates.Published, Assert.Single(await RowsAsync(e.Id)).State);
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task RemovingDeletesEveryEntry_AndTurnsTheFlagOff()
    {
        await SetUpAsync();
        var one = await AddEventAsync();
        var two = await AddEventAsync(x =>
        {
            x.Title = "Game night";
            x.StartsAt = _clock.UtcNow.AddDays(3);
            x.EndsAt = _clock.UtcNow.AddDays(3).AddHours(2);
        });
        await PassAsync();
        Assert.Equal(2, _twitch.Entries.Count);

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.TwitchScheduleOn = false;
            settings.TwitchScheduleRemoving = true;
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Empty(_twitch.Entries);
        Assert.Equal(["POST", "POST", "DELETE", "DELETE"], Writes());
        Assert.False((await SettingsAsync()).TwitchScheduleRemoving);
        Assert.All(await RowsAsync(one.Id), r => Assert.NotNull(r.RemovedAt));
        Assert.All(await RowsAsync(two.Id), r => Assert.NotNull(r.RemovedAt));
        AssertNoWriteCarriedAnAppToken();
    }

    [Fact]
    public async Task RemovingWithNoEntriesTurnsTheFlagOffAndAsksTwitchNothing()
    {
        await SetUpAsync(s =>
        {
            s.TwitchScheduleOn = false;
            s.TwitchScheduleRemoving = true;
        });
        await AddEventAsync();

        await PassAsync();

        Assert.False((await SettingsAsync()).TwitchScheduleRemoving);
        Assert.Empty(_twitch.Requests);
    }

    [Fact]
    public async Task WithTheScheduleOffNothingIsAskedOfTwitchAtAll()
    {
        await SetUpAsync(s => s.TwitchScheduleOn = false);
        await AddEventAsync();

        Assert.Equal(CalendarTwitchOutcome.Off, (await PassAsync()).Outcome);
        Assert.Empty(_twitch.Requests);
    }

    [Fact]
    public async Task ACreateWithNoAnswerIsReadBackAMinuteOn_AndTheEntryItMadeIsTakenNotMadeAgain()
    {
        await SetUpAsync();
        var e = await AddEventAsync();

        // Twitch fails after taking the request: the entry is there, the answer is not.
        _twitch.ApiStatus = HttpStatusCode.InternalServerError;
        await PassAsync();

        var row = Assert.Single(await RowsAsync(e.Id));
        Assert.Null(row.TwitchId);
        Assert.NotNull(row.ErrorAt);
        Assert.Null(row.FailedMarker);
        Assert.Equal(["POST"], Writes());

        _twitch.ApiStatus = null;
        _twitch.Entries.Add(new FakeTwitch.FakeEntry("segment-lost", e.StartsAt, 120, "Movie night", null, false));

        // Not even read back before a minute is out.
        _clock.Advance(TimeSpan.FromSeconds(30));
        var sent = _twitch.Requests.Count;
        await PassAsync();
        Assert.Equal(sent, _twitch.Requests.Count);

        // A minute on: read back, and the one exact match is ours. Nothing is made again.
        _clock.Advance(TimeSpan.FromSeconds(31));
        await PassAsync();

        row = Assert.Single(await RowsAsync(e.Id));
        Assert.Equal("segment-lost", row.TwitchId);
        Assert.Equal(CalendarTwitchPublisher.AdoptedMarker, row.SentMarker);
        Assert.Equal(["POST"], Writes());

        // What it says is not known, so it is written once more, with a change and not a new entry.
        Assert.Equal(CalendarTwitchOutcome.Written, (await PassAsync()).Outcome);

        Assert.Equal(["POST", "PATCH"], Writes());
        Assert.Single(_twitch.Entries);

        row = Assert.Single(await RowsAsync(e.Id));
        Assert.NotEqual(CalendarTwitchPublisher.AdoptedMarker, row.SentMarker);
        Assert.Equal(CalendarPlaceStates.Published, row.State);
        AssertNoWriteCarriedAnAppToken();
    }

    private async Task AddCancelledDateAsync(Guid id, DateTimeOffset planned)
    {
        await using var context = db.NewContext();
        var e = await context.CalendarEvents.SingleAsync(x => x.Id == id, Ct);

        e.DateChanges.Add(new CalendarDateChange
        {
            Id = Guid.CreateVersion7(),
            EventId = id,
            PlannedStartsAt = planned,
            Cancelled = true,
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow - CalendarTwitchPublisher.SettleFor - TimeSpan.FromSeconds(1),
        });

        await context.SaveChangesAsync(Ct);
    }

    /// <summary>The secret is stored as it is: the protector's own tests cover the encryption.</summary>
    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string? Unprotect(string? ciphertext) => ciphertext;
    }
}
