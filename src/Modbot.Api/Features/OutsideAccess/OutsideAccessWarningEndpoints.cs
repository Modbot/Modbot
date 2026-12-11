using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Auth;
using Modbot.Api.Features.Calendar;
using Modbot.Api.Features.Users;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Api.Features.OutsideAccess;

/// <param name="Accepted">Whether the warning, as it reads now, is accepted.</param>
/// <param name="AcceptedAt">When it was accepted, or null.</param>
/// <param name="Version">The wording's version now.</param>
/// <param name="On">The features the warning covers that are on now, by name.</param>
/// <param name="Covers">Every feature the warning covers, by name.</param>
public sealed record OutsideRiskView(
    bool Accepted,
    DateTimeOffset? AcceptedAt,
    int Version,
    IReadOnlyList<string> On,
    IReadOnlyList<string> Covers);

/// <param name="Accepted">True accepts the warning; false takes it back and turns everything it covers off.</param>
public sealed record OutsideRiskUpdate(bool Accepted);

/// <summary>The outside access warning: read it, accept it, take it back (outside exposure plan, Part 2).</summary>
public static class OutsideAccessWarningEndpoints
{
    public static IEndpointRouteBuilder MapOutsideRisk(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/outside-risk").WithTags("Settings");

        // Every settings page shows "not yet accepted", so anybody who can change settings may read it.
        group.MapGet("", async (
                [FromServices] ModbotContext db,
                CancellationToken ct) => Results.Ok(await ViewAsync(db, ct)))
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("GetOutsideRisk")
            .WithSummary("Get the outside access warning")
            .WithDescription("Whether the warning is accepted, and which of the features it covers are on.")
            .Produces<OutsideRiskView>()
            .Produces(StatusCodes.Status403Forbidden);

        // Accepting and taking back are the owner's decision (owner's answer 3): Administrators only.
        group.MapPut("", async (
                HttpContext http,
                [FromBody] OutsideRiskUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] AccountFacts facts,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var settings = await db.GetSettingsAsync(ct);
                var accepted = OutsideAccessWarning.IsAccepted(settings);

                if (body.Accepted && accepted)
                    return Results.Ok(await ViewAsync(db, ct));

                if (!body.Accepted && !accepted && OutsideAccessWarning.On(settings, paired: false).Count == 0)
                    return Results.Ok(await ViewAsync(db, ct));

                await using (var transaction = await db.Database.BeginTransactionAsync(ct))
                {
                    if (body.Accepted)
                        await OutsideAccessWarning.AcceptAsync(http, db, facts, clock, ct);
                    else
                        await OutsideAccessWarning.TakeBackAsync(http, db, facts, ct);

                    await transaction.CommitAsync(ct);
                }

                // The feed may be off now; a kept copy must not outlive that.
                if (!body.Accepted)
                    http.RequestServices.GetService<PublicCalendarFeedCache>()?.Clear();

                return Results.Ok(await ViewAsync(db, ct));
            })
            .RequiresFlag(ModbotPermissions.Administrator)
            .WithName("SetOutsideRisk")
            .WithSummary("Accept or take back the outside access warning")
            .WithDescription(
                "`accepted: true` accepts the warning, so the features it covers may be turned on. "
                + "`accepted: false` takes it back and turns every one of them off: the MCP server, the "
                + "VRChat proxy, the public calendar feed, Ko-fi, Patreon, the join gate's captcha, the "
                + "Discord account link page and Bluesky sign-in, and clears a public address that is "
                + "not a private one. Paired companions stay; new pairing codes are refused until it "
                + "is accepted again.")
            .Produces<OutsideRiskView>()
            .Produces(StatusCodes.Status403Forbidden);

        return app;
    }

    private static async Task<OutsideRiskView> ViewAsync(ModbotContext db, CancellationToken ct)
    {
        var settings = await db.GetSettingsAsync(ct);
        var paired = await OutsideAccessWarning.AnyPairedAsync(db, ct);

        return new OutsideRiskView(
            OutsideAccessWarning.IsAccepted(settings),
            settings.OutsideAccessAcceptedAt,
            OutsideAccessWarning.Version,
            OutsideAccessWarning.On(settings, paired),
            [.. OutsideAccessList.Warned.Select(feature => feature.Name)]);
    }
}
