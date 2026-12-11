using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Settings;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;

namespace Modbot.Api.Features.AlertSignUp;

/// <summary>One alert the sign-up page offers, as staff read and write it.</summary>
/// <param name="Name">What the page calls the alert.</param>
/// <param name="RoleId">The Discord role members are given for it.</param>
public sealed record AlertSignUpAlertBody(string Name, string RoleId);

/// <summary>The whole list of alerts the page offers, in the order it shows them.</summary>
public sealed record AlertSignUpBody(IReadOnlyList<AlertSignUpAlertBody>? Alerts);

public sealed record AlertSignUpSettings(IReadOnlyList<AlertSignUpAlertBody> Alerts, int MostAlerts, int MostNameLength);

/// <summary>
/// Settings for the alert sign-up page: which event alerts it offers, each one a Discord role.
/// </summary>
/// <remarks>
/// Saving replaces the whole list, so one request is one change in the audit log. A role is refused
/// for the same reasons a role menu refuses it (<see cref="AlertSignUpRoles"/>).
/// </remarks>
public static class AlertSignUpSettingsEndpoints
{
    public static IEndpointRouteBuilder MapAlertSignUpSettings(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/alert-sign-up").WithTags("Settings");

        group.MapGet("", async ([FromServices] ModbotContext db, CancellationToken ct)
                => Results.Ok(await ReadAsync(db, ct)))
            .WithName("GetAlertSignUp")
            .WithSummary("Get the alert sign-up")
            .WithDescription("The event alerts members can switch on from the sign-up page, each with the Discord role it gives.")
            .Produces<AlertSignUpSettings>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] AlertSignUpBody body,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var alerts = (body.Alerts ?? [])
                    .Select(a => new AlertSignUpAlertBody((a.Name ?? string.Empty).Trim(), (a.RoleId ?? string.Empty).Trim()))
                    .ToList();

                if (await ProblemAsync(db, alerts, ct) is { } problem)
                    return Results.BadRequest(new { error = problem });

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var stored = await db.EventAlertOptions.ToListAsync(ct);
                var was = Describe(stored.OrderBy(o => o.Position).Select(o => new AlertSignUpAlertBody(o.Name, o.RoleId))).ToList();

                // Matched by role, which is what a member's switch names and what the table keeps unique.
                db.EventAlertOptions.RemoveRange(stored.Where(o => alerts.All(a => a.RoleId != o.RoleId)));

                for (var i = 0; i < alerts.Count; i++)
                {
                    var option = stored.FirstOrDefault(o => o.RoleId == alerts[i].RoleId);

                    if (option is null)
                    {
                        option = new EventAlertOption { RoleId = alerts[i].RoleId };
                        db.EventAlertOptions.Add(option);
                    }

                    option.Name = alerts[i].Name;
                    option.Position = i;
                }

                await db.SaveChangesAsync(ct);

                await new SettingsChange("alertSignUp")
                    .Items("alerts", was, Describe(alerts))
                    .RecordAsync(http, ct);

                await transaction.CommitAsync(ct);
                return Results.Ok(await ReadAsync(db, ct));
            })
            .WithName("SetAlertSignUp")
            .WithSummary("Set the alert sign-up")
            .WithDescription(
                "Replace the list of alerts the sign-up page offers. Between 0 and 25 alerts, each with a name of at most "
                + "80 characters on one line and its own Discord role. A role with a dangerous permission is refused. "
                + "Members who already hold a role keep it when its alert is taken off the page.")
            .Produces<AlertSignUpSettings>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        return app;
    }

    private static async Task<AlertSignUpSettings> ReadAsync(ModbotContext db, CancellationToken ct)
    {
        var options = await db.EventAlertOptions.AsNoTracking()
            .OrderBy(o => o.Position)
            .ThenBy(o => o.Id)
            .ToListAsync(ct);

        return new AlertSignUpSettings(
            [.. options.Select(o => new AlertSignUpAlertBody(o.Name, o.RoleId))],
            EventAlertLimits.MostAlerts,
            EventAlertLimits.MostNameLength);
    }

    private static IEnumerable<string> Describe(IEnumerable<AlertSignUpAlertBody> alerts)
        => alerts.Select(a => $"{a.Name} = {a.RoleId}");

    /// <summary>What is wrong with the list, in words for the page, or null.</summary>
    private static async Task<string?> ProblemAsync(ModbotContext db, IReadOnlyList<AlertSignUpAlertBody> alerts, CancellationToken ct)
    {
        if (alerts.Count > EventAlertLimits.MostAlerts)
            return $"At most {EventAlertLimits.MostAlerts} alerts.";

        if (alerts.Any(a => a.Name.Length == 0))
            return "Give every alert a name.";

        if (alerts.Any(a => a.Name.Length > EventAlertLimits.MostNameLength || a.Name.Contains('\n') || a.Name.Contains('\r')))
            return $"A name is one line of at most {EventAlertLimits.MostNameLength} characters.";

        if (alerts.Any(a => a.RoleId.Length == 0))
            return "Pick a role for every alert.";

        if (alerts.Select(a => a.RoleId).Distinct(StringComparer.Ordinal).Count() != alerts.Count)
            return "A role can be on the page once.";

        if (alerts.Count == 0)
            return null;

        var guildId = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.DiscordGuildId)
            .FirstOrDefaultAsync(ct);

        var roleIds = alerts.Select(a => a.RoleId).ToList();
        var stored = guildId is null
            ? []
            : await db.DiscordRoles.AsNoTracking()
                .Where(r => r.GuildId == guildId && roleIds.Contains(r.RoleId))
                .ToListAsync(ct);

        foreach (var id in roleIds)
        {
            if (AlertSignUpRoles.Refusal(stored.FirstOrDefault(r => r.RoleId == id)) is { } refusal)
                return refusal;
        }

        return null;
    }
}

/// <summary>Which roles an alert may give.</summary>
public static class AlertSignUpRoles
{
    /// <summary>
    /// Why this role cannot be given from the sign-up page, as a sentence for staff, or null when it can:
    /// the rules of a role menu, since anybody who signs in can give themselves the role.
    /// </summary>
    public static string? Refusal(DiscordRole? role)
    {
        if (role is null || role.RemovedAt is not null)
            return "One of the roles is not in the Discord server.";

        if (role.Everyone || role.RoleId == role.GuildId)
            return "@everyone cannot be an alert.";

        if (role.Managed)
            return $"{role.Name} belongs to a bot or an integration, so nobody can be given it.";

        if (role.Permissions is not { } permissions)
            return $"Modbot has not read {role.Name}'s permissions yet. Try again in a minute.";

        if (DiscordDangerousPermissions.In(permissions) != 0)
        {
            var names = string.Join(", ", DiscordDangerousPermissions.Names(permissions));
            return $"{role.Name} holds {names}, so an alert will not give it.";
        }

        return null;
    }
}
