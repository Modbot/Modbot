using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Calendar;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.Core.Google;
using Modbot.Core.Security;
using Modbot.TestSupport;
using Modbot.VRChat.Calendar;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The Google Calendar sending loop (Google Calendar design §3.4 to §3.7, step 2) against a scripted
/// Google: the id is written before the insert and an insert with no answer is read back, never sent
/// twice; a limit stops every call; a 401 gets one new token; dates are changed on their own; and
/// removal, a changed calendar and a cancel go the way §3.6 says.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class CalendarGooglePublisherTests(PostgresFixture db) : IDisposable
{
    private const string CalendarId = "c_events@group.calendar.google.com";
    private const string WorldId = "wrld_google";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeGoogle _google = new();
    private GoogleSignIn? _signIn;
    private RSA? _rsa;

    public void Dispose() => _rsa?.Dispose();

    /// <summary>Google set up, checked and sending, with no events.</summary>
    private async Task SetUpAsync(Action<Modbot.Core.Data.Entities.Settings>? change = null)
    {
        _signIn = new GoogleSignIn(new OneHandlerClients(_google), _clock);
        _google.Clock = () => _clock.UtcNow;

        var (json, rsa) = FakeGoogle.KeyFile();
        _rsa = rsa;
        var key = GoogleKeyFile.Parse(json, out _)!;

        await using var context = db.NewContext();
        await context.CalendarDateChanges.ExecuteDeleteAsync(Ct);
        await context.CalendarEventPlaces.ExecuteDeleteAsync(Ct);
        await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

        var settings = await context.GetSettingsAsync(Ct);
        settings.ManagedGroupName = "Test group";
        settings.GoogleClientEmail = key.ClientEmail;
        settings.GoogleKeyId = key.KeyId;
        settings.GooglePrivateKeyEncrypted = key.PrivateKeyPem;
        settings.GoogleCalendarId = CalendarId;
        settings.GoogleCheckedAt = _clock.UtcNow.AddHours(-1);
        settings.GoogleCanChange = true;
        settings.GoogleProblem = null;
        settings.GoogleSendingOn = true;
        settings.GoogleRemovingEvents = false;
        settings.GoogleStoppedUntil = null;
        settings.GoogleReadAt = null;
        settings.GoogleReadFrom = null;
        change?.Invoke(settings);

        await context.SaveChangesAsync(Ct);
    }

    private async Task<CalendarGoogleResult> PassAsync()
    {
        await using var context = db.NewContext();
        var facts = new CalendarFacts(new FactWriter(context, _clock), new EventPartitionMaintainer(context, _clock), _clock);

        return await new CalendarGooglePublisher(
            context, _clock, new PlainProtector(), _signIn!, new GoogleCalendarClient(new OneHandlerClients(_google)), facts)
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
            TimeZone = "Europe/London",
            WorldId = WorldId,
            Visibility = "public",
            PublishToGoogle = true,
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

    private async Task EditAsync(Guid id, Action<CalendarEvent> change)
    {
        await using var context = db.NewContext();
        var e = await context.CalendarEvents.SingleAsync(x => x.Id == id, Ct);
        change(e);
        e.Version++;
        e.UpdatedAt = _clock.UtcNow;
        await context.SaveChangesAsync(Ct);
    }

    private async Task<CalendarEventPlace?> PlaceAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarEventPlaces.AsNoTracking()
            .SingleOrDefaultAsync(p => p.EventId == id && p.Place == CalendarPlaces.Google, Ct);
    }

    private async Task<CalendarEvent> EventAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarEvents.AsNoTracking().SingleAsync(x => x.Id == id, Ct);
    }

    private static string GoogleIdOf(CalendarEvent e) => GoogleEventIds.For(e.Id, 0);

    private async Task<Modbot.Core.Data.Entities.Settings> SettingsAsync()
    {
        await using var context = db.NewContext();
        return await context.Settings.AsNoTracking().SingleAsync(s => s.Id == 1, Ct);
    }

    private List<string> Methods() => [.. _google.EventCalls.Select(c => c.Method.Method)];

    private void Settle() => _clock.Advance(CalendarGooglePublisher.SettleFor + TimeSpan.FromSeconds(1));

    [Fact]
    public async Task AnEventIsInsertedOnce_WithTheIdModbotChose_AndOnlyTheWorldPageAsALink()
    {
        await SetUpAsync();
        var e = await AddEventAsync();

        var result = await PassAsync();

        Assert.Equal(CalendarGoogleOutcome.Written, result.Outcome);
        Assert.Equal(["POST"], Methods());

        var id = GoogleEventIds.For(e.Id, 0);
        var sent = _google.Events[(CalendarId, id)];
        Assert.Equal("Movie night", sent["summary"]!.GetValue<string>());
        Assert.Equal("transparent", sent["transparency"]!.GetValue<string>());
        Assert.Equal(e.Id.ToString("D"), sent["extendedProperties"]!["private"]!["modbotEvent"]!.GetValue<string>());
        Assert.Equal("https://vrchat.com/home/world/" + WorldId, sent["source"]!["url"]!.GetValue<string>());
        Assert.DoesNotContain("/api/calendar/join", sent.ToJsonString(), StringComparison.Ordinal);

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Published, place!.State);
        Assert.Equal(id, place.ExternalId);
        Assert.Equal(CalendarId, place.GoogleCalendarId);

        // Nothing changed: nothing more is sent.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(CalendarGoogleOutcome.NothingToDo, (await PassAsync()).Outcome);
        Assert.Single(_google.EventCalls);
    }

    [Fact]
    public async Task AMembersOnlyEventIsNeverSent_TickedOrNot()
    {
        await SetUpAsync();
        var e = await AddEventAsync(x => x.Visibility = "group");

        await PassAsync();

        Assert.Empty(_google.EventCalls);
        Assert.Null(await PlaceAsync(e.Id));
    }

    [Fact]
    public async Task WithSendingOffNothingIsAskedOfGoogleAtAll()
    {
        await SetUpAsync(s => s.GoogleSendingOn = false);
        await AddEventAsync();

        Assert.Equal(CalendarGoogleOutcome.Off, (await PassAsync()).Outcome);
        Assert.Empty(_google.Requests);
    }

    [Fact]
    public async Task AnInsertWhoseAnswerWasLost_IsReadBackAMinuteOn_AndNeverSentTwice()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.DropAnswer = (method, _) => method == HttpMethod.Post;

        await PassAsync();

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Waiting, place!.State);
        Assert.Equal(GoogleEventIds.For(e.Id, 0), place.ExternalId);
        Assert.Null(place.SentFingerprint);

        // Not even read back before a minute is out.
        _google.DropAnswer = null;
        _clock.Advance(TimeSpan.FromSeconds(30));
        await PassAsync();
        Assert.Equal(["POST"], Methods());

        _clock.Advance(TimeSpan.FromSeconds(31));
        await PassAsync();

        // Read back, found as Modbot's own, written once more: one event on Google.
        Assert.Equal(["POST", "GET", "PUT"], Methods());
        Assert.Single(_google.Events);
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    [Fact]
    public async Task AnInsertThatWasNotMade_IsSentAgainWithTheSameId()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        var first = true;
        _google.Answer = (method, _) =>
        {
            if (method != HttpMethod.Post || !first)
                return null;

            first = false;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };

        await PassAsync();
        _clock.Advance(CalendarGooglePublisher.NoAnswerWait + TimeSpan.FromSeconds(1));
        await PassAsync();

        Assert.Equal(["POST", "GET", "POST"], Methods());
        var posts = _google.EventCalls.Where(c => c.Method == HttpMethod.Post).Select(c => JsonNode.Parse(c.Body!)!["id"]!.GetValue<string>()).ToList();
        Assert.Equal(posts[0], posts[1]);
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    [Fact]
    public async Task ATakenIdThatIsModbotsOwn_IsAdoptedAndWrittenOver()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))] = Owned(e.Id, "An older title");

        await PassAsync();

        Assert.Equal(["POST", "GET", "PUT"], Methods());
        Assert.Equal("Movie night", _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))]["summary"]!.GetValue<string>());
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    [Fact]
    public async Task ATakenIdThatWasDeletedOnGoogle_MakesTheEventWithTheNextId()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        var gone = Owned(e.Id, "Movie night");
        gone["status"] = "cancelled";
        _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))] = gone;

        await PassAsync();

        Assert.Equal(["POST", "GET", "POST"], Methods());
        Assert.Equal(GoogleEventIds.For(e.Id, 1), (await PlaceAsync(e.Id))!.ExternalId);
        Assert.True(_google.Events.ContainsKey((CalendarId, GoogleEventIds.For(e.Id, 1))));
    }

    [Fact]
    public async Task ATakenIdThatIsSomebodyElses_IsNeverWrittenOver()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))] = Owned(Guid.NewGuid(), "Not ours");

        await PassAsync();

        Assert.Equal(["POST", "GET"], Methods());
        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Failed, place!.State);
        Assert.Equal(CalendarGooglePublisher.TakenError, place.Error);
        Assert.Equal(GoogleEventIds.For(e.Id, 1), place.ExternalId);
        Assert.Equal("Not ours", _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))]["summary"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(429, "rateLimitExceeded")]
    [InlineData(403, "rateLimitExceeded")]
    [InlineData(403, "userRateLimitExceeded")]
    public async Task ALimitStopsEveryCallUntilItEnds_ThenOneProbe(int status, string reason)
    {
        await SetUpAsync();
        await AddEventAsync();
        await AddEventAsync(x => x.Title = "Second");
        var limited = true;
        _google.Answer = (_, _) => limited ? FakeGoogle.Error((HttpStatusCode)status, reason) : null;

        var result = await PassAsync();

        // One call, refused; nothing else in the pass, the second event included.
        Assert.Equal(CalendarGoogleOutcome.Stopped, result.Outcome);
        Assert.Single(_google.EventCalls);
        Assert.Equal(_clock.UtcNow + GoogleErrors.LimitStop, (await SettingsAsync()).GoogleStoppedUntil);

        // Nothing of any kind before it ends, a token request included.
        limited = false;
        var requests = _google.Requests.Count;
        _clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(CalendarGoogleOutcome.Stopped, (await PassAsync()).Outcome);
        Assert.Equal(requests, _google.Requests.Count);

        // Then the pass opens with one call; once it is answered, the stop is over.
        _clock.Advance(TimeSpan.FromMinutes(2));
        await PassAsync();
        Assert.Equal("GET", Methods()[1]);
        Assert.Null((await SettingsAsync()).GoogleStoppedUntil);
    }

    [Fact]
    public async Task ARefusedTokenGetsOneNewToken()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.RefuseTokenOnce = true;

        await PassAsync();

        Assert.Equal(2, _google.TokenRequests);
        Assert.Equal(["POST", "POST"], Methods());
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    [Fact]
    public async Task UntickingDeletesTheEvent_AndAnEventAlreadyGoneCountsAsRemoved()
    {
        await SetUpAsync();
        var kept = await AddEventAsync();
        var gone = await AddEventAsync(x => x.Title = "Gone already");
        await PassAsync();

        _google.Events.Remove((CalendarId, GoogleEventIds.For(gone.Id, 0)));
        await EditAsync(kept.Id, x => x.PublishToGoogle = false);
        await EditAsync(gone.Id, x => x.PublishToGoogle = false);
        await PassAsync();

        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(kept.Id))!.State);
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(gone.Id))!.State);
        Assert.Equal("cancelled", _google.Events[(CalendarId, GoogleEventIds.For(kept.Id, 0))]["status"]!.GetValue<string>());

        // Ticked again: made with the next id, never the deleted one.
        await EditAsync(kept.Id, x => x.PublishToGoogle = true);
        Settle();
        await PassAsync();

        Assert.Equal(GoogleEventIds.For(kept.Id, 1), (await PlaceAsync(kept.Id))!.ExternalId);
    }

    /// <summary>
    /// Step 3: the event's Open leads to the address Google gave in its answer, kept through an edit,
    /// dropped once the event is taken off, and the new event's own when it is made again.
    /// </summary>
    [Fact]
    public async Task GooglesAddressForTheEventIsKept_UntilItIsTakenOff()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        Assert.Equal(FakeGoogle.LinkOf(GoogleEventIds.For(e.Id, 0)), (await PlaceAsync(e.Id))!.GoogleLink);

        await EditAsync(e.Id, x => x.Title = "Movie night, again");
        Settle();
        await PassAsync();

        Assert.Equal(["POST", "PUT"], Methods());
        Assert.Equal(FakeGoogle.LinkOf(GoogleEventIds.For(e.Id, 0)), (await PlaceAsync(e.Id))!.GoogleLink);

        await EditAsync(e.Id, x => x.PublishToGoogle = false);
        await PassAsync();

        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(e.Id))!.State);
        Assert.Null((await PlaceAsync(e.Id))!.GoogleLink);

        await EditAsync(e.Id, x => x.PublishToGoogle = true);
        Settle();
        await PassAsync();

        Assert.Equal(FakeGoogle.LinkOf(GoogleEventIds.For(e.Id, 1)), (await PlaceAsync(e.Id))!.GoogleLink);
    }

    [Fact]
    public async Task AnotherCalendarInSettings_TakesTheEventOffTheOldOne_AndPutsItOnTheNew()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        const string Other = "c_other@group.calendar.google.com";
        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.GoogleCalendarId = Other;
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();
        await PassAsync();

        var calls = _google.EventCalls;
        Assert.Equal(HttpMethod.Delete, calls[1].Method);
        Assert.Contains(Uri.EscapeDataString(CalendarId), calls[1].Uri.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Post, calls[2].Method);
        Assert.Contains(Uri.EscapeDataString(Other), calls[2].Uri.AbsoluteUri, StringComparison.Ordinal);

        var place = await PlaceAsync(e.Id);
        Assert.Equal(Other, place!.GoogleCalendarId);
        Assert.Equal(CalendarPlaceStates.Published, place.State);
    }

    [Fact]
    public async Task AMovedDateIsLookedUpAndChangedOnItsOwn_AndSentAgainAfterTheSeriesIsWritten()
    {
        await SetUpAsync();
        var e = await AddEventAsync(x => x.Repeat = CalendarRepeats.Weekly);
        await PassAsync();

        var second = e.StartsAt.AddDays(7);
        await AddDateChangeAsync(e.Id, second, c =>
        {
            c.StartsAt = second.AddHours(1);
            c.EndsAt = second.AddHours(3);
            c.Title = "Double feature";
        });

        await PassAsync();

        var (_, instanceId, body) = Assert.Single(_google.InstanceWrites);
        Assert.StartsWith(GoogleEventIds.For(e.Id, 0) + "_", instanceId, StringComparison.Ordinal);
        Assert.Equal("Double feature", body["summary"]!.GetValue<string>());
        Assert.Equal("confirmed", body["status"]!.GetValue<string>());
        Assert.NotNull((await DateAsync(e.Id)).GoogleSentFingerprint);

        // The whole series changes: written again, then the date is sent again.
        await EditAsync(e.Id, x => x.Description = "Bring snacks and a friend");
        Settle();
        await PassAsync();

        Assert.Equal(2, _google.InstanceWrites.Count);
    }

    [Fact]
    public async Task ADatePutBackAsPlannedIsSentBack_ThenItsRowIsForgotten()
    {
        await SetUpAsync();
        var e = await AddEventAsync(x => x.Repeat = CalendarRepeats.Weekly);
        await PassAsync();

        var second = e.StartsAt.AddDays(7);
        await AddDateChangeAsync(e.Id, second, c =>
        {
            c.StartsAt = second.AddHours(1);
            c.EndsAt = second.AddHours(3);
        });
        await PassAsync();

        await using (var context = db.NewContext())
        {
            var row = await context.CalendarDateChanges.SingleAsync(c => c.EventId == e.Id, Ct);
            row.StartsAt = null;
            row.EndsAt = null;
            row.UpdatedAt = _clock.UtcNow.AddMinutes(-1);
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();

        Assert.Equal(2, _google.InstanceWrites.Count);
        Assert.Equal("Movie night", _google.InstanceWrites[1].Body["summary"]!.GetValue<string>());

        await using var after = db.NewContext();
        Assert.False(await after.CalendarDateChanges.AnyAsync(c => c.EventId == e.Id, Ct));
    }

    [Fact]
    public async Task ACancelledEventIsMarkedForADay_ThenRemoved()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x =>
        {
            x.State = CalendarEventStates.Cancelled;
            x.CancelledAt = _clock.UtcNow;
        });
        Settle();
        await PassAsync();

        var id = GoogleEventIds.For(e.Id, 0);
        Assert.Equal("Cancelled: Movie night", _google.Events[(CalendarId, id)]["summary"]!.GetValue<string>());
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);

        _clock.UtcNow = e.EndsAt + CalendarGoogle.KeepCancelledFor + TimeSpan.FromMinutes(1);
        await PassAsync();

        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(e.Id))!.State);
        Assert.Equal("cancelled", _google.Events[(CalendarId, id)]["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task RemoveModbotsEvents_DeletesEveryOne_ThenStops()
    {
        await SetUpAsync();
        var first = await AddEventAsync();
        var second = await AddEventAsync(x => x.Title = "Second");
        await PassAsync();

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.GoogleSendingOn = false;
            settings.GoogleRemovingEvents = true;
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();

        Assert.Equal(2, _google.EventCalls.Count(c => c.Method == HttpMethod.Delete));
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(first.Id))!.State);
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(second.Id))!.State);
        Assert.False((await SettingsAsync()).GoogleRemovingEvents);

        // Done, and Sending is off: nothing more.
        var calls = _google.Requests.Count;
        Assert.Equal(CalendarGoogleOutcome.Off, (await PassAsync()).Outcome);
        Assert.Equal(calls, _google.Requests.Count);
    }

    [Fact]
    public async Task ARefusedKeyStopsSending_AndSaysSoWhereCheckDoes()
    {
        await SetUpAsync();
        await AddEventAsync();
        _google.TokenStatus = HttpStatusCode.BadRequest;

        await PassAsync();

        Assert.Empty(_google.EventCalls);
        Assert.Equal("Google did not accept the key.", (await SettingsAsync()).GoogleProblem);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(CalendarGoogleOutcome.Off, (await PassAsync()).Outcome);
    }

    [Fact]
    public async Task ACalendarNoLongerSharedToChange_FailsAndWaitsForTheNextGoodCheck()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        var refused = true;
        _google.Answer = (_, _) => refused ? FakeGoogle.Error(HttpStatusCode.Forbidden, "forbidden") : null;

        await PassAsync();

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Failed, place!.State);
        Assert.Equal(GoogleErrors.CannotChange, place.Error);
        Assert.Equal(GoogleErrors.CannotChange, (await SettingsAsync()).GoogleProblem);

        // A good Check later: sent again with no edit.
        refused = false;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.GoogleProblem = null;
            settings.GoogleCheckedAt = _clock.UtcNow;
            await context.SaveChangesAsync(Ct);
        }

        _clock.Advance(TimeSpan.FromSeconds(1));
        await PassAsync();

        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    [Fact]
    public async Task AnEventMadeMembersOnlyAfterPublishing_IsDeletedFromGoogle()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.Visibility = "group");
        await PassAsync();

        Assert.Equal(["POST", "DELETE"], Methods());
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(e.Id))!.State);
        Assert.Equal("cancelled", _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))]["status"]!.GetValue<string>());

        // Narrowed to some of the group's roles is members-only too.
        var roles = await AddEventAsync(x => x.Title = "Staff night");
        await PassAsync();
        await EditAsync(roles.Id, x => x.VRChatRoleIds = ["grol_staff"]);
        await PassAsync();

        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(roles.Id))!.State);
    }

    [Fact]
    public async Task AnotherCalendarWhileAnInsertsAnswerIsUnknown_DeletesItFromTheOldOneByItsId()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.DropAnswer = (method, _) => method == HttpMethod.Post;
        await PassAsync();
        _google.DropAnswer = null;

        const string Other = "c_other@group.calendar.google.com";
        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.GoogleCalendarId = Other;
            await context.SaveChangesAsync(Ct);
        }

        await PassAsync();

        // The copy the lost answer made is taken off the old calendar, by the id written first.
        Assert.Equal(HttpMethod.Delete, _google.EventCalls[1].Method);
        Assert.Equal("cancelled", _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 0))]["status"]!.GetValue<string>());
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(e.Id))!.State);

        await PassAsync();

        Assert.True(_google.Events.ContainsKey((Other, GoogleEventIds.For(e.Id, 1))));
        Assert.Equal(Other, (await PlaceAsync(e.Id))!.GoogleCalendarId);
    }

    [Fact]
    public async Task A409ThatReadsBackAsA404_IsInsertedAgainOnceAPass()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        _google.Answer = (method, call) =>
            method == HttpMethod.Post ? FakeGoogle.Error(HttpStatusCode.Conflict, "duplicate")
            : method == HttpMethod.Get && !call.Instances ? FakeGoogle.Error(HttpStatusCode.NotFound, "notFound")
            : null;

        await PassAsync();

        // 409, read back: not there; inserted again; 409 again, read back: not there; waits.
        Assert.Equal(["POST", "GET", "POST", "GET"], Methods());

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Waiting, place!.State);
        Assert.Null(place.SentFingerprint);
        Assert.Equal(_clock.UtcNow, place.ErrorAt);
    }

    [Fact]
    public async Task ADeleteAnswered404_WithTheCalendarUnreachable_IsNotTakenAsRemoved()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        // Unshared: Google answers 404 for the event and for the calendar alike.
        _google.Events.Remove((CalendarId, GoogleEventIds.For(e.Id, 0)));
        _google.CalendarStatus = HttpStatusCode.NotFound;
        await EditAsync(e.Id, x => x.PublishToGoogle = false);
        await PassAsync();

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Published, place!.State);
        Assert.NotNull(place.SentFingerprint);
        Assert.Equal(GoogleErrors.CannotSee, (await SettingsAsync()).GoogleProblem);
    }

    [Fact]
    public async Task NoAnswerFromTheOldCalendar_IsTriedAgainForADay_ThenGivenUp()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.GoogleCalendarId = "c_other@group.calendar.google.com";
            await context.SaveChangesAsync(Ct);
        }

        _google.Answer = (method, _) => method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        await PassAsync();
        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarPlaceStates.Waiting, place!.State);
        Assert.Equal(CalendarGooglePublisher.OldCalendarFingerprint, place.FailedFingerprint);

        // Not before a minute; then again.
        _clock.Advance(TimeSpan.FromSeconds(30));
        await PassAsync();
        Assert.Single(_google.EventCalls, c => c.Method == HttpMethod.Delete);

        _clock.Advance(TimeSpan.FromSeconds(31));
        await PassAsync();
        Assert.Equal(2, _google.EventCalls.Count(c => c.Method == HttpMethod.Delete));
        Assert.Equal(CalendarPlaceStates.Waiting, (await PlaceAsync(e.Id))!.State);

        // A day on from the first try: noted, given up, and the event is made on the new calendar.
        _clock.Advance(CalendarGooglePublisher.OldCalendarTriesFor);
        await PassAsync();
        Assert.Equal(CalendarPlaceStates.Removed, (await PlaceAsync(e.Id))!.State);

        await PassAsync();
        Assert.Equal("c_other@group.calendar.google.com", (await PlaceAsync(e.Id))!.GoogleCalendarId);
    }

    [Fact]
    public async Task AfterALimitATokenRequestIsTheWholeProbe()
    {
        await SetUpAsync(s => s.GoogleStoppedUntil = _clock.UtcNow.AddMinutes(-1));
        var e = await AddEventAsync();

        await PassAsync();

        // The sign-in had no token: the probe is the token request alone.
        Assert.Equal(1, _google.TokenRequests);
        Assert.Empty(_google.EventCalls);
        Assert.NotNull((await SettingsAsync()).GoogleStoppedUntil);
        Assert.Null((await PlaceAsync(e.Id))?.ExternalId);

        // With the token kept, the next probe is the insert, and once answered the stop is over.
        _clock.Advance(TimeSpan.FromSeconds(20));
        await PassAsync();

        Assert.Equal(["POST"], Methods());
        Assert.Null((await SettingsAsync()).GoogleStoppedUntil);
        Assert.Equal(CalendarPlaceStates.Published, (await PlaceAsync(e.Id))!.State);
    }

    // ── Changes made on Google come back (issue #38) ─────────────────────────────────────

    [Fact]
    public async Task ATitleEditedOnGoogle_ComesIn_AndNothingIsSentBack()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g => g["summary"] = "Movie night: Friday cut");
        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));

        await PassAsync();

        Assert.Equal(["POST"], Methods());
        Assert.Equal("Movie night: Friday cut", (await EventAsync(e.Id)).Title);

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarGoogleRead.TookTitle, place!.GoogleNote);
        Assert.Equal("Movie night: Friday cut", place.GoogleSeenTitle);
        Assert.Equal(CalendarPlaceStates.Published, place.State);

        // Written once the next Modbot edit goes out, with the title that came in.
        await EditAsync(e.Id, x => x.Description = "Bring snacks and a friend");
        Settle();
        await PassAsync();

        Assert.Equal("Movie night: Friday cut", _google.Events[(CalendarId, GoogleIdOf(e))]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task ATitleChangedOnBothSides_KeepsModbotsAndWritesItBack_AndSaysItWasReplaced()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        await EditAsync(e.Id, x => x.Title = "Movie night, again");
        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g => g["summary"] = "Film night");
        Settle();

        await PassAsync();

        Assert.Equal(["POST", "PUT"], Methods());
        Assert.Equal("Movie night, again", _google.Events[(CalendarId, GoogleIdOf(e))]["summary"]!.GetValue<string>());
        Assert.Equal("Movie night, again", (await EventAsync(e.Id)).Title);
        Assert.Equal(CalendarGoogleRead.Replaced, (await PlaceAsync(e.Id))!.GoogleNote);
    }

    [Fact]
    public async Task ADescriptionEditedOnGoogle_IsWrittenBack_WithTheNote()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        var sent = _google.Events[(CalendarId, GoogleIdOf(e))]["description"]!.GetValue<string>();
        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g => g["description"] = "Changed on Google");
        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));

        await PassAsync();

        Assert.Equal(["POST", "PUT"], Methods());
        Assert.Equal(sent, _google.Events[(CalendarId, GoogleIdOf(e))]["description"]!.GetValue<string>());
        Assert.Equal(CalendarGoogleRead.Replaced, (await PlaceAsync(e.Id))!.GoogleNote);
        Assert.Equal("Movie night", (await EventAsync(e.Id)).Title);
        Assert.Equal("Bring snacks", (await EventAsync(e.Id)).Description);
    }

    [Fact]
    public async Task ATimeChangedOnGoogle_ComesIn_AndNothingIsSentBack()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        var starts = e.StartsAt.AddHours(1);
        var ends = e.EndsAt.AddHours(1);

        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g =>
        {
            g["start"]!["dateTime"] = starts.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            g["end"]!["dateTime"] = ends.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        });

        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));
        await PassAsync();

        Assert.Equal(["POST"], Methods());

        var now = await EventAsync(e.Id);
        Assert.Equal(starts, now.StartsAt);
        Assert.Equal(ends, now.EndsAt);

        var place = await PlaceAsync(e.Id);
        Assert.Equal(CalendarGoogleRead.TookTime, place!.GoogleNote);
        Assert.Equal(starts, place.GoogleSeenStartsAt);
    }

    [Fact]
    public async Task AnEventDeletedOnGoogle_IsMadeAgainAtOnce_WithTheNote()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        _google.DeleteOnGoogle(CalendarId, GoogleIdOf(e));
        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));

        await PassAsync();

        Assert.Equal(["POST", "POST"], Methods());

        var place = await PlaceAsync(e.Id);
        Assert.Equal(GoogleEventIds.For(e.Id, 1), place!.ExternalId);
        Assert.Equal(CalendarPlaceStates.Published, place.State);
        Assert.Equal(CalendarGoogleRead.MadeAgain, place.GoogleNote);
        Assert.Equal("confirmed", _google.Events[(CalendarId, GoogleEventIds.For(e.Id, 1))]["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheCalendarsChangesAreReadOnceAMinuteAtMost()
    {
        await SetUpAsync();
        await AddEventAsync();
        await PassAsync();
        Assert.Empty(_google.ChangeLists);

        // Nothing to compare before the first write: the first read is the next pass.
        await PassAsync();
        Assert.Single(_google.ChangeLists);

        _clock.Advance(TimeSpan.FromSeconds(30));
        await PassAsync();
        Assert.Single(_google.ChangeLists);

        _clock.Advance(TimeSpan.FromSeconds(31));
        await PassAsync();
        Assert.Equal(2, _google.ChangeLists.Count);

        var uri = _google.ChangeLists[1].Uri.AbsoluteUri;
        Assert.Contains("showDeleted=true", uri, StringComparison.Ordinal);
        Assert.Contains("orderBy=updated", uri, StringComparison.Ordinal);
        Assert.Contains("updatedMin=", uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEventIsReadJustBeforeItIsWrittenOver_AndAChangeThatCameInMakesTheWriteWait()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();
        await PassAsync();

        // Changed on Google after the last read, and in Modbot a moment later: the read before the
        // write finds it, so it is taken in and never written over unseen.
        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g => g["summary"] = "Film night");
        await EditAsync(e.Id, x => x.Description = "Bring snacks and a friend");
        Settle();

        await PassAsync();

        Assert.Equal(["POST", "GET"], Methods());
        Assert.Equal("Film night", (await EventAsync(e.Id)).Title);
        Assert.Equal(CalendarGoogleRead.TookTitle, (await PlaceAsync(e.Id))!.GoogleNote);

        // The next pass sends what is left of Modbot's edit, with the title that came in.
        Settle();
        await PassAsync();

        Assert.Equal(["POST", "GET", "GET", "PUT"], Methods());

        var written = _google.Events[(CalendarId, GoogleIdOf(e))];
        Assert.Equal("Film night", written["summary"]!.GetValue<string>());
        Assert.Contains("Bring snacks and a friend", written["description"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedListOfChanges_KeepsTheReadPlace_AndTheEditIsTakenInOnTheNextRead()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();
        await PassAsync();

        // The cursor only moves once a change is newer than the place was; put it at a known spot.
        await using (var context = db.NewContext())
        {
            var held = await context.GetSettingsAsync(Ct);
            held.GoogleReadFrom = _clock.UtcNow.AddMinutes(-10);
            await context.SaveChangesAsync(Ct);
        }

        var before = await SettingsAsync();
        Assert.NotNull(before.GoogleReadFrom);

        _google.EditOnGoogle(CalendarId, GoogleIdOf(e), g => g["summary"] = "Movie night: Friday cut");
        _google.Answer = (method, call) =>
            method == HttpMethod.Get && call.EventId is null ? FakeGoogle.Error(HttpStatusCode.ServiceUnavailable, "backendError") : null;

        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));
        await PassAsync();

        var failed = await SettingsAsync();
        Assert.Equal(before.GoogleReadFrom, failed.GoogleReadFrom);
        Assert.Equal(_clock.UtcNow, failed.GoogleReadAt);
        Assert.Equal("Movie night", (await EventAsync(e.Id)).Title);

        // The failed try counts for the once-a-minute limit: no second list inside the minute.
        var lists = _google.ChangeLists.Count;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await PassAsync();
        Assert.Equal(lists, _google.ChangeLists.Count);

        _google.Answer = null;
        _clock.Advance(CalendarGooglePublisher.ReadEvery);
        await PassAsync();

        Assert.Equal("Movie night: Friday cut", (await EventAsync(e.Id)).Title);
        Assert.Equal(CalendarGoogleRead.TookTitle, (await PlaceAsync(e.Id))!.GoogleNote);
    }

    [Fact]
    public async Task ALimitOnTheListOfChanges_StopsTheLane_AndNothingIsWritten()
    {
        await SetUpAsync();
        var e = await AddEventAsync();
        await PassAsync();

        _google.Answer = (method, call) =>
            method == HttpMethod.Get && call.EventId is null ? FakeGoogle.Error((HttpStatusCode)429, "rateLimitExceeded") : null;

        await EditAsync(e.Id, x => x.Title = "Movie night, again");
        Settle();

        var result = await PassAsync();

        Assert.Equal(CalendarGoogleOutcome.Stopped, result.Outcome);
        Assert.Single(_google.ChangeLists);
        Assert.Equal(["POST"], Methods());
        Assert.Equal(_clock.UtcNow + GoogleErrors.LimitStop, (await SettingsAsync()).GoogleStoppedUntil);

        // Never tried again before the stop ends.
        var requests = _google.Requests.Count;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await PassAsync();
        Assert.Equal(requests, _google.Requests.Count);
    }

    [Fact]
    public async Task OneDateOfASeriesMovedOnGoogle_IsPutBackAsModbotHasIt()
    {
        await SetUpAsync();
        var e = await AddEventAsync(x => x.Repeat = CalendarRepeats.Weekly);
        await PassAsync();

        var second = e.StartsAt.AddDays(7);
        _google.ChangeDateOnGoogle(CalendarId, GoogleIdOf(e), second, date =>
        {
            date["start"] = new JsonObject { ["dateTime"] = second.AddHours(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
            date["end"] = new JsonObject { ["dateTime"] = second.AddHours(3).ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
        });

        // Seen in the list; put back by the date step once the row has settled.
        await PassAsync();
        Assert.Empty(_google.InstanceWrites);
        Assert.Equal(CalendarGoogleRead.Replaced, (await PlaceAsync(e.Id))!.GoogleNote);

        Settle();
        await PassAsync();

        var (_, instanceId, body) = Assert.Single(_google.InstanceWrites);
        Assert.StartsWith(GoogleIdOf(e) + "_", instanceId, StringComparison.Ordinal);
        Assert.Equal("Movie night", body["summary"]!.GetValue<string>());
        Assert.Equal(second, DateTimeOffset.Parse(body["start"]!["dateTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(second.AddHours(2), DateTimeOffset.Parse(body["end"]!["dateTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));

        // Nothing of Modbot's own about that date: the row is forgotten once Google has it back.
        await using var after = db.NewContext();
        Assert.False(await after.CalendarDateChanges.AnyAsync(c => c.EventId == e.Id, Ct));
    }

    [Fact]
    public async Task ADateModbotHasNotWrittenYet_IsNotSaidToReplaceAChangeMadeOnGoogle()
    {
        await SetUpAsync();
        var e = await AddEventAsync(x => x.Repeat = CalendarRepeats.Weekly);
        await PassAsync();

        var second = e.StartsAt.AddDays(7);
        await AddDateChangeAsync(e.Id, second, c => c.Title = "Double feature");

        // Google still has its old copy of that date; nobody changed it there.
        _google.ChangeDateOnGoogle(CalendarId, GoogleIdOf(e), second, _ => { });
        _clock.Advance(CalendarGooglePublisher.ReadEvery + TimeSpan.FromSeconds(1));

        await PassAsync();

        Assert.NotEqual(CalendarGoogleRead.Replaced, (await PlaceAsync(e.Id))!.GoogleNote);
        Assert.Equal("Double feature", Assert.Single(_google.InstanceWrites).Body["summary"]!.GetValue<string>());
    }

    private async Task AddDateChangeAsync(Guid id, DateTimeOffset planned, Action<CalendarDateChange> change)
    {
        await using var context = db.NewContext();
        var e = await context.CalendarEvents.SingleAsync(x => x.Id == id, Ct);

        var row = new CalendarDateChange
        {
            Id = Guid.CreateVersion7(),
            EventId = id,
            PlannedStartsAt = planned,
            CreatedAt = _clock.UtcNow,

            // Settled already: the pass after this one sends it.
            UpdatedAt = _clock.UtcNow - CalendarGooglePublisher.SettleFor - TimeSpan.FromSeconds(1),
        };

        change(row);
        e.DateChanges.Add(row);
        await context.SaveChangesAsync(Ct);
    }

    private async Task<CalendarDateChange> DateAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarDateChanges.AsNoTracking().SingleAsync(c => c.EventId == id, Ct);
    }

    private static JsonObject Owned(Guid eventId, string summary) => new()
    {
        ["status"] = "confirmed",
        ["summary"] = summary,
        ["extendedProperties"] = new JsonObject
        {
            ["private"] = new JsonObject { [CalendarGoogleBody.OwnerProperty] = eventId.ToString("D") },
        },
    };

    /// <summary>The key is stored as it is: the protector's own tests cover the encryption.</summary>
    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string? Unprotect(string? ciphertext) => ciphertext;
    }
}
