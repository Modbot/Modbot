using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Calendar;
using Modbot.Api.Auth;
using Modbot.Api.Features.GroupPage;
using Modbot.Api.Features.Users;
using Modbot.Core.Bluesky;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Net;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.VRChat;
using Modbot.VRChat.Calendar;
using Modbot.VRChat.Files;
using NodaTime;
using NodaTime.Text;

namespace Modbot.Api.Features.Calendar;

/// <summary>
/// The calendar page, its events, and the calendar feed (calendar design).
/// </summary>
/// <remarks>
/// <para>
/// This only stores what a person decides. Publishing to VRChat and Discord and opening instances
/// happen in the calendar's own loops, which read what is saved here -- so a request never waits on
/// VRChat's strict calendar limit, and a change saved three times in a minute is one VRChat write.
/// </para>
/// <para>
/// Every change is a fact, saved in the same transaction as the change itself.
/// </para>
/// </remarks>
public static class CalendarEndpoints
{
    public const int MaxListItems = 20;
    public const int MaxListItemLength = 64;
    public const int MaxOpenMinutesBefore = 120;

    /// <summary>The refusal for a Discord picture over <see cref="CalendarCoverPicture.MaxBytes"/>.</summary>
    public const string CoverTooBig = "The picture is larger than 8 MB.";
    public const string BlueskyPictureTooBig = "The Bluesky picture is larger than 1 MB.";

    /// <summary>The most covers one call lists as needing a Bluesky copy.</summary>
    public const int MaxCoversNeedingBlueskyCopy = 20;

    /// <summary>The most ids of that call's <c>skip</c> that are read; the rest are ignored.</summary>
    public const int MaxSkippedCoversNeedingBlueskyCopy = 100;

    /// <summary>
    /// The refusal for a part of the event form (the picture helpers, the world and staff pickers, the
    /// Discord channel and role lists) asked by someone with neither Manage calendar nor Manage templates,
    /// or null when the caller holds one. The endpoint itself already requires See calendar. The template
    /// editor uses every part of the form, so a template manager who cannot manage events needs them.
    /// Only for what reads data or keeps a picture for the form; making, changing and publishing events
    /// stays Manage calendar.
    /// </summary>
    internal static IResult? RefusedWithoutEditorRights(HttpContext http)
    {
        var held = ModbotAuth.PermissionsOf(http.User);

        return HoldsCalendarOrTemplates(held) ? null : Results.Json(
            new { error = "This needs Manage calendar or Manage templates." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>Whether <paramref name="held"/> includes Manage calendar or Manage templates.</summary>
    internal static bool HoldsCalendarOrTemplates(ModbotPermissions held)
        => ModbotAuth.Allows(held, ModbotPermissions.ManageCalendar) || ModbotAuth.Allows(held, ModbotPermissions.ManageTemplates);

    /// <summary>The most staff accounts one event invites, besides the host.</summary>
    public const int MaxInviteStaff = 20;

    /// <summary>What picking an invite list needs: the Lists rule (lists design §6).</summary>
    public const ModbotPermissions ToPickAList = ModbotPermissions.ViewMembers | ModbotPermissions.ViewProfile;

    /// <summary>
    /// Whether the caller may pick an invite list. Always with the Lists rule; on a template, also with
    /// Manage templates (auto-invite design §9): a template holds a list's name, never its members, and
    /// the Lists rule still decides when an event is made from it.
    /// </summary>
    internal static bool MayPickAList(ModbotPermissions held, bool onTemplate)
        => ModbotAuth.Allows(held, ToPickAList) || (onTemplate && ModbotAuth.Allows(held, ModbotPermissions.ManageTemplates));

    /// <summary>The longest one occurrence may last. Discord and VRChat both expect an evening, not a week.</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromDays(7);

    /// <summary>The widest range the page may ask occurrences for at once.</summary>
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(62);

    /// <summary>What a save is refused with when the event was changed after the form was opened.</summary>
    public const string ChangedSinceOpened = "This event was changed since you opened it.";

    /// <summary>
    /// The events that can have a date, or a draft, in <paramref name="start"/> to <paramref name="end"/>:
    /// one-off events that overlap it, repeats that begin before it ends and have not stopped before it
    /// starts, drafts, and events with a date of their own moved or cancelled into it. Never leaves out
    /// an event that has one; may keep one that has none (a repeat that stopped by count).
    /// </summary>
    internal static IQueryable<CalendarEvent> InRange(IQueryable<CalendarEvent> events, DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(events);

        // The longest an occurrence lasts; and two days more for a repeat's end date, which is the date in its own time zone.
        var earliest = start - MaxLength;
        var stoppedBefore = DateOnly.FromDateTime(start.UtcDateTime.AddDays(-9));

        return events.Where(e =>
            e.State == CalendarEventStates.Draft
            || (e.Repeat == CalendarRepeats.None
                ? e.StartsAt < end && e.EndsAt > start
                : e.StartsAt < end && (e.RepeatUntil == null || e.RepeatUntil >= stoppedBefore))
            || e.DateChanges.Any(c =>
                (c.PlannedStartsAt < end && c.PlannedStartsAt > earliest)
                || (c.StartsAt != null && c.StartsAt < end && c.StartsAt > earliest)));
    }

    private static readonly string[] AccessTypes = ["members", "plus", "public"];
    private static readonly string[] Regions = ["us", "use", "eu", "jp"];
    private static readonly string[] Visibilities = ["group", "public"];

    private static readonly LocalDateTimePattern LocalPattern = LocalDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mm");
    private static readonly LocalDateTimePattern LocalPatternSeconds = LocalDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mm':'ss");

    public static IEndpointRouteBuilder MapCalendar(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Every change made here empties the public feed, so it shows there at once (§6.1).
        var group = PublicCalendarFeedCache.ClearsPublicFeed(app.MapGroup("/api/calendar").WithTags("Calendar"));

        group.MapGet("/", async (
                HttpContext http,
                [FromQuery] DateTimeOffset? from,
                [FromQuery] DateTimeOffset? to,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                // Optional: the bot is wired by the host, not by the API. Without it Discord is not set up.
                [FromServices] IDiscordBotStatus? discordBot,
                CancellationToken ct) =>
            {
                var now = clock.UtcNow;
                var start = from ?? now.AddDays(-7);
                var end = to ?? start.AddDays(42);

                if (end <= start || end - start > MaxRange)
                    return Results.BadRequest(new { error = "Ask for at most 62 days at a time." });

                var events = await InRange(db.CalendarEvents.AsNoTracking().Where(e => e.DeletedAt == null), start, end)
                    .OrderBy(e => e.StartsAt)
                    .ToListAsync(ct);

                // The database only rules out what cannot reach the range; a repeat that ended by count, or
                // a date moved out of it, is only known once the dates are worked out.
                var views = (await ViewsAsync(db, events, start, end, ct))
                    .Where(v => v.State == CalendarEventStates.Draft || v.Occurrences.Count > 0 || v.CancelledDates is { Count: > 0 })
                    .ToList();
                var held = ModbotAuth.PermissionsOf(http.User);
                var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

                return Results.Ok(new CalendarView(
                    views,
                    ModbotAuth.Allows(held, ModbotPermissions.ManageCalendar),
                    CalendarVRChatRequests.Categories,
                    CalendarVRChatRequests.Platforms,
                    now,
                    ModbotAuth.Allows(held, ModbotPermissions.ViewAnalytics),
                    CalendarReadiness.Of(settings, discordBot),
                    settings?.VRChatPictureUploads ?? false,
                    settings?.VRChatHasPlus));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendar")
            .WithSummary("Get calendar")
            .WithDescription(
                "The events with a date in the range, and every draft, with their occurrences in the "
                + "range, where each is published and how that went, and which places are set up: "
                + "VRChat needs a managed group and a VRChat account, Discord a server id and a "
                + "connected bot.")
            .Produces<CalendarView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/vrchat", async (
                [FromBody] CalendarVRChatReadRequest? body,
                [FromServices] CalendarVRChatReader reader,
                CancellationToken ct) =>
            {
                body ??= new CalendarVRChatReadRequest(null, null, Upcoming: true, Refresh: false);

                CalendarReadResult result;

                if (body.Upcoming)
                {
                    result = await reader.ReadUpcomingAsync(body.Refresh, ct);
                }
                else
                {
                    if (body.From is not { } from || body.To is not { } to || to <= from || to - from > MaxRange)
                        return Results.BadRequest(new { error = "Ask for at most 62 days at a time." });

                    result = await reader.ReadAsync(from, to, body.Refresh, ct);
                }

                return Results.Ok(new CalendarVRChatReadView(
                    result.Outcome switch
                    {
                        CalendarReadOutcome.Read => "read",
                        CalendarReadOutcome.Remembered => "remembered",
                        CalendarReadOutcome.NotConfigured => "notConfigured",
                        CalendarReadOutcome.Waiting => "waiting",
                        _ => "failed",
                    },
                    result.Error));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("ReadVRChatCalendar")
            .WithSummary("Read VRChat's calendar")
            .WithDescription(
                "Brings events made on VRChat, and changes and deletes made there, into Modbot's calendar "
                + "for the months asked for. A month read in the last five minutes is not asked for again "
                + "unless refresh is set. Can take several seconds: VRChat's calendar is read gently.")
            .Produces<CalendarVRChatReadView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/events/{id:guid}", async (
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var calendarEvent = await db.CalendarEvents.AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);

                if (calendarEvent is null)
                    return Results.NotFound();

                var now = clock.UtcNow;
                var views = await ViewsAsync(db, [calendarEvent], now, now.AddDays(42), ct);
                return Results.Ok(views[0]);
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendarEvent")
            .WithSummary("Get calendar event")
            .WithDescription("One event.")
            .Produces<CalendarEventView>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/events", async (
                HttpContext http,
                [FromBody] CalendarEventRequest body,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var now = clock.UtcNow;
                var calendarEvent = new CalendarEvent
                {
                    Id = Guid.CreateVersion7(),
                    CreatedAt = now,
                    UpdatedAt = now,
                    CreatedByUserId = ModbotAuth.UserIdOf(http.User),
                };

                if (await RefusedAsync(db, body, calendarEvent, keptMention: null, keptCover: null, ct) is { } problems)
                    return problems;

                if (await CheckInvitesAsync(http, db, body, keptListId: null, kept: [], ct) is { } refused)
                    return refused;

                // Google Calendar starts ticked once it is set up, for an event everyone may see
                // (Google Calendar design decision 6), unless the form says otherwise.
                // The Twitch schedule does the same (Twitch schedule plan, owner's answer Q3 A).
                if (body.PublishToGoogle is null || body.PublishToTwitch is null)
                {
                    var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

                    if (body.PublishToGoogle is null)
                        calendarEvent.PublishToGoogle = settings is not null && CalendarGoogle.TicksByDefault(settings, calendarEvent);

                    if (body.PublishToTwitch is null)
                        calendarEvent.PublishToTwitch = settings is not null && CalendarTwitch.TicksByDefault(settings, calendarEvent);
                }

                calendarEvent.State = body.Draft ? CalendarEventStates.Draft : CalendarEventStates.Scheduled;

                if (!body.Draft && Place(calendarEvent, now) is { } ended)
                    return Results.BadRequest(new { error = ended });

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                db.CalendarEvents.Add(calendarEvent);
                await db.SaveChangesAsync(ct);

                await facts.RecordAsync(
                    FactType.PlannedEventCreated, calendarEvent.Id.ToString(), Actor.Of(http), Describe(calendarEvent), ct);

                await transaction.CommitAsync(ct);

                await PickDateAsync(db, facts, clock, calendarEvent, ct);

                var views = await ViewsAsync(db, [calendarEvent], now, now.AddDays(42), ct);
                return Results.Ok(views[0]);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("CreateCalendarEvent")
            .WithSummary("Add calendar event")
            .WithDescription(
                "Plan an event. A refusal (400) lists everything wrong at once, in problems, and joins "
                + "it in error. When the event goes to VRChat's calendar and the group as Modbot last "
                + "read it says Modbot's VRChat account lacks Manage Group Calendar, that comes first; "
                + "on its own it does not refuse the save.")
            .Produces<CalendarEventView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPut("/events/{id:guid}", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromBody] CalendarEventRequest body,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var calendarEvent = await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);
                if (calendarEvent is null)
                    return Results.NotFound();

                if (calendarEvent.State == CalendarEventStates.Cancelled)
                    return Results.Conflict(new { error = "A cancelled event cannot be changed." });

                if (body.Draft && calendarEvent.State != CalendarEventStates.Draft)
                    return Results.Conflict(new { error = "A published event cannot go back to being a draft." });

                // The form was opened on an older copy: someone else changed the event since, and saving
                // this one would silently put their change back.
                if (body.Version is { } opened && opened != calendarEvent.Version)
                    return Results.Conflict(new { error = ChangedSinceOpened });

                var before = Describe(calendarEvent);
                var now = clock.UtcNow;
                var zoneBefore = CalendarRepeat.ZoneOf(calendarEvent);
                var firstBefore = calendarEvent.StartsAt;
                var keptMention = calendarEvent.MentionRoleId;
                var coverBefore = calendarEvent.CoverPictureId;
                var videoBefore = calendarEvent.BlueskyVideoId;

                // Keeping the list already on the event needs nothing more; picking one does.
                List<Guid> kept = [.. calendarEvent.InviteStaffUserIds];
                if (calendarEvent.InviteHostUserId is { } keptHost)
                    kept.Add(keptHost);

                if (await CheckInvitesAsync(http, db, body, keptListId: calendarEvent.InviteListId, kept, ct) is { } refused)
                    return refused;

                if (await RefusedAsync(db, body, calendarEvent, keptMention, keptCover: coverBefore, ct) is { } problems)
                    return problems;

                // Dates cancelled or changed on their own follow the series to its new times, by the
                // day they fall on, moved along when the series moved to another day (calendar design
                // §2.2). A date that cannot follow is said first: nothing is saved until it is agreed.
                var dropped = CalendarDates.Rematch(
                    calendarEvent, zoneBefore, now, CalendarDates.DayShift(calendarEvent, firstBefore, zoneBefore));

                if (dropped.Count > 0 && !body.AgreedToDrop)
                {
                    return Results.Conflict(new CalendarConflict(
                        "Some dates changed on their own would be lost.", dropped));
                }

                if (!body.Draft)
                {
                    // A draft being published, or a finished event given new dates, starts again.
                    if (calendarEvent.State is CalendarEventStates.Draft or CalendarEventStates.Finished)
                        calendarEvent.State = CalendarEventStates.Scheduled;

                    // Moved or shortened: the current occurrence is worked out again from the new rule.
                    calendarEvent.OccurrenceStartsAt = null;

                    if (Place(calendarEvent, now) is { } ended)
                        return Results.BadRequest(new { error = ended });

                    // The places that failed show being sent again at once, not the old failure.
                    await ClearFailuresAsync(db, calendarEvent.Id, now, ct);
                }

                calendarEvent.Version++;
                calendarEvent.UpdatedAt = now;

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);

                await facts.RecordAsync(
                    FactType.PlannedEventChanged,
                    calendarEvent.Id.ToString(),
                    Actor.Of(http),
                    new JsonObject { ["title"] = calendarEvent.Title, ["before"] = before, ["after"] = Describe(calendarEvent) },
                    ct);

                await transaction.CommitAsync(ct);

                // A Discord picture this event no longer uses is not kept for nothing (§15.4).
                if (coverBefore != calendarEvent.CoverPictureId)
                    await DropCoverIfUnusedAsync(db, coverBefore, ct);

                // The same for the video kept for Bluesky's post.
                if (videoBefore != calendarEvent.BlueskyVideoId)
                    await DropVideoIfUnusedAsync(db, videoBefore, ct);

                await PickDateAsync(db, facts, clock, calendarEvent, ct);

                var views = await ViewsAsync(db, [calendarEvent], now, now.AddDays(42), ct);
                return Results.Ok(views[0]);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("UpdateCalendarEvent")
            .WithSummary("Update calendar event")
            .WithDescription(
                "Publishing follows on its own. Several changes close together are sent to VRChat as one. "
                + "A place that failed goes back to waiting and is sent again, even when nothing it is "
                + "sent changed; a VRChat event that got no answer is the exception, and keeps its "
                + "Try again. A refusal (400) lists everything wrong at once, as for a new event. "
                + "When the new times leave dates that were changed on their own with nowhere to go, "
                + "the save is refused (409) with droppedDates, and nothing is saved until the same "
                + "request is sent again with agreedToDrop true. "
                + "With version set to the version the event had when it was read, a save is refused "
                + "(409) when the event has changed since; left out, the save goes through.")
            .Produces<CalendarEventView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<CalendarConflict>(StatusCodes.Status409Conflict);

        group.MapPost("/events/{id:guid}/open", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] CalendarOpener opener,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                if (ModbotAuth.UserIdOf(http.User) is not { } actor)
                    return Results.Forbid();

                var result = await opener.OpenNowAsync(id, actor, ct);

                // The words are shared with /event open in Discord (CalendarOpenWords).
                var refusal = result.Outcome switch
                {
                    CalendarOpenNowOutcome.NoSuchEvent => Results.NotFound(),
                    var outcome when CalendarOpenWords.Refusal(outcome) is { } words => Results.Conflict(new { error = words }),
                    _ => null,
                };

                if (refusal is not null)
                    return refusal;

                // How it went is on the event: the instance, or VRChat's words under Instance.
                var calendarEvent = await db.CalendarEvents.AsNoTracking().FirstAsync(e => e.Id == id, ct);
                var now = clock.UtcNow;
                var views = await ViewsAsync(db, [calendarEvent], now, now.AddDays(42), ct);
                return Results.Ok(views[0]);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("OpenCalendarEventNow")
            .WithSummary("Open an event's instance now")
            .WithDescription(
                "Opens the group instance for the event's current or next time, from two hours before "
                + "its start until its end, when none is open. Refused while an earlier attempt has no "
                + "answer yet. One request to VRChat, recorded with who asked; the invites and the "
                + "first-person posts follow as usual. Answers with the event.")
            .Produces<CalendarEventView>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/events/{id:guid}/cancel", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromBody] CalendarCancelRequest? body,
                [FromServices] CalendarCancellations cancellations,
                CancellationToken ct) =>
            {
                // The rules and the writes are CalendarCancellations', which /event in Discord calls too.
                var result = await cancellations.CancelEventAsync(id, body?.PostInChannel ?? false, Actor.Of(http), ct);
                return CancelAnswer(result);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("CancelCalendarEvent")
            .WithSummary("Cancel calendar event")
            .WithDescription(
                "Cancel an event. It is taken off VRChat's calendar and ended in Discord, and its "
                + "channel post is marked cancelled. With postInChannel, a short message that it is "
                + "cancelled is also posted in the event's channel, once. The body may be left out.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/events/{id:guid}/dates", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromBody] CalendarDateRequest body,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var calendarEvent = await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);
                if (calendarEvent is null)
                    return Results.NotFound();

                var now = clock.UtcNow;
                var planned = body.PlannedStartsAt;

                if (DateProblem(calendarEvent, planned, now) is { } problem)
                    return problem;

                var change = calendarEvent.DateChanges.FirstOrDefault(c => c.PlannedStartsAt == planned);
                if (change is { Cancelled: true })
                    return Results.Conflict(new { error = "That date is cancelled." });

                var was = CalendarRepeat.ForDate(calendarEvent, planned)!.Value;

                if (ApplyDate(body, calendarEvent, was, now) is { } wrong)
                    return Results.BadRequest(new { error = wrong });

                // The date's values as they were, and the date as the form of this one date edits it: a copy,
                // so the checks of the series form (and what they copy) never touch the event itself.
                var ownBefore = change?.OwnValues;
                CalendarEvent? eventBefore = null;
                CalendarEvent? effective = null;

                if (body.Values is { } sent)
                {
                    eventBefore = CalendarDateValues.EventOn(calendarEvent, change);
                    effective = CalendarDateValues.EventOn(calendarEvent, change);
                    var values = CalendarDateValuesRequest.WithSeries(sent, calendarEvent);

                    // What the date or the series already has is not asked for again: a role, a picture or a
                    // list that went away since is kept as it is, and so are the staff on it.
                    var keptMention = values.MentionRoleId?.Trim() == calendarEvent.MentionRoleId
                        ? calendarEvent.MentionRoleId
                        : effective.MentionRoleId;
                    var keptCover = values.CoverPictureId == calendarEvent.CoverPictureId
                        ? calendarEvent.CoverPictureId
                        : effective.CoverPictureId;
                    var keptList = values.InviteListId == calendarEvent.InviteListId
                        ? calendarEvent.InviteListId
                        : effective.InviteListId;

                    List<Guid> keptStaff = [.. effective.InviteStaffUserIds, .. calendarEvent.InviteStaffUserIds];
                    if (effective.InviteHostUserId is { } dateHost)
                        keptStaff.Add(dateHost);
                    if (calendarEvent.InviteHostUserId is { } seriesHost)
                        keptStaff.Add(seriesHost);

                    if (await CheckInvitesAsync(http, db, values, keptList, keptStaff, ct) is { } invitesRefused)
                        return invitesRefused;

                    if (await RefusedAsync(db, values, effective, keptMention, keptCover, ct, series: calendarEvent) is { } valuesProblems)
                        return valuesProblems;

                    // A series that picks from a list: a date that follows it has the list's current pick; the
                    // list is not the date's to change, so ApplyAll's "another list, pick again" does not apply.
                    if (values.WorldListId is not null)
                        effective.WorldId = calendarEvent.WorldId;
                }

                var length = CalendarRepeat.LengthOf(calendarEvent);
                var title = Own(body.Title, calendarEvent.Title);
                var description = Own(body.Description, calendarEvent.Description);
                var keepsTime = body.StartsAt == planned && body.EndsAt == planned + length;

                if (change is null)
                {
                    change = new CalendarDateChange
                    {
                        Id = Guid.CreateVersion7(),
                        EventId = calendarEvent.Id,
                        PlannedStartsAt = planned,
                        CreatedAt = now,
                    };

                    calendarEvent.DateChanges.Add(change);
                }

                change.StartsAt = keepsTime ? null : body.StartsAt;
                change.EndsAt = keepsTime ? null : body.EndsAt;
                change.Title = title;
                change.Description = description;
                change.UpdatedAt = now;

                // What the form of this date says differently from the series is the date's own; the rest follows
                // the series. The words are the change's by now, which the sites' words are measured against.
                if (effective is not null)
                    change.OwnValues = CalendarDateValues.OwnValuesOf(calendarEvent, effective, change);

                // A changed date shows being sent, not the failure of what it was before.
                CalendarVRChatPublisher.TryDateAgain(change);
                CalendarGooglePublisher.TryDateAgain(change);
                await ClearFailuresAsync(db, calendarEvent.Id, now, ct);

                // Put back exactly as planned: nothing of its own is left to keep -- unless VRChat
                // was sent the change, which it keeps until it is sent the planned date back; the
                // publisher removes the row once it has been (calendar design §2.2).
                var forgotten = CalendarDates.CanForget(change, length);
                if (forgotten)
                    calendarEvent.DateChanges.Remove(change);

                var after = CalendarRepeat.ForDate(calendarEvent, planned)!.Value;

                CalendarCancellations.MovedOn(calendarEvent, now);

                var fieldsBefore = DateFields(calendarEvent, was);
                var fieldsAfter = DateFields(calendarEvent, after);

                // The other fields the form of this date changed, by what each says now and before.
                if (eventBefore is not null)
                {
                    var eventAfter = CalendarEventFields.Of(CalendarDateValues.EventOn(calendarEvent, forgotten ? null : change));
                    var eventWas = CalendarEventFields.Of(eventBefore);
                    var wordsAndTimes = new[] { "title", "description", "startsAt", "endsAt" };

                    foreach (var (key, value) in eventAfter)
                    {
                        if (wordsAndTimes.Contains(key) || eventWas[key]?.ToJsonString() == value?.ToJsonString())
                            continue;

                        fieldsBefore[key] = eventWas[key]?.DeepClone();
                        fieldsAfter[key] = value?.DeepClone();
                    }
                }

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);

                await facts.RecordAsync(
                    FactType.PlannedDateChanged,
                    calendarEvent.Id.ToString(),
                    Actor.Of(http),
                    new JsonObject
                    {
                        ["title"] = calendarEvent.Title,
                        ["date"] = planned.ToString("O", CultureInfo.InvariantCulture),
                        ["before"] = fieldsBefore,
                        ["after"] = fieldsAfter,
                    },
                    ct);

                await transaction.CommitAsync(ct);

                // A picture, a video or a cover the date had of its own and has no more is not kept for nothing.
                if (effective is not null)
                {
                    var ownAfter = forgotten ? null : change.OwnValues;
                    List<Guid> filesAfter = [.. ownAfter?.OwnBlueskyPictures ?? []];
                    List<Guid> filesBefore = [.. ownBefore?.OwnBlueskyPictures ?? []];

                    if (ownAfter?.OwnCover is { } coverNow)
                        filesAfter.Add(coverNow);

                    if (ownBefore?.OwnCover is { } coverWas)
                        filesBefore.Add(coverWas);

                    foreach (var file in filesBefore.Except(filesAfter).Distinct())
                        await DropCoverIfUnusedAsync(db, file, ct);

                    if (ownBefore?.OwnBlueskyVideo != ownAfter?.OwnBlueskyVideo)
                        await DropVideoIfUnusedAsync(db, ownBefore?.OwnBlueskyVideo, ct);
                }

                var views = await ViewsAsync(db, [calendarEvent], now, now.AddDays(42), ct);
                return Results.Ok(views[0]);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("ChangeCalendarDate")
            .WithSummary("Change one date of an event")
            .WithDescription(
                "Moves one date of a repeating event, or gives it its own title or description, leaving "
                + "the other dates as they are. Sending the planned time and the event's own words puts "
                + "the date back as planned. With values, the date can also say everything else the event "
                + "form can, for this date only: a value that says what the series says follows the series, "
                + "any other is the date's own and stays through later edits of the series. The values are "
                + "checked as the event form checks them (400 with error and problems). A date cannot differ "
                + "in the repeat, the time zone, notifying members, the draft switch, where the event is "
                + "published, its categories or its world list.")
            .Produces<CalendarEventView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/events/{id:guid}/dates", async (
                [FromRoute] Guid id,
                [FromQuery] DateTimeOffset plannedStartsAt,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                var calendarEvent = await db.CalendarEvents.AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);

