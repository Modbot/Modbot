using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.DiscordLink;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Core.Time;

namespace Modbot.Api.Features.AlertSignUp;

/// <summary>One alert on the sign-up page.</summary>
/// <param name="On">The signed-in person holds the alert's role.</param>
public sealed record AlertsPageAlert(string RoleId, string Name, bool On);

/// <summary>Everything the sign-up page shows.</summary>
/// <param name="Available">The OAuth client and the public address are set, so signing in can work.</param>
/// <param name="ServerName">The Discord server's name, once the bot has read it.</param>
public sealed record AlertsPageStatus(
    bool Available,
    string? ServerName,
    LinkPageDiscord? Discord,
    IReadOnlyList<AlertsPageAlert> Alerts);

/// <param name="On">True to give the role, false to take it away.</param>
public sealed record AlertsPageSwitch(bool On);

/// <summary>
/// The member-facing alert sign-up page's API: Sign in with Discord, then switch each alert on or off.
/// </summary>
/// <remarks>
/// <para>
/// <strong>No Modbot account.</strong> Who is asking is the Discord account in the link page's own
/// encrypted cookie, proved by the same sign-in. Nothing else about the deployment is shown.
/// </para>
/// <para>
/// <strong>Only the offered roles.</strong> A switch names a role, and the role must be one staff put on
/// the page. Giving one is checked again against the same rules staff saved it under, since a role's
/// permissions can change afterwards; taking one away is always allowed.
/// </para>
/// </remarks>
public static class AlertSignUpPageEndpoints
{
    private const string Reason = "Modbot: event alert";

    public static IEndpointRouteBuilder MapAlertSignUpPage(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup(LinkCookies.CookiePath + "/alerts")
            .WithTags("Alert sign-up page")
            // The member-facing page's own browser flow, driven by the link page's cookie: left out of
            // the public API reference.
            .ExcludeFromDescription()
            .AllowAnonymous();

        group.MapGet("", async (
                [FromServices] ModbotContext db,
                [FromServices] LinkCookies cookies,
                [FromServices] IModbotClock clock,
                HttpContext http,
                CancellationToken ct) =>
            {
                var session = cookies.ReadSession(http.Request, clock.UtcNow);
                return Results.Ok(await StatusAsync(db, session, null, ct));
            })
            .WithName("GetAlertsPage")
            .WithSummary("Get alert sign-up status")
            .WithDescription("Who is signed in with Discord on the alert sign-up page, and which alerts they have on.")
            .Produces<AlertsPageStatus>();

        group.MapPut("/{roleId}", async (
                string roleId,
                [FromBody] AlertsPageSwitch body,
                [FromServices] ModbotContext db,
                [FromServices] LinkCookies cookies,
                [FromServices] IDiscordAutomaticRoleActions roles,
                [FromServices] IModbotClock clock,
                HttpContext http,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var session = cookies.ReadSession(http.Request, clock.UtcNow);
                if (session is not { SignedIn: true })
                    return Results.Json(new { error = "Sign in with Discord first." }, statusCode: StatusCodes.Status401Unauthorized);

                var guildId = await db.Settings.AsNoTracking()
                    .Where(s => s.Id == 1)
                    .Select(s => s.DiscordGuildId)
                    .FirstOrDefaultAsync(ct);

                var offered = await db.EventAlertOptions.AsNoTracking().AnyAsync(o => o.RoleId == roleId, ct);
                if (guildId is null || !offered)
                    return Results.Json(new { error = "That alert is not on the page." }, statusCode: StatusCodes.Status404NotFound);

                if (body.On)
                {
                    var role = await db.DiscordRoles.AsNoTracking()
                        .FirstOrDefaultAsync(r => r.GuildId == guildId && r.RoleId == roleId, ct);

                    if (AlertSignUpRoles.Refusal(role) is not null)
                        return Results.Json(new { error = "That alert cannot be switched on right now." }, statusCode: StatusCodes.Status409Conflict);
                }

                var outcome = body.On
                    ? await roles.AddRoleAsync(guildId, session.DiscordUserId!, roleId, Reason, ct)
                    : await roles.RemoveRoleAsync(guildId, session.DiscordUserId!, roleId, Reason, ct);

                if (outcome.NotInServer)
                    return Results.Json(new { error = "You are not in the Discord server." }, statusCode: StatusCodes.Status409Conflict);

                if (outcome.RoleGone)
                    return Results.Json(new { error = "That role is not in the Discord server any more." }, statusCode: StatusCodes.Status409Conflict);

                if (!outcome.Done)
                {
                    return Results.Json(
                        new { error = outcome.Error ?? "Discord did not answer." },
                        statusCode: outcome.BotOffline ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway);
                }

                // The server's member list catches up a moment later, so the answer carries this change itself.
                return Results.Ok(await StatusAsync(db, session, (roleId, body.On), ct));
            })
            .WithName("SetAlertOnPage")
            .WithSummary("Switch an alert on or off")
            .WithDescription("Give the signed-in Discord account an offered alert's role, or take it away.")
            .Produces<AlertsPageStatus>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status502BadGateway)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<AlertsPageStatus> StatusAsync(
        ModbotContext db,
        LinkSession? session,
        (string RoleId, bool On)? justSet,
        CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => new { s.DiscordOAuthClientId, s.DiscordOAuthClientSecretEncrypted, s.PublicAddress, s.DiscordGuildId })
            .FirstOrDefaultAsync(ct);

        var available = settings is not null
                        && !string.IsNullOrWhiteSpace(settings.DiscordOAuthClientId)
                        && settings.DiscordOAuthClientSecretEncrypted is not null
                        && DiscordInvite.RedirectUrlFor(settings.PublicAddress) is not null;

        var guildId = settings?.DiscordGuildId;

        var serverName = guildId is not null
            ? await db.DiscordServers.AsNoTracking().Where(s => s.GuildId == guildId).Select(s => s.Name).FirstOrDefaultAsync(ct)
            : null;

        if (session is not { SignedIn: true } || guildId is null)
            return new AlertsPageStatus(available, serverName, null, []);

        var discord = new LinkPageDiscord(session.DiscordUserId!, session.DiscordUsername ?? session.DiscordUserId!);

        var heldJson = await db.DiscordMembers.AsNoTracking()
            .Where(m => m.GuildId == guildId && m.UserId == session.DiscordUserId && m.LeftAt == null)
            .Select(m => m.Roles)
            .FirstOrDefaultAsync(ct);

        var held = HeldRoles(heldJson);

        var options = await db.EventAlertOptions.AsNoTracking()
            .OrderBy(o => o.Position)
            .ThenBy(o => o.Id)
            .ToListAsync(ct);

        var alerts = options
            .Select(o => new AlertsPageAlert(
                o.RoleId,
                o.Name,
                justSet is { } set && set.RoleId == o.RoleId ? set.On : held.Contains(o.RoleId)))
            .ToList();

        return new AlertsPageStatus(available, serverName, discord, alerts);
    }

    private static HashSet<string> HeldRoles(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return [];

        try
        {
            return [.. JsonSerializer.Deserialize<List<string>>(json) ?? []];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
