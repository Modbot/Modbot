using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Api.Features.Roles;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Core.Users;

namespace Modbot.Api.Features.Companion.PairingCodes;

/// <param name="Code">
/// Handed to the browser once and never stored in a form anybody can read back. The pairing page
/// wraps it, with this server's address, into a <c>modbot-companion://</c> link and a pairing token
/// the moderator's client redeems within minutes.
/// </param>
public sealed record IssuedPairingCode(string Code, DateTimeOffset ExpiresAt);

/// <param name="LastSeenAt">
/// Null means this install has never reported. Surfaced so an operator can see which moderators
/// are actually covering their instances and which installs have gone stale. Written at most once
/// every few minutes (<see cref="DeviceStanding.SeenWriteEvery"/>).
/// </param>
/// <param name="OwnerId">The account the device was paired to.</param>
/// <param name="OwnerName">
/// That account's username, or null when the account row is gone. A deleted account keeps its row
/// under a <c>deleted_user_</c> name, so null is rare.
/// </param>
/// <param name="OwnerRank">
/// The position of the owner's highest role, first at 0; null when they hold no role. The list
/// greys Remove for a companion whose owner is not below the person looking (design §3.5).
/// </param>
public sealed record PairedDevice(
    Guid Id,
    string CompanionVersion,
    string Platform,
    DateTimeOffset IssuedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? RevokedAt,
    Guid OwnerId,
    string? OwnerName,
    int? OwnerRank = null);

/// <summary>
/// The staff side of pairing: generate a code, see which devices are reporting, revoke one.
/// </summary>
/// <remarks>
/// <para><strong>Authenticated as a person, never as a device.</strong> A device token must not be
/// able to mint another device token, or a single compromised client could quietly grant itself
/// permanent, unrevocable access under a different name.</para>
/// <para><strong>Making a code needs "Pair a companion".</strong> Before that permission existed
/// any signed-in account could make one, including an account holding no permission at all, and
/// the device it became could read who is flagged in every instance.</para>
/// <para><strong>Your own devices, or everyone's with Manage users.</strong> The list shows the
/// caller's own devices; an account holding Manage users sees every device, with whose each one
/// is. Removing one needs the same: it is yours, or you hold Manage users and its owner's highest
/// role is below yours (accounts and access design §3.5, 2026-09-30).</para>
/// <para><strong>Installing is a decision by the moderator, not a policy pushed at them.</strong>
/// A group owner can ask; they cannot silently enrol somebody. The code exists so the moderator
/// has to take a deliberate action on their own machine for anything to start reporting.</para>
/// <para><strong>Revocation is immediate and one-sided.</strong> Setting it stops that client at
/// the next request it makes, and the client surfaces the rejection rather than retrying — a
/// revoked moderator's client must stop, and be seen to stop.</para>
/// </remarks>
public static class PairingCodesEndpoint
{
    public static IEndpointRouteBuilder MapPairingCodes(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Pairing belongs to the companion's protocol, and API keys are refused here: left out
        // of the public API reference.
        var codes = app.MapGroup("/api/companion-devices").WithTags(CompanionApi.Tag).ExcludeFromDescription();

        codes.MapPost("/pairing-code", async (
                HttpContext context,
                ICompanionDeviceStore devices,
                ModbotContext db,
                IModbotClock clock,
                CancellationToken ct) =>
            {
                if (ModbotAuth.UserIdOf(context.User) is not { } userId)
                    return Results.Unauthorized();

                // The first pairing opens the companion routes to other computers (outside
                // exposure plan, Part 2): it needs the outside access warning accepted.
                if (!await OutsideAccessWarning.MayPairAsync(db, ct))
                    return OutsideAccessWarning.Refusal();

                // The code carries the moderator who generated it, so the device it becomes has an
                // owner.
                var code = DeviceTokens.NewPairingCode();
                var issued = await devices.IssueCodeAsync(PairingCodeLifetime.Issue(clock, userId, code), ct);

                return Results.Ok(new IssuedPairingCode(code, issued.ExpiresAt));
            })
            .WithName("IssuePairingCode")
            .WithSummary("Make a pairing code")
            .WithDescription(
                "Needs Pair a companion. "
                + "Short, single-use, and valid for five minutes — long enough to click through "
                + "from the pairing page to the client, short enough that a code left in a "
                + "browser history, a screenshot or a stream is worthless by the time anybody "
                + "sees it.\n\n"
                + "The pairing page wraps it, with this server's address, into a "
                + "modbot-companion:// link and a pairing token. The device token it becomes is long "
                + "and never displayed: a credential a human has to read out or retype ends up "
                + "pasted into a chat message.")
            .Produces<IssuedPairingCode>()
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict)
            .RequiresFlag(ModbotPermissions.PairCompanion);

