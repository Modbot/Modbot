using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Analytics.BanLimits;
using Modbot.Api.Auth;
using Modbot.Api.Features.Users;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Settings;

/// <summary>Somebody who cannot ban right now.</summary>
/// <param name="PersonKey">What to send to unlock them.</param>
/// <param name="Window"><c>hour</c> or <c>day</c>.</param>
/// <param name="Count">Their bans in that window.</param>
/// <param name="FreeAt">When the lock ends by itself.</param>
public sealed record BanLimitLockedResponse(
    string PersonKey,
    string DisplayName,
    DateTimeOffset LockedAt,
    string Window,
    int Count,
    DateTimeOffset? FreeAt);

/// <summary>The ban limits, as stored, and who is locked by them.</summary>
public sealed record BanLimitSettingsResponse(
    bool On,
    int PerHour,
    int PerDay,
    string? ChannelId,
    bool RemovesRoles,
    IReadOnlyList<BanLimitLockedResponse> Locked);

/// <param name="ChannelId">Null or empty for no alert.</param>
public sealed record BanLimitSettingsUpdate(bool On, int PerHour, int PerDay, string? ChannelId, bool RemovesRoles);

public sealed record BanLimitUnlockRequest(string PersonKey);

/// <summary>
/// Settings → Ban limits: how many bans one person may make, where staff are told when somebody
/// reaches it, and lifting the lock from somebody who has.
/// </summary>
public static class BanLimitSettingsEndpoints
{
    public static IEndpointRouteBuilder MapBanLimitSettings(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/ban-limits").WithTags("Settings");

        group.MapGet("", async (
                [FromServices] ModbotContext db,
                [FromServices] BanLimiter limiter,
                CancellationToken ct)
                => Results.Ok(View(await db.GetSettingsAsync(ct), await limiter.LockedAsync(ct))))
            .WithName("GetBanLimitSettings")
            .WithSummary("Get ban limit settings")
            .WithDescription("How many bans one person may make in an hour and in a day, the channel staff are told in, and who is locked now.")
            .Produces<BanLimitSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] BanLimitSettingsUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] BanLimiter limiter,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (body.PerHour is < 1 or > Core.Data.Entities.Settings.MaxBanLimit
                    || body.PerDay is < 1 or > Core.Data.Entities.Settings.MaxBanLimit)
                    return Results.BadRequest(new { error = $"Each limit is a number from 1 to {Core.Data.Entities.Settings.MaxBanLimit}." });

                var settings = await db.GetSettingsAsync(ct);
                var channel = string.IsNullOrWhiteSpace(body.ChannelId) ? null : body.ChannelId.Trim();

                var change = new SettingsChange("banLimits")
                    .Field("on", settings.BanLimitsOn, body.On)
                    .Field("perHour", settings.BanLimitsPerHour, body.PerHour)
                    .Field("perDay", settings.BanLimitsPerDay, body.PerDay)
                    .Field("channelId", settings.BanLimitsChannelId, channel)
                    .Field("removesRoles", settings.BanLimitsRemovesRoles, body.RemovesRoles);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                settings.BanLimitsOn = body.On;
                settings.BanLimitsPerHour = body.PerHour;
                settings.BanLimitsPerDay = body.PerDay;
                settings.BanLimitsChannelId = channel;
                settings.BanLimitsRemovesRoles = body.RemovesRoles;

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(View(settings, await limiter.LockedAsync(ct)));
            })
            .WithName("SetBanLimitSettings")
            .WithSummary("Update ban limit settings")
            .WithDescription("Save the ban limits. Raising a limit is recorded in the audit log like any other settings change.")
            .Produces<BanLimitSettingsResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPost("unlock", async (
                HttpContext http,
                [FromBody] BanLimitUnlockRequest body,
                [FromServices] BanLimiter limiter,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (string.IsNullOrWhiteSpace(body.PersonKey))
                    return Results.BadRequest(new { error = "Choose who to unlock." });

                if (Actor.Of(http) is not { } actor)
                    return Results.Unauthorized();

                var result = await limiter.UnlockAsync(body.PersonKey.Trim(), actor.Id, actor.Username, ct);

                return result switch
                {
                    BanLimitUnlockResult.Unlocked => Results.NoContent(),
                    BanLimitUnlockResult.Yourself => Results.Json(
                        new { error = "You cannot unlock yourself. Someone else with settings access has to." },
                        statusCode: StatusCodes.Status403Forbidden),
                    _ => Results.Conflict(new { error = "They are not locked." }),
                };
            })
            .WithName("UnlockBanLimit")
            .WithSummary("Unlock somebody who reached the ban limit")
            .WithDescription("Lets somebody who reached the limit ban again, counting from now. Refused when the person unlocking is the person who is locked.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        return app;
    }

    private static BanLimitSettingsResponse View(Core.Data.Entities.Settings settings, IReadOnlyList<BanLimitLockedPerson> locked)
        => new(
            settings.BanLimitsOn,
            settings.BanLimitsPerHour,
            settings.BanLimitsPerDay,
            settings.BanLimitsChannelId,
            settings.BanLimitsRemovesRoles,
            [.. locked.Select(p => new BanLimitLockedResponse(p.PersonKey, p.DisplayName, p.LockedAt, p.Window, p.Count, p.FreeAt))]);
}
