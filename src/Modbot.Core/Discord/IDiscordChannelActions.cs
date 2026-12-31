namespace Modbot.Core.Discord;

/// <summary>How a call to Discord through the bot ended.</summary>
public enum DiscordCallStatus
{
    /// <summary>It went through.</summary>
    Done,

    /// <summary>The bot has no session, so nothing was tried.</summary>
    BotOffline,

    /// <summary>No Discord server is set in settings.</summary>
    NoServer,

    /// <summary>The server, channel, message, role or member is not there.</summary>
    NotFound,

    /// <summary>Discord refused because the bot lacks a permission, named in the error.</summary>
    MissingPermission,

    /// <summary>A category still holds channels; they are named in <see cref="DiscordCall{T}.Contents"/>.</summary>
    NotEmpty,

    /// <summary>What was asked for makes no sense for that channel (a topic on a voice channel).</summary>
    Invalid,

    /// <summary>Discord or the bot could not do it.</summary>
    Failed,
}

/// <summary>What one call to Discord came to, with its result when it went through.</summary>
/// <param name="Contents">For <see cref="DiscordCallStatus.NotEmpty"/>, the names of what is still in the category.</param>
public sealed record DiscordCall<T>(
    DiscordCallStatus Status,
    T? Value = default,
    string? Error = null,
    IReadOnlyList<string>? Contents = null)
{
    public bool Done => Status == DiscordCallStatus.Done;

    public static DiscordCall<T> Offline { get; } = new(DiscordCallStatus.BotOffline, Error: "The Discord bot is not connected.");

    public static DiscordCall<T> NoServer { get; } = new(DiscordCallStatus.NoServer, Error: "No Discord server is set.");

    public static DiscordCall<T> Ok(T value) => new(DiscordCallStatus.Done, value);

    public static DiscordCall<T> Missing(string error) => new(DiscordCallStatus.NotFound, Error: error);

    public static DiscordCall<T> Refused(string error) => new(DiscordCallStatus.MissingPermission, Error: error);

    public static DiscordCall<T> Bad(string error) => new(DiscordCallStatus.Invalid, Error: error);

    public static DiscordCall<T> Failed(string error) => new(DiscordCallStatus.Failed, Error: error);

    public static DiscordCall<T> Holds(string error, IReadOnlyList<string> contents)
        => new(DiscordCallStatus.NotEmpty, Error: error, Contents: contents);
}

/// <summary>One role's or member's own settings on a channel, with the permission names Discord uses.</summary>
/// <param name="Target">"role" or "member".</param>
public sealed record DiscordOverwriteView(string Target, string Id, IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

/// <summary>A channel or category as Discord holds it after a call.</summary>
/// <param name="Kind">One of <c>DiscordChannelTypes</c>.</param>
/// <param name="ParentId">The category it sits under, or null.</param>
/// <param name="Topic">The topic, or null for a kind that has none.</param>
public sealed record DiscordChannelView(
    string Id,
    string Name,
    string Kind,
    string? ParentId,
    string? Topic,
    int Position,
    string Link,
    IReadOnlyList<DiscordOverwriteView> Overwrites);

/// <summary>A channel or category to make. <see cref="Kind"/> is one of <c>DiscordChannelTypes</c>.</summary>
public sealed record DiscordChannelMake(string Name, string Kind, string? ParentId, string? Topic, int? Position);

/// <summary>
/// What to change on a channel; a null field is left alone. <see cref="NoParent"/> takes it out of its category.
/// </summary>
public sealed record DiscordChannelChange(string? Name, string? ParentId, bool NoParent, string? Topic, int? Position);

/// <summary>One role's or member's settings on a channel: the permission bits allowed and the ones denied.</summary>
/// <param name="Target">"role" or "member".</param>
public sealed record DiscordOverwriteSet(string Target, string Id, long Allow, long Deny)
{
    public const string Role = "role";

    public const string Member = "member";
}

/// <summary>
/// What the API does with the Discord server's channels and categories: make, change, move and
/// delete them, and set who can see and use them. Every call goes through the connected bot.
/// </summary>
/// <remarks>
/// <para>
/// In Core so the API can ask without depending on the bot, as it does through
/// <see cref="IDiscordInviteActions"/>. Each is made at once, so the person sees whether it worked.
/// </para>
/// <para>
/// Rate limits: Discord's REST limits are handled by the bot library, which queues a request behind
/// the limit and waits a 429 out; nothing here retries one. Modbot sets no limit of its own for
/// Discord (the rate limit options are VRChat's): NOT MEASURED, so each call is one request, or one
/// per overwrite for the permissions.
/// </para>
/// </remarks>
public interface IDiscordChannelActions
{
    /// <summary>Makes a channel or category. Needs Manage Channels.</summary>
    Task<DiscordCall<DiscordChannelView>> CreateAsync(DiscordChannelMake make, string reason, CancellationToken ct = default);

    /// <summary>Renames a channel, moves it or changes its topic. Needs Manage Channels.</summary>
    Task<DiscordCall<DiscordChannelView>> ChangeAsync(string channelId, DiscordChannelChange change, string reason, CancellationToken ct = default);

    /// <summary>Deletes a channel, or a category that is empty. Needs Manage Channels.</summary>
    Task<DiscordCall<DiscordChannelView>> DeleteAsync(string channelId, string reason, CancellationToken ct = default);

    /// <summary>
    /// Makes the channel's own role and member settings exactly <paramref name="set"/>: each is set, and
    /// any other the channel had is removed. Needs Manage Roles.
    /// </summary>
    Task<DiscordCall<DiscordChannelView>> SetPermissionsAsync(
        string channelId, IReadOnlyList<DiscordOverwriteSet> set, string reason, CancellationToken ct = default);

    /// <summary>
    /// Deletes one message of a channel and answers with the message as it was just before. Needs
    /// Manage Messages in the channel.
    /// </summary>
    Task<DiscordCall<DiscordLiveMessage>> DeleteMessageAsync(
        string channelId, string messageId, string reason, CancellationToken ct = default);

    /// <summary>
    /// Deletes one scheduled event of the server, whoever made it, and answers with the event as it was
    /// just before. Needs Manage Events.
    /// </summary>
    Task<DiscordCall<DiscordLiveEvent>> DeleteEventAsync(string eventId, string reason, CancellationToken ct = default);
}

/// <summary>A process with no Discord bot. Every action answers that the bot is not connected.</summary>
public sealed class NoDiscordChannelActions : IDiscordChannelActions
{
    public Task<DiscordCall<DiscordChannelView>> CreateAsync(DiscordChannelMake make, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordChannelView>.Offline);

    public Task<DiscordCall<DiscordChannelView>> ChangeAsync(string channelId, DiscordChannelChange change, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordChannelView>.Offline);

    public Task<DiscordCall<DiscordChannelView>> DeleteAsync(string channelId, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordChannelView>.Offline);

    public Task<DiscordCall<DiscordChannelView>> SetPermissionsAsync(
        string channelId, IReadOnlyList<DiscordOverwriteSet> set, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordChannelView>.Offline);

    public Task<DiscordCall<DiscordLiveMessage>> DeleteMessageAsync(
        string channelId, string messageId, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordLiveMessage>.Offline);

    public Task<DiscordCall<DiscordLiveEvent>> DeleteEventAsync(string eventId, string reason, CancellationToken ct = default)
        => Task.FromResult(DiscordCall<DiscordLiveEvent>.Offline);
}
