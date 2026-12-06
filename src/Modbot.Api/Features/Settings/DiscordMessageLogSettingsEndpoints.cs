using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Settings;

/// <summary>The message log's settings, as stored.</summary>
/// <param name="ChannelId">The staff channel edits and deletes are posted in. Null means nothing is posted.</param>
public sealed record DiscordMessageLogSettingsResponse(string? ChannelId);

/// <param name="ChannelId">Null or empty for none.</param>
public sealed record DiscordMessageLogSettingsUpdate(string? ChannelId);

/// <summary>
/// Settings → Discord → Message log: the staff channel where Modbot posts a Discord message's edit
/// (old and new text) and delete (author, channel, text, and who removed it when Discord says).
/// </summary>
public static class DiscordMessageLogSettingsEndpoints
{
    public static IEndpointRouteBuilder MapDiscordMessageLogSettings(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/discord-message-log").WithTags("Settings");

        group.MapGet("", async ([FromServices] ModbotContext db, CancellationToken ct)
                => Results.Ok(View(await db.GetSettingsAsync(ct))))
            .WithName("GetDiscordMessageLogSettings")
            .WithSummary("Get message log settings")
            .WithDescription("The staff channel where Discord message edits and deletes are posted. Empty means nothing is posted.")
            .Produces<DiscordMessageLogSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] DiscordMessageLogSettingsUpdate body,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var settings = await db.GetSettingsAsync(ct);
                var channel = string.IsNullOrWhiteSpace(body.ChannelId) ? null : body.ChannelId.Trim();

                var change = new SettingsChange("discordMessageLog")
                    .Field("channelId", settings.DiscordMessageLogChannelId, channel);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                settings.DiscordMessageLogChannelId = channel;

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(View(settings));
            })
            .WithName("SetDiscordMessageLogSettings")
            .WithSummary("Update message log settings")
            .WithDescription("Save the staff channel Discord message edits and deletes are posted in. Empty turns the log off. Channels no staff role can see into are never posted from.")
            .Produces<DiscordMessageLogSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        return app;
    }

    private static DiscordMessageLogSettingsResponse View(Core.Data.Entities.Settings settings)
        => new(settings.DiscordMessageLogChannelId);
}
