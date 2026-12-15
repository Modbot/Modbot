using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.VRChat;
using Modbot.VRChat.Sync;

namespace Modbot.Api.Features.Health;

/// <summary>
/// What the producers and the gate would tell an operator about themselves.
/// </summary>
/// <remarks>
/// <para>
/// Spec 4.2.3 and 4.3.3 both require this and nothing surfaced it: <c>SyncDiagnostics</c> has been
/// populated and readable with no reader, which is the same shape of problem as an analytics
/// foundation with no producer — the machinery works and nobody can see it.
/// </para>
/// <para>
/// <strong>Two endpoints, because the two audiences are different.</strong> The gate summary is
/// available to any signed-in account: a moderator whose action did nothing needs to be able to
/// tell "Modbot is cold-stopped" from "Modbot is broken", and withholding that produces a support
/// question instead of an informed wait. The detail — per-bucket budgets, poll rate reasoning, the
/// audit-log event types Modbot could not map — is Modbot's operational record and takes
/// <c>ViewOperationalLog</c>, which is the same line spec 5.9.4 draws for the logs themselves.
/// </para>
/// </remarks>
public static class SyncHealthEndpoints
{
    public static IEndpointRouteBuilder MapSyncHealth(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var health = app.MapGroup("/api/health").WithTags("Health");

        // Everything but the gate needs the VRChat link like the rest of the app (the default
        // policy). The gate is mapped on the outer group so the policy it names is the only one
        // it carries: authorization metadata accumulates, and a policy added on the endpoint would
        // not lift one inherited from the group.
        var group = health.MapGroup(string.Empty).RequireAuthorization();

        health.MapGet("/gate", async (
                [FromServices] IVRChatGate gate,
                // Optional: only the host that decides it registers it.
                [FromServices] Modbot.Core.Configuration.PretendVRChatMode? pretend,
                CancellationToken ct) =>
            {
                var (health, _) = await GateHealthReader.ReadAsync(gate, ct, pretend);
                return Results.Ok(health);
            })
            .WithName("GetGateHealth")
            .WithSummary("Get VRChat gate health")
            .WithDescription(
                "Whether Modbot is reaching VRChat, and whether that is a problem. "
                + "`status` is the load-bearing field. RateLimited and WafBlocked both stop "
                + "traffic and look identical from outside, and they mean opposite things: a cold "
                + "stop is spec 4.3.1 working as designed and recovers on its own, while a WAF "
                + "block needs an egress proxy and will not clear by itself.\n\n"
                + "Available to any signed-in account. A moderator whose action did nothing needs "
                + "to be able to tell waiting from broken.")
            .Produces<GateHealth>()
            // Signed in is enough, before the VRChat link as well as after. The setup wizard shows
            // the sign-in wait banner from the moment the VRChat account step has run, which is two
            // steps before the administrator links their own account; the group's default policy
            // would answer 403 until then and the banner would never appear when it matters most.
            .RequireAuthorization(ModbotAuth.SignedInPolicy);

        group.MapGet("/sync", async (
                [FromServices] IVRChatGate gate,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] CaptchaCheckState captchaCheck,
                // Optional: a host that registered the API without the producers still answers,
                // and says so, rather than failing to resolve a service at request time.
                [FromServices] SyncDiagnostics? diagnostics,
                [FromServices] UserRefreshQueue? queue,
                // Optional for the same reason: the bot is wired by the host, not by the API.
                [FromServices] Modbot.Core.Discord.IDiscordBotStatus? discordBot,
                [FromServices] Modbot.Core.Discord.IDiscordServerEvents? serverEvents,
                // Optional like the rest: a host without AI registered has no spend to warn about.
                [FromServices] Modbot.AI.Usage.AiSpendReport? aiSpend,
                // Optional for the same reason: a test host has no log store and no Cloud address.
                [FromServices] Modbot.Core.Logging.Store.DatabaseLogSink? logStore,
                [FromServices] Modbot.Core.Configuration.ModbotCloudAddress? cloudAddress,
                [FromServices] Modbot.Core.Configuration.PretendVRChatMode? pretend,
                [FromServices] Modbot.Backups.BackupRunState? backupState,
                CancellationToken ct) =>
            {
                var (health, buckets) = await GateHealthReader.ReadAsync(gate, ct, pretend);

                var settings = await db.Settings.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == 1, ct);

                return Results.Ok(new SyncHealth(
                    health,
                    buckets,
                    diagnostics is not null,
                    PollRate(diagnostics?.AuditLogPollRate),
                    Run(diagnostics?.LastAuditLogRun),
                    Run(diagnostics?.LastGroupInfoRun),
                    Run(diagnostics?.LastUserProfileRun),
                    settings?.AuditLogPolledAt,
                    settings?.GroupInfoPolledAt,
                    settings?.UserProfilePolledAt,
                    settings?.AuditLogCatchUpComplete ?? false,
                    settings?.AuditLogSyncedThrough,
                    !string.IsNullOrWhiteSpace(settings?.ManagedGroupId),
                    diagnostics?.UnmappedAuditEvents
                        .Select(e => new UnmappedEvent(
                            e.EventType, e.Count, e.FirstSeen, e.LastSeen,
                            e.SampleEntryId, e.SampleDescription))
                        .ToList() ?? [],
                    Horizon(diagnostics?.HistoryHorizonReached),
                    Profiles(diagnostics, queue),
                    discordBot?.Snapshot(),
                    diagnostics is null ? null : new SweepHealth(
                        diagnostics.MemberSweep.Phase,
                        settings?.MemberSweepCompletedAt,
                        settings?.MemberSweepStartedAt,
                        settings?.MemberSweepOffset ?? 0,
                        settings?.MemberSweepCount ?? 0,
                        diagnostics.MemberSweep.PagesWalked,
                        diagnostics.MemberSweep.RowsChanged,
                        diagnostics.MemberSweep.FactsWritten,
                        diagnostics.MemberSweep.FactsDeduplicated,
                        diagnostics.MemberSweep.NextPassAt,
                        ColdStopped(buckets, VRChatEndpointClass.GroupsMembers),
                        settings?.MemberSweepPolledAt,
                        Run(diagnostics.LastMemberSweepRun)),
                    diagnostics is null ? null : new SweepHealth(
                        diagnostics.BanSweep.Phase,
                        settings?.BanSweepCompletedAt,
                        settings?.BanSweepStartedAt,
                        settings?.BanSweepOffset ?? 0,
                        settings?.BanSweepCount ?? 0,
                        diagnostics.BanSweep.PagesWalked,
                        diagnostics.BanSweep.RowsChanged,
                        diagnostics.BanSweep.FactsWritten,
                        diagnostics.BanSweep.FactsDeduplicated,
                        diagnostics.BanSweep.NextPassAt,
                        ColdStopped(buckets, VRChatEndpointClass.GroupsBans),
                        settings?.BanSweepPolledAt,
                        Run(diagnostics.LastBanSweepRun)),
                    clock.UtcNow,
                    await DiscordChannelProblemsAsync(db, settings?.VRChatImagesProxied ?? false, ct),
                    await ReadBackAsync(db, settings?.DiscordGuildId, ct),
                    aiSpend is null
                        ? []
                        : [.. (await aiSpend.WarningsAsync(ct)).Select(w => new AiSpendWarningView(
                            w.AppliesTo,
                            w.Feature,
                            w.Feature is null ? null : Modbot.AI.Usage.AiFeatures.LabelOf(w.Feature),
                            w.Period,
                            w.Unit,
                            w.Limit,
                            w.Spent,
                            w.Estimate,
                            w.Reached,
                            w.PartUnknown))],
                    await AiCallsAsync(db, clock.UtcNow, ct),
                    await EmailAsync(db, clock.UtcNow, ct),
                    await CalendarHealthAsync(db, settings, discordBot, serverEvents, clock.UtcNow, ct),
                    await PausedRulesAsync(db, ct),
                    Run(diagnostics?.LastUserReadRun),
                    UserReads(diagnostics),
                    cloudAddress is null || cloudAddress.Disabled
                        ? null
                        : new CloudReportHealth(
                            settings?.CloudLastReportAt,
                            settings?.CloudLastReportOk,
                            settings?.CloudLastReportProblem,
                            settings?.CloudServerId is { Length: > 0 },
                            cloudAddress.Endpoint.Host,
                            settings?.SendUsageReport ?? true),
                    await LogsAsync(db, logStore, cloudAddress, ct),
                    GroupPermissions(settings),
                    Captcha(settings, captchaCheck, clock.UtcNow),
                    await GateHealthReader.ReadLanesAsync(gate, ct),
                    await BackupsAsync(db, clock.UtcNow, backupState, ct)));
            })
            .RequiresFlag(ModbotPermissions.ViewOperationalLog)
            .WithName("GetSyncHealth")
            // The inside of each sync job, for the Health page: left out of the public API reference.
            .ExcludeFromDescription()
            .WithSummary("Get sync health")
            .WithDescription(
                "Producer poll rate, last runs, bucket budgets, and unmapped audit-log event types. "
                + "`unmappedAuditEvents` lists audit-log event types VRChat has sent that Modbot has "
                + "no name for yet. Each is still recorded, as `modbot.unrecognised` with VRChat's "
                + "own wording kept, so nothing is lost — but each is also a mapping worth adding.\n\n"
                + "The poll rate carries the producer's own reason for the interval it chose. "
                + "Without it a deliberately slow poll and a stuck one are indistinguishable "
                + "(spec 4.2.3).\n\n"
                + "`now` is the server's clock. Ages should be computed against it rather than "
                + "against the browser's, which is not the authority for anything here.")
            .Produces<SyncHealth>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/discord-bot", (
                // Optional like the sync read's: the bot is wired by the host, not by the API.
                [FromServices] Modbot.Core.Discord.IDiscordBotStatus? discordBot) =>
                Results.Ok(new DiscordBotStateView(discordBot?.Snapshot().State)))
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("GetDiscordBotState")
            .WithSummary("Get the Discord bot's state")
            .WithDescription(
                "Where the Discord bot is: `NotConfigured`, `Connecting`, `Connected`, `Disconnected` "
                + "or `Failed`; null when this server runs no bot. The word alone, for the "
                + "Integrations page, so it needs ManageSettings rather than ViewOperationalLog. "
                + "The bot's errors and counts stay in the sync health read.")
            .Produces<DiscordBotStateView>()
            .Produces(StatusCodes.Status403Forbidden);

        return app;
    }

    /// <summary>The Last backup line on the Database card.</summary>
    private static async Task<BackupHealth> BackupsAsync(
        ModbotContext db, DateTimeOffset now, Modbot.Backups.BackupRunState? state, CancellationToken ct)
    {
        var status = await Modbot.Backups.BackupStatus.ReadAsync(db, now, ct);

        return new BackupHealth(
            status.State,
            status.LastGoodAt,
            status.LastGoodBytes,
            status.Error,
            status.SameDisk,
            state?.Running ?? false);
    }

    /// <summary>
    /// The log store and the copy sent to Modbot Cloud.
    /// </summary>
    /// <remarks>
    /// Null when this host has no log store at all, which is every test host and the build that
    /// writes the OpenAPI document. On a real deployment it is always present, because the answer
    /// "sending is off" is itself worth showing.
    /// </remarks>
    private static async Task<LogHealth?> LogsAsync(
        ModbotContext db,
        Modbot.Core.Logging.Store.DatabaseLogSink? store,
        Modbot.Core.Configuration.ModbotCloudAddress? cloud,
        CancellationToken ct)
    {
        if (store is null)
            return null;

        var status = store.Status;

        var shipping = await Modbot.Core.Logging.Store.CloudLogStatus.ReadAsync(
            db, cloud ?? Modbot.Core.Configuration.ModbotCloudAddress.Default, ct);

        return new LogHealth(
            status.Storing,
            status.Written,
            status.Dropped,
            status.LastWriteAt,
            status.LastError,
            status.LastErrorAt,
            shipping.On,
            shipping.Allowed,
            shipping.Registered,
            shipping.LastSentAt,
            shipping.Waiting,
            shipping.Dropped,
            shipping.LastError,
            shipping.LastErrorAt);
    }

    /// <summary>
    /// Moderation rules that stopped themselves (AI moderation design §13.2).
    /// </summary>
    /// <remarks>
    /// A paused rule is not doing what the operator told it to do, and nothing else on the screen
    /// would say so: the flags keep arriving and the actions quietly stop.
    /// </remarks>
    private static async Task<IReadOnlyList<PausedRule>> PausedRulesAsync(ModbotContext db, CancellationToken ct)
    {
        var lists = await db.ModerationTermLists.AsNoTracking()
            .Where(l => l.PausedAt != null)
            .Select(l => new PausedRule(ModerationRuleKind.TermList, l.Id, l.Name, l.PausedAt!.Value, l.PausedReason))
            .ToListAsync(ct);

        var topics = await db.ModerationTopics.AsNoTracking()
            .Where(t => t.PausedAt != null)
            .Select(t => new PausedRule(ModerationRuleKind.Topic, t.Id, t.Name, t.PausedAt!.Value, t.PausedReason))
            .ToListAsync(ct);

        return [.. lists.Concat(topics).OrderByDescending(r => r.PausedAt)];
    }

    /// <summary>
    /// Each channel an enabled route sends to where the bot is missing a permission it needs, the
    /// channel is gone, or the last post was refused. Attach Files counts only while cards carry
    /// VRChat pictures (<paramref name="picturesSent"/>): they go as files.
    /// </summary>
    private static async Task<IReadOnlyList<DiscordChannelProblem>> DiscordChannelProblemsAsync(
        ModbotContext db, bool picturesSent, CancellationToken ct)
    {
        var channelIds = await db.DiscordEventRoutes.AsNoTracking()
            .Where(r => r.Enabled && r.ChannelId != "")
            .Select(r => r.ChannelId)
            .Distinct()
            .ToListAsync(ct);

        if (channelIds.Count == 0)
            return [];

        var known = await db.DiscordChannels.AsNoTracking()
            .Where(c => channelIds.Contains(c.ChannelId))
            .ToDictionaryAsync(c => c.ChannelId, ct);

        var places = await db.DiscordEventChannels.AsNoTracking()
            .Where(p => channelIds.Contains(p.ChannelId))
            .ToDictionaryAsync(p => p.ChannelId, ct);

        var problems = new List<DiscordChannelProblem>();

        foreach (var id in channelIds.Order(StringComparer.Ordinal))
        {
            known.TryGetValue(id, out var channel);
            places.TryGetValue(id, out var place);

            // A channel the bot has never listed is not reported as missing permissions: before
            // the bot first connects nothing is listed, and the refusal, if any, says the rest.
            var missing = new List<string>();
            if (channel is not null && channel.RemovedAt is null)
            {
                if (!channel.BotCanView) missing.Add("View Channels");
                if (!channel.BotCanSend) missing.Add("Send Messages");
                if (!channel.BotCanEmbedLinks) missing.Add("Embed Links");
                if (picturesSent && !channel.BotCanAttachFiles) missing.Add("Attach Files");
            }

            var removed = channel?.RemovedAt is not null;

            if (missing.Count == 0 && !removed && place?.LastError is null)
                continue;

            problems.Add(new DiscordChannelProblem(
                id, channel?.Name, missing, removed, place?.LastError, place?.LastErrorAt));
        }

        return problems;
    }

    /// <summary>
    /// The group permissions Modbot uses that its VRChat account lacks, from what the group-info
    /// poll last stored. No request of its own.
    /// </summary>
    private static VRChatGroupPermissionsHealth? GroupPermissions(Modbot.Core.Data.Entities.Settings? settings) =>
        settings?.ManagedGroupId is { Length: > 0 } groupId
        && Modbot.VRChat.VRChatGroupPermissions.MissingOf(settings.VRChatAccountPermissions) is { } missing
            ? new VRChatGroupPermissionsHealth(groupId, missing, Modbot.VRChat.VRChatGroupPermissions.RoleNames(settings))
            : null;

    /// <summary>
    /// The join gate's captcha, while the gate asks for it and it is not set up or its check is
    /// failing (captcha-on-join research §3).
    /// </summary>
    private static CaptchaHealth? Captcha(
        Modbot.Core.Data.Entities.Settings? settings, CaptchaCheckState check, DateTimeOffset now)
    {
        if (settings is not { DiscordGateMode: DiscordGateModes.On, DiscordGateNeedsCaptcha: true })
            return null;

        // The same test the gate uses to decide that nobody can solve it.
        if (string.IsNullOrWhiteSpace(settings.DiscordGateTurnstileSiteKey)
            || settings.DiscordGateTurnstileSecretEncrypted is null
            || string.IsNullOrWhiteSpace(settings.PublicAddress))
        {
            return new CaptchaHealth(null, NotSetUp: true);
        }

        return check.IsFailing(now) && check.LastFailureAt is { } failedAt
            ? new CaptchaHealth(failedAt, NotSetUp: false)
            : null;
    }

    /// <summary>
    /// Calendar places that failed, instances that did not open for the current occurrence, a
    /// missing Create Events or Manage Events while an event wants a Discord event (calendar design §3.2, §4), and
    /// places events want that are not set up (§14.3), and Discord events that look like copies of
    /// each other, whoever made them (§16).
    /// </summary>
    private static async Task<CalendarHealth?> CalendarHealthAsync(
        ModbotContext db,
        Modbot.Core.Data.Entities.Settings? settings,
        Modbot.Core.Discord.IDiscordBotStatus? discordBot,
        Modbot.Core.Discord.IDiscordServerEvents? serverEvents,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var guildId = settings?.DiscordGuildId;

        // Read whether or not Modbot has events of its own: other bots make copies too.
        var duplicates = (await Modbot.Api.Features.Calendar.CalendarDiscordDuplicates.BuildAsync(db, serverEvents, ct)).Duplicates;

        // Google is limiting Modbot: nothing goes to Google before then (Google Calendar design §3.7).
        var googleLimitedUntil = settings?.GoogleStoppedUntil is { } until && until > now ? until : (DateTimeOffset?)null;

        var live = await db.CalendarEvents.AsNoTracking()
            .Where(e => e.DeletedAt == null
                && (e.State == Modbot.Core.Data.Entities.CalendarEventStates.Scheduled
                    || e.State == Modbot.Core.Data.Entities.CalendarEventStates.Open))
            .Select(e => new
            {
                e.Id,
                e.Title,
                e.PublishToDiscord,
                e.PublishToVRChat,
                e.PostToChannel,
                e.AutoOpen,
                e.OccurrenceStartsAt,
                e.PublishToGoogle,
                e.PublishToBluesky,
                e.PublishToTwitch,
                e.Visibility,
                e.VRChatRoleIds,
            })
            .ToListAsync(ct);

        if (live.Count == 0)
        {
            return duplicates.Count == 0 && googleLimitedUntil is null
                ? null
                : new CalendarHealth(false, [], [], duplicates, googleLimitedUntil, false);
        }

        var titles = live.ToDictionary(e => e.Id, e => e.Title);
        var ids = titles.Keys.ToList();

        var failedPlaces = await db.CalendarEventPlaces.AsNoTracking()
            .Where(p => ids.Contains(p.EventId) && p.State == Modbot.Core.Data.Entities.CalendarPlaceStates.Failed)
            .ToListAsync(ct);

        var failedOpenings = await db.CalendarOpenings.AsNoTracking()
            .Where(o => ids.Contains(o.EventId) && o.Error != null)
            .ToListAsync(ct);

        var problems = failedPlaces
            .Select(p => new CalendarProblem(
                p.EventId,
                titles[p.EventId],
                p.Place,
                p.Error ?? "Failed",
                p.ErrorAt,
                p.MissingGroupPermission is { } permission && settings?.ManagedGroupId is { Length: > 0 } groupId
                    ? new Modbot.VRChat.MissingGroupPermission(
                        permission, groupId, Modbot.VRChat.VRChatGroupPermissions.RoleNames(settings), p.Error)
                    : null))
            .Concat(failedOpenings
                .Where(o => live.Any(e => e.Id == o.EventId && e.OccurrenceStartsAt == o.OccurrenceStartsAt))
                .Select(o => new CalendarProblem(o.EventId, titles[o.EventId], "instance", o.Error!, o.AttemptedAt)))
            .OrderByDescending(p => p.At)
            .ToList();

        var missingManageEvents = false;
        var missingCreateEvents = false;

        if (live.Any(e => e.PublishToDiscord) && !string.IsNullOrWhiteSpace(guildId))
        {
            var guild = guildId.Trim();
            var server = await db.DiscordServers.AsNoTracking().FirstOrDefaultAsync(s => s.GuildId == guild, ct);

            // A server the bot has never listed is not reported: before it first connects nothing is.
            missingManageEvents = server is { BotCanManageEvents: false };
            missingCreateEvents = server is { BotCanCreateEvents: false };
        }

        var notSetUp = Modbot.Api.Features.Calendar.CalendarReadiness.NotSetUp(
            Modbot.Api.Features.Calendar.CalendarReadiness.Of(settings, discordBot),
            wantsVRChat: live.Any(e => e.PublishToVRChat),
            wantsInstance: live.Any(e => e.AutoOpen),
            wantsDiscordEvent: live.Any(e => e.PublishToDiscord),
            wantsChannelPost: live.Any(e => e.PostToChannel),
            // A members-only event never goes to Google, so it never wants Google set up: the
            // same rule the sending loop follows.
            wantsGoogle: live.Any(e => e.PublishToGoogle && !Modbot.Core.Calendar.CalendarGoogle.MembersOnly(e.Visibility, e.VRChatRoleIds)),
            wantsBluesky: live.Any(e => e.PublishToBluesky),
            // The Twitch schedule is public, so a members-only event never wants it either.
            wantsTwitch: live.Any(e => e.PublishToTwitch && !Modbot.Core.Calendar.CalendarGoogle.MembersOnly(e.Visibility, e.VRChatRoleIds)));

        return problems.Count == 0 && !missingManageEvents && !missingCreateEvents && notSetUp.Count == 0 && duplicates.Count == 0 && googleLimitedUntil is null
            ? null
            : new CalendarHealth(missingManageEvents, problems, notSetUp, duplicates, googleLimitedUntil, missingCreateEvents);
    }

    /// <summary>The read-back's progress for the server in settings, summed from its per-channel rows.</summary>
    private static async Task<DiscordReadBackHealth?> ReadBackAsync(ModbotContext db, string? guildId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(guildId))
            return null;

        var guild = guildId.Trim();

        // Summed in the database: a server with years of threads has thousands of rows.
        var totals = await db.DiscordReadBacks.AsNoTracking()
            .Where(r => r.GuildId == guild)
            .GroupBy(r => 1)
            .Select(g => new
            {
                Channels = g.Count(),
                Finished = g.Count(r => r.FinishedAt != null),
                NoAccess = g.Count(r => r.StoppedBecause == Modbot.Core.Data.Entities.DiscordReadBackStops.NoAccess),
                Stored = g.Sum(r => r.MessagesStored),
                UpdatedAt = g.Max(r => (DateTimeOffset?)r.UpdatedAt),
            })
            .FirstOrDefaultAsync(ct);

        var lastProblem = await db.DiscordReadBacks.AsNoTracking()
            .Where(r => r.GuildId == guild && r.LastError != null)
            .OrderByDescending(r => r.UpdatedAt)
            .Select(r => new { r.LastError, r.UpdatedAt })
            .FirstOrDefaultAsync(ct);

        return new DiscordReadBackHealth(
            totals?.Channels ?? 0,
            totals?.Finished ?? 0,
            totals?.NoAccess ?? 0,
            totals?.Stored ?? 0,
            lastProblem?.LastError,
            lastProblem?.UpdatedAt,
            totals?.UpdatedAt);
    }

    private static async Task<EmailHealth> EmailAsync(ModbotContext db, DateTimeOffset now, CancellationToken ct)
    {
        var summary = await Modbot.Core.Email.EmailQueueStatus.ReadAsync(db, now, ct);
        return new EmailHealth(summary.Queued, summary.Failed, summary.NextSendAt);
    }

    /// <summary>
    /// AI calls over the last hour. Null when there have been none, so the card stays away on a
    /// deployment that does not use AI.
    /// </summary>
    private static async Task<AiCallsHealth?> AiCallsAsync(ModbotContext db, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddHours(-1);

        var counts = await db.AiCalls.AsNoTracking()
            .Where(c => c.At >= since)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Calls = g.Count(),
                Errors = g.Count(c => c.Outcome == AiCallOutcomes.Error || c.Outcome == AiCallOutcomes.Refused),
                TimedOut = g.Count(c => c.Outcome == AiCallOutcomes.TimedOut),
                Fallbacks = g.Count(c => c.Fallback),
            })
            .FirstOrDefaultAsync(ct);

        if (counts is null || counts.Calls == 0)
            return null;

        // Named only while the fallback is doing the answering: on a healthy deployment the model
        // that answers is the one on the settings page, and saying so adds nothing.
        var answering = counts.Fallbacks == 0
            ? null
            : await db.AiCalls.AsNoTracking()
                .Where(c => c.At >= since && c.Outcome == AiCallOutcomes.Answered)
                .OrderByDescending(c => c.Id)
                .Select(c => c.ModelAnswered ?? c.ModelAsked)
                .FirstOrDefaultAsync(ct);

        return new AiCallsHealth(counts.Calls, counts.Errors, counts.TimedOut, counts.Fallbacks, answering);
    }

    private static PollRateReport? PollRate(PollRateDecision? decision)
        => decision is null
            ? null
            : new PollRateReport(
                decision.Interval.TotalSeconds,
                decision.Reason,
                decision.ConsecutiveQuietPolls,
                decision.DecidedAt);

    private static SyncRunSummary? Run(SyncRunReport? report)
        => report is null
            ? null
            : new SyncRunSummary(
                report.Outcome.ToString(),
                report.At,
                report.Duration.TotalSeconds,
                report.Summary);

    /// <summary>Whether any bucket of this class -- the class bucket or the group's own -- is refusing to send.</summary>
    private static bool ColdStopped(IReadOnlyList<BucketHealth> buckets, string endpointClass) =>
        buckets.Any(b => b.IsColdStopped && string.Equals(b.EndpointClass, endpointClass, StringComparison.Ordinal));

    private static HistoryHorizonReport? Horizon(HistoryHorizon? horizon)
        => horizon is null
            ? null
            : new HistoryHorizonReport(horizon.EntriesRead, horizon.ReachedAt);

    /// <summary>
    /// The profile sync's own numbers. Null when it is not registered here -- the table counts
    /// come from its housekeeping pass, and a host with no producer never counts.
    /// </summary>
    private static UserProfileHealth? Profiles(SyncDiagnostics? diagnostics, UserRefreshQueue? queue)
    {
        if (diagnostics is null || queue is null)
            return null;

        var counts = diagnostics.UserProfileCounts;

        return new UserProfileHealth(
            counts?.KnownUsers ?? 0,
            counts?.NeverRefreshed ?? 0,
            counts?.NotFound ?? 0,
            counts?.OldestRefreshedAt,
            queue.Count,
            queue.CountByReason().ToDictionary(p => p.Key.ToString(), p => p.Value, StringComparer.Ordinal),
            queue.InProgress?.UserId,
            diagnostics.UserProfileRefreshesInLastHour,
            diagnostics.UserProfileLastRateLimitedAt,
            counts?.MeasuredAt);
    }

    /// <summary>
    /// The rarer read's own numbers. Its own budget and its own lane, so its own row on the card:
    /// one figure covering both would hide either behind the other.
    /// </summary>
    private static UserReadHealth? UserReads(SyncDiagnostics? diagnostics)
    {
        if (diagnostics is null)
            return null;

        var counts = diagnostics.UserProfileCounts;

        return new UserReadHealth(
            counts?.NeverUserRead ?? 0,
            counts?.OldestUserReadAt,
            diagnostics.UserReadsInLastHour,
            diagnostics.UserReadLastRateLimitedAt);
    }
}