        codes.MapGet("/", async (
                HttpContext context,
                ICompanionDeviceStore devices,
                ModbotContext db,
                CancellationToken ct) =>
            {
                if (ModbotAuth.UserIdOf(context.User) is not { } userId)
                    return Results.Unauthorized();

                var paired = ModbotAuth.Allows(ModbotAuth.PermissionsOf(context.User), ModbotPermissions.ManageUsers)
                    ? await devices.ListDevicesAsync(ct)
                    : await devices.ListDevicesForAsync(userId, ct);

                var ownerIds = paired.Select(d => d.IssuedToUserId).Distinct().ToList();
                var names = await db.Users.AsNoTracking()
                    .Where(u => ownerIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Username })
                    .ToDictionaryAsync(u => u.Id, u => u.Username, ct);

                var ranks = (await db.UserRoles.AsNoTracking()
                        .Where(ur => ownerIds.Contains(ur.UserId))
                        .Select(ur => new { ur.UserId, ur.Role })
                        .ToListAsync(ct))
                    .GroupBy(ur => ur.UserId)
                    .ToDictionary(g => g.Key, g => RoleRank.Of(g.Select(ur => ur.Role)));

                return Results.Ok(paired
                    .Select(d => new PairedDevice(
                        d.Id,
                        d.CompanionVersion,
                        d.Platform,
                        d.IssuedAt,
                        d.LastSeenAt,
                        d.RevokedAt,
                        d.IssuedToUserId,
                        names.GetValueOrDefault(d.IssuedToUserId),
                        ranks.TryGetValue(d.IssuedToUserId, out var rank) ? rank : null))
                    .ToList());
            })
            .WithName("ListPairedDevices")
            .WithSummary("List paired clients")
            .WithDescription(
                "Your own devices; every device, with whose it is, when you hold Manage users. "
                + "Never returns a token or a token hash. The list answers two operational "
                + "questions: which moderators are actually reporting, and how much of the "
                + "group's coverage is running a stale build whose log parser may have stopped "
                + "recognising anything.")
            .Produces<IReadOnlyList<PairedDevice>>()
            .RequireAuthorization();

        codes.MapDelete("/{deviceId:guid}", async (
                Guid deviceId,
                HttpContext context,
                ICompanionDeviceStore devices,
                [FromServices] UserAccountService accounts,
                AlertHub alerts,
                IModbotClock clock,
                CancellationToken ct) =>
            {
                if (ModbotAuth.UserIdOf(context.User) is not { } userId)
                    return Results.Unauthorized();

                if (await devices.FindByIdAsync(deviceId, ct) is not { } device)
                    return Results.NotFound();

                // Somebody else's device needs Manage users, the same permission that shows it.
                if (device.IssuedToUserId != userId
                    && !ModbotAuth.Allows(ModbotAuth.PermissionsOf(context.User), ModbotPermissions.ManageUsers))
                {
                    return Results.Forbid();
                }

                // And the person it belongs to must be below the caller's highest role (accounts
                // and access design §3.5): removing a companion is a change to that account.
                // Your own always passes.
                if (await RoleOrder.MayNotChangeAccountAsync(context, accounts, device.IssuedToUserId, ct) is { } outranked)
                    return outranked;

                if (!await devices.RevokeAsync(deviceId, clock.UtcNow, ct))
                    return Results.NotFound();

                // Drop anything queued for it. A revoked client will never collect, and holding
                // alerts for it is a small leak of who joined which instance.
                alerts.Forget(deviceId);

                return Results.NoContent();
            })
            .WithName("RevokeClientDevice")
            .WithSummary("Revoke a device")
            .WithDescription(
                "Your own device, or the device of anybody whose highest role is below yours when "
                + "you hold Manage users. "
                + "Immediate: the client is refused at its next request and stops visibly rather "
                + "than retrying.\n\n"
                + "The device record is kept rather than deleted, because the facts it reported "
                + "still point at it — which is what makes a misbehaving client's contributions "
                + "identifiable as a set.\n\n"
                + "One moderator leaving never requires rotating anybody else's token.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        return app;
    }
}
