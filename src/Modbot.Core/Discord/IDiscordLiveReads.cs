namespace Modbot.Core.Discord;

/// <summary>Who wrote a message: a bot or a person.</summary>
/// <param name="Kind">"bot" or "person".</param>
public sealed record DiscordLiveAuthor(string Kind, string Id, string Name);

/// <summary>One field of an embed.</summary>
/// <param name="Inline">Discord may show it beside the next field.</param>
public sealed record DiscordLiveEmbedField(string Name, string Value, bool Inline);

/// <summary>The line at the foot of an embed.</summary>
public sealed record DiscordLiveEmbedFooter(string? Text, string? IconUrl);

/// <summary>The name at the head of an embed.</summary>
public sealed record DiscordLiveEmbedAuthor(string? Name, string? Url, string? IconUrl);

/// <summary>A picture or video in an embed.</summary>
public sealed record DiscordLiveEmbedMedia(string Url, int? Width, int? Height);

/// <summary>The site an embed comes from.</summary>
public sealed record DiscordLiveEmbedProvider(string? Name, string? Url);

/// <summary>One embed on a message, with every part Discord gives.</summary>
/// <param name="Kind">Discord's own word for it, such as "rich", "link" or "image".</param>
/// <param name="Colour">The stripe down its side as "#rrggbb", or null when it has none.</param>
public sealed record DiscordLiveEmbed(
    string Kind,
    string? Title,
    string? Description,
    string? Url,
    string? Colour,
    DateTimeOffset? Timestamp,
    DiscordLiveEmbedFooter? Footer,
    DiscordLiveEmbedAuthor? Author,
    DiscordLiveEmbedMedia? Image,
    DiscordLiveEmbedMedia? Thumbnail,
    DiscordLiveEmbedMedia? Video,
    DiscordLiveEmbedProvider? Provider,
    IReadOnlyList<DiscordLiveEmbedField> Fields);

/// <summary>A file attached to a message.</summary>
/// <param name="Size">In bytes.</param>
public sealed record DiscordLiveAttachment(
    string Name,
    string Url,
    long Size,
    string? ContentType,
    int? Width,
    int? Height);

/// <summary>An emoji: a unicode one (no <paramref name="Id"/>) or one of a server's own.</summary>
public sealed record DiscordLiveEmoji(string Name, string? Id, bool Animated);

/// <summary>An emoji people reacted with, and how many did.</summary>
public sealed record DiscordLiveReaction(DiscordLiveEmoji Emoji, int Count);

/// <summary>A sticker on a message.</summary>
/// <param name="Format">"png", "apng", "lottie", "gif" or "none".</param>
public sealed record DiscordLiveSticker(string Id, string Name, string Format);

/// <summary>Who a message pings.</summary>
public sealed record DiscordLiveMentions(
    IReadOnlyList<string> UserIds,
    IReadOnlyList<string> RoleIds,
    IReadOnlyList<string> ChannelIds,
    bool Everyone);

/// <summary>The message a message answers or forwards.</summary>
/// <param name="Kind">"reply" or "forward".</param>
public sealed record DiscordLiveReplyTo(string Kind, string? MessageId, string? ChannelId);

/// <summary>The thread started from a message.</summary>
public sealed record DiscordLiveThread(string Id, string Name);

/// <summary>One choice of a menu on a message.</summary>
public sealed record DiscordLiveMenuOption(string Label, string Value, string? Description, DiscordLiveEmoji? Emoji, bool IsDefault);

/// <summary>
/// One part of a message's controls: a row, a button, a menu, or another kind Discord adds. A row holds
/// the buttons or menu in <paramref name="Components"/>; the other fields are null where they do not apply.
/// </summary>
/// <param name="Kind">"row", "button", "menu", or the type's own name in lower camel case for any other.</param>
/// <param name="Style">A button's style: "primary", "secondary", "success", "danger", "link" or "premium".</param>
/// <param name="CustomId">The id Discord sends back when someone uses it; null for a link button.</param>
public sealed record DiscordLiveComponent(
    string Kind,
    string? Label,
    string? Style,
    DiscordLiveEmoji? Emoji,
    string? Url,
    string? CustomId,
    bool? Disabled,
    string? Placeholder,
    int? MinValues,
    int? MaxValues,
    IReadOnlyList<DiscordLiveMenuOption> Options,
    IReadOnlyList<DiscordLiveComponent> Components);

