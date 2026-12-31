using Modbot.Discord.Gateway;

namespace Modbot.Discord.Tests.Fakes;

/// <summary>
/// A gateway that records what the bot asked of it and never opens a socket. Tests raise its
/// events by hand.
/// </summary>
public sealed class FakeGateway : IDiscordGateway
{
    private readonly Queue<DiscordPostOutcome> _outcomes = new();

    public DiscordGatewayState State { get; set; } = DiscordGatewayState.Disconnected;

    public event Func<Task>? Ready;

    public event Func<Task>? Resumed;

    public event Func<DiscordDisconnect, Task>? Disconnected;

    public event Func<DiscordCommandCall, Task>? CommandReceived;

    public event Func<string, DiscordChannelSnapshot, Task>? ChannelChanged;

    public event Func<string, string, Task>? ChannelRemoved;

    public event Func<string, Task>? ServerChanged;

    public event Func<DiscordMemberJoin, Task>? MemberJoined;

    public Task RaiseMemberJoinedAsync(DiscordMemberJoin member)
        => AllAsync(MemberJoined, handler => handler(member));

    /// <summary>What the session was made with.</summary>
    public DiscordGatewayOptions Options { get; set; } = new();

    /// <summary>Every direct message sent, in order.</summary>
    public List<(string UserId, string Text, IReadOnlyList<DiscordLinkButton> Links)> DirectMessages { get; } = [];

    /// <summary>Every mention posted, in order.</summary>
    public List<(string ChannelId, string UserId, string Text, IReadOnlyList<DiscordLinkButton> Links)> Mentions { get; } = [];

    /// <summary>Set to make direct messages fail as closed DMs do.</summary>
    public bool DirectMessagesClosed { get; set; }

    /// <summary>Every role change, in order: added or removed, member, role.</summary>
    public List<(bool Added, string GuildId, string UserId, string RoleId)> RoleChanges { get; } = [];

    /// <summary>Members Discord will say are not in the server.</summary>
    public HashSet<string> NotInServer { get; } = [];

    /// <summary>Set to make every role change fail with this sentence.</summary>
    public string? RoleError { get; set; }

    /// <summary>Set to make the next direct messages blow up, as a crash would, before anything is recorded.</summary>
    public Exception? DirectMessageCrash { get; set; }

    /// <summary>Set to make the next direct message come back with this answer, once.</summary>
    public DiscordPostOutcome? NextDirectMessageOutcome { get; set; }

