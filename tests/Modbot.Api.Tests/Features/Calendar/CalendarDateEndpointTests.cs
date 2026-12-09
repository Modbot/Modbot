using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Calendar;

/// <summary>
/// Calendar design §2.2: one date of a repeating event cancelled or changed on its own -- what a
/// drag's "This date" and the popup's "This date" send -- leaving the other dates as they are.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CalendarDateEndpointTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiTestHost> StartAsync()
    {
        await using (var context = db.NewContext())
            await context.CalendarEvents.IgnoreAutoIncludes().ExecuteDeleteAsync(Ct);

        return await ApiTestHost.StartAsync(db);
    }

    private static object Body(ApiTestHost host, string repeat = "daily", int hourShift = 0, string accessType = "members")
    {
        var start = host.Clock.UtcNow.AddDays(2).AddHours(hourShift);

        return new
        {
            title = "Movie night",
            description = "Bring snacks",
            startsAt = start.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            endsAt = start.AddHours(2).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            timeZone = "UTC",
            repeat,
            repeatDays = Array.Empty<string>(),
            repeatUntil = (string?)null,
            worldId = "wrld_calendar",
            accessType,
            region = "us",
            category = "hangout",
            languages = Array.Empty<string>(),
            platforms = Array.Empty<string>(),
            tags = Array.Empty<string>(),
            visibility = "group",
            notifyMembers = false,
            publishToVRChat = true,
            publishToDiscord = true,
            postToChannel = false,
            autoOpen = false,
            openMinutesBefore = 10,
            draft = false,
        };
    }

    private static async Task<(Guid Id, List<JsonElement> Dates)> CreateAsync(ApiTestHost host, string cookie, object body)
    {
        var response = await host.SendJsonAsync(HttpMethod.Post, "/api/calendar/events", body, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await ApiTestHost.BodyOf(response, Ct);
        return (view.GetProperty("id").GetGuid(), [.. view.GetProperty("occurrences").EnumerateArray()]);
    }

    private static async Task<JsonElement> EventAsync(ApiTestHost host, string cookie, Guid id) =>
        await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, $"/api/calendar/events/{id}", null, cookie, Ct), Ct);

    private static DateTimeOffset At(JsonElement date, string name) => date.GetProperty(name).GetDateTimeOffset();

    private static string Iso(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static string DatePath(Guid id, DateTimeOffset planned) =>
        $"/api/calendar/events/{id}/dates?plannedStartsAt={Uri.EscapeDataString(Iso(planned))}";

    /// <summary>What the form of one date is filled in from: that date's values, as the one-date endpoint gives them.</summary>
    private static async Task<JsonObject> ValuesOfAsync(ApiTestHost host, string cookie, Guid id, DateTimeOffset planned)
    {
        var response = await host.SendJsonAsync(HttpMethod.Get, DatePath(id, planned), null, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var date = await ApiTestHost.BodyOf(response, Ct);
        return JsonNode.Parse(date.GetProperty("values").GetRawText())!.AsObject();
    }

    /// <summary>Saves the form of one date: its times as planned, its words unchanged, and these values.</summary>
    private static Task<HttpResponseMessage> PutValuesAsync(
        ApiTestHost host, string cookie, Guid id, DateTimeOffset planned, JsonObject values) =>
        host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new JsonObject
            {
                ["plannedStartsAt"] = Iso(planned),
                ["startsAt"] = Iso(planned),
                ["endsAt"] = Iso(planned.AddHours(2)),
                ["title"] = null,
                ["description"] = null,
                // A copy: a JSON node can sit under one parent only, and a test saves the same values twice.
                ["values"] = values.DeepClone(),
            },
            cookie,
            Ct);

    private static bool HasValues(JsonElement date) =>
        date.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object;

    private async Task<CalendarDateOwnValues?> OwnValuesAsync(Guid id)
    {
        await using var context = db.NewContext();
        return (await context.CalendarDateChanges.AsNoTracking().SingleAsync(c => c.EventId == id, Ct)).OwnValues;
    }

    [Fact]
    public async Task MovingOneDateMovesOnlyThatDate_AndIsAFact()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        var moved = second.AddHours(3);

        var response = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = moved, endsAt = moved.AddHours(2), title = (string?)null, description = (string?)null },
            manager,
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var after = (await EventAsync(host, manager, id)).GetProperty("occurrences").EnumerateArray().ToList();
        Assert.Equal(At(dates[0], "startsAt"), At(after[0], "startsAt"));
        Assert.Equal(moved, At(after[1], "startsAt"));
        Assert.Equal(second, At(after[1], "plannedStartsAt"));
        Assert.Equal(At(dates[2], "startsAt"), At(after[2], "startsAt"));

        var fact = Assert.Single(await host.FactsAsync(FactType.PlannedDateChanged, id.ToString(), Ct));
        Assert.Contains("before", fact.Data, StringComparison.Ordinal);
        Assert.Empty(await host.FactsAsync(FactType.PlannedEventChanged, id.ToString(), Ct));
    }

    [Fact]
    public async Task ADatesOwnTitleMayNotHoldALink_ButItsDescriptionMay()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        var at = At(dates[1], "startsAt");

        var refused = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = at, endsAt = at.AddHours(2), title = "Special {{Google event}}", description = (string?)null },
            manager,
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var allowed = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = at, endsAt = at.AddHours(2), title = "Special", description = "More: {{Google event}}" },
            manager,
            Ct);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task PuttingADateBackAsPlannedLeavesNothingOfItsOwn()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        var path = $"/api/calendar/events/{id}/dates";

        await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = second, startsAt = second.AddHours(1), endsAt = second.AddHours(3), title = (string?)null, description = (string?)null }, manager, Ct);

        // An undo sends the planned time back.
        var undone = await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = second, startsAt = second, endsAt = second.AddHours(2), title = (string?)null, description = (string?)null }, manager, Ct);
        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);

        await using var context = db.NewContext();
        Assert.False(await context.CalendarDateChanges.AnyAsync(c => c.EventId == id, Ct));
    }

    [Fact]
    public async Task PuttingBackADateVRChatWasSentKeepsItsRow_SoThePlannedDateIsSentBack()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        var path = $"/api/calendar/events/{id}/dates";

        await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = second, startsAt = second.AddHours(1), endsAt = second.AddHours(3), title = (string?)null, description = (string?)null }, manager, Ct);

        // What the publisher leaves once VRChat has the move.
        await using (var context = db.NewContext())
        {
            var row = await context.CalendarDateChanges.SingleAsync(c => c.EventId == id, Ct);
            row.VRChatId = "occ_2";
            row.VRChatSentFingerprint = "sent";
            await context.SaveChangesAsync(Ct);
        }

        await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = second, startsAt = second, endsAt = second.AddHours(2), title = (string?)null, description = (string?)null }, manager, Ct);

        await using var check = db.NewContext();
        var kept = await check.CalendarDateChanges.SingleAsync(c => c.EventId == id, Ct);
        Assert.Null(kept.StartsAt);
        Assert.Null(kept.EndsAt);
        Assert.Equal("sent", kept.VRChatSentFingerprint);
    }

    [Fact]
    public async Task ADateOnVRChatCannotMovePastTheNextDate()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        var pastThird = At(dates[2], "startsAt").AddHours(1);

        var response = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = pastThird, endsAt = pastThird.AddHours(2), title = (string?)null, description = (string?)null },
            manager,
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("past the next date", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingOneDateLeavesTheOthers_AndListsItAsCancelled()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");

        var response = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var view = await EventAsync(host, manager, id);
        Assert.Equal("scheduled", view.GetProperty("state").GetString());
        Assert.DoesNotContain(view.GetProperty("occurrences").EnumerateArray(), o => At(o, "startsAt") == second);
        Assert.Equal(second, At(Assert.Single(view.GetProperty("cancelledDates").EnumerateArray()), "startsAt"));

        Assert.Single(await host.FactsAsync(FactType.PlannedDateCancelled, id.ToString(), Ct));
        Assert.Empty(await host.FactsAsync(FactType.PlannedEventCancelled, id.ToString(), Ct));

        // Twice is the same as once.
        var again = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Single(await host.FactsAsync(FactType.PlannedDateCancelled, id.ToString(), Ct));
    }

    [Fact]
    public async Task ACancelledDateCanBeBroughtBack_AndBringingBackTwiceIsTheSameAsOnce()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);

        var response = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/bring-back", new { plannedStartsAt = second }, manager, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var view = await EventAsync(host, manager, id);
        Assert.Contains(view.GetProperty("occurrences").EnumerateArray(), o => At(o, "startsAt") == second);
        Assert.Empty(view.GetProperty("cancelledDates").EnumerateArray());
        Assert.Single(await host.FactsAsync(FactType.PlannedDateChanged, id.ToString(), Ct));

        var again = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/bring-back", new { plannedStartsAt = second }, manager, Ct);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Single(await host.FactsAsync(FactType.PlannedDateChanged, id.ToString(), Ct));

        var notADate = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/bring-back", new { plannedStartsAt = second.AddMinutes(5) }, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, notADate.StatusCode);
    }

    [Fact]
    public async Task CancellingOneDateWithTheTickAsksForAPostInTheEventsChannel()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        // No channel: nothing to post in.
        var (bare, bareDates) = await CreateAsync(host, manager, Body(host));
        var refused = await host.SendJsonAsync(
            HttpMethod.Post, $"/api/calendar/events/{bare}/dates/cancel",
            new { plannedStartsAt = At(bareDates[1], "plannedStartsAt"), postInChannel = true }, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        await using (var context = db.NewContext())
        {
            var e = await context.CalendarEvents.SingleAsync(x => x.Id == bare, Ct);
            e.ChannelId = "222222222222222222";
            await context.SaveChangesAsync(Ct);
        }

        var posted = await host.SendJsonAsync(
            HttpMethod.Post, $"/api/calendar/events/{bare}/dates/cancel",
            new { plannedStartsAt = At(bareDates[1], "plannedStartsAt"), postInChannel = true }, manager, Ct);
        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);

        await using var check = db.NewContext();
        Assert.Equal("222222222222222222", (await check.CalendarDateChanges.SingleAsync(c => c.EventId == bare, Ct)).CancelPostChannelId);
    }

    [Fact]
    public async Task CancellingTheNextDateMovesTheEventOnToTheOneAfter()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = At(dates[0], "plannedStartsAt") }, manager, Ct);

        var view = await EventAsync(host, manager, id);
        Assert.Equal(At(dates[1], "startsAt"), At(view, "occurrenceStartsAt"));
    }

    [Fact]
    public async Task MovingTheWholeSeriesKeepsACancelledDateCancelled()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var second = At(dates[1], "plannedStartsAt");
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);

        // "All dates", an hour later.
        var response = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, hourShift: 1), manager, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var view = await EventAsync(host, manager, id);
        Assert.Equal(second.AddHours(1), At(Assert.Single(view.GetProperty("cancelledDates").EnumerateArray()), "startsAt"));
        Assert.DoesNotContain(view.GetProperty("occurrences").EnumerateArray(), o => At(o, "startsAt") == second.AddHours(1));
    }

    [Fact]
    public async Task MovingTheWholeSeriesToAnotherDayKeepsACancelledDateCancelled()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host, repeat: "weekly"));

        var second = At(dates[1], "plannedStartsAt");
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);

        // "All dates", dragged a day later.
        var response = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, repeat: "weekly", hourShift: 24), manager, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var view = await EventAsync(host, manager, id);
        Assert.Equal(second.AddDays(1), At(Assert.Single(view.GetProperty("cancelledDates").EnumerateArray()), "startsAt"));
        Assert.DoesNotContain(view.GetProperty("occurrences").EnumerateArray(), o => At(o, "startsAt") == second.AddDays(1));
    }

    [Fact]
    public async Task ASaveThatWouldLoseACancelledDateIsRefusedUntilAgreed()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host, repeat: "weekly"));

        var second = At(dates[1], "plannedStartsAt");
        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second }, manager, Ct);

        // The event stops repeating: the cancelled date has no date to follow.
        var refused = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, repeat: "none"), manager, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var lost = Assert.Single((await ApiTestHost.BodyOf(refused, Ct)).GetProperty("droppedDates").EnumerateArray());
        Assert.Equal(second, At(lost, "plannedStartsAt"));
        Assert.True(lost.GetProperty("cancelled").GetBoolean());

        // Nothing was saved.
        var unchanged = await EventAsync(host, manager, id);
        Assert.Equal("weekly", unchanged.GetProperty("repeat").GetString());
        Assert.Single(unchanged.GetProperty("cancelledDates").EnumerateArray());

        var agreed = JsonSerializer.SerializeToNode(Body(host, repeat: "none"))!.AsObject();
        agreed["agreedToDrop"] = true;
        var saved = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", agreed, manager, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Empty((await EventAsync(host, manager, id)).GetProperty("cancelledDates").EnumerateArray());
    }

    [Fact]
    public async Task ADateIsRefused_ForAOneOffEvent_ATimeTheRepeatDoesNotHave_OrOntoAnotherDate()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        var (once, onceDates) = await CreateAsync(host, manager, Body(host, repeat: "none"));
        var onlyDate = At(onceDates[0], "startsAt");
        var notRepeating = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{once}/dates/cancel", new { plannedStartsAt = onlyDate }, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, notRepeating.StatusCode);

        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var notADate = await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = second.AddMinutes(5) }, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, notADate.StatusCode);

        var third = At(dates[2], "startsAt");
        var onto = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = third, endsAt = third.AddHours(2), title = (string?)null, description = (string?)null },
            manager,
            Ct);
        Assert.Equal(HttpStatusCode.BadRequest, onto.StatusCode);
    }

    [Fact]
    public async Task ADateThatHasStartedKeepsItsStart_ButItsEndCanChange()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var first = At(dates[0], "plannedStartsAt");
        host.Clock.Advance(first - host.Clock.UtcNow + TimeSpan.FromMinutes(30));

        var path = $"/api/calendar/events/{id}/dates";

        var moved = await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = first, startsAt = first.AddHours(1), endsAt = first.AddHours(3), title = (string?)null, description = (string?)null }, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);

        var longer = await host.SendJsonAsync(HttpMethod.Put, path, new { plannedStartsAt = first, startsAt = first, endsAt = first.AddHours(3), title = (string?)null, description = (string?)null }, manager, Ct);
        Assert.Equal(HttpStatusCode.OK, longer.StatusCode);
    }

    [Fact]
    public async Task ChangingOneDateNeedsManageCalendar()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (_, viewer) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));

        var refused = await host.SendJsonAsync(
            HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = At(dates[1], "plannedStartsAt") }, viewer, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task ADateWithOwnValuesKeepsThemWhenMovedWithTheOldBody()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var values = await ValuesOfAsync(host, manager, id, second);
        values["region"] = "eu";
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, values)).StatusCode);

        // The drag's body, with no values: the times move, and what the date says for itself stays.
        var moved = second.AddHours(3);
        var response = await host.SendJsonAsync(
            HttpMethod.Put,
            $"/api/calendar/events/{id}/dates",
            new { plannedStartsAt = second, startsAt = moved, endsAt = moved.AddHours(2), title = (string?)null, description = (string?)null },
            manager,
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("eu", (await OwnValuesAsync(id))!.Region!.Value);

        var date = (await EventAsync(host, manager, id)).GetProperty("occurrences").EnumerateArray().ElementAt(1);
        Assert.Equal(moved, At(date, "startsAt"));
        Assert.Equal("eu", date.GetProperty("values").GetProperty("region").GetString());
    }

    [Fact]
    public async Task TheValuesOfADateKeepOnlyWhatDiffersFromTheSeries()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var values = await ValuesOfAsync(host, manager, id, second);
        values["region"] = "eu";
        values["vrChatTitle"] = "Movie night on VRChat";

        var response = await PutValuesAsync(host, manager, id, second, values);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var own = (await OwnValuesAsync(id))!;
        Assert.Equal("eu", own.Region!.Value);
        Assert.Equal("Movie night on VRChat", own.VRChatTitle!.Value);

        // Everything else the form sent says what the series says, so it is not kept: it follows the series.
        Assert.Null(own.AccessType);
        Assert.Null(own.WorldId);
        Assert.Null(own.Category);
        Assert.Null(own.Visibility);
        Assert.Null(own.Languages);
        Assert.Null(own.DiscordTitle);

        var fact = Assert.Single(await host.FactsAsync(FactType.PlannedDateChanged, id.ToString(), Ct));
        Assert.Contains("region", fact.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendingTheValuesAsTheyAreStoresNothing_AndPutsBackTheValuesOfADate()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var untouched = await PutValuesAsync(host, manager, id, second, await ValuesOfAsync(host, manager, id, second));
        Assert.Equal(HttpStatusCode.OK, untouched.StatusCode);

        await using (var context = db.NewContext())
            Assert.False(await context.CalendarDateChanges.AnyAsync(c => c.EventId == id, Ct));

        var values = await ValuesOfAsync(host, manager, id, second);
        values["region"] = "eu";
        await PutValuesAsync(host, manager, id, second, values);
        Assert.NotNull(await OwnValuesAsync(id));

        // The form of the date with the series' value in it again: the date follows the series, and nothing of its own is left.
        values["region"] = "us";
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, values)).StatusCode);

        await using var after = db.NewContext();
        Assert.False(await after.CalendarDateChanges.AnyAsync(c => c.EventId == id, Ct));
    }

    [Fact]
    public async Task ASeriesRuleRefusesADatesValuesWithTheSameAnswerAsTheSeriesForm()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var tooLong = await ValuesOfAsync(host, manager, id, second);
        tooLong["vrChatTitle"] = new string('x', CalendarEvent.MaxTitleLength + 1);

        var refused = await PutValuesAsync(host, manager, id, second, tooLong);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var answer = await ApiTestHost.BodyOf(refused, Ct);
        Assert.Equal(JsonValueKind.String, answer.GetProperty("error").ValueKind);
        Assert.NotEmpty(answer.GetProperty("problems").EnumerateArray());

        // The same value on the series form is refused the same way.
        var seriesBody = JsonSerializer.SerializeToNode(Body(host))!.AsObject();
        seriesBody["vrChatTitle"] = new string('x', CalendarEvent.MaxTitleLength + 1);
        var seriesRefused = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", seriesBody, manager, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, seriesRefused.StatusCode);
        Assert.Equal(
            answer.GetProperty("problems").EnumerateArray().Select(p => p.GetString()),
            (await ApiTestHost.BodyOf(seriesRefused, Ct)).GetProperty("problems").EnumerateArray().Select(p => p.GetString()));

        var gone = await ValuesOfAsync(host, manager, id, second);
        gone["coverPictureId"] = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await PutValuesAsync(host, manager, id, second, gone)).StatusCode);

        // Nothing was stored for the refused saves.
        await using var context = db.NewContext();
        Assert.False(await context.CalendarDateChanges.AnyAsync(c => c.EventId == id, Ct));
    }

    [Fact]
    public async Task ADatesOwnValuesSurviveALaterEditOfTheSeries_WhileTheOtherDatesFollowIt()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var values = await ValuesOfAsync(host, manager, id, second);
        values["region"] = "eu";
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, values)).StatusCode);

        // The series, an hour later (the dates are matched again by their day) and open to the public.
        var response = await host.SendJsonAsync(HttpMethod.Put, $"/api/calendar/events/{id}", Body(host, hourShift: 1, accessType: "public"), manager, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var own = (await OwnValuesAsync(id))!;
        Assert.Equal("eu", own.Region!.Value);
        Assert.Null(own.AccessType);

        var occurrences = (await EventAsync(host, manager, id)).GetProperty("occurrences").EnumerateArray().ToList();
        var date = occurrences[1];
        Assert.Equal(second.AddHours(1), At(date, "startsAt"));
        Assert.Equal("eu", date.GetProperty("values").GetProperty("region").GetString());
        Assert.Equal("public", date.GetProperty("values").GetProperty("accessType").GetString());

        // A date that kept nothing of its own says what the series says now.
        var other = await ValuesOfAsync(host, manager, id, At(occurrences[2], "plannedStartsAt"));
        Assert.Equal("us", other["region"]!.GetValue<string>());
        Assert.Equal("public", other["accessType"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnlyADateWithValuesOfItsOwnCarriesThemInTheEvent_AndTheOneDateEndpointAlwaysDoes()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);
        var (_, viewer) = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
        var (id, dates) = await CreateAsync(host, manager, Body(host));
        var second = At(dates[1], "plannedStartsAt");

        var values = await ValuesOfAsync(host, manager, id, second);
        values["region"] = "eu";
        await PutValuesAsync(host, manager, id, second, values);

        var occurrences = (await EventAsync(host, manager, id)).GetProperty("occurrences").EnumerateArray().ToList();
        Assert.False(HasValues(occurrences[0]));
        Assert.True(HasValues(occurrences[1]));
        Assert.False(HasValues(occurrences[2]));

        // The one-date endpoint fills them in for any date, for the form of that date, and what is the series' is the series'.
        var third = At(occurrences[2], "plannedStartsAt");
        var asked = await host.SendJsonAsync(HttpMethod.Get, DatePath(id, third), null, viewer, Ct);
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        var date = await ApiTestHost.BodyOf(asked, Ct);
        Assert.Equal(third, At(date, "plannedStartsAt"));
        var shown = date.GetProperty("values");
        Assert.Equal("us", shown.GetProperty("region").GetString());
        Assert.Equal("daily", shown.GetProperty("repeat").GetString());
        Assert.Equal("UTC", shown.GetProperty("timeZone").GetString());

        var notADate = await host.SendJsonAsync(HttpMethod.Get, DatePath(id, third.AddMinutes(5)), null, manager, Ct);
        Assert.Equal(HttpStatusCode.NotFound, notADate.StatusCode);

        var noEvent = await host.SendJsonAsync(HttpMethod.Get, DatePath(Guid.NewGuid(), third), null, manager, Ct);
        Assert.Equal(HttpStatusCode.NotFound, noEvent.StatusCode);

        await host.SendJsonAsync(HttpMethod.Post, $"/api/calendar/events/{id}/dates/cancel", new { plannedStartsAt = third }, manager, Ct);
        var cancelled = await host.SendJsonAsync(HttpMethod.Get, DatePath(id, third), null, manager, Ct);
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
    }

    [Fact]
    public async Task ADateOfASeriesThatPicksFromAListFollowsTheListUnlessItNamesAWorldOfItsOwn()
    {
        await using var host = await StartAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ViewCalendar | ModbotPermissions.ManageCalendar, Ct);

        string[] worlds = ["wrld_date_list_a", "wrld_date_list_b"];
        await using (var context = db.NewContext())
        {
            foreach (var world in worlds)
            {
                if (await context.VRChatWorlds.AnyAsync(w => w.WorldId == world, Ct))
                    continue;

                context.VRChatWorlds.Add(new VRChatWorld
                {
                    WorldId = world,
                    Name = world,
                    FirstSeenAt = host.Clock.UtcNow,
                    LastSeenAt = host.Clock.UtcNow,
                    LastRefreshedAt = host.Clock.UtcNow,
                });
            }

            await context.SaveChangesAsync(Ct);
        }

        var made = await host.SendJsonAsync(
            HttpMethod.Post,
            "/api/world-lists",
            new { name = $"Dates {Guid.NewGuid():N}", worlds = worlds.Select(w => new { worldId = w, minPlayers = (int?)null, maxPlayers = (int?)null }).ToArray() },
            manager,
            Ct);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var listId = (await ApiTestHost.BodyOf(made, Ct)).GetProperty("id").GetGuid();

        var seriesBody = JsonSerializer.SerializeToNode(Body(host))!.AsObject();
        seriesBody["worldId"] = null;
        seriesBody["worldListId"] = listId;
        seriesBody["autoOpen"] = true;
        seriesBody["publishToVRChat"] = false;
        seriesBody["publishToDiscord"] = false;

        var (id, dates) = await CreateAsync(host, manager, seriesBody);
        var second = At(dates[1], "plannedStartsAt");

        // The form of the date shows the list's pick and the list.
        var values = await ValuesOfAsync(host, manager, id, second);
        Assert.Equal(listId, values["worldListId"]!.GetValue<Guid>());
        var pick = values["worldId"]!.GetValue<string>();
        Assert.Contains(pick, worlds);

        // Another field changed, the world left as it was: the date still follows the list.
        values["region"] = "eu";
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, values)).StatusCode);
        var own = (await OwnValuesAsync(id))!;
        Assert.Equal("eu", own.Region!.Value);
        Assert.Null(own.WorldId);

        // A world typed that is not the list's pick is the date's own, and the date then comes from no list.
        var other = worlds.Single(w => w != pick);
        values["worldId"] = other;
        values["worldListId"] = null;
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, values)).StatusCode);
        Assert.Equal(other, (await OwnValuesAsync(id))!.WorldId!.Value);

        var own2 = await ValuesOfAsync(host, manager, id, second);
        Assert.Equal(other, own2["worldId"]!.GetValue<string>());
        Assert.Null(own2["worldListId"]);

        // A blank world follows the list again.
        own2["worldId"] = null;
        Assert.Equal(HttpStatusCode.OK, (await PutValuesAsync(host, manager, id, second, own2)).StatusCode);
        Assert.Null((await OwnValuesAsync(id))!.WorldId);
        Assert.Equal(listId, (await ValuesOfAsync(host, manager, id, second))["worldListId"]!.GetValue<Guid>());
    }
}
