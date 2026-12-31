using System.Globalization;
using System.Net;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using Modbot.Core.Logging;
using Modbot.Core.Time;
using Modbot.Discord.Messages;
using ChannelViewOverwrites = Modbot.Core.Data.Entities.ChannelViewOverwrites;
using DiscordChannelTypes = Modbot.Core.Data.Entities.DiscordChannelTypes;
using Serilog;
using Serilog.Events;

namespace Modbot.Discord.Gateway;

/// <summary>
/// <see cref="IDiscordGateway"/> over Discord.Net's socket client.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Why Discord.Net.</strong> It is the longest-lived and most widely used .NET library for
/// Discord, which matters for a project meant to be picked up by other people: a future
/// contributor is likelier to have seen it. Only the WebSocket package is referenced -- slash
/// commands, embeds and one channel to post to need the socket client and the REST client it
/// carries, and none of the text-command or interaction frameworks.
/// </para>
/// <para>
/// <strong>Intents.</strong> <see cref="Intents"/>. Two are privileged and must be switched on in
/// the Developer Portal under Bot, Privileged Gateway Intents: Message Content, because messages
/// are stored in full (M5 spec §5.1), and Server Members, for joins, leaves and role changes.
/// Discord refuses the whole session when one is off (close code 4014) without saying which, so
/// the application's own flags are read to name them on the Health page, and the bot connects
/// again without them (<see cref="DiscordGatewayOptions"/>).
/// </para>
/// <para>
/// <strong>Threading.</strong> The library raises events on its gateway task and complains when a
/// handler holds it for more than a few seconds. Every handler here hands the work to the thread
/// pool at once, so a slow database query answers late rather than stalling the heartbeat.
/// </para>
/// </remarks>
public sealed partial class DiscordNetGateway : IDiscordGateway
{
    /// <summary>
    /// What the session asks Discord for. The server: channels, roles, slash commands. Messages and
    /// their text. Members, with their bans and timeouts. Voice, for voice sessions.
    /// </summary>
    public const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.GuildMessages
        | GatewayIntents.MessageContent
        | GatewayIntents.GuildMembers
        | GatewayIntents.GuildVoiceStates
        | GatewayIntents.GuildBans

        // Reactions, for giveaways people enter by reacting (giveaways design §4.2). Not
        // privileged, so it needs nothing switched on in the Developer Portal.
        | GatewayIntents.GuildMessageReactions

        // Invites being made and going, for invite tracking. Not privileged either.
        | GatewayIntents.GuildInvites;

    private readonly DiscordSocketClient _client;
    private readonly ILogger _log;

    /// <summary>VRChat's pictures, for an event cover linked from VRChat. Null in a host without the VRChat side.</summary>
    private readonly Core.Files.IPictures? _pictures;

    /// <summary>What this session asked for: <see cref="Intents"/>, less any refused before.</summary>
    private readonly GatewayIntents _intents;

    /// <summary>The one server this session answers commands in (<see cref="DiscordGatewayOptions.GuildId"/>).</summary>
    private readonly string? _guildId;

    private volatile DiscordGatewayState _state = DiscordGatewayState.Disconnected;

    /// <summary>Whether this session has been ready at least once, so a later connect is a resume.</summary>
    private volatile bool _sessionReady;

    /// <summary>Where a public answer last went in each channel, for commands that limit them.</summary>
    private readonly PublicReplyWindow _publicReplies = new();

    private readonly IModbotClock _clock;

    public DiscordNetGateway(
        DiscordGatewayOptions? options = null,
        ILogger? log = null,
        Core.Files.IPictures? pictures = null,
        IModbotClock? clock = null)
    {
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Discord);
        _pictures = pictures;
        _clock = clock ?? new SystemModbotClock();

        options ??= new DiscordGatewayOptions();
        _intents = IntentsFor(options);
        _guildId = options.GuildId;

