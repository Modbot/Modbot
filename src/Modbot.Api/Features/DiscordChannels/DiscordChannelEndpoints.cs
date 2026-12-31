using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Calendar;
using Modbot.Api.Features.Settings;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Time;

namespace Modbot.Api.Features.DiscordChannels;

/// <param name="Kind">One of "text", "announcement", "voice", "forum", "stage" or "category".</param>
/// <param name="ParentId">The category it goes under; not for a category.</param>
/// <param name="Topic">For a text, announcement or forum channel.</param>
/// <param name="Position">Where it sits among the channels beside it, counting from 0.</param>
public sealed record DiscordChannelCreateBody(string? Name, string? Kind, string? ParentId, string? Topic, int? Position);

/// <param name="Name">The new name, or null to keep it.</param>
/// <param name="ParentId">The category to move it into, or null to leave it where it is.</param>
/// <param name="RemoveFromCategory">Takes it out of its category. Not together with <c>parentId</c>.</param>
/// <param name="Topic">The new topic, or null to keep it. An empty text clears it.</param>
/// <param name="Position">Where it sits among the channels beside it, or null to leave it.</param>
public sealed record DiscordChannelChangeBody(string? Name, string? ParentId, bool RemoveFromCategory, string? Topic, int? Position);

/// <param name="Target">"role" or "member".</param>
/// <param name="Id">The role's or member's Discord id.</param>
/// <param name="Allow">Permission names this one is allowed, such as "view channel" and "send messages".</param>
/// <param name="Deny">Permission names this one is refused. A name is never in both lists.</param>
public sealed record DiscordOverwriteBody(string? Target, string? Id, IReadOnlyList<string>? Allow, IReadOnlyList<string>? Deny);

