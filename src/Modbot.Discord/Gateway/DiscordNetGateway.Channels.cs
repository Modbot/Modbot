using System.Net;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;

namespace Modbot.Discord.Gateway;

/// <summary>
/// The server's channels and categories made, changed, moved, deleted and given permissions for the
/// API, a channel's messages read live with their embeds, and the server's scheduled events read
/// live. Writes need Manage Channels (Manage Roles for permissions); reads need nothing beyond what
/// the bot can already see.
/// </summary>
/// <remarks>
/// Rate limits: the library queues each request behind Discord's own limit and waits a 429 out
/// itself; nothing here retries one. Modbot sets no limit of its own for Discord (NOT MEASURED, so
/// a cautious one request per call, and one per permission setting for permissions).
/// </remarks>
public sealed partial class DiscordNetGateway
{
    private const string NoBotInServer = "The bot is not in that server.";

    public async Task<DiscordCall<DiscordChannelView>> CreateChannelAsync(
        string guildId, DiscordChannelMake make, string reason, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordChannelView>.Failed(NoBotInServer);

        if (make.Topic is not null && !HasTopic(make.Kind))
            return DiscordCall<DiscordChannelView>.Bad($"A {make.Kind} has no topic.");

        ulong? parent = null;
        if (make.ParentId is not null)
        {
            if (make.Kind == DiscordChannelTypes.Category)
                return DiscordCall<DiscordChannelView>.Bad("A category cannot sit inside another.");

            if (ParseId(make.ParentId) is not { } pid || guild.GetChannel(pid) is not ICategoryChannel)
                return DiscordCall<DiscordChannelView>.Missing("That category is not in the server.");

            parent = pid;
        }

        var options = Options(reason, ct);

        try
        {
            IGuildChannel made = make.Kind switch
            {
                DiscordChannelTypes.Text => await guild.CreateTextChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                DiscordChannelTypes.Announcement => await guild.CreateNewsChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                DiscordChannelTypes.Voice => await guild.CreateVoiceChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                DiscordChannelTypes.Stage => await guild.CreateStageChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                DiscordChannelTypes.Forum => await guild.CreateForumChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                DiscordChannelTypes.Category => await guild.CreateCategoryChannelAsync(make.Name, p => Place(p, make, parent), options).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(make), make.Kind, "Not a kind of channel Modbot makes."),
            };

            return DiscordCall<DiscordChannelView>.Ok(ViewOf(made));
        }
        catch (HttpException e)
        {
            return Refusal<DiscordChannelView>(e, "make the channel", "Manage Channels in the server");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not make the channel");
            return DiscordCall<DiscordChannelView>.Failed("Could not make the channel.");
        }
    }

    public async Task<DiscordCall<DiscordChannelView>> ChangeChannelAsync(
        string guildId, string channelId, DiscordChannelChange change, string reason, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordChannelView>.Failed(NoBotInServer);

        if (ParseId(channelId) is not { } cid || guild.GetChannel(cid) is not IGuildChannel channel)
            return DiscordCall<DiscordChannelView>.Missing("That channel is not in the server.");

        ulong? parent = null;
        if (change.ParentId is not null || change.NoParent)
        {
            if (channel is ICategoryChannel)
                return DiscordCall<DiscordChannelView>.Bad("A category cannot sit inside another.");

            if (change.ParentId is not null)
            {
                if (ParseId(change.ParentId) is not { } pid || guild.GetChannel(pid) is not ICategoryChannel)
                    return DiscordCall<DiscordChannelView>.Missing("That category is not in the server.");

                parent = pid;
            }
        }

        if (change.Topic is not null && channel is not (ITextChannel or IForumChannel))
            return DiscordCall<DiscordChannelView>.Bad("That channel has no topic.");

        var options = Options(reason, ct);

        try
        {
            switch (channel)
            {
                case IForumChannel forum:
                    await forum.ModifyAsync(p => Apply(p, change, parent), options).ConfigureAwait(false);
                    break;
                case ITextChannel text:
                    await text.ModifyAsync(p => Apply(p, change, parent), options).ConfigureAwait(false);
                    break;
                default:
                    await channel.ModifyAsync(p => Apply(p, change, parent), options).ConfigureAwait(false);
                    break;
            }

            return DiscordCall<DiscordChannelView>.Ok(await FreshViewAsync(cid, channel, options).ConfigureAwait(false));
        }
        catch (HttpException e)
        {
            return Refusal<DiscordChannelView>(e, "change the channel", "Manage Channels in the server");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not change the channel");
            return DiscordCall<DiscordChannelView>.Failed("Could not change the channel.");
        }
    }

    public async Task<DiscordCall<DiscordChannelView>> DeleteChannelAsync(
        string guildId, string channelId, string reason, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordChannelView>.Failed(NoBotInServer);

        if (ParseId(channelId) is not { } cid || guild.GetChannel(cid) is not IGuildChannel channel)
            return DiscordCall<DiscordChannelView>.Missing("That channel is not in the server.");

        if (channel is ICategoryChannel)
        {
            var inside = guild.Channels
                .Where(c => c is INestedChannel nested && nested.CategoryId == cid)
                .OrderBy(c => c.Position)
                .Select(c => c.Name)
                .ToList();

            if (inside.Count > 0)
            {
                return DiscordCall<DiscordChannelView>.Holds(
                    $"The category still holds {inside.Count} channel{(inside.Count == 1 ? string.Empty : "s")}: {string.Join(", ", inside)}.",
                    inside);
            }
        }

        var view = ViewOf(channel);

        try
        {
            await channel.DeleteAsync(Options(reason, ct)).ConfigureAwait(false);
            return DiscordCall<DiscordChannelView>.Ok(view);
        }
        catch (HttpException e)
        {
            return Refusal<DiscordChannelView>(e, "delete the channel", "Manage Channels in the server");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not delete the channel");
            return DiscordCall<DiscordChannelView>.Failed("Could not delete the channel.");
        }
    }

    public async Task<DiscordCall<DiscordChannelView>> SetChannelPermissionsAsync(
        string guildId,
        string channelId,
        IReadOnlyList<DiscordOverwriteSet> set,
        string reason,
        CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordChannelView>.Failed(NoBotInServer);

        if (ParseId(channelId) is not { } cid || guild.GetChannel(cid) is not IGuildChannel channel)
            return DiscordCall<DiscordChannelView>.Missing("That channel is not in the server.");

        var options = Options(reason, ct);

        try
        {
            // Every target is found before anything changes, so a wrong id changes nothing.
            var targets = new List<(object Target, OverwritePermissions Permissions)>();
            foreach (var entry in set)
            {
                if (ParseId(entry.Id) is not { } id)
                    return DiscordCall<DiscordChannelView>.Bad($"{entry.Id} is not a Discord id.");

                object? target = entry.Target == DiscordOverwriteSet.Role
                    ? guild.GetRole(id)
                    : await MemberAsync(guild, id, options).ConfigureAwait(false);

                if (target is null)
                    return DiscordCall<DiscordChannelView>.Missing($"The {entry.Target} {entry.Id} is not in the server.");

                targets.Add((target, new OverwritePermissions((ulong)entry.Allow, (ulong)entry.Deny)));
            }

            // Settings first, so a channel being made private never has a moment with nothing on it.
            foreach (var (target, permissions) in targets)
            {
                if (target is IRole role)
                    await channel.AddPermissionOverwriteAsync(role, permissions, options).ConfigureAwait(false);
                else
                    await channel.AddPermissionOverwriteAsync((IUser)target, permissions, options).ConfigureAwait(false);
            }

            var keep = set.Select(s => (s.Target, s.Id)).ToHashSet();
            foreach (var existing in channel.PermissionOverwrites)
            {
                var targetKind = existing.TargetType == PermissionTarget.Role ? DiscordOverwriteSet.Role : DiscordOverwriteSet.Member;
                if (keep.Contains((targetKind, Text(existing.TargetId))))
                    continue;

                if (existing.TargetType == PermissionTarget.Role)
                {
                    if (guild.GetRole(existing.TargetId) is { } role)
                        await channel.RemovePermissionOverwriteAsync(role, options).ConfigureAwait(false);
                }
                else if (await MemberAsync(guild, existing.TargetId, options).ConfigureAwait(false) is { } user)
                {
                    await channel.RemovePermissionOverwriteAsync(user, options).ConfigureAwait(false);
                }
            }

            return DiscordCall<DiscordChannelView>.Ok(await FreshViewAsync(cid, channel, options).ConfigureAwait(false));
        }
        catch (HttpException e)
        {
            return Refusal<DiscordChannelView>(
                e, "set the channel's permissions", "Manage Roles, and can only allow or deny in a channel what it has there itself");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not set the channel's permissions");
            return DiscordCall<DiscordChannelView>.Failed("Could not set the channel's permissions.");
        }
    }

    public async Task<DiscordCall<DiscordLiveMessage>> DeleteLiveMessageAsync(
        string guildId, string channelId, string messageId, string reason, CancellationToken ct)
    {
        var found = LiveChannel(guildId, channelId);
        if (found.Status != DiscordCallStatus.Done)
            return new DiscordCall<DiscordLiveMessage>(found.Status, Error: found.Error);

        var (gid, channel) = found.Value;
        if (ParseId(messageId) is not { } mid)
            return DiscordCall<DiscordLiveMessage>.Missing("That is not a message id.");

        // Read first, so the answer (and the audit entry) can say which message went. A message
        // that is already gone is a 404, not a success.
        DiscordLiveMessage view;

        try
        {
            if (await channel.GetMessageAsync(mid, CacheMode.AllowDownload, Request(ct)).ConfigureAwait(false) is not { } message)
                return DiscordCall<DiscordLiveMessage>.Missing("That message is not in the channel.");

            view = LiveMessage(message, gid, channel);
        }
        catch (HttpException e)
        {
            return Refusal<DiscordLiveMessage>(e, "find the message", "View Channel and Read Message History in that channel");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not find the message to delete");
            return DiscordCall<DiscordLiveMessage>.Failed("Could not find the message to delete.");
        }

        try
        {
            await channel.DeleteMessageAsync(mid, Options(reason, ct)).ConfigureAwait(false);
            return DiscordCall<DiscordLiveMessage>.Ok(view);
        }
        catch (HttpException e)
        {
            return Refusal<DiscordLiveMessage>(e, "delete the message", "Manage Messages in that channel");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not delete the message");
            return DiscordCall<DiscordLiveMessage>.Failed("Could not delete the message.");
        }
    }

    public async Task<DiscordCall<DiscordLiveEvent>> DeleteLiveEventAsync(
        string guildId, string eventId, string reason, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordLiveEvent>.Failed(NoBotInServer);

        if (ParseId(eventId) is not { } id)
            return DiscordCall<DiscordLiveEvent>.Missing("That is not an event id.");

        try
        {
            if (await guild.GetEventAsync(id, Request(ct)).ConfigureAwait(false) is not { } found)
                return DiscordCall<DiscordLiveEvent>.Missing("That event is not in the server.");

            var view = LiveEvent(found, gid, _client.CurrentUser?.Id);
            await found.DeleteAsync(Options(reason, ct)).ConfigureAwait(false);
            return DiscordCall<DiscordLiveEvent>.Ok(view);
        }
        catch (HttpException e)
        {
            return Refusal<DiscordLiveEvent>(e, "delete the event", "Manage Events in the server");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not delete the event");
            return DiscordCall<DiscordLiveEvent>.Failed("Could not delete the event.");
        }
    }

    public async Task<DiscordCall<IReadOnlyList<DiscordLiveMessage>>> ReadLiveMessagesAsync(
        string guildId, string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct)
    {
        var found = LiveChannel(guildId, channelId);
        if (found.Status != DiscordCallStatus.Done)
            return new DiscordCall<IReadOnlyList<DiscordLiveMessage>>(found.Status, Error: found.Error);

        var (gid, channel) = found.Value;
        var before = ParseId(beforeId);
        var after = ParseId(afterId);
        var size = Math.Clamp(limit, 1, DiscordMessagePage.Size);

        try
        {
            // One request: the library queues it behind Discord's limit for the channel.
            var pages = before is { } b
                ? channel.GetMessagesAsync(b, Direction.Before, size, CacheMode.AllowDownload, Request(ct))
                : after is { } a
                    ? channel.GetMessagesAsync(a, Direction.After, size, CacheMode.AllowDownload, Request(ct))
                    : channel.GetMessagesAsync(size, CacheMode.AllowDownload, Request(ct));

            var messages = (await pages.FlattenAsync().ConfigureAwait(false))
                .OrderByDescending(m => m.Id)
                .Select(m => LiveMessage(m, gid, channel))
                .ToList();

            return DiscordCall<IReadOnlyList<DiscordLiveMessage>>.Ok(messages);
        }
        catch (HttpException e)
        {
            return Refusal<IReadOnlyList<DiscordLiveMessage>>(e, "read the messages", "View Channel and Read Message History in that channel");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read the messages");
            return DiscordCall<IReadOnlyList<DiscordLiveMessage>>.Failed("Could not read the messages.");
        }
    }

    public async Task<DiscordCall<DiscordLiveMessage>> ReadLiveMessageAsync(
        string guildId, string channelId, string messageId, CancellationToken ct)
    {
        var found = LiveChannel(guildId, channelId);
        if (found.Status != DiscordCallStatus.Done)
            return new DiscordCall<DiscordLiveMessage>(found.Status, Error: found.Error);

        var (gid, channel) = found.Value;
        if (ParseId(messageId) is not { } mid)
            return DiscordCall<DiscordLiveMessage>.Missing("That is not a message id.");

        try
        {
            return await channel.GetMessageAsync(mid, CacheMode.AllowDownload, Request(ct)).ConfigureAwait(false) is { } message
                ? DiscordCall<DiscordLiveMessage>.Ok(LiveMessage(message, gid, channel))
                : DiscordCall<DiscordLiveMessage>.Missing("That message is not in the channel.");
        }
        catch (HttpException e)
        {
            return Refusal<DiscordLiveMessage>(e, "read the message", "View Channel and Read Message History in that channel");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read the message");
            return DiscordCall<DiscordLiveMessage>.Failed("Could not read the message.");
        }
    }

    public async Task<DiscordCall<IReadOnlyList<DiscordLiveEvent>>> ReadLiveEventsAsync(string guildId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<IReadOnlyList<DiscordLiveEvent>>.Failed(NoBotInServer);

        try
        {
            var events = await guild.GetEventsAsync(Request(ct)).ConfigureAwait(false);
            var me = _client.CurrentUser?.Id;

            return DiscordCall<IReadOnlyList<DiscordLiveEvent>>.Ok(
                [.. events.OrderBy(e => e.StartTime).Select(e => LiveEvent(e, gid, me))]);
        }
        catch (HttpException e)
        {
            return Refusal<IReadOnlyList<DiscordLiveEvent>>(e, "read the events", "permission to see the server's events");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read the events");
            return DiscordCall<IReadOnlyList<DiscordLiveEvent>>.Failed("Could not read the events.");
        }
    }

    public async Task<DiscordCall<DiscordLiveEvent>> ReadLiveEventAsync(string guildId, string eventId, CancellationToken ct)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return DiscordCall<DiscordLiveEvent>.Failed(NoBotInServer);

        if (ParseId(eventId) is not { } id)
            return DiscordCall<DiscordLiveEvent>.Missing("That is not an event id.");

        try
        {
            return await guild.GetEventAsync(id, Request(ct)).ConfigureAwait(false) is { } found
                ? DiscordCall<DiscordLiveEvent>.Ok(LiveEvent(found, gid, _client.CurrentUser?.Id))
                : DiscordCall<DiscordLiveEvent>.Missing("That event is not in the server.");
        }
        catch (HttpException e)
        {
            return Refusal<DiscordLiveEvent>(e, "read the event", "permission to see the server's events");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Warning(e, "Could not read the event");
            return DiscordCall<DiscordLiveEvent>.Failed("Could not read the event.");
        }
    }

    private static RequestOptions Options(string reason, CancellationToken ct)
        => new() { AuditLogReason = reason, CancelToken = ct };

    /// <summary>The server and a channel of it that holds messages, or why not.</summary>
    private (DiscordCallStatus Status, string? Error, (ulong GuildId, IMessageChannel Channel) Value) LiveChannel(
        string guildId, string channelId)
    {
        if (ParseId(guildId) is not { } gid || _client.GetGuild(gid) is not { } guild)
            return (DiscordCallStatus.Failed, NoBotInServer, default);

        return ParseId(channelId) is { } cid && guild.GetChannel(cid) is IMessageChannel channel
            ? (DiscordCallStatus.Done, null, (gid, channel))
            : (DiscordCallStatus.NotFound, "That channel is not in the server, or holds no messages.", default);
    }

    private static DiscordCall<T> Refusal<T>(HttpException e, string doing, string needs)
        => e.HttpCode switch
        {
            HttpStatusCode.Forbidden => DiscordCall<T>.Refused($"Discord refused: the bot needs {needs}."),
            HttpStatusCode.NotFound => DiscordCall<T>.Missing("Discord does not know that."),
            _ => DiscordCall<T>.Failed($"Could not {doing}: Discord answered {(int)e.HttpCode}."),
        };

    private static bool HasTopic(string kind)
        => kind is DiscordChannelTypes.Text or DiscordChannelTypes.Announcement or DiscordChannelTypes.Forum;

    private static void Place(GuildChannelProperties p, DiscordChannelMake make, ulong? parent)
    {
        if (parent is { } category)
            p.CategoryId = category;

        if (make.Position is { } position)
            p.Position = position;

        if (make.Topic is not null && p is TextChannelProperties text)
            text.Topic = make.Topic;
    }

    private static void Apply(GuildChannelProperties p, DiscordChannelChange change, ulong? parent)
    {
        if (change.Name is not null)
            p.Name = change.Name;

        if (parent is { } category)
            p.CategoryId = category;
        else if (change.NoParent)
            p.CategoryId = new Optional<ulong?>(null);

        if (change.Position is { } position)
            p.Position = position;

        if (change.Topic is not null && p is TextChannelProperties text)
            text.Topic = change.Topic;
    }

    /// <summary>A member, from the session or else from Discord; null when they are not in the server.</summary>
    private async Task<IUser?> MemberAsync(SocketGuild guild, ulong id, RequestOptions options)
        => guild.GetUser(id) as IUser
            ?? await _client.Rest.GetGuildUserAsync(guild.Id, id, options).ConfigureAwait(false);

    /// <summary>The channel as Discord holds it now, read again because the session's copy lags a change.</summary>
    private async Task<DiscordChannelView> FreshViewAsync(ulong channelId, IGuildChannel fallback, RequestOptions options)
        => await _client.Rest.GetChannelAsync(channelId, options).ConfigureAwait(false) is IGuildChannel fresh
            ? ViewOf(fresh)
            : ViewOf(fallback);

    private static string? KindOf(IChannel channel)
        => channel.GetChannelType() switch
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

    private static DiscordChannelView ViewOf(IGuildChannel channel)
        => new(
            Text(channel.Id),
            channel.Name,
            KindOf(channel) ?? DiscordChannelTypes.Text,
            (channel as INestedChannel)?.CategoryId is { } parent ? Text(parent) : null,
            channel switch
            {
                IForumChannel forum => forum.Topic,
                ITextChannel text => text.Topic,
                _ => null,
            },
            channel.Position,
            $"https://discord.com/channels/{Text(channel.GuildId)}/{Text(channel.Id)}",
            [.. channel.PermissionOverwrites.Select(o => new DiscordOverwriteView(
                o.TargetType == PermissionTarget.Role ? DiscordOverwriteSet.Role : DiscordOverwriteSet.Member,
                Text(o.TargetId),
                DiscordPermissionNames.Of((long)o.Permissions.AllowValue),
                DiscordPermissionNames.Of((long)o.Permissions.DenyValue)))]);

    private static DiscordLiveMessage LiveMessage(IMessage message, ulong guildId, IMessageChannel channel)
        => new(
            Text(message.Id),
            Text(channel.Id),
            new DiscordLiveAuthor(
                message.Author.IsBot || message.Author.IsWebhook ? "bot" : "person",
                Text(message.Author.Id),
                message.Author.GlobalName ?? message.Author.Username),
            message.Content,
            [.. message.Embeds.Select(LiveEmbed)],
            [.. message.Attachments.Select(a => new DiscordLiveAttachment(
                a.Filename,
                a.Url,
                a.Size,
                a.ContentType,
                a.Width,
                a.Height))],
            message.CreatedAt,
            message.EditedTimestamp,
            $"https://discord.com/channels/{Text(guildId)}/{Text(channel.Id)}/{Text(message.Id)}",
            Camel(message.Type.ToString()),
            MessageFlagNames(message.Flags),
            message.IsPinned,
            message.Reference is { } reference
                ? new DiscordLiveReplyTo(
                    reference.ReferenceType is { IsSpecified: true, Value: MessageReferenceType.Forward } ? "forward" : "reply",
                    reference.MessageId.IsSpecified ? Text(reference.MessageId.Value) : null,
                    reference.ChannelId is { } referenceChannel ? Text(referenceChannel) : null)
                : null,
            new DiscordLiveMentions(
                [.. message.MentionedUserIds.Select(Text)],
                [.. message.MentionedRoleIds.Select(Text)],
                [.. message.MentionedChannelIds.Select(Text)],
                message.MentionedEveryone),
            [.. message.Reactions.Select(r => new DiscordLiveReaction(LiveEmoji(r.Key), r.Value.ReactionCount))],
            [.. message.Stickers.Select(s => new DiscordLiveSticker(Text(s.Id), s.Name, Camel(s.Format.ToString())))],
            message.Thread is { } thread ? new DiscordLiveThread(Text(thread.Id), thread.Name) : null,
            [.. message.Components.Select(LiveComponent)]);

    private static DiscordLiveEmbed LiveEmbed(IEmbed e)
        => new(
            Camel(e.Type.ToString()),
            e.Title,
            e.Description,
            e.Url,
            e.Color is { } colour ? $"#{colour.RawValue & 0xFFFFFF:x6}" : null,
            e.Timestamp,
            e.Footer is { } footer ? new DiscordLiveEmbedFooter(footer.Text, footer.IconUrl) : null,
            e.Author is { } author ? new DiscordLiveEmbedAuthor(author.Name, author.Url, author.IconUrl) : null,
            e.Image is { } image ? new DiscordLiveEmbedMedia(image.Url, image.Width, image.Height) : null,
            e.Thumbnail is { } thumbnail ? new DiscordLiveEmbedMedia(thumbnail.Url, thumbnail.Width, thumbnail.Height) : null,
            e.Video is { } video ? new DiscordLiveEmbedMedia(video.Url, video.Width, video.Height) : null,
            e.Provider is { } provider ? new DiscordLiveEmbedProvider(provider.Name, provider.Url) : null,
            [.. e.Fields.Select(f => new DiscordLiveEmbedField(f.Name, f.Value, f.Inline))]);

    private static DiscordLiveEmoji LiveEmoji(IEmote emote)
        => emote is Emote custom
            ? new DiscordLiveEmoji(custom.Name, Text(custom.Id), custom.Animated)
            : new DiscordLiveEmoji(emote.Name, null, false);

    private static DiscordLiveComponent LiveComponent(IMessageComponent component)
        => component switch
        {
            ActionRowComponent row => new DiscordLiveComponent(
                "row", null, null, null, null, null, null, null, null, null, [],
                [.. row.Components.Select(LiveComponent)]),
            ButtonComponent button => new DiscordLiveComponent(
                "button",
                button.Label,
                Camel(button.Style.ToString()),
                button.Emote is { } emote ? LiveEmoji(emote) : null,
                button.Url,
                button.CustomId,
                button.IsDisabled,
                null, null, null, [], []),
            SelectMenuComponent menu => new DiscordLiveComponent(
                component.Type == ComponentType.SelectMenu ? "menu" : Camel(component.Type.ToString()),
                null,
                null,
                null,
                null,
                menu.CustomId,
                menu.IsDisabled,
                menu.Placeholder,
                menu.MinValues,
                menu.MaxValues,
                [.. menu.Options.Select(o => new DiscordLiveMenuOption(
                    o.Label,
                    o.Value,
                    o.Description,
                    o.Emote is { } optionEmote ? LiveEmoji(optionEmote) : null,
                    o.IsDefault ?? false))],
                []),
            _ => new DiscordLiveComponent(
                Camel(component.Type.ToString()), null, null, null, null, null, null, null, null, null, [], []),
        };

    private static List<string> MessageFlagNames(MessageFlags? flags)
        => flags is not { } set
            ? []
            : [.. Enum.GetValues<MessageFlags>().Where(f => f != MessageFlags.None && set.HasFlag(f)).Select(f => Camel(f.ToString()))];

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static DiscordLiveEvent LiveEvent(RestGuildEvent e, ulong guildId, ulong? me)
    {
        var madeBy = MadeBy(e, me);
        var place = e.ChannelId is { } channel
            ? ("channel", Text(channel), (string?)null)
            : !string.IsNullOrWhiteSpace(e.Location)
                ? ("location", (string?)null, e.Location)
                : ((string?)null, (string?)null, (string?)null);

        return new DiscordLiveEvent(
            Text(e.Id),
            e.Name ?? string.Empty,
            e.Description,
            e.StartTime,
            e.EndTime,
            e.Status switch
            {
                GuildScheduledEventStatus.Active => "active",
                GuildScheduledEventStatus.Completed => "completed",
                GuildScheduledEventStatus.Cancelled => "cancelled",
                _ => "scheduled",
            },
            place.Item1,
            place.Item2,
            place.Item3,
            madeBy,
            e.Creator is { IsBot: true } bot ? bot.GlobalName ?? bot.Username : null,
            madeBy == DiscordEventMakers.Modbot,
            $"https://discord.com/events/{Text(guildId)}/{Text(e.Id)}",
            e.Type switch
            {
                GuildScheduledEventType.Stage => "stage",
                GuildScheduledEventType.Voice => "voice",
                GuildScheduledEventType.External => "external",
                _ => "none",
            },
            e.PrivacyLevel == GuildScheduledEventPrivacyLevel.Private ? "private" : "public",
            string.IsNullOrEmpty(e.CoverImageId)
                ? null
                : $"https://cdn.discordapp.com/guild-events/{Text(e.Id)}/{e.CoverImageId}.png?size=1024",
            e.UserCount,
            e.RecurrenceRule is { } rule ? LiveRepeat(rule) : null);
    }

    private static DiscordLiveRepeat LiveRepeat(GuildScheduledEventRecurrenceRule rule)
        => new(
            rule.StartsAt,
            rule.EndsAt,
            Camel(rule.Frequency.ToString()),
            rule.Interval,
            [.. (rule.ByWeekday ?? []).Select(d => Camel(d.ToString()))],
            [.. (rule.ByNWeekday ?? []).Select(n => new DiscordLiveNthWeekday(n.Week, Camel(n.Day.ToString())))],
            [.. (rule.ByMonth ?? []).Select(m => (int)m)],
            [.. (rule.ByMonthDay ?? []).Select(d => (int)d)],
            [.. (rule.ByYearDay ?? []).Select(d => (int)d)],
            rule.Count);
}
