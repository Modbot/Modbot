using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Core.Logging;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.Discord.Commands;
using Modbot.Discord.Gateway;
using Modbot.Discord.Interactions;
using Modbot.Discord.Members;
using Modbot.Discord.Messages;
using Modbot.Discord.Permissions;
using Modbot.Discord.ServerIndex;
using Serilog;

namespace Modbot.Discord.Bot;

/// <summary>
/// Keeps one gateway session alive for as long as a token and a guild id are stored, and none
/// when they are not (foundation §9).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Settings are polled, not pushed.</strong> The token and guild live in the database and
/// are changed from the settings page. Rather than thread a "settings changed" signal through the
/// API into this service, the loop re-reads the single settings row every few seconds -- the same
/// thing the sync producers do for their pacing -- and compares a fingerprint. A changed token
/// tears the session down and signs in again; a cleared one tears it down and stops. Nothing
/// needs a restart, which is the point the evidence store's reloadable holder makes at length.
/// </para>
/// <para>
/// <strong>Reconnecting is layered.</strong> Discord.Net reconnects a dropped socket by itself.
/// This service only steps in when that has not worked for a few minutes, or when the library
/// reports a close that can never succeed with the same settings (bad token, refused intents) --
/// in which case it stops and waits for the operator rather than knocking on a locked door every
/// thirty seconds. Sign-in failures back off from thirty seconds to ten minutes.
/// </para>
/// <para>
/// <strong>The token is never kept.</strong> It is decrypted for one sign-in and handed to the
/// gateway; what this service remembers is a hash, enough to notice a change.
/// </para>
/// <para>
/// <strong>Both privileged intents are asked for</strong> -- Server Members and Message Content --
/// because members are recorded and messages stored in full (M5 spec §5). If Discord refuses one
/// because it is off in the Developer Portal, the bot names it on the Health page and connects
/// again without it rather than stopping, so the moderation log and the commands do not go quiet
/// over a switch they do not need. It asks again when the settings change or Modbot restarts.
/// Turning the prompt for new joiners on or off still changes the fingerprint and reconnects.
/// </para>
/// </remarks>
public sealed class DiscordBotService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IDiscordGatewayFactory _gateways;
    private readonly IModbotClock _clock;
    private readonly DiscordBotStatus _status;
    private readonly DiscordBotOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ILogger _log;

    private IDiscordGateway? _gateway;
    private string? _fingerprint;

    /// <summary>The fingerprint whose privileged intents Discord refused. Connected without them until settings change.</summary>
    private string? _intentsRefusedFor;

    private bool _membersRefused;

    private bool _contentRefused;

    /// <summary>What the current session asked Discord for.</summary>
    private DiscordGatewayOptions _sessionOptions = new();
    private string? _guildId;
    private DateTimeOffset? _disconnectedAt;
    private DateTimeOffset? _nextAttemptAt;
    private TimeSpan _retry;
    private bool _stopped;
    private int _commandsRegistered;

    /// <summary>
    /// The names of the commands registered on the server, or null when nothing was registered
    /// this session. Compared with the names the switches ask for on every pass, so turning a
    /// command on or off registers the commands again without a reconnect (Discord /me design §5,
    /// Discord commands design §3.8).
    /// </summary>
    private IReadOnlySet<string>? _registeredNames;

    /// <summary>
    /// One write to the channel and role lists at a time. The gateway raises its events on the
    /// thread pool, and a full refresh racing a channel update would insert the same row twice.
    /// </summary>
    private readonly SemaphoreSlim _indexing = new(1, 1);

    private readonly DiscordHistoryReader _history;

    /// <summary>The history being read for the current session, and the way to stop it.</summary>
    private CancellationTokenSource? _readingStop;

    private Task _reading = Task.CompletedTask;

    /// <summary>One read of the audit log at a time: a live entry and a catch-up must not both record it.</summary>
    private readonly SemaphoreSlim _auditLog = new(1, 1);

    /// <summary>
    /// Whether this session has read when the bot was last listening. Until it has, that moment is
    /// not moved on, or the gap to catch up would be lost before it was looked at.
    /// </summary>
    private volatile bool _gapRead;

    /// <summary>
    /// Whether this session has compared the server's member list with the stored one. Until it
    /// has, the stored roles are from before the bot went away (staff roles from Discord design §6).
    /// </summary>
    private volatile bool _membersRead;

    private DateTimeOffset _seenWrittenAt;

    /// <summary>One read of the whole ban list at a time: the sign-in read and the daily one must not overlap.</summary>
    private readonly SemaphoreSlim _banList = new(1, 1);

    /// <summary>When the loop last asked whether the daily ban list read is due; asked every ten minutes.</summary>
    private DateTimeOffset _banListCheckedAt;

    public DiscordBotService(
        IServiceScopeFactory scopes,
        IDiscordGatewayFactory gateways,
        IModbotClock clock,
        DiscordBotStatus status,
        DiscordBotOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(gateways);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(status);

        _scopes = scopes;
        _gateways = gateways;
        _clock = clock;
        _status = status;
        _options = options ?? new DiscordBotOptions();
        _delay = delay ?? Task.Delay;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Discord);
        _retry = _options.FirstRetry;
        _history = new DiscordHistoryReader(scopes, clock, _options, _delay, _log);
        StartedAt = clock.UtcNow;
        status.Started(StartedAt);
    }

    /// <summary>
    /// The current pass over the server's message history, or a finished task when none is
    /// running. Exposed so a test can wait for it.
    /// </summary>
    public Task Reading => _reading;

    /// <summary>The session, when it can answer and post. Null otherwise.</summary>
    public IDiscordGateway? ReadyGateway
        => _gateway is { State: DiscordGatewayState.Ready } gateway ? gateway : null;

    /// <summary>Whether the session is ready and has compared the member list since it connected.</summary>
    public bool MembersRead => _membersRead && ReadyGateway is not null;

    /// <summary>
    /// Whether the stored member roles are being kept current: the session is ready, Discord lets
    /// it receive member updates (the Server Members intent was asked for and not refused), and it
    /// has compared the member list since it connected. Staff roles act only while this holds.
    /// </summary>
    /// <remarks>
    /// Granted is as far as Modbot can see: a quiet server sends no member events, so their
    /// arriving cannot be told from their being allowed.
    /// </remarks>
    public bool MemberUpdatesCurrent => MembersRead && _sessionOptions.MemberEvents;

    /// <summary>
    /// When this Modbot started. The staff role pass, and the card through
    /// <see cref="DiscordBotStatus.StartedAt"/>, give the bot as long from here to connect and read
    /// the member list as they give a reconnect, so a restart after a long stop is not taken for
    /// member updates being off.
    /// </summary>
    public DateTimeOffset StartedAt { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _log.Error(e, "The Discord bot's connection loop failed; trying again shortly");
                _status.Problem($"The bot's connection loop failed: {e.Message}", _clock.UtcNow);
            }

            try
            {
                await _delay(_options.SettingsPollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await TearDownAsync().ConfigureAwait(false);
    }

    /// <summary>One pass of the loop. Public so a test can drive it without the timer.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var config = await ReadConfigAsync(ct).ConfigureAwait(false);
        var now = _clock.UtcNow;

        _status.LogChannel(config.LogChannelConfigured);

        if (config.Token is null || config.GuildId is null)
        {
            if (_gateway is not null)
            {
                _log.Information("Discord bot settings were cleared; stopping the bot");
                await TearDownAsync().ConfigureAwait(false);
            }

            _fingerprint = null;
            _stopped = false;
            _nextAttemptAt = null;
            _status.NotConfigured();
            return;
        }

        var fingerprint = Fingerprint(config.Token, config.GuildId, config.MemberEvents);

        if (fingerprint != _fingerprint)
        {
            if (_gateway is not null)
            {
                _log.Information("Discord bot settings changed; reconnecting");
                await TearDownAsync().ConfigureAwait(false);
            }

            // A new token or guild is a fresh start, whatever the last one did. Remembered
            // before the attempt, so a sign-in that fails is not mistaken for new settings on
            // the next tick and retried without its backoff.
            _fingerprint = fingerprint;
            _stopped = false;
            _nextAttemptAt = null;
            _retry = _options.FirstRetry;

            // Any change -- the switch turned off and on again included -- is worth asking again.
            _intentsRefusedFor = null;

        }

        // A command was switched on or off since the commands were registered: register them again.
        // Compared by the set of names, so saving the switches without changing one does nothing.
        // Discord limits how often a server's commands may be replaced, but an operator flipping
        // a switch is nowhere near it.
        if (_gateway is { State: DiscordGatewayState.Ready } registering
            && _guildId is { } registerGuild
            && _registeredNames is { } registered
            && !registered.SetEquals(DiscordCommands.NamesFor(config.Commands, config.AlertsOn, config.KofiOn)))
        {
            await RegisterCommandsAsync(registering, registerGuild, config.Commands, config.AlertsOn, config.KofiOn).ConfigureAwait(false);
        }

        // An event can be missed. If the gateway can post but the status says otherwise, the
        // status is what is wrong.
        if (_gateway is { State: DiscordGatewayState.Ready } && _status.State != DiscordBotState.Connected)
        {
            _disconnectedAt = null;
            _status.Connected(now, _commandsRegistered);
        }

        // Not ready for too long after a drop, whatever state it is stuck in. A socket that came
        // back without its session returning sits in Connecting, not Disconnected.
        if (_gateway is { State: not DiscordGatewayState.Ready }
            && _disconnectedAt is { } since
            && now - since >= _options.RebuildAfterDisconnected)
        {
            _log.Warning(
                "The Discord session has been down for {Duration}; signing in afresh",
                now - since);
            await TearDownAsync().ConfigureAwait(false);
        }

        // Note that the bot is listening, once a minute, so the next catch-up knows where the gap began.
        if (_gateway is { State: DiscordGatewayState.Ready } && _gapRead && _guildId is { } listening
            && now - _seenWrittenAt >= TimeSpan.FromMinutes(1))
        {
            _seenWrittenAt = now;
            await RecordAsync("note that the bot is listening", (recorder, token) => recorder.SeenAsync(listening, token))
                .ConfigureAwait(false);
        }

        // The daily read of the whole ban list. Asked every ten minutes, and skipped while the
        // sign-in read is still going.
        if (_gateway is { State: DiscordGatewayState.Ready } banning && _gapRead && _guildId is { } banGuild
            && now - _banListCheckedAt >= TimeSpan.FromMinutes(10) && _banList.CurrentCount > 0)
        {
            _banListCheckedAt = now;
            await ReadBanListAsync(banning, banGuild, always: false, ct).ConfigureAwait(false);
        }

        if (_gateway is not null || _stopped)
            return;

        if (_nextAttemptAt is { } at && now < at)
            return;

        var refused = _intentsRefusedFor == fingerprint;
        // The session answers commands only in this server, so several Modbots can share one bot.
        var options = new DiscordGatewayOptions(
            MemberEvents: !(refused && _membersRefused),
            MessageContent: !(refused && _contentRefused),
            GuildId: config.GuildId);

        await ConnectAsync(config.Token, config.GuildId, options, ct).ConfigureAwait(false);
    }

    private async Task ConnectAsync(string token, string guildId, DiscordGatewayOptions options, CancellationToken ct)
    {
        _status.Connecting();

        var gateway = _gateways.Create(options);
        gateway.MemberJoined += OnMemberJoinedAsync;
        gateway.Ready += OnReadyAsync;
        gateway.Resumed += OnResumedAsync;
        gateway.Disconnected += OnDisconnectedAsync;
        gateway.CommandReceived += OnCommandAsync;
        gateway.ButtonPressed += OnButtonAsync;
        gateway.FormSubmitted += OnFormSubmittedAsync;
        gateway.SuggestionAsked += OnSuggestionAskedAsync;
        gateway.ChannelChanged += OnChannelChangedAsync;
        gateway.ChannelRemoved += OnChannelRemovedAsync;
        gateway.ServerChanged += OnServerChangedAsync;
        gateway.MessageReceived += OnMessageReceivedAsync;
        gateway.MessageEdited += OnMessageEditedAsync;
        gateway.MessagesDeleted += OnMessagesDeletedAsync;
        gateway.MemberJoined += RecordMemberJoinedAsync;
        gateway.MemberJoined += TrackInviteAsync;
        gateway.InviteCreated += OnInviteCreatedAsync;
        gateway.InviteDeleted += OnInviteDeletedAsync;
        gateway.MemberLeft += OnMemberLeftAsync;
        gateway.MemberUpdated += OnMemberUpdatedAsync;
        gateway.MemberUpdated += WelcomeWaitingMemberAsync;
        gateway.MemberFinishedOnboarding += OnMemberFinishedOnboardingAsync;
        gateway.MemberBanned += OnMemberBannedAsync;
        gateway.MemberUnbanned += OnMemberUnbannedAsync;
        gateway.VoiceChanged += OnVoiceChangedAsync;
        gateway.AuditLogChanged += OnAuditLogChangedAsync;
        gateway.ReactionAdded += OnReactionAddedAsync;
        gateway.ReactionRemoved += OnReactionRemovedAsync;

        try
        {
            await gateway.ConnectAsync(token, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var now = _clock.UtcNow;
            _status.Failed(e.Message, now);
            _nextAttemptAt = now + _retry;
            _log.Warning("Could not sign the Discord bot in: {Reason}. Trying again in {Retry}", e.Message, _retry);
            _retry = Min(_retry + _retry, _options.MaxRetry);

            await gateway.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _gateway = gateway;
        _guildId = guildId;
        _sessionOptions = options;
        _disconnectedAt = null;
        _log.Information("Discord bot signing in");
    }

    private async Task OnReadyAsync()
    {
        // A new session has compared nothing yet, whatever an earlier one did.
        _membersRead = false;

        var gateway = _gateway;
        var guildId = _guildId;
        if (gateway is null || guildId is null)
            return;

        // A new session: the stored member list is from before it until it has been compared.
        await ForgetMembersReadAsync().ConfigureAwait(false);

        _disconnectedAt = null;
        _retry = _options.FirstRetry;

        // Everything was asked for and Discord took it: whatever was refused before is on now.
        if (_sessionOptions is { MemberEvents: true, MessageContent: true })
            _status.IntentsAllowed();

        var switches = await ReadCommandSwitchesAsync().ConfigureAwait(false);
        var alertsOn = await ReadAlertsOnAsync().ConfigureAwait(false);
        var kofiOn = await ReadKofiOnAsync().ConfigureAwait(false);

        // A refusal leaves the bot connected but useless. It says so and stays signed in: the
        // channel poster still works, and a fixed guild id is picked up by the settings poll
        // without a restart.
        if (await RegisterCommandsAsync(gateway, guildId, switches, alertsOn, kofiOn).ConfigureAwait(false))
            _log.Information("Discord bot connected; {Count} commands registered on the guild", _commandsRegistered);

        await RefreshServerIndexAsync().ConfigureAwait(false);
        await StartInviteCountsAsync(gateway, guildId).ConfigureAwait(false);
        StartReading(signedIn: true);
    }

    /// <summary>
    /// Replaces the server's commands with the ones the switches leave on, <c>/notify</c> while
    /// event alerts are on, and <c>/supporter-code</c> while Ko-fi supporters is on. Returns whether Discord took them.
    /// </summary>
    /// <remarks>
    /// A refusal is remembered as done, so the settings poll does not ask again every few seconds;
    /// the Health page says what went wrong, and the next sign-in or switch change tries again.
    /// </remarks>
    private async Task<bool> RegisterCommandsAsync(IDiscordGateway gateway, string guildId, string switches, bool alertsOn, bool kofiOn)
    {
        var commands = DiscordCommands.For(switches, alertsOn, kofiOn);
        _registeredNames = commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        try
        {
            var count = await gateway
                .RegisterGuildCommandsAsync(guildId, commands, CancellationToken.None)
                .ConfigureAwait(false);

            _commandsRegistered = count;
            _status.Connected(_clock.UtcNow, count);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Connected first: coming up from not connected clears the last problem, and this one
            // has to stay on the card.
            _commandsRegistered = 0;
            _status.Connected(_clock.UtcNow, 0);
            _status.Problem($"Could not register the slash commands: {e.Message}", _clock.UtcNow);
            _log.Warning("Discord bot could not register its commands: {Reason}", e.Message);
            return false;
        }
    }

    /// <summary>The <c>discord_commands</c> setting: which commands are switched on or off.</summary>
    private async Task<string> ReadCommandSwitchesAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        return await CommandSwitchSetting.ReadAsync(db, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Whether event alerts are on, which is what keeps <c>/notify</c> in Discord.</summary>
    private async Task<bool> ReadAlertsOnAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        return await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.EventAlertsOn)
            .FirstOrDefaultAsync(CancellationToken.None)
            .ConfigureAwait(false);
    }

    /// <summary>Whether Ko-fi supporters is on, which is what keeps <c>/supporter-code</c> in Discord.</summary>
    private async Task<bool> ReadKofiOnAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        return await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => s.KofiOn)
            .FirstOrDefaultAsync(CancellationToken.None)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The session came back without signing in again. The slash commands registered at sign-in
    /// still stand, so they are not registered again: Discord limits how often a guild's commands
    /// may be replaced.
    /// </summary>
    /// <remarks>
    /// The channel and role lists are read again in full, though: whatever changed while the
    /// session was away is only certain to be caught by looking.
    /// </remarks>
    private async Task OnResumedAsync()
    {
        // Resumed: the member list is compared again before the stored roles count as current.
        _membersRead = false;

        if (_gateway is null)
            return;

        // Updates may have been missed while the session was away, until the list is compared again.
        await ForgetMembersReadAsync().ConfigureAwait(false);

        _disconnectedAt = null;
        _retry = _options.FirstRetry;
        _status.Connected(_clock.UtcNow, _commandsRegistered);
        _log.Information("Discord bot resumed its session");

        await RefreshServerIndexAsync().ConfigureAwait(false);
        StartReading(signedIn: false);
    }

    /// <summary>
    /// Starts reading the server's message history in the background, stopping any pass already
    /// running first: a new session means the channel list and the gap to catch up have changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In the background because a read-back can take hours, and the Ready handler must return.
    /// It runs one page at a time and stops with the session.
    /// </para>
    /// <para>
    /// Everything since the bot last listened is caught up first: the member list, the audit log and
    /// who is in voice, after a fresh sign-in and after a resume alike. The member list comes over
    /// the gateway and the audit log is a request or two, so both are cheap. Each channel's messages
    /// are caught up forward from the newest stored only after a fresh sign-in -- a restart, or a
    /// session that could not be resumed: after a resume Discord replays the messages the session
    /// missed, and reading every channel on each resume would be hundreds of requests.
    /// </para>
    /// </remarks>
    private void StartReading(bool signedIn)
    {
        var gateway = _gateway;
        var guildId = _guildId;
        if (gateway is null || guildId is null)
            return;

        StopReading();

        var stop = new CancellationTokenSource();
        _readingStop = stop;

        var previous = _reading;
        _reading = Task.Run(async () =>
        {
            // The pass it replaced finishes its page first; two at once would read the same pages.
            await previous.ConfigureAwait(false);

            try
            {
                await CatchUpAsync(gateway, guildId, messages: signedIn, stop.Token).ConfigureAwait(false);

                await _history.ReadBackAsync(gateway, guildId, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                _log.Warning(e, "Reading the Discord server's message history failed; it carries on at the next sign-in");
                _status.Problem($"Could not read the server's message history: {e.Message}", _clock.UtcNow);
            }
        });
    }

    /// <summary>Everything the bot missed while it was away, in the order that keeps names right.</summary>
    private async Task CatchUpAsync(IDiscordGateway gateway, string guildId, bool messages, CancellationToken ct)
    {
        // Until the list below has been compared, the stored roles are from before (roles from
        // lists design §6). Cleared before anything else here, the gap's own marker included.
        await RecordAsync("note the member list is not read yet", (recorder, token) =>
            recorder.MembersUnreadAsync(guildId, token)).ConfigureAwait(false);

        DateTimeOffset? seenThrough = null;
        await RecordAsync("read when the bot last listened", async (recorder, token) =>
            seenThrough = await recorder.SeenThroughAsync(guildId, token).ConfigureAwait(false)).ConfigureAwait(false);
        _gapRead = true;

        // Members first, so the audit log's facts can name the people in them.
        if (await gateway.ReadMembersAsync(guildId, ct).ConfigureAwait(false) is { } members)
        {
            var compared = false;
            await RecordAsync("compare the member list", async (recorder, _) =>
            {
                // This session's token: a compare outliving its session stops rather than finishes.
                await recorder.MembersListedAsync(guildId, members, seenThrough, ct).ConfigureAwait(false);
                compared = true;
            }).ConfigureAwait(false);

            // Only this session's own compare counts, and only while it is still the session: an
            // old one finishing after a disconnect cleared the flag must not set it again.
            if (compared && !ct.IsCancellationRequested && ReferenceEquals(_gateway, gateway))
            {
                _membersRead = true;

                // Written down too, for roles from lists, which is planned from the stored list.
                if (gateway.State == DiscordGatewayState.Ready)
                {
                    await RecordAsync("note the member list is read", (recorder, token) =>
                        recorder.MembersReadAsync(guildId, token)).ConfigureAwait(false);
                }
            }
        }

        await ReadAuditLogAsync(gateway, guildId, ct).ConfigureAwait(false);

        // The whole ban list on every fresh sign-in, and after a resume only when the daily read is due.
        await ReadBanListAsync(gateway, guildId, always: messages, ct).ConfigureAwait(false);

        var voice = gateway.ReadVoice(guildId);
        await RecordAsync("compare who is in voice", (recorder, token) =>
            recorder.VoiceListedAsync(guildId, voice, seenThrough, token)).ConfigureAwait(false);

        if (messages)
            await _history.CatchUpAsync(gateway, guildId, ct).ConfigureAwait(false);
    }

    /// <summary>Reads the audit log from where the last read stopped and records what is new.</summary>
    private async Task ReadAuditLogAsync(IDiscordGateway gateway, string guildId, CancellationToken ct)
    {
        await _auditLog.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            using var scope = _scopes.CreateScope();
            var recorder = scope.ServiceProvider.GetRequiredService<DiscordEventRecorder>();

            var after = await recorder.AuditLogReadThroughAsync(guildId, ct).ConfigureAwait(false);
            var page = await gateway.ReadAuditLogAsync(guildId, after, ct).ConfigureAwait(false);

            if (page.Error is not null && !page.NoAccess)
                _log.Warning("Could not read the Discord audit log: {Reason}", page.Error);

            if (page.Entries.Count > 0 || page.NewestId is not null)
                await recorder.AuditLogAsync(guildId, page, ct).ConfigureAwait(false);

            if (page.Entries.Count > 0)
            {
                await scope.ServiceProvider.GetRequiredService<DiscordBanList>()
                    .AuditLogAsync(guildId, page.Entries, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not record the Discord audit log");
            _status.Problem($"Could not record the Discord audit log: {e.Message}", _clock.UtcNow);
        }
        finally
        {
            _auditLog.Release();
        }
    }

    private async Task RecordMemberJoinedAsync(DiscordMemberJoin join)
    {
        if (!IsOurServer(join.GuildId))
            return;

        var member = join.Member ?? new DiscordMemberSnapshot(join.UserId, join.Username, join.Username, null, join.IsBot, null, [], null);

        // The watch first: the recorder replaces the roles it compares with.
        if (_gateway is { } gateway)
            await WatchAsync("tell staff about a new member's roles", (watch, ct) => watch.MemberChangedAsync(gateway, join.GuildId, member, joined: true, ct)).ConfigureAwait(false);

        await RecordAsync("record a member joining", (recorder, ct) => recorder.MemberJoinedAsync(
            join.GuildId,
            member,
            _gateway?.ReadMemberCount(join.GuildId),
            ct)).ConfigureAwait(false);
    }

    /// <summary>Works out which invite a new member used (invite tracking). Bots and other servers are left out.</summary>
    private async Task TrackInviteAsync(DiscordMemberJoin join)
    {
        if (!IsOurServer(join.GuildId) || _gateway is not { } gateway)
            return;

        await InvitesAsync("work out which invite a new member used", (tracker, ct) => tracker.JoinedAsync(gateway, join, ct)).ConfigureAwait(false);
    }

    private Task OnInviteCreatedAsync(string guildId, DiscordInviteSnapshot invite)
        => IsOurServer(guildId)
            ? InvitesAsync("store a new invite", (tracker, ct) => tracker.MadeAsync(invite, ct))
            : Task.CompletedTask;

    private Task OnInviteDeletedAsync(string guildId, string code)
        => IsOurServer(guildId)
            ? InvitesAsync("mark an invite gone", (tracker, ct) => tracker.RemovedAsync(code, ct))
            : Task.CompletedTask;

    /// <summary>
    /// Starts the invite counts from Discord's own on a new session: whoever joined while the bot was
    /// away cannot be placed afterwards. A bot without Manage Server reads nothing, and says so on the
    /// Invites tab, not here.
    /// </summary>
    private async Task StartInviteCountsAsync(IDiscordGateway gateway, string guildId)
    {
        // Nothing is asked of Discord while tracking is off.
        await InvitesAsync("start counting invite uses", async (tracker, ct) =>
        {
            if (!await tracker.IsOnAsync(ct).ConfigureAwait(false))
                return;

            var read = await gateway.ReadInvitesAsync(guildId, ct).ConfigureAwait(false);
            if (read.Ok)
                await tracker.ReadAsync(read.Invites, resetCounts: true, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private async Task InvitesAsync(string what, Func<Invites.InviteTracker, CancellationToken, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await work(scope.ServiceProvider.GetRequiredService<Invites.InviteTracker>(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    private Task OnMemberLeftAsync(string guildId, string userId)
        => IsOurServer(guildId)
            ? RecordAsync("record a member leaving", (recorder, ct) =>
                recorder.MemberLeftAsync(guildId, userId, _gateway?.ReadMemberCount(guildId), ct))
            : Task.CompletedTask;

    private async Task OnMemberUpdatedAsync(string guildId, DiscordMemberSnapshot member)
    {
        if (!IsOurServer(guildId))
            return;

        // The watch first: the recorder replaces the roles it compares with.
        if (_gateway is { } gateway)
            await WatchAsync("tell staff about a member's new roles", (watch, ct) => watch.MemberChangedAsync(gateway, guildId, member, joined: false, ct)).ConfigureAwait(false);

        await RecordAsync("record a member change", (recorder, ct) => recorder.MemberUpdatedAsync(guildId, member, ct)).ConfigureAwait(false);
    }

    private async Task OnMemberBannedAsync(string guildId, string userId)
    {
        if (!IsOurServer(guildId))
            return;

        // The list first: the fact is what tells an open Bans page to read it again.
        await KeepBanListAsync("add a ban to the ban list", (bans, ct) => bans.BannedAsync(guildId, userId, ct)).ConfigureAwait(false);
        await RecordAsync("record a ban", (recorder, ct) => recorder.BannedAsync(guildId, userId, ct)).ConfigureAwait(false);
    }

    private async Task OnMemberUnbannedAsync(string guildId, string userId)
    {
        if (!IsOurServer(guildId))
            return;

        await KeepBanListAsync("mark a ban lifted", (bans, ct) => bans.UnbannedAsync(guildId, userId, ct)).ConfigureAwait(false);
        await RecordAsync("record an unban", (recorder, ct) => recorder.UnbannedAsync(guildId, userId, ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the server's whole ban list and stores it, when the bot holds Ban Members or View Audit Log and either
    /// <paramref name="always"/> is set (a fresh sign-in) or the daily read is due. Pages a thousand
    /// bans a request; a list the bot may not read is left as it was.
    /// </summary>
    private async Task ReadBanListAsync(IDiscordGateway gateway, string guildId, bool always, CancellationToken ct)
    {
        await _banList.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            using var scope = _scopes.CreateScope();
            var bans = scope.ServiceProvider.GetRequiredService<DiscordBanList>();

            if (!await bans.ReadDueAsync(guildId, ct).ConfigureAwait(false)
                && !(always && await BotCanReadBansAsync(scope, guildId, ct).ConfigureAwait(false)))
            {
                return;
            }

            if (await gateway.ReadBansAsync(guildId, ct).ConfigureAwait(false) is { } list)
                await bans.ListedAsync(guildId, list, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not read the Discord server's ban list");
            _status.Problem($"Could not read the server's ban list: {e.Message}", _clock.UtcNow);
        }
        finally
        {
            _banList.Release();
        }
    }

    private static Task<bool> BotCanReadBansAsync(IServiceScope scope, string guildId, CancellationToken ct)
        => scope.ServiceProvider.GetRequiredService<ModbotContext>().DiscordServers.AsNoTracking()
            .Where(s => s.GuildId == guildId)
            .Select(s => s.BotCanBanMembers || s.BotCanViewAuditLog)
            .FirstOrDefaultAsync(ct);

    private async Task KeepBanListAsync(string what, Func<DiscordBanList, CancellationToken, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await work(scope.ServiceProvider.GetRequiredService<DiscordBanList>(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    private Task OnVoiceChangedAsync(string guildId, string userId, string? from, string? to)
        => IsOurServer(guildId)
            ? RecordAsync("record a voice change", (recorder, ct) => recorder.VoiceChangedAsync(guildId, userId, from, to, ct))
            : Task.CompletedTask;

    private Task OnAuditLogChangedAsync(string guildId)
        => IsOurServer(guildId) && _gateway is { } gateway
            ? ReadAuditLogAsync(gateway, guildId, CancellationToken.None)
            : Task.CompletedTask;

    // Reactions reach the giveaways and nothing else. Most of them are people using Discord, so
    // the handler looks for a giveaway post by message id and stops there when it finds none --
    // one indexed lookup per reaction, and no fact written about ordinary chat.

    private Task OnReactionAddedAsync(DiscordReactionSnapshot reaction)
        => IsOurServer(reaction?.GuildId ?? string.Empty)
            ? GiveawayAsync("record a giveaway entry", (entries, ct) => entries.AddedAsync(reaction!, ct))
            : Task.CompletedTask;

    private Task OnReactionRemovedAsync(DiscordReactionSnapshot reaction)
        => IsOurServer(reaction?.GuildId ?? string.Empty)
            ? GiveawayAsync("record a giveaway withdrawal", (entries, ct) => entries.RemovedAsync(reaction!, ct))
            : Task.CompletedTask;

    private async Task GiveawayAsync(string what, Func<Giveaways.GiveawayReactions, CancellationToken, Task<bool>> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var entries = scope.ServiceProvider.GetRequiredService<Giveaways.GiveawayReactions>();
            await work(entries, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    private async Task RecordAsync(string what, Func<DiscordEventRecorder, CancellationToken, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var recorder = scope.ServiceProvider.GetRequiredService<DiscordEventRecorder>();
            await work(recorder, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    private void StopReading()
    {
        var stop = _readingStop;
        _readingStop = null;

        if (stop is not null)
        {
            stop.Cancel();
            stop.Dispose();
        }
    }

    private Task OnMessageReceivedAsync(DiscordMessageSnapshot message)
        => IsOurServer(message.GuildId)
            ? MessagesAsync("store a Discord message", (handler, ct) => handler.ReceivedAsync([message], ct))
            : Task.CompletedTask;

    private Task OnMessageEditedAsync(DiscordMessageSnapshot message)
        => IsOurServer(message.GuildId)
            ? MessagesAsync("store an edited Discord message", (handler, ct) => handler.EditedAsync(message, ct, ReadyGateway))
            : Task.CompletedTask;

    private Task OnMessagesDeletedAsync(string guildId, string channelId, IReadOnlyList<string> messageIds)
        => IsOurServer(guildId)
            ? MessagesAsync("mark Discord messages deleted", (handler, ct) => handler.DeletedAsync(messageIds, ct, ReadyGateway))
            : Task.CompletedTask;

    private async Task MessagesAsync(string what, Func<DiscordMessageHandler, CancellationToken, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<DiscordMessageHandler>();
            await work(handler, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One message lost; catching up after the next reconnect finds a new one again.
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    /// <summary>Reads every channel and role from the session and stores them.</summary>
    private async Task RefreshServerIndexAsync()
    {
        var gateway = _gateway;
        var guildId = _guildId;
        if (gateway is null || guildId is null)
            return;

        IReadOnlyList<DiscordRoleGain> gains = [];

        await IndexAsync(async (index, ct) =>
            {
                // Read inside the lock, so the stored picture is never older than one already saved.
                if (gateway.ReadServer(guildId) is not { } server)
                {
                    _log.Debug("The Discord session does not know server {GuildId}; not reading its channels", guildId);
                    return;
                }

                gains = await index.RefreshAsync(server, ct).ConfigureAwait(false);
                _log.Information(
                    "Read {Channels} Discord channels and {Roles} roles",
                    server.Channels.Count,
                    server.Roles.Count);
            }).ConfigureAwait(false);

        if (gains.Count > 0)
            await WatchAsync("tell staff about a role's new permissions", (watch, ct) => watch.RolesGainedAsync(gateway, guildId, gains, ct)).ConfigureAwait(false);
    }

    /// <summary>The permission watch never stops anything else: a failure is logged and shown as a problem.</summary>
    private async Task WatchAsync(string what, Func<DiscordPermissionWatch, CancellationToken, Task> work)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var watch = scope.ServiceProvider.GetRequiredService<DiscordPermissionWatch>();
            await work(watch, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    private Task OnChannelChangedAsync(string guildId, DiscordChannelSnapshot channel)
    {
        if (!IsOurServer(guildId))
            return Task.CompletedTask;

        // A category's overwrites flow down to the channels synced with it, and Discord does not
        // promise an update for each of those, so a changed category means reading everything.
        if (channel.Type == Core.Data.Entities.DiscordChannelTypes.Category)
            return RefreshServerIndexAsync();

        return IndexAsync((index, ct) => index.SaveChannelAsync(guildId, channel, ct));
    }

    private Task OnChannelRemovedAsync(string guildId, string channelId)
        => IsOurServer(guildId)
            ? IndexAsync((index, ct) => index.RemoveChannelAsync(guildId, channelId, ct))
            : Task.CompletedTask;

    private Task OnServerChangedAsync(string guildId)
        => IsOurServer(guildId) ? RefreshServerIndexAsync() : Task.CompletedTask;

    private async Task OnMemberJoinedAsync(DiscordMemberJoin member)
    {
        var gateway = _gateway;
        if (gateway is null || !IsOurServer(member.GuildId))
            return;

        // The join gate first: while it is on, its own message is the only one a new member gets.
        var gateTookIt = false;

        try
        {
            using var scope = _scopes.CreateScope();
            if (scope.ServiceProvider.GetService<Gate.JoinGate>() is { } gate)
                gateTookIt = await gate.JoinedAsync(gateway, member, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "The join gate could not take a new Discord member");
            _status.Problem($"The join gate could not take a new member: {e.Message}", _clock.UtcNow);
        }

        try
        {
            using var scope = _scopes.CreateScope();
            var prompt = scope.ServiceProvider.GetRequiredService<Linking.LinkPrompt>();
            await prompt.HandleAsync(gateway, member, CancellationToken.None, ask: !gateTookIt).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not send the link prompt to a new Discord member");
            _status.Problem($"Could not send the link prompt to a new member: {e.Message}", _clock.UtcNow);
        }

        await WelcomeAsync(
            "welcome a new member",
            (welcome, ct) => welcome.JoinedAsync(gateway, member, gateTookIt, ct),
            member.GuildId).ConfigureAwait(false);
    }

    private Task WelcomeWaitingMemberAsync(string guildId, DiscordMemberSnapshot member)
        => WelcomeAsync("welcome a member the join gate let in", (welcome, ct) =>
            _gateway is { } gateway ? welcome.UpdatedAsync(gateway, guildId, member, ct) : Task.FromResult<string?>(null), guildId);

    private Task OnMemberFinishedOnboardingAsync(string guildId, DiscordMemberSnapshot member)
        => WelcomeAsync("welcome a member who finished onboarding", (welcome, ct) =>
            _gateway is { } gateway ? welcome.FinishedOnboardingAsync(gateway, guildId, member, ct) : Task.FromResult<string?>(null), guildId);

    /// <summary>The smart welcome never stops anything else: a failure is logged and shown as a problem.</summary>
    private async Task WelcomeAsync(string what, Func<Welcome.SmartWelcome, CancellationToken, Task<string?>> work, string guildId)
    {
        if (!IsOurServer(guildId))
            return;

        try
        {
            using var scope = _scopes.CreateScope();
            await work(scope.ServiceProvider.GetRequiredService<Welcome.SmartWelcome>(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not {What}", what);
            _status.Problem($"Could not {what}: {e.Message}", _clock.UtcNow);
        }
    }

    /// <summary>The bot may sit in more than one server; only the one in settings is kept.</summary>
    private bool IsOurServer(string guildId)
        => _guildId is { } ours && string.Equals(ours, guildId, StringComparison.Ordinal);

    private async Task IndexAsync(Func<DiscordServerIndex, CancellationToken, Task> work)
    {
        await _indexing.WaitAsync().ConfigureAwait(false);

        try
        {
            using var scope = _scopes.CreateScope();
            var index = scope.ServiceProvider.GetRequiredService<DiscordServerIndex>();
            await work(index, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The lists go stale until the next change or sign-in; nothing else stops.
            _log.Warning(e, "Could not save the Discord server's channels and roles");
            _status.Problem($"Could not save the Discord server's channels and roles: {e.Message}", _clock.UtcNow);
        }
        finally
        {
            _indexing.Release();
        }
    }

    private async Task OnDisconnectedAsync(DiscordDisconnect disconnect)
    {
        var now = _clock.UtcNow;
        _disconnectedAt ??= now;

        // Member updates stop with the connection, so the stored list may fall behind.
        await ForgetMembersReadAsync().ConfigureAwait(false);

        if (disconnect.IntentsRefused && (_sessionOptions.MemberEvents || _sessionOptions.MessageContent))
        {
            // Connect again without the refused intents, straight away: the moderation log and
            // the commands need neither. When the flags could not be read to say which, both go.
            var missing = disconnect.MissingIntents is { Count: > 0 } named
                ? named
                : ["Server Members Intent", "Message Content Intent"];

            _intentsRefusedFor = _fingerprint;
            _membersRefused = missing.Contains("Server Members Intent");
            _contentRefused = missing.Contains("Message Content Intent");

            _status.IntentsRefused(disconnect.Reason, now, missing);
            _log.Warning("{Reason} Connecting without them", disconnect.Reason);
            _nextAttemptAt = null;
            await TearDownAsync().ConfigureAwait(false);
            return;
        }

        if (disconnect.Fatal)
        {
            _status.Failed(disconnect.Reason, now);
            _log.Error("Discord bot stopped: {Reason}. Fix the settings; the bot will try again when they change", disconnect.Reason);
            _stopped = true;
            await TearDownAsync().ConfigureAwait(false);
            return;
        }

        _gapRead = false;
        _membersRead = false;
        _status.Disconnected(disconnect.Reason, now);
        _log.Warning("Discord bot lost its connection: {Reason}. Reconnecting", disconnect.Reason);
    }

    private async Task OnCommandAsync(DiscordCommandCall call)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            // A right-click menu may answer with a form rather than a reply (acting from Discord
            // design §2); a null reply means it did.
            if (call.Kind != DiscordCommandKind.Slash)
            {
                // The one menu for every member: Report to mods. It records no command fact.
                if (call.Kind == DiscordCommandKind.Message && call.CommandName == DiscordCommands.ReportMenu)
                {
                    var report = scope.ServiceProvider.GetRequiredService<ReportCommand>();
                    if (await report.HandleMenuAsync(call, ReadyGateway, CancellationToken.None).ConfigureAwait(false) is { } said)
                        await call.ReplyAsync(said, CancellationToken.None).ConfigureAwait(false);

                    return;
                }

                var staff = scope.ServiceProvider.GetRequiredService<StaffInteractionHandler>();
                if (await staff.HandleMenuAsync(call, ReadyGateway, CancellationToken.None).ConfigureAwait(false) is { } answer)
                    await call.ReplyAsync(answer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // /notify opens the event alerts form; a null reply means it did.
            if (call.CommandName == DiscordCommands.Notify)
            {
                var notify = scope.ServiceProvider.GetRequiredService<NotifyCommand>();
                if (await notify.RunAsync(call, CancellationToken.None).ConfigureAwait(false) is { } told)
                    await call.ReplyAsync(told, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // /supporter-code answers privately with the caller's code; it follows the Ko-fi setting.
            if (call.CommandName == DiscordCommands.SupporterCode)
            {
                var supporterCode = scope.ServiceProvider.GetRequiredService<SupporterCodeCommand>();
                await call.ReplyAsync(await supporterCode.RunAsync(call, CancellationToken.None).ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // /ban and /kick open the reasons form and keep a confirmation waiting, which is the
            // staff handler's (Discord commands design §3.3).
            if (StaffInteractionHandler.HandlesCommand(call.CommandName))
            {
                var staff = scope.ServiceProvider.GetRequiredService<StaffInteractionHandler>();
                if (await staff.HandleCommandAsync(call, ReadyGateway, CancellationToken.None).ConfigureAwait(false) is { } answer)
                    await call.ReplyAsync(answer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // A slash command may answer with a form as its first answer too; a null reply means
            // it did.
            var handler = scope.ServiceProvider.GetRequiredService<DiscordCommandHandler>();
            if (await handler.RunAsync(call, CancellationToken.None, ReadyGateway).ConfigureAwait(false) is { } reply)
                await call.ReplyAsync(reply, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Error(e, "The /{Command} command failed", call.CommandName);
            _status.Problem($"/{call.CommandName} failed: {e.Message}", _clock.UtcNow);

            try
            {
                await call.ReplyAsync(
                        DiscordReply.Say("Something went wrong on Modbot's side. The operator can find the details in the log."),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception replyError)
            {
                _log.Debug(replyError, "Could not tell Discord that the command failed");
            }
        }
    }

    /// <summary>A press on one of the bot's buttons: answered like a command, only to the person who pressed.</summary>
    private async Task OnButtonAsync(DiscordButtonPress press)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            // The join gate's buttons first: a member's Get in, I agree and Check, and staff's Hold,
            // Lift hold and Pause invites on an alert (join gate design §4 and §8). The gateway
            // acknowledged these before this ran, as it always has.
            if (Gate.JoinGateButtons.Is(press.ButtonId) && scope.ServiceProvider.GetService<Gate.JoinGate>() is { } gate)
            {
                var gateReply = await gate.PressAsync(ReadyGateway, press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(gateReply, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // Open second instance, under an alert that says an instance is full.
            if (Alerts.SecondInstanceButton.Is(press.ButtonId))
            {
                var secondReply = await scope.ServiceProvider.GetRequiredService<Alerts.SecondInstancePress>()
                    .PressAsync(press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(secondReply, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // A role menu's button or drop-down list: gives the role, or takes it back.
            if (RoleMenus.RoleMenuMessage.IsPress(press.ButtonId))
            {
                var menuReply = await scope.ServiceProvider.GetRequiredService<RoleMenus.RoleMenuPress>()
                    .HandleAsync(ReadyGateway, press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(menuReply, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // A vote's option button or drop-down list: saves the member's choice, or changes it.
            if (Votes.VoteMessage.IsPress(press.ButtonId))
            {
                var voteReply = await scope.ServiceProvider.GetRequiredService<Votes.VotePress>()
                    .HandleAsync(press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(voteReply, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // /event's question and /post's preview (Discord commands design §3.3, steps 7 and 8).
            if (EventCommand.IsButton(press.ButtonId))
            {
                var eventAnswer = await scope.ServiceProvider.GetRequiredService<EventCommand>()
                    .HandleButtonAsync(press, CancellationToken.None).ConfigureAwait(false);

                if (eventAnswer is not null)
                    await press.ReplyAsync(eventAnswer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // /profile's Edit and Who sees what: they open a form, or ask which page of fields.
            if (ProfileCommand.IsButton(press.ButtonId))
            {
                var profileAnswer = await scope.ServiceProvider.GetRequiredService<ProfileCommand>()
                    .HandleButtonAsync(press, CancellationToken.None).ConfigureAwait(false);

                if (profileAnswer is not null)
                    await press.ReplyAsync(profileAnswer, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // The Notify me button under an event's channel post (event alerts design §6).
            if (NotifyCommand.IsButton(press.ButtonId))
            {
                var notifyAnswer = await scope.ServiceProvider.GetRequiredService<NotifyCommand>()
                    .HandleButtonAsync(press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(notifyAnswer, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // Member tickets: the panel's open buttons, and Close and Delete inside a ticket. A
            // delete takes the thread the answer would go to, so a failed reply is not a failure.
            if (Tickets.DiscordTickets.IsButton(press.ButtonId))
            {
                var ticketAnswer = await scope.ServiceProvider.GetRequiredService<Tickets.DiscordTickets>()
                    .HandleButtonAsync(ReadyGateway, press, _sessionOptions.MessageContent, CancellationToken.None)
                    .ConfigureAwait(false);

                try
                {
                    await press.ReplyAsync(ticketAnswer, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception replyError)
                {
                    _log.Debug(replyError, "Could not answer a ticket button");
                }

                return;
            }

            // /find's View profile: the member's card, as /profile shows it to the one who pressed.
            if (FindCommand.IsButton(press.ButtonId))
            {
                var findAnswer = await scope.ServiceProvider.GetRequiredService<FindCommand>()
                    .HandleButtonAsync(press, CancellationToken.None).ConfigureAwait(false);
                await press.ReplyAsync(findAnswer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            if (PostCommand.IsButton(press.ButtonId))
            {
                var postAnswer = await scope.ServiceProvider.GetRequiredService<PostCommand>()
                    .HandleButtonAsync(press, CancellationToken.None).ConfigureAwait(false);

                if (postAnswer is not null)
                    await press.ReplyAsync(postAnswer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            // The staff buttons under cards, lookups and confirmations; everything else is /me's.
            if (StaffMenus.IsStaffButton(press.ButtonId))
            {
                var staff = scope.ServiceProvider.GetRequiredService<StaffInteractionHandler>();
                if (await staff.HandleButtonAsync(press, ReadyGateway, CancellationToken.None).ConfigureAwait(false) is { } answer)
                    await press.ReplyAsync(answer, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            var reply = await scope.ServiceProvider.GetRequiredService<DiscordCommandHandler>()
                .HandleButtonAsync(press, ReadyGateway, CancellationToken.None).ConfigureAwait(false);
            await press.ReplyAsync(reply, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Error(e, "The {Button} button failed", press.ButtonId);
            _status.Problem($"A button failed: {e.Message}", _clock.UtcNow);

            try
            {
                await press.ReplyAsync(
                        DiscordReply.Say("Something went wrong on Modbot's side. The operator can find the details in the log."),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception replyError)
            {
                _log.Debug(replyError, "Could not tell Discord that the button failed");
            }
        }
    }

    /// <summary>
    /// Suggestions while somebody types into an option that has them. Discord gives three seconds
    /// and no way to put it off, so a failure answers with nothing rather than an error: an empty
    /// list is what the person sees either way.
    /// </summary>
    private async Task OnSuggestionAskedAsync(DiscordSuggestionAsk ask)
    {
        IReadOnlyList<DiscordSuggestion> suggestions;

        try
        {
            using var scope = _scopes.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<DiscordCommandHandler>();
            suggestions = await handler.SuggestAsync(ask, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Warning(e, "Could not suggest names for /{Command}", ask.CommandName);
            suggestions = [];
        }

        try
        {
            await ask.AnswerAsync(suggestions, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Too late, or the person moved on: Discord has already stopped waiting.
            _log.Debug(e, "Could not send suggestions for /{Command}", ask.CommandName);
        }
    }

    /// <summary>A form the bot showed was sent: answered only to the person who sent it.</summary>
    private async Task OnFormSubmittedAsync(DiscordFormSubmit submit)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            // /post new's form; every other form is the staff handler's.
            if (PostCommand.IsForm(submit.FormId))
            {
                var written = await scope.ServiceProvider.GetRequiredService<PostCommand>()
                    .HandleFormAsync(submit, CancellationToken.None).ConfigureAwait(false);
                await submit.ReplyAsync(written, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // /vote's form: the question and the options.
            if (VoteCommand.IsForm(submit.FormId))
            {
                var voted = await scope.ServiceProvider.GetRequiredService<VoteCommand>()
                    .HandleFormAsync(submit, CancellationToken.None).ConfigureAwait(false);
                await submit.ReplyAsync(voted, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // A profile form is the member's own: it has its own handler and no account.
            if (ProfileCommand.IsForm(submit.FormId))
            {
                var profileAnswer = await scope.ServiceProvider.GetRequiredService<ProfileCommand>()
                    .HandleFormAsync(submit, CancellationToken.None).ConfigureAwait(false);
                await submit.ReplyAsync(profileAnswer, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // /notify's form is a member's too, and needs no account.
            if (NotifyCommand.IsForm(submit.FormId))
            {
                var notified = await scope.ServiceProvider.GetRequiredService<NotifyCommand>()
                    .HandleFormAsync(submit, CancellationToken.None).ConfigureAwait(false);
                await submit.ReplyAsync(notified, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // A report form is a member's, not a moderator's: it has its own handler and no account.
            if (ReportCommand.IsReportForm(submit.FormId))
            {
                var said = await scope.ServiceProvider.GetRequiredService<ReportCommand>()
                    .HandleFormAsync(submit, ReadyGateway, CancellationToken.None).ConfigureAwait(false);
                await submit.ReplyAsync(said, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            var staff = scope.ServiceProvider.GetRequiredService<StaffInteractionHandler>();
            var reply = await staff.HandleFormAsync(submit, ReadyGateway, CancellationToken.None).ConfigureAwait(false);
            await submit.ReplyAsync(reply, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Error(e, "A form failed");
            _status.Problem($"A form failed: {e.Message}", _clock.UtcNow);

            try
            {
                await submit.ReplyAsync(
                        DiscordReply.Say("Something went wrong on Modbot's side. The operator can find the details in the log."),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception replyError)
            {
                _log.Debug(replyError, "Could not tell Discord that the form failed");
            }
        }
    }

    /// <summary>Marks the stored member list as possibly out of date, for the server the bot is on.</summary>
    private async Task ForgetMembersReadAsync()
    {
        if (_guildId is { } guildId)
        {
            await RecordAsync("note the member list may be out of date", (recorder, token) =>
                recorder.MembersUnreadAsync(guildId, token)).ConfigureAwait(false);
        }
    }

    private async Task TearDownAsync()
    {
        await ForgetMembersReadAsync().ConfigureAwait(false);

        var gateway = _gateway;
        _gateway = null;
        _guildId = null;
        _registeredNames = null;
        _disconnectedAt = null;

        StopReading();
        _gapRead = false;
        _membersRead = false;

        if (gateway is null)
            return;

        gateway.MemberJoined -= OnMemberJoinedAsync;
        gateway.Ready -= OnReadyAsync;
        gateway.Resumed -= OnResumedAsync;
        gateway.Disconnected -= OnDisconnectedAsync;
        gateway.CommandReceived -= OnCommandAsync;
        gateway.ButtonPressed -= OnButtonAsync;
        gateway.FormSubmitted -= OnFormSubmittedAsync;
        gateway.SuggestionAsked -= OnSuggestionAskedAsync;
        gateway.ChannelChanged -= OnChannelChangedAsync;
        gateway.ChannelRemoved -= OnChannelRemovedAsync;
        gateway.ServerChanged -= OnServerChangedAsync;
        gateway.MessageReceived -= OnMessageReceivedAsync;
        gateway.MessageEdited -= OnMessageEditedAsync;
        gateway.MessagesDeleted -= OnMessagesDeletedAsync;
        gateway.MemberJoined -= RecordMemberJoinedAsync;
        gateway.MemberJoined -= TrackInviteAsync;
        gateway.InviteCreated -= OnInviteCreatedAsync;
        gateway.InviteDeleted -= OnInviteDeletedAsync;
        gateway.MemberLeft -= OnMemberLeftAsync;
        gateway.MemberUpdated -= OnMemberUpdatedAsync;
        gateway.MemberUpdated -= WelcomeWaitingMemberAsync;
        gateway.MemberFinishedOnboarding -= OnMemberFinishedOnboardingAsync;
        gateway.MemberBanned -= OnMemberBannedAsync;
        gateway.MemberUnbanned -= OnMemberUnbannedAsync;
        gateway.VoiceChanged -= OnVoiceChangedAsync;
        gateway.AuditLogChanged -= OnAuditLogChangedAsync;
        gateway.ReactionAdded -= OnReactionAddedAsync;
        gateway.ReactionRemoved -= OnReactionRemovedAsync;

        try
        {
            await gateway.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _log.Debug(e, "Ignoring an error while closing the Discord session");
        }
    }

    private async Task<BotConfig> ReadConfigAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();

        var settings = await db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => new { s.DiscordBotTokenEncrypted, s.DiscordGuildId, s.DiscordLinkPromptNewMembers, s.DiscordCommands, s.EventAlertsOn, s.KofiOn })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (settings is null)
            return new BotConfig(null, null, false, false, DiscordCommandSwitches.Empty, false, false);

        var token = protector.Unprotect(settings.DiscordBotTokenEncrypted);

        var sendsEvents = await db.DiscordEventRoutes.AsNoTracking()
            .AnyAsync(r => r.Enabled && r.ChannelId != "", ct)
            .ConfigureAwait(false);

        return new BotConfig(
            string.IsNullOrWhiteSpace(token) ? null : token,
            string.IsNullOrWhiteSpace(settings.DiscordGuildId) ? null : settings.DiscordGuildId.Trim(),
            sendsEvents,
            settings.DiscordLinkPromptNewMembers,
            settings.DiscordCommands,
            settings.EventAlertsOn,
            settings.KofiOn);

    }

    private static string Fingerprint(string token, string guildId, bool memberEvents)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            token + '\n' + guildId + '\n' + (memberEvents ? "members" : string.Empty))));

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private sealed record BotConfig(string? Token, string? GuildId, bool LogChannelConfigured, bool MemberEvents, string Commands, bool AlertsOn, bool KofiOn);

}
