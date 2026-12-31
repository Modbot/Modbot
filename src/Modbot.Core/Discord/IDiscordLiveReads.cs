namespace Modbot.Core.Discord;

/// <summary>Who wrote a message: a bot or a person.</summary>
/// <param name="Kind">"bot" or "person".</param>
public sealed record DiscordLiveAuthor(string Kind, string Id, string Name);

/// <summary>One field of an embed.</summary>
public sealed record DiscordLiveEmbedField(string Name, string Value);

/// <summary>One embed on a message.</summary>
public sealed record DiscordLiveEmbed(string? Title, string? Description, string? Url, IReadOnlyList<DiscordLiveEmbedField> Fields);

/// <summary>A file attached to a message.</summary>
public sealed record DiscordLiveAttachment(string Name, string Url);

/// <summary>A message read from Discord just now.</summary>
/// <param name="Text">Empty when the message has no text, or the bot's Message Content intent is off.</param>
/// <param name="EditedAt">When the text was last changed, or null if never.</param>
/// <param name="Link">The message's own address in Discord.</param>
public sealed record DiscordLiveMessage(
    string Id,
    string ChannelId,
    DiscordLiveAuthor Author,
    string Text,
    IReadOnlyList<DiscordLiveEmbed> Embeds,
    IReadOnlyList<DiscordLiveAttachment> Attachments,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    string Link);

/// <summary>One of the server's scheduled events as Discord holds it.</summary>
/// <param name="Status">"scheduled", "active", "completed" or "cancelled".</param>
/// <param name="PlaceKind">"channel" (a voice or stage channel), "location" (words), or null.</param>
/// <param name="MadeBy">One of <see cref="DiscordEventMakers"/>; a person is never named.</param>
/// <param name="BotName">The bot's or app's name when <paramref name="MadeBy"/> is a bot or Modbot.</param>
/// <param name="Ours">Modbot's own bot made it.</param>
public sealed record DiscordLiveEvent(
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
    string Link);

/// <summary>
/// Reads from the Discord server that go to Discord each time: a channel's messages and the
/// server's scheduled events. Nothing here changes anything.
/// </summary>
/// <remarks>
/// In Core so the API can ask without depending on the bot. Rate limits are the bot library's own,
/// as for <see cref="IDiscordChannelActions"/>; Modbot sets none of its own (NOT MEASURED).
/// </remarks>
public interface IDiscordLiveReads
{
    /// <summary>
    /// One page of a channel's messages, newest first. Needs View Channel and Read Message History
    /// in the channel.
    /// </summary>
    /// <param name="limit">1 to 100.</param>
    /// <param name="beforeId">Only messages older than this one.</param>
    /// <param name="afterId">Only messages newer than this one.</param>
    Task<DiscordCall<IReadOnlyList<DiscordLiveMessage>>> ReadMessagesAsync(
        string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct = default);

    /// <summary>One message of a channel.</summary>
    Task<DiscordCall<DiscordLiveMessage>> ReadMessageAsync(string channelId, string messageId, CancellationToken ct = default);

    /// <summary>The server's scheduled events, whoever made them.</summary>
    Task<DiscordCall<IReadOnlyList<DiscordLiveEvent>>> ReadEventsAsync(CancellationToken ct = default);

    /// <summary>One of the server's scheduled events.</summary>
    Task<DiscordCall<DiscordLiveEvent>> ReadEventAsync(string eventId, CancellationToken ct = default);
}

/// <summary>A process with no Discord bot. Every read answers that the bot is not connected.</summary>
public sealed class NoDiscordLiveReads : IDiscordLiveReads
{
    public Task<DiscordCall<IReadOnlyList<DiscordLiveMessage>>> ReadMessagesAsync(
        string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<IReadOnlyList<DiscordLiveMessage>>.Offline);

    public Task<DiscordCall<DiscordLiveMessage>> ReadMessageAsync(string channelId, string messageId, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordLiveMessage>.Offline);

    public Task<DiscordCall<IReadOnlyList<DiscordLiveEvent>>> ReadEventsAsync(CancellationToken ct = default)
        => Task.FromResult(DiscordCall<IReadOnlyList<DiscordLiveEvent>>.Offline);

    public Task<DiscordCall<DiscordLiveEvent>> ReadEventAsync(string eventId, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordLiveEvent>.Offline);
}