/// <summary>One role's or member's own settings on a channel.</summary>
public sealed record DiscordChannelOverwriteResult(string Target, string Id, IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

/// <summary>A channel or category as Discord holds it after the call.</summary>
public sealed record DiscordChannelResult(
    string Id,
    string Name,
    string Kind,
    string? ParentId,
    string? Topic,
    int Position,
    string Link,
    IReadOnlyList<DiscordChannelOverwriteResult> Permissions);

/// <summary>One scheduled event of the Discord server, read from Discord just now.</summary>
/// <param name="Status">"scheduled", "active", "completed" or "cancelled".</param>
/// <param name="PlaceKind">"channel", "location" or null.</param>
/// <param name="MadeBy">"modbot", "bot", "person" or "unknown"; a person is never named.</param>
/// <param name="Ours">Modbot's own bot made it.</param>
/// <param name="Kind">"stage", "voice" or "external" (a place in words); "none" if Discord gives none.</param>
/// <param name="Privacy">"public" or "private" (only the server's members can see it).</param>
/// <param name="CoverImageUrl">The cover picture's address, or null when it has none.</param>
/// <param name="InterestedCount">How many people marked themselves interested, or null when Discord does not say.</param>
/// <param name="Repeat">How it repeats, or null when it happens once.</param>
/// <param name="CalendarEventId">The Modbot calendar event it was sent for, or null.</param>
/// <param name="Matches">
/// For an event Modbot sent: whether Discord holds what Modbot's calendar says it sent. Null when
/// there is nothing to compare: not Modbot's, over, or the calendar no longer wants it there.
/// </param>
/// <param name="Differs">What differs, out of "name", "description", "start", "end" and "place".</param>
public sealed record DiscordEventResult(
    string Id,
    string Name,
    string? Description,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string Status,
    string? PlaceKind,
    string? ChannelId,
    string? Location,
    string MadeBy,
    string? BotName,
    bool Ours,
    string Link,
    string Kind,
    string Privacy,
    string? CoverImageUrl,
    int? InterestedCount,
    DiscordLiveRepeat? Repeat,
    Guid? CalendarEventId,
    bool? Matches,
    IReadOnlyList<string> Differs);

/// <summary>What Discord holds for one Modbot calendar event.</summary>
/// <param name="State">"found", "missing" (Modbot sent it and Discord has none) or "not sent".</param>
public sealed record DiscordEventCheckResponse(Guid CalendarEventId, string State, string Message, DiscordEventResult? Event);

/// <summary>
/// Making, changing and deleting channels and categories, setting who can use them, reading a
/// channel's messages from Discord, deleting one message, and listing and deleting the server's
/// scheduled events.
/// </summary>
/// <remarks>
/// <para>
/// Everything goes through the connected bot. Each write is recorded in the audit log, and the person's
/// name goes to Discord's own audit log with it. When the bot lacks a permission Discord answers 409
/// naming it, never 500.
/// </para>
/// <para>
/// Rate limits: the Discord library queues a request behind a limit and waits a 429 out; nothing here
/// retries one. Modbot sets no limit of its own for Discord: NOT MEASURED.
/// </para>
/// </remarks>
public static class DiscordChannelEndpoints
{
    public const int MostNameLength = 100;
    public const int MostTopicLength = 1024;
    public const int MostMessages = 100;
    public const int MostPermissions = 100;

    private static readonly string[] Kinds =
    [
        DiscordChannelTypes.Text,
        DiscordChannelTypes.Announcement,
        DiscordChannelTypes.Voice,
        DiscordChannelTypes.Forum,
        DiscordChannelTypes.Stage,
        DiscordChannelTypes.Category,
    ];

    public static IEndpointRouteBuilder MapDiscordChannels(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/discord")
            .WithTags("Discord")
            .RequireAuthorization();

        group.MapPost("/channels", async (
                HttpContext http,
                [FromBody] DiscordChannelCreateBody body,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var name = body.Name?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > MostNameLength || name.Any(char.IsControl))
                    return Problem($"A name is 1 to {MostNameLength} characters on one line.");

                var kind = body.Kind?.Trim().ToLowerInvariant();
                if (kind is null || !Kinds.Contains(kind))
                    return Problem($"The kind is one of: {string.Join(", ", Kinds)}.");

                var parent = Blank(body.ParentId);
                if (parent is not null && kind == DiscordChannelTypes.Category)
                    return Problem("A category cannot sit inside another.");

                if (body.Topic is not null && !HasTopic(kind))
                    return Problem($"A {kind} has no topic.");

                if (body.Topic is { Length: > MostTopicLength })
                    return Problem($"A topic is at most {MostTopicLength} characters.");

                if (body.Position is < 0)
                    return Problem("A position counts from 0.");

                var call = await discord.CreateAsync(
                    new DiscordChannelMake(name, kind, parent, Blank(body.Topic), body.Position),
                    Reason("made", http),
                    ct);

                if (!call.Done)
                    return Fail(call);

                await RecordAsync(http, db, "created", [], [Describe(call.Value!)], ct);

                return Results.Created($"/api/discord/channels/{call.Value!.Id}", Result(call.Value!));
            })
            .WithName("CreateDiscordChannel")
            .WithSummary("Make a channel or category")
            .WithDescription(
                "Make a channel or category in the Discord server through the bot. `kind` is text, "
                + "announcement, voice, forum, stage or category. `parentId` puts it under a category and "
                + "`position` places it among its neighbours. Needs Manage Discord channels, and Manage Channels "
                + "for the bot. Answers 201 with the new channel. 409 when the bot lacks a permission, "
                + "naming it; 503 when the bot is offline.")
            .Produces<DiscordChannelResult>(StatusCodes.Status201Created)
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        group.MapPatch("/channels/{id}", async (
                HttpContext http,
                string id,
                [FromBody] DiscordChannelChangeBody body,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var name = body.Name?.Trim();
                if (body.Name is not null && (string.IsNullOrEmpty(name) || name.Length > MostNameLength || name.Any(char.IsControl)))
                    return Problem($"A name is 1 to {MostNameLength} characters on one line.");

                var parent = Blank(body.ParentId);
                if (parent is not null && body.RemoveFromCategory)
                    return Problem("Give a category or take it out of its category, not both.");

                if (body.Topic is { Length: > MostTopicLength })
                    return Problem($"A topic is at most {MostTopicLength} characters.");

                if (body.Position is < 0)
                    return Problem("A position counts from 0.");

                if (name is null && parent is null && !body.RemoveFromCategory && body.Topic is null && body.Position is null)
                    return Problem("Give something to change.");

                var call = await discord.ChangeAsync(
                    id.Trim(),
                    new DiscordChannelChange(name, parent, body.RemoveFromCategory, body.Topic, body.Position),
                    Reason("changed", http),
                    ct);

                if (!call.Done)
                    return Fail(call);

                await RecordAsync(http, db, "changed", [], [Describe(call.Value!)], ct);
                return Results.Ok(Result(call.Value!));
            })
            .WithName("ChangeDiscordChannel")
            .WithSummary("Rename or move a channel, or change its topic")
            .WithDescription(
                "Change a channel or category through the bot. Only the fields given change: `name`, "
                + "`parentId` (the category to move into) or `removeFromCategory`, `topic` (an empty text clears "
                + "it) and `position`. Needs Manage Discord channels, and Manage Channels for the bot. 404 "
                + "when the channel is not in the server; 409 when the bot lacks a permission, naming it.")
            .Produces<DiscordChannelResult>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        group.MapDelete("/channels/{id}", async (
                HttpContext http,
                string id,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                var call = await discord.DeleteAsync(id.Trim(), Reason("deleted", http), ct);

                if (!call.Done)
                    return Fail(call);

                await RecordAsync(http, db, "deleted", [Describe(call.Value!)], [], ct);
                return Results.NoContent();
            })
            .WithName("DeleteDiscordChannel")
            .WithSummary("Delete a channel or an empty category")
            .WithDescription(
                "Delete a channel through the bot. A category must be empty first: while channels are still "
                + "under it the answer is 409, with the names of what is still in it in `contents`. "
                + "Needs Manage Discord channels, and Manage Channels for the bot.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        group.MapPut("/channels/{id}/permissions", async (
                HttpContext http,
                string id,
                [FromBody] List<DiscordOverwriteBody> body,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (body.Count > MostPermissions)
                    return Problem($"At most {MostPermissions} roles and members at a time.");

                var set = new List<DiscordOverwriteSet>();

                foreach (var entry in body)
                {
                    if (entry is null)
                        return Problem("An entry is empty.");

                    var target = entry.Target?.Trim().ToLowerInvariant();
                    if (target is not (DiscordOverwriteSet.Role or DiscordOverwriteSet.Member))
                        return Problem("A target is \"role\" or \"member\".");

                    var targetId = Blank(entry.Id);
                    if (targetId is null)
                        return Problem($"A {target} needs its id.");

                    if (set.Any(s => s.Target == target && s.Id == targetId))
                        return Problem($"The {target} {targetId} is listed twice.");

                    if (!TryBits(entry.Allow, out var allow, out var badAllow))
                        return Problem($"\"{badAllow}\" is not a permission name that works on a channel.");

                    if (!TryBits(entry.Deny, out var deny, out var badDeny))
                        return Problem($"\"{badDeny}\" is not a permission name that works on a channel.");

                    if ((allow & deny) != 0)
                    {
                        return Problem(
                            $"Permissions cannot be allowed and refused at once: {string.Join(", ", DiscordPermissionNames.Of(allow & deny))}.");
                    }

                    set.Add(new DiscordOverwriteSet(target, targetId, allow, deny));
                }

                var call = await discord.SetPermissionsAsync(id.Trim(), set, Reason("changed permissions", http), ct);

                if (!call.Done)
                {
                    // Every lookup that can fail cleanly comes before the first write, so a refusal or a
                    // failure may have come after some were already set, and Modbot cannot undo them.
                    if (call.Status is DiscordCallStatus.MissingPermission or DiscordCallStatus.Failed)
                    {
                        await RecordAsync(
                            http, db, "permissions set, partly applied", [], [$"channel {id.Trim()}, {set.Count} listed, may be only partly set"], ct);

                        return Fail(call with
                        {
                            Error = $"{call.Error} The permissions may be only partly applied: read the channel again, or send the same list again.",
                        });
                    }

                    return Fail(call);
                }

                await RecordAsync(http, db, "permissions set", [], [Describe(call.Value!) + $", {set.Count} set"], ct);
                return Results.Ok(Result(call.Value!));
            })
            .WithName("SetDiscordChannelPermissions")
            .WithSummary("Set who can see and use a channel")
            .WithDescription(
                "Replace the channel's own role and member settings with exactly the list given: each one "
                + "is set, and any other the channel had is removed, so an empty list clears them all. Each entry "
                + "has a `target` (\"role\" or \"member\"), the `id`, and the permission names it is allowed "
                + "(`allow`) and refused (`deny`), for example \"view channel\" or \"send messages\"; case, spaces and "
                + "underscores do not matter. A name is not in both lists, and a name Discord does not have "
                + "for channels is a 400. Discord is called once per entry, so a refusal partway may leave the "
                + "channel only partly changed: the answer then says so, an audit entry is still written, and "
                + "sending the same list again finishes it. A member who has left the server and still has settings "
                + "on the channel is not removed. Needs Manage Discord channels, and Manage Roles for the bot.")
            .Produces<DiscordChannelResult>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        group.MapGet("/channels/{id}/messages", async (
                string id,
                [FromServices] IDiscordLiveReads discord,
                CancellationToken ct,
                [FromQuery] int? limit = null,
                [FromQuery] string? before = null,
                [FromQuery] string? after = null) =>
            {
                var count = limit ?? 50;
                if (count is < 1 or > MostMessages)
                    return Problem($"The limit is 1 to {MostMessages}.");

                if (Blank(before) is not null && Blank(after) is not null)
                    return Problem("Give before or after, not both.");

                if (Blank(before) is { } badBefore && !ulong.TryParse(badBefore, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    return Problem("before is a message id, a number.");

                if (Blank(after) is { } badAfter && !ulong.TryParse(badAfter, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    return Problem("after is a message id, a number.");

                var call = await discord.ReadMessagesAsync(id.Trim(), count, Blank(before), Blank(after), ct);
                return call.Done ? Results.Ok(call.Value) : Fail(call);
            })
            .WithName("ListDiscordChannelMessages")
            .WithSummary("Read a channel's messages from Discord")
            .WithDescription(
                "The channel's messages read from Discord just now, newest first, with every part Discord gives: "
                + "author (a bot or a person, with name and id), text, kind, flags, pinned, who it replies to, "
                + "who it mentions, reactions, stickers, the thread started from it, attachments (with size, type "
                + "and measurements), embeds (with colour, footer, author, pictures and every field) and "
                + "components (rows of buttons and menus), when it was made and last edited, and its link. "
                + "Anything Discord has none of is null or empty. "
                + "`limit` is 1 to 100 (default 50); `before` and `after` are message ids to page from, not both; "
                + "one that is not a number is a 400. "
                + "`text` is empty for a message when the bot's Message Content intent is off. Needs "
                + "Read Discord messages, and View Channel and Read Message History for the bot in that channel.")
            .Produces<IReadOnlyList<DiscordLiveMessage>>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ReadDiscordMessages);

        group.MapGet("/channels/{id}/messages/{messageId}", async (
                string id,
                string messageId,
                [FromServices] IDiscordLiveReads discord,
                CancellationToken ct) =>
            {
                var call = await discord.ReadMessageAsync(id.Trim(), messageId.Trim(), ct);
                return call.Done ? Results.Ok(call.Value) : Fail(call);
            })
            .WithName("GetDiscordChannelMessage")
            .WithSummary("Read one message from Discord")
            .WithDescription(
                "One message of the channel read from Discord just now, in the same shape as the list. "
                + "Needs Read Discord messages, and View Channel and Read Message History for the bot in that channel.")
            .Produces<DiscordLiveMessage>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ReadDiscordMessages);

        group.MapGet("/events", async (
                [FromServices] ModbotContext db,
                [FromServices] IDiscordLiveReads discord,
                [FromServices] ICalendarDiscordPreview? preview,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var call = await discord.ReadEventsAsync(ct);
                if (!call.Done)
                    return Fail(call);

                var live = call.Value!;
                var ids = live.Select(e => e.Id).ToList();

                var places = await db.CalendarEventPlaces.AsNoTracking()
                    .Where(p => p.Place == CalendarPlaces.DiscordEvent && p.ExternalId != null && ids.Contains(p.ExternalId))
                    .Select(p => new { p.EventId, p.ExternalId })
                    .ToListAsync(ct);

                var eventIds = places.Select(p => p.EventId).Distinct().ToList();
                var existing = await db.CalendarEvents.AsNoTracking()
                    .Where(e => eventIds.Contains(e.Id) && e.DeletedAt == null)
                    .Select(e => e.Id)
                    .ToListAsync(ct);

                var linked = places
                    .Where(p => existing.Contains(p.EventId))
                    .GroupBy(p => p.ExternalId!)
                    .ToDictionary(g => g.Key, g => g.First().EventId);

                var now = clock.UtcNow;
                var result = new List<DiscordEventResult>();

                foreach (var e in live)
                {
                    result.Add(linked.TryGetValue(e.Id, out var calendarId)
                        ? await DiscordEventCheck.ViewAsync(db, preview, now, e, calendarId, ct)
                        : DiscordEventCheck.View(e, null, null, []));
                }

                return Results.Ok(result);
            })
            .WithName("ListDiscordEvents")
            .WithSummary("List the server's scheduled events from Discord")
            .WithDescription(
                "Every scheduled event of the Discord server, whoever made it, read from Discord just now, with every part Discord gives: "
                + "name, description, start, end, status, kind, privacy, place (a channel or a location), cover picture, "
                + "how many are interested, how it repeats, who made it "
                + "(`madeBy`, never naming a person), whether Modbot's own bot did (`ours`) and its link. "
                + "`calendarEventId` is the Modbot calendar event an event was sent for, or null. For one "
                + "Modbot sent, `matches` says whether Discord holds what the calendar says it sent, and "
                + "`differs` lists which of name, description, start, end and place do not. An event that is "
                + "over or cancelled is not compared, and a start already past is not compared, since "
                + "Discord refuses one. Needs See calendar.")
            .Produces<IReadOnlyList<DiscordEventResult>>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ViewCalendar);

        group.MapGet("/events/{id}", async (
                [FromServices] ModbotContext db,
                string id,
                [FromServices] IDiscordLiveReads discord,
                [FromServices] ICalendarDiscordPreview? preview,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var call = await discord.ReadEventAsync(id.Trim(), ct);
                if (!call.Done)
                    return Fail(call);

                var e = call.Value!;
                var calendarId = await CalendarEventOfAsync(db, e.Id, ct);

                return Results.Ok(calendarId is { } linked
                    ? await DiscordEventCheck.ViewAsync(db, preview, clock.UtcNow, e, linked, ct)
                    : DiscordEventCheck.View(e, null, null, []));
            })
            .WithName("GetDiscordEvent")
            .WithSummary("Read one scheduled event from Discord")
            .WithDescription("One scheduled event of the server read from Discord just now, in the same shape as the list.")
            .Produces<DiscordEventResult>()
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ViewCalendar);

        group.MapDelete("/channels/{id}/messages/{messageId}", async (
                HttpContext http,
                string id,
                string messageId,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                var call = await discord.DeleteMessageAsync(id.Trim(), messageId.Trim(), Reason("deleted a message", http), ct);

                if (!call.Done)
                    return Fail(call);

                await RecordAsync(http, db, "message deleted", [Describe(call.Value!)], [], ct);
                return Results.NoContent();
            })
            .WithName("DeleteDiscordChannelMessage")
            .WithSummary("Delete one message")
            .WithDescription(
                "Delete one message of the channel through the bot, whoever wrote it. The audit log keeps the "
                + "channel, the message id and the first 100 characters of its text (or its first embed's title). "
                + "A message that is not there is a 404; a bot without Manage Messages in that channel is a 409 "
                + "that names it; a bot that is offline is a 503. Needs Manage Discord channels.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        group.MapDelete("/events/{id}", async (
                HttpContext http,
                string id,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordChannelActions discord,
                CancellationToken ct) =>
            {
                var call = await discord.DeleteEventAsync(id.Trim(), Reason("deleted an event", http), ct);

                if (!call.Done)
                    return Fail(call);

                await RecordAsync(http, db, "event deleted", [Describe(call.Value!)], [], ct);
                return Results.NoContent();
            })
            .WithName("DeleteDiscordEvent")
            .WithSummary("Delete one scheduled event")
            .WithDescription(
                "Delete one scheduled event of the Discord server through the bot, whoever made it. "
                + "The audit log keeps its name and id. An event that is not there is a 404; a bot without "
                + "Manage Events in the server is a 409 that names it; a bot that is offline is a 503. "
                + "Needs Manage Discord channels.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesDiscordFailures()
            .RequiresFlag(ModbotPermissions.ManageDiscordChannels);

        app.MapGet("/api/calendar/events/{id:guid}/discord-check", async (
                Guid id,
                [FromServices] ModbotContext db,
                [FromServices] IDiscordLiveReads discord,
                [FromServices] ICalendarDiscordPreview? preview,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                if (!await db.CalendarEvents.AsNoTracking().AnyAsync(e => e.Id == id && e.DeletedAt == null, ct))
                    return Results.NotFound(new { error = "No such event." });

                var place = await db.CalendarEventPlaces.AsNoTracking()
                    .Where(p => p.EventId == id && p.Place == CalendarPlaces.DiscordEvent && p.ExternalId != null)
                    .Select(p => p.ExternalId)
                    .FirstOrDefaultAsync(ct);

                if (place is null)
                    return Results.Ok(new DiscordEventCheckResponse(id, "not sent", "Modbot has not sent this event to Discord.", null));

                var call = await discord.ReadEventAsync(place, ct);

                if (call.Status == DiscordCallStatus.NotFound)
                    return Results.Ok(new DiscordEventCheckResponse(id, "missing", "Missing on Discord: Modbot sent this event but Discord has none.", null));

                if (!call.Done)
                    return Fail(call);

                var view = await DiscordEventCheck.ViewAsync(db, preview, clock.UtcNow, call.Value!, id, ct);

                var message = view.Matches switch
                {
                    true => "Discord holds what the calendar says.",
                    false => "Discord differs from the calendar in: " + string.Join(", ", view.Differs) + ".",
                    null => "Found on Discord; nothing to compare.",
                };

                return Results.Ok(new DiscordEventCheckResponse(id, "found", message, view));
            })
            .WithName("CheckCalendarEventOnDiscord")
            .WithSummary("Check one calendar event against Discord")
            .WithDescription(
                "Look for the Discord scheduled event Modbot sent for this calendar event, live from Discord. "
                + "`state` is \"found\" with the event and the fields that differ from what the calendar says it "
                + "sent (name, description, start, end, place), \"missing\" when Modbot sent it and Discord has "
                + "none, or \"not sent\" when Modbot has not sent it. Needs See calendar.")
            .WithTags("Calendar")
            .Produces<DiscordEventCheckResponse>()
            .Produces(StatusCodes.Status404NotFound)
            .ProducesDiscordFailures()
            .RequireAuthorization()
            .RequiresFlag(ModbotPermissions.ViewCalendar);

        return app;
    }

    private static RouteHandlerBuilder ProducesDiscordFailures(this RouteHandlerBuilder builder)
        => builder
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status502BadGateway)
            .Produces(StatusCodes.Status503ServiceUnavailable);

    private static async Task<Guid?> CalendarEventOfAsync(ModbotContext db, string discordEventId, CancellationToken ct)
    {
        var calendarId = await db.CalendarEventPlaces.AsNoTracking()
            .Where(p => p.Place == CalendarPlaces.DiscordEvent && p.ExternalId == discordEventId)
            .Select(p => (Guid?)p.EventId)
            .FirstOrDefaultAsync(ct);

        return calendarId is { } id && await db.CalendarEvents.AsNoTracking().AnyAsync(e => e.Id == id && e.DeletedAt == null, ct)
            ? id
            : null;
    }

    private static IResult Problem(string error) => Results.BadRequest(new { error });

    /// <summary>The status each way a call to Discord can end.</summary>
    private static IResult Fail<T>(DiscordCall<T> call) => call.Status switch
    {
        DiscordCallStatus.BotOffline => Results.Json(new { error = call.Error }, statusCode: StatusCodes.Status503ServiceUnavailable),
        DiscordCallStatus.NoServer => Results.Json(new { error = call.Error }, statusCode: StatusCodes.Status409Conflict),
        DiscordCallStatus.NotFound => Results.NotFound(new { error = call.Error }),
        DiscordCallStatus.MissingPermission => Results.Json(new { error = call.Error }, statusCode: StatusCodes.Status409Conflict),
        DiscordCallStatus.NotEmpty => Results.Json(new { error = call.Error, contents = call.Contents ?? [] }, statusCode: StatusCodes.Status409Conflict),
        DiscordCallStatus.Invalid => Results.BadRequest(new { error = call.Error }),
        _ => Results.Json(new { error = call.Error }, statusCode: StatusCodes.Status502BadGateway),
    };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool HasTopic(string kind)
        => kind is DiscordChannelTypes.Text or DiscordChannelTypes.Announcement or DiscordChannelTypes.Forum;

    /// <summary>What Discord's own audit log shows: what was done and who asked, in Modbot.</summary>
    private static string Reason(string verb, HttpContext http)
        => $"Modbot: {verb} by {ModbotAuth.UsernameOf(http.User) ?? "an account"}";

    private static bool TryBits(IReadOnlyList<string>? names, out long bits, out string? bad)
    {
        bits = 0;
        bad = null;

        foreach (var name in names ?? [])
        {
            if (!DiscordPermissionNames.TryParseForChannel(name, out var bit))
            {
                bad = name;
                return false;
            }

            bits |= bit;
        }

        return true;
    }

    private static string Describe(DiscordChannelView channel) => $"{channel.Kind} {channel.Name} ({channel.Id})";

    private const int MostPreviewCharacters = 100;

    private static string Describe(DiscordLiveMessage message)
    {
        var line = $"message {message.Id} in channel {message.ChannelId}";
        var preview = Preview(message);
        return preview is null ? line : $"{line}: {preview}";
    }

    private static string Describe(DiscordLiveEvent live) => $"event {live.Name} ({live.Id})";

    /// <summary>The first 100 characters of the text (or else the first embed's title), cut on whole characters.</summary>
    private static string? Preview(DiscordLiveMessage message)
    {
        var source = !string.IsNullOrWhiteSpace(message.Text)
            ? message.Text
            : message.Embeds.Select(e => e.Title).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

        if (string.IsNullOrWhiteSpace(source))
            return null;

        var flat = source.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        var elements = StringInfo.GetTextElementEnumerator(flat);
        var result = new StringBuilder();
        var count = 0;

        while (count < MostPreviewCharacters && elements.MoveNext())
        {
            result.Append(elements.GetTextElement());
            count++;
        }

        return result.ToString();
    }

    /// <summary>Writes the audit entry, in a transaction like the other settings screens.</summary>
    private static async Task RecordAsync(
        HttpContext http, ModbotContext db, string field, IReadOnlyList<string> before, IReadOnlyList<string> after, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        await new SettingsChange("discordChannels")
            .Items<string>(field, before, after)
            .RecordAsync(http, ct);

        await transaction.CommitAsync(ct);
    }

    private static DiscordChannelResult Result(DiscordChannelView channel)
        => new(
            channel.Id,
            channel.Name,
            channel.Kind,
            channel.ParentId,
            channel.Topic,
            channel.Position,
            channel.Link,
            [.. channel.Overwrites.Select(o => new DiscordChannelOverwriteResult(o.Target, o.Id, o.Allow, o.Deny))]);
}