                if (calendarEvent is null || !CalendarRepeat.IsPlannedDate(calendarEvent, plannedStartsAt))
                    return Results.NotFound();

                var date = CalendarRepeat.ForDate(calendarEvent, plannedStartsAt);
                if (date is not { } found)
                    return Results.Conflict(new { error = "That date is cancelled." });

                return Results.Ok(OccurrenceView(calendarEvent, found, withValues: true));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendarDate")
            .WithSummary("Get one date of an event")
            .WithDescription(
                "One date of a repeating event, named by its planned start, with everything the event says "
                + "on that date in values, in the shape the event form sends: the date's own values laid over "
                + "the series'. For the form of that one date.")
            .Produces<CalendarOccurrenceView>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/events/{id:guid}/dates/cancel", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromBody] CalendarDateCancelRequest body,
                [FromServices] CalendarCancellations cancellations,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var result = await cancellations.CancelDateAsync(id, body.PlannedStartsAt, body.PostInChannel, Actor.Of(http), ct);
                return CancelAnswer(result);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("CancelCalendarDate")
            .WithSummary("Cancel one date of an event")
            .WithDescription(
                "Cancels one date of a repeating event and leaves the others. That date is taken off "
                + "VRChat's calendar, its Discord event is ended, and the calendar feed leaves it out. "
                + "With postInChannel, a short message that the date is cancelled is posted in the "
                + "event's channel, once.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/events/{id:guid}/dates/bring-back", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromBody] CalendarDateBringBackRequest body,
                [FromServices] CalendarCancellations cancellations,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var result = await cancellations.BringBackDateAsync(id, body.PlannedStartsAt, Actor.Of(http), ct);
                return CancelAnswer(result);
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("BringBackCalendarDate")
            .WithSummary("Bring back a cancelled date of an event")
            .WithDescription(
                "Brings back one cancelled date of a repeating event, at the times it had. It goes back "
                + "on VRChat's calendar, its Discord event is made again, and the calendar feed lists it. "
                + "A date that is not cancelled changes nothing. 409 once the date has ended.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        // Any failed place, sent again without an edit (calendar design §17.4, added 2026-10-02).
        // Until then only a VRChat create that got no answer and was not on VRChat's calendar had
        // it, at /events/{id}/vrchat/try-again, which is this route with place "vrchat". That one
        // still looks at VRChat's calendar first: VRChat has made events while answering 500.
        group.MapPost("/events/{id:guid}/{place}/try-again", async (
                [FromRoute] Guid id,
                [FromRoute] string place,
                [FromBody] CalendarTryAgainRequest? body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                if (place != CalendarPlaces.VRChat && place != CalendarPlaces.Google && !CalendarDiscordRetry.IsDiscord(place))
                    return Results.NotFound();

                var now = clock.UtcNow;

                // One date of a repeating event whose own VRChat or Google write failed.
                if (body?.PlannedStartsAt is { } planned)
                {
                    if (place != CalendarPlaces.VRChat && place != CalendarPlaces.Google)
                        return Results.BadRequest(new { error = "Only VRChat's calendar and Google Calendar have dates of their own to try again." });

                    var calendarEvent = await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);
                    var change = calendarEvent?.DateChanges.FirstOrDefault(c => c.PlannedStartsAt == planned);

                    if (change is null)
                        return Results.NotFound();

                    var triedDate = place == CalendarPlaces.VRChat
                        ? CalendarVRChatPublisher.TryDateAgain(change)
                        : CalendarGooglePublisher.TryDateAgain(change);

                    if (!triedDate)
                        return Results.Conflict(new { error = "There is nothing to try again." });

                    await db.SaveChangesAsync(ct);
                    return Results.NoContent();
                }

                var row = await db.CalendarEventPlaces.FirstOrDefaultAsync(p => p.EventId == id && p.Place == place, ct);

                if (row is null || !await db.CalendarEvents.AnyAsync(e => e.Id == id && e.DeletedAt == null, ct))
                    return Results.NotFound();

                // A place that has not failed -- a second press finds it waiting -- is refused.
                var tried = place switch
                {
                    CalendarPlaces.VRChat => CalendarVRChatPublisher.TryAgain(row, now),
                    CalendarPlaces.Google => CalendarGooglePublisher.TryAgain(row, now),
                    _ => CalendarDiscordRetry.TryAgain(row, now),
                };

                if (!tried)
                {
                    // VRChat's place of an event that has started holds no failure to send again: the
                    // started line is why, so it is the answer (2026-12-31).
                    if (place == CalendarPlaces.VRChat
                        && await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct) is { } started
                        && CalendarVRChatRequests.HasStarted(started, now))
                    {
                        return Results.Conflict(new { error = CalendarVRChatRequests.StartedNote });
                    }

                    return Results.Conflict(new { error = "There is nothing to try again." });
                }

                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("TryCalendarPlaceAgain")
            .WithSummary("Try a place again")
            .WithDescription(
                "Send a failed place of an event again, as it is, without editing the event: place is "
                + "vrchat, discordEvent, channelPost, cancelPost or googleCalendar, and the place has "
                + "canTryAgain. With plannedStartsAt, one date of a repeating event whose own change to "
                + "VRChat's calendar or Google Calendar failed. A VRChat event that got no answer and was "
                + "not on VRChat's calendar is looked for once more before it is sent, and a Google "
                + "event whose insert got no answer is read back first. Sent on the next pass; the "
                + "place says waiting until then. 409 when there is no failure to try again, as on "
                + "a second press. The body may be left out.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/events/{id:guid}", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var calendarEvent = await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);
                if (calendarEvent is null)
                    return Results.NotFound();

                var now = clock.UtcNow;

                // A delete is a cancel that is also hidden: every place it was published is cleaned up
                // the same way, and the row stays for the facts that point at it.
                if (CalendarEventStates.IsLive(calendarEvent.State))
                {
                    calendarEvent.State = CalendarEventStates.Cancelled;
                    calendarEvent.CancelledAt = now;
                }

                calendarEvent.DeletedAt = now;
                calendarEvent.UpdatedAt = now;
                calendarEvent.Version++;

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);
                await facts.RecordAsync(
                    FactType.PlannedEventDeleted, calendarEvent.Id.ToString(), Actor.Of(http),
                    new JsonObject { ["title"] = calendarEvent.Title }, ct);
                await transaction.CommitAsync(ct);

