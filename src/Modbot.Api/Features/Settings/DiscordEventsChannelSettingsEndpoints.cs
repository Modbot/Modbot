using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Settings;

/// <summary>The events channel, as stored.</summary>
/// <param name="ChannelId">The channel a new calendar event starts with for its channel post. Null means none.</param>
public sealed record DiscordEventsChannelSettingsResponse(string? ChannelId);

/// <param name="ChannelId">Null or empty for none.</param>
public sealed record DiscordEventsChannelSettingsUpdate(string? ChannelId);

/// <summary>
/// Settings → Discord → Events channel: the channel a new calendar event starts with for its channel
/// post. Each event keeps the channel it was saved with, so changing this moves no event already made.
/// </summary>
public static class DiscordEventsChannelSettingsEndpoints
{
    public static IEndpointRouteBuilder MapDiscordEventsChannelSettings(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/discord-events-channel").WithTags("Settings");

        group.MapGet("", async ([FromServices] ModbotContext db, CancellationToken ct)
                => Results.Ok(View(await db.GetSettingsAsync(ct))))
            .WithName("GetDiscordEventsChannelSettings")
            .WithSummary("Get events channel")
            .WithDescription("The channel a new calendar event starts with for its channel post. Empty means none.")
            .Produces<DiscordEventsChannelSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] DiscordEventsChannelSettingsUpdate body,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var settings = await db.GetSettingsAsync(ct);
                var channel = string.IsNullOrWhiteSpace(body.ChannelId) ? null : body.ChannelId.Trim();

                var change = new SettingsChange("discordEventsChannel")
                    .Field("channelId", settings.EventsChannelId, channel);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                settings.EventsChannelId = channel;

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(View(settings));
            })
            .WithName("SetDiscordEventsChannelSettings")
            .WithSummary("Update events channel")
            .WithDescription("Save the channel a new calendar event starts with for its channel post. Empty for none. Events already made keep their own channel.")
            .Produces<DiscordEventsChannelSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        return app;
    }

    private static DiscordEventsChannelSettingsResponse View(Core.Data.Entities.Settings settings)
        => new(settings.EventsChannelId);
}