/// <summary>
/// A live Discord event beside what Modbot's calendar says it sent for it. The calendar's side is made
/// by the publisher's own builders (through <see cref="ICalendarDiscordPreview"/>), so the text
/// compared is the text sent.
/// </summary>
internal static class DiscordEventCheck
{
    public static DiscordEventResult View(DiscordLiveEvent e, Guid? calendarEventId, bool? matches, IReadOnlyList<string> differs)
        => new(
            e.Id,
            e.Name,
            e.Description,
            e.StartsAt,
            e.EndsAt,
            e.Status,
            e.PlaceKind,
            e.ChannelId,
            e.Location,
            e.MadeBy,
            e.BotName,
            e.Ours,
            e.Link,
            e.Kind,
            e.Privacy,
            e.CoverImageUrl,
            e.InterestedCount,
            e.Repeat,
            calendarEventId,
            matches,
            differs);

    public static async Task<DiscordEventResult> ViewAsync(
        ModbotContext db,
        ICalendarDiscordPreview? preview,
        DateTimeOffset now,
        DiscordLiveEvent live,
        Guid calendarEventId,
        CancellationToken ct)
    {
        var (matches, differs) = await CompareAsync(db, preview, now, live, calendarEventId, ct);
        return View(live, calendarEventId, matches, differs);
    }

