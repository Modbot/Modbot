using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Audit;

/// <summary>
/// The merged timeline, the filter vocabulary behind it, and the ban list derived from it.
/// </summary>
/// <remarks>
/// <para>
/// Spec 5.9.5: one timeline with source filter chips on by default, because the questions people
/// actually ask span sources — <em>"who changed the ban threshold just before these bans?"</em> is
/// unanswerable in either log alone.
/// </para>
/// <para>
/// <strong>Every parameter is explicitly attributed.</strong> Minimal APIs infer an unattributed
/// concrete type as the request body, and on a GET that does not merely misbehave: it throws while
/// the route is being mapped and takes every other endpoint in the host down with it. That has
/// already cost twelve unrelated test failures once.
/// </para>
/// <para>
/// The endpoints are authorised by hand rather than with <c>RequiresFlag</c>, because the answer
/// is not a yes or a no. A caller holding one of the two permissions gets that half of the log;
/// only a caller holding neither is refused. <c>RequiresFlag</c> requires every listed flag, which
/// would lock out exactly the moderator spec 5.9.4 is written for.
/// </para>
/// </remarks>
public static class AuditLogEndpoints
{
    public static IEndpointRouteBuilder MapAuditLog(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/audit").WithTags("Audit").RequireAuthorization();

        group.MapGet("/", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromQuery(Name = "type")] string[]? types,
                [FromQuery(Name = "notType")] string[]? notTypes,
                [FromQuery(Name = "source")] string[]? sources,
                [FromQuery(Name = "causedBy")] string[]? causedBy,
                [FromQuery(Name = "rule")] string[]? rules,
                [FromQuery] string? subject,
                [FromQuery] string? subjectPlatform,
                [FromQuery] string? actor,
                [FromQuery] string? actorPlatform,
                [FromQuery] Guid? account,
                [FromQuery] string? person,
                [FromQuery] string? personPlatform,
                [FromQuery] string? show,
                [FromQuery] DateTimeOffset? from,
                [FromQuery] DateTimeOffset? to,
                [FromQuery] string? world,
                [FromQuery] string? instance,
                [FromQuery] string? category,
                [FromQuery] string? precision,
                [FromQuery] bool? hasActor,
                [FromQuery] string? q,
                [FromQuery] DateTimeOffset? beforeOccurredAt,
                [FromQuery] long? beforeId,
                [FromQuery] int? limit,
                CancellationToken ct) =>
            {
                var held = ModbotAuth.PermissionsOf(http.User);
                var visible = AuditVisibility.Resolve(held, ParseTypes(types));

                if (AuditVisibility.VisibleTypes(held).Count == 0)
                    return Results.Forbid();

                // A category is a set of types, so it narrows the type list like any other
                // request for types does: the permission filter has already run.
                if (Enum.TryParse<AuditCategory>(category, ignoreCase: true, out var wanted))
                    visible = visible.Where(t => AuditVisibility.CategoryOf(t) == wanted).ToList();

                // "Is not" on the type list. The SPA cannot send the rest of the list itself the
                // way it does for sources, because the type list is the server's and depends on
                // what the caller may see.
                var unwanted = ParseTypes(notTypes);
                if (unwanted.Count > 0)
                    visible = visible.Where(t => !unwanted.Contains(t)).ToList();

                // "Moderation only", "Presence" or "Discord": a set of types again, so it narrows
                // the list the permission filter has already cut. Anything else is everything.
                if (AuditShow.TryParse(show, out var shown))
                    visible = visible.Where(t => AuditShow.Includes(shown, t)).ToList();

                // A cursor is only a cursor with both halves. Half of one would page from a
                // timestamp with no tie-break and quietly drop every entry sharing that second.
                var cursor = beforeOccurredAt is { } at && beforeId is { } id
                    ? new AuditCursor(at, id)
                    : null;

                // One person, across every account Modbot can tie to the one named, as far as this
                // caller may be told they are tied.
                var whose = Trimmed(person) is { } named
                    ? await PersonTimeline.ResolveAsync(db, clock, held, named, ParsePlatform(personPlatform) ?? FactPlatform.VRChat, ct)
                    : null;

                var request = new AuditRequest(
                    visible,
                    ParseSources(sources),
                    Trimmed(subject),
                    ParsePlatform(subjectPlatform),
                    Trimmed(actor),
                    ParsePlatform(actorPlatform),
                    from,
                    to,
                    cursor,
                    limit ?? AuditQuery.DefaultLimit,
                    Trimmed(world),
                    Trimmed(instance),
                    Enum.TryParse<TimePrecision>(precision, ignoreCase: true, out var exactness) ? exactness : null,
                    hasActor,
                    Trimmed(q),
                    account?.ToString(),
                    whose,
                    AuditCauses.ParseFeatures(causedBy),
                    AuditCauses.ParseRules(rules));

                // Nothing visible left after the intersection: an honest empty page with the
                // coverage still attached, not a 403 for asking.
                if (visible.Count == 0)
                    return Results.Ok(new AuditPage([], null, await new AuditQuery(db, held).CoverageAsync([], clock.UtcNow, ct), clock.UtcNow));

                return Results.Ok(await new AuditQuery(db, held).PageAsync(request, clock.UtcNow, ct));
            })
            .WithName("GetAuditLog")
            .WithSummary("List audit log")
            .WithDescription(
                "The merged fact timeline: who did what to whom, and when. "
                + "One log, discriminated by source (spec 5.9). ViewAuditLog covers moderation and "
                + "membership history; ViewOperationalLog covers Modbot's own record — logins, "
                + "settings changes, sync failures. The two are separate permissions and the "
                + "filter is applied server-side on every query: asking for a type you cannot "
                + "see omits it rather than refusing the request.\n\n"
                + "Facts carry occurredAt and, when the time is an inference rather than a "
                + "statement, occurredBefore. `precision` says which, so a window is never "
                + "rendered as an instant.\n\n"
                + "`account` is one Modbot account's whole history: facts about it — sign-ins, "
                + "role changes, its password being reset — and facts it did, including every "
                + "kick and ban pressed in Modbot. Both halves at once, because the log records "
                + "the first against the subject and the second against the actor, and either "
                + "alone is half the story. It narrows what you may already see: a caller with "
                + "only ViewAuditLog gets the account's moderation actions, one with only "
                + "ViewOperationalLog gets its sign-ins and role changes.\n\n"
                + "`person` is one person's whole history across every account Modbot can tie to "
                + "the one named: facts about any of them and facts any of them did. "
                + "`personPlatform` says which platform the id is on: `VRChat` (the default), "
                + "`Discord`, or `Modbot` for a Modbot account id. Accounts are tied the way GET "
                + "/api/people/lookup ties them, with your permissions: the linked Discord account "
                + "needs ViewProfile and the Modbot account needs ViewOperationalLog or "
                + "ManageUsers, and without them only the account you named is read.\n\n"
                + "`show` narrows to `moderation` (bans, kicks, warnings, turned-down requests, "
                + "notes, case files, AutoMod and copied bans), `presence` (arrivals, leaves and "
                + "avatars a companion saw) or `discord` (Discord's own log and every copy between "
                + "the two platforms). Leave it out, or send `everything`, for all of it. "
                + "`GET /api/audit/filters` lists which of the three each type is in.\n\n"
                + "`notType` leaves out the types it names, and can be combined with `type`.\n\n"
                + "`causedBy` (feature keys) and `rule` (rule ids) narrow to entries an automatic "
                + "feature caused, including VRChat's and Discord's own entries for the same act; "
                + "both can be repeated, and together the one cause must be both. A feature key "
                + "this build does not know is left out. `GET /api/audit/filters` lists the "
                + "features and their rules.\n\n"
                + "`world` and `instance` narrow to one world or one VRChat instance number; "
                + "`category` to Moderation or Operational; `precision` to Exact or Window; "
                + "`hasActor` to facts somebody is named for, or not; `q` finds a word in the "
                + "payload, the subject id or the actor id.\n\n"
                + "Paged by keyset. Send the returned `next` back as beforeOccurredAt + beforeId; "
                + "both are required.")
            .Produces<AuditPage>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/entries/{id:long}", async (
                HttpContext http,
                [FromRoute] long id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var held = ModbotAuth.PermissionsOf(http.User);
                var visible = AuditVisibility.VisibleTypes(held);

                if (visible.Count == 0)
                    return Results.Forbid();

                var entry = await new AuditQuery(db, held).EntryAsync(id, visible, clock.UtcNow, ct);

                return entry is null ? Results.NotFound() : Results.Ok(entry);
            })
            .WithName("GetAuditEntry")
            .WithSummary("Get audit log entry")
            .WithDescription(
                "One entry of the timeline, by its id. "
                + "For a link to a single entry. An entry of a type this account may not read "
                + "answers 404, the same as one that does not exist.")
            .Produces<AuditEntry>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/entries/{id:long}/around", async (
                HttpContext http,
                [FromRoute] long id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var held = ModbotAuth.PermissionsOf(http.User);
                var visible = AuditVisibility.VisibleTypes(held);

                if (visible.Count == 0)
                    return Results.Forbid();

                var around = await new AuditQuery(db, held).AroundAsync(id, visible, clock.UtcNow, ct);

                return around is null ? Results.NotFound() : Results.Ok(around);
            })
            .WithName("GetAuditEntryAround")
            .WithSummary("Get entries around an audit log entry")
            .WithDescription(
                "What else happened around one entry: the same actor's entries and the same "
                + "person's entries, up to five either side, each list newest first with the entry "
                + "itself in its place. `byActor` is null when nobody is named for the entry; "
                + "`aboutSubject` is null when the entry is not about a person. Only types this "
                + "account may read are listed, and an entry it may not read answers 404.")
            .Produces<AuditAround>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/filters", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                var held = ModbotAuth.PermissionsOf(http.User);
                var visible = AuditVisibility.VisibleTypes(held);

                if (visible.Count == 0)
                    return Results.Forbid();

                var actors = await new AuditQuery(db, held)
                    .ActorsAsync(visible, clock.UtcNow - AuditQuery.ActorWindow, clock.UtcNow, ct);

                return Results.Ok(new AuditFilters(
                    visible.Select(t => new AuditTypeOption(
                        t.ToString(),
                        FactLabels.For(t),
                        AuditVisibility.CategoryOf(t),
                        AuditShow.Of(t))).ToList(),
                    Enum.GetValues<FactSource>().Select(s => s.ToString()).ToList(),
                    actors,
                    AuditVisibility.CanSee(held, AuditCategory.Moderation),
                    AuditVisibility.CanSee(held, AuditCategory.Operational),
                    await AuditCauses.OptionsAsync(db, held, ct)));
            })
            .WithName("GetAuditFilters")
            .WithSummary("Get audit log filters")
            .WithDescription(
                "The type list is already narrowed to the caller's permissions, so the SPA offers "
                + "only what the server would answer. The actor list is the recent actors in the "
                + "visible history — a filter control, deliberately not a member list.")
            .Produces<AuditFilters>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/bans", async (
                [FromServices] ModbotContext db,
                [FromQuery] int? offset,
                [FromQuery] int? limit,
                [FromQuery] bool? includeUnbanned,
                CancellationToken ct) =>
                Results.Ok(await new BanList(db).ListAsync(
                    offset ?? 0,
                    limit ?? BanList.DefaultLimit,
                    includeUnbanned ?? true,
                    ct)))
            .RequiresFlag(ModbotPermissions.ViewAuditLog)
            .WithName("GetBanList")
            .WithSummary("List recorded bans")
            .WithDescription(
                "Bans Modbot has recorded — not the group's ban list. "
                + "Derived from ban and unban facts, which come from VRChat's group audit log. It "
                + "therefore covers the period since this deployment first synced, bounded by "
                + "whatever VRChat's own audit-log retention still held at that moment — a group "
                + "with three years of bans and a week-old Modbot has a week of them here.\n\n"
                + "`coverage` carries that window and callers must show it. A full ban list needs "
                + "a sweep of groups.bans, which is not built.")
            .Produces<BanListResponse>()
            .Produces(StatusCodes.Status403Forbidden);

        return app;
    }

    private static string? Trimmed(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Reads enum names out of the query string, dropping anything unrecognised.
    /// </summary>
    /// <remarks>
    /// Silent rather than a 400, because these are display filters: a stale bookmark naming a
    /// type that has since been renamed should show the rest of the timeline, not an error page.
    /// Nothing is widened by a dropped name — the permission filter runs afterwards regardless.
    /// </remarks>
    private static List<T> ParseEnums<T>(string[]? values) where T : struct, Enum
    {
        if (values is null || values.Length == 0)
            return [];

        return values
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(v => Enum.TryParse<T>(v, ignoreCase: true, out var parsed) ? parsed : (T?)null)
            .OfType<T>()
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Fact types arrive as the strings they are stored as. Only well-formed values pass; nothing
    /// is looked up against a list, because a type this build has never seen is still a real row
    /// somebody may want to filter on.
    /// </summary>
    private static List<string> ParseTypes(string[]? values) =>
        (values ?? [])
            .Select(v => v.Trim().ToLowerInvariant())
            .Where(FactType.IsWellFormed)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Sources, with the spelling this one used to have.
    /// </summary>
    /// <remarks>
    /// <see cref="FactSource.Companion"/> was called <c>Client</c> until 2026-09-24, and an
    /// unreadable value here is dropped rather than refused -- so a saved filter, a bookmark or a
    /// caller written against the old name would quietly stop filtering by it and show everything
    /// instead. Taking the old spelling costs one line and means nobody has to be told.
    /// </remarks>
    private static List<FactSource> ParseSources(string[]? values) => ParseEnums<FactSource>(
        values?.Select(v => v.Replace("Client", nameof(FactSource.Companion), StringComparison.OrdinalIgnoreCase)).ToArray());

    private static FactPlatform? ParsePlatform(string? value)
        => Enum.TryParse<FactPlatform>(value, ignoreCase: true, out var parsed) ? parsed : null;
}