/// <summary>A message read from Discord just now, with every part Discord gives.</summary>
/// <param name="Text">Empty when the message has no text, or the bot's Message Content intent is off.</param>
/// <param name="EditedAt">When the text was last changed, or null if never.</param>
/// <param name="Link">The message's own address in Discord.</param>
/// <param name="Kind">Discord's message type in lower camel case: "default", "reply", "guildMemberJoin" and so on.</param>
/// <param name="Flags">Discord's message flags in lower camel case, such as "suppressEmbeds"; empty when none.</param>
/// <param name="ReplyTo">Set when the message answers or forwards another.</param>
/// <param name="Thread">Set when a thread was started from the message.</param>
/// <param name="Components">The message's buttons and menus, as rows.</param>
public sealed record DiscordLiveMessage(
    string Id,
    string ChannelId,
    DiscordLiveAuthor Author,
    string Text,
    IReadOnlyList<DiscordLiveEmbed> Embeds,
    IReadOnlyList<DiscordLiveAttachment> Attachments,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    string Link,
    string Kind,
    IReadOnlyList<string> Flags,
    bool Pinned,
    DiscordLiveReplyTo? ReplyTo,
    DiscordLiveMentions Mentions,
    IReadOnlyList<DiscordLiveReaction> Reactions,
    IReadOnlyList<DiscordLiveSticker> Stickers,
    DiscordLiveThread? Thread,
    IReadOnlyList<DiscordLiveComponent> Components);

/// <summary>How a scheduled event repeats, as Discord holds it.</summary>
/// <param name="Frequency">"yearly", "monthly", "weekly" or "daily".</param>
/// <param name="Interval">Every this many of the frequency.</param>
/// <param name="Weekdays">Days of the week, "monday" to "sunday"; empty when not set.</param>
/// <param name="NthWeekdays">A day in a week of the month, such as the second Tuesday.</param>
/// <param name="Months">1 to 12; empty when not set.</param>
/// <param name="MonthDays">1 to 31; empty when not set.</param>
/// <param name="YearDays">1 to 366; empty when not set.</param>
/// <param name="Count">How many times it repeats, or null.</param>
public sealed record DiscordLiveRepeat(
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string Frequency,
    int Interval,
    IReadOnlyList<string> Weekdays,
    IReadOnlyList<DiscordLiveNthWeekday> NthWeekdays,
    IReadOnlyList<int> Months,
    IReadOnlyList<int> MonthDays,
    IReadOnlyList<int> YearDays,
    int? Count);

/// <summary>A day in a week of the month.</summary>
/// <param name="Week">1 to 5, where 5 is the last.</param>
public sealed record DiscordLiveNthWeekday(int Week, string Day);

/// <summary>One of the server's scheduled events as Discord holds it.</summary>
/// <param name="Status">"scheduled", "active", "completed" or "cancelled".</param>
/// <param name="PlaceKind">"channel" (a voice or stage channel), "location" (words), or null.</param>
/// <param name="MadeBy">One of <see cref="DiscordEventMakers"/>; a person is never named.</param>
/// <param name="BotName">The bot's or app's name when <paramref name="MadeBy"/> is a bot or Modbot.</param>
/// <param name="Ours">Modbot's own bot made it.</param>
/// <param name="Kind">"stage", "voice" or "external" (a place in words); "none" if Discord gives none.</param>
/// <param name="Privacy">"public" or "private" (only the server's members can see it).</param>
/// <param name="CoverImageUrl">The cover picture's address, or null when it has none.</param>
/// <param name="InterestedCount">How many people marked themselves interested, or null when Discord does not say.</param>
/// <param name="Repeat">How it repeats, or null when it happens once.</param>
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
    string Link,
    string Kind,
    string Privacy,
    string? CoverImageUrl,
    int? InterestedCount,
    DiscordLiveRepeat? Repeat);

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