        _client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = _intents,
            AlwaysDownloadUsers = false,
            MessageCacheSize = 0,
            LogGatewayIntentWarnings = false,
            LogLevel = LogSeverity.Info,
        });

        _client.Log += OnLog;
        _client.Connected += OnConnected;
        _client.Ready += OnReady;
        _client.Disconnected += OnDisconnected;
        _client.SlashCommandExecuted += OnSlashCommand;
        _client.ButtonExecuted += OnButton;
        _client.SelectMenuExecuted += OnButton;
        _client.UserCommandExecuted += OnUserCommand;
        _client.MessageCommandExecuted += OnMessageCommand;
        _client.ModalSubmitted += OnFormSubmitted;
        _client.AutocompleteExecuted += OnSuggestionAsked;

        _client.ChannelCreated += OnChannelCreated;
        _client.ChannelUpdated += OnChannelUpdated;
        _client.ChannelDestroyed += OnChannelDestroyed;
        _client.RoleCreated += OnRoleCreated;
        _client.RoleUpdated += OnRoleUpdated;
        _client.RoleDeleted += OnRoleDeleted;
        _client.GuildUpdated += OnGuildUpdated;
        _client.GuildMemberUpdated += OnGuildMemberUpdated;
        _client.UserJoined += OnUserJoined;
        _client.InviteCreated += OnInviteCreated;
        _client.InviteDeleted += OnInviteDeleted;

        _client.MessageReceived += OnMessageReceived;
        _client.MessageUpdated += OnMessageUpdated;
        _client.MessageDeleted += OnMessageDeleted;
        _client.MessagesBulkDeleted += OnMessagesBulkDeleted;

        _client.ReactionAdded += OnReactionAdded;
        _client.ReactionRemoved += OnReactionRemoved;

        _client.UserLeft += OnUserLeft;
        _client.UserBanned += OnUserBanned;
        _client.UserUnbanned += OnUserUnbanned;
        _client.UserVoiceStateUpdated += OnVoiceStateUpdated;
        _client.AuditLogCreated += OnAuditLogCreated;
    }

    public DiscordGatewayState State => _state;

    public string? BotUserId => _client.CurrentUser is { } me ? Text(me.Id) : null;

    public string? GuildOwnerId(string guildId)
        => ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && _client.GetGuild(id) is { } guild
            ? Text(guild.OwnerId)
            : null;

    public event Func<DiscordMemberJoin, Task>? MemberJoined;

    public event Func<string, DiscordChannelSnapshot, Task>? ChannelChanged;

    public event Func<string, string, Task>? ChannelRemoved;

    public event Func<string, Task>? ServerChanged;

    public event Func<Task>? Ready;

    public event Func<Task>? Resumed;

    public event Func<DiscordDisconnect, Task>? Disconnected;

    public event Func<DiscordCommandCall, Task>? CommandReceived;

    public event Func<DiscordButtonPress, Task>? ButtonPressed;

    public event Func<DiscordSuggestionAsk, Task>? SuggestionAsked;

    public event Func<DiscordMessageSnapshot, Task>? MessageReceived;

    public event Func<DiscordMessageSnapshot, Task>? MessageEdited;

    public event Func<string, string, IReadOnlyList<string>, Task>? MessagesDeleted;

    public async Task ConnectAsync(string token, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        _state = DiscordGatewayState.Connecting;

        try
        {
            await _client.LoginAsync(TokenType.Bot, token).ConfigureAwait(false);
            await _client.StartAsync().ConfigureAwait(false);
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.Unauthorized)
        {
            _state = DiscordGatewayState.Disconnected;
            throw new InvalidOperationException("Discord rejected the bot token.", e);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _state = DiscordGatewayState.Disconnected;
            throw new InvalidOperationException($"Could not sign in to Discord: {e.Message}", e);
        }
    }

    public async Task<int> RegisterGuildCommandsAsync(
        string guildId, IReadOnlyList<DiscordCommandDefinition> commands, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(commands);

        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            throw new InvalidOperationException("The guild id is not a Discord server id. It should be a long number.");

        var guild = _client.GetGuild(id)
            ?? throw new InvalidOperationException(
                "The bot is not in that server. Invite it with the link from the Developer Portal, "
                + "then check the guild id.");

        var properties = commands.Select(ToProperties).ToArray();

        var registered = await guild.BulkOverwriteApplicationCommandAsync(properties).ConfigureAwait(false);

        // Kept so a command's reply can be read off its definition before it is acknowledged.
        _registered = commands;
        return registered.Count;
    }

    /// <summary>The commands last registered, which say who sees each one's answer.</summary>
    private volatile IReadOnlyList<DiscordCommandDefinition> _registered = [];

    public Task<DiscordPostOutcome> PostAsync(
        string channelId, IReadOnlyList<DiscordEmbedContent> embeds, CancellationToken ct) =>
        PostAsync(channelId, text: null, embeds, links: null, ct);

    public Task<DiscordPostOutcome> PostAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        CancellationToken ct) =>
        PostAsync(channelId, text, embeds, links, pictures: null, ct);

    public Task<DiscordPostOutcome> PostAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        CancellationToken ct) =>
        PostAsync(channelId, text, embeds, links, pictures, actions: null, ct);

    public Task<DiscordPostOutcome> PostAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);

        return InChannelAsync(channelId, pictures is { Count: > 0 } ? ChannelNeed.PostWithPictures : ChannelNeed.Post, async channel =>
        {
            var built = embeds.Select(ToEmbed).ToArray();
            var buttons = Buttons(links, actions) is { Components.Count: > 0 } b ? b : null;

            // Names inside an embed never ping anybody, even one that happens to read like @here,
            // and neither does the operator's own line above it.
            IUserMessage sent;

            if (Files(pictures) is { Count: > 0 } files)
            {
                try
                {
                    sent = await channel.SendFilesAsync(
                            attachments: files,
                            text: text,
                            embeds: built,
                            allowedMentions: AllowedMentions.None,
                            components: buttons)
                        .ConfigureAwait(false);
                }
                finally
                {
                    foreach (var file in files)
                        file.Dispose();
                }
            }
            else
            {
                sent = await channel.SendMessageAsync(
                        text: text,
                        embeds: built,
                        allowedMentions: AllowedMentions.None,
                        components: buttons)
                    .ConfigureAwait(false);
            }

            return DiscordPostOutcome.Posted(
                sent.Id.ToString(CultureInfo.InvariantCulture));
        });
    }

    public Task<DiscordPostOutcome> PostMentioningRoleAsync(
        string channelId,
        string roleId,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        CancellationToken ct) =>
        PostMentioningRoleAsync(channelId, roleId, embeds, links, pictures, actions: null, ct);

    public Task<DiscordPostOutcome> PostMentioningRoleAsync(
        string channelId,
        string roleId,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);

        if (!ulong.TryParse(roleId, NumberStyles.None, CultureInfo.InvariantCulture, out var role))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord role id.", permanent: true));

        return InChannelAsync(channelId, pictures is { Count: > 0 } ? ChannelNeed.PostWithPictures : ChannelNeed.Post, async channel =>
        {
            var built = embeds.Select(ToEmbed).ToArray();
            var buttons = Buttons(links, actions) is { Components.Count: > 0 } b ? b : null;

            // The one role, and nothing else the embeds or the text happen to contain. @everyone's id
            // is the server's: asked for that, nobody is pinged at all.
            var everyone = channel is IGuildChannel inServer && inServer.GuildId == role;
            var mentions = everyone ? AllowedMentions.None : new AllowedMentions { RoleIds = [role] };
            var text = $"<@&{Text(role)}>";

            IUserMessage sent;

            if (Files(pictures) is { Count: > 0 } files)
            {
                try
                {
                    sent = await channel.SendFilesAsync(
                            attachments: files,
                            text: text,
                            embeds: built,
                            allowedMentions: mentions,
                            components: buttons)
                        .ConfigureAwait(false);
                }
                finally
                {
                    foreach (var file in files)
                        file.Dispose();
                }
            }
            else
            {
                sent = await channel.SendMessageAsync(
                        text: text,
                        embeds: built,
                        allowedMentions: mentions,
                        components: buttons)
                    .ConfigureAwait(false);
            }

            return DiscordPostOutcome.Posted(Text(sent.Id));
        });
    }

    public Task<DiscordPostOutcome> EditAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        CancellationToken ct) =>
        EditAsync(channelId, messageId, text, embeds, links, pictures: null, ct);

    public Task<DiscordPostOutcome> EditAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        CancellationToken ct) =>
        EditAsync(channelId, messageId, text, writeText: true, embeds, links, pictures, actions: null, ct);

    public Task<DiscordPostOutcome> EditAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct) =>
        EditAsync(channelId, messageId, text, writeText: true, embeds, links, pictures, actions, ct);

    public Task<DiscordPostOutcome> FoldRepeatAsync(
        string channelId,
        string messageId,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct) =>
        EditAsync(channelId, messageId, text: null, writeText: false, embeds, links, pictures, actions, ct);

    public Task<DiscordPostOutcome> PostMenuAsync(
        string channelId,
        string text,
        IReadOnlyList<DiscordActionButton> buttons,
        DiscordSelectMenu? select,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(buttons);

        return InChannelAsync(channelId, ChannelNeed.PostText, async channel =>
        {
            var sent = await channel.SendMessageAsync(
                    text: text,
                    allowedMentions: AllowedMentions.None,
                    components: Menu(buttons, select))
                .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(sent.Id));
        });
    }

    public Task<DiscordPostOutcome> EditMenuAsync(
        string channelId,
        string messageId,
        string text,
        IReadOnlyList<DiscordActionButton> buttons,
        DiscordSelectMenu? select,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(buttons);

        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Edit, async channel =>
        {
            if (await channel.GetMessageAsync(message).ConfigureAwait(false) is not IUserMessage mine)
            {
                return DiscordPostOutcome.Failed(
                    "That message is gone, or was not posted by the bot.", permanent: true, notFound: true);
            }

            await mine.ModifyAsync(m =>
            {
                m.Content = text;
                m.AllowedMentions = AllowedMentions.None;

                // Always set, so a menu that changed from buttons to a list loses the buttons.
                m.Components = Menu(buttons, select);
            }).ConfigureAwait(false);

            return DiscordPostOutcome.Posted(messageId);
        });
    }

    /// <param name="writeText">
    /// False for a repeat folded into a card: the message's text is not written, and a message that
    /// has any -- the line saying somebody acted on the card -- is refused and left alone.
    /// </param>
    private Task<DiscordPostOutcome> EditAsync(
        string channelId,
        string messageId,
        string? text,
        bool writeText,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);

        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
        {
            return Task.FromResult(DiscordPostOutcome.Failed(
                "That is not a Discord message id.", permanent: true));
        }

        return InChannelAsync(channelId, pictures is { Count: > 0 } ? ChannelNeed.EditWithPictures : ChannelNeed.Edit, async channel =>
        {
            // Only messages the bot itself sent can be edited, which is what this is for; anything
            // else comes back as a permanent failure and the caller forgets the id.
            if (await channel.GetMessageAsync(message).ConfigureAwait(false) is not IUserMessage mine)
            {
                return DiscordPostOutcome.Failed(
                    "That message is gone, or was not posted by the bot.", permanent: true, notFound: true);
            }

            // Somebody acted on this card since it was posted (its line is the message's text):
            // a repeat is not written into it, so the line and the buttons it took away stay as
            // they are.
            if (!writeText && !string.IsNullOrEmpty(mine.Content))
                return DiscordPostOutcome.Failed("Somebody acted on that card.", permanent: true);

            var files = pictures is null ? null : Files(pictures);

            try
            {
                await mine.ModifyAsync(m =>
                {
                    if (writeText)
                        m.Content = text;

                    m.Embeds = embeds.Select(ToEmbed).ToArray();
                    m.AllowedMentions = AllowedMentions.None;

                    // Always set, so an edit with no buttons takes away the ones the message had.
                    m.Components = Buttons(links, actions);

                    // Left alone when the caller sent no list at all, which is what keeps the
                    // picture a rewritten card already paid for.
                    if (files is not null)
                        m.Attachments = files;
                }).ConfigureAwait(false);
            }
            finally
            {
                foreach (var file in files ?? [])
                    file.Dispose();
            }

            return DiscordPostOutcome.Posted(messageId);
        });
    }

    /// <summary>
    /// The library's file objects for the pictures a message carries, at most as many as Discord
    /// accepts and never two by the same name.
    /// </summary>
    /// <remarks>
    /// Discord answers a message with an eleventh file by refusing the whole message, and the
    /// cards are built by separate pieces that do not know what the others asked for, so the cap
    /// is held here rather than trusted to every caller.
    /// </remarks>
    private static List<FileAttachment> Files(IReadOnlyList<DiscordPicture>? pictures)
    {
        var files = new List<FileAttachment>();

        if (pictures is null)
            return files;

        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var picture in pictures)
        {
            if (picture.Bytes.Length == 0 || !names.Add(picture.Name))
                continue;

            files.Add(new FileAttachment(new MemoryStream(picture.Bytes, writable: false), picture.Name));

            if (files.Count == DiscordPicture.PerMessage)
                break;
        }

        return files;
    }

    /// <summary>
    /// Finds the channel and runs one piece of work against it, turning every way Discord can say
    /// no into a <see cref="DiscordPostOutcome"/> rather than an exception.
    /// </summary>
    /// <remarks>
    /// Shared by posting and editing because the failures are identical and the difference between
    /// "try again in a minute" and "stop and tell the operator" is the only thing either caller
    /// acts on. A 403 or a 404 is permanent: the bot has been removed from the channel, or the
    /// channel is gone, and retrying is just noise in the log until somebody changes a setting.
    /// </remarks>
    // ── Reactions ────────────────────────────────────────────────────────────────────────

    public event Func<DiscordReactionSnapshot, Task>? ReactionAdded;

    public event Func<DiscordReactionSnapshot, Task>? ReactionRemoved;

    public Task<DiscordPostOutcome> AddReactionAsync(
        string channelId, string messageId, string emoji, CancellationToken ct)
    {
        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        if (Emoji(emoji) is not { } emote)
            return Task.FromResult(DiscordPostOutcome.Failed("Discord does not recognise that emoji.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.React, async channel =>
        {
            if (await channel.GetMessageAsync(message, options: new RequestOptions { CancelToken = ct })
                    .ConfigureAwait(false) is not IUserMessage found)
            {
                return DiscordPostOutcome.Failed("That message is gone.", permanent: true);
            }

            await found.AddReactionAsync(emote, new RequestOptions { CancelToken = ct }).ConfigureAwait(false);
            return DiscordPostOutcome.Ok;
        });
    }

    /// <summary>
    /// One of the server's own emoji, or a standard one. Null when Discord would take neither.
    /// </summary>
    /// <remarks>
    /// The text is whatever an operator typed into the giveaway, so it is tried as a custom emote
    /// first and left as a plain character otherwise. Nothing validates the character itself:
    /// Discord decides what it accepts, and a list of emoji kept in Modbot would be out of date
    /// the week after it was written.
    /// </remarks>
    private static IEmote? Emoji(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var trimmed = text.Trim();
        return Emote.TryParse(trimmed, out var emote) ? emote : new Emoji(trimmed);
    }

    private Task OnReactionAdded(
        Cacheable<IUserMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
        => RaiseReaction(ReactionAdded, reaction, "reaction added");

    private Task OnReactionRemoved(
        Cacheable<IUserMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
        => RaiseReaction(ReactionRemoved, reaction, "reaction removed");

    private Task RaiseReaction(Func<DiscordReactionSnapshot, Task>? handler, SocketReaction reaction, string what)
    {
        // Only reactions in a server. A reaction on a direct message has no giveaway behind it and
        // no server to check membership against.
        if (handler is null || reaction.Channel is not SocketGuildChannel guildChannel)
            return Task.CompletedTask;

        var snapshot = new DiscordReactionSnapshot(
            Text(guildChannel.Guild.Id),
            Text(reaction.Channel.Id),
            Text(reaction.MessageId),
            Text(reaction.UserId),
            reaction.Emote.ToString() ?? string.Empty,
            reaction.User.IsSpecified ? reaction.User.Value.Username : null,
            reaction.User.IsSpecified && reaction.User.Value.IsBot);

        _ = Task.Run(() => Guard(handler(snapshot), what));
        return Task.CompletedTask;
    }

    public Task<DiscordPostOutcome> DeleteMessageAsync(string channelId, string messageId, string reason, CancellationToken ct)
    {
        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Delete, async channel =>
        {
            await channel.DeleteMessageAsync(message, new RequestOptions { AuditLogReason = reason, CancelToken = ct })
                .ConfigureAwait(false);
            return DiscordPostOutcome.Ok;
        });
    }

    // ── Posts (posts design §3.5) ────────────────────────────────────────────────────────

    /// <summary>
    /// What every post send and publish goes with. <c>AlwaysFail</c>: the library must never send a
    /// post again by itself. Its default retries a timeout or a 502, which for a message can mean two
    /// of them (posts design fact 15).
    /// </summary>
    public static RequestOptions PostOptions(CancellationToken ct) => new() { CancelToken = ct, RetryMode = RetryMode.AlwaysFail };

    public async Task<DiscordPostOutcome> SendPostAsync(
        string channelId, string text, string? roleId, IReadOnlyList<DiscordPicture>? pictures, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (!ulong.TryParse(channelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordPostOutcome.Failed("The channel id is not a Discord channel id.", permanent: true);

        ulong? role = null;
        if (roleId is not null)
        {
            if (!ulong.TryParse(roleId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return DiscordPostOutcome.Failed("That is not a Discord role id.", permanent: true);
            role = parsed;
        }

        return await SendPlainAsync(id, text, role, users: null, pictures, links: null, ct).ConfigureAwait(false);
    }

    public async Task<DiscordPostOutcome> SendPingAsync(
        string channelId,
        IReadOnlyList<string> userIds,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (!ulong.TryParse(channelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordPostOutcome.Failed("The channel id is not a Discord channel id.", permanent: true);

        // Discord allows 100 users in one message's allowed mentions.
        if (userIds.Count is 0 or > 100)
            return DiscordPostOutcome.Failed("A ping names 1 to 100 members.", permanent: true);

        var users = new List<ulong>(userIds.Count);
        foreach (var userId in userIds)
        {
            if (!ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
                return DiscordPostOutcome.Failed("That is not a Discord user id.", permanent: true);
            users.Add(user);
        }

        var line = string.Join(' ', users.Select(u => $"<@{Text(u)}>")) + " " + text;
        return await SendPlainAsync(id, line, role: null, users, pictures: null, links, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The send behind <see cref="SendPostAsync"/> and <see cref="SendPingAsync"/>: one message, with
    /// <see cref="PostOptions"/>, that pings the one role or the named members and nobody else.
    /// </summary>
    private async Task<DiscordPostOutcome> SendPlainAsync(
        ulong id,
        string text,
        ulong? role,
        IReadOnlyList<ulong>? users,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordLinkButton>? links,
        CancellationToken ct)
    {
        // Finding the channel sends nothing, so anything going wrong here is a plain "not sent".
        IMessageChannel? channel;
        try
        {
            channel = _client.GetChannel(id) as IMessageChannel
                ?? await _client.GetChannelAsync(id, Request(ct)).ConfigureAwait(false) as IMessageChannel;
        }
        catch (HttpException e) when (e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return DiscordPostOutcome.Failed(Explain(e, ChannelNeed.Find), permanent: true, notFound: e.HttpCode == HttpStatusCode.NotFound);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordPostOutcome.Failed($"Could not find the channel: {e.Message}");
        }

        if (channel is null)
        {
            return DiscordPostOutcome.Failed(
                "Discord does not know that channel, or the bot cannot see it.", permanent: true, notFound: true);
        }

        // The one role and nothing else; @everyone's id is the server's, and asked for that nobody
        // is pinged.
        var everyone = role is { } asked && channel is IGuildChannel inServer && inServer.GuildId == asked;
        var mentions = users is { Count: > 0 }
            ? new AllowedMentions { UserIds = [.. users] }
            : role is { } pinged && !everyone ? new AllowedMentions { RoleIds = [pinged] } : AllowedMentions.None;

        var options = PostOptions(ct);
        var files = Files(pictures);
        var buttons = Buttons(links) is { Components.Count: > 0 } b ? b : null;

        try
        {
            var sent = files.Count > 0
                ? await channel.SendFilesAsync(attachments: files, text: text, allowedMentions: mentions, components: buttons, options: options)
                    .ConfigureAwait(false)
                : await channel.SendMessageAsync(text: text, allowedMentions: mentions, components: buttons, options: options)
                    .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(sent.Id));
        }
        catch (RateLimitedException)
        {
            // Refused before anything was made: it can go on a later pass.
            return DiscordPostOutcome.Failed("Discord is rate limiting the bot; it will try again shortly.");
        }
        catch (HttpException e) when ((int)e.HttpCode == 429)
        {
            return DiscordPostOutcome.Failed("Discord is rate limiting the bot; it will try again shortly.");
        }
        catch (HttpException e) when ((int)e.HttpCode >= 500 || e.HttpCode == HttpStatusCode.RequestTimeout)
        {
            return DiscordPostOutcome.NoClearAnswer($"Discord answered {(int)e.HttpCode}.");
        }
        catch (HttpException e)
        {
            return DiscordPostOutcome.Failed(
                Explain(e, files.Count > 0 ? ChannelNeed.PostTextWithPictures : ChannelNeed.PostText),
                permanent: true,
                notFound: e.HttpCode == HttpStatusCode.NotFound);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A timeout, a dropped connection: the request may have reached Discord.
            return DiscordPostOutcome.NoClearAnswer($"Discord gave no answer: {e.Message}");
        }
        finally
        {
            foreach (var file in files)
                file.Dispose();
        }
    }

    public Task<DiscordPostOutcome> EditPostAsync(string channelId, string messageId, string text, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Edit, async channel =>
        {
            if (await channel.GetMessageAsync(message, options: Request(ct)).ConfigureAwait(false) is not IUserMessage mine)
                return DiscordPostOutcome.Failed("That message is gone.", permanent: true, notFound: true);

            // Only the text: the files stay, and an edit pings nobody.
            await mine.ModifyAsync(
                m =>
                {
                    m.Content = text;
                    m.AllowedMentions = AllowedMentions.None;
                },
                Request(ct)).ConfigureAwait(false);

            return DiscordPostOutcome.Posted(messageId);
        });
    }

    public Task<DiscordPostOutcome> PublishAsync(string channelId, string messageId, CancellationToken ct)
    {
        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Publish, async channel =>
        {
            if (await channel.GetMessageAsync(message, options: Request(ct)).ConfigureAwait(false) is not IUserMessage mine)
                return DiscordPostOutcome.Failed("That message is gone.", permanent: true, notFound: true);

            await mine.CrosspostAsync(PostOptions(ct)).ConfigureAwait(false);
            return DiscordPostOutcome.Ok;
        });
    }

    public async Task<DiscordMessagePage> ReadRecentAsync(
        string channelId, string? afterMessageId, int limit, CancellationToken ct)
    {
        if (!ulong.TryParse(channelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordMessagePage.Failed("That is not a Discord channel id.", noAccess: true);

        var size = Math.Clamp(limit, 1, DiscordMessagePage.Size);
        var after = ParseId(afterMessageId);

        try
        {
            var channel = _client.GetChannel(id) as IMessageChannel
                ?? await _client.GetChannelAsync(id, Request(ct)).ConfigureAwait(false) as IMessageChannel;

            if (channel is not IGuildChannel)
                return DiscordMessagePage.Failed("Discord does not know that channel, or the bot cannot see it.", noAccess: true);

            var pages = after is { } a
                ? channel.GetMessagesAsync(a, Direction.After, size, CacheMode.AllowDownload, Request(ct))
                : channel.GetMessagesAsync(size, CacheMode.AllowDownload, Request(ct));

            var messages = (await pages.FlattenAsync().ConfigureAwait(false))
                .OrderByDescending(m => m.Id)
                .ToList();

            return new DiscordMessagePage(
                messages.Select(m => Describe(m, channel)).OfType<DiscordMessageSnapshot>().ToList(),
                messages.Count > 0 ? Text(messages[^1].Id) : null,
                messages.Count > 0 ? Text(messages[0].Id) : null,
                Full: messages.Count >= size);
        }
        catch (HttpException e) when (e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return DiscordMessagePage.Failed(
                e.HttpCode == HttpStatusCode.NotFound
                    ? "The channel is gone."
                    : ReadHistoryRefused,
                noAccess: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordMessagePage.Failed($"Could not read messages from Discord: {e.Message}", noAccess: false);
        }
    }

    public async Task<DiscordPostOutcome> TimeOutAsync(
        string guildId, string userId, TimeSpan duration, string reason, CancellationToken ct)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var guild)
            || !ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
        {
            return DiscordPostOutcome.Failed("That is not a Discord server or user id.", permanent: true);
        }

        try
        {
            // REST rather than the member cache: the cache needs the Server Members intent, and one
            // lookup per timeout does not.
            var member = await _client.Rest.GetGuildUserAsync(guild, user, new RequestOptions { CancelToken = ct })
                .ConfigureAwait(false);

            if (member is null)
                return DiscordPostOutcome.Failed("That person is not in the server.", permanent: true);

            await member.SetTimeOutAsync(duration, new RequestOptions { AuditLogReason = reason, CancelToken = ct })
                .ConfigureAwait(false);
            return DiscordPostOutcome.Ok;
        }
        catch (HttpException e)
        {
            var permanent = e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
            return DiscordPostOutcome.Failed(
                e.HttpCode == HttpStatusCode.Forbidden
                    ? "The bot may not time that person out. Give the bot's role Timeout Members, and keep its role above theirs."
                    : $"Discord answered {(int)e.HttpCode}.",
                permanent);
        }
        catch (RateLimitedException)
        {
            return DiscordPostOutcome.Failed("Discord is rate limiting the bot.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // What went wrong goes to the log, not to the caller: an exception that is not
            // Discord's own answer can carry anything, and the API passes the sentence on as is.
            _log.Warning(e, "Could not time out a member on Discord");
            return DiscordPostOutcome.Failed("Could not time out on Discord. The reason is in the log.");
        }
    }

    // ── Bans and removals (Discord sync design §4) ─────────────────────────────────────────
    //
    // All three by id over REST, like the timeout above: no members intent, one request each, and
    // the reason written to the server's audit log -- which is also how these come back as facts.

    public Task<DiscordModerationOutcome> BanAsync(
        string guildId, string userId, string reason, int deleteMessageDays, CancellationToken ct)
    {
        // Discord takes the count in days and refuses anything outside nought to seven.
        var days = Math.Clamp(deleteMessageDays, 0, 7);

        return ModerationAsync("ban", guildId, userId, (guild, user) =>
            guild.AddBanAsync(user, days, reason, new RequestOptions { AuditLogReason = reason, CancelToken = ct }));
    }

    public Task<DiscordModerationOutcome> UnbanAsync(string guildId, string userId, string reason, CancellationToken ct)
        => ModerationAsync("unban", guildId, userId, (guild, user) =>
            guild.RemoveBanAsync(user, new RequestOptions { AuditLogReason = reason, CancelToken = ct }));

    public async Task<DiscordModerationOutcome> RemoveAsync(string guildId, string userId, string reason, CancellationToken ct)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var guild)
            || !ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
        {
            return DiscordModerationOutcome.Failed("That is not a Discord server or user id.");
        }

        try
        {
            // REST rather than the member cache, for the reason the timeout above gives.
            var member = await _client.Rest.GetGuildUserAsync(guild, user, new RequestOptions { CancelToken = ct })
                .ConfigureAwait(false);

            // Already out of the server. Nothing to remove, and nothing to report as a problem.
            if (member is null)
                return DiscordModerationOutcome.Already;

            await member.KickAsync(reason, new RequestOptions { AuditLogReason = reason, CancelToken = ct })
                .ConfigureAwait(false);

            return DiscordModerationOutcome.Ok;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Explain("remove", e);
        }
    }

    public async Task<DiscordCheckedRemoval> RemoveCheckedAsync(
        string guildId, string userId, string reason, Func<DiscordMemberSnapshot, bool> mayRemove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mayRemove);

        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var guild)
            || !ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
        {
            return new DiscordCheckedRemoval(DiscordModerationOutcome.Failed("That is not a Discord server or user id."));
        }

        try
        {
            var member = await _client.Rest.GetGuildUserAsync(guild, user, new RequestOptions { CancelToken = ct })
                .ConfigureAwait(false);

            if (member is null)
                return new DiscordCheckedRemoval(DiscordModerationOutcome.Already);

            var now = Describe(member);
            if (!mayRemove(now))
                return new DiscordCheckedRemoval(DiscordModerationOutcome.Already, Kept: true, Member: now);

            await member.KickAsync(reason, new RequestOptions { AuditLogReason = reason, CancelToken = ct })
                .ConfigureAwait(false);

            return new DiscordCheckedRemoval(DiscordModerationOutcome.Ok, Member: now);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new DiscordCheckedRemoval(Explain("remove", e));
        }
    }

    public async Task<IReadOnlyList<DiscordBanSnapshot>?> ReadBansAsync(string guildId, CancellationToken ct)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || _client.GetGuild(id) is not { } guild)
        {
            return null;
        }

        try
        {
            var banned = new List<DiscordBanSnapshot>();

            await foreach (var page in guild.GetBansAsync(options: new RequestOptions { CancelToken = ct })
                               .WithCancellation(ct).ConfigureAwait(false))
            {
                banned.AddRange(page.Select(b => new DiscordBanSnapshot(
                    Text(b.User.Id),
                    b.User.Username ?? string.Empty,
                    b.User.GlobalName,
                    b.User.GetAvatarUrl() ?? b.User.GetDefaultAvatarUrl(),
                    string.IsNullOrWhiteSpace(b.Reason) ? null : b.Reason)));
            }

            return banned;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not read the Discord server's ban list");
            return null;
        }
    }

    /// <summary>
    /// One ban or unban, by ids, against the server the session already holds.
    /// </summary>
    private async Task<DiscordModerationOutcome> ModerationAsync(
        string what, string guildId, string userId, Func<SocketGuild, ulong, Task> act)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
        {
            return DiscordModerationOutcome.Failed("That is not a Discord server or user id.");
        }

        if (_client.GetGuild(id) is not { } guild)
            return DiscordModerationOutcome.Failed("The bot is not in that server.");

        try
        {
            await act(guild, user).ConfigureAwait(false);
            return DiscordModerationOutcome.Ok;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Explain(what, e);
        }
    }

    /// <summary>
    /// What Discord's refusal means for the caller.
    /// </summary>
    /// <remarks>
    /// The permission case is separated out on purpose (M5 §7): "the bot may not ban here" is a
    /// setup problem an operator fixes once, and a sync that reported it as an ordinary failure
    /// would try again every minute and never say what to do about it.
    /// </remarks>
    private DiscordModerationOutcome Explain(string what, Exception e) => e switch
    {
        HttpException { DiscordCode: DiscordErrorCode.UnknownBan } => DiscordModerationOutcome.Already,
        HttpException { DiscordCode: DiscordErrorCode.UnknownMember } => DiscordModerationOutcome.MemberNotInServer,
        HttpException { DiscordCode: DiscordErrorCode.UnknownUser } => DiscordModerationOutcome.MemberNotInServer,
        HttpException { HttpCode: HttpStatusCode.NotFound } when what == "unban" => DiscordModerationOutcome.Already,
        HttpException { HttpCode: HttpStatusCode.Forbidden } => DiscordModerationOutcome.Refused(
            what == "remove"
                ? "The bot may not remove people from this server. Give it Kick Members and a role above theirs."
                : "The bot may not ban in this server. Give it Ban Members and a role above theirs."),
        HttpException http => DiscordModerationOutcome.Failed($"Could not {what} on Discord: Discord answered {(int)http.HttpCode}."),
        RateLimitedException => DiscordModerationOutcome.Failed("Discord is rate limiting the bot."),
        _ => Unexpected(what, e),
    };

    /// <summary>
    /// An exception that is not Discord's own answer. The API passes the sentence on as it is, and
    /// the message of an exception that did not come from Discord can carry anything, so it goes to
    /// the log and the caller gets a fixed sentence.
    /// </summary>
    private DiscordModerationOutcome Unexpected(string what, Exception e)
    {
        _log.Warning(e, "Could not {What} on Discord", what);
        return DiscordModerationOutcome.Failed($"Could not {what} on Discord. The reason is in the log.");
    }

    // ── Server events (calendar design §3.2) ───────────────────────────────────────────────

    public Task<DiscordPostOutcome> CreateEventAsync(
        string guildId, DiscordScheduledEventDetails details, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(details);

        return InGuildAsync(guildId, async guild =>
        {
            using var cover = await CoverImages.ForAsync(details, _pictures, ct).ConfigureAwait(false);

            var created = await guild.CreateEventAsync(
                    details.Name,
                    details.StartsAt,
                    GuildScheduledEventType.External,
                    GuildScheduledEventPrivacyLevel.Private,
                    details.Description,
                    details.EndsAt,
                    channelId: null,
                    location: details.Location,
                    coverImage: cover?.Image,
                    options: new RequestOptions { CancelToken = ct })
                .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(created.Id));
        });
    }

    public Task<DiscordPostOutcome> UpdateEventAsync(
        string guildId, string eventId, DiscordScheduledEventDetails details, bool start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(details);

        if (ParseId(eventId) is not { } id)
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord event id.", permanent: true));

        return InGuildAsync(guildId, async guild =>
        {
            if (await guild.GetEventAsync(id, new RequestOptions { CancelToken = ct }).ConfigureAwait(false) is not { } found)
                return DiscordPostOutcome.Failed(DiscordScheduledEventDetails.Gone, permanent: true);

            if (found.Status is GuildScheduledEventStatus.Completed or GuildScheduledEventStatus.Cancelled)
                return DiscordPostOutcome.Failed(DiscordScheduledEventDetails.Gone, permanent: true);

            using var cover = await CoverImages.ForAsync(details, _pictures, ct).ConfigureAwait(false);

            await found.ModifyAsync(e =>
            {
                e.Name = details.Name;
                e.Description = details.Description ?? string.Empty;
                e.Location = details.Location;
                e.EndTime = details.EndsAt;

                // A started event's start cannot move. The caller never sends a start in the past:
                // it knows the time, and this class does not read the clock.
                if (found.Status == GuildScheduledEventStatus.Scheduled)
                    e.StartTime = details.StartsAt;

                if (cover is not null)
                    e.CoverImage = cover.Image;
            }, new RequestOptions { CancelToken = ct }).ConfigureAwait(false);

            if (start && found.Status == GuildScheduledEventStatus.Scheduled)
                await found.StartAsync(new RequestOptions { CancelToken = ct }).ConfigureAwait(false);

            return DiscordPostOutcome.Posted(eventId);
        });
    }

    public Task<DiscordPostOutcome> EndEventAsync(string guildId, string eventId, CancellationToken ct)
    {
        if (ParseId(eventId) is not { } id)
            return Task.FromResult(DiscordPostOutcome.Ok);

        return InGuildAsync(guildId, async guild =>
        {
            // Gone already is what ending wanted.
            if (await guild.GetEventAsync(id, new RequestOptions { CancelToken = ct }).ConfigureAwait(false) is not { } found)
                return DiscordPostOutcome.Ok;

            if (found.Status is GuildScheduledEventStatus.Completed or GuildScheduledEventStatus.Cancelled)
                return DiscordPostOutcome.Ok;

            // Completed when it had started, cancelled when it had not: Discord.Net picks by status.
            await found.EndAsync(new RequestOptions { CancelToken = ct }).ConfigureAwait(false);
            return DiscordPostOutcome.Ok;
        }, goneIsOk: true);
    }

    public async Task<IReadOnlyList<Core.Discord.DiscordServerEvent>?> ReadServerEventsAsync(string guildId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return null;

        try
        {
            // One REST request. Discord lists the events that are scheduled or happening; ended
            // ones are not in it.
            var events = await guild.GetEventsAsync(new RequestOptions { CancelToken = ct }).ConfigureAwait(false);
            var me = _client.CurrentUser?.Id;

            return [.. events
                .Where(e => e.Status is GuildScheduledEventStatus.Scheduled or GuildScheduledEventStatus.Active)
                .Select(e => new Core.Discord.DiscordServerEvent(
                    Text(e.Id),
                    e.Name ?? string.Empty,
                    e.StartTime,
                    e.EndTime,
                    e.Status == GuildScheduledEventStatus.Active,
                    MadeBy(e, me),
                    e.Creator is { IsBot: true } bot ? bot.GlobalName ?? bot.Username : null,
                    e.UserCount))];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not read the Discord server's events");
            return null;
        }
    }

    /// <summary>Who made a server event, without naming a person (calendar design §16).</summary>
    private static string MadeBy(RestGuildEvent e, ulong? me)
    {
        // The creator's id comes on its own as well; zero when Discord did not give one.
        var creatorId = e.Creator?.Id ?? e.CreatorId;

        if (creatorId != 0 && creatorId == me)
            return Core.Discord.DiscordEventMakers.Modbot;

        return e.Creator switch
        {
            null => Core.Discord.DiscordEventMakers.Unknown,
            { IsBot: true } => Core.Discord.DiscordEventMakers.Bot,
            _ => Core.Discord.DiscordEventMakers.Person,
        };
    }

    private async Task<DiscordPostOutcome> InGuildAsync(
        string guildId, Func<SocketGuild, Task<DiscordPostOutcome>> work, bool goneIsOk = false)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return DiscordPostOutcome.Failed("The bot is not in that server.", permanent: true);

        try
        {
            return await work(guild).ConfigureAwait(false);
        }
        catch (HttpException e) when (goneIsOk && e.HttpCode == HttpStatusCode.NotFound)
        {
            return DiscordPostOutcome.Ok;
        }
        catch (HttpException e)
        {
            var permanent = e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
            return DiscordPostOutcome.Failed(
                e.HttpCode == HttpStatusCode.Forbidden
                    ? ForbiddenEventSentence(e, guild)
                    : e.HttpCode == HttpStatusCode.NotFound
                        ? DiscordScheduledEventDetails.Gone
                        : $"Discord answered {(int)e.HttpCode}: {e.Reason ?? e.Message}",
                permanent);
        }
        catch (RateLimitedException)
        {
            return DiscordPostOutcome.Failed("Discord is rate limiting the bot.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordPostOutcome.Failed($"Could not change the server event: {e.Message}");
        }
    }

    /// <summary>
    /// What a refused server-event change says. Discord's "Missing Permissions" does not say which
    /// permission is missing, so it is worked out from what the bot holds server-wide right now:
    /// Create Events (to make an event) and Manage Events (kept required beside it). The sentence
    /// names the missing one or ones and the bot's role. A bot that holds both shows what Discord
    /// really said, as does any other refusal: until 2026-10-09 every 403 was reported as the
    /// missing permission, and until 2026-10-12 it always named Manage Events.
    /// </summary>
    private static string ForbiddenEventSentence(HttpException e, SocketGuild guild)
    {
        var reason = string.IsNullOrWhiteSpace(e.Reason) ? null : e.Reason.Trim();
        var code = e.DiscordCode is { } known ? (int)known : (int?)null;

        if (e.DiscordCode == DiscordErrorCode.MissingPermissions
            && guild.CurrentUser is { } me)
        {
            var held = me.GuildPermissions;

            if (!held.CreateEvents || !held.ManageEvents)
            {
                return Core.Calendar.CalendarDiscordRetry.MissingPermissionSentence(
                    missingCreate: !held.CreateEvents,
                    missingManage: !held.ManageEvents,
                    BotRoleName(me));
            }
        }

        var answer = reason ?? e.Message;
        return code is { } number
            ? $"Discord refused ({(int)e.HttpCode}, code {number}): {answer}"
            : $"Discord refused ({(int)e.HttpCode}): {answer}";
    }

    /// <summary>
    /// The role to turn a permission on for: the one Discord made for the bot when it was added,
    /// else the highest role it has. Null when it has only @everyone.
    /// </summary>
    private static string? BotRoleName(SocketGuildUser me) =>
        me.Roles
            .Where(r => !r.IsEveryone)
            .OrderByDescending(r => r.Tags?.BotId == me.Id)
            .ThenByDescending(r => r.Position)
            .FirstOrDefault()?.Name;

    private async Task<DiscordPostOutcome> InChannelAsync(
        string channelId, ChannelNeed need, Func<IMessageChannel, Task<DiscordPostOutcome>> work)
    {
        if (!ulong.TryParse(channelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return DiscordPostOutcome.Failed(
                "The channel id is not a Discord channel id. It should be a long number.", permanent: true);
        }

        try
        {
            var channel = _client.GetChannel(id) as IMessageChannel
                ?? await _client.GetChannelAsync(id).ConfigureAwait(false) as IMessageChannel;

            if (channel is null)
            {
                return DiscordPostOutcome.Failed(
                    "Discord does not know that channel, or the bot cannot see it. Check the id and "
                    + "the bot's access to the channel.", permanent: true, notFound: true);
            }

            return await work(channel).ConfigureAwait(false);
        }
        catch (HttpException e)
        {
            var permanent = e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
            return DiscordPostOutcome.Failed(Explain(e, need), permanent, notFound: e.HttpCode == HttpStatusCode.NotFound);
        }
        catch (RateLimitedException)
        {
            return DiscordPostOutcome.Failed("Discord is rate limiting the bot; it will try again shortly.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordPostOutcome.Failed($"Could not {need.Failed}: {e.Message}");
        }
    }

    public Task<DiscordPostOutcome> SendDirectMessageAsync(
        string userId, string text, IReadOnlyList<DiscordLinkButton>? links, CancellationToken ct)
        => SendDirectMessageAsync(userId, text, links, actions: null, ct);

    public Task<DiscordPostOutcome> SendDirectMessageAsync(
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
        => DirectMessageAsync(userId, text, links, actions, once: null);

    public Task<DiscordPostOutcome> SendWelcomeDirectMessageAsync(
        string userId, string text, IReadOnlyList<DiscordActionButton> actions, CancellationToken ct)
        => DirectMessageAsync(userId, text, links: null, actions, PostOptions(ct));

    /// <param name="once">
    /// <see cref="PostOptions"/> for a send the library must never repeat, or null for its defaults.
    /// </param>
    private async Task<DiscordPostOutcome> DirectMessageAsync(
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        RequestOptions? once)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (!ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordPostOutcome.Failed("That is not a Discord user id.", permanent: true);

        try
        {
            var user = await _client.Rest.GetUserAsync(id, once).ConfigureAwait(false);
            if (user is null)
                return DiscordPostOutcome.Failed("Discord does not know that user.", permanent: true);

            var channel = await user.CreateDMChannelAsync(once).ConfigureAwait(false);
            var sent = await channel.SendMessageAsync(
                    text: text,
                    allowedMentions: AllowedMentions.None,
                    components: Buttons(links, actions) is { Components.Count: > 0 } buttons ? buttons : null,
                    options: once)
                .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(sent.Id));
        }
        catch (HttpException e) when (once is not null && e.DiscordCode is { } code && (int)code == 40003)
        {
            return DiscordPostOutcome.TooManyRequests("Discord says the bot is opening direct messages too fast.");
        }
        catch (HttpException e) when (e.DiscordCode == DiscordErrorCode.CannotSendMessageToUser)
        {
            return new DiscordPostOutcome(
                false, "That member does not accept direct messages.", Permanent: true, DirectMessagesClosed: true);
        }
        catch (RateLimitedException)
        {
            return DiscordPostOutcome.TooManyRequests("Discord is rate limiting the bot.");
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.TooManyRequests)
        {
            return DiscordPostOutcome.TooManyRequests("Discord is rate limiting the bot.");
        }
        catch (HttpException e)
        {
            var permanent = e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
            return DiscordPostOutcome.Failed(
                $"Could not send the direct message: Discord answered {(int)e.HttpCode}: {e.Reason ?? e.Message}",
                permanent);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordPostOutcome.Failed($"Could not send the direct message: {e.Message}");
        }
    }

    public Task<DiscordPostOutcome> MentionAsync(
        string channelId, string userId, string text, IReadOnlyList<DiscordLinkButton>? links, CancellationToken ct)
        => MentionAsync(channelId, userId, text, links, actions: null, ct);

    public Task<DiscordPostOutcome> MentionAsync(
        string channelId,
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
        => PostMentionAsync(channelId, userId, text, links, actions, once: null);

    public Task<DiscordPostOutcome> SendWelcomeMentionAsync(
        string channelId, string userId, string text, IReadOnlyList<DiscordActionButton> actions, CancellationToken ct)
        => PostMentionAsync(channelId, userId, text, links: null, actions, PostOptions(ct));

    /// <param name="once">
    /// <see cref="PostOptions"/> for a send the library must never repeat, or null for its defaults.
    /// </param>
    private Task<DiscordPostOutcome> PostMentionAsync(
        string channelId,
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        RequestOptions? once)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (!ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord user id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.PostText, async channel =>
        {
            try
            {
                // Only this one person may be pinged, whatever else the text happens to contain.
                var sent = await channel.SendMessageAsync(
                        text: $"<@{Text(id)}> {text}",
                        allowedMentions: new AllowedMentions { UserIds = [id] },
                        components: Buttons(links, actions) is { Components.Count: > 0 } buttons ? buttons : null,
                        options: once)
                    .ConfigureAwait(false);

                return DiscordPostOutcome.Posted(Text(sent.Id));
            }
            catch (RateLimitedException) when (once is not null)
            {
                return DiscordPostOutcome.TooManyRequests("Discord is rate limiting the bot.");
            }
            catch (HttpException e) when (once is not null && e.HttpCode == HttpStatusCode.TooManyRequests)
            {
                return DiscordPostOutcome.TooManyRequests("Discord is rate limiting the bot.");
            }
        });
    }

    public Task<DiscordPostOutcome> PostWithActionsAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);

        return InChannelAsync(channelId, ChannelNeed.Post, async channel =>
        {
            var sent = await channel.SendMessageAsync(
                    text: text,
                    embeds: embeds.Select(ToEmbed).ToArray(),
                    allowedMentions: AllowedMentions.None,
                    components: Buttons(links, actions) is { Components.Count: > 0 } buttons ? buttons : null)
                .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(sent.Id));
        });
    }

    public Task<DiscordPostOutcome> EditWithActionsAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);

        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Edit, async channel =>
        {
            if (await channel.GetMessageAsync(message).ConfigureAwait(false) is not IUserMessage mine)
                return DiscordPostOutcome.Failed("That message is gone, or was not posted by the bot.", permanent: true, notFound: true);

            await mine.ModifyAsync(m =>
            {
                m.Content = text;
                m.Embeds = embeds.Select(ToEmbed).ToArray();
                m.AllowedMentions = AllowedMentions.None;
                m.Components = Buttons(links, actions);
            }).ConfigureAwait(false);

            return DiscordPostOutcome.Posted(messageId);
        });
    }

    public Task<DiscordPostOutcome> PostWithListsAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordSelectMenu> lists,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);
        ArgumentNullException.ThrowIfNull(lists);

        return InChannelAsync(channelId, ChannelNeed.Post, async channel =>
        {
            var sent = await channel.SendMessageAsync(
                    text: text,
                    embeds: embeds.Select(ToEmbed).ToArray(),
                    allowedMentions: AllowedMentions.None,
                    components: Lists(lists))
                .ConfigureAwait(false);

            return DiscordPostOutcome.Posted(Text(sent.Id));
        });
    }

    public Task<DiscordPostOutcome> EditWithListsAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordSelectMenu> lists,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(embeds);
        ArgumentNullException.ThrowIfNull(lists);

        if (!ulong.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var message))
            return Task.FromResult(DiscordPostOutcome.Failed("That is not a Discord message id.", permanent: true));

        return InChannelAsync(channelId, ChannelNeed.Edit, async channel =>
        {
            if (await channel.GetMessageAsync(message).ConfigureAwait(false) is not IUserMessage mine)
                return DiscordPostOutcome.Failed("That message is gone, or was not posted by the bot.", permanent: true, notFound: true);

            await mine.ModifyAsync(m =>
            {
                m.Content = text;
                m.Embeds = embeds.Select(ToEmbed).ToArray();
                m.AllowedMentions = AllowedMentions.None;
                m.Components = Lists(lists);
            }).ConfigureAwait(false);

            return DiscordPostOutcome.Posted(messageId);
        });
    }

    public async Task<bool?> ReadOnboardingOnAsync(string guildId, CancellationToken ct)
    {
        // The server is the one the bot already holds in memory: no request to fetch it. Only the
        // onboarding read goes to Discord, and a refusal is never retried (the caller asks again later).
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return null;

        try
        {
            var onboarding = await guild.GetOnboardingAsync(PostOptions(ct)).ConfigureAwait(false);
            return onboarding?.IsEnabled;
        }
        catch (RateLimitedException)
        {
            _log.Warning("Discord is rate limiting the read of whether the server has onboarding");
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read whether the Discord server has onboarding");
            return null;
        }
    }

    public async Task<DiscordPostOutcome> PauseInvitesAsync(string guildId, DateTimeOffset until, CancellationToken ct)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordPostOutcome.Failed("That is not a Discord server id.", permanent: true);

        try
        {
            var guild = await _client.Rest.GetGuildAsync(id).ConfigureAwait(false);
            if (guild is null)
                return DiscordPostOutcome.Failed("The bot is not in that server.", permanent: true);

            // Both times are sent together; the DM pause the server already has is sent back as it
            // was, so pausing invites never lifts a DM pause somebody set in Discord.
            var dms = guild.IncidentsData?.DmsDisabledUntil;

            await guild.ModifyIncidentActionsAsync(p =>
                {
                    p.InvitesDisabledUntil = until;
                    p.DmsDisabledUntil = dms;
                })
                .ConfigureAwait(false);

            return DiscordPostOutcome.Ok;
        }
        catch (HttpException e)
        {
            var permanent = e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
            return DiscordPostOutcome.Failed(
                e.HttpCode == HttpStatusCode.Forbidden
                    ? "The bot needs Manage Server to pause invites."
                    : $"Could not pause invites: Discord answered {(int)e.HttpCode}.",
                permanent);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordPostOutcome.Failed($"Could not pause invites: {e.Message}");
        }
    }

    public Task<DiscordRoleOutcome> AddRoleAsync(string guildId, string userId, string roleId, CancellationToken ct)
        => RoleAsync(guildId, userId, roleId, add: true, LinkedRoleReason);

    public Task<DiscordRoleOutcome> RemoveRoleAsync(string guildId, string userId, string roleId, CancellationToken ct)
        => RoleAsync(guildId, userId, roleId, add: false, LinkedRoleReason);

    public Task<DiscordRoleOutcome> ChangeRoleAsync(
        string guildId, string userId, string roleId, bool add, string reason, CancellationToken ct)
        => RoleAsync(guildId, userId, roleId, add, reason);

    private const string LinkedRoleReason = "Modbot: linked VRChat account";

    /// <summary>How long a role Modbot gave counts as Modbot's own, for the permission watch.</summary>
    private static readonly TimeSpan OwnGrantWindow = TimeSpan.FromMinutes(5);

    /// <summary>Roles Modbot gave and when, keyed by server, member and role.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string, string), DateTimeOffset> _ownGrants = new();

    public bool GrantedByModbot(string guildId, string userId, string roleId)
        => _ownGrants.TryGetValue((guildId, userId, roleId), out var at) && _clock.UtcNow - at <= OwnGrantWindow;

    public async Task<DiscordRoleOutcome> RemovePermissionsAsync(
        string guildId, string roleId, long permissions, string reason, CancellationToken ct)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var guild)
            || !ulong.TryParse(roleId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return DiscordRoleOutcome.Failed("That is not a Discord id.");
        }

        if (_client.GetGuild(guild)?.GetRole(id) is not { } role)
            return DiscordRoleOutcome.NoSuchRole;

        // Modbot never takes permissions off its own role. Until its own member in this server is
        // known, nothing can be told apart from it, so nothing is taken off at all.
        if (role.Guild.CurrentUser is not { } me)
            return DiscordRoleOutcome.Failed("Modbot's own account in this server is not known yet, so nothing was taken off.");

        if (role.Tags?.BotId == me.Id)
            return DiscordRoleOutcome.Failed("That is Modbot's own role, which Modbot never changes.");

        var kept = role.Permissions.RawValue & ~unchecked((ulong)permissions);
        if (kept == role.Permissions.RawValue)
            return DiscordRoleOutcome.Ok;

        try
        {
            await role.ModifyAsync(p => p.Permissions = new GuildPermissions(kept), new RequestOptions { AuditLogReason = reason, CancelToken = ct })
                .ConfigureAwait(false);

            return DiscordRoleOutcome.Ok;
        }
        catch (HttpException e) when (e.DiscordCode == DiscordErrorCode.UnknownRole)
        {
            return DiscordRoleOutcome.NoSuchRole;
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.Forbidden)
        {
            return DiscordRoleOutcome.Failed(
                "The bot may not change that role. It needs Manage Roles, and its own role must be above that role.");
        }
        catch (HttpException e)
        {
            return DiscordRoleOutcome.Failed($"Could not change the role: Discord answered {(int)e.HttpCode}.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordRoleOutcome.Failed($"Could not change the role: {e.Message}");
        }
    }

    /// <summary>
    /// One role change by ids, over REST. The member does not have to be in the session's cache,
    /// which without the members intent they usually are not.
    /// </summary>
    private async Task<DiscordRoleOutcome> RoleAsync(string guildId, string userId, string roleId, bool add, string reason)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var guild)
            || !ulong.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
        {
            return DiscordRoleOutcome.Failed("That is not a Discord id.");
        }

        if (!ulong.TryParse(roleId, NumberStyles.None, CultureInfo.InvariantCulture, out var role))
            return DiscordRoleOutcome.NoSuchRole;

        var options = new RequestOptions { AuditLogReason = reason };

        try
        {
            if (add)
            {
                await _client.Rest.AddRoleAsync(guild, user, role, options).ConfigureAwait(false);
                var now = _clock.UtcNow;
                _ownGrants[(guildId, userId, roleId)] = now;

                // Only the last few minutes are ever asked about.
                foreach (var old in _ownGrants.Where(g => now - g.Value > OwnGrantWindow).Select(g => g.Key))
                    _ownGrants.TryRemove(old, out _);
            }
            else
            {
                await _client.Rest.RemoveRoleAsync(guild, user, role, options).ConfigureAwait(false);
            }

            return DiscordRoleOutcome.Ok;
        }
        catch (HttpException e) when (e.DiscordCode == DiscordErrorCode.UnknownMember)
        {
            return DiscordRoleOutcome.MemberNotInServer;
        }
        catch (HttpException e) when (e.DiscordCode == DiscordErrorCode.UnknownRole)
        {
            return DiscordRoleOutcome.NoSuchRole;
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.Forbidden)
        {
            return DiscordRoleOutcome.Failed(
                "The bot may not change that role. Give the bot's role Manage Roles, and keep its role above the role it is changing.");
        }
        catch (HttpException e)
        {
            return DiscordRoleOutcome.Failed($"Could not change the role: Discord answered {(int)e.HttpCode}.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordRoleOutcome.Failed($"Could not change the role: {e.Message}");
        }
    }

    public async Task DisconnectAsync()
    {
        _state = DiscordGatewayState.Disconnected;

        try
        {
            await _client.StopAsync().ConfigureAwait(false);
            await _client.LogoutAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Already gone is the outcome wanted.
            _log.Debug(e, "Ignoring an error while closing the Discord session");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);

        _client.Log -= OnLog;
        _client.Connected -= OnConnected;
        _client.Ready -= OnReady;
        _client.Disconnected -= OnDisconnected;
        _client.SlashCommandExecuted -= OnSlashCommand;
        _client.ButtonExecuted -= OnButton;
        _client.SelectMenuExecuted -= OnButton;
        _client.UserCommandExecuted -= OnUserCommand;
        _client.MessageCommandExecuted -= OnMessageCommand;
        _client.ModalSubmitted -= OnFormSubmitted;
        _client.AutocompleteExecuted -= OnSuggestionAsked;
        _client.ChannelCreated -= OnChannelCreated;
        _client.ChannelUpdated -= OnChannelUpdated;
        _client.ChannelDestroyed -= OnChannelDestroyed;
        _client.RoleCreated -= OnRoleCreated;
        _client.RoleUpdated -= OnRoleUpdated;
        _client.RoleDeleted -= OnRoleDeleted;
        _client.GuildUpdated -= OnGuildUpdated;
        _client.GuildMemberUpdated -= OnGuildMemberUpdated;
        _client.InviteCreated -= OnInviteCreated;
        _client.InviteDeleted -= OnInviteDeleted;
        _client.UserJoined -= OnUserJoined;
        _client.MessageReceived -= OnMessageReceived;
        _client.MessageUpdated -= OnMessageUpdated;
        _client.MessageDeleted -= OnMessageDeleted;
        _client.MessagesBulkDeleted -= OnMessagesBulkDeleted;
        _client.UserLeft -= OnUserLeft;
        _client.UserBanned -= OnUserBanned;
        _client.UserUnbanned -= OnUserUnbanned;
        _client.UserVoiceStateUpdated -= OnVoiceStateUpdated;
        _client.AuditLogCreated -= OnAuditLogCreated;

        _client.Dispose();
    }

    public DiscordServerSnapshot? ReadServer(string guildId)
    {
        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return null;

        if (_client.GetGuild(id) is not { } guild)
            return null;

        // The bot's own member arrives with the server under the Guilds intent. Until it does,
        // every permission reads as missing rather than guessed.
        var me = guild.CurrentUser;
        var serverWide = me?.GuildPermissions ?? GuildPermissions.None;

        var channels = guild.Channels
            .Select(Describe)
            .OfType<DiscordChannelSnapshot>()
            .ToArray();

        var roles = guild.Roles
            .Select(r => Describe(r, me))
            .ToArray();

        return new DiscordServerSnapshot(
            Text(guild.Id),
            guild.Name,
            serverWide.ViewAuditLog,
            serverWide.ManageRoles,
            channels,
            roles,
            BotCanManageEvents: serverWide.ManageEvents,
            BotCanCreateEvents: serverWide.CreateEvents,
            BotCanBanMembers: serverWide.BanMembers,
            BotCanRemoveMembers: serverWide.KickMembers,

            // All four arrive with the server under the Guilds intent, and a change to any of them
            // is a server update, which reads this again. No request is made for them.
            IconUrl: guild.IconUrl,
            BannerUrl: guild.BannerUrl,
            BoostCount: guild.PremiumSubscriptionCount,
            BoostLevel: (int)guild.PremiumTier,
            BotCanMentionEveryone: serverWide.MentionEveryone);
    }

    // ── Channel and role changes ───────────────────────────────────────────────────────────
    //
    // Each is described on the gateway task, from the library's cache, and handed on. A change
    // that can move the bot's permissions everywhere -- a role, the server, the bot's own roles --
    // is passed on as "the server changed" and read again whole, because working out which
    // channels one role edit touched is exactly the permission arithmetic the library already does.

    private Task OnChannelCreated(SocketChannel channel) => ChannelChangedTo(channel);

    private Task OnChannelUpdated(SocketChannel before, SocketChannel after) => ChannelChangedTo(after);

    private Task ChannelChangedTo(SocketChannel channel)
    {
        if (channel is SocketGuildChannel inServer && Describe(inServer) is { } snapshot)
        {
            var handler = ChannelChanged;
            if (handler is not null)
                _ = Task.Run(() => Guard(handler(Text(inServer.Guild.Id), snapshot), "channel changed"));
        }

        return Task.CompletedTask;
    }

    private Task OnChannelDestroyed(SocketChannel channel)
    {
        if (channel is SocketGuildChannel inServer)
        {
            var handler = ChannelRemoved;
            if (handler is not null)
                _ = Task.Run(() => Guard(handler(Text(inServer.Guild.Id), Text(inServer.Id)), "channel removed"));
        }

        return Task.CompletedTask;
    }

    private Task OnRoleCreated(SocketRole role) => ServerChangedIn(role.Guild.Id);

    private Task OnRoleUpdated(SocketRole before, SocketRole after) => ServerChangedIn(after.Guild.Id);

    private Task OnRoleDeleted(SocketRole role) => ServerChangedIn(role.Guild.Id);

    private Task OnGuildUpdated(SocketGuild before, SocketGuild after) => ServerChangedIn(after.Id);

    private Task OnGuildMemberUpdated(Cacheable<SocketGuildUser, ulong> before, SocketGuildUser after)
    {
        var handler = MemberUpdated;
        if (handler is not null)
        {
            var snapshot = Describe(after);
            _ = Task.Run(() => Guard(handler(Text(after.Guild.Id), snapshot), "member updated"));
        }

        // Raised for an update whose flags say onboarding is done, unless the session saw the member
        // with that flag already. Without the member in memory, the update counts.
        var finished = MemberFinishedOnboarding;
        if (finished is not null
            && after.Flags.HasFlag(GuildUserFlags.CompletedOnboarding)
            && !(before.HasValue && before.Value.Flags.HasFlag(GuildUserFlags.CompletedOnboarding)))
        {
            var snapshot = Describe(after);
            _ = Task.Run(() => Guard(finished(Text(after.Guild.Id), snapshot), "member finished onboarding"));
        }

        // The bot's own roles move its permissions everywhere, so the whole server is read again.
        return after.Id == _client.CurrentUser?.Id
            ? ServerChangedIn(after.Guild.Id)
            : Task.CompletedTask;
    }

    // ── Members, voice and moderation ──────────────────────────────────────────────────────

    public event Func<string, string, Task>? MemberLeft;

    public event Func<string, DiscordMemberSnapshot, Task>? MemberUpdated;

    public event Func<string, DiscordMemberSnapshot, Task>? MemberFinishedOnboarding;

    public event Func<string, string, Task>? MemberBanned;

    public event Func<string, string, Task>? MemberUnbanned;

    public event Func<string, string, string?, string?, Task>? VoiceChanged;

    public event Func<string, Task>? AuditLogChanged;

    private Task OnUserJoined(SocketGuildUser user)
    {
        var handler = MemberJoined;
        if (handler is not null)
        {
            var joined = new DiscordMemberJoin(Text(user.Guild.Id), Text(user.Id), user.Username, user.IsBot, Describe(user));
            _ = Task.Run(() => Guard(handler(joined), "member joined"));
        }

        return Task.CompletedTask;
    }

    private Task OnUserLeft(SocketGuild guild, SocketUser user)
    {
        var handler = MemberLeft;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(Text(guild.Id), Text(user.Id)), "member left"));

        return Task.CompletedTask;
    }

    private Task OnUserBanned(SocketUser user, SocketGuild guild)
    {
        var handler = MemberBanned;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(Text(guild.Id), Text(user.Id)), "member banned"));

        return Task.CompletedTask;
    }

    private Task OnUserUnbanned(SocketUser user, SocketGuild guild)
    {
        var handler = MemberUnbanned;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(Text(guild.Id), Text(user.Id)), "member unbanned"));

        return Task.CompletedTask;
    }

    private Task OnVoiceStateUpdated(SocketUser user, SocketVoiceState before, SocketVoiceState after)
    {
        var handler = VoiceChanged;
        var from = before.VoiceChannel;
        var to = after.VoiceChannel;
        var guild = to?.Guild ?? from?.Guild;

        // Muting, deafening or starting a stream changes the state without changing the channel.
        if (handler is not null && guild is not null && from?.Id != to?.Id)
        {
            _ = Task.Run(() => Guard(
                handler(Text(guild.Id), Text(user.Id), from is null ? null : Text(from.Id), to is null ? null : Text(to.Id)),
                "voice changed"));
        }

        return Task.CompletedTask;
    }

    private Task OnAuditLogCreated(SocketAuditLogEntry entry, SocketGuild guild)
    {
        var handler = AuditLogChanged;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(Text(guild.Id)), "audit log changed"));

        return Task.CompletedTask;
    }

    private const string AuditLogRefused =
        "The bot may not read the audit log. In Discord, open Server Settings, then Roles, pick the bot's role and turn on View Audit Log.";

    private const string ReadHistoryRefused =
        "The bot may not read this channel's history. In Discord, give the bot's role View Channels and Read Message History in that channel's Permissions.";

    public async Task<DiscordAuditPage> ReadAuditLogAsync(string guildId, string? afterId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return new DiscordAuditPage([], null, NoAccess: true, Error: "The bot is not in that server.");

        if (guild.CurrentUser is { GuildPermissions.ViewAuditLog: false })
            return new DiscordAuditPage([], null, NoAccess: true, Error: AuditLogRefused);

        try
        {
            var after = ParseId(afterId);

            // A thousand entries is ten requests. Past the first read, which walks back as far as
            // Discord keeps, a gap that size is days of a busy server's moderation.
            var pages = after is { } a
                ? guild.GetAuditLogsAsync(1000, Request(ct), afterId: a)
                : guild.GetAuditLogsAsync(1000, Request(ct));

            var entries = (await pages.FlattenAsync().ConfigureAwait(false))
                .OrderBy(e => e.Id)
                .ToList();

            return new DiscordAuditPage(
                entries.Select(e => Describe(e, guild)).OfType<DiscordAuditEntry>().ToList(),
                entries.Count > 0 ? Text(entries[^1].Id) : null);
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.Forbidden)
        {
            return new DiscordAuditPage([], null, NoAccess: true, Error: AuditLogRefused);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new DiscordAuditPage([], null, Error: $"Could not read the audit log: {e.Message}");
        }
    }

    public async Task<IReadOnlyList<DiscordMessageDeleteEntry>> FindMessageDeleteEntriesAsync(
        string guildId, string channelId, string authorId, DateTimeOffset since, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return [];

        if (guild.CurrentUser is { GuildPermissions.ViewAuditLog: false })
            return [];

        try
        {
            var entries = await guild.GetAuditLogsAsync(20, Request(ct), actionType: ActionType.MessageDeleted)
                .FlattenAsync()
                .ConfigureAwait(false);

            return entries
                .Where(e => e.CreatedAt >= since
                    && e.User is not null
                    && e.Data is MessageDeleteAuditLogData deleted
                    && Text(deleted.ChannelId) == channelId
                    && deleted.Target is { } target
                    && Text(target.Id) == authorId)
                .OrderByDescending(e => e.Id)
                .Select(e => new DiscordMessageDeleteEntry(
                    Text(e.Id), Text(e.User.Id), ((MessageDeleteAuditLogData)e.Data).MessageCount, e.CreatedAt))
                .ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Debug(e, "Could not read who removed a Discord message");
            return [];
        }
    }

    public async Task<IReadOnlyList<DiscordMemberSnapshot>?> ReadMembersAsync(string guildId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return null;

        // Without the Server Members intent Discord sends no list; the Health card already says why.
        if (!_intents.HasFlag(GatewayIntents.GuildMembers))
            return null;

        try
        {
            // Over the gateway in chunks of a thousand, not REST pages, so no REST limit is spent
            // however large the server; the session keeps the list current after.
            await guild.DownloadUsersAsync().ConfigureAwait(false);
            return guild.Users.Select(Describe).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not read the Discord server's member list");
            return null;
        }
    }

    public IReadOnlyList<DiscordVoiceState> ReadVoice(string guildId)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is not { } guild)
            return [];

        return guild.VoiceChannels
            .SelectMany(channel => channel.ConnectedUsers.Select(user => new DiscordVoiceState(Text(user.Id), Text(channel.Id))))
            .ToList();
    }

    public int? ReadMemberCount(string guildId)
        => ParseId(guildId) is { } id && _client.GetGuild(id) is { } guild ? guild.MemberCount : null;

    public async Task<int?> ReadOnlineCountAsync(string guildId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } id || _client.GetGuild(id) is null)
            return null;

        try
        {
            // Someone is waiting on a page for this, so it neither waits out a rate limit nor
            // tries again: a count that does not come shows as no count.
            var guild = await _client.Rest.GetGuildAsync(
                    id,
                    withCounts: true,
                    new RequestOptions { CancelToken = ct, RetryMode = RetryMode.AlwaysFail, Timeout = 5_000 })
                .ConfigureAwait(false);
            return guild?.ApproximatePresenceCount;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read how many of the Discord server's members are online");
            return null;
        }
    }

    private static DiscordMemberSnapshot Describe(IGuildUser user) => new(
        Text(user.Id),
        user.Username ?? string.Empty,
        user.DisplayName ?? user.Username ?? string.Empty,
        user.Nickname,
        user.IsBot,
        user.JoinedAt,
        user.RoleIds.Where(r => r != user.GuildId).Select(Text).ToArray(),
        user.TimedOutUntil,
        user.GlobalName,
        user.GetDisplayAvatarUrl() ?? user.GetDefaultAvatarUrl(),
        user.IsPending ?? false,
        user.PremiumSince,
        user.Flags.HasFlag(GuildUserFlags.StartedOnboarding),
        user.Flags.HasFlag(GuildUserFlags.CompletedOnboarding));

    /// <summary>An audit log entry in Modbot's words, or null for a kind Modbot does not record.</summary>
    /// <remarks>
    /// An edit names the channel or role only when the edit renamed it: Discord sends the fields that
    /// changed and nothing else. The server's current name stands in otherwise, so the entry still says
    /// which role it was.
    /// </remarks>
    private static DiscordAuditEntry? Describe(RestAuditLogEntry entry, SocketGuild guild)
    {
        var id = Text(entry.Id);
        var actor = entry.User is { } user ? Text(user.Id) : null;
        var reason = string.IsNullOrWhiteSpace(entry.Reason) ? null : entry.Reason;

        DiscordAuditEntry? described = entry.Data switch
        {
            BanAuditLogData ban => new(id, entry.CreatedAt, DiscordAuditKinds.Ban, actor, Target(ban.Target), reason),
            UnbanAuditLogData unban => new(id, entry.CreatedAt, DiscordAuditKinds.Unban, actor, Target(unban.Target), reason),
            KickAuditLogData kick => new(id, entry.CreatedAt, DiscordAuditKinds.Kick, actor, Target(kick.Target), reason),

            MemberUpdateAuditLogData member when member.Before.TimedOutUntil != member.After.TimedOutUntil =>
                member.After.TimedOutUntil is { } until
                    ? new(id, entry.CreatedAt, DiscordAuditKinds.Timeout, actor, Target(member.Target), reason, Until: until)
                    : new(id, entry.CreatedAt, DiscordAuditKinds.TimeoutRemoved, actor, Target(member.Target), reason),

            MemberRoleAuditLogData roles => new(
                id, entry.CreatedAt, DiscordAuditKinds.Roles, actor, Target(roles.Target), reason,
                Roles: roles.Roles.Select(r => new DiscordRoleChange(Text(r.RoleId), r.Name ?? string.Empty, r.Added)).ToArray()),

            MessageDeleteAuditLogData deleted => new(
                id, entry.CreatedAt, DiscordAuditKinds.MessagesDeleted, actor, Target(deleted.Target), reason,
                ChannelId: Text(deleted.ChannelId), Count: deleted.MessageCount),

            MessageBulkDeleteAuditLogData bulk => new(
                id, entry.CreatedAt, DiscordAuditKinds.MessagesBulkDeleted, actor, Text(bulk.ChannelId), reason,
                ChannelId: Text(bulk.ChannelId), Count: bulk.MessageCount),

            ChannelCreateAuditLogData created => new(
                id, entry.CreatedAt, DiscordAuditKinds.ChannelCreated, actor, Text(created.ChannelId), reason, Name: created.ChannelName),
            ChannelUpdateAuditLogData changed => new(
                id, entry.CreatedAt, DiscordAuditKinds.ChannelChanged, actor, Text(changed.ChannelId), reason,
                Name: changed.After.Name ?? guild.GetChannel(changed.ChannelId)?.Name,
                Changes: ChannelChanges(changed.Before, changed.After)),
            ChannelDeleteAuditLogData removed => new(
                id, entry.CreatedAt, DiscordAuditKinds.ChannelDeleted, actor, Text(removed.ChannelId), reason, Name: removed.ChannelName),

            RoleCreateAuditLogData created => new(
                id, entry.CreatedAt, DiscordAuditKinds.RoleCreated, actor, Text(created.RoleId), reason, Name: created.Properties.Name),
            RoleUpdateAuditLogData changed => new(
                id, entry.CreatedAt, DiscordAuditKinds.RoleChanged, actor, Text(changed.RoleId), reason,
                Name: changed.After.Name ?? guild.GetRole(changed.RoleId)?.Name,
                Changes: RoleChanges(changed.Before, changed.After),
                PermissionsGiven: Permissions(changed.After.Permissions, changed.Before.Permissions),
                PermissionsTaken: Permissions(changed.Before.Permissions, changed.After.Permissions)),
            RoleDeleteAuditLogData removed => new(
                id, entry.CreatedAt, DiscordAuditKinds.RoleDeleted, actor, Text(removed.RoleId), reason, Name: removed.Properties.Name),

            _ => null,
        };

        // Whether a bot did it is on the entry already, so a ban by somebody else's bot can be told
        // from a ban by a person without asking Discord anything more.
        return described is not null && entry.User is { } who ? described with { ActorIsBot = who.IsBot } : described;

        static string? Target(IUser? target) => target is null ? null : Text(target.Id);
    }

    /// <summary>The fields of a role an edit changed. The icon is left out: its before and after are only file ids.</summary>
    private static IReadOnlyList<DiscordFieldChange> RoleChanges(RoleEditInfo before, RoleEditInfo after)
    {
        var changes = new List<DiscordFieldChange>();
        Add(changes, "name", before.Name, after.Name);
        Add(changes, "color", Hex(before.Colors?.PrimaryColor), Hex(after.Colors?.PrimaryColor));
        Add(changes, "shownSeparately", before.Hoist, after.Hoist);
        Add(changes, "anyoneCanMention", before.Mentionable, after.Mentionable);
        return changes;

        static string? Hex(Color? color) => color is { } c ? $"#{c.RawValue:X6}" : null;
    }

    /// <summary>The fields of a channel an edit changed, in words and units a moderator would use.</summary>
    private static IReadOnlyList<DiscordFieldChange> ChannelChanges(ChannelInfo before, ChannelInfo after)
    {
        var changes = new List<DiscordFieldChange>();
        Add(changes, "name", before.Name, after.Name);
        Add(changes, "topic", before.Topic, after.Topic);
        Add(changes, "slowMode", Seconds(before.SlowModeInterval), Seconds(after.SlowModeInterval));
        Add(changes, "ageRestricted", before.IsNsfw, after.IsNsfw);
        Add(changes, "bitrate", Kbps(before.Bitrate), Kbps(after.Bitrate));
        Add(changes, "userLimit", Limit(before.UserLimit), Limit(after.UserLimit));
        Add(changes, "voiceRegion", before.RtcRegion, after.RtcRegion);
        return changes;

        static string? Seconds(int? value) => value switch
        {
            null => null,
            0 => "off",
            _ => TimeWords.Length(TimeSpan.FromSeconds(value.Value)),
        };

        static string? Kbps(int? value) => value is { } v ? $"{v / 1000} kbps" : null;

        static string? Limit(int? value) => value switch
        {
            null => null,
            0 => "no limit",
            _ => value.Value.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>A field Discord said changed. Discord leaves out the ones that did not.</summary>
    private static void Add(List<DiscordFieldChange> changes, string field, object? before, object? after)
    {
        if ((before is not null || after is not null) && !Equals(before, after))
            changes.Add(new DiscordFieldChange(field, before, after));
    }

    /// <summary>The permissions in <paramref name="having"/> that <paramref name="lacking"/> does not have.</summary>
    private static IReadOnlyList<string>? Permissions(GuildPermissions? having, GuildPermissions? lacking)
    {
        if (having is not { } has || lacking is not { } lacks)
            return null;

        var names = has.ToList().Except(lacks.ToList()).Select(p => p.ToString()).ToList();
        return names.Count > 0 ? names : null;
    }

    private Task ServerChangedIn(ulong guildId)
    {
        var handler = ServerChanged;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(Text(guildId)), "server changed"));

        return Task.CompletedTask;
    }

    private static string Text(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>A channel in the shape Modbot keeps, or null for a thread or anything else not offered.</summary>
    private static DiscordChannelSnapshot? Describe(SocketGuildChannel channel)
    {
        var type = channel.GetChannelType() switch
        {
            ChannelType.Text => DiscordChannelTypes.Text,
            ChannelType.News => DiscordChannelTypes.Announcement,
            ChannelType.Forum => DiscordChannelTypes.Forum,
            ChannelType.Media => DiscordChannelTypes.Media,
            ChannelType.Voice => DiscordChannelTypes.Voice,
            ChannelType.Stage => DiscordChannelTypes.Stage,
            ChannelType.Category => DiscordChannelTypes.Category,
            _ => null,
        };

        if (type is null)
            return null;

        var nsfw = channel switch
        {
            SocketForumChannel forum => forum.IsNsfw,
            ITextChannel text => text.IsNsfw,
            _ => false,
        };

        // Effective permissions: server roles, then category and channel overwrites, with
        // Administrator granting everything -- the library's own resolution.
        var permissions = channel.Guild.CurrentUser is { } me
            ? me.GetPermissions(channel)
            : ChannelPermissions.None;

        // Whether @everyone sees it. The channel's own overwrite for @everyone decides when it sets
        // View Channel; otherwise @everyone's server-wide permission does. Administrator on
        // @everyone sees everything, as Discord resolves it.
        var everyone = channel.Guild.EveryoneRole;
        bool? everyoneCanView = everyone is null
            ? null
            : everyone.Permissions.Administrator
              || (channel.GetPermissionOverwrite(everyone)?.ViewChannel switch
              {
                  PermValue.Allow => true,
                  PermValue.Deny => false,
                  _ => everyone.Permissions.ViewChannel,
              });

        // The roles the channel's own overwrites allow or hide it from, @everyone's among them. A
        // synced channel carries a copy of its category's, so these are the whole story.
        var roleOverwrites = channel.PermissionOverwrites.Where(o => o.TargetType == PermissionTarget.Role).ToList();
        var viewOverwrites = new ChannelViewOverwrites(
            roleOverwrites.Where(o => o.Permissions.ViewChannel == PermValue.Allow).Select(o => Text(o.TargetId)).ToList(),
            roleOverwrites.Where(o => o.Permissions.ViewChannel == PermValue.Deny).Select(o => Text(o.TargetId)).ToList());

        return new DiscordChannelSnapshot(
            Text(channel.Id),
            channel.Name,
            type,
            (channel as INestedChannel)?.CategoryId is { } category ? Text(category) : null,
            channel.Position,
            nsfw,
            new DiscordChannelPermissions(
                permissions.ViewChannel,
                permissions.ReadMessageHistory,
                permissions.SendMessages,
                permissions.EmbedLinks,
                permissions.AttachFiles,
                permissions.ManageMessages),
            everyoneCanView,
            viewOverwrites);
    }

    private static DiscordRoleSnapshot Describe(SocketRole role, SocketGuildUser? me)
    {
        // Discord's own rule for handing out a role: Manage Roles, and the role strictly below
        // the bot's highest. Managed roles and @everyone cannot be given by anybody.
        var canAssign = me is not null
            && me.GuildPermissions.ManageRoles
            && !role.IsManaged
            && !role.IsEveryone
            && role.Position < me.Hierarchy;

        return new DiscordRoleSnapshot(
            Text(role.Id),
            role.Name,
            (int)role.Colors.PrimaryColor.RawValue,
            role.Position,
            role.IsManaged,
            role.IsEveryone,
            canAssign,

            // The same 64 bits in a signed number; only ever compared whole.
            unchecked((long)role.Permissions.RawValue),
            role.IsMentionable,
            me is not null && role.Tags?.BotId == me.Id);
    }

    // ── Messages ───────────────────────────────────────────────────────────────────────────
    //
    // Described on the gateway task, where the library's objects are still valid, and handed to
    // the thread pool. The message cache is off, so an edit or a delete carries no copy of the
    // message before it: the store has that.

    private Task OnMessageReceived(SocketMessage message)
    {
        var handler = MessageReceived;
        if (handler is not null && Describe(message, message.Channel) is { } snapshot)
            _ = Task.Run(() => Guard(handler(snapshot), "message received"));

        return Task.CompletedTask;
    }

    private Task OnMessageUpdated(Cacheable<IMessage, ulong> before, SocketMessage after, ISocketMessageChannel channel)
    {
        var handler = MessageEdited;
        if (handler is not null && after is not null && Describe(after, channel) is { } snapshot)
            _ = Task.Run(() => Guard(handler(snapshot), "message edited"));

        return Task.CompletedTask;
    }

    private Task OnMessageDeleted(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
        => Deleted(channel.Id, [message.Id]);

    private Task OnMessagesBulkDeleted(
        IReadOnlyCollection<Cacheable<IMessage, ulong>> messages, Cacheable<IMessageChannel, ulong> channel)
        => Deleted(channel.Id, messages.Select(m => m.Id).ToArray());

    private Task Deleted(ulong channelId, IReadOnlyList<ulong> messageIds)
    {
        var handler = MessagesDeleted;

        // The channel is looked up in the session to learn its server; a delete in a direct
        // message has none and is not Modbot's business.
        if (handler is not null && _client.GetChannel(channelId) is IGuildChannel inServer)
        {
            var ids = messageIds.Select(Text).ToArray();
            _ = Task.Run(() => Guard(handler(Text(inServer.GuildId), Text(channelId), ids), "messages deleted"));
        }

        return Task.CompletedTask;
    }

    public async Task<DiscordMessagePage> ReadMessagesAsync(
        string channelId, string? beforeId, string? afterId, CancellationToken ct)
    {
        if (!ulong.TryParse(channelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return DiscordMessagePage.Failed("That is not a Discord channel id.", noAccess: true);

        var before = ParseId(beforeId);
        var after = ParseId(afterId);

        try
        {
            var channel = _client.GetChannel(id) as IMessageChannel
                ?? await _client.GetChannelAsync(id, Request(ct)).ConfigureAwait(false) as IMessageChannel;

            if (channel is not IGuildChannel)
                return DiscordMessagePage.Failed("Discord does not know that channel, or the bot cannot see it.", noAccess: true);

            // A limit of one page is one request. The library queues it behind Discord's rate
            // limit for the channel and waits a 429 out itself; nothing here retries.
            var pages = before is { } b
                ? channel.GetMessagesAsync(b, Direction.Before, DiscordMessagePage.Size, CacheMode.AllowDownload, Request(ct))
                : after is { } a
                    ? channel.GetMessagesAsync(a, Direction.After, DiscordMessagePage.Size, CacheMode.AllowDownload, Request(ct))
                    : channel.GetMessagesAsync(DiscordMessagePage.Size, CacheMode.AllowDownload, Request(ct));

            var messages = (await pages.FlattenAsync().ConfigureAwait(false))
                .OrderByDescending(m => m.Id)
                .ToList();

            return new DiscordMessagePage(
                messages.Select(m => Describe(m, channel)).OfType<DiscordMessageSnapshot>().ToList(),
                messages.Count > 0 ? Text(messages[^1].Id) : null,
                messages.Count > 0 ? Text(messages[0].Id) : null,
                Full: messages.Count >= DiscordMessagePage.Size);
        }
        catch (HttpException e) when (e.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return DiscordMessagePage.Failed(
                e.HttpCode == HttpStatusCode.NotFound
                    ? "The channel is gone."
                    : ReadHistoryRefused,
                noAccess: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return DiscordMessagePage.Failed($"Could not read messages from Discord: {e.Message}", noAccess: false);
        }
    }

    public async Task<IReadOnlyList<DiscordThreadSnapshot>> ReadThreadsAsync(
        string guildId, IReadOnlyList<string> channelIds, IReadOnlyList<string> archivedIn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channelIds);
        ArgumentNullException.ThrowIfNull(archivedIn);

        if (!ulong.TryParse(guildId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || _client.GetGuild(id) is not { } guild)
        {
            return [];
        }

        var wanted = channelIds.ToHashSet(StringComparer.Ordinal);
        var threads = new Dictionary<ulong, DiscordThreadSnapshot>();

        // Open threads arrive with the server and cost no request.
        foreach (var thread in guild.ThreadChannels)
        {
            if (thread.ParentChannel is { } parent && wanted.Contains(Text(parent.Id)))
                threads[thread.Id] = new DiscordThreadSnapshot(Text(thread.Id), Text(parent.Id), thread.Name, thread.IsArchived);
        }

        // Archived public threads cost a request per fifty, per channel. Private archived threads
        // need Manage Threads and are left out.
        foreach (var channelId in archivedIn.Where(wanted.Contains))
        {
            if (ParseId(channelId) is not { } cid || guild.GetChannel(cid) is not IThreadContainerChannel container)
                continue;

            DateTimeOffset? before = null;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var page = await container
                        .GetPublicArchivedThreadsAsync(50, before, Request(ct))
                        .ConfigureAwait(false);

                    foreach (var thread in page)
                        threads.TryAdd(thread.Id, new DiscordThreadSnapshot(Text(thread.Id), channelId, thread.Name, Archived: true));

                    if (page.Count < 50)
                        break;

                    before = page.Min(t => t.ArchiveTimestamp);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A channel whose archive cannot be listed still has its open threads read.
                _log.Debug(e, "Could not list the archived threads in channel {ChannelId}", channelId);
            }
        }

        return threads.Values.ToList();
    }

    private static RequestOptions Request(CancellationToken ct) => new() { CancelToken = ct };

    private static ulong? ParseId(string? id)
        => id is not null && ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>A message in the shape Modbot stores, or null for a system line or a direct message.</summary>
    private static DiscordMessageSnapshot? Describe(IMessage message, IChannel channel)
    {
        if (message is not IUserMessage user || message.Source == MessageSource.System)
            return null;

        if (channel is not IGuildChannel inServer)
            return null;

        // In the library's model a thread's parent channel is its CategoryId.
        var channelId = Text(channel.Id);
        string? threadId = null;

        if (channel is IThreadChannel thread && ((INestedChannel)thread).CategoryId is { } parent)
        {
            channelId = Text(parent);
            threadId = Text(thread.Id);
        }

        var author = message.Author;
        var name = (author as IGuildUser)?.DisplayName ?? author.GlobalName ?? author.Username ?? string.Empty;

        return new DiscordMessageSnapshot(
            Text(message.Id),
            Text(inServer.GuildId),
            channelId,
            threadId,
            Text(author.Id),
            name,
            author.IsBot || author.IsWebhook,
            message.Timestamp,
            message.EditedTimestamp,
            message.Content ?? string.Empty,
            message.Attachments
                .Select(a => new DiscordAttachmentSnapshot(a.Filename, a.ContentType, a.Size, a.Url))
                .ToArray(),
            message.Embeds.Count,
            message.Type == MessageType.Reply && message.Reference?.MessageId is { IsSpecified: true } reply
                ? Text(reply.Value)
                : null,
            message.MentionedUserIds.Count + message.MentionedRoleIds.Count + (message.MentionedEveryone ? 1 : 0),
            user.IsPinned);
    }

    private Task OnConnected()
    {
        // Connected is the socket; Ready is the session. On the first connect nothing is usable
        // until Ready.
        //
        // A reconnect is different. Discord.Net resumes a dropped session where it can, and its
        // RESUMED handler raises no Ready -- only this. Treating that as "still connecting" left
        // the session marked not ready for good, which stopped every post and showed the bot as
        // reconnecting while it was online.
        if (!_sessionReady)
        {
            _state = DiscordGatewayState.Connecting;
            return Task.CompletedTask;
        }

        _state = DiscordGatewayState.Ready;

        var handler = Resumed;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(), "resumed"));

        return Task.CompletedTask;
    }

    private Task OnReady()
    {
        _sessionReady = true;
        _state = DiscordGatewayState.Ready;

        _ = Task.Run(() => Guard(EnsureAvatarAsync(), "avatar"));

        var handler = Ready;
        if (handler is not null)
            _ = Task.Run(() => Guard(handler(), "ready"));

        return Task.CompletedTask;
    }

    /// <summary>Whether this process has already looked at the bot's avatar, so it does so once.</summary>
    private int _avatarChecked;

    /// <summary>
    /// Gives a bot that still has Discord's default avatar the Modbot mark, once per process.
    /// </summary>
    /// <remarks>
    /// Only the default avatar is replaced: an operator who uploaded their own picture in the
    /// developer portal keeps it. Discord limits how often an avatar may change, so the upload is
    /// attempted once and a refusal is logged rather than retried.
    /// </remarks>
    private async Task EnsureAvatarAsync()
    {
        if (Interlocked.Exchange(ref _avatarChecked, 1) != 0 || _client.CurrentUser?.AvatarId is not null)
            return;

        await using var picture = typeof(DiscordNetGateway).Assembly.GetManifestResourceStream("Modbot.Discord.Assets.avatar.png");
        if (picture is null)
            return;

        await _client.CurrentUser!.ModifyAsync(u => u.Avatar = new Image(picture)).ConfigureAwait(false);
        _log.Information("Set the bot's avatar to the Modbot mark, since it still had Discord's default");
    }

    private Task OnDisconnected(Exception? exception)
    {
        _state = DiscordGatewayState.Disconnected;

        var handler = Disconnected;
        if (handler is not null)
            _ = Task.Run(() => Guard(DescribeDisconnectAsync(exception, handler), "disconnected"));

        return Task.CompletedTask;
    }

    private Task OnSlashCommand(SocketSlashCommand command)
    {
        if (!IsForThisServer(_guildId, command.GuildId))
        {
            // Not even deferred: another Modbot on the same bot may own it (see IsForThisServer).
            _log.Debug(
                "Ignored /{Command} from {Where}: this Modbot answers only in its own server",
                command.Data.Name,
                command.GuildId is { } other ? $"another server {Text(other)}" : "a direct message");

            return Task.CompletedTask;
        }

        _ = Task.Run(() => Guard(DispatchAsync(command), "command"));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a command or button press came from the server this Modbot is set up for, and so
    /// is this Modbot's to answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <strong>Why.</strong> Several Modbots can share one Discord bot -- a test install beside the
    /// live one, say -- and Discord hands every press and every command to each of them. Whichever
    /// answered first won: on 2026-09-30 a live Modbot running older code answered a test server's
    /// <c>/me</c> with "Modbot does not know that command", and the test Modbot's own answer then
    /// failed with Discord's "Unknown interaction". Only one of them may acknowledge it, so the
    /// others must stay completely silent -- no defer, no reply, nothing recorded.
    /// </para>
    /// <para>
    /// <strong>Direct messages are never ours.</strong> The commands are registered on the server
    /// only, so none can be run in a direct message, and the only buttons Modbot sends in one open
    /// a web address, which Discord never hands to the bot. A direct-message button the bot has to
    /// answer would reach every Modbot on the bot alike, so one added later has to carry a mark
    /// saying which Modbot sent it, and be let through here by that mark.
    /// </para>
    /// <para>
    /// No server set means nothing is answered. The bot does not start without one anyway.
    /// </para>
    /// </remarks>
    public static bool IsForThisServer(string? ourGuildId, ulong? fromGuildId)
        => fromGuildId is { } from
            && ourGuildId is { } ours
            && string.Equals(ours, Text(from), StringComparison.Ordinal);

    private Task OnSuggestionAsked(SocketAutocompleteInteraction ask)
    {
        if (!IsForThisServer(_guildId, ask.GuildId))
        {
            // Not even answered: another Modbot on the same bot may own it (see IsForThisServer).
            _log.Debug("Ignored a request for suggestions that is not this Modbot's to answer");
            return Task.CompletedTask;
        }

        _ = Task.Run(() => Guard(DispatchSuggestionAsync(ask), "suggestion"));
        return Task.CompletedTask;
    }

    private async Task DispatchSuggestionAsync(SocketAutocompleteInteraction ask)
    {
        var handler = SuggestionAsked;
        if (handler is null)
            return;

        // What is already filled in beside the option being typed, so one option's suggestions can
        // depend on another's (the dates under the event picked).
        var (subcommand, others) = OtherOptions(ask.Data.Options);

        var call = new DiscordSuggestionAsk(
            ask.User.Id.ToString(CultureInfo.InvariantCulture),
            ask.Data.CommandName,
            ask.Data.Current?.Name ?? string.Empty,
            Convert.ToString(ask.Data.Current?.Value, CultureInfo.InvariantCulture) ?? string.Empty,
            (suggestions, _) => ask.RespondAsync(suggestions
                .Where(s => s.Name.Length is > 0 and <= DiscordSuggestion.Longest
                            && s.Value.Length is > 0 and <= DiscordSuggestion.Longest)
                .Take(DiscordSuggestion.Most)
                .Select(s => new AutocompleteResult(s.Name, s.Value))),
            subcommand,
            others);

        await handler(call).ConfigureAwait(false);
    }

    private Task OnButton(SocketMessageComponent press)
    {
        if (!IsOurButton(_guildId, press.GuildId, press.Data.CustomId))
        {
            // Not even deferred: another Modbot on the same bot may own it (see IsForThisServer).
            _log.Debug("Ignored a button press that is not this Modbot's to answer");
            return Task.CompletedTask;
        }

        _ = Task.Run(() => Guard(DispatchButtonAsync(press, press.Data.CustomId), "button"));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a button press is this Modbot's to answer: pressed in its own server
    /// (<see cref="IsForThisServer"/>), on a button whose id carries
    /// <see cref="DiscordActionButton.Prefix"/>.
    /// </summary>
    /// <remarks>
    /// Checked before the press is acknowledged, for the same reason as a command: several Modbots
    /// can share one bot, and only the one whose server it came from may answer. A button from
    /// another bot, or from before Modbot used the prefix, is left alone too; Discord shows the
    /// presser "This interaction failed", which is right.
    /// <para>
    /// A press in a direct message carries no server. It is ours only when its id ends with
    /// <see cref="DiscordActionButton.ServerMark"/> and this server's id, which the join gate's
    /// buttons and a reminder's Stop (<c>/remindme</c>) do.
    /// </para>
    /// </remarks>
    public static bool IsOurButton(string? ourGuildId, ulong? fromGuildId, string? buttonId)
        => buttonId is { } id
            && id.StartsWith(DiscordActionButton.Prefix, StringComparison.Ordinal)
            && (IsForThisServer(ourGuildId, fromGuildId)
                || (fromGuildId is null
                    && ourGuildId is { Length: > 0 } ours
                    && id.EndsWith(DiscordActionButton.ServerMark + ours, StringComparison.Ordinal)));

    private async Task Guard(Task work, string what)
    {
        try
        {
            await work.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Error(e, "The Discord {What} handler failed", what);
        }
    }

    private Task OnLog(LogMessage message)
    {
        var level = message.Severity switch
        {
            LogSeverity.Critical or LogSeverity.Error => LogEventLevel.Error,
            LogSeverity.Warning => LogEventLevel.Warning,
            LogSeverity.Info => LogEventLevel.Information,
            _ => LogEventLevel.Debug,
        };

        _log.Write(level, message.Exception, "Discord.Net {Source}: {Message}", message.Source, message.Message);
        return Task.CompletedTask;
    }

    private async Task DescribeDisconnectAsync(Exception? exception, Func<DiscordDisconnect, Task> handler)
    {
        var disconnect = Describe(exception);

        if (exception is WebSocketClosedException { CloseCode: 4014 })
        {
            var missing = await MissingIntentsAsync().ConfigureAwait(false);
            if (missing.Count > 0)
            {
                disconnect = disconnect with
                {
                    Reason = "Discord refused the gateway intents. Turn these on in the Developer Portal under Bot: "
                        + string.Join(", ", missing) + ".",
                    MissingIntents = missing,
                };
            }
        }

        await handler(disconnect).ConfigureAwait(false);
    }

    /// <summary>
    /// The privileged intents this bot asks for that are switched off for the application.
    /// </summary>
    /// <remarks>
    /// Close code 4014 says only "disallowed intents". The application's flags say which are on:
    /// the plain flag for a verified bot, the limited one for a bot in fewer than a hundred
    /// servers, which is every self-hosted Modbot. Signing in over REST has already worked by the
    /// time the gateway refuses, so this one request can be made. Empty when it cannot.
    /// </remarks>
    private async Task<IReadOnlyList<string>> MissingIntentsAsync()
    {
        try
        {
            var application = await _client.GetApplicationInfoAsync().ConfigureAwait(false);
            return MissingIntents(application.Flags, _intents);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Debug(e, "Could not read the application's flags to name the refused intents");
            return [];
        }
    }

    /// <summary>Which privileged intents in <see cref="Intents"/> the flags leave off, by the Developer Portal's names.</summary>
    public static IReadOnlyList<string> MissingIntents(ApplicationFlags flags) => MissingIntents(flags, Intents);

    /// <summary>The intents a session made with these options asks for.</summary>
    public static GatewayIntents IntentsFor(DiscordGatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var intents = Intents;

        if (!options.MemberEvents)
            intents &= ~GatewayIntents.GuildMembers;

        if (!options.MessageContent)
            intents &= ~GatewayIntents.MessageContent;

        return intents;
    }

    private static IReadOnlyList<string> MissingIntents(ApplicationFlags flags, GatewayIntents intents)
    {
        var missing = new List<string>();

        if (intents.HasFlag(GatewayIntents.GuildPresences)
            && !flags.HasFlag(ApplicationFlags.GatewayPresence)
            && !flags.HasFlag(ApplicationFlags.GatewayPresenceLimited))
        {
            missing.Add("Presence Intent");
        }

        if (intents.HasFlag(GatewayIntents.GuildMembers)
            && !flags.HasFlag(ApplicationFlags.GatewayGuildMembers)
            && !flags.HasFlag(ApplicationFlags.GatewayGuildMembersLimited))
        {
            missing.Add("Server Members Intent");
        }

        if (intents.HasFlag(GatewayIntents.MessageContent)
            && !flags.HasFlag(ApplicationFlags.GatewayMessageContent)
            && !flags.HasFlag(ApplicationFlags.GatewayMessageContentLimited))
        {
            missing.Add("Message Content Intent");
        }

        return missing;
    }

    /// <summary>
    /// The library's close reason, in a sentence, and whether the same settings can ever work.
    /// Close codes are Discord's: 4004 bad token, 4013 and 4014 refused intents.
    /// </summary>
    private static DiscordDisconnect Describe(Exception? exception) => exception switch
    {
        null => new DiscordDisconnect("The gateway connection closed.", Fatal: false),
        WebSocketClosedException { CloseCode: 4004 } =>
            new DiscordDisconnect("Discord rejected the bot token.", Fatal: true),
        WebSocketClosedException { CloseCode: 4014 } =>
            new DiscordDisconnect(
                "Discord refused a privileged intent. Turn on Server Members Intent and Message Content Intent in the Developer Portal under Bot.",
                Fatal: true,
                IntentsRefused: true),
        WebSocketClosedException { CloseCode: 4013 } =>
            new DiscordDisconnect(
                "Discord refused the gateway intents this bot asked for. Check the Privileged Gateway Intents in the Developer Portal under Bot.",
                Fatal: true),
        WebSocketClosedException w =>
            new DiscordDisconnect($"Discord closed the connection ({w.CloseCode}: {w.Reason}).", Fatal: false),
        _ => new DiscordDisconnect($"The gateway connection dropped: {exception.Message}", Fatal: false),
    };

    /// <summary>
    /// What a refused channel request says. Discord's 403 does not name the permission, so the
    /// sentence names the ones the request needs, which differ by what is being done: deleting
    /// somebody else's message needs Manage Messages, a message with a picture needs Attach Files,
    /// reading a message back needs Read Message History.
    /// </summary>
    private static string Explain(HttpException e, ChannelNeed need)
    {
        var reason = e.HttpCode switch
        {
            HttpStatusCode.Forbidden =>
                $"the bot may not {need.Doing}; give the bot's role {need.Gives} in that channel's Permissions in Discord",
            HttpStatusCode.NotFound => "Discord does not know that channel",
            HttpStatusCode.Unauthorized => "the bot token was rejected",
            _ => $"Discord answered {(int)e.HttpCode}",
        };

        return string.IsNullOrEmpty(e.Reason)
            ? $"Could not {need.Failed}: {reason}."
            : $"Could not {need.Failed}: {reason} ({e.Reason}).";
    }

    /// <summary>
    /// What one channel request needs the bot to hold in that channel, in Discord's names, per
    /// Discord's documented rule for each endpoint.
    /// </summary>
    private sealed record ChannelNeed(string Failed, string Doing, string Gives)
    {
        public static readonly ChannelNeed Find =
            new("find the channel on Discord", "see that channel", "View Channels");

        public static readonly ChannelNeed Post =
            new("post to Discord", "post in that channel", "View Channels, Send Messages and Embed Links");

        public static readonly ChannelNeed PostWithPictures =
            new("post to Discord", "post in that channel", "View Channels, Send Messages, Embed Links and Attach Files");

        public static readonly ChannelNeed PostText =
            new("post to Discord", "post in that channel", "View Channels and Send Messages");

        public static readonly ChannelNeed PostTextWithPictures =
            new("post to Discord", "post in that channel", "View Channels, Send Messages and Attach Files");

        public static readonly ChannelNeed Edit =
            new("edit the message on Discord", "edit its message in that channel", "View Channels and Read Message History");

        public static readonly ChannelNeed EditWithPictures =
            new("edit the message on Discord", "edit its message in that channel", "View Channels, Read Message History and Attach Files");

        public static readonly ChannelNeed Delete =
            new("delete the message on Discord", "delete messages in that channel", "View Channels and Manage Messages");

        public static readonly ChannelNeed React =
            new("add the reaction on Discord", "react in that channel", "View Channels, Read Message History and Add Reactions");

        public static readonly ChannelNeed TicketOpen =
            new(
                "open the ticket",
                "make private threads in that channel",
                "View Channels, Send Messages, Create Private Threads and Send Messages in Threads");

        public static readonly ChannelNeed TicketClose =
            new("close the ticket", "lock and archive threads", "Manage Threads and Send Messages in Threads");

        public static readonly ChannelNeed TicketDelete =
            new("delete the ticket", "delete threads", "Manage Threads");

        public static readonly ChannelNeed CategoryDelete =
            new("delete the channel", "delete channels", "Manage Channels");

        public static readonly ChannelNeed Publish =
            new("publish the message on Discord", "publish in that channel", "View Channels, Read Message History and Send Messages");
    }

    private static ApplicationCommandProperties ToProperties(DiscordCommandDefinition command)
    {
        // Who sees it in Discord's menus until a server admin says otherwise. Only that: Modbot's
        // own permission check is what decides (acting from Discord design §10).
        GuildPermission? shownTo = command.ShownTo switch
        {
            DiscordShownTo.Moderators => GuildPermission.ModerateMembers,
            DiscordShownTo.EventHosts => GuildPermission.ManageEvents,
            _ => null,
        };

        switch (command.Kind)
        {
            case DiscordCommandKind.User:
                return new UserCommandBuilder()
                    .WithName(command.Name)
                    .WithDefaultMemberPermissions(shownTo)
                    .Build();

            case DiscordCommandKind.Message:
                return new MessageCommandBuilder()
                    .WithName(command.Name)
                    .WithDefaultMemberPermissions(shownTo)
                    .Build();
        }

        var builder = new SlashCommandBuilder()
            .WithName(command.Name)
            .WithDescription(command.Description);

        if (shownTo is not null)
            builder.WithDefaultMemberPermissions(shownTo);

        foreach (var option in command.Options)
            builder.AddOption(ToOption(option));

        // A step under the command, typed as /gate waiting. Discord takes either options or
        // steps on a command, never both.
        foreach (var step in command.Subcommands ?? [])
        {
            var sub = new SlashCommandOptionBuilder()
                .WithName(step.Name)
                .WithDescription(step.Description)
                .WithType(ApplicationCommandOptionType.SubCommand);

            foreach (var option in step.Options)
                sub.AddOption(ToOption(option));

            builder.AddOption(sub);
        }

        return builder.Build();
    }

    /// <summary>One option as Discord's builder wants it.</summary>
    private static SlashCommandOptionBuilder ToOption(DiscordCommandOption option)
    {
        var type = option.Kind switch
        {
            DiscordOptionKind.WholeNumber => ApplicationCommandOptionType.Integer,
            DiscordOptionKind.Member => ApplicationCommandOptionType.User,
            DiscordOptionKind.Channel => ApplicationCommandOptionType.Channel,
            DiscordOptionKind.Role => ApplicationCommandOptionType.Role,
            DiscordOptionKind.YesNo => ApplicationCommandOptionType.Boolean,
            _ => ApplicationCommandOptionType.String,
        };

        var built = new SlashCommandOptionBuilder()
            .WithName(option.Name)
            .WithDescription(option.Description)
            .WithType(type)
            .WithRequired(option.Required)
            .WithAutocomplete(option.Suggests && type == ApplicationCommandOptionType.String);

        // On a text option the same two numbers are the shortest and longest the box takes, which
        // Discord checks before the command is sent; on a number they are its lowest and highest.
        if (type == ApplicationCommandOptionType.String)
        {
            if (option.Min is { } shortest)
                built.WithMinLength((int)shortest);

            if (option.Max is { } longest)
                built.WithMaxLength((int)longest);
        }
        else
        {
            if (option.Min is { } min)
                built.WithMinValue(min);

            if (option.Max is { } max)
                built.WithMaxValue(max);
        }

        if (option.Kind == DiscordOptionKind.Choice)
        {
            foreach (var choice in (option.Choices ?? []).Take(DiscordOptionChoice.Most))
                built.AddChoice(choice.Name, choice.Value);
        }

        return built;
    }

    /// <summary>Link buttons on one row. An address that is not plain https is left off.</summary>
    private static MessageComponent Buttons(IReadOnlyList<DiscordLinkButton>? links)
        => Buttons(links, actions: null);

    /// <summary>
    /// Link buttons, then action buttons, filling rows of five. An address that is not plain https is left
    /// off, and so is an action whose id is not Modbot's.
    /// </summary>
    private static MessageComponent Buttons(IReadOnlyList<DiscordLinkButton>? links, IReadOnlyList<DiscordActionButton>? actions)
    {
        var builder = new ComponentBuilder();

        foreach (var link in links ?? [])
        {
            if (IsHttps(link.Url) && link.Label is { Length: > 0 })
                builder.WithButton(label: link.Label, style: ButtonStyle.Link, url: link.Url);
        }

        foreach (var action in actions ?? [])
        {
            if (action.Label is { Length: > 0 }
                && action.Id.StartsWith(DiscordActionButton.Prefix, StringComparison.Ordinal)
                && action.Id.Length <= 100)
            {
                builder.WithButton(
                    label: action.Label,
                    customId: action.Id,
                    style: action.Style switch
                    {
                        DiscordButtonStyle.Danger => ButtonStyle.Danger,
                        DiscordButtonStyle.Main => ButtonStyle.Primary,
                        _ => ButtonStyle.Secondary,
                    },
                    emote: ParseEmoji(action.Emoji));
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// A drop-down list, or the buttons when there is none. A choice or button whose id is not
    /// Modbot's is left off, and so is an emoji Discord would not know, rather than losing the post.
    /// </summary>
    private static MessageComponent Menu(IReadOnlyList<DiscordActionButton> buttons, DiscordSelectMenu? select)
    {
        if (select is null)
            return Buttons(links: null, buttons);

        var builder = new ComponentBuilder();
        AddSelect(builder, select);
        return builder.Build();
    }

    /// <summary>Up to five drop-down lists, one to a row.</summary>
    private static MessageComponent Lists(IReadOnlyList<DiscordSelectMenu> lists)
    {
        var builder = new ComponentBuilder();

        foreach (var list in lists.Take(5))
            AddSelect(builder, list);

        return builder.Build();
    }

    private static void AddSelect(ComponentBuilder builder, DiscordSelectMenu select)
    {
        if (select.Id.StartsWith(DiscordActionButton.Prefix, StringComparison.Ordinal) && select.Id.Length <= 100)
        {
            var choices = select.Choices
                .Where(c => c.Label is { Length: > 0 } && c.Value is { Length: > 0 and <= 100 })
                .Take(DiscordSelectMenu.MostChoices)
                .Select(c => new SelectMenuOptionBuilder(
                    c.Label.Length > 100 ? c.Label[..100] : c.Label,
                    c.Value,
                    description: null,
                    emote: ParseEmoji(c.Emoji)))
                .ToList();

            if (choices.Count > 0)
            {
                builder.WithSelectMenu(
                    select.Id,
                    choices,
                    select.Placeholder is { Length: > 0 } ? select.Placeholder : null,
                    minValues: 1,
                    maxValues: Math.Clamp(select.MostPicks, 1, choices.Count));
            }
        }
    }

    /// <summary>A server emoji (<c>&lt;:name:id&gt;</c>) or a Unicode one, or null when empty.</summary>
    private static IEmote? ParseEmoji(string? text) => text is null ? null : Emoji(text);

    private static bool IsHttps(string? address) =>
        address is { Length: > 0 }
        && Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// An address a picture slot accepts: an https address, or a file sent with the same message.
    /// </summary>
    /// <remarks>
    /// Only the picture slots. An embed's own <c>Url</c> is what the title opens when clicked, and
    /// a file is not a page.
    /// </remarks>
    private static string? Picture(string? address) =>
        address is { Length: > 0 } && address.StartsWith(DiscordPicture.Scheme, StringComparison.Ordinal)
            ? address
            : IsHttps(address) ? address : null;

    private static Embed ToEmbed(DiscordEmbedContent content)
    {
        var builder = new EmbedBuilder()
            .WithTitle(content.Title)
            .WithColor(new Color(content.Color));

        if (content.Description is { Length: > 0 })
            builder.WithDescription(content.Description);

        if (content.Timestamp is { } at)
            builder.WithTimestamp(at);

        // Discord refuses the whole message over one bad address, so anything that is not a plain
        // https address is left off rather than allowed to lose the post.
        if (IsHttps(content.Url))
            builder.WithUrl(content.Url);

        if (Picture(content.ImageUrl) is { } image)
            builder.WithImageUrl(image);

        if (Picture(content.ThumbnailUrl) is { } thumbnail)
            builder.WithThumbnailUrl(thumbnail);

        if (content.AuthorName is { Length: > 0 } author)
        {
            builder.WithAuthor(
                author,
                Picture(content.AuthorIconUrl),
                IsHttps(content.AuthorUrl) ? content.AuthorUrl : null);
        }

        if (content.Footer is { Length: > 0 })
            builder.WithFooter(content.Footer, Picture(content.FooterIconUrl));

        foreach (var field in content.Fields)
            builder.AddField(field.Name, field.Value, field.Inline);

        return builder.Build();
    }
}

/// <param name="pictures">VRChat's pictures, for event covers linked from VRChat (calendar design §15.2).</param>
public sealed class DiscordNetGatewayFactory(Core.Files.IPictures? pictures = null, IModbotClock? clock = null) : IDiscordGatewayFactory
{
    public IDiscordGateway Create(DiscordGatewayOptions options) => new DiscordNetGateway(options, pictures: pictures, clock: clock);
}

