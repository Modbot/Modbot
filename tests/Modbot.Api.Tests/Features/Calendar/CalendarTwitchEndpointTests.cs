using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// The calendar's endpoints for the Twitch schedule (Twitch schedule plan §4.8): the tick that starts on
/// for a new event everyone may see, and readiness.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CalendarTwitchEndpointTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiTestHost> StartAsync(bool twitchSetUp, bool scheduleOn = true)
    {
        await using (var context = db.NewContext())
        {
            await context.CalendarDateChanges.ExecuteDeleteAsync(Ct);
            await context.CalendarEventPlaces.ExecuteDeleteAsync(Ct);
            await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

            var settings = await context.GetSettingsAsync(Ct);
            settings.TwitchClientId = twitchSetUp ? "client" : null;
            settings.TwitchClientSecretEncrypted = twitchSetUp ? "sealed" : null;
            settings.TwitchCheckedAt = twitchSetUp ? DateTimeOffset.UnixEpoch : null;
            settings.TwitchProblem = null;
            settings.TwitchUserTokenEncrypted = twitchSetUp ? "sealed" : null;
            settings.TwitchScheduleProblem = null;
            settings.TwitchScheduleOn = twitchSetUp && scheduleOn;
            settings.TwitchScheduleRemoving = false;
            await context.SaveChangesAsync(Ct);
        }

        return await ApiTestHost.StartAsync(db);
    }

    private static Dictionary<string, object?> Event(ApiTestHost host, string visibility, bool? publishToTwitch = null)
    {
        var start = host.Clock.UtcNow.AddDays(2);

        var body = new Dictionary<string, object?>
        {
            ["title"] = "Movie night",
            ["description"] = "Bring snacks",
            ["startsAt"] = start.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            ["endsAt"] = start.AddHours(2).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            ["timeZone"] = "UTC",
            ["repeat"] = "none",
            ["repeatDays"] = Array.Empty<string>(),
            ["repeatUntil"] = null,
            ["worldId"] = "wrld_calendar",
            ["accessType"] = "public",
            ["region"] = "us",
            ["category"] = "film_media",
            ["languages"] = new[] { "eng" },
            ["platforms"] = new[] { "standalonewindows" },
            ["tags"] = Array.Empty<string>(),
            ["visibility"] = visibility,
            ["notifyMembers"] = false,
            ["publishToVRChat"] = false,
            ["publishToDiscord"] = false,
            ["postToChannel"] = false,
            ["channelId"] = null,
            ["autoOpen"] = false,
            ["openMinutesBefore"] = 10,
            ["draft"] = false,
        };

        if (publishToTwitch is { } ticked)
            body["publishToTwitch"] = ticked;

        return body;
    }

    private static async Task<Guid> CreateAsync(ApiTestHost host, string cookie, object body)
    {
        var response = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", body, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiTestHost.BodyOf(response, Ct)).GetProperty("id").GetGuid();
    }

    private async Task<CalendarEvent> EventAsync(Guid id)
    {
        await using var context = db.NewContext();
        return await context.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == id, Ct);
    }

    [Fact]
    public async Task ANewEventEveryoneMaySeeStartsTicked_OnceTwitchIsSetUp_AndAMembersOnlyOneDoesNot()
    {
        await using var host = await StartAsync(twitchSetUp: true);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var everyone = await CreateAsync(host, cookie, Event(host, "public"));
        var members = await CreateAsync(host, cookie, Event(host, "group"));
        var unticked = await CreateAsync(host, cookie, Event(host, "public", publishToTwitch: false));

        Assert.True((await EventAsync(everyone)).PublishToTwitch);
        Assert.False((await EventAsync(members)).PublishToTwitch);
        Assert.False((await EventAsync(unticked)).PublishToTwitch);

        // An edit that does not say keeps the tick.
        var edited = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{everyone}", Event(host, "public"), cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.True((await EventAsync(everyone)).PublishToTwitch);
        Assert.True((await ApiTestHost.BodyOf(edited, Ct)).GetProperty("publishToTwitch").GetBoolean());
    }

    [Fact]
    public async Task WithoutTwitchANewEventIsNotTicked_AndReadinessSaysSo()
    {
        await using var host = await StartAsync(twitchSetUp: false);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var id = await CreateAsync(host, cookie, Event(host, "public"));
        Assert.False((await EventAsync(id)).PublishToTwitch);

        var calendar = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, cookie, Ct), Ct);
        Assert.False(calendar.GetProperty("ready").GetProperty("twitch").GetBoolean());
    }

    [Fact]
    public async Task ReadinessSaysTwitchOnlyWhileItIsSetUpAndTheScheduleIsOn()
    {
        await using (var host = await StartAsync(twitchSetUp: true))
        {
            var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
            var calendar = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, cookie, Ct), Ct);
            Assert.True(calendar.GetProperty("ready").GetProperty("twitch").GetBoolean());
        }

        await using (var host = await StartAsync(twitchSetUp: true, scheduleOn: false))
        {
            var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
            var calendar = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, "/api/calendar", null, cookie, Ct), Ct);
            Assert.False(calendar.GetProperty("ready").GetProperty("twitch").GetBoolean());
        }
    }
}