                // Its Discord picture goes with it, unless a copy of the event still uses it (§15.4).
                await DropCoverIfUnusedAsync(db, calendarEvent.CoverPictureId, ct);
                await DropVideoIfUnusedAsync(db, calendarEvent.BlueskyVideoId, ct);

                return Results.NoContent();
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("DeleteCalendarEvent")
            .WithSummary("Delete calendar event")
            .WithDescription("Delete an event. It is taken off everywhere it was published.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // The Undo after a delete. A delete is only a mark on the row (DeletedAt), so taking it off brings the
        // event back; a live event the delete cancelled is cancelled at the very moment it was deleted, which
        // is how it is told from one that was cancelled before.
        group.MapPost("/events/{id:guid}/restore", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var calendarEvent = await db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt != null, ct);
                if (calendarEvent is null)
                    return Results.NotFound();

                var now = clock.UtcNow;

                if (calendarEvent.State == CalendarEventStates.Cancelled && calendarEvent.CancelledAt == calendarEvent.DeletedAt)
                {
                    calendarEvent.State = CalendarEventStates.Scheduled;
                    calendarEvent.CancelledAt = null;
                    calendarEvent.OccurrenceStartsAt = null;
                }

                calendarEvent.DeletedAt = null;
                CalendarCancellations.MovedOn(calendarEvent, now);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);
                await facts.RecordAsync(
                    FactType.PlannedEventChanged, calendarEvent.Id.ToString(), Actor.Of(http),
                    new JsonObject { ["title"] = calendarEvent.Title, ["restored"] = true }, ct);
                await transaction.CommitAsync(ct);