    public Task<DiscordPostOutcome> SendDirectMessageAsync(
        string userId, string text, IReadOnlyList<DiscordLinkButton>? links, CancellationToken ct)
    {
        if (DirectMessageCrash is not null)
            throw DirectMessageCrash;

        if (NextDirectMessageOutcome is { } next)
        {
            NextDirectMessageOutcome = null;
            return Task.FromResult(next);
        }

        if (DirectMessagesClosed)
        {
            return Task.FromResult(new DiscordPostOutcome(
                false, "That member does not accept direct messages.", Permanent: true, DirectMessagesClosed: true));
        }

        DirectMessages.Add((userId, text, links ?? []));
        return Task.FromResult(DiscordPostOutcome.Posted((_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public Task<DiscordPostOutcome> MentionAsync(
        string channelId, string userId, string text, IReadOnlyList<DiscordLinkButton>? links, CancellationToken ct)
    {
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        Mentions.Add((channelId, userId, text, links ?? []));
        return Task.FromResult(DiscordPostOutcome.Posted((_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>The action buttons on each direct message and mention, by the text it was sent with.</summary>
    public List<(string UserId, string Text, IReadOnlyList<DiscordActionButton> Actions)> ActionMessages { get; } = [];

    public Task<DiscordPostOutcome> SendWelcomeDirectMessageAsync(
        string userId, string text, IReadOnlyList<DiscordActionButton> actions, CancellationToken ct)
        => SendDirectMessageAsync(userId, text, null, actions, ct);

    /// <summary>Who got the mention that stands in for a welcome, sent or not, in order.</summary>
    public List<string> WelcomeMentionTries { get; } = [];

    public Task<DiscordPostOutcome> SendWelcomeMentionAsync(
        string channelId, string userId, string text, IReadOnlyList<DiscordActionButton> actions, CancellationToken ct)
    {
        WelcomeMentionTries.Add(userId);
        return MentionAsync(channelId, userId, text, null, actions, ct);
    }

    public async Task<DiscordPostOutcome> SendDirectMessageAsync(
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        var outcome = await SendDirectMessageAsync(userId, text, links, ct);
        if (outcome.Sent)
            ActionMessages.Add((userId, text, actions ?? []));

        return outcome;
    }

    public async Task<DiscordPostOutcome> MentionAsync(
        string channelId,
        string userId,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        var outcome = await MentionAsync(channelId, userId, text, links, ct);
        if (outcome.Sent)
            ActionMessages.Add((userId, text, actions ?? []));

        return outcome;
    }

    /// <summary>Every message posted or rewritten with action buttons: channel, message, text, buttons.</summary>
    public List<(string ChannelId, string MessageId, string? Text, IReadOnlyList<DiscordActionButton> Actions)> ActionPosts { get; } = [];

    public Task<DiscordPostOutcome> PostWithActionsAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        var messageId = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Posts.Add((channelId, embeds));
        ActionPosts.Add((channelId, messageId, text, actions ?? []));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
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
        var outcome = _editOutcomes.Count > 0 ? _editOutcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        ActionPosts.Add((channelId, messageId, text, actions ?? []));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Every message posted or rewritten with drop-down lists: channel, message, text, lists.</summary>
    public List<(string ChannelId, string MessageId, string? Text, IReadOnlyList<DiscordSelectMenu> Lists)> ListPosts { get; } = [];

    public Task<DiscordPostOutcome> PostWithListsAsync(
        string channelId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordSelectMenu> lists,
        CancellationToken ct)
    {
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        var messageId = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Posts.Add((channelId, embeds));
        ListPosts.Add((channelId, messageId, text, lists));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    public Task<DiscordPostOutcome> EditWithListsAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordSelectMenu> lists,
        CancellationToken ct)
    {
        var outcome = _editOutcomes.Count > 0 ? _editOutcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        ListPosts.Add((channelId, messageId, text, lists));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Every role menu posted or rewritten: channel, message, text, buttons, drop-down list.</summary>
    public List<(string ChannelId, string MessageId, string Text, IReadOnlyList<DiscordActionButton> Buttons, DiscordSelectMenu? Select)> MenuPosts { get; } = [];

    public Task<DiscordPostOutcome> PostMenuAsync(
        string channelId,
        string text,
        IReadOnlyList<DiscordActionButton> buttons,
        DiscordSelectMenu? select,
        CancellationToken ct)
    {
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        var messageId = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        MenuPosts.Add((channelId, messageId, text, buttons, select));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    public Task<DiscordPostOutcome> EditMenuAsync(
        string channelId,
        string messageId,
        string text,
        IReadOnlyList<DiscordActionButton> buttons,
        DiscordSelectMenu? select,
        CancellationToken ct)
    {
        var outcome = _editOutcomes.Count > 0 ? _editOutcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        MenuPosts.Add((channelId, messageId, text, buttons, select));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Every invite pause asked for: server and until when.</summary>
    public List<(string GuildId, DateTimeOffset Until)> InvitePauses { get; } = [];

    /// <summary>Set to make pausing invites fail with this sentence.</summary>
    public string? PauseInvitesError { get; set; }

    public Task<DiscordPostOutcome> PauseInvitesAsync(string guildId, DateTimeOffset until, CancellationToken ct)
    {
        if (PauseInvitesError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        InvitePauses.Add((guildId, until));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    /// <summary>The server's invites as Discord reports them now. Tests change the counts to stand for people joining.</summary>
    public List<DiscordInviteSnapshot> Invites { get; } = [];

    /// <summary>Set to make reading invites fail as if the bot lacked Manage Server.</summary>
    public bool InvitesRefused { get; set; }

    /// <summary>Every invite made through <see cref="CreateInviteAsync"/>: channel and reason.</summary>
    public List<(string ChannelId, string Reason)> InvitesMade { get; } = [];


    /// <summary>What <see cref="ReadStructure"/> answers; null for a bot that is not in the server.</summary>
    public Modbot.Core.Discord.ServerStructure? Structure { get; set; }

    /// <summary>Every role whose permissions were set through <see cref="SetRolePermissionsAsync"/>.</summary>
    public List<(string RoleId, long Permissions, string Reason)> RolesSet { get; } = [];

    /// <summary>Every channel changed through <see cref="SetChannelOverwritesAsync"/>.</summary>
    public List<(string ChannelId, IReadOnlyList<Modbot.Core.Discord.SnapshotOverwriteSet> Set, IReadOnlyList<string> Removed)> ChannelsSet { get; } = [];

    /// <summary>What the next change in Discord comes back as, when it should fail.</summary>
    public Modbot.Core.Discord.DiscordEditResult? EditRefused { get; set; }

    public Modbot.Core.Discord.ServerStructure? ReadStructure(string guildId) => Structure;

    public Task<Modbot.Core.Discord.DiscordEditResult> SetRolePermissionsAsync(
        string guildId, string roleId, long permissions, string reason, CancellationToken ct)
    {
        if (EditRefused is { } refused)
            return Task.FromResult(refused);

        RolesSet.Add((roleId, permissions, reason));
        return Task.FromResult(Modbot.Core.Discord.DiscordEditResult.Ok(1));
    }

    public Task<Modbot.Core.Discord.DiscordEditResult> SetChannelOverwritesAsync(
        string guildId,
        string channelId,
        IReadOnlyList<Modbot.Core.Discord.SnapshotOverwriteSet> set,
        IReadOnlyList<string> removeRoleIds,
        string reason,
        CancellationToken ct)
    {
        if (EditRefused is { } refused)
            return Task.FromResult(refused);

        ChannelsSet.Add((channelId, set, removeRoleIds));
        return Task.FromResult(Modbot.Core.Discord.DiscordEditResult.Ok(set.Count + removeRoleIds.Count));
    }

    public event Func<string, DiscordInviteSnapshot, Task>? InviteCreated;

    public event Func<string, string, Task>? InviteDeleted;

    public Task<DiscordInviteRead> ReadInvitesAsync(string guildId, CancellationToken ct)
        => Task.FromResult(InvitesRefused
            ? DiscordInviteRead.Failed("The bot needs Manage Server to read the server's invites.", missingPermission: true)
            : new DiscordInviteRead([.. Invites], null, false));

    public Task<DiscordInviteMade> CreateInviteAsync(string guildId, string channelId, string reason, CancellationToken ct)
    {
        if (InvitesRefused)
            return Task.FromResult(DiscordInviteMade.Failed("The bot needs Create Invite in that channel.", missingPermission: true));

        InvitesMade.Add((channelId, reason));
        var invite = new DiscordInviteSnapshot($"made{InvitesMade.Count}", 0, 0, channelId, null, null);
        Invites.Add(invite);
        return Task.FromResult(new DiscordInviteMade(invite, null, false));
    }

    public Task RaiseInviteCreatedAsync(string guildId, DiscordInviteSnapshot invite)
        => InviteCreated?.Invoke(guildId, invite) ?? Task.CompletedTask;

    public Task RaiseInviteDeletedAsync(string guildId, string code)
        => InviteDeleted?.Invoke(guildId, code) ?? Task.CompletedTask;

    public Task<DiscordRoleOutcome> AddRoleAsync(string guildId, string userId, string roleId, CancellationToken ct)
        => RoleAsync(true, guildId, userId, roleId);

    public Task<DiscordRoleOutcome> RemoveRoleAsync(string guildId, string userId, string roleId, CancellationToken ct)
        => RoleAsync(false, guildId, userId, roleId);

    public Task<DiscordRoleOutcome> ChangeRoleAsync(
        string guildId, string userId, string roleId, bool add, string reason, CancellationToken ct)
    {
        RoleReasons.Add(reason);
        return RoleAsync(add, guildId, userId, roleId);
    }

    /// <summary>The reason given for each role change made through <see cref="ChangeRoleAsync"/>.</summary>
    public List<string> RoleReasons { get; } = [];

    /// <summary>Member and role pairs the test says Modbot itself just gave.</summary>
    public HashSet<(string UserId, string RoleId)> GivenByModbot { get; } = [];

    public bool GrantedByModbot(string guildId, string userId, string roleId) => GivenByModbot.Contains((userId, roleId));

    /// <summary>Every permission removal asked for: server, role, the permissions, the reason.</summary>
    public List<(string GuildId, string RoleId, long Permissions, string Reason)> PermissionRemovals { get; } = [];

    public Task<DiscordRoleOutcome> RemovePermissionsAsync(
        string guildId, string roleId, long permissions, string reason, CancellationToken ct)
    {
        if (RoleError is { } error)
            return Task.FromResult(DiscordRoleOutcome.Failed(error));

        PermissionRemovals.Add((guildId, roleId, permissions, reason));
        return Task.FromResult(DiscordRoleOutcome.Ok);
    }

    /// <summary>The bot's own Discord account id, as the sync reads it back off its own actions.</summary>
    public string? BotUserId { get; set; } = "999000999";

    /// <summary>Who owns the server, as the session sees it.</summary>
    public string? OwnerId { get; set; }

    public string? GuildOwnerId(string guildId) => OwnerId;

    /// <summary>Every ban, unban and removal asked for, in order.</summary>
    public List<(string Action, string GuildId, string UserId, string Reason)> Moderation { get; } = [];

    /// <summary>Set to make every ban, unban and removal fail as a missing permission does.</summary>
    public string? ModerationRefused { get; set; }

    /// <summary>Set to make every ban, unban and removal fail for some other reason.</summary>
    public string? ModerationError { get; set; }

    /// <summary>People Discord will say are already banned, or were never banned.</summary>
    public HashSet<string> NothingToDo { get; } = [];

    public Task<DiscordModerationOutcome> BanAsync(
        string guildId, string userId, string reason, int deleteMessageDays, CancellationToken ct)
        => ModerationAsync("ban", guildId, userId, reason);

    public Task<DiscordModerationOutcome> UnbanAsync(string guildId, string userId, string reason, CancellationToken ct)
        => ModerationAsync("unban", guildId, userId, reason);

    public Task<DiscordModerationOutcome> RemoveAsync(string guildId, string userId, string reason, CancellationToken ct)
        => ModerationAsync("remove", guildId, userId, reason);

    /// <summary>Who the Discord server has banned. Null makes the ban list unreadable.</summary>
    public List<string>? Banned { get; set; } = [];

    /// <summary>The reason each banned id carries in the ban list, where a test gives one.</summary>
    public Dictionary<string, string> BanReasons { get; } = [];

    /// <summary>How many times the whole ban list was read.</summary>
    public int BanListReads { get; private set; }

    public Task<IReadOnlyList<DiscordBanSnapshot>?> ReadBansAsync(string guildId, CancellationToken ct)
    {
        BanListReads++;
        return Task.FromResult<IReadOnlyList<DiscordBanSnapshot>?>(Banned?
            .Select(id => new DiscordBanSnapshot(id, $"user{id}", Reason: BanReasons.GetValueOrDefault(id)))
            .ToList());
    }

    /// <summary>Members as a live read sees them, by id, for <see cref="RemoveCheckedAsync"/>. Missing: no roles.</summary>
    public Dictionary<string, DiscordMemberSnapshot> LiveMembers { get; } = new(StringComparer.Ordinal);

    /// <summary>Awaited as a checked removal starts, with the id of the member it is for.</summary>
    public Func<string, Task>? BeforeCheckedRemoval { get; set; }

    public async Task<DiscordCheckedRemoval> RemoveCheckedAsync(
        string guildId, string userId, string reason, Func<DiscordMemberSnapshot, bool> mayRemove, CancellationToken ct)
    {
        if (BeforeCheckedRemoval is not null)
            await BeforeCheckedRemoval(userId);

        if (NotInServer.Contains(userId))
            return new DiscordCheckedRemoval(DiscordModerationOutcome.Already);

        var member = LiveMembers.GetValueOrDefault(userId)
                     ?? new DiscordMemberSnapshot(userId, "member", "member", null, false, null, [], null);

        if (!mayRemove(member))
            return new DiscordCheckedRemoval(DiscordModerationOutcome.Already, Kept: true, Member: member);

        return new DiscordCheckedRemoval(await ModerationAsync("remove", guildId, userId, reason), Member: member);
    }

    private Task<DiscordModerationOutcome> ModerationAsync(string action, string guildId, string userId, string reason)
    {
        if (ModerationRefused is { } refused)
            return Task.FromResult(DiscordModerationOutcome.Refused(refused));

        if (ModerationError is { } error)
            return Task.FromResult(DiscordModerationOutcome.Failed(error));

        if (NothingToDo.Contains(userId))
            return Task.FromResult(DiscordModerationOutcome.Already);

        Moderation.Add((action, guildId, userId, reason));
        return Task.FromResult(DiscordModerationOutcome.Ok);
    }

    private Task<DiscordRoleOutcome> RoleAsync(bool added, string guildId, string userId, string roleId)
    {
        if (NotInServer.Contains(userId))
            return Task.FromResult(DiscordRoleOutcome.MemberNotInServer);

        if (RoleError is { } error)
            return Task.FromResult(DiscordRoleOutcome.Failed(error));

        RoleChanges.Add((added, guildId, userId, roleId));
        return Task.FromResult(DiscordRoleOutcome.Ok);
    }

    /// <summary>What <see cref="ReadServer"/> answers. Null means the bot is not in the server.</summary>
    public DiscordServerSnapshot? Server { get; set; }

    public int ReadServerCalls { get; private set; }

    public DiscordServerSnapshot? ReadServer(string guildId)
    {
        ReadServerCalls++;
        return Server is { } server && server.GuildId == guildId ? server : null;
    }

    public Task RaiseChannelChangedAsync(string guildId, DiscordChannelSnapshot channel)
        => ChannelChanged?.Invoke(guildId, channel) ?? Task.CompletedTask;

    public Task RaiseChannelRemovedAsync(string guildId, string channelId)
        => ChannelRemoved?.Invoke(guildId, channelId) ?? Task.CompletedTask;

    public Task RaiseServerChangedAsync(string guildId)
        => ServerChanged?.Invoke(guildId) ?? Task.CompletedTask;

    public List<(string ChannelId, IReadOnlyList<DiscordEmbedContent> Embeds)> Posts { get; } = [];

    /// <summary>Every message posted with a line of text above it, in order, with its id.</summary>
    public List<(string ChannelId, string MessageId, string? Text, IReadOnlyList<DiscordEmbedContent> Embeds, IReadOnlyList<DiscordLinkButton> Links)> Messages { get; } = [];

    /// <summary>Every rewrite, in order. The message id says which card was changed.</summary>
    public List<(string ChannelId, string MessageId, string? Text, IReadOnlyList<DiscordEmbedContent> Embeds, IReadOnlyList<DiscordLinkButton> Links)> Edits { get; } = [];

    /// <summary>
    /// The pictures sent with each message, by message id, so a test can see what was uploaded and
    /// what was not.
    /// </summary>
    /// <remarks>
    /// An edit records what it was given, which is null when the caller left the message's files
    /// alone -- the whole point of a card that is rewritten every minute. An edit key is the
    /// message id with the number of the edit after it, so one message's edits do not overwrite
    /// each other.
    /// </remarks>
    public Dictionary<string, IReadOnlyList<DiscordPicture>?> PicturesSent { get; } = new(StringComparer.Ordinal);

    /// <summary>The pictures each rewrite was given, in order. Null means "keep what is there".</summary>
    public List<IReadOnlyList<DiscordPicture>?> EditPictures { get; } = [];

    private int _nextMessageId = 1000;

    public List<string> Tokens { get; } = [];

    public string? RegisteredGuildId { get; private set; }

    public IReadOnlyList<DiscordCommandDefinition> RegisteredCommands { get; private set; } = [];

    public int RegisterCalls { get; private set; }

    public bool Disposed { get; private set; }

    public bool DisconnectCalled { get; private set; }

    /// <summary>Set to make the next <see cref="ConnectAsync"/> throw with this message.</summary>
    public string? ConnectError { get; set; }

    /// <summary>Set to make <see cref="RegisterGuildCommandsAsync"/> throw.</summary>
    public string? RegisterError { get; set; }

    /// <summary>Whether <see cref="ConnectAsync"/> moves straight to <c>Ready</c> or waits for the test.</summary>
    public bool ReadyOnConnect { get; set; }

    public void FailNextPost(string error, bool permanent = false)
        => _outcomes.Enqueue(DiscordPostOutcome.Failed(error, permanent));

    /// <summary>The next post or mention answers this; a refusal lands nothing.</summary>
    public void AnswerNextMention(DiscordPostOutcome answer) => _outcomes.Enqueue(answer);

    /// <summary>Makes the next rewrite fail. Separate queue: posting and editing fail apart.</summary>
    public void FailNextEdit(string error, bool permanent = false, bool notFound = false)
        => _editOutcomes.Enqueue(DiscordPostOutcome.Failed(error, permanent, notFound));

    private readonly Queue<DiscordPostOutcome> _editOutcomes = new();

    public Task ConnectAsync(string token, CancellationToken ct)
    {
        Tokens.Add(token);

        if (ConnectError is { } error)
            throw new InvalidOperationException(error);

        State = ReadyOnConnect ? DiscordGatewayState.Ready : DiscordGatewayState.Connecting;
        return Task.CompletedTask;
    }

    public Task<int> RegisterGuildCommandsAsync(
        string guildId, IReadOnlyList<DiscordCommandDefinition> commands, CancellationToken ct)
    {
        RegisterCalls++;

        if (RegisterError is { } error)
            throw new InvalidOperationException(error);

        RegisteredGuildId = guildId;
        RegisteredCommands = commands;
        return Task.FromResult(commands.Count);
    }

    public Task<DiscordPostOutcome> PostAsync(
        string channelId, IReadOnlyList<DiscordEmbedContent> embeds, CancellationToken ct)
    {
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : DiscordPostOutcome.Ok;

        if (outcome.Sent)
            Posts.Add((channelId, embeds));

        return Task.FromResult(outcome);
    }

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
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;

        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        var messageId = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        Posts.Add((channelId, embeds));
        Messages.Add((channelId, messageId, text, embeds, links ?? []));
        PicturesSent[messageId] = pictures;
        ActionsSent[messageId] = actions ?? [];

        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Every message posted that pinged a role, in order: the only kind that pings one.</summary>
    public List<(string ChannelId, string MessageId, string RoleId)> RolePings { get; } = [];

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
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : null;

        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        var messageId = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        Posts.Add((channelId, embeds));
        Messages.Add((channelId, messageId, $"<@&{roleId}>", embeds, links ?? []));
        PicturesSent[messageId] = pictures;
        ActionsSent[messageId] = actions ?? [];
        RolePings.Add((channelId, messageId, roleId));

        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>The buttons the bot answers that each posted message carried, by message id.</summary>
    public Dictionary<string, IReadOnlyList<DiscordActionButton>> ActionsSent { get; } = new(StringComparer.Ordinal);

    /// <summary>Every card marked as dealt with, in order.</summary>
    public List<(string ChannelId, string MessageId, string Line, string RemoveButtonsStarting)> Handled { get; } = [];

    public Task<DiscordPostOutcome> MarkHandledAsync(
        string channelId, string messageId, string line, string removeButtonsStarting, CancellationToken ct)
    {
        Handled.Add((channelId, messageId, line, removeButtonsStarting));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    public event Func<DiscordFormSubmit, Task>? FormSubmitted;

    public Task RaiseFormAsync(DiscordFormSubmit submit)
        => FormSubmitted?.Invoke(submit) ?? Task.CompletedTask;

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
        EditAsync(channelId, messageId, text, embeds, links, pictures, actions: null, ct);

    /// <summary>The buttons the bot answers that each edit set, in the order of <see cref="Edits"/>.</summary>
    public List<IReadOnlyList<DiscordActionButton>> EditActions { get; } = [];

    /// <summary>
    /// As the real gateway: a card marked as dealt with (<see cref="MarkHandledAsync"/>) has text, so
    /// a repeat is refused and the card left alone; otherwise an edit that leaves the text as it is.
    /// </summary>
    public Task<DiscordPostOutcome> FoldRepeatAsync(
        string channelId,
        string messageId,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        if (Handled.Any(h => h.ChannelId == channelId && h.MessageId == messageId))
            return Task.FromResult(DiscordPostOutcome.Failed("Somebody acted on that card.", permanent: true));

        return EditAsync(channelId, messageId, null, embeds, links, pictures, actions, ct);
    }

    public Task<DiscordPostOutcome> EditAsync(
        string channelId,
        string messageId,
        string? text,
        IReadOnlyList<DiscordEmbedContent> embeds,
        IReadOnlyList<DiscordLinkButton>? links,
        IReadOnlyList<DiscordPicture>? pictures,
        IReadOnlyList<DiscordActionButton>? actions,
        CancellationToken ct)
    {
        var outcome = _editOutcomes.Count > 0 ? _editOutcomes.Dequeue() : null;

        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        Edits.Add((channelId, messageId, text, embeds, links ?? []));
        EditPictures.Add(pictures);
        EditActions.Add(actions ?? []);

        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Every message deleted, in order.</summary>
    public List<(string ChannelId, string MessageId, string Reason)> Deleted { get; } = [];

    /// <summary>Every timeout, in order.</summary>
    public List<(string GuildId, string UserId, TimeSpan Duration, string Reason)> TimedOut { get; } = [];

    /// <summary>
    /// Makes the next delete fail. Its own queue, apart from posting and editing. <paramref name="notFound"/>
    /// is Discord's 404, the post is already gone; <paramref name="permanent"/> alone is a refusal (403).
    /// </summary>
    public void FailNextDelete(string error, bool permanent = false, bool notFound = false)
        => _deleteOutcomes.Enqueue(DiscordPostOutcome.Failed(error, permanent || notFound, notFound));

    private readonly Queue<DiscordPostOutcome> _deleteOutcomes = new();

    public Task<DiscordPostOutcome> DeleteMessageAsync(string channelId, string messageId, string reason, CancellationToken ct)
    {
        if (_deleteOutcomes.Count > 0)
            return Task.FromResult(_deleteOutcomes.Dequeue());

        Deleted.Add((channelId, messageId, reason));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    // ── Posts ────────────────────────────────────────────────────────────────────────────────

    /// <summary>One post the fake was asked to send.</summary>
    public sealed record SentPost(string ChannelId, string? MessageId, string Text, string? RoleId, IReadOnlyList<DiscordPicture> Pictures);

    /// <summary>Every post send asked for, in order, whatever came of it.</summary>
    public List<SentPost> PostSends { get; } = [];

    /// <summary>Every post edit, in order: channel, message, the new text.</summary>
    public List<(string ChannelId, string MessageId, string Text)> PostEdits { get; } = [];

    /// <summary>Every publish to followers, in order.</summary>
    public List<(string ChannelId, string MessageId)> Published { get; } = [];

    /// <summary>Every look asked for, in order: the channel, the id it read after, and how many.</summary>
    public List<(string ChannelId, string? AfterId, int Limit)> RecentReads { get; } = [];

    /// <summary>The time the fake's message ids are made from, so a look after a time finds them.</summary>
    public Func<DateTimeOffset> PostClock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Set to make every publish fail with this sentence.</summary>
    public string? PublishError { get; set; }

    private readonly Queue<(DiscordPostOutcome Answer, bool Landed)> _postAnswers = new();

    private ulong _postSequence;

    /// <summary>The next post send answers this, and nothing lands in the channel.</summary>
    public void AnswerNextPost(DiscordPostOutcome answer) => _postAnswers.Enqueue((answer, false));

    /// <summary>
    /// The next post send gets no clear answer. With <paramref name="landed"/> the message is in the
    /// channel anyway, the way a timeout after Discord took it looks.
    /// </summary>
    public void NoClearAnswerToNextPost(bool landed) =>
        _postAnswers.Enqueue((DiscordPostOutcome.NoClearAnswer("Discord gave no answer: timed out"), landed));

    public Task<DiscordPostOutcome> SendPostAsync(
        string channelId, string text, string? roleId, IReadOnlyList<DiscordPicture>? pictures, CancellationToken ct)
    {
        var files = pictures ?? [];

        if (_postAnswers.Count > 0)
        {
            var (answer, landed) = _postAnswers.Dequeue();
            var landedId = landed ? Land(channelId, text, files) : null;
            PostSends.Add(new SentPost(channelId, landedId, text, roleId, files));
            return Task.FromResult(answer);
        }

        var messageId = Land(channelId, text, files);
        PostSends.Add(new SentPost(channelId, messageId, text, roleId, files));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    /// <summary>Puts a message by the bot in the channel's history, with an id made from <see cref="PostClock"/>.</summary>
    public string Land(string channelId, string text, IReadOnlyList<DiscordPicture> files, string? authorId = null)
    {
        var id = (ulong.Parse(Modbot.Core.Posts.PostRules.DiscordIdAt(PostClock()), System.Globalization.CultureInfo.InvariantCulture)
                  + ++_postSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (!History.TryGetValue(channelId, out var list))
            History[channelId] = list = [];

        list.Add(new DiscordMessageSnapshot(
            id,
            "111111111111111111",
            channelId,
            null,
            authorId ?? BotUserId ?? "999000999",
            "Modbot",
            true,
            PostClock(),
            null,
            text,
            files.Select(f => new DiscordAttachmentSnapshot(f.Name, "image/png", f.Bytes.Length, "https://cdn.discordapp.com/" + f.Name)).ToList(),
            0,
            null,
            0,
            false));

        return id;
    }

    /// <summary>Every ping sent, in order: the channel, who was pinged, the text, and the links.</summary>
    public List<(string ChannelId, IReadOnlyList<string> UserIds, string Text, IReadOnlyList<DiscordLinkButton> Links)> Pings { get; } = [];

    public Task<DiscordPostOutcome> SendPingAsync(
        string channelId,
        IReadOnlyList<string> userIds,
        string text,
        IReadOnlyList<DiscordLinkButton>? links,
        CancellationToken ct)
    {
        Pings.Add((channelId, userIds, text, links ?? []));

        if (_postAnswers.Count > 0)
        {
            var (answer, landed) = _postAnswers.Dequeue();
            if (landed)
                Land(channelId, text, []);
            return Task.FromResult(answer);
        }

        return Task.FromResult(DiscordPostOutcome.Posted(Land(channelId, text, [])));
    }

    public Task<DiscordPostOutcome> EditPostAsync(string channelId, string messageId, string text, CancellationToken ct)
    {
        var outcome = _editOutcomes.Count > 0 ? _editOutcomes.Dequeue() : null;
        if (outcome is { Sent: false })
            return Task.FromResult(outcome);

        PostEdits.Add((channelId, messageId, text));
        return Task.FromResult(DiscordPostOutcome.Posted(messageId));
    }

    public Task<DiscordPostOutcome> PublishAsync(string channelId, string messageId, CancellationToken ct)
    {
        if (PublishError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        Published.Add((channelId, messageId));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    public Task<DiscordMessagePage> ReadRecentAsync(string channelId, string? afterMessageId, int limit, CancellationToken ct)
    {
        RecentReads.Add((channelId, afterMessageId, limit));

        if (NoAccess.Contains(channelId))
            return Task.FromResult(DiscordMessagePage.Failed("The bot may not read this channel's history.", noAccess: true));

        var page = (History.TryGetValue(channelId, out var list) ? list : [])
            .Where(m => afterMessageId is null || Number(m.Id) > Number(afterMessageId))
            .OrderBy(m => Number(m.Id))
            .Take(limit)
            .OrderByDescending(m => Number(m.Id))
            .ToList();

        return Task.FromResult(new DiscordMessagePage(
            page,
            page.Count > 0 ? page[^1].Id : null,
            page.Count > 0 ? page[0].Id : null,
            Full: page.Count >= limit));
    }

    // ── Server events ────────────────────────────────────────────────────────────────────────

    /// <summary>A server event as the fake holds it: what it says, and whether it started or ended.</summary>
    public sealed record FakeServerEvent(string GuildId, string Id, DiscordScheduledEventDetails Details, bool Started, bool Ended);

    /// <summary>Every server event the bot made, by id, as it stands now.</summary>
    public Dictionary<string, FakeServerEvent> ServerEvents { get; } = new(StringComparer.Ordinal);

    /// <summary>Every create, update and end, in order: <c>create</c>, <c>update</c> or <c>end</c>, and the event id.</summary>
    public List<(string Action, string EventId)> ServerEventCalls { get; } = [];

    /// <summary>Set to make every server event call fail with this sentence.</summary>
    public string? ServerEventError { get; set; }

    public Task<DiscordPostOutcome> CreateEventAsync(string guildId, DiscordScheduledEventDetails details, CancellationToken ct)
    {
        if (ServerEventError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        var id = (_nextMessageId++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        ServerEvents[id] = new FakeServerEvent(guildId, id, details, Started: false, Ended: false);
        ServerEventCalls.Add(("create", id));

        return Task.FromResult(DiscordPostOutcome.Posted(id));
    }

    public Task<DiscordPostOutcome> UpdateEventAsync(
        string guildId, string eventId, DiscordScheduledEventDetails details, bool start, CancellationToken ct)
    {
        if (ServerEventError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        if (!ServerEvents.TryGetValue(eventId, out var existing) || existing.Ended)
            return Task.FromResult(DiscordPostOutcome.Failed(DiscordScheduledEventDetails.Gone, permanent: true));

        ServerEvents[eventId] = existing with { Details = details, Started = existing.Started || start };
        ServerEventCalls.Add(("update", eventId));

        return Task.FromResult(DiscordPostOutcome.Posted(eventId));
    }

    public Task<DiscordPostOutcome> EndEventAsync(string guildId, string eventId, CancellationToken ct)
    {
        if (ServerEvents.TryGetValue(eventId, out var existing))
            ServerEvents[eventId] = existing with { Ended = true };

        ServerEventCalls.Add(("end", eventId));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    public Task<DiscordPostOutcome> TimeOutAsync(string guildId, string userId, TimeSpan duration, string reason, CancellationToken ct)
    {
        TimedOut.Add((guildId, userId, duration, reason));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    public Task DisconnectAsync()
    {
        DisconnectCalled = true;
        State = DiscordGatewayState.Disconnected;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        State = DiscordGatewayState.Disconnected;
        return ValueTask.CompletedTask;
    }

    public Task RaiseReadyAsync()
    {
        State = DiscordGatewayState.Ready;
        return Ready?.Invoke() ?? Task.CompletedTask;
    }

    /// <summary>The session came back without a fresh sign-in, which raises no Ready.</summary>
    public Task RaiseResumedAsync()
    {
        State = DiscordGatewayState.Ready;
        return Resumed?.Invoke() ?? Task.CompletedTask;
    }

    public Task RaiseDisconnectedAsync(string reason, bool fatal = false)
    {
        State = DiscordGatewayState.Disconnected;
        return Disconnected?.Invoke(new DiscordDisconnect(reason, fatal)) ?? Task.CompletedTask;
    }

    /// <summary>Discord refused a privileged intent, as close code 4014 reads.</summary>
    public Task RaiseIntentsRefusedAsync()
    {
        State = DiscordGatewayState.Disconnected;
        return Disconnected?.Invoke(new DiscordDisconnect("Discord refused the Server Members intent.", Fatal: true, IntentsRefused: true))
            ?? Task.CompletedTask;
    }

    public Task RaiseCommandAsync(DiscordCommandCall call)
        => CommandReceived?.Invoke(call) ?? Task.CompletedTask;

    public event Func<DiscordButtonPress, Task>? ButtonPressed;

    public Task RaiseButtonAsync(DiscordButtonPress press)
        => ButtonPressed?.Invoke(press) ?? Task.CompletedTask;

    public event Func<DiscordSuggestionAsk, Task>? SuggestionAsked;

    public Task RaiseSuggestionAskedAsync(DiscordSuggestionAsk ask)
        => SuggestionAsked?.Invoke(ask) ?? Task.CompletedTask;

    // ── Messages ─────────────────────────────────────────────────────────────────────────────

    public event Func<DiscordMessageSnapshot, Task>? MessageReceived;

    public event Func<DiscordMessageSnapshot, Task>? MessageEdited;

    public event Func<string, string, IReadOnlyList<string>, Task>? MessagesDeleted;

    /// <summary>Each channel's or thread's history, in any order. Ids are numbers, as Discord's are.</summary>
    public Dictionary<string, List<DiscordMessageSnapshot>> History { get; } = new(StringComparer.Ordinal);

    /// <summary>Channels that answer as if the bot may not read them.</summary>
    public HashSet<string> NoAccess { get; } = new(StringComparer.Ordinal);

    /// <summary>Every page asked for, in order: the channel, and the before and after ids.</summary>
    public List<(string ChannelId, string? BeforeId, string? AfterId)> Reads { get; } = [];

    public List<DiscordThreadSnapshot> Threads { get; } = [];

    /// <summary>Every call to list threads: which channels had their archived threads listed.</summary>
    public List<IReadOnlyList<string>> ArchivedListings { get; } = [];

    private static ulong Number(string id) => ulong.Parse(id, System.Globalization.CultureInfo.InvariantCulture);

    public Task<DiscordMessagePage> ReadMessagesAsync(string channelId, string? beforeId, string? afterId, CancellationToken ct)
    {
        Reads.Add((channelId, beforeId, afterId));

        if (NoAccess.Contains(channelId))
            return Task.FromResult(DiscordMessagePage.Failed("The bot may not read this channel's history.", noAccess: true));

        var ordered = (History.TryGetValue(channelId, out var list) ? list : [])
            .OrderByDescending(m => Number(m.Id))
            .ToList();

        var page = beforeId is not null
            ? ordered.Where(m => Number(m.Id) < Number(beforeId)).Take(DiscordMessagePage.Size).ToList()
            : afterId is not null
                ? ordered.Where(m => Number(m.Id) > Number(afterId)).TakeLast(DiscordMessagePage.Size).ToList()
                : ordered.Take(DiscordMessagePage.Size).ToList();

        return Task.FromResult(new DiscordMessagePage(
            page,
            page.Count > 0 ? page[^1].Id : null,
            page.Count > 0 ? page[0].Id : null,
            Full: page.Count >= DiscordMessagePage.Size));
    }

    // ── Tickets ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Every ticket thread asked for.</summary>
    public List<DiscordTicketOpening> TicketsOpened { get; } = [];

    /// <summary>Set to make opening a ticket thread fail with this sentence.</summary>
    public string? OpenTicketError { get; set; }

    /// <summary>Every ticket thread closed: its id and the line posted in it.</summary>
    public List<(string ThreadId, string Line)> TicketsClosed { get; } = [];

    /// <summary>Set to make closing a ticket thread fail with this sentence.</summary>
    public string? CloseTicketError { get; set; }

    /// <summary>Every ticket thread deleted: its id and the reason.</summary>
    public List<(string ThreadId, string Reason)> TicketsDeleted { get; } = [];

    /// <summary>Set to make deleting a ticket thread fail with this sentence.</summary>
    public string? DeleteTicketError { get; set; }

    /// <summary>Set to make deleting a ticket thread answer that it is already gone.</summary>
    public bool DeleteTicketNotFound { get; set; }

    /// <summary>Threads that answer as if they are gone.</summary>
    public HashSet<string> GoneThreads { get; } = new(StringComparer.Ordinal);

    /// <summary>Set to make the existence check unable to ask.</summary>
    public bool ThreadExistsUnknown { get; set; }

    /// <summary>What the bot lacks in a channel to run tickets: empty for nothing, null for a channel it does not hold.</summary>
    public IReadOnlyList<string>? MissingTicketPermissions { get; set; } = [];

    /// <summary>Runs with the new thread's id after it is made, before the ticket is saved: what happens in that gap.</summary>
    public Func<string, Task>? WhileTicketThreadIsNew { get; set; }

    public async Task<DiscordTicketOutcome> OpenTicketThreadAsync(DiscordTicketOpening opening, CancellationToken ct)
    {
        if (OpenTicketError is { } error)
            return DiscordTicketOutcome.Failed(error);

        TicketsOpened.Add(opening);
        var threadId = (9000 + TicketsOpened.Count).ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (WhileTicketThreadIsNew is { } during)
            await during(threadId).ConfigureAwait(false);

        return DiscordTicketOutcome.Made(threadId);
    }

    public Task<DiscordPostOutcome> CloseTicketThreadAsync(string threadId, string line, CancellationToken ct)
    {
        if (CloseTicketError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error));

        TicketsClosed.Add((threadId, line));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    public Task<DiscordPostOutcome> DeleteTicketThreadAsync(string threadId, string reason, CancellationToken ct)
    {
        if (DeleteTicketNotFound)
            return Task.FromResult(DiscordPostOutcome.Failed("Unknown Channel", permanent: true, notFound: true));

        if (DeleteTicketError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error));

        TicketsDeleted.Add((threadId, reason));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    /// <summary>Which category each channel the test knows about sits in. A channel not listed sits in none.</summary>
    public Dictionary<string, string> ChannelCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>Channels deleted through <see cref="DeleteCategoryChannelAsync"/>: id, category, reason.</summary>
    public List<(string ChannelId, string CategoryId, string Reason)> CategoryChannelsDeleted { get; } = [];

    public string? DeleteCategoryChannelError { get; set; }

    public Task<DiscordPostOutcome> DeleteCategoryChannelAsync(
        string channelId, string categoryId, string reason, CancellationToken ct)
    {
        // The real gateway's rule: only a channel sitting directly in the category.
        if (!ChannelCategories.TryGetValue(channelId, out var inside) || inside != categoryId)
            return Task.FromResult(DiscordPostOutcome.Failed(DiscordPostOutcome.NotInCategory, permanent: true));

        if (DeleteCategoryChannelError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error));

        CategoryChannelsDeleted.Add((channelId, categoryId, reason));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    public Task<bool?> TicketThreadExistsAsync(string threadId, CancellationToken ct) =>
        Task.FromResult<bool?>(ThreadExistsUnknown ? null : !GoneThreads.Contains(threadId));

    public Task<IReadOnlyList<string>?> MissingTicketPermissionsAsync(string channelId, CancellationToken ct) =>
        Task.FromResult(MissingTicketPermissions);

    public Task<IReadOnlyList<DiscordThreadSnapshot>> ReadThreadsAsync(
        string guildId, IReadOnlyList<string> channelIds, IReadOnlyList<string> archivedIn, CancellationToken ct)
    {
        ArchivedListings.Add(archivedIn.ToList());

        var wanted = channelIds.ToHashSet(StringComparer.Ordinal);
        var listed = archivedIn.ToHashSet(StringComparer.Ordinal);

        return Task.FromResult<IReadOnlyList<DiscordThreadSnapshot>>(Threads
            .Where(t => wanted.Contains(t.ParentChannelId) && (!t.Archived || listed.Contains(t.ParentChannelId)))
            .ToList());
    }

    public Task RaiseMessageAsync(DiscordMessageSnapshot message)
        => MessageReceived?.Invoke(message) ?? Task.CompletedTask;

    public Task RaiseMessageEditedAsync(DiscordMessageSnapshot message)
        => MessageEdited?.Invoke(message) ?? Task.CompletedTask;

    public Task RaiseMessagesDeletedAsync(string guildId, string channelId, params string[] ids)
        => MessagesDeleted?.Invoke(guildId, channelId, ids) ?? Task.CompletedTask;

    // ── Reactions ────────────────────────────────────────────────────────────────────────────

    public event Func<DiscordReactionSnapshot, Task>? ReactionAdded;

    public event Func<DiscordReactionSnapshot, Task>? ReactionRemoved;

    /// <summary>Every reaction the bot put on a message itself, in order.</summary>
    public List<(string ChannelId, string MessageId, string Emoji)> OwnReactions { get; } = [];

    /// <summary>Set to make adding a reaction fail with this sentence.</summary>
    public string? ReactionError { get; set; }

    public Task<DiscordPostOutcome> AddReactionAsync(
        string channelId, string messageId, string emoji, CancellationToken ct)
    {
        if (ReactionError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        OwnReactions.Add((channelId, messageId, emoji));
        return Task.FromResult(DiscordPostOutcome.Ok);
    }

    /// <summary>Set to make starting a thread on a message fail with this.</summary>
    public string? StartThreadError { get; set; }

    /// <summary>The threads started on a message: the channel, the message and the name.</summary>
    public List<(string ChannelId, string MessageId, string Name)> ThreadsStarted { get; } = [];

    public Task<DiscordPostOutcome> StartThreadOnMessageAsync(
        string channelId, string messageId, string name, CancellationToken ct)
    {
        if (StartThreadError is { } error)
            return Task.FromResult(DiscordPostOutcome.Failed(error, permanent: true));

        ThreadsStarted.Add((channelId, messageId, name));
        return Task.FromResult(DiscordPostOutcome.Posted((8000 + ThreadsStarted.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public Task RaiseReactionAddedAsync(DiscordReactionSnapshot reaction)
        => ReactionAdded?.Invoke(reaction) ?? Task.CompletedTask;

    public Task RaiseReactionRemovedAsync(DiscordReactionSnapshot reaction)
        => ReactionRemoved?.Invoke(reaction) ?? Task.CompletedTask;

    // ── Members, voice and moderation ────────────────────────────────────────────────────────

    public event Func<string, string, Task>? MemberLeft;

    public event Func<string, DiscordMemberSnapshot, Task>? MemberUpdated;

    public event Func<string, DiscordMemberSnapshot, Task>? MemberFinishedOnboarding;

    public event Func<string, string, Task>? MemberBanned;

    public event Func<string, string, Task>? MemberUnbanned;

    public event Func<string, string, string?, string?, Task>? VoiceChanged;

    public event Func<string, Task>? AuditLogChanged;

    /// <summary>What <see cref="ReadMembersAsync"/> answers. Null means the list could not be had.</summary>
    public List<DiscordMemberSnapshot>? Members { get; set; }

    public List<DiscordVoiceState> Voice { get; set; } = [];

    /// <summary>The whole audit log, any order. Ids are numbers, as Discord's are.</summary>
    public List<DiscordAuditEntry> AuditLog { get; } = [];

    public bool AuditLogNoAccess { get; set; }

    /// <summary>The audit log entries <see cref="FindMessageDeleteEntriesAsync"/> returns, whoever is asked about. Each question asked is kept.</summary>
    public List<Modbot.Discord.Messages.DiscordMessageDeleteEntry> MessageDeleteEntries { get; } = [];

    public List<(string ChannelId, string AuthorId, DateTimeOffset Since)> MessageRemoverAsked { get; } = [];

    public Task<IReadOnlyList<Modbot.Discord.Messages.DiscordMessageDeleteEntry>> FindMessageDeleteEntriesAsync(
        string guildId, string channelId, string authorId, DateTimeOffset since, CancellationToken ct)
    {
        MessageRemoverAsked.Add((channelId, authorId, since));
        return Task.FromResult<IReadOnlyList<Modbot.Discord.Messages.DiscordMessageDeleteEntry>>(MessageDeleteEntries.ToList());
    }

    public Task<DiscordAuditPage> ReadAuditLogAsync(string guildId, string? afterId, CancellationToken ct)
    {
        if (AuditLogNoAccess)
            return Task.FromResult(new DiscordAuditPage([], null, NoAccess: true, Error: "The bot may not read the audit log."));

        var entries = AuditLog
            .Where(e => afterId is null || Number(e.Id) > Number(afterId))
            .OrderBy(e => Number(e.Id))
            .ToList();

        return Task.FromResult(new DiscordAuditPage(entries, entries.Count > 0 ? entries[^1].Id : null));
    }

    public Task<IReadOnlyList<DiscordMemberSnapshot>?> ReadMembersAsync(string guildId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<DiscordMemberSnapshot>?>(Options.MemberEvents ? Members?.ToList() : null);

    public IReadOnlyList<DiscordVoiceState> ReadVoice(string guildId) => Voice.ToList();

    public int? ReadMemberCount(string guildId) => Members?.Count;

    /// <summary>What the server's onboarding is, as the bot reads it. Null is a read that failed.</summary>
    public bool? OnboardingOn { get; set; }

    /// <summary>How many times the bot asked Discord whether the server has onboarding.</summary>
    public int OnboardingReads { get; private set; }

    public Task<bool?> ReadOnboardingOnAsync(string guildId, CancellationToken ct)
    {
        OnboardingReads++;
        return Task.FromResult(OnboardingOn);
    }

    public int? Online { get; set; }

    public int OnlineReads { get; private set; }

    public Task<int?> ReadOnlineCountAsync(string guildId, CancellationToken ct)
    {
        OnlineReads++;
        return Task.FromResult(Online);
    }

    /// <summary>What <see cref="ReadServerEventsAsync"/> answers. Null means Discord did not answer.</summary>
    public List<Core.Discord.DiscordServerEvent>? ServerEventList { get; set; } = [];

    public int ServerEventReads { get; private set; }

    public Task<IReadOnlyList<Core.Discord.DiscordServerEvent>?> ReadServerEventsAsync(string guildId, CancellationToken ct)
    {
        ServerEventReads++;
        return Task.FromResult<IReadOnlyList<Core.Discord.DiscordServerEvent>?>(ServerEventList?.ToList());
    }

    // Channels, live messages and live events: these tests never use them, so each says Discord is offline.

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>> CreateChannelAsync(
        string guildId, Core.Discord.DiscordChannelMake make, string reason, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>> ChangeChannelAsync(
        string guildId, string channelId, Core.Discord.DiscordChannelChange change, string reason, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>> DeleteChannelAsync(
        string guildId, string channelId, string reason, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>> SetChannelPermissionsAsync(
        string guildId,
        string channelId,
        IReadOnlyList<Core.Discord.DiscordOverwriteSet> set,
        string reason,
        CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordChannelView>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordLiveMessage>> DeleteLiveMessageAsync(
        string guildId, string channelId, string messageId, string reason, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordLiveMessage>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordLiveEvent>> DeleteLiveEventAsync(
        string guildId, string eventId, string reason, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordLiveEvent>.Offline);

    public Task<Core.Discord.DiscordCall<IReadOnlyList<Core.Discord.DiscordLiveMessage>>> ReadLiveMessagesAsync(
        string guildId, string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<IReadOnlyList<Core.Discord.DiscordLiveMessage>>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordLiveMessage>> ReadLiveMessageAsync(
        string guildId, string channelId, string messageId, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordLiveMessage>.Offline);

    public Task<Core.Discord.DiscordCall<IReadOnlyList<Core.Discord.DiscordLiveEvent>>> ReadLiveEventsAsync(
        string guildId, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<IReadOnlyList<Core.Discord.DiscordLiveEvent>>.Offline);

    public Task<Core.Discord.DiscordCall<Core.Discord.DiscordLiveEvent>> ReadLiveEventAsync(
        string guildId, string eventId, CancellationToken ct) =>
        Task.FromResult(Core.Discord.DiscordCall<Core.Discord.DiscordLiveEvent>.Offline);

    public Task RaiseMemberJoinedAsync(string guildId, DiscordMemberSnapshot member)
    {
        Members?.Add(member);
        return RaiseMemberJoinedAsync(new DiscordMemberJoin(guildId, member.UserId, member.Username, member.IsBot, member));
    }

    public Task RaiseMemberLeftAsync(string guildId, string userId)
    {
        Members?.RemoveAll(m => m.UserId == userId);
        return MemberLeft?.Invoke(guildId, userId) ?? Task.CompletedTask;
    }

    public Task RaiseMemberUpdatedAsync(string guildId, DiscordMemberSnapshot member)
        => AllAsync(MemberUpdated, handler => handler(guildId, member));

    /// <summary>
    /// Waits for every handler of an event. Invoking a delegate with several handlers hands back
    /// only the last one's task, so a test that raised an event with two handlers would carry on
    /// while the first was still writing.
    /// </summary>
    private static Task AllAsync<T>(T? handlers, Func<T, Task> invoke) where T : Delegate
        => handlers is null
            ? Task.CompletedTask
            : Task.WhenAll(handlers.GetInvocationList().Cast<T>().Select(invoke));

    public Task RaiseMemberFinishedOnboardingAsync(string guildId, DiscordMemberSnapshot member)
        => MemberFinishedOnboarding?.Invoke(guildId, member) ?? Task.CompletedTask;

    public Task RaiseMemberBannedAsync(string guildId, string userId)
        => MemberBanned?.Invoke(guildId, userId) ?? Task.CompletedTask;

    public Task RaiseMemberUnbannedAsync(string guildId, string userId)
        => MemberUnbanned?.Invoke(guildId, userId) ?? Task.CompletedTask;

    public Task RaiseVoiceChangedAsync(string guildId, string userId, string? from, string? to)
        => VoiceChanged?.Invoke(guildId, userId, from, to) ?? Task.CompletedTask;

    public Task RaiseAuditLogChangedAsync(string guildId)
        => AuditLogChanged?.Invoke(guildId) ?? Task.CompletedTask;

    public Task RaiseDisconnectedAsync(DiscordDisconnect disconnect)
    {
        State = DiscordGatewayState.Disconnected;
        return Disconnected?.Invoke(disconnect) ?? Task.CompletedTask;
    }
}

/// <summary>Hands out the gateways a test prepared, in order, and remembers every one it made.</summary>
public sealed class FakeGatewayFactory : IDiscordGatewayFactory
{
    private readonly Queue<FakeGateway> _prepared = new();

    public List<FakeGateway> Created { get; } = [];

    public FakeGateway Next(Action<FakeGateway>? configure = null)
    {
        var gateway = new FakeGateway();
        configure?.Invoke(gateway);
        _prepared.Enqueue(gateway);
        return gateway;
    }

    public IDiscordGateway Create(DiscordGatewayOptions options)
    {
        var gateway = _prepared.Count > 0 ? _prepared.Dequeue() : new FakeGateway();
        gateway.Options = options;
        Created.Add(gateway);
        return gateway;
    }

}
