using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Discord.Gateway;

namespace Modbot.Discord.Channels;

/// <summary>
/// <see cref="IDiscordChannelActions"/> and <see cref="IDiscordLiveReads"/> through the bot's live
/// session, for the server named in settings.
/// </summary>
/// <remarks>
/// Rate limits are the bot library's own: it queues each request behind Discord's limit and waits a
/// 429 out; nothing here retries one. Modbot sets no limit of its own for Discord (NOT MEASURED).
/// </remarks>
/// <param name="readyGateway">The bot's session while it is ready, or null.</param>
/// <param name="scopes">Opens the database for the one call.</param>
public sealed class DiscordChannelActions(Func<IDiscordGateway?> readyGateway, IServiceScopeFactory scopes)
    : IDiscordChannelActions, IDiscordLiveReads
{
    public Task<DiscordCall<DiscordChannelView>> CreateAsync(DiscordChannelMake make, string reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(make);
        return InServerAsync((gateway, guildId) => gateway.CreateChannelAsync(guildId, make, reason, ct), ct);
    }

    public Task<DiscordCall<DiscordChannelView>> ChangeAsync(
        string channelId, DiscordChannelChange change, string reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return InServerAsync((gateway, guildId) => gateway.ChangeChannelAsync(guildId, channelId, change, reason, ct), ct);
    }

    public Task<DiscordCall<DiscordChannelView>> DeleteAsync(string channelId, string reason, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.DeleteChannelAsync(guildId, channelId, reason, ct), ct);

    public Task<DiscordCall<DiscordChannelView>> SetPermissionsAsync(
        string channelId, IReadOnlyList<DiscordOverwriteSet> set, string reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        return InServerAsync((gateway, guildId) => gateway.SetChannelPermissionsAsync(guildId, channelId, set, reason, ct), ct);
    }

    public Task<DiscordCall<DiscordLiveMessage>> DeleteMessageAsync(
        string channelId, string messageId, string reason, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.DeleteLiveMessageAsync(guildId, channelId, messageId, reason, ct), ct);

    public Task<DiscordCall<DiscordLiveEvent>> DeleteEventAsync(string eventId, string reason, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.DeleteLiveEventAsync(guildId, eventId, reason, ct), ct);

    public Task<DiscordCall<IReadOnlyList<DiscordLiveMessage>>> ReadMessagesAsync(
        string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.ReadLiveMessagesAsync(guildId, channelId, limit, beforeId, afterId, ct), ct);

    public Task<DiscordCall<DiscordLiveMessage>> ReadMessageAsync(string channelId, string messageId, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.ReadLiveMessageAsync(guildId, channelId, messageId, ct), ct);

    public Task<DiscordCall<IReadOnlyList<DiscordLiveEvent>>> ReadEventsAsync(CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.ReadLiveEventsAsync(guildId, ct), ct);

    public Task<DiscordCall<DiscordLiveEvent>> ReadEventAsync(string eventId, CancellationToken ct = default)
        => InServerAsync((gateway, guildId) => gateway.ReadLiveEventAsync(guildId, eventId, ct), ct);

    /// <summary>Runs one call against the server named in settings, or answers why it cannot.</summary>
    private async Task<DiscordCall<T>> InServerAsync<T>(Func<IDiscordGateway, string, Task<DiscordCall<T>>> call, CancellationToken ct)
    {
        if (readyGateway() is not { } gateway)
            return DiscordCall<T>.Offline;

        string? guildId;
        using (var scope = scopes.CreateScope())
        {
            guildId = await scope.ServiceProvider.GetRequiredService<ModbotContext>().Settings
                .AsNoTracking()
                .Select(s => s.DiscordGuildId)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);
        }

        return string.IsNullOrEmpty(guildId)
            ? DiscordCall<T>.NoServer
            : await call(gateway, guildId).ConfigureAwait(false);
    }
}