    private static async Task<(bool? Matches, IReadOnlyList<string> Differs)> CompareAsync(
        ModbotContext db,
        ICalendarDiscordPreview? preview,
        DateTimeOffset now,
        DiscordLiveEvent live,
        Guid calendarEventId,
        CancellationToken ct)
    {
        // Only an event Modbot sent, that is still going to happen, has a calendar side to compare with.
        if (preview is null || !live.Ours || live.Status is not ("scheduled" or "active"))
            return (null, []);

        var calendarEvent = await db.CalendarEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == calendarEventId && e.DeletedAt == null, ct);

        if (calendarEvent is null
            || !calendarEvent.PublishToDiscord
            || !CalendarEventStates.IsLive(calendarEvent.State))
        {
            return (null, []);
        }

        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is null)
            return (null, []);

        // As the publisher reads it: the links to the event's places, the date's own world and the
        // open instance's join link.
        await CalendarAutoLinks.ResolveAsync(db, settings, [calendarEvent], ct);

        var date = CalendarDateValues.OnDate(calendarEvent, CalendarRepeat.Current(calendarEvent));
        var world = date.WorldId is { } worldId
            ? await db.VRChatWorlds.AsNoTracking().FirstOrDefaultAsync(w => w.WorldId == worldId, ct)
            : null;

        var joinLink = calendarEvent.State == CalendarEventStates.Open
            ? await CalendarEndpoints.JoinLinkAsync(db, calendarEventId, ct)
            : null;

        // The earliest clock, so the start is the calendar's own and not moved off the past as a send is.
        var wanted = preview.Preview(
            calendarEvent,
            world,
            new CalendarPreviewContext(settings.PublicAddress?.TrimEnd('/'), settings.ManagedGroupName, joinLink, DateTimeOffset.MinValue)).DiscordEvent;

        var differs = new List<string>();

        if (!string.Equals(wanted.Name.Trim(), live.Name.Trim(), StringComparison.Ordinal))
            differs.Add("name");

        if (!string.Equals(Lines(wanted.Description), Lines(live.Description), StringComparison.Ordinal))
            differs.Add("description");

        // Discord refuses a start in the past, so one that has passed was sent as it was before.
        if (wanted.StartsAt > now && wanted.StartsAt.ToUnixTimeSeconds() != live.StartsAt.ToUnixTimeSeconds())
            differs.Add("start");

        if (live.EndsAt is not { } ends || wanted.EndsAt.ToUnixTimeSeconds() != ends.ToUnixTimeSeconds())
            differs.Add("end");

        if (live.PlaceKind != "location" || !string.Equals(wanted.Location.Trim(), live.Location?.Trim(), StringComparison.Ordinal))
            differs.Add("place");

        return (differs.Count == 0, differs);
    }

    private static string Lines(string? text) => (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
}