                return Results.NoContent();
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("RestoreCalendarEvent")
            .WithSummary("Bring back a deleted calendar event")
            .WithDescription(
                "Brings back an event that was just deleted, as it was: an event the delete cancelled is "
                + "scheduled again. Its Discord picture and Bluesky video went with the delete and do not come back. "
                + "404 when no deleted event has that id.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/preview", async (
                [FromBody] CalendarPreviewRequest body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                // Optional: the bot is wired by the host, not by the API. Without it there is no
                // Discord preview.
                [FromServices] Modbot.Core.Calendar.ICalendarDiscordPreview? discord,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (body.Event is null)
                    return Results.BadRequest(new { error = "Send the event to preview." });

                var result = await CalendarPreviews.BuildAsync(db, discord, clock.UtcNow, body, ct);

                if (result.Missing)
                    return Results.NotFound();

                return result.View is { } view ? Results.Ok(view) : Results.BadRequest(new { error = result.Problem });
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("PreviewCalendarEvent")
            .WithSummary("Preview calendar event")
            .WithDescription(
                "The event as it is filled in, drawn the way each place would show it: the Discord "
                + "event and the channel post as Discord is sent them, what VRChat's calendar is sent, "
                + "and what a calendar program reads from the calendar feed. Drawn by the code that "
                + "sends each one. Saves nothing and asks VRChat and Discord nothing. A title, "
                + "description, channel or world not filled in yet is let through; anything a save "
                + "would refuse for its shape or length is refused.")
            .Produces<CalendarPreviewView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // Its own request rather than part of saving the event: the upload waits on its own
        // one-a-minute budget and can be refused, and a save must never wait on VRChat or fail
        // because of it (the class remarks). The person sees the picture's answer on the picture
        // field the moment they choose it, and saving stays the plain JSON it was.
        group.MapPost("/vrchat-picture", async (
                HttpContext http,
                [FromQuery] Guid? eventId,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                // Optional: the VRChat services are wired by the host, not by the API.
                [FromServices] VRChatPictureUploads? uploads,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                // The operator's switch (Settings, Modbot's VRChat login). Asked before anything is
                // read from the body or sent to VRChat.
                var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

                if (settings is not { VRChatPictureUploads: true })
                {
                    return Results.Json(
                        new { error = "Picture uploads are off." },
                        statusCode: StatusCodes.Status409Conflict);
                }

                // Known to have no VRChat+ (read at sign-in, or by Check again in Settings): VRChat
                // would refuse the upload, so it is not asked. Not known is asked as before.
                if (settings.VRChatHasPlus == false)
                {
                    return Results.Json(
                        new { error = VRChatPictureUploads.NeedsPlus },
                        statusCode: StatusCodes.Status409Conflict);
                }

                if (uploads is null)
                {
                    // Only a host built without VRChat lacks the service; a Modbot server always has it,
                    // signed in or not (a missing sign-in is VRChat's answer below).
                    return Results.Json(
                        new { error = "This build of Modbot cannot upload pictures to VRChat." },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                // A picture that says it is too big is refused before a byte of it is read, and
                // whatever the body turns out to be, Kestrel stops reading just past the limit, the
                // way imports do.
                if (http.Request.ContentLength > VRChatPictureUploads.MaxBytes)
                {
                    return Results.Json(
                        new { error = VRChatPictureUploads.TooBig },
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = VRChatPictureUploads.MaxBytes + 1;

                CalendarEvent? calendarEvent = null;

                if (eventId is { } id)
                {
                    calendarEvent = await db.CalendarEvents.AsNoTracking()
                        .FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt == null, ct);

                    if (calendarEvent is null)
                        return Results.NotFound();

                    if (calendarEvent.State == CalendarEventStates.Cancelled)
                        return Results.Conflict(new { error = "A cancelled event cannot be changed." });
                }

                var bytes = await ReadPictureAsync(http.Request.Body, http.Request.ContentLength, ct);

                if (VRChatPictureUploads.Problem(bytes) is { } problem)
                {
                    return Results.Json(
                        new { error = problem },
                        statusCode: bytes.Length > VRChatPictureUploads.MaxBytes
                            ? StatusCodes.Status413PayloadTooLarge
                            : StatusCodes.Status400BadRequest);
                }

                var answer = await uploads.UploadAsync(bytes, ct);

                if (!answer.Success)
                {
                    // Never sent again from here (foundation §4.3.1). Choosing the picture again is
                    // the person's decision.
                    var said = answer.IsRateLimited || answer.Kind == VRChatFailureKind.RateLimited
                        ? "VRChat is not taking uploads right now. Try again in a few minutes."
                        : GroupPageAnswers.Said(answer);

                    return Results.Json(new { error = said }, statusCode: GroupPageAnswers.StatusFor(answer));
                }

                if (answer.Value?.Id is not { Length: > 0 } fileId)
                {
                    return Results.Json(
                        new { error = "VRChat did not give the picture an id." },
                        statusCode: StatusCodes.Status502BadGateway);
                }

                await facts.RecordAsync(
                    FactType.PlannedEventPictureUploaded,
                    calendarEvent?.Id.ToString() ?? fileId,
                    Actor.Of(http),
                    new JsonObject
                    {
                        ["fileId"] = fileId,
                        ["eventId"] = calendarEvent?.Id.ToString(),
                        ["title"] = calendarEvent?.Title,
                        ["bytes"] = bytes.Length,
                        ["type"] = VRChatPictureUploads.TypeOf(bytes),
                    },
                    ct);

                return Results.Ok(new CalendarVRChatPictureView(fileId));
            })
            // No declared request body, as with imports: the body is a file, and the reference
            // generator cannot draw a sample of one.
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("UploadCalendarVRChatPicture")
            .WithSummary("Upload VRChat calendar picture")
            .WithDescription(
                "Uploads a picture to VRChat, on the VRChat account Modbot signs in as, for an "
                + "event's entry on VRChat's calendar. Needs Manage calendar or Manage templates, "
                + "because the template editor keeps one too. The body is the picture itself: a PNG or JPEG "
                + "of at most 10 MB, told apart by its first bytes rather than its Content-Type. "
                + "Answers with the file id VRChat gave it; save that as the event's vrChatImageId. "
                + "eventId names the event when it is already saved, for the audit log. One request "
                + "to VRChat, at most one a minute and never retried; a picture that is too big or "
                + "not a PNG or JPEG is refused before VRChat is asked. Answers 409 \"Picture uploads are off.\" "
                + "until the operator turns uploads on in Settings, and 409 \"Modbot's VRChat account needs VRChat+ to use pictures.\" "
                + "while the account is known to have none; VRChat takes the upload only from an account with VRChat+. Modbot keeps none of the bytes.")
            .Produces<CalendarVRChatPictureView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status502BadGateway)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        // The picture cropped in the form for Discord (§15.4): kept by Modbot, because Discord is
        // sent a cover's bytes each time the event is made or changed and the crop exists nowhere
        // else. Its own request, like VRChat's picture, so saving stays plain JSON. A cover nobody
        // saved is deleted by CalendarCoverSweep once it is a day old.
        group.MapPost("/cover", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                if (http.Request.ContentLength > CalendarCoverPicture.MaxBytes)
                {
                    return Results.Json(
                        new { error = CoverTooBig },
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = CalendarCoverPicture.MaxBytes + 1;

                var bytes = await ReadPictureAsync(http.Request.Body, http.Request.ContentLength, ct);

                if (bytes.Length > CalendarCoverPicture.MaxBytes)
                {
                    return Results.Json(
                        new { error = CoverTooBig },
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                // The type its bytes have, and one Discord takes.
                var type = Core.Files.PictureFormats.Sniff(bytes);
                if (!Core.Files.PictureFormats.DiscordTakes(type))
                    return Results.BadRequest(new { error = "The picture must be a PNG, JPEG, GIF or WebP." });

                var cover = new CalendarCoverPicture
                {
                    Id = Guid.CreateVersion7(),
                    Bytes = bytes,
                    ContentType = type!,
                    CreatedAt = clock.UtcNow,
                    CreatedByUserId = ModbotAuth.UserIdOf(http.User),
                };

                db.CalendarCoverPictures.Add(cover);
                await db.SaveChangesAsync(ct);

                return Results.Ok(new CalendarCoverView(cover.Id));
            })
            // No declared request body, as with the VRChat picture: the body is a file.
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("UploadCalendarCover")
            .WithSummary("Upload Discord picture")
            .WithDescription(
                "Keeps a picture for an event's Discord cover and channel post. Needs Manage calendar "
                + "or Manage templates, because the template editor keeps one too. The body is the "
                + "picture itself: a PNG, JPEG, GIF or WebP of at most 8 MB, told apart by its first "
                + "bytes. Answers with its id; save that as the event's coverPictureId. Modbot keeps "
                + "it until the event is deleted or given another; one no event was saved with is "
                + "deleted once it is a day old, within the hour after.")
            .Produces<CalendarCoverView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status413PayloadTooLarge);

        // Bluesky's copy of a cover: a small JPEG made in the browser, kept in the cover's own row.
        group.MapPut("/cover/{id:guid}/bluesky", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                if (http.Request.ContentLength > BlueskyText.PictureMaxBytes)
                {
                    return Results.Json(
                        new { error = BlueskyPictureTooBig },
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = BlueskyText.PictureMaxBytes + 1;

                var bytes = await ReadPictureAsync(http.Request.Body, http.Request.ContentLength, ct);

                if (bytes.Length > BlueskyText.PictureMaxBytes)
                {
                    return Results.Json(
                        new { error = BlueskyPictureTooBig },
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                if (Core.Files.PictureFormats.Sniff(bytes) != "image/jpeg")
                    return Results.BadRequest(new { error = "The Bluesky picture must be a JPEG." });

                var changed = await db.CalendarCoverPictures
                    .Where(c => c.Id == id)
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.BlueskyBytes, bytes), ct);

                return changed == 0 ? Results.NotFound() : Results.NoContent();
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("UploadCalendarCoverBlueskyCopy")
            .WithSummary("Upload Bluesky picture")
            .WithDescription(
                "Keeps the small copy of a cover that Bluesky is sent as the post's picture. Needs Manage "
                + "calendar or Manage templates. The body is a JPEG of under 1,000,000 bytes, told apart "
                + "by its first bytes. Sent again, it replaces the earlier copy.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge);

        // Covers chosen before the Bluesky copy existed: the calendar page's browser makes their copies.
        group.MapGet("/covers/needing-bluesky-copy", async (
                HttpContext http,
                [FromQuery] Guid[]? skip,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                // Covers the browser has already tried this visit are left out, so one it cannot
                // convert does not hold the front of the list.
                var tried = (skip ?? []).Take(MaxSkippedCoversNeedingBlueskyCopy).ToArray();

                // A small JPEG goes to Bluesky as itself, so only the others need a copy.
                var ids = await db.CalendarCoverPictures.AsNoTracking()
                    .Where(c => c.BlueskyBytes == null
                        && (c.ContentType != "image/jpeg" || c.Bytes.Length > BlueskyText.PictureMaxBytes)
                        && !tried.Contains(c.Id)
                        && db.CalendarEvents.Any(e => e.CoverPictureId == c.Id && e.DeletedAt == null))
                    .OrderByDescending(c => c.CreatedAt)
                    .Select(c => c.Id)
                    .Take(MaxCoversNeedingBlueskyCopy)
                    .ToListAsync(ct);

                return Results.Ok(new CalendarCoversNeedingCopyView(ids));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("ListCalendarCoversNeedingBlueskyCopy")
            .WithSummary("List covers without a Bluesky picture")
            .WithDescription(
                "The ids of covers that a not-deleted event uses, that have no Bluesky copy, and that "
                + "Bluesky could not be sent as they are (over 1,000,000 bytes, or not a JPEG). At most 20, "
                + "newest first, leaving out the first 100 ids in skip. Needs Manage calendar or Manage templates. "
                + "Changes nothing.")
            .Produces<CalendarCoversNeedingCopyView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/covers/{id:guid}", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                var cover = await db.CalendarCoverPictures.AsNoTracking()
                    .Where(c => c.Id == id)
                    .Select(c => new { c.Bytes, c.ContentType })
                    .FirstOrDefaultAsync(ct);

                if (cover is null)
                    return Results.NotFound();

                // A cover never changes once kept, so its address can be kept as long as it lives.
                http.Response.Headers.CacheControl = "private, max-age=604800, immutable";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers.ContentSecurityPolicy = "sandbox";

                return Results.Bytes(cover.Bytes, cover.ContentType);
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendarCover")
            .WithSummary("Get Discord picture")
            .WithDescription("The picture kept for an event's Discord cover and channel post.")
            .Produces<byte[]>(StatusCodes.Status200OK, "image/png", "image/jpeg", "image/gif", "image/webp")
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // The video picked in the form for Bluesky's post: kept by Modbot until the post goes out,
        // because Bluesky deletes an upload no post points to within hours. Its own request, like
        // a cover, so saving stays plain JSON.
        group.MapPost("/bluesky-video", (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) => CalendarBlueskyVideoFiles.UploadAsync(http, db, clock, ct))
            // No declared request body: the body is a file.
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("UploadCalendarBlueskyVideo")
            .WithSummary("Upload Bluesky video")
            .WithDescription(
                "Keeps a video for an event's Bluesky post. Needs Manage calendar or Manage templates. The "
                + "body is the video itself: an MP4, MPEG, WebM or QuickTime file of at most 50 MB, told apart "
                + "by its first bytes. Answers with its id; save that in the event's blueskyVideo. Modbot keeps "
                + "it until the event is deleted or given another video; one no event was saved with is "
                + "deleted once it is a day old, within the hour after. It goes to Bluesky only as the post is made.")
            .Produces<CalendarBlueskyVideoFileView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/bluesky-video/{id:guid}", (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                CancellationToken ct) => CalendarBlueskyVideoFiles.GetAsync(http, id, db, ct))
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendarBlueskyVideo")
            .WithSummary("Get Bluesky video")
            .WithDescription("The video kept for an event's Bluesky post.")
            .Produces<byte[]>(StatusCodes.Status200OK, "video/mp4", "video/quicktime", "video/webm", "video/mpeg")
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // The Klipy key the form's GIF button searches with. Klipy has the browser search and load the GIFs
        // itself, so the key is handed to the browser; only people who edit events get it.
        group.MapGet("/gif-key", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                var key = await db.Settings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.KlipyKey).FirstOrDefaultAsync(ct);
                return Results.Ok(new CalendarGifKeyView(string.IsNullOrWhiteSpace(key) ? null : key));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("GetCalendarGifKey")
            .WithSummary("Get GIF search key")
            .WithDescription(
                "The Klipy key the form's GIF button searches with, or null when the owner has set none. Needs "
                + "Manage calendar or Manage templates. Klipy has each person's browser search and load its GIFs "
                + "itself, so the key goes to the browser; it is set in Settings under Bluesky.")
            .Produces<CalendarGifKeyView>()
            .Produces(StatusCodes.Status403Forbidden);

        // The picture behind an event's picture link, for the form to crop and turn into a PNG in
        // the browser (§15.2). Fetched by Modbot, kept nowhere (PictureLinkFetch).
        group.MapPost("/picture-link", (
                HttpContext http,
                [FromBody] CalendarPictureLinkRequest body,
                [FromServices] ModbotContext db,
                // Optional: the VRChat side is wired by the host, not by the API.
                [FromServices] Core.Files.IPictures? vrchatPictures,
                CancellationToken ct) =>
                RefusedWithoutEditorRights(http) is { } refused
                    ? Task.FromResult(refused)
                    : PictureLinkFetch.AnswerAsync(http, body.Url, db, vrchatPictures, ct))
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("FetchCalendarPictureLink")
            .WithSummary("Fetch picture link")
            .WithDescription(
                "Fetches the picture behind an event's picture link and returns its bytes, for the "
                + "form to crop. Needs Manage calendar or Manage templates. The link must be https on port 443. Modbot connects only to public "
                + "addresses, checks every redirect the same way and follows at most three, reads a "
                + "page only as far as its og:image or twitter:image, stops at 10 MB and 15 seconds, "
                + "and returns only PNG, JPEG, GIF, WebP, BMP, AVIF or HEIC, told apart by the bytes. "
                + "A VRChat file link is fetched with Modbot's VRChat session. Nothing is kept.")
            .Produces<byte[]>(
                StatusCodes.Status200OK,
                "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/avif", "image/heic")
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status502BadGateway);

        group.MapGet("/discord-duplicates", async (
                [FromServices] ModbotContext db,
                [FromServices] IDiscordServerEvents serverEvents,
                CancellationToken ct) =>
                Results.Ok(await CalendarDiscordDuplicates.BuildAsync(db, serverEvents, ct)))
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("ListDiscordEventDuplicates")
            .WithSummary("List possible duplicate Discord events")
            .WithDescription(
                "Events in the Discord server, made by anyone, that look like copies of each other: the same "
                + "title once case, spaces, punctuation, emoji and anything in brackets are left out, starting "
                + $"at most {(int)DiscordEventDuplicates.StartsWithin.TotalMinutes} minutes apart. Says which bot made each copy and which is Modbot's own; a "
                + "person is never named. Discord is asked at most once every five minutes. Changes nothing.")
            .Produces<CalendarDiscordDuplicatesView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/same-events", async (
                [FromBody] CalendarSameEventRequest? body,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                var zone = CalendarRepeat.FindZone(body?.TimeZone);

                if (body is null || string.IsNullOrWhiteSpace(body.Title) || zone is null || ParseLocal(body.StartsAt) is not { } local)
                    return Results.BadRequest(new { error = "Give a title, a start and a time zone." });

                var startsAt = local.InZoneLeniently(zone).ToDateTimeOffset();

                return Results.Ok(await CalendarSameEvents.FindAsync(db, body.Title, startsAt, body.EventId, ct));
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("FindSameCalendarEvents")
            .WithSummary("Find events like one about to be saved")
            .WithDescription(
                "Events in Modbot's calendar, including the ones kept from VRChat's group calendar the last "
                + "time it was read, with the same title (as the Discord duplicate finder compares titles) "
                + $"starting at most {(int)DiscordEventDuplicates.StartsWithin.TotalMinutes} minutes apart. Reads only what Modbot has stored: "
                + "VRChat is not asked, so a save never waits on it. Changes nothing and never refuses a save.")
            .Produces<CalendarSameEventsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/invite-choices", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromQuery] bool? template,
                CancellationToken ct) =>
            {
                if (RefusedWithoutEditorRights(http) is { } refused)
                    return refused;

                var staff = await db.Users.AsNoTracking()
                    .Where(u => u.DeletedAt == null && !u.IsDisabled)
                    .OrderBy(u => u.Username)
                    .Select(u => new CalendarStaffChoice(
                        u.Id,
                        u.Username,
                        u.VRChatUserId != null && u.VRChatUserId != "",
                        u.DiscordUserId != null && u.DiscordUserId != ""))
                    .ToListAsync(ct);

                // Only each list's id and name go out, never who is on it. Picking one is the Lists rule's to
                // allow, and the template editor (`template=true`) also lets Manage templates.
                var lists = MayPickAList(ModbotAuth.PermissionsOf(http.User), template == true)
                    ? await db.SavedLists.AsNoTracking()
                        .Where(l => l.DeletedAt == null)
                        .OrderBy(l => l.Name)
                        .Select(l => new CalendarListChoice(l.Id, l.Name))
                        .ToListAsync(ct)
                    : null;

                return Results.Ok(new CalendarInviteChoicesView(staff, lists));
            })
            .RequiresFlag(ModbotPermissions.ViewCalendar)
            .WithName("ListCalendarInviteChoices")
            .WithSummary("List who an event can invite")
            .WithDescription(
                "The staff accounts an event can invite as its host and staff, and the saved lists it can "
                + "invite (each list's id and name only). Lists are null without See members and See profiles; "
                + "with template=true, Manage templates is enough too. Needs Manage calendar or "
                + "Manage templates, because the template editor picks them too.")
            .Produces<CalendarInviteChoicesView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/feed", async (
                [FromServices] ModbotContext db,
                [FromServices] ISecretProtector protector,
                CancellationToken ct) =>
            {
                var feed = await db.CalendarFeeds.AsNoTracking().FirstOrDefaultAsync(f => f.Id == 1, ct);
                var token = feed is null ? null : protector.Unprotect(feed.TokenEncrypted);

                return Results.Ok(await FeedViewAsync(db, token, ct));
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("GetCalendarFeed")
            .WithSummary("Get calendar feed link")
            .WithDescription("The calendar feed's link, or nulls when none has been made.")
            .Produces<CalendarFeedView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/feed", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] ISecretProtector protector,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var feed = await db.CalendarFeeds.FirstOrDefaultAsync(f => f.Id == 1, ct);
                var replaced = feed is not null;

                if (feed is null)
                {
                    feed = new CalendarFeed { Id = 1 };
                    db.CalendarFeeds.Add(feed);
                }

                feed.TokenHash = HashToken(token);
                feed.TokenEncrypted = protector.Protect(token);
                feed.CreatedAt = clock.UtcNow;

                await db.SaveChangesAsync(ct);
                await facts.RecordAsync(
                    FactType.CalendarFeedRegenerated, "calendar-feed", Actor.Of(http),
                    new JsonObject { ["replaced"] = replaced }, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(await FeedViewAsync(db, token, ct));
            })
            .RequiresFlag(ModbotPermissions.ManageCalendar)
            .WithName("RegenerateCalendarFeed")
            .WithSummary("Replace calendar feed link")
            .WithDescription("Make a new calendar feed link. The old one stops working at once.")
            .Produces<CalendarFeedView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/feed/{token}.ics", async (
                [FromRoute] string token,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
                    return Results.NotFound();

                var hash = HashToken(token);
                if (!await db.CalendarFeeds.AsNoTracking().AnyAsync(f => f.TokenHash == hash, ct))
                    return Results.NotFound();

                var now = clock.UtcNow;
                var events = await FeedEventsAsync(db, now, publicOnly: false, ct);
                var names = await FeedWorldNamesAsync(db, events, ct);

                var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

                if (settings is not null)
                    await CalendarAutoLinks.ResolveAsync(db, settings, events, ct);

                var body = CalendarFeedWriter.Write(FeedName(settings), events, names, now, settings?.PublicAddress);
                return Results.Text(body, "text/calendar; charset=utf-8", Encoding.UTF8);
            })
            .AllowAnonymous()
            .WithName("GetCalendarFeedFile")
            .WithSummary("Get calendar feed file")
            .WithDescription(
                "The calendar feed as iCalendar. No sign-in: the token in the address is the key. Holds "
                + "every scheduled and open event, and finished and cancelled ones for 30 days after.")
            .Produces<string>(StatusCodes.Status200OK, "text/calendar")
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/join/{id:guid}", async (
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                var link = await JoinLinkAsync(db, id, ct);
                return link is null ? Results.NotFound() : Results.Redirect(link);
            })
            .AllowAnonymous()
            .WithName("JoinCalendarEvent")
            .WithSummary("Join an event")
            .WithDescription(
                "Sends a person on to the open instance of an event, for a Discord event's location.")
            .Produces(StatusCodes.Status302Found)
            .Produces(StatusCodes.Status404NotFound);

        return app;
    }

    /// <summary>
    /// The picture in a request body, read until it runs one byte past
    /// <see cref="VRChatPictureUploads.MaxBytes"/> and no further: enough to know it is too big
    /// without holding all of it. A body that says its length (a browser's file always does, and the
    /// caller has already refused one over the limit) is read straight into an array of that size,
    /// with no second copy.
    /// </summary>
    internal static async Task<byte[]> ReadPictureAsync(Stream body, long? length, CancellationToken ct)
    {
        const int OverTheLimit = (int)VRChatPictureUploads.MaxBytes + 1;

        if (length is { } size and <= VRChatPictureUploads.MaxBytes)
        {
            var whole = new byte[size];
            var filled = 0;

            while (filled < whole.Length)
            {
                var read = await body.ReadAsync(whole.AsMemory(filled), ct);
                if (read == 0)
                    break;

                filled += read;
            }

            // The body ended early: what arrived is the picture.
            if (filled < whole.Length)
                Array.Resize(ref whole, filled);

            return whole;
        }

        // No length (a chunked body): grow as it arrives.
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];

        while (buffer.Length < OverTheLimit)
        {
            var wanted = (int)Math.Min(chunk.Length, OverTheLimit - buffer.Length);
            var read = await body.ReadAsync(chunk.AsMemory(0, wanted), ct);
            if (read == 0)
                break;

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// The events a feed lists at <paramref name="now"/>: live ones, and finished or cancelled ones
    /// for a while after (calendar design §6). The database narrows it to those states, and the
    /// writer's own rule decides. With <paramref name="publicOnly"/>, only the events the public feed
    /// may list (§6.1).
    /// </summary>
    internal static async Task<List<CalendarEvent>> FeedEventsAsync(
        ModbotContext db, DateTimeOffset now, bool publicOnly, CancellationToken ct)
    {
        var since = now - CalendarFeedWriter.KeepEndedFor;

        // A finished event's last date can only have ended inside the window when: a one-off
        // ends in it; a repeat's last day is no earlier than the window's start, less the
        // longest an event may last and a day for time zones; or one date was moved into it.
        // Only those are loaded, so the feed does not read every event a group ever ran.
        var lastDayFrom = DateOnly.FromDateTime((since - MaxLength - TimeSpan.FromDays(1)).UtcDateTime);

        var query = db.CalendarEvents.AsNoTracking()
            .Where(e => e.DeletedAt == null
                && (e.State == CalendarEventStates.Scheduled
                    || e.State == CalendarEventStates.Open
                    || (e.State == CalendarEventStates.Finished
                        && ((e.Repeat == CalendarRepeats.None && e.EndsAt >= since)
                            || (e.Repeat != CalendarRepeats.None && (e.RepeatUntil == null || e.RepeatUntil >= lastDayFrom || e.RepeatTimes != null))
                            || e.DateChanges.Any(c => c.EndsAt >= since)))
                    || (e.State == CalendarEventStates.Cancelled && e.CancelledAt >= since)));

        // The same rule as CalendarFeedWriter.IsPublic, so far as the database can say it: the
        // visibility only counts while the event goes to VRChat's calendar. The roles are checked
        // by the writer's rule below.
        if (publicOnly)
            query = query.Where(e => e.PublishToVRChat && e.Visibility == "public");

        var candidates = await query.ToListAsync(ct);

        return publicOnly
            ? candidates.Where(e => CalendarFeedWriter.BelongsInPublic(e, now)).ToList()
            : candidates.Where(e => CalendarFeedWriter.Belongs(e, now)).ToList();
    }

    /// <summary>The names Modbot knows for the worlds of <paramref name="events"/>, by world id.</summary>
    internal static async Task<Dictionary<string, string>> FeedWorldNamesAsync(
        ModbotContext db, IReadOnlyList<CalendarEvent> events, CancellationToken ct)
    {
        // A date may name a world of its own, so the names of those come too.
        var worldIds = events
            .SelectMany(e => e.DateChanges.Select(c => c.OwnValues?.WorldId?.Value).Append(e.WorldId))
            .Where(id => id != null)
            .Select(id => id!)
            .Distinct()
            .ToList();

        return await db.VRChatWorlds.AsNoTracking()
            .Where(w => worldIds.Contains(w.WorldId) && w.Name != null)
            .ToDictionaryAsync(w => w.WorldId, w => w.Name!, StringComparer.Ordinal, ct);
    }

    /// <summary>The calendar's name in a feed: the managed group's, or Modbot.</summary>
    internal static string FeedName(Modbot.Core.Data.Entities.Settings? settings) =>
        string.IsNullOrWhiteSpace(settings?.ManagedGroupName) ? "Modbot" : settings.ManagedGroupName;

    /// <summary>SHA-256 of a feed token, hex. Only the hash is ever matched.</summary>
    public static string HashToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>The join link for an event's open instance, or null when there is none open.</summary>
    public static async Task<string?> JoinLinkAsync(ModbotContext db, Guid eventId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var calendarEvent = await db.CalendarEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == eventId && e.DeletedAt == null && e.State == CalendarEventStates.Open, ct);

        if (calendarEvent?.OccurrenceStartsAt is not { } occurrence)
            return null;

        var opening = await db.CalendarOpenings.AsNoTracking()
            .FirstOrDefaultAsync(o => o.EventId == eventId && o.OccurrenceStartsAt == occurrence && o.Location != null, ct);

        if (opening?.Location is null)
            return null;

        if (opening.InstanceId is { } instanceId
            && await db.VRChatInstances.AsNoTracking().AnyAsync(i => i.Id == instanceId && i.ClosedAt != null, ct))
        {
            return null;
        }

        return InstanceJoinLink.For(opening.Location);
    }

    private static async Task<CalendarFeedView> FeedViewAsync(ModbotContext db, string? token, CancellationToken ct)
    {
        if (token is null)
            return new CalendarFeedView(null, null);

        var path = $"/api/calendar/feed/{token}.ics";
        var address = await db.Settings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.PublicAddress).FirstOrDefaultAsync(ct);

        return new CalendarFeedView(path, string.IsNullOrWhiteSpace(address) ? null : address.TrimEnd('/') + path);
    }

    /// <summary>
    /// Checks a save and copies it onto the event. Null when it may be saved; otherwise a 400 with
    /// everything wrong at once, in <c>problems</c>, joined in <c>error</c> (calendar design §17.2,
    /// added 2026-10-02).
    /// </summary>
    /// <remarks>
    /// <para>
    /// When the event goes to VRChat's calendar and the group as last read says Modbot's VRChat
    /// account lacks Manage Group Calendar, that comes first: nothing else matters until it is
    /// given. It never refuses a save on its own. The last read may be minutes old, a save never
    /// waits on VRChat to read it again, and the event is still worth saving for its other places;
    /// the VRChat calendar loop reads the group again before it refuses to send (§17.1).
    /// </para>
    /// </remarks>
    /// <param name="keptMention">The role already on the event, before this save changes it.</param>
    /// <param name="keptCover">The Discord picture already on the event, before this save changes it.</param>
    /// <param name="series">
    /// Set when the request is one date's values, checked on a copy of the event as it is on that date: what the
    /// series already has is kept as well (a date may keep the series' role, picture or video too), and the world
    /// list and categories, which a date cannot change, are not asked about.
    /// </param>
    private static async Task<IResult?> RefusedAsync(
        ModbotContext db, CalendarEventRequest body, CalendarEvent target, string? keptMention, Guid? keptCover, CancellationToken ct,
        CalendarEvent? series = null)
    {
        // Read before the change is applied: the pictures the event already has are not asked for again.
        List<Guid> keptBlueskyPictures = [.. target.BlueskyPictureIds ?? []];
        var keptBlueskyVideo = target.BlueskyVideoId;

        if (series is not null)
        {
            keptBlueskyPictures.AddRange(series.BlueskyPictureIds ?? []);

            if (body.BlueskyVideo?.VideoId is { } askedVideo && askedVideo == series.BlueskyVideoId)
                keptBlueskyVideo = series.BlueskyVideoId;
        }

        var problems = ApplyAll(body, target);

        if (await BlueskyPicturesProblemAsync(db, body, keptBlueskyPictures, ct) is { } picturesProblem)
            problems.Add(picturesProblem);

        if (await BlueskyVideoProblemAsync(db, body.BlueskyVideo, keptBlueskyVideo, ct) is { } videoProblem)
            problems.Add(videoProblem);

        if (series is null && await ListProblemAsync(db, body, ct) is { } listProblem)
            problems.Add(listProblem);

        if (await MentionProblemAsync(db, body, keptMention, ct) is { } mentionProblem)
            problems.Add(mentionProblem);

        if (await CoverProblemAsync(db, body, keptCover, ct) is { } coverProblem)
            problems.Add(coverProblem);

        var categories = await CategoriesAsync(db, body, problems, ct);

        if (problems.Count == 0)
        {
            // Null keeps the event's categories; a list, even an empty one, replaces them.
            if (categories is not null)
            {
                target.Categories.Clear();
                target.Categories.AddRange(categories);
            }

            return null;
        }

        if (body.PublishToVRChat && !body.Draft)
        {
            var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

            if (settings?.ManagedGroupId is { Length: > 0 } groupId && CalendarVRChatChecks.LacksCalendarPermission(settings))
            {
                problems.Insert(0, VRChatGroupPermissions.Sentence(
                    new MissingGroupPermission(VRChatGroupPermissions.ManageCalendar, groupId, null, null)));
            }
        }

        return Results.BadRequest(new { error = string.Join(" ", problems), problems });
    }

    /// <summary>
    /// After a save of the event or of one of its dates: every place that failed goes back to
    /// waiting with its failure cleared, so the event shows it being sent rather than the failure
    /// the save may have fixed, and the loops send it again (calendar design §17.3, added
    /// 2026-10-02). A VRChat create that got no answer keeps its own way (§3.1).
    /// </summary>
    private static async Task ClearFailuresAsync(ModbotContext db, Guid eventId, DateTimeOffset now, CancellationToken ct)
    {
        var failed = await db.CalendarEventPlaces
            .Where(p => p.EventId == eventId && p.State == CalendarPlaceStates.Failed)
            .ToListAsync(ct);

        foreach (var place in failed)
        {
            if (place.Place == CalendarPlaces.VRChat)
                CalendarVRChatPublisher.ClearAfterEdit(place, now);
            else if (place.Place == CalendarPlaces.Google)
                CalendarGooglePublisher.ClearAfterEdit(place, now);
            else
                CalendarDiscordRetry.ClearAfterEdit(place, now);
        }
    }

    /// <summary>
    /// The categories made in Modbot that a request names, or null when it names none to change
    /// (the event keeps its own). A category that is gone is a problem.
    /// </summary>
    public static async Task<List<CalendarCategory>?> CategoriesAsync(
        ModbotContext db, CalendarEventRequest body, List<string> problems, CancellationToken ct)
    {
        if (body.CategoryIds is null)
            return null;

        var ids = body.CategoryIds.Distinct().ToList();
        var found = await db.CalendarCategories.Where(c => ids.Contains(c.Id)).ToListAsync(ct);

        if (found.Count != ids.Count)
            problems.Add("A category you picked is gone. Choose again.");

        return found;
    }

    /// <summary>What is wrong with the Discord picture an event names, or null (§15.4).</summary>
    internal static async Task<string?> CoverProblemAsync(
        ModbotContext db, CalendarEventRequest body, Guid? kept, CancellationToken ct)
    {
        if (body.CoverPictureId is not { } id || id == kept)
            return null;

        return await db.CalendarCoverPictures.AnyAsync(c => c.Id == id, ct)
            ? null
            : "That Discord picture is gone. Choose it again.";
    }

    /// <summary>What is wrong with the pictures an event names for its Bluesky post, or null: a picture that is gone and is not one the event already had.</summary>
    internal static async Task<string?> BlueskyPicturesProblemAsync(
        ModbotContext db, CalendarEventRequest body, IReadOnlyCollection<Guid> kept, CancellationToken ct)
    {
        if (body.BlueskyPictures is not { Count: > 0 } pictures)
            return null;

        var asked = pictures.Select(p => p.PictureId).Distinct().Where(id => !kept.Contains(id)).ToList();
        if (asked.Count == 0)
            return null;

        var found = await db.CalendarCoverPictures.Where(c => asked.Contains(c.Id)).CountAsync(ct);
        return found == asked.Count ? null : "A Bluesky picture is gone. Add it again.";
    }

    /// <summary>
    /// The video Bluesky's post has after a save: what the request names (a choice with neither a file nor a
    /// link is no video), or the event's own when the request names none.
    /// </summary>
    internal static BlueskyPostVideo? VideoAfter(CalendarEventRequest body, CalendarEvent target) =>
        body.BlueskyVideo is { } choice ? VideoOfChoice(choice) : target.BlueskyVideo;

    /// <summary>
    /// The GIF Bluesky's post has after a save: what the request names (a choice with no address is no GIF), or
    /// the event's own when the request names none.
    /// </summary>
    internal static BlueskyPostGif? GifAfter(CalendarEventRequest body, CalendarEvent target) =>
        body.BlueskyGif is { } choice ? GifOfChoice(choice) : target.BlueskyGif;

    /// <summary>A GIF choice as the event keeps it, or null when it names no address.</summary>
    internal static BlueskyPostGif? GifOfChoice(CalendarBlueskyGifChoice choice) =>
        string.IsNullOrWhiteSpace(choice.Url) ? null : new BlueskyPostGif(choice.Url.Trim(), (choice.Alt ?? string.Empty).Trim());

    /// <summary>A video choice as the event keeps it, or null when it names neither a file nor a link.</summary>
    internal static BlueskyPostVideo? VideoOfChoice(CalendarBlueskyVideoChoice choice) =>
        choice.VideoId is null && string.IsNullOrWhiteSpace(choice.Url)
            ? null
            : new BlueskyPostVideo(choice.VideoId, choice.VideoId is null ? choice.Url!.Trim() : null, (choice.Alt ?? string.Empty).Trim());

    /// <summary>What is wrong with the video an event names for its Bluesky post, or null: a kept file that is gone and is not the one the event already had.</summary>
    internal static async Task<string?> BlueskyVideoProblemAsync(
        ModbotContext db, CalendarBlueskyVideoChoice? choice, Guid? kept, CancellationToken ct)
    {
        if (choice?.VideoId is not { } id || id == kept)
            return null;

        return await db.CalendarBlueskyVideos.AnyAsync(v => v.Id == id, ct) ? null : CalendarBlueskyText.VideoGone;
    }

    /// <summary>
    /// Deletes a kept Bluesky video no live event, template or post still to go uses: its event was
    /// deleted or given another video. A copy of an event shares its video, so the file stays while any of them points at it.
    /// </summary>
    internal static async Task DropVideoIfUnusedAsync(ModbotContext db, Guid? videoId, CancellationToken ct)
    {
        if (videoId is not { } id)
            return;

        if ((await CalendarBlueskyVideosInUse.ReadAsync(db, ct)).Contains(id))
            return;

        await db.CalendarBlueskyVideos.Where(v => v.Id == id).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Deletes a Discord picture no live event uses any more: its event was deleted or given
    /// another one (§15.4). A copy of an event shares its picture, so the picture stays while any
    /// event still points at it.
    /// </summary>
    private static async Task DropCoverIfUnusedAsync(ModbotContext db, Guid? coverId, CancellationToken ct)
    {
        if (coverId is not { } id)
            return;

        if (await db.CalendarEvents.AnyAsync(e => e.CoverPictureId == id && e.DeletedAt == null, ct))
            return;

        // Or one of its Bluesky pictures: an event's, a template's, or one a Bluesky post was sent with.
        if ((await CalendarBlueskyPicturesInUse.ReadAsync(db, ct)).Contains(id))
            return;

        // Or a date of a repeating event that has a cover of its own.
        if ((await CalendarDateOwnFiles.ReadAsync(db, ct)).Covers.Contains(id))
            return;

        // So may a template.
        if (await db.CalendarTemplates.AnyAsync(t => t.CoverPictureId == id, ct))
            return;

        // A post may use the same picture (posts design §2.2): it stays while one does.
        if (await db.Posts.AnyAsync(p => p.PictureId == id, ct))
            return;

        await db.CalendarCoverPictures.Where(c => c.Id == id).ExecuteDeleteAsync(ct);
    }

    /// <summary>What is wrong with the world list an event names, or null.</summary>
    internal static async Task<string?> ListProblemAsync(ModbotContext db, CalendarEventRequest body, CancellationToken ct)
    {
        if (body.WorldListId is not { } listId)
            return null;

        if (!await db.WorldLists.AnyAsync(l => l.Id == listId, ct))
            return "That world list does not exist.";

        if (!body.Draft && (await WorldListContents.FilledAsync(db, [listId], ct)).Count == 0)
            return "That world list has no worlds.";

        return null;
    }

    /// <summary>
    /// The role the channel post mentions (calendar design §3.3.1): one in the server in settings
    /// that the bot may mention, and never @everyone. Read from Modbot's copy of the role list, so
    /// it answers while the bot is offline.
    /// </summary>
    /// <param name="kept">
    /// The role already on the event. Keeping it is allowed even when the bot may no longer mention
    /// it, so an unrelated edit is not refused for a change made in Discord; @everyone never is.
    /// </param>
    public static async Task<string?> MentionProblemAsync(
        ModbotContext db, CalendarEventRequest body, string? kept, CancellationToken ct)
    {
        var roleId = body.MentionRoleId?.Trim();
        if (string.IsNullOrEmpty(roleId))
            return null;

        var guildId = (await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.DiscordGuildId)
            .FirstOrDefaultAsync(ct))?.Trim();

        if (string.Equals(roleId, guildId, StringComparison.Ordinal))
            return "The post cannot mention @everyone.";

        var role = string.IsNullOrEmpty(guildId)
            ? null
            : await db.DiscordRoles.AsNoTracking().FirstOrDefaultAsync(r => r.RoleId == roleId && r.GuildId == guildId, ct);

        if (role is { Everyone: true })
            return "The post cannot mention @everyone.";

        if (string.Equals(roleId, kept, StringComparison.Ordinal))
            return null;

        if (role is null || role.RemovedAt is not null)
            return "That role is not in the Discord server.";

        var server = await db.DiscordServers.AsNoTracking().FirstOrDefaultAsync(s => s.GuildId == guildId, ct);

        return DiscordRole.BotCanMention(role, server) ? null : "The bot may not mention that role.";
    }

    /// <summary>
    /// Picks the current date's world straight after a save, so the page shows it at once rather than
    /// after the scheduler's next pass (world lists design §5). Modbot picks it, not the person who
    /// saved: the scheduler would have picked the same way a moment later.
    /// </summary>
    internal static async Task PickDateAsync(
        ModbotContext db, AccountFacts facts, IModbotClock clock, CalendarEvent calendarEvent, CancellationToken ct)
    {
        if (!WorldPicker.NeedsDatePick(calendarEvent))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var result = await new WorldPicker(db, clock).PickForDateAsync(calendarEvent, by: null, ct);
        await db.SaveChangesAsync(ct);

        if (result is { Outcome: WorldPickOutcome.Picked })
        {
            await facts.RecordAsync(
                FactType.CalendarWorldPicked,
                calendarEvent.Id.ToString(),
                actor: null,
                await WorldPicker.FactDataAsync(db, calendarEvent, result, again: false, ct),
                ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Checks who the event invites against what exists and what the caller may pick (calendar
    /// auto-invite design §9). Null when it is fine.
    /// </summary>
    /// <param name="keptListId">The list already on the event: keeping it needs no more than editing the event.</param>
    /// <param name="onTemplate">
    /// True when a template is being saved: Manage templates may pick a list there (auto-invite design §9).
    /// An event made from the template is checked as any event, so without the Lists rule it is refused.
    /// </param>
    /// <param name="kept">
    /// The staff accounts already on the event. Not checked again, so an account disabled since does
    /// not stop an unrelated edit; the invites leave a disabled account out anyway.
    /// </param>
    internal static async Task<IResult?> CheckInvitesAsync(
        HttpContext http,
        ModbotContext db,
        CalendarEventRequest body,
        Guid? keptListId,
        IReadOnlyCollection<Guid> kept,
        CancellationToken ct,
        bool onTemplate = false)
    {
        var accounts = new List<Guid>();

        if (body.InviteHostUserId is { } host)
            accounts.Add(host);

        accounts.AddRange(body.InviteStaffUserIds ?? []);
        accounts = [.. accounts.Distinct().Where(id => !kept.Contains(id))];

        if (accounts.Count > 0)
        {
            var found = await db.Users.AsNoTracking()
                .CountAsync(u => accounts.Contains(u.Id) && u.DeletedAt == null && !u.IsDisabled, ct);

            if (found != accounts.Count)
                return Results.BadRequest(new { error = "That staff account does not exist." });
        }

        if (body.InviteListId is not { } listId || listId == keptListId)
            return null;

        if (!MayPickAList(ModbotAuth.PermissionsOf(http.User), onTemplate))
        {
            return Results.Json(
                new { error = "Picking a list needs See members and See profiles." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        var exists = await db.SavedLists.AsNoTracking().AnyAsync(l => l.Id == listId && l.DeletedAt == null, ct);
        return exists ? null : Results.BadRequest(new { error = "That list does not exist." });
    }

    /// <summary>Works out the event's state and current occurrence; says so when nothing is left of it.</summary>
    private static string? Place(CalendarEvent calendarEvent, DateTimeOffset now) =>
        CalendarTimeline.Advance(calendarEvent, now) == CalendarStep.Finished
            ? "That event has already ended."
            : null;

    /// <summary>Why one date of this event cannot be cancelled or changed now, or null when it can.</summary>
    private static IResult? DateProblem(CalendarEvent calendarEvent, DateTimeOffset planned, DateTimeOffset now) =>
        CalendarCancellations.DateProblem(calendarEvent, planned, now) is { } problem ? Refusal(problem.Status, problem.Error) : null;

    /// <summary>A cancel's result as the endpoints have always answered it: 204, 404, or 400 or 409 with the words.</summary>
    private static IResult CancelAnswer(CalendarCancelResult result) => result.Status switch
    {
        CalendarCancelStatus.Done or CalendarCancelStatus.AlreadyCancelled => Results.NoContent(),
        CalendarCancelStatus.NotFound => Results.NotFound(),
        _ => Refusal(result.HttpStatus, result.Error ?? string.Empty),
    };

    private static IResult Refusal(int status, string error) => status == StatusCodes.Status409Conflict
        ? Results.Conflict(new { error })
        : Results.BadRequest(new { error });

    /// <summary>Checks a change to one date. Returns what is wrong, or null.</summary>
    private static string? ApplyDate(CalendarDateRequest body, CalendarEvent calendarEvent, CalendarOccurrence was, DateTimeOffset now)
    {
        if (body.EndsAt <= body.StartsAt)
            return "The end must be after the start.";

        if (body.EndsAt - body.StartsAt > MaxLength)
            return "An event can last at most 7 days.";

        if (body.EndsAt <= now)
            return "That time has already passed.";

        // A date that has opened has started its Discord event, which Discord cannot move; its end
        // can still change.
        if (CalendarRepeat.OpensAt(calendarEvent, was) <= now && body.StartsAt != was.StartsAt)
            return "That date has already started.";

        if (body.Title?.Trim() is { Length: > CalendarEvent.MaxTitleLength })
            return $"The title is longer than {CalendarEvent.MaxTitleLength} characters.";

        if (CalendarAutoLinks.HasLink(body.Title))
            return LinkInTitle("title");

        if (body.Description?.Trim() is { Length: > CalendarEvent.MaxDescriptionLength })
            return $"The description is longer than {CalendarEvent.MaxDescriptionLength} characters.";

        // Two dates starting together could not be told apart by the places that name a date by
        // its start: the instance opened for it, and the page.
        var clash = CalendarRepeat.Between(calendarEvent, body.StartsAt - TimeSpan.FromTicks(1), body.StartsAt + TimeSpan.FromTicks(1))
            .Any(o => o.StartsAt == body.StartsAt && o.PlannedStartsAt != was.PlannedStartsAt);

        if (clash)
            return "Another date of this event starts then.";

        // Modbot keeps dates in order however far one moves, but whether VRChat takes one of its
        // dates moved past another is not known (calendar design §10). An event on VRChat's
        // calendar keeps each date between its neighbours, by their planned starts.
        if (calendarEvent.PublishToVRChat && PastANeighbour(calendarEvent, was, body.StartsAt) is { } past)
            return past;

        return null;
    }

    /// <summary>What is wrong when a date would start at or past the date before or after it, or null.</summary>
    private static string? PastANeighbour(CalendarEvent calendarEvent, CalendarOccurrence was, DateTimeOffset startsAt)
    {
        var planned = was.PlannedStartsAt;
        var length = CalendarRepeat.LengthOf(calendarEvent);

        // The planned dates either side: the one just before, and the one just after.
        DateTimeOffset? before = null;
        DateTimeOffset? after = null;

        foreach (var date in CalendarRepeat.PlannedBetween(calendarEvent, planned - TimeSpan.FromDays(400) - length, planned + TimeSpan.FromDays(400)))
        {
            if (date.StartsAt < planned)
                before = date.StartsAt;
            else if (date.StartsAt > planned)
            {
                after = date.StartsAt;
                break;
            }
        }

        if (after is { } next && startsAt >= next)
            return "Can't move a date past the next date on VRChat.";

        if (before is { } previous && startsAt <= previous)
            return "Can't move a date past the date before it on VRChat.";

        return null;
    }

    /// <summary>A date's own words: null when empty or the same as the event's.</summary>
    private static string? Own(string? text, string eventText)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, eventText, StringComparison.Ordinal) ? null : trimmed;
    }

    private static JsonObject DateFields(CalendarEvent calendarEvent, CalendarOccurrence date) => new()
    {
        ["startsAt"] = date.StartsAt.ToString("O", CultureInfo.InvariantCulture),
        ["endsAt"] = date.EndsAt.ToString("O", CultureInfo.InvariantCulture),
        ["title"] = CalendarRepeat.TitleOf(calendarEvent, date),
        ["description"] = CalendarRepeat.DescriptionOf(calendarEvent, date),
    };

    /// <summary>Checks a request and copies it onto the event. Returns the first thing wrong, or null.</summary>
    /// <param name="preview">
    /// For the form's preview: a piece not filled in yet -- the title, the description VRChat needs,
    /// the channel, the world to open -- is let through, so the rest can still be drawn. Everything
    /// that would be refused for its shape or its length is still refused.
    /// </param>
    public static string? Apply(CalendarEventRequest body, CalendarEvent target, bool preview = false) =>
        ApplyAll(body, target, preview) is [var first, ..] ? first : null;

    /// <summary>
    /// Checks a request and copies it onto the event when nothing is wrong. Returns everything that
    /// is wrong, in the form's order, so a save is refused once with all of it (calendar design
    /// §17.2, added 2026-10-02); before, it stopped at the first, and a second save found the next.
    /// </summary>
    /// <remarks>
    /// A check that needs an earlier one to have passed -- the end against a start that is not a
    /// time -- is left out while that one fails, rather than said twice.
    /// </remarks>
    /// <param name="preview">As for <see cref="Apply"/>.</param>
    public static List<string> ApplyAll(CalendarEventRequest body, CalendarEvent target, bool preview = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(target);

        var problems = new List<string>();

        var title = body.Title?.Trim() ?? string.Empty;
        // A draft may stay untitled until it is scheduled; the app shows it as "Untitled event".
        if (title.Length == 0 && !preview && !body.Draft)
            problems.Add(CalendarVRChatChecks.NoTitle);

        if (title.Length > CalendarEvent.MaxTitleLength)
            problems.Add($"The title is longer than {CalendarEvent.MaxTitleLength} characters.");

        // Titles are shown as they are in many places (lists, reminders, posts), so they never hold a
        // link: the Links row puts them in descriptions only.
        if (CalendarAutoLinks.HasLink(title))
            problems.Add(LinkInTitle("title"));

        var description = body.Description?.Trim() ?? string.Empty;
        if (description.Length > CalendarEvent.MaxDescriptionLength)
            problems.Add($"The description is longer than {CalendarEvent.MaxDescriptionLength} characters.");

        // Each site's own words: blank is the shared words, null keeps what the event has.
        var vrchatTitle = OwnText(body.VRChatTitle, target.VRChatTitle, "VRChat title", CalendarEvent.MaxTitleLength, problems);
        var vrchatDescription = OwnText(body.VRChatDescription, target.VRChatDescription, "VRChat description", CalendarEvent.MaxDescriptionLength, problems);
        var discordTitle = OwnText(body.DiscordTitle, target.DiscordTitle, "Discord title", CalendarEvent.MaxTitleLength, problems);
        var discordDescription = OwnText(body.DiscordDescription, target.DiscordDescription, "Discord description", CalendarEvent.MaxDescriptionLength, problems);
        var googleTitle = OwnText(body.GoogleTitle, target.GoogleTitle, "Google title", CalendarEvent.MaxTitleLength, problems);
        var googleDescription = OwnText(body.GoogleDescription, target.GoogleDescription, "Google description", CalendarEvent.MaxDescriptionLength, problems);
        var blueskyTitle = OwnText(body.BlueskyTitle, target.BlueskyTitle, "Bluesky title", CalendarEvent.MaxTitleLength, problems);
        var blueskyDescription = OwnText(body.BlueskyDescription, target.BlueskyDescription, "Bluesky description", CalendarEvent.MaxDescriptionLength, problems);

        // A post holds 300 graphemes in all, so the description's own text may not be longer than that.
        if (body.BlueskyDescription is not null && blueskyDescription is not null
            && new StringInfo(blueskyDescription).LengthInTextElements > BlueskyText.GraphemeLimit)
            problems.Add(CalendarBlueskyText.DescriptionTooLong);

        // Google's colour: null keeps the event's, blank is the calendar's own, anything else is one of Google's ids.
        var googleColour = body.GoogleColour is null ? target.GoogleColour
            : string.IsNullOrWhiteSpace(body.GoogleColour) ? null
            : body.GoogleColour.Trim();
        if (googleColour is not null && !CalendarGoogleColours.IsColour(googleColour))
            problems.Add("Google colour must be one of Google's event colours.");

        var googleShowAs = body.GoogleShowAs?.Trim() ?? target.GoogleShowAs;
        if (!CalendarGoogleColours.IsShowAs(googleShowAs))
            problems.Add("Google shows an event as busy or free.");

        var blueskyBefore = body.BlueskyPostBeforeMinutes ?? target.BlueskyPostBeforeMinutes;
        if (body.BlueskyPostBeforeMinutes is { } sentBefore && !CalendarBlueskyText.IsChoice(sentBefore))
            problems.Add(CalendarBlueskyText.BeforeNotAChoice);

        // Bluesky's pictures: null keeps the event's, a list (even an empty one) replaces them.
        if (body.BlueskyPictures is { Count: > CalendarBlueskyText.MostPictures })
            problems.Add(CalendarBlueskyText.TooManyPictures);

        if (body.BlueskyPictures?.Any(p => (p.Alt ?? string.Empty).Length > CalendarBlueskyText.AltMaxLength) == true)
            problems.Add(CalendarBlueskyText.AltTooLong);

        // Bluesky's video: null keeps the event's, a choice with neither a file nor a link takes it away.
        // A post has a video or pictures, never both.
        if (body.BlueskyVideo is { } videoChoice)
        {
            if (videoChoice.VideoId is not null && !string.IsNullOrWhiteSpace(videoChoice.Url))
                problems.Add(CalendarBlueskyText.VideoNeedsOneSource);
            else if (!string.IsNullOrWhiteSpace(videoChoice.Url) && VideoLinks.Problem(videoChoice.Url.Trim()) is { } videoLinkProblem)
                problems.Add(videoLinkProblem);

            if ((videoChoice.Alt ?? string.Empty).Length > CalendarBlueskyText.AltMaxLength)
                problems.Add(CalendarBlueskyText.VideoAltTooLong);
        }

        if (VideoAfter(body, target) is not null && (body.BlueskyPictures?.Count ?? target.BlueskyPictures?.Count ?? 0) > 0)
            problems.Add(CalendarBlueskyText.VideoAndPictures);

        // Bluesky's GIF: null keeps the event's, a choice with no address takes it away. Only a Klipy
        // address is taken. A post has pictures, a video or a GIF: one of the three.
        if (body.BlueskyGif is { } gifChoice)
        {
            if (!string.IsNullOrWhiteSpace(gifChoice.Url) && BlueskyGifs.Problem(gifChoice.Url) is { } gifProblem)
                problems.Add(gifProblem);

            if ((gifChoice.Alt ?? string.Empty).Length > CalendarBlueskyText.AltMaxLength)
                problems.Add(CalendarBlueskyText.GifAltTooLong);
        }

        if (GifAfter(body, target) is not null
            && ((body.BlueskyPictures?.Count ?? target.BlueskyPictures?.Count ?? 0) > 0 || VideoAfter(body, target) is not null))
            problems.Add(CalendarBlueskyText.GifAndOthers);

        // Who may reply and the languages: null keeps the event's.
        if (!BlueskyPostGates.IsChoice(body.BlueskyWhoCanReply))
            problems.Add(CalendarBlueskyText.ReplyChoiceNotAllowed);

        if (BlueskyLanguages.Clean(body.BlueskyLanguages) is { } languages
            && (languages.Count > BlueskyLanguages.Most || !languages.All(BlueskyLanguages.IsCode)))
            problems.Add(CalendarBlueskyText.LanguagesNotAllowed);

        foreach (var (what, ownTitle) in new[] { ("VRChat title", vrchatTitle), ("Discord title", discordTitle), ("Google title", googleTitle), ("Bluesky title", blueskyTitle) })
        {
            if (CalendarAutoLinks.HasLink(ownTitle))
                problems.Add(LinkInTitle(what));
        }

        // VRChat refuses a calendar event with no description (400, seen 2026-09-25). A draft is
        // never sent, so it may stay empty until it is published. VRChat's own description counts.
        if (body.PublishToVRChat && !body.Draft && description.Length == 0 && vrchatDescription is null && !preview)
            problems.Add(CalendarVRChatChecks.NoDescription);

        var zone = CalendarRepeat.FindZone(body.TimeZone);
        if (zone is null)
            problems.Add("That time zone is not known.");

        var startLocal = ParseLocal(body.StartsAt);
        if (startLocal is null)
            problems.Add("The start is not a date and time.");

        var endLocal = ParseLocal(body.EndsAt);
        if (endLocal is null)
            problems.Add("The end is not a date and time.");

        DateTimeOffset starts = default;
        DateTimeOffset ends = default;

        if (zone is not null && startLocal is { } startAt && endLocal is { } endAt)
        {
            starts = zone.AtLeniently(startAt).ToInstant().ToDateTimeOffset();
            ends = zone.AtLeniently(endAt).ToInstant().ToDateTimeOffset();

            if (ends <= starts)
                problems.Add("The end must be after the start.");
            else if (ends - starts > MaxLength)
                problems.Add("An event can last at most 7 days.");
        }

        var repeat = string.IsNullOrWhiteSpace(body.Repeat) ? CalendarRepeats.None : body.Repeat.Trim();
        if (!CalendarRepeats.All.Contains(repeat))
            problems.Add("Repeat must be none, daily, weekly or monthly.");

        var days = (body.RepeatDays ?? []).Select(d => d.Trim().ToUpperInvariant()).Distinct().ToList();
        if (days.Any(d => !CalendarRepeat.IsDayName(d)))
            problems.Add("Repeat days must be MO, TU, WE, TH, FR, SA or SU.");

        DateOnly? until = null;
        if (!string.IsNullOrWhiteSpace(body.RepeatUntil))
        {
            if (!DateOnly.TryParseExact(body.RepeatUntil.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                problems.Add("The last date is not a date.");
            else if (startLocal is { } firstDay && parsed < DateOnly.FromDateTime(firstDay.ToDateTimeUnspecified()))
                problems.Add("The last date is before the start.");
            else
                until = parsed;
        }

        // Only a repeating event has them; a one-off ignores whatever the form still held.
        var every = repeat == CalendarRepeats.None ? 1 : body.RepeatEvery ?? 1;
        if (every is < 1 or > CalendarRepeats.MaxEvery)
            problems.Add($"Repeat every must be between 1 and {CalendarRepeats.MaxEvery}.");

        var times = repeat == CalendarRepeats.None ? null : body.RepeatTimes;
        if (times is < 1 or > CalendarRepeats.MaxTimes)
            problems.Add($"The number of times must be between 1 and {CalendarRepeats.MaxTimes}.");

        // One end or the other, as iCalendar's UNTIL and COUNT and VRChat's own end are.
        if (until is not null && times is not null)
            problems.Add("Pick a last date or a number of times, not both.");

        var access = body.AccessType?.Trim() ?? "members";
        if (!AccessTypes.Contains(access))
            problems.Add("Who can join must be members, plus or public.");

        var region = body.Region?.Trim() ?? "us";
        if (!Regions.Contains(region))
            problems.Add("The region must be us, use, eu or jp.");

        var visibility = body.Visibility?.Trim() ?? "group";
        if (!Visibilities.Contains(visibility))
            problems.Add("Visibility must be group or public.");

        var category = string.IsNullOrWhiteSpace(body.Category) ? "hangout" : body.Category.Trim();
        if (!CalendarVRChatRequests.Categories.Contains(category))
            problems.Add("That is not one of VRChat's categories.");

        var platforms = (body.Platforms ?? []).Select(p => p.Trim()).Distinct().ToList();
        if (platforms.Any(p => !CalendarVRChatRequests.Platforms.Contains(p)))
            problems.Add("That is not one of VRChat's platforms.");

        var languageCodes = CalendarLanguages.Normalize(body.Languages);

        if (List(languageCodes, "languages") is { } languageProblem)
            problems.Add(languageProblem);

        foreach (var unknown in languageCodes.Where(l => !CalendarLanguages.IsCode(l)))
            problems.Add($"{unknown} is not one of VRChat's languages.");

        if (List(body.Tags, "tags") is { } tagProblem)
            problems.Add(tagProblem);

        var imageUrl = string.IsNullOrWhiteSpace(body.ImageUrl) ? null : body.ImageUrl.Trim();
        if (imageUrl is not null)
        {
            if (imageUrl.Length > 2048
                || !Uri.TryCreate(imageUrl, UriKind.Absolute, out var picture)
                || picture.Scheme != Uri.UriSchemeHttps)
            {
                problems.Add("The picture link must start with https://.");
            }
            else if (PublicAddresses.IsBlockedHost(picture.Host))
            {
                problems.Add("The picture link points at a private address.");
            }
        }

        // Whatever was pasted, a link from VRChat's site or the id itself, the id inside it is what
        // is kept (§15.1). An id the event already holds is kept as it is, so an id VRChat issued in
        // some older form never stops an edit (foundation §3.1.1).
        //
        // Refused only while the event goes to VRChat: the box is hidden otherwise, and a problem in
        // a box nobody can see could not be fixed (§17.2). Off, what was typed is kept as it is, as
        // before, and judged once VRChat is turned on. On, the save refuses exactly what sending
        // would: text with no file id in it, and, for an id the event already holds, what
        // CalendarVRChatChecks.PictureIdProblem refuses before VRChat is asked -- so nothing a save
        // lets through is then refused by the publisher's own check.
        var typedPicture = string.IsNullOrWhiteSpace(body.VRChatImageId) ? null : body.VRChatImageId.Trim();
        var foundPicture = typedPicture is null || typedPicture == target.VRChatImageId
            ? typedPicture
            : Core.Files.VRChatFileIds.Find(typedPicture);

        if (body.PublishToVRChat && typedPicture is not null)
        {
            if (foundPicture is null)
                problems.Add(Core.Files.VRChatFileIds.NotFound);
            else if (CalendarVRChatChecks.PictureIdProblem(foundPicture) is { } pictureIdProblem)
                problems.Add(pictureIdProblem);
        }

        var vrchatImageId = foundPicture ?? typedPicture;

        var worldId = string.IsNullOrWhiteSpace(body.WorldId) ? null : body.WorldId.Trim();
        var channelId = string.IsNullOrWhiteSpace(body.ChannelId) ? null : body.ChannelId.Trim();

        if (body.AutoOpen && worldId is null && body.WorldListId is null && !preview)
            problems.Add("Pick a world to open the instance in.");

        if (body.PostColour is < 0 or > CalendarEvent.MaxPostColour)
            problems.Add("The post's colour is not a colour.");

        var openBefore = body.OpenMinutesBefore ?? 10;
        if (openBefore is < 0 or > MaxOpenMinutesBefore)
            problems.Add($"The instance can open between 0 and {MaxOpenMinutesBefore} minutes early.");

        // The post goes in the channel post's channel; without one there is nowhere to say it.
        if (body.AnnounceFirstJoinInDiscord && (!body.PostToChannel || channelId is null) && !preview)
            problems.Add("Posting when the first person joins needs a channel post.");

        var staff = (body.InviteStaffUserIds ?? []).Distinct().ToList();
        if (staff.Count > MaxInviteStaff)
            problems.Add($"At most {MaxInviteStaff} staff.");

        if (problems.Count > 0)
            return problems;

        target.Title = title;
        target.Description = description;
        target.VRChatTitle = vrchatTitle;
        target.VRChatDescription = vrchatDescription;
        target.DiscordTitle = discordTitle;
        target.DiscordDescription = discordDescription;
        target.GoogleTitle = googleTitle;
        target.GoogleDescription = googleDescription;
        target.BlueskyTitle = blueskyTitle;
        target.BlueskyDescription = blueskyDescription;
        target.StartsAt = starts;
        target.EndsAt = ends;
        target.TimeZone = zone!.Id;
        target.Repeat = repeat;
        target.RepeatEvery = every;
        target.RepeatUntil = repeat == CalendarRepeats.None ? null : until;
        target.RepeatTimes = times;

        // A world picked from a list stays the current date's world through an edit; another list
        // means a new pick (world lists design §5), made once the event is saved.
        if (body.WorldListId is { } listId)
        {
            if (target.WorldListId != listId)
            {
                target.WorldId = null;
                target.WorldPickedFor = null;
            }

            target.WorldListId = listId;
        }
        else
        {
            target.WorldListId = null;
            target.WorldPickedFor = null;
            target.WorldId = worldId;
        }

        target.AccessType = access;
        target.Region = region;
        target.ImageUrl = imageUrl;
        target.VRChatImageId = vrchatImageId;
        target.CoverPictureId = body.CoverPictureId;
        if (body.BlueskyPictures is { } blueskyPictures)
            target.BlueskyPictures = [.. blueskyPictures.Select(p => new BlueskyPostPicture(p.PictureId, (p.Alt ?? string.Empty).Trim()))];

        // A video leaves no pictures beside it.
        target.BlueskyVideo = VideoAfter(body, target);
        if (target.BlueskyVideo is not null)
            target.BlueskyPictures = [];

        // A GIF leaves no pictures and no video beside it.
        target.BlueskyGif = GifAfter(body, target);
        if (target.BlueskyGif is not null)
            target.BlueskyPictures = [];

        if (body.BlueskyWhoCanReply is not null)
            target.BlueskyWhoCanReply = BlueskyPostGates.Normalize(body.BlueskyWhoCanReply);

        target.BlueskyQuotesOff = body.BlueskyQuotesOff ?? target.BlueskyQuotesOff;

        if (body.BlueskyLanguages is not null)
            target.BlueskyLanguages = BlueskyLanguages.Clean(body.BlueskyLanguages);

        target.Category = category;
        target.Languages = languageCodes;
        target.Platforms = platforms;
        target.Tags = Clean(body.Tags);
        target.Visibility = visibility;
        target.NotifyMembers = body.NotifyMembers;
        target.Featured = body.Featured ?? target.Featured;
        target.PublishToVRChat = body.PublishToVRChat;
        target.PublishToDiscord = body.PublishToDiscord;
        target.PublishToGoogle = body.PublishToGoogle ?? target.PublishToGoogle;
        target.PublishToTwitch = body.PublishToTwitch ?? target.PublishToTwitch;
        target.GoogleColour = googleColour;
        target.GoogleShowAs = googleShowAs;
        target.PublishToBluesky = body.PublishToBluesky ?? target.PublishToBluesky;
        target.BlueskyPostBeforeMinutes = blueskyBefore;
        target.BlueskyAnnounce = body.BlueskyAnnounce ?? target.BlueskyAnnounce;
        target.PostToChannel = body.PostToChannel;
        target.ChannelId = channelId;
        target.MentionRoleId = string.IsNullOrWhiteSpace(body.MentionRoleId) ? null : body.MentionRoleId.Trim();
        target.PostColour = body.PostColour;
        target.AutoOpen = body.AutoOpen;
        target.OpenMinutesBefore = openBefore;
        target.InviteHostUserId = body.InviteHostUserId;
        target.InviteStaffUserIds = staff;
        target.InviteListId = body.InviteListId;
        target.AnnounceFirstJoinInDiscord = body.AnnounceFirstJoinInDiscord;
        target.AnnounceFirstJoinInVRChat = body.AnnounceFirstJoinInVRChat;
        // The reply goes under the date's Bluesky post, so it is kept only while the event goes to Bluesky.
        target.AnnounceFirstJoinOnBluesky = body.AnnounceFirstJoinOnBluesky && target.PublishToBluesky;

        // The start's own day is always one of a weekly event's days, so every place agrees on the
        // first occurrence.
        if (repeat == CalendarRepeats.Weekly)
        {
            var first = CalendarRepeat.DayName(startLocal!.Value.DayOfWeek);
            if (!days.Contains(first))
                days.Add(first);

            target.RepeatDays = [.. CalendarRepeats.Days.Where(days.Contains)];
        }
        else
        {
            target.RepeatDays = [];
        }

        return problems;
    }

    /// <summary>
    /// A site's own title or description: the trimmed text, null when it is blank (the site says the
    /// shared words), <paramref name="kept"/> when none was sent. Too long is a problem.
    /// </summary>
    private static string LinkInTitle(string what) => $"The {what} can't hold a link. Put links in the description.";

    private static string? OwnText(string? sent, string? kept, string what, int max, List<string> problems)
    {
        if (sent is null)
            return kept;

        var text = sent.Trim();

        if (text.Length > max)
            problems.Add($"The {what} is longer than {max} characters.");

        return text.Length == 0 ? null : text;
    }

    private static string? List(IReadOnlyList<string>? values, string what)
    {
        var cleaned = Clean(values);

        if (cleaned.Count > MaxListItems)
            return $"At most {MaxListItems} {what}.";

        return cleaned.Any(v => v.Length > MaxListItemLength)
            ? $"Each of the {what} can be at most {MaxListItemLength} characters."
            : null;
    }

    private static List<string> Clean(IReadOnlyList<string>? values) =>
        [.. (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)];

    private static LocalDateTime? ParseLocal(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var trimmed = text.Trim();
        var result = LocalPattern.Parse(trimmed);
        if (!result.Success)
            result = LocalPatternSeconds.Parse(trimmed);

        return result.Success ? result.Value : null;
    }

    private static JsonObject Describe(CalendarEvent e) => CalendarEventFields.Of(e);

    internal static async Task<List<CalendarEventView>> ViewsAsync(
        ModbotContext db, IReadOnlyList<CalendarEvent> events, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var ids = events.Select(e => e.Id).ToList();
        var worldIds = events.Where(e => e.WorldId != null).Select(e => e.WorldId!).Distinct().ToList();

        var places = await db.CalendarEventPlaces.AsNoTracking()
            .Where(p => ids.Contains(p.EventId))
            .ToListAsync(ct);

        var blueskyEvents = events.Where(e => e.PublishToBluesky && e.DeletedAt is null).ToList();

        // Read only when a place was refused for a missing VRChat group permission, for the group id
        // and the account's roles that refusal names, or when an event has Bluesky on.
        var settings = places.Any(p => p.MissingGroupPermission != null) || blueskyEvents.Count > 0
            ? await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct)
            : null;

        // The Bluesky posts of the dates the events are dealing with (the reminder and the announcement, the
        // announcement also when it was not sent for being too close to the start) and the posts made for
        // cancelled dates: the event's Bluesky lines are read from them.
        var blueskyIds = blueskyEvents.Select(e => e.Id).ToList();
        var blueskyDates = blueskyEvents.Where(e => e.OccurrenceStartsAt != null).Select(e => e.OccurrenceStartsAt!.Value).Distinct().ToList();
        var blueskyPosts = blueskyIds.Count == 0
            ? []
            : await db.Posts.AsNoTracking()
                .Include(p => p.Destinations)
                .Where(p => p.EventId != null && blueskyIds.Contains(p.EventId.Value)
                    && p.DateStartsAt != null
                    && ((p.Kind == PostKinds.EventDate && p.Status != PostStatuses.Cancelled && blueskyDates.Contains(p.DateStartsAt.Value))
                        || (p.Kind == PostKinds.Announced && blueskyDates.Contains(p.DateStartsAt.Value)
                            && (p.Status != PostStatuses.Cancelled
                                || p.Destinations.Any(d => d.Error == CalendarBlueskyPlanner.TooCloseError)))
                        || (p.Kind == PostKinds.Cancelled && p.Status != PostStatuses.Cancelled && p.DateStartsAt >= from)))
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync(ct);

        var openings = await db.CalendarOpenings.AsNoTracking()
            .Where(o => ids.Contains(o.EventId))
            .ToListAsync(ct);

        var instanceIds = openings.Where(o => o.InstanceId != null).Select(o => o.InstanceId!.Value).ToList();
        var closedInstances = await db.VRChatInstances.AsNoTracking()
            .Where(i => instanceIds.Contains(i.Id) && i.ClosedAt != null)
            .Select(i => i.Id)
            .ToListAsync(ct);

        var worlds = await db.VRChatWorlds.AsNoTracking()
            .Where(w => worldIds.Contains(w.WorldId))
            .ToDictionaryAsync(w => w.WorldId, StringComparer.Ordinal, ct);

        // The Twitch streams linked to these events, newest first, with the channel's address.
        var twitchStreams = await db.TwitchStreams.AsNoTracking()
            .Where(s => s.EventId != null && ids.Contains(s.EventId.Value))
            .OrderByDescending(s => s.StartedAt)
            .ToListAsync(ct);

        var twitchLink = twitchStreams.Count == 0
            ? null
            : (await db.Settings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.TwitchChannelLogin).FirstOrDefaultAsync(ct)) is { Length: > 0 } login
                ? Modbot.Core.Twitch.TwitchRules.ChannelLink(login)
                : null;

        var listIds = events.Where(e => e.WorldListId != null).Select(e => e.WorldListId!.Value).Distinct().ToList();
        var listNames = listIds.Count == 0
            ? []
            : await db.WorldLists.AsNoTracking()
                .Where(l => listIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, l => l.Name, ct);

        var filledLists = listIds.Count == 0
            ? []
            : await WorldListContents.FilledAsync(db, listIds, ct);
        var inviteListIds = events.Where(e => e.InviteListId != null).Select(e => e.InviteListId!.Value).Distinct().ToList();
        var inviteListNames = inviteListIds.Count == 0
            ? []
            : await db.SavedLists.AsNoTracking()
                .Where(l => inviteListIds.Contains(l.Id) && l.DeletedAt == null)
                .ToDictionaryAsync(l => l.Id, l => l.Name, ct);

        // Only the states, counted per time: who was invited is the audit log's to show.
        var inviteStates = await db.CalendarInvites.AsNoTracking()
            .Where(i => ids.Contains(i.EventId))
            .Select(i => new { i.EventId, i.OccurrenceStartsAt, i.State })
            .ToListAsync(ct);

        return [.. events.Select(e =>
        {
            var zone = CalendarRepeat.ZoneOf(e);
            var world = e.WorldId is { } w && worlds.TryGetValue(w, out var found) ? found : null;
            var length = e.EndsAt - e.StartsAt;

            var opening = e.OccurrenceStartsAt is { } current
                ? openings.FirstOrDefault(o => o.EventId == e.Id && o.OccurrenceStartsAt == current)
                : null;

            var closed = opening?.InstanceId is { } instance && closedInstances.Contains(instance);

            CalendarInvitesView? invites = null;
            if (opening?.InvitesQueuedAt is not null)
            {
                var counts = CalendarInviteCounts.From(inviteStates
                    .Where(i => i.EventId == e.Id && i.OccurrenceStartsAt == opening.OccurrenceStartsAt)
                    .Select(i => i.State));

                invites = new CalendarInvitesView(
                    counts.Total, counts.Invited, counts.VRChat, counts.Discord, counts.CouldNotReach,
                    counts.NoWay, counts.Waiting, counts.Stopped, counts.Skipped, counts.NotAsked);
            }

            var occurrences = e.State == CalendarEventStates.Cancelled
                ? []
                : CalendarRepeat.Between(e, from, to).Take(100).Select(o => OccurrenceView(e, o)).ToList();

            var cancelledDates = e.State == CalendarEventStates.Cancelled
                ? []
                : CalendarRepeat.CancelledBetween(e, from, to).Take(100).Select(o => OccurrenceView(e, o)).ToList();

            // The date the event is dealing with keeps its own end when it was moved on its own.
            var currentDate = e.OccurrenceStartsAt is not null ? CalendarRepeat.Current(e) : (CalendarOccurrence?)null;

            var eventPosts = blueskyPosts.Where(p => p.EventId == e.Id).ToList();

            Post? NextDate(string kind) => eventPosts.FirstOrDefault(p => p.Kind == kind && p.DateStartsAt == e.OccurrenceStartsAt);

            var blueskyLines = new[]
            {
                CalendarBlueskyPlace.Announcement(e, NextDate(PostKinds.Announced)),
                CalendarBlueskyPlace.For(e, NextDate(PostKinds.EventDate), CalendarReadiness.Bluesky(settings)),
                CalendarBlueskyPlace.Cancelled(
                    e, eventPosts.Where(p => p.Kind == PostKinds.Cancelled).OrderBy(p => p.DateStartsAt).FirstOrDefault()),
            };

            return new CalendarEventView(
                e.Id,
                e.Title,
                e.Description,
                e.StartsAt,
                e.EndsAt,
                LocalText(e.StartsAt, zone),
                LocalText(e.EndsAt, zone),
                e.TimeZone,
                e.Repeat,
                e.RepeatDays,
                e.RepeatUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                e.WorldId,
                world?.Name,
                world?.ThumbnailImageUrl,
                world?.ImageUrl,
                Places.InstanceRows.PlatformsOf(world?.Platforms),
                e.AccessType,
                e.Region,
                e.ImageUrl,
                e.VRChatImageId,
                e.Category,
                e.Languages,
                e.Platforms,
                e.Tags,
                e.Visibility,
                e.NotifyMembers,
                e.PublishToVRChat,
                e.PublishToDiscord,
                e.PostToChannel,
                e.ChannelId,
                e.AutoOpen,
                e.OpenMinutesBefore,
                e.State,
                e.OccurrenceStartsAt,
                currentDate?.EndsAt ?? e.OccurrenceStartsAt + length,
                e.Version,
                e.CreatedAt,
                e.UpdatedAt,
                e.MadeOnVRChat,
                [.. places
                    .Where(p => p.EventId == e.Id)
                    .Select(p =>
                    {
                        // Found before sending: nothing of VRChat's own to quote.
                        var problems = p.State == CalendarPlaceStates.Failed ? p.Problems : null;

                        return new CalendarPlaceView(
                            p.Place,
                            p.State,
                            p.Error,
                            p.ErrorAt,
                            p.UpdatedAt,
                            p.MissingGroupPermission is { } permission && settings?.ManagedGroupId is { Length: > 0 } groupId
                                ? new MissingGroupPermission(permission, groupId, VRChatGroupPermissions.RoleNames(settings), problems is null ? p.Error : null)
                                : null,
                            p.State == CalendarPlaceStates.Failed,
                            problems,
                            p.Place == CalendarPlaces.Google && p.State == CalendarPlaceStates.Published ? p.GoogleLink : null,
                            p.Place == CalendarPlaces.Google
                                ? p.GoogleNote
                                : p.Place == CalendarPlaces.VRChat && p.State == CalendarPlaceStates.Published ? p.Error : null);
                    })
                    .Concat(blueskyLines.OfType<CalendarPlaceView>())
                    .OrderBy(p => p.Place, StringComparer.Ordinal)],
                opening is null
                    ? null
                    : new CalendarOpeningView(
                        opening.OccurrenceStartsAt,
                        opening.AttemptedAt,
                        opening.InstanceId,
                        closed ? null : InstanceJoinLink.For(opening.Location),
                        closed,
                        opening.Error,
                        opening.FirstJoinDiscordPostError,
                        opening.FirstJoinVRChatPostError,
                        opening.Checking,
                        opening.Location is not null,
                        opening.FirstJoinBlueskyPostError),
                occurrences,
                e.CancelledAt,
                e.WorldListId,
                e.WorldListId is { } list ? listNames.GetValueOrDefault(list) : null,
                e.WorldListId is { } emptyCheck && !filledLists.Contains(emptyCheck),
                cancelledDates,
                e.InviteHostUserId,
                e.InviteStaffUserIds,
                e.InviteListId,
                e.InviteListId is { } listId && inviteListNames.TryGetValue(listId, out var listName) ? listName : null,
                e.AnnounceFirstJoinInDiscord,
                invites,
                e.AnnounceFirstJoinInVRChat,
                e.MentionRoleId,
                CalendarRepeat.EveryOf(e),
                e.RepeatTimes,
                e.Featured,
                e.CoverPictureId,
                e.PublishToGoogle,
                e.VRChatRoleIds is { Count: > 0 } roles ? roles : null,
                [.. twitchStreams
                    .Where(s => s.EventId == e.Id)
                    .Select(s => new CalendarTwitchStreamView(s.Id, s.StartedAt, s.EndedAt, s.Title, twitchLink))],
                e.VRChatTitle,
                e.VRChatDescription,
                e.DiscordTitle,
                e.DiscordDescription,
                e.GoogleTitle,
                e.GoogleDescription,
                [.. e.Categories.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(c => new CalendarCategoryView(c.Id, c.Name))],
                e.PublishToBluesky,
                e.BlueskyPostBeforeMinutes,
                e.BlueskyTitle,
                e.BlueskyDescription,
                e.AnnounceFirstJoinOnBluesky,
                e.PostColour,
                e.BlueskyPictures is { } blueskyPictures
                    ? [.. blueskyPictures.Select(p => new CalendarBlueskyPicture(p.PictureId, p.Alt))]
                    : null,
                BlueskyPostGates.Normalize(e.BlueskyWhoCanReply) ?? [BlueskyPostGates.Anyone],
                e.BlueskyQuotesOff,
                BlueskyLanguages.Clean(e.BlueskyLanguages) ?? [],
                e.BlueskyVideo is { } blueskyVideo
                    ? new CalendarBlueskyVideoChoice(blueskyVideo.VideoId, blueskyVideo.Url, blueskyVideo.Alt)
                    : null,
                e.BlueskyGif is { } blueskyGif
                    ? new CalendarBlueskyGifChoice(blueskyGif.Url, blueskyGif.Alt)
                    : null,
                CalendarGoogleColours.ColourOf(e.GoogleColour),
                e.GoogleShowAs,
                e.PublishToTwitch,
                e.BlueskyAnnounce);
        })];
    }

    // The date's values are filled in when it keeps some of its own, or when withValues asks for them.
    private static CalendarOccurrenceView OccurrenceView(CalendarEvent e, CalendarOccurrence o, bool withValues = false) => new(
        o.StartsAt,
        o.EndsAt,
        o.PlannedStartsAt,
        o.Change?.Title,
        o.Change?.Description,
        CalendarVRChatRequests.IsNote(o.Change?.VRChatError) ? null : o.Change?.VRChatError,
        o.Change?.GoogleError,
        withValues || (o.Change is { } change && CalendarDateValues.HasOwn(change))
            ? CalendarDateValuesRequest.Of(e, CalendarDateValues.EventOn(e, o))
            : null,
        CalendarVRChatRequests.IsNote(o.Change?.VRChatError) ? o.Change?.VRChatError : null);

    internal static string LocalText(DateTimeOffset at, DateTimeZone zone) =>
        LocalPattern.Format(Instant.FromDateTimeOffset(at).InZone(zone).LocalDateTime);
}
