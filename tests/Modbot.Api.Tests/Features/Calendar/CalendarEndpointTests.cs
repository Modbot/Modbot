using System.Globalization;
using System.Net;
using System.Net.Http;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The calendar's API (calendar design): events stored with a fact for every change, gated on
/// ViewCalendar and ManageCalendar, and the feed behind a token that can be replaced.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CalendarEndpointTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiTestHost> StartAsync()
    {
        await using (var context = db.NewContext())
        {
            await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);
            await context.CalendarFeeds.ExecuteDeleteAsync(Ct);
        }

        return await ApiTestHost.StartAsync(db);
    }

    private static object Body(
        ApiTestHost host, string title = "Movie night", bool draft = false, string repeat = "none", string[]? days = null,
        string description = "Bring snacks", int startsInDays = 2, int? version = null)
    {
        var start = host.Clock.UtcNow.AddDays(startsInDays);

        return new
        {
            title,
            description,
            startsAt = start.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            endsAt = start.AddHours(2).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            timeZone = "UTC",
            repeat,
            repeatDays = days ?? [],
            repeatUntil = (string?)null,
            worldId = "wrld_calendar",
            accessType = "members",
            region = "us",
            category = "hangout",
            languages = new[] { "eng" },
            platforms = new[] { "standalonewindows" },
            tags = Array.Empty<string>(),
            visibility = "group",
            notifyMembers = false,
            publishToVRChat = true,
            publishToDiscord = true,
            postToChannel = false,
            autoOpen = true,
            openMinutesBefore = 10,
            draft,
            version,
        };
    }

    private static async Task<List<string>> TitlesAsync(ApiTestHost host, string cookie, int fromDays, int toDays)
    {
        var now = host.Clock.UtcNow;
        var from = Uri.EscapeDataString(now.AddDays(fromDays).ToString("O", CultureInfo.InvariantCulture));
        var to = Uri.EscapeDataString(now.AddDays(toDays).ToString("O", CultureInfo.InvariantCulture));
        var response = await host.SendJsonAsync(HttpMethod.Get, $"/api/calendar?from={from}&to={to}", null, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return [.. (await ApiTestHost.BodyOf(response, Ct)).GetProperty("events").EnumerateArray().Select(e => e.GetProperty("title").GetString()!)];
    }

    private static async Task<Guid> CreateAsync(ApiTestHost host, string cookie, object body)
    {
        var response = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", body, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiTestHost.BodyOf(response, Ct)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task AnEventCarriesItsWorldsBuildsAndBothPictures_ForTheFormsIconsAndWorldPicture()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var now = host.Clock.UtcNow;
        await using (var context = db.NewContext())
        {
            await context.VRChatWorlds.Where(w => w.WorldId == "wrld_calendar").ExecuteDeleteAsync(Ct);
            context.VRChatWorlds.Add(new VRChatWorld
            {
                WorldId = "wrld_calendar",
                Name = "Calendar world",
                ImageUrl = "https://api.vrchat.cloud/api/1/file/file_full/1/file",
                ThumbnailImageUrl = "https://api.vrchat.cloud/api/1/image/file_full/1/256",
                Platforms = "[\"android\",\"standalonewindows\"]",
                FirstSeenAt = now,
                LastSeenAt = now,
                LastRefreshedAt = now,
            });
            await context.SaveChangesAsync(Ct);
        }

        await CreateAsync(host, manager, Body(host));

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, manager, Ct), Ct);
        var e = Assert.Single(view.GetProperty("events").EnumerateArray());

        Assert.Equal("https://api.vrchat.cloud/api/1/file/file_full/1/file", e.GetProperty("worldImageUrl").GetString());
        Assert.Equal("https://api.vrchat.cloud/api/1/image/file_full/1/256", e.GetProperty("worldThumbnailUrl").GetString());
        Assert.Equal(["android", "standalonewindows"], e.GetProperty("worldPlatforms").EnumerateArray().Select(p => p.GetString()).ToArray());
    }

    [Fact]
    public async Task SeeingTheCalendarNeedsSeeCalendar()
    {
        await using var host = await StartAsync();
        var (_, nobody) = await host.SignedInAsync(ModbotPermissions.ViewMembers, Ct);
        var (_, viewer) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, nobody, Ct)).StatusCode);

        var response = await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, viewer, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await ApiTestHost.BodyOf(response, Ct)).GetProperty("canManage").GetBoolean());
    }

    [Fact]
    public async Task PlanningAnEventNeedsManageCalendar_AndIsAFact()
    {
        await using var host = await StartAsync();
        var (_, viewer) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var refused = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", Body(host), viewer, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var id = await CreateAsync(host, manager, Body(host));

        Assert.Single(await host.FactsAsync(FactType.PlannedEventCreated, id.ToString(), Ct));

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, viewer, Ct), Ct);
        var e = Assert.Single(view.GetProperty("events").EnumerateArray());
        Assert.Equal("scheduled", e.GetProperty("state").GetString());
        Assert.Equal(1, e.GetProperty("occurrences").GetArrayLength());
    }

    [Fact]
    public async Task ChangingAnEventBumpsItsVersion_AndRecordsBeforeAndAfter()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        var response = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, "Movie night: Alien"), manager, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await ApiTestHost.BodyOf(response, Ct);
        Assert.Equal(2, body.GetProperty("version").GetInt32());

        var fact = Assert.Single(await host.FactsAsync(FactType.PlannedEventChanged, id.ToString(), Ct));
        Assert.Contains("Movie night: Alien", fact.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCalendarReadsOnlyTheEventsWithADateOnScreen_AndEveryDraft()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        await CreateAsync(host, manager, Body(host, "Soon", startsInDays: 2));
        await CreateAsync(host, manager, Body(host, "Later", startsInDays: 40));
        await CreateAsync(host, manager, Body(host, "Every week", repeat: "weekly", days: [], startsInDays: 2));
        await CreateAsync(host, manager, Body(host, "Idea", draft: true, startsInDays: 100));

        // The next ten days: the one-off event this week and the repeat, no one-off event of next month.
        Assert.Equal(["Every week", "Idea", "Soon"], (await TitlesAsync(host, manager, 0, 10)).Order().ToList());

        // Next month: the repeat reaches it, the event this week does not.
        Assert.Equal(["Every week", "Idea", "Later"], (await TitlesAsync(host, manager, 38, 45)).Order().ToList());

        // A stretch with nothing of its own: only the repeat and the draft.
        Assert.Equal(["Every week", "Idea"], (await TitlesAsync(host, manager, 12, 30)).Order().ToList());
    }

    [Fact]
    public async Task ASaveIsRefusedWhenTheEventChangedSinceTheFormOpened()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        // Two people open the event at version 1; the first saves.
        var first = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, "First edit", version: 1), manager, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, (await ApiTestHost.BodyOf(first, Ct)).GetProperty("version").GetInt32());

        var second = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, "Second edit", version: 1), manager, Ct);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("This event was changed since you opened it.", (await ApiTestHost.BodyOf(second, Ct)).GetProperty("error").GetString());

        await using (var context = db.NewContext())
        {
            var stored = await context.CalendarEvents.SingleAsync(e => e.Id == id, Ct);
            Assert.Equal("First edit", stored.Title);
            Assert.Equal(2, stored.Version);
        }

        // Opened again, at version 2, it saves; and a caller that sends no version saves as before.
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, "Third edit", version: 2), manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, "Fourth edit"), manager, Ct)).StatusCode);
    }

    [Fact]
    public async Task AWeeklyEventAlwaysIncludesTheDayItStartsOn()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", Body(host, repeat: "weekly", days: []), manager, Ct);
        var body = await ApiTestHost.BodyOf(response, Ct);

        var startDay = host.Clock.UtcNow.AddDays(2).DayOfWeek.ToString()[..2].ToUpperInvariant();
        Assert.Equal(startDay, Assert.Single(body.GetProperty("repeatDays").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task AnEndBeforeTheStartIsRefused()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ManageCalendar, Ct);

        var start = host.Clock.UtcNow.AddDays(2);
        var body = new
        {
            title = "Backwards",
            startsAt = start.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            endsAt = start.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            timeZone = "UTC",
        };

        var response = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", body, manager, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnEventForVRChatNeedsADescription_ButADraftDoesNot()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ManageCalendar, Ct);

        var refused = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", Body(host, description: "  "), manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("VRChat's calendar needs a description.", (await ApiTestHost.BodyOf(refused, Ct)).GetProperty("error").GetString());

        var id = await CreateAsync(host, manager, Body(host, draft: true, description: ""));

        var publish = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, description: ""), manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
    }

    [Fact]
    public async Task CancellingAndDeletingAreFacts_AndADeletedEventLeavesTheCalendar()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/cancel", null, manager, Ct)).StatusCode);

        await using (var context = db.NewContext())
            Assert.Equal(CalendarEventStates.Cancelled, (await context.CalendarEvents.SingleAsync(e => e.Id == id, Ct)).State);

        Assert.Single(await host.FactsAsync(FactType.PlannedEventCancelled, id.ToString(), Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Delete, $"/api/calendar/events/{id}", null, manager, Ct)).StatusCode);
        Assert.Single(await host.FactsAsync(FactType.PlannedEventDeleted, id.ToString(), Ct));

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, manager, Ct), Ct);
        Assert.Equal(0, view.GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task ADeletedEventComesBackWithUndo_ScheduledAgain()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        Assert.Equal(HttpStatusCode.NotFound, (await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/restore", null, manager, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Delete, $"/api/calendar/events/{id}", null, manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/restore", null, manager, Ct)).StatusCode);

        await using (var context = db.NewContext())
        {
            var restored = await context.CalendarEvents.SingleAsync(e => e.Id == id, Ct);
            Assert.Null(restored.DeletedAt);
            Assert.Null(restored.CancelledAt);
            Assert.Equal(CalendarEventStates.Scheduled, restored.State);
        }

        // An event cancelled before it was deleted stays cancelled.
        var cancelled = await CreateAsync(host, manager, Body(host));
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{cancelled}/cancel", null, manager, Ct);

        // The test clock stands still, and Undo tells the two apart by the time; on a real clock the
        // delete comes later than the cancel.
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        await host.SendJsonAsync(HttpMethod.Delete, $"/api/calendar/events/{cancelled}", null, manager, Ct);
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{cancelled}/restore", null, manager, Ct);

        await using var after = db.NewContext();
        var back = await after.CalendarEvents.SingleAsync(e => e.Id == cancelled, Ct);
        Assert.Null(back.DeletedAt);
        Assert.Equal(CalendarEventStates.Cancelled, back.State);
    }

    [Fact]
    public async Task TheFeedIsBehindAToken_AndANewLinkStopsTheOldOne()
    {
        await using var host = await StartAsync();
        var (_, viewer) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        // The database is shared with the other tests in this class, and some of them make a link
        // too; only the two made here count.
        var regeneratedBefore = (await host.FactsAsync(FactType.CalendarFeedRegenerated, "calendar-feed", Ct)).Count;

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Get, "/api/calendar/feed", null, viewer, Ct)).StatusCode);

        var first = (await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/feed", null, manager, Ct), Ct))
            .GetProperty("path").GetString()!;

        // No cookie: the token is the key.
        var feed = await host.Client.GetAsync(first, Ct);
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        Assert.Equal("text/calendar", feed.Content.Headers.ContentType?.MediaType);

        var text = await feed.Content.ReadAsStringAsync(Ct);
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"UID:{id:D}@modbot", text, StringComparison.Ordinal);

        // Shown again, the same link.
        var shown = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar/feed", null, manager, Ct), Ct);
        Assert.Equal(first, shown.GetProperty("path").GetString());

        var second = (await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/feed", null, manager, Ct), Ct))
            .GetProperty("path").GetString()!;

        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(first, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(second, Ct)).StatusCode);

        Assert.Equal(regeneratedBefore + 2, (await host.FactsAsync(FactType.CalendarFeedRegenerated, "calendar-feed", Ct)).Count);
    }

    [Fact]
    public async Task ACancelledEventStaysInTheFeedAsCancelled_ButADeletedOneLeaves()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var id = await CreateAsync(host, manager, Body(host));

        var path = (await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/feed", null, manager, Ct), Ct))
            .GetProperty("path").GetString()!;

        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/cancel", null, manager, Ct);

        var cancelled = await (await host.Client.GetAsync(path, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains($"UID:{id:D}@modbot", cancelled, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED", cancelled, StringComparison.Ordinal);

        await host.SendJsonAsync(HttpMethod.Delete, $"/api/calendar/events/{id}", null, manager, Ct);

        var deleted = await (await host.Client.GetAsync(path, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain($"UID:{id:D}@modbot", deleted, StringComparison.Ordinal);
    }
}
