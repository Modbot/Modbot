using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.Discord.Cards;
using Modbot.Discord.Commands;
using Modbot.Discord.Gateway;
using Modbot.Discord.Linking;
using Modbot.Discord.ModerationLog;

namespace Modbot.Discord.Gate;

/// <summary>The ids of the join gate's buttons, before the server mark (join gate design §4 and §8).</summary>
public static class JoinGateButtons
{
    public const string GetIn = "modbot:gate:in";
    public const string Agree = "modbot:gate:agree";
    public const string Check = "modbot:gate:check";
    public const string Hold = "modbot:gate:hold";
    public const string LiftHold = "modbot:gate:lift";
    public const string PauseInvites = "modbot:gate:pause";

    /// <summary>
    /// Let in, under each person <c>/gate waiting</c> lists: this and <c>:</c> and their Discord id.
    /// The one gate button that names a person, so the only one that carries an id.
    /// </summary>
    public const string LetIn = "modbot:gate:letin";

    public const string GetInLabel = "Get in";
    public const string LetInLabel = "Let in";
    public const string LiftHoldLabel = "Lift hold";

    /// <summary>Whether a pressed button is one of the gate's, server mark or not.</summary>
    public static bool Is(string buttonId)
        => DiscordActionButton.Plain(buttonId).StartsWith("modbot:gate:", StringComparison.Ordinal);

    /// <summary>The id of the Let in button for one person.</summary>
    public static string LetInFor(string discordUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discordUserId);
        return LetIn + ":" + discordUserId;
    }

    /// <summary>The Discord id a Let in button names, or null when this is not one.</summary>
    public static string? LetInTarget(string buttonId)
    {
        ArgumentNullException.ThrowIfNull(buttonId);

        var id = DiscordActionButton.Plain(buttonId);
        return id.Length > LetIn.Length + 1 && id.StartsWith(LetIn + ":", StringComparison.Ordinal)
            ? id[(LetIn.Length + 1)..]
            : null;
    }
}

/// <summary>What one pass of the gate did.</summary>
public sealed record JoinGatePass(int Passed, int LetInInDiscord, int Warned, int Removed, int Left, string? Problem)
{
    public static JoinGatePass Nothing { get; } = new(0, 0, 0, 0, 0, null);
}

/// <summary>
/// The join gate (join gate design): a new member does the steps the server asks for, and Modbot
/// gives them the member role, takes the lock role away, or both; one who does not finish is warned
/// halfway and removed at the end, when the operator set a removal time.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Modbot gives the member role and takes the lock role away; it changes no other role.</strong>
/// So when Modbot is down, new joiners wait and nobody walks in unchecked (owner's answer to Q3). A
/// member role given by anybody else -- a moderator in Discord, the old captcha bot -- counts as let
/// in. So does a lock role taken away by anybody else, once <see cref="LockRoleSettle"/> has passed
/// since the join, because a server's onboarding or another bot may put it on a moment after the join.
/// </para>
/// <para>
/// <strong>Time counts only while the hold-up is the person's</strong> (§6): a pass adds at most two
/// minutes, and none while their welcome waits its turn, the bot cannot give the role, VRChat is refusing reads for a gate that
/// needs a link, linking is not set up, the captcha check is failing or not set up for a gate that
/// needs it, or the person has done every step and waits on Modbot or a hold. A Modbot that was down
/// for a day counts as two minutes.
/// </para>
/// <para>
/// <strong>Watch only does nothing in Discord</strong> (§9): no message, no role, no kick, no hold.
/// Its rows say when the person would have been warned and removed, so it can run beside an older
/// captcha bot for a week and be compared.
/// </para>
/// </remarks>
public sealed class JoinGate
{
    /// <summary>The most a pass adds to anybody's time, so a gap in passes never counts against them.</summary>
    public const int MostMinutesAPass = 2;

    /// <summary>Most removals in any hour; per minute, <see cref="JoinGateState.MostRemovalsAMinute"/>.</summary>
    public const int MostRemovalsAnHour = 30;

    public const int MostRowsAPass = 200;

    public const int MostCaughtUpAPass = 25;

    /// <summary>How long Discord lets invites be paused for at once.</summary>
    public static readonly TimeSpan InvitePause = TimeSpan.FromHours(24);

    /// <summary>
    /// How long after a join somebody without the lock role is still gated, to give a lock role
    /// that comes from onboarding or another bot time to arrive. NOT MEASURED: a cautious placeholder.
    /// </summary>
    public static readonly TimeSpan LockRoleSettle = TimeSpan.FromMinutes(2);

    public const string PassedReason = "Modbot: passed the join gate";
    public const string LockedReason = "Modbot: new member at the join gate";
    public const string RemovedReason = "Modbot: did not finish the join gate";
    public const string YoureIn = "You're in.";
    public const string GateOff = "The join gate is off.";
    public const string NotInServer = "You are not in the server.";
    public const string Held = "New joiners are on hold. Staff will let you in.";
    public const string RulesFirst = "Accept the server's rules in Discord first.";
    public const string CouldNotGiveRole = "Modbot could not give you the role. Staff can see why.";
    public const string AskStaff = "Ask the server's staff to let you in.";
    public const string TooBusy = "Lots of people are getting in right now. You will be let in within a few minutes.";
    public const string CaptchaButtonLabel = "Solve captcha";

    private readonly ModbotContext _db;
    private readonly IFactWriter _facts;
    private readonly EventPartitionMaintainer _partitions;
    private readonly IModbotClock _clock;
    private readonly JoinGateState _state;
    private readonly CaptchaCheckState _captcha;
    private readonly CaptchaTickets _tickets;

    public JoinGate(
        ModbotContext db,
        IFactWriter facts,
        EventPartitionMaintainer partitions,
        IModbotClock clock,
        JoinGateState state,
        CaptchaCheckState captcha)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(partitions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(captcha);

        _db = db;
        _facts = facts;
        _partitions = partitions;
        _clock = clock;
        _state = state;
        _captcha = captcha;
        _tickets = new CaptchaTickets(db, clock);
    }

    // ── Joining ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Somebody joined. Returns true when the gate took them and owes them its own message, so the
    /// link prompt is not sent as well. <see cref="WelcomeNextAsync"/> sends that message.
    /// </summary>
    public async Task<bool> JoinedAsync(IDiscordGateway gateway, DiscordMemberJoin member, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(member);

        if (member.IsBot)
            return false;

        GateSettings settings;

        // The row is made under the lock, with the settings read under it. The welcome is not sent
        // here: many joins at once would be many direct messages at once.
        using (await _state.LockAsync(ct).ConfigureAwait(false))
        {
            settings = await SettingsAsync(ct).ConfigureAwait(false);
            if (settings.Mode == DiscordGateModes.Off || settings.GuildId != member.GuildId || !settings.HasRole)
                return false;

            // Somebody who walks in already holding the member role (given by Onboarding, or kept
            // across a rejoin by another bot) is in. Somebody without the lock role is not known
            // to be in yet: it may be on its way (see LockRoleSettle).
            if (settings.MemberRoleId is { } held && member.Member?.RoleIds.Contains(held, StringComparer.Ordinal) == true)
                return false;

            // Staff joining (a Modbot account's Discord) and the server's owner are not gated.
            var exempt = await ExemptionsAsync(gateway, settings.GuildId, ct).ConfigureAwait(false);
            if (exempt.Covers(member.UserId, [], member.IsBot))
                return false;

            // A join is a new time through the gate. A row still open from before means they left and
            // came back before a pass saw them go: that time ended when they left.
            if (await OpenEntryAsync(settings.GuildId, member.UserId, ct).ConfigureAwait(false) is { } earlier)
            {
                Close(earlier, DiscordGateOutcomes.Left, null);

                // Saved before the new row, which the one-open-row index would otherwise refuse.
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            var entry = await StartAsync(settings, member.UserId, member.Username, _clock.UtcNow, ct).ConfigureAwait(false);
            entry.Pending = member.Member?.IsPending ?? false;

            // When the server asked Modbot to lock new members itself, the lock role goes on now.
            if (settings is { Mode: DiscordGateModes.On, PutsOnLockRole: true, LockRoleId: { } lockRole })
            {
                if (member.Member?.RoleIds.Contains(lockRole, StringComparer.Ordinal) == true)
                    _state.LockRoleWentOn(entry.Id, _clock.UtcNow);
                else
                    await PutOnLockRoleAsync(gateway, settings, entry, ct).ConfigureAwait(false);
            }

            await _db.SaveChangesAsync(ct).ConfigureAwait(false);

            if (settings.Mode != DiscordGateModes.On)
                return false;
        }

        _state.Wake();
        _state.WakeWelcomes();
        return true;
    }

    // ── The pass ─────────────────────────────────────────────────────────────────────────────

    /// <summary>One pass: the gate message, a join spike, people missed while offline, and everybody waiting.</summary>
    public async Task<JoinGatePass> RunAsync(IDiscordGateway gateway, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        JoinGatePass pass;

        // The lock first, then the settings: a settings save waits for a running pass and runs
        // alone, so a pass never acts on a mode or a removal time that changed under it.
        using (await _state.LockAsync(ct).ConfigureAwait(false))
            pass = await PassAsync(gateway, ct).ConfigureAwait(false);

        // The pass may have caught up on people who are owed a welcome.
        _state.WakeWelcomes();

        return pass;
    }

    // ── Welcomes ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Sends the next welcome, at most one: to the person who has waited longest, and no sooner than
    /// <see cref="JoinGateState.WelcomeGap"/> after the last. Returns how long until another may go,
    /// or null when nobody is waiting.
    /// </summary>
    /// <remarks>
    /// The rows with no <see cref="DiscordGateEntry.WelcomedAt"/> are the queue, so a restart loses
    /// nobody. Sent without the gate lock: a Hold or a settings save never waits for Discord.
    /// </remarks>
    public async Task<TimeSpan?> WelcomeNextAsync(IDiscordGateway gateway, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        var now = _clock.UtcNow;
        if (_state.NextWelcomeAt is { } next && now < next)
            return next - now;

        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        if (settings is not { Mode: DiscordGateModes.On, GuildId: { } guildId } || !settings.HasRole)
            return null;

        // Somebody the member list shows as gone, or as let in already (holding the member role, or
        // with no lock role past the settling time), gets no welcome: the pass has yet to close their row.
        var memberRole = System.Text.Json.JsonSerializer.Serialize(new[] { settings.MemberRoleId });
        var lockRole = System.Text.Json.JsonSerializer.Serialize(new[] { settings.LockRoleId });
        var lockOnly = settings.MemberRoleId is null;
        var settled = now - LockRoleSettle;

        // A row whose lock role never went on is not let in for lacking it (see LockRoleWaitingToGoOn);
        // its problem says so, and that is all a query can see of it.
        var putsOn = settings.PutsOnLockRole;
        var waiting = await _db.DiscordGateEntries.AsNoTracking()
            .Where(e => e.GuildId == guildId && e.ClosedAt == null && !e.WatchOnly && e.WelcomedAt == null
                        && !_db.DiscordMembers.Any(m => m.GuildId == guildId && m.UserId == e.DiscordUserId
                                                        && (m.LeftAt != null
                                                            || (!lockOnly && EF.Functions.JsonContains(m.Roles, memberRole))
                                                            || (lockOnly && e.JoinedAt <= settled && !EF.Functions.JsonContains(m.Roles, lockRole)
                                                                && !(putsOn && e.Problem != null && e.Problem.StartsWith(PutOnProblem))))))
            .OrderBy(e => e.JoinedAt)
            .Select(e => new { e.Id, e.DiscordUserId })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (waiting is null)
            return null;

        // Taken before the send, so a send that throws still waits its turn.
        _state.NextWelcomeAt = now + JoinGateState.WelcomeGap;

        var tooFast = await WelcomeAsync(gateway, settings, waiting.DiscordUserId, ct).ConfigureAwait(false);

        var sentAt = _clock.UtcNow;
        var wait = tooFast ? JoinGateState.WelcomePauseAfterRateLimit : JoinGateState.WelcomeGap;
        _state.NextWelcomeAt = sentAt + wait;

        // Marked only once Discord has answered, so a crash in the middle sends it after the restart.
        // Not cancelled by a shutdown: the welcome has gone out and must not go out twice.
        // Their time starts here: waiting for the welcome was not their hold-up.
        await _db.DiscordGateEntries
            .Where(e => e.Id == waiting.Id && e.WelcomedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.WelcomedAt, sentAt)
                .SetProperty(e => e.LastCountedAt, sentAt), CancellationToken.None)
            .ConfigureAwait(false);

        return wait;
    }

    private async Task<JoinGatePass> PassAsync(IDiscordGateway gateway, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        if (settings.GuildId is null)
            return JoinGatePass.Nothing;

        // Rows made under another mode end: Watch only never turns into removals.
        await CloseOtherModesAsync(settings, ct).ConfigureAwait(false);

        string? problem = await KeepMessageAsync(gateway, settings, ct).ConfigureAwait(false);

        if (settings.Mode == DiscordGateModes.Off || !settings.HasRole)
            return JoinGatePass.Nothing with { Problem = problem };

        if (settings.Mode == DiscordGateModes.On)
        {
            problem ??= await SpikeAsync(gateway, settings, ct).ConfigureAwait(false);

            // A spike may have just held new joiners; nobody gets in on the old answer.
            settings = await SettingsAsync(ct).ConfigureAwait(false);
        }

        if (settings is not { GuildId: { } guildId } || !settings.HasRole)
            return JoinGatePass.Nothing with { Problem = problem };

        await CatchUpAsync(gateway, settings, ct).ConfigureAwait(false);

        var now = _clock.UtcNow;

        // A page of the open rows at a time, carrying on from where the last pass stopped and
        // starting over at the oldest once it reaches the end, so a crowd of more than a page never
        // keeps the newest joiners from being looked at. A row not looked at this pass only counts
        // less time (a pass adds at most two minutes), never more.
        var after = _state.PageAfter;
        var entries = await _db.DiscordGateEntries
            .Where(e => e.GuildId == guildId && e.ClosedAt == null && (after == null || e.JoinedAt > after))
            .OrderBy(e => e.JoinedAt)
            .Take(MostRowsAPass)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        _state.PageAfter = entries.Count < MostRowsAPass ? null : entries[^1].JoinedAt;

        if (entries.Count == 0)
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return JoinGatePass.Nothing with { Problem = problem };
        }

        var ids = entries.Select(e => e.DiscordUserId).ToList();
        var members = await _db.DiscordMembers.AsNoTracking()
            .Where(m => m.GuildId == guildId && ids.Contains(m.UserId))
            .Select(m => new { m.UserId, m.Roles, m.LeftAt, m.IsPending })
            .ToDictionaryAsync(m => m.UserId, StringComparer.Ordinal, ct)
            .ConfigureAwait(false);

        var links = await LinksAsync(ids, ct).ConfigureAwait(false);
        var timeIsTheirs = await ModbotIsWorkingAsync(settings, now, ct).ConfigureAwait(false);
        var exempt = await ExemptionsAsync(gateway, guildId, ct).ConfigureAwait(false);
        var removalsThisHour = MostRemovalsAnHour - await RemovedThisHourAsync(guildId, now, ct).ConfigureAwait(false);

        if (removalsThisHour <= 0 && settings.RemoveAfterMinutes is not null && settings.Mode == DiscordGateModes.On)
            problem ??= $"The join gate stopped removing people: {MostRemovalsAnHour} were removed in the last hour.";

        int passed = 0, inDiscord = 0, warned = 0, removed = 0, left = 0;

        // Somebody done would not get in either, so time stops for everybody while the bot cannot
        // give the role.
        var roleBlocked = await RoleBlockedAsync(settings, now, ct).ConfigureAwait(false);

        if (roleBlocked && settings.Mode == DiscordGateModes.On)
            problem ??= _state.RoleProblem ?? "The bot cannot change the join gate's roles.";

        foreach (var entry in entries)
        {
            members.TryGetValue(entry.DiscordUserId, out var member);

            if (member?.LeftAt is not null)
            {
                Close(entry, DiscordGateOutcomes.Left, null);
                left++;
                continue;
            }

            // A lock role that never went on says nothing about the person: try it again, spaced by
            // the hold for refused role changes, and until it is on do not count them as let in for
            // lacking it. The row's problem stays in the list meanwhile.
            if (LockRoleWaitingToGoOn(settings, entry)
                && !await PutOnLockRoleAgainAsync(gateway, settings, entry, member?.Roles ?? "[]", now, ct).ConfigureAwait(false)
                && IsPutOnProblem(entry.Problem))
            {
                problem ??= entry.Problem;
                roleBlocked = true;
            }

            if (member is not null && LetInAlready(settings, entry, member.Roles, now))
            {
                await LetInInDiscordAsync(entry, ct).ConfigureAwait(false);
                inDiscord++;
                continue;
            }

            links.TryGetValue(entry.DiscordUserId, out var link);
            var done = StepsDone(settings, entry, link);

            // The stored member list's word, or the join's when the list has no row for them yet.
            var pending = member?.IsPending ?? entry.Pending;

            if (settings.Mode == DiscordGateModes.On && done && !pending && settings.HeldAt is null && _state.TryRoleChange(now))
            {
                if (await GiveRoleAsync(gateway, settings, entry, ct).ConfigureAwait(false))
                {
                    await PassedAsync(settings, entry, ct).ConfigureAwait(false);
                    passed++;
                    continue;
                }

                if (entry.ClosedAt is not null)
                {
                    left++;
                    continue;
                }

                problem ??= _state.RoleProblem;
                roleBlocked = true;
            }

            // Removal set to Never: no clock at all.
            if (settings.RemoveAfterMinutes is not { } removeAfter)
            {
                entry.LastCountedAt = now;
                continue;
            }

            // Somebody still waiting for Modbot's welcome is not the one holding things up.
            var welcomeDue = !entry.WatchOnly && entry.WelcomedAt is null;

            CountTime(entry, now, timeIsTheirs && !roleBlocked && !welcomeDue && (!done || pending));

            // The warning, halfway. It counts only once it reached them; anything else is tried again
            // next pass, and nobody is removed before it is delivered.
            if (entry.WarnedAt is null && DiscordGateTimes.WarningDue(entry.MinutesCounted, removeAfter))
            {
                if (entry.WatchOnly)
                {
                    entry.WarnedAt = now;
                }
                else
                {
                    // What the message promises is what the list shows: the earliest removal once
                    // this warning has gone out now.
                    var deadline = DiscordGateTimes.EarliestRemoval(entry, removeAfter, now) ?? now;

                    var warning = await WarnAsync(gateway, settings, entry.DiscordUserId, deadline, ct).ConfigureAwait(false);

                    if (warning.Delivered)
                    {
                        entry.WarnedAt = now;
                        entry.Problem = null;
                        await RecordAsync(FactType.DiscordGateWarned, entry.DiscordUserId, null, new JsonObject { ["via"] = warning.Via }, ct, cause: RuleCauses.JoinGateTimeLimit)
                            .ConfigureAwait(false);
                        warned++;
                    }
                    else
                    {
                        entry.Problem = "Could not warn them: " + (warning.Error ?? "Discord refused.");
                    }
                }
            }

            if (entry.MinutesCounted < removeAfter || entry.WarnedAt is not { } warnedAt || now - warnedAt < DiscordGateTimes.WarningWindow(removeAfter))
                continue;

            if (entry.WatchOnly)
            {
                entry.WouldRemoveAt ??= now;
                continue;
            }

            // The captcha page marks the row without the gate's lock, so it is read again here:
            // somebody who solved it since this pass read the row is not removed.
            if (settings.NeedsCaptcha && entry.CaptchaPassedAt is null && await CaptchaPassedSinceAsync(entry, ct).ConfigureAwait(false))
                continue;

            if (removalsThisHour <= 0 || !_state.TryRemoval(now))
                continue;

            removalsThisHour--;

            var lockNotOn = LockRoleWaitingToGoOn(settings, entry);

            // Read live, at the moment of removal: a member role given a second ago, staff, a bot
            // or the server's owner is never removed, whatever the stored list says.
            var removal = await gateway
                .RemoveCheckedAsync(guildId, entry.DiscordUserId, RemovedReason, live => MayRemove(live, settings.MemberRoleId, settings.LockRoleId, exempt, done, lockNotOn), ct)
                .ConfigureAwait(false);

            if (removal.Kept)
            {
                if (removal.Member is { } live && !lockNotOn && IsLetIn(settings.MemberRoleId, settings.LockRoleId, live.RoleIds))
                {
                    await LetInInDiscordAsync(entry, ct).ConfigureAwait(false);
                    inDiscord++;
                }
                else if (removal.Member is { } accepted && !exempt.Covers(accepted.UserId, accepted.RoleIds, accepted.IsBot))
                {
                    // Done with the steps and, as Discord has it now, through its rules too: the
                    // stored list was behind. They get the role on a coming pass instead.
                    entry.Pending = false;
                }
                else
                {
                    Close(entry, DiscordGateOutcomes.NotGated, null);
                }

                continue;
            }

            var outcome = removal.Outcome;

            if (outcome.Done && outcome.NothingToDo)
            {
                Close(entry, DiscordGateOutcomes.Left, null);
                left++;
            }
            else if (outcome.Done)
            {
                Close(entry, DiscordGateOutcomes.Removed, null);
                await RecordAsync(FactType.DiscordGateRemoved, entry.DiscordUserId, null, new JsonObject
                {
                    ["by"] = "gate",
                    ["minutes"] = entry.MinutesCounted,
                }, ct, cause: RuleCauses.JoinGateTimeLimit).ConfigureAwait(false);
                removed++;
            }
            else if (outcome.NotAllowed)
            {
                // Discord will refuse this one every time (they outrank the bot, or Kick Members is
                // missing): stop trying, say so once, and leave the removal slots for others.
                var why = outcome.Error ?? "Discord refused the removal.";
                Close(entry, DiscordGateOutcomes.CannotRemove, null);
                entry.Problem = why;
                await RecordAsync(FactType.DiscordGateRemoveRefused, entry.DiscordUserId, null, new JsonObject { ["error"] = why }, ct)
                    .ConfigureAwait(false);
                problem ??= "Could not remove somebody at the join gate: " + why;
            }
            else
            {
                entry.Problem = outcome.Error ?? "Discord did not answer the removal.";
                problem ??= "Could not remove somebody at the join gate: " + entry.Problem;
            }
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new JoinGatePass(passed, inDiscord, warned, removed, left, problem);
    }

    // ── Buttons ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A press on one of the gate's buttons: the member's own, or staff's on an alert.</summary>
    public async Task<DiscordReply> PressAsync(IDiscordGateway? gateway, DiscordButtonPress press, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(press);

        var id = DiscordActionButton.Plain(press.ButtonId);

        if (id is JoinGateButtons.Hold or JoinGateButtons.LiftHold or JoinGateButtons.PauseInvites
            || JoinGateButtons.LetInTarget(id) is not null)
        {
            return await StaffPressAsync(gateway, press, id, ct).ConfigureAwait(false);
        }

        if (id is not (JoinGateButtons.GetIn or JoinGateButtons.Agree or JoinGateButtons.Check))
            return DiscordReply.Say("Modbot does not know that button.");

        DiscordReply reply;

        // Settings, the member and the row are all read under the lock, so a press never acts on a
        // mode a settings save has just changed.
        using (await _state.LockAsync(ct).ConfigureAwait(false))
        {
            var settings = await SettingsAsync(ct).ConfigureAwait(false);

            if (settings.Mode != DiscordGateModes.On || settings.GuildId is null || !settings.HasRole)
                return DiscordReply.Say(GateOff);

            var member = await _db.DiscordMembers.AsNoTracking()
                .Where(m => m.GuildId == settings.GuildId && m.UserId == press.DiscordUserId)
                .Select(m => new { m.Roles, m.IsPending, m.LeftAt })
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            // A press on an old direct message, from somebody who has left since.
            if (member?.LeftAt is not null)
                return DiscordReply.Say(NotInServer);

            var entry = await OpenEntryAsync(settings.GuildId, press.DiscordUserId, ct).ConfigureAwait(false);

            // The gate's own rule for "already in": somebody the lock role never went on for, or went
            // on for a moment ago, is not in for lacking it, so they do the steps.
            if (member is not null
                && (entry is null
                    ? IsLetIn(settings.MemberRoleId, settings.LockRoleId, StoredRoles(member.Roles))
                    : LetInAlready(settings, entry, member.Roles, _clock.UtcNow)))
            {
                return DiscordReply.Say(YoureIn);
            }

            // Only somebody the gate saw join is at the gate. Anybody else -- in the server before it
            // went on, or whose member role a moderator took away -- gets in only when staff let them
            // in: Get in must never hand back a role that was taken away on purpose, and no clock
            // ever starts for somebody already in the server.
            if (entry is null)
                return DiscordReply.Say(AskStaff);

            // Somebody who found a button needs no welcome, and their time starts now.
            if (entry.WelcomedAt is null)
                entry.WelcomedAt = entry.LastCountedAt = _clock.UtcNow;

            if (id == JoinGateButtons.Agree)
                entry.AgreedAt ??= _clock.UtcNow;

            var links = await LinksAsync([press.DiscordUserId], ct).ConfigureAwait(false);
            links.TryGetValue(press.DiscordUserId, out var link);

            if (!StepsDone(settings, entry, link))
            {
                reply = await StepsReplyAsync(settings, entry, link, id == JoinGateButtons.GetIn, ct).ConfigureAwait(false);
            }
            else if (member?.IsPending ?? entry.Pending)
            {
                reply = DiscordReply.Say(RulesFirst);
            }
            else if (settings.HeldAt is not null)
            {
                reply = DiscordReply.Say(Held);
            }
            else if (gateway is null)
            {
                reply = DiscordReply.Say(CouldNotGiveRole);
            }
            else if (!_state.TryRoleChange(_clock.UtcNow))
            {
                // The same allowance the pass uses; the pass lets them in once there is room.
                reply = DiscordReply.Say(TooBusy);
            }
            else if (await GiveRoleAsync(gateway, settings, entry, ct).ConfigureAwait(false))
            {
                await PassedAsync(settings, entry, ct).ConfigureAwait(false);
                reply = DiscordReply.Say(YoureIn);
            }
            else
            {
                reply = DiscordReply.Say(entry.ClosedAt is null ? CouldNotGiveRole : NotInServer);
            }

            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return reply;
    }

    /// <summary>
    /// Hold, Lift hold and Pause invites, pressed on an alert or on a reply to one. The presser is
    /// the Modbot account that proved that Discord account, and needs Manage the join gate.
    /// </summary>
    private async Task<DiscordReply> StaffPressAsync(IDiscordGateway? gateway, DiscordButtonPress press, string id, CancellationToken ct)
    {
        var user = await StaffDiscord.AccountForAsync(_db, press.DiscordUserId, _clock.UtcNow, ct).ConfigureAwait(false);

        if (user is null)
            return DiscordReply.Say(DiscordCommandHandler.NotLinkedMessage);

        if (user.IsDisabled)
            return DiscordReply.Say("Your Modbot account is disabled.");

        if (!DiscordCommands.Allows(user.EffectivePermissions, ModbotPermissions.ManageJoinGate))
            return DiscordReply.Say("You need the \"Manage the join gate\" permission in Modbot.");

        var letIn = JoinGateButtons.LetInTarget(id);

        var outcome = id switch
        {
            JoinGateButtons.Hold => await HoldAsync(user.Id, ct).ConfigureAwait(false),
            JoinGateButtons.LiftHold => await LiftHoldAsync(user.Id, ct).ConfigureAwait(false),
            _ when letIn is not null => gateway is null
                ? JoinGateOutcome.Offline
                : await LetInAsync(gateway, letIn, user.Id, ct).ConfigureAwait(false),
            _ => gateway is null ? JoinGateOutcome.Offline : await PauseInvitesAsync(gateway, user.Id, ct).ConfigureAwait(false),
        };

        if (!outcome.Done)
            return DiscordReply.Say(outcome.Error ?? "That did not work.");

        if (letIn is not null)
            return LetInReply(letIn);

        return id switch
        {
            JoinGateButtons.Hold => await HeldReplyAsync(ct).ConfigureAwait(false),
            JoinGateButtons.LiftHold => DiscordReply.Say(HoldLifted),
            _ => DiscordReply.Say($"Invites are paused until {DiscordTime.Absolute(_clock.UtcNow + InvitePause)}."),
        };
    }

    public const string HoldLifted = "Hold lifted.";

    /// <summary>The answer to somebody let in: who, and nothing else.</summary>
    public static DiscordReply LetInReply(string discordUserId) => DiscordReply.Say($"Let in <@{discordUserId}>.");

    /// <summary>
    /// The answer to a hold, wherever it was asked from -- the button on an alert or <c>/gate hold</c>:
    /// that new joiners are held, with the button that lifts it. No confirmation comes first (Discord
    /// commands design 3.3, decision 12).
    /// </summary>
    public async Task<DiscordReply> HeldReplyAsync(CancellationToken ct)
    {
        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        var guild = settings.GuildId ?? string.Empty;

        return new DiscordReply(
            "New joiners are held.",
            [],
            Actions: [new DiscordActionButton(JoinGateButtons.LiftHoldLabel, DiscordActionButton.Marked(JoinGateButtons.LiftHold, guild))]);
    }

    // ── Staff actions (IJoinGateActions goes through these) ──────────────────────────────────

    public async Task<JoinGateOutcome> LetInAsync(IDiscordGateway gateway, string discordUserId, Guid by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        using (await _state.LockAsync(ct).ConfigureAwait(false))
        {
            var settings = await SettingsAsync(ct).ConfigureAwait(false);
            if (settings.Mode != DiscordGateModes.On || settings.GuildId is null || !settings.HasRole)
                return JoinGateOutcome.Failed("The join gate is not on.");

            var entry = await OpenEntryAsync(settings.GuildId, discordUserId, ct).ConfigureAwait(false);
            if (entry is null)
                return JoinGateOutcome.NotAtTheGate;

            if (!await GiveRoleAsync(gateway, settings, entry, ct).ConfigureAwait(false))
            {
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                return entry.ClosedAt is not null
                    ? JoinGateOutcome.Failed("That person is not in the server.")
                    : JoinGateOutcome.Failed(_state.RoleProblem ?? "Discord refused the role.");
            }

            Close(entry, DiscordGateOutcomes.LetIn, by);
            await RecordAsync(FactType.DiscordGateLetIn, entry.DiscordUserId, by, new JsonObject { ["by"] = "person" }, ct).ConfigureAwait(false);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return JoinGateOutcome.Ok;
    }

    public async Task<JoinGateOutcome> RemoveAsync(IDiscordGateway gateway, string discordUserId, Guid by, string byName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        using (await _state.LockAsync(ct).ConfigureAwait(false))
        {
            var settings = await SettingsAsync(ct).ConfigureAwait(false);
            if (settings.Mode != DiscordGateModes.On || settings.GuildId is null)
                return JoinGateOutcome.Failed("The join gate is not on.");

            var entry = await OpenEntryAsync(settings.GuildId, discordUserId, ct).ConfigureAwait(false);
            if (entry is null)
                return JoinGateOutcome.NotAtTheGate;

            var reason = $"Modbot: removed at the join gate by {byName}";
            var exempt = await ExemptionsAsync(gateway, settings.GuildId, ct).ConfigureAwait(false);

            // The same live check as the pass: somebody who got the member role a moment ago, staff,
            // a bot or the owner is not removed from here either.
            var removal = await gateway
                .RemoveCheckedAsync(settings.GuildId, discordUserId, reason.Length <= 512 ? reason : reason[..511] + "…",
                    live => MayRemove(live, settings.MemberRoleId, settings.LockRoleId, exempt), ct)
                .ConfigureAwait(false);

            if (removal.Kept)
            {
                if (removal.Member is { } live && IsLetIn(settings.MemberRoleId, settings.LockRoleId, live.RoleIds))
                    await LetInInDiscordAsync(entry, ct).ConfigureAwait(false);
                else
                    Close(entry, DiscordGateOutcomes.NotGated, null);

                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                return JoinGateOutcome.NotAtTheGate;
            }

            var outcome = removal.Outcome;

            if (!outcome.Done)
                return JoinGateOutcome.Failed(outcome.Error ?? "Discord refused the removal.");

            Close(entry, outcome.NothingToDo ? DiscordGateOutcomes.Left : DiscordGateOutcomes.Removed, outcome.NothingToDo ? null : by);

            if (!outcome.NothingToDo)
            {
                await RecordAsync(FactType.DiscordGateRemoved, entry.DiscordUserId, by, new JsonObject
                {
                    ["by"] = "person",
                    ["minutes"] = entry.MinutesCounted,
                }, ct).ConfigureAwait(false);
            }

            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return JoinGateOutcome.Ok;
    }

    /// <summary>A moderator holds new joiners. Waits for a running pass, so it lands between two.</summary>
    public async Task<JoinGateOutcome> HoldAsync(Guid by, CancellationToken ct)
    {
        using (await _state.LockAsync(ct).ConfigureAwait(false))
            return await HoldWithinPassAsync(by, ct).ConfigureAwait(false);
    }

    /// <param name="by">The Modbot account, or null when a join spike held them.</param>
    private async Task<JoinGateOutcome> HoldWithinPassAsync(Guid? by, CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

        if (settings.DiscordGateMode != DiscordGateModes.On)
            return JoinGateOutcome.Failed("The join gate is not on.");

        if (settings.DiscordGateHeldAt is not null)
            return JoinGateOutcome.Ok;

        settings.DiscordGateHeldAt = _clock.UtcNow;
        await RecordAsync(FactType.DiscordGateHeld, settings.DiscordGuildId ?? string.Empty, by, new JsonObject
        {
            ["by"] = by is null ? "spike" : "person",
        }, ct, onServer: true).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return JoinGateOutcome.Ok;
    }

    public async Task<JoinGateOutcome> LiftHoldAsync(Guid by, CancellationToken ct)
    {
        using (await _state.LockAsync(ct).ConfigureAwait(false))
        {
            var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

            if (settings.DiscordGateHeldAt is null)
                return JoinGateOutcome.Ok;

            settings.DiscordGateHeldAt = null;
            await RecordAsync(FactType.DiscordGateHoldLifted, settings.DiscordGuildId ?? string.Empty, by, new JsonObject(), ct, onServer: true)
                .ConfigureAwait(false);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        _state.Wake();
        return JoinGateOutcome.Ok;
    }

    /// <param name="by">The Modbot account, or null when a join spike paused them.</param>
    public async Task<JoinGateOutcome> PauseInvitesAsync(IDiscordGateway gateway, Guid? by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        var settings = await SettingsAsync(ct).ConfigureAwait(false);

        if (settings.Mode != DiscordGateModes.On || settings.GuildId is null)
            return JoinGateOutcome.Failed("The join gate is not on.");

        if (!settings.PauseInvites)
            return JoinGateOutcome.Failed("Pausing invites is not allowed in the join gate's settings.");

        var until = _clock.UtcNow + InvitePause;
        var outcome = await gateway.PauseInvitesAsync(settings.GuildId, until, ct).ConfigureAwait(false);

        if (!outcome.Sent)
            return JoinGateOutcome.Failed(outcome.Error ?? "Discord refused.");

        await RecordAsync(FactType.DiscordGateInvitesPaused, settings.GuildId, by, new JsonObject
        {
            ["until"] = until.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["by"] = by is null ? "spike" : "person",
        }, ct, onServer: true).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return JoinGateOutcome.Ok;
    }

    // ── The pieces ───────────────────────────────────────────────────────────────────────────

    /// <summary>The settings a pass needs, read once.</summary>
    private sealed record GateSettings(
        string? GuildId,
        string Mode,
        string? MemberRoleId,
        string? LockRoleId,
        bool PutsOnLockRole,
        string? ChannelId,
        string? Message,
        string? MessageId,
        string? MessageChannelId,
        string? MessagePosted,
        bool NeedsLink,
        bool NeedsEighteenPlus,
        bool NeedsCaptcha,
        bool CaptchaReady,
        int? RemoveAfterMinutes,
        bool HoldOnSpike,
        bool PauseInvites,
        DateTimeOffset? HeldAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? SpikeSeenAt,
        bool LinkingReady,
        string? PublicAddress)
    {
        /// <summary>The gate has a role to work with: one to give, one to take away, or both.</summary>
        public bool HasRole => MemberRoleId is not null || LockRoleId is not null;
    }

    private async Task<GateSettings> SettingsAsync(CancellationToken ct)
    {
        var s = await _db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == 1, ct)
            .ConfigureAwait(false);

        if (s is null)
        {
            return new GateSettings(
                null, DiscordGateModes.Off, null, null, false, null, null, null, null, null, false, false, false, false, null, false, false, null, null, null, false, null);
        }

        return new GateSettings(
            Blank(s.DiscordGuildId),
            DiscordGateModes.IsKnown(s.DiscordGateMode) ? s.DiscordGateMode : DiscordGateModes.Off,
            Blank(s.DiscordGateMemberRoleId),
            Blank(s.DiscordGateLockRoleId),
            s.DiscordGatePutsOnLockRole,
            Blank(s.DiscordGateChannelId),
            s.DiscordGateMessage,
            Blank(s.DiscordGateMessageId),
            Blank(s.DiscordGateMessageChannelId),
            s.DiscordGateMessagePosted,
            s.DiscordGateNeedsLink,
            s.DiscordGateNeedsLink && s.DiscordGateNeedsEighteenPlus,
            s.DiscordGateNeedsCaptcha,
            !string.IsNullOrWhiteSpace(s.DiscordGateTurnstileSiteKey)
                && s.DiscordGateTurnstileSecretEncrypted is not null
                && !string.IsNullOrWhiteSpace(s.PublicAddress),
            s.DiscordGateRemoveAfterMinutes,
            s.DiscordGateHoldOnSpike,
            s.DiscordGatePauseInvites,
            s.DiscordGateHeldAt,
            s.DiscordGateStartedAt,
            s.DiscordGateSpikeSeenAt,
            !string.IsNullOrWhiteSpace(s.DiscordOAuthClientId)
                && s.DiscordOAuthClientSecretEncrypted is not null
                && DiscordInvite.LinkPageFor(s.PublicAddress) is not null,
            s.PublicAddress);
    }

    private Task<DiscordGateEntry?> OpenEntryAsync(string guildId, string userId, CancellationToken ct)
        => _db.DiscordGateEntries
            .FirstOrDefaultAsync(e => e.GuildId == guildId && e.DiscordUserId == userId && e.ClosedAt == null, ct);

    /// <summary>
    /// A new row for somebody at the gate. Somebody who got in through the gate before, and comes
    /// back, has already agreed; the captcha they solve again.
    /// </summary>
    private async Task<DiscordGateEntry> StartAsync(GateSettings settings, string userId, string username, DateTimeOffset joinedAt, CancellationToken ct)
    {
        var agreedBefore = await _db.DiscordGateEntries.AsNoTracking()
            .Where(e => e.GuildId == settings.GuildId && e.DiscordUserId == userId
                        && (e.Outcome == DiscordGateOutcomes.Passed || e.Outcome == DiscordGateOutcomes.LetIn || e.Outcome == DiscordGateOutcomes.LetInInDiscord))
            .AnyAsync(ct)
            .ConfigureAwait(false);

        var now = _clock.UtcNow;
        var entry = new DiscordGateEntry
        {
            GuildId = settings.GuildId!,
            DiscordUserId = userId,
            DiscordUsername = username,
            JoinedAt = joinedAt,
            WatchOnly = settings.Mode == DiscordGateModes.Watch,
            AgreedAt = agreedBefore ? now : null,
            LastCountedAt = now,
        };

        _db.DiscordGateEntries.Add(entry);
        return entry;
    }

    private void Close(DiscordGateEntry entry, string outcome, Guid? by)
    {
        entry.ClosedAt = _clock.UtcNow;
        entry.Outcome = outcome;
        entry.ClosedByUserId = by;
        entry.Problem = null;
        _state.ForgetLockRole(entry.Id);
    }

    /// <summary>
    /// Adds the whole minutes since the last pass, at most <see cref="MostMinutesAPass"/>, when time
    /// counts; when it does not, the clock starts again from now.
    /// </summary>
    public static void CountTime(DiscordGateEntry entry, DateTimeOffset now, bool counts)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!counts || entry.LastCountedAt is not { } last || now <= last)
        {
            entry.LastCountedAt = now;
            return;
        }

        var whole = (int)Math.Floor((now - last).TotalMinutes);

        // Less than a minute: keep the start, so passes woken every few seconds still add up.
        if (whole <= 0)
            return;

        entry.MinutesCounted += Math.Min(MostMinutesAPass, whole);
        entry.LastCountedAt = whole > MostMinutesAPass ? now : last.AddMinutes(whole);
    }

    /// <summary>Whether Modbot itself is in a state where time may count against the people waiting.</summary>
    private async Task<bool> ModbotIsWorkingAsync(GateSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        // Nobody can solve a captcha that cannot be checked.
        if (settings.NeedsCaptcha && (!settings.CaptchaReady || _captcha.IsFailing(now)))
            return false;

        if (!settings.NeedsLink)
            return true;

        if (!settings.LinkingReady)
            return false;

        var since = now - TimeSpan.FromHours(1);
        return !await _db.Events.AsNoTracking()
            .AnyAsync(e => e.Type == FactType.RateLimitColdStop && e.OccurredAt > since, ct)
            .ConfigureAwait(false);
    }

    /// <summary>How long a refused role change keeps time from counting when nobody tries again.</summary>
    public static readonly TimeSpan RoleRefusalHolds = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether the bot cannot give the member role or take the lock role away: it was refused within
    /// <see cref="RoleRefusalHolds"/>, or the bot's stored role list says it cannot assign one of them.
    /// A refusal nobody tried again since ages out, so fixing the role in Discord is found out without
    /// anybody having to finish first.
    /// </summary>
    private async Task<bool> RoleBlockedAsync(GateSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var guildId = settings.GuildId;
        var roleIds = new[] { settings.MemberRoleId, settings.LockRoleId }.OfType<string>().ToList();

        var cannotAssign = await _db.DiscordRoles.AsNoTracking()
            .AnyAsync(r => r.GuildId == guildId && roleIds.Contains(r.RoleId) && r.RemovedAt == null && !r.BotCanAssign, ct)
            .ConfigureAwait(false);

        if (cannotAssign)
            return true;

        if (_state.RoleProblemAt is { } at && now - at < RoleRefusalHolds)
            return true;

        _state.ClearRoleProblem();
        return false;
    }

    private Task<int> RemovedThisHourAsync(string guildId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - TimeSpan.FromHours(1);
        return _db.DiscordGateEntries.AsNoTracking()
            .CountAsync(e => e.GuildId == guildId && e.Outcome == DiscordGateOutcomes.Removed && e.ClosedAt > since, ct);
    }

    /// <summary>Each person's active link, and whether its VRChat account is 18+ verified.</summary>
    private async Task<Dictionary<string, (bool Linked, bool EighteenPlus)>> LinksAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var rows = await _db.DiscordAccountLinks.AsNoTracking()
            .Where(l => l.UnlinkedAt == null && ids.Contains(l.DiscordUserId))
            .Select(l => new
            {
                l.DiscordUserId,
                EighteenPlus = _db.VRChatUsers.Any(u => u.UserId == l.VRChatUserId && u.Is18PlusVerified),
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .GroupBy(r => r.DiscordUserId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (true, g.Any(r => r.EighteenPlus)), StringComparer.Ordinal);
    }

    private static bool StepsDone(GateSettings settings, DiscordGateEntry entry, (bool Linked, bool EighteenPlus) link)
        => entry.AgreedAt is not null
           && (!settings.NeedsLink || link.Linked)
           && (!settings.NeedsEighteenPlus || link.EighteenPlus)
           && (!settings.NeedsCaptcha || entry.CaptchaPassedAt is not null);

    private Task<bool> CaptchaPassedSinceAsync(DiscordGateEntry entry, CancellationToken ct)
        => _db.DiscordGateEntries.AsNoTracking()
            .AnyAsync(e => e.Id == entry.Id && e.CaptchaPassedAt != null, ct);

    private static JsonArray Steps(GateSettings settings)
    {
        var steps = new JsonArray { "agree" };
        if (settings.NeedsLink)
            steps.Add("link");
        if (settings.NeedsEighteenPlus)
            steps.Add("18+");
        if (settings.NeedsCaptcha)
            steps.Add("captcha");
        return steps;
    }

    /// <summary>A stored member's role ids, from the JSON list they are kept as.</summary>
    private static IReadOnlyList<string> StoredRoles(string roles)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string[]>(roles) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Lets somebody in: gives the member role and takes the lock role away, whichever are set. False
    /// when it did not go through: the row's problem says why, and when the person is not in the
    /// server any more the row is closed as left. Both changes are tried again whole on the next try.
    /// </summary>
    private async Task<bool> GiveRoleAsync(IDiscordGateway gateway, GateSettings settings, DiscordGateEntry entry, CancellationToken ct)
    {
        if (settings.MemberRoleId is { } give
            && !await ChangeRoleAsync(gateway, settings, entry, give, add: true, "member", ct).ConfigureAwait(false))
        {
            return false;
        }

        if (settings.LockRoleId is { } take
            && !await ChangeRoleAsync(gateway, settings, entry, take, add: false, "lock", ct).ConfigureAwait(false))
        {
            return false;
        }

        _state.ClearRoleProblem();
        return true;
    }

    private async Task<bool> ChangeRoleAsync(
        IDiscordGateway gateway, GateSettings settings, DiscordGateEntry entry, string roleId, bool add, string kind, CancellationToken ct)
    {
        var outcome = await gateway
            .ChangeRoleAsync(settings.GuildId!, entry.DiscordUserId, roleId, add, PassedReason, ct)
            .ConfigureAwait(false);

        if (outcome.Done)
            return true;

        if (outcome.NotInServer)
        {
            Close(entry, DiscordGateOutcomes.Left, null);
            return false;
        }

        var why = outcome.RoleGone
            ? $"The join gate's {kind} role does not exist any more."
            : $"Could not {(add ? "give" : "take away")} the join gate's {kind} role: " + (outcome.Error ?? "Discord refused.");

        _state.RoleRefused(why, _clock.UtcNow);
        entry.Problem = why;
        return false;
    }

    /// <summary>
    /// Whether this row is waiting for the lock role to go on: the server asked Modbot to put it on,
    /// there is no member role to look for instead, and it has not gone on yet. While it is, not
    /// having the lock role says nothing about the person (it never went on), so they are not counted
    /// as let in for lacking it.
    /// </summary>
    private bool LockRoleWaitingToGoOn(GateSettings settings, DiscordGateEntry entry)
        => settings is { Mode: DiscordGateModes.On, PutsOnLockRole: true, LockRoleId: not null, MemberRoleId: null }
           && !entry.WatchOnly
           && _state.LockRoleOnSince(entry.Id) is null;

    /// <summary>
    /// Puts the lock role on a new member. True when it is on (or the person is gone). When not, the
    /// row's problem says why and, but for the per-minute cap, the pass tries again after
    /// <see cref="RoleRefusalHolds"/>; a Discord refusal also stops time counting against everybody,
    /// as a refused member role does, because nobody can be held to a gate that never closed on them.
    /// </summary>
    private async Task<bool> PutOnLockRoleAsync(IDiscordGateway gateway, GateSettings settings, DiscordGateEntry entry, CancellationToken ct)
    {
        var now = _clock.UtcNow;

        if (!_state.TryRoleChange(now))
        {
            entry.Problem = PutOnProblem + ": too many role changes this minute.";
            return false;
        }

        var outcome = await gateway
            .ChangeRoleAsync(settings.GuildId!, entry.DiscordUserId, settings.LockRoleId!, add: true, LockedReason, ct)
            .ConfigureAwait(false);

        if (outcome.Done || outcome.NotInServer)
        {
            _state.LockRoleWentOn(entry.Id, now);

            if (IsPutOnProblem(entry.Problem))
                entry.Problem = null;

            return true;
        }

        var why = outcome.RoleGone
            ? PutOnProblem + ": it does not exist any more."
            : PutOnProblem + ": " + (outcome.Error ?? "Discord refused.");

        entry.Problem = why;
        _state.LockRoleRefused(entry.Id, now);
        _state.RoleRefused(why, now);
        return false;
    }

    /// <summary>How a problem putting the lock role on starts, so the row's problem can be told from others.</summary>
    private const string PutOnProblem = "Could not put on the join gate's lock role";

    private static bool IsPutOnProblem(string? problem)
        => problem is not null && problem.StartsWith(PutOnProblem, StringComparison.Ordinal);

    /// <summary>
    /// A pass finds a row whose lock role has not gone on. When the member list shows it on them, it
    /// is; otherwise it is put on again, but no sooner than <see cref="RoleRefusalHolds"/> after
    /// Discord refused it. True when the lock role is on now.
    /// </summary>
    private async Task<bool> PutOnLockRoleAgainAsync(
        IDiscordGateway gateway, GateSettings settings, DiscordGateEntry entry, string storedRoles, DateTimeOffset now, CancellationToken ct)
    {
        if (StoredRoles(storedRoles).Contains(settings.LockRoleId!, StringComparer.Ordinal))
        {
            _state.LockRoleWentOn(entry.Id, now);

            if (IsPutOnProblem(entry.Problem))
                entry.Problem = null;

            return true;
        }

        if (_state.LockRoleRefusedAt(entry.Id) is { } refused && now - refused < RoleRefusalHolds)
            return false;

        return await PutOnLockRoleAsync(gateway, settings, entry, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The DM a new member gets, or, when it could not be sent for any reason, one mention in the
    /// gate channel. Neither is tried again. True when Discord said Modbot is sending too fast.
    /// </summary>
    private async Task<bool> WelcomeAsync(IDiscordGateway gateway, GateSettings settings, string userId, CancellationToken ct)
    {
        var server = await ServerNameAsync(settings.GuildId, ct).ConfigureAwait(false);
        var getIn = new[] { new DiscordActionButton(JoinGateButtons.GetInLabel, DiscordActionButton.Marked(JoinGateButtons.GetIn, settings.GuildId!)) };

        var dm = await gateway.SendWelcomeDirectMessageAsync(userId, WelcomeText(server), getIn, ct).ConfigureAwait(false);

        if (dm.Sent || settings.ChannelId is not { } channel)
            return dm.RateLimited;

        var mention = await gateway.SendWelcomeMentionAsync(channel, userId, "welcome.", getIn, ct).ConfigureAwait(false);
        return dm.RateLimited || mention.RateLimited;
    }

    /// <summary>The warning halfway to removal. Returns how it went: <c>dm</c>, <c>channel</c> or <c>none</c>.</summary>
    private sealed record Warning(bool Delivered, string Via, string? Error);

    /// <summary>
    /// Sends the warning: a direct message, or, when their DMs are closed, a mention in the gate
    /// channel. Delivered only when one of them was actually sent.
    /// </summary>
    private async Task<Warning> WarnAsync(IDiscordGateway gateway, GateSettings settings, string userId, DateTimeOffset deadline, CancellationToken ct)
    {
        var server = await ServerNameAsync(settings.GuildId, ct).ConfigureAwait(false);
        var getIn = new[] { new DiscordActionButton(JoinGateButtons.GetInLabel, DiscordActionButton.Marked(JoinGateButtons.GetIn, settings.GuildId!)) };
        var text = WarningText(server, deadline);

        var dm = await gateway.SendDirectMessageAsync(userId, text, null, getIn, ct).ConfigureAwait(false);
        if (dm.Sent)
            return new Warning(true, LinkPromptVia.DirectMessage, null);

        if (!dm.DirectMessagesClosed)
            return new Warning(false, LinkPromptVia.None, dm.Error);

        if (settings.ChannelId is not { } channel)
            return new Warning(false, LinkPromptVia.None, "Their DMs are closed and no gate channel is set.");

        var mention = await gateway.MentionAsync(channel, userId, text, null, getIn, ct).ConfigureAwait(false);
        return mention.Sent
            ? new Warning(true, LinkPromptVia.BackupChannel, null)
            : new Warning(false, LinkPromptVia.None, "Their DMs are closed and the gate channel refused the mention: " + mention.Error);
    }

    /// <summary>The server's owner, Modbot staff accounts' Discord ids, and roles that moderate: none of them is ever gated.</summary>
    public sealed record Exemptions(string? OwnerId, IReadOnlySet<string> StaffIds, IReadOnlySet<string> StaffRoleIds)
    {
        public bool Covers(string userId, IEnumerable<string> roleIds, bool isBot)
            => isBot
               || string.Equals(userId, OwnerId, StringComparison.Ordinal)
               || StaffIds.Contains(userId)
               || roleIds.Any(StaffRoleIds.Contains);
    }

    /// <summary>
    /// Roles that hold any of these are staff: Administrator, Kick Members, Ban Members, Manage
    /// Server, Manage Roles, Timeout Members.
    /// </summary>
    public const long StaffPermissions = (1L << 3) | (1L << 1) | (1L << 2) | (1L << 5) | (1L << 28) | (1L << 40);

    private async Task<Exemptions> ExemptionsAsync(IDiscordGateway? gateway, string guildId, CancellationToken ct)
    {
        var staff = await _db.Users.AsNoTracking()
            .Where(u => u.DeletedAt == null && u.DiscordUserId != null && u.DiscordUserId != "")
            .Select(u => u.DiscordUserId!)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var roles = await _db.DiscordRoles.AsNoTracking()
            .Where(r => r.GuildId == guildId && r.RemovedAt == null && r.Permissions != null && (r.Permissions.Value & StaffPermissions) != 0)
            .Select(r => r.RoleId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return new Exemptions(
            gateway?.GuildOwnerId(guildId),
            staff.Select(s => s.Trim()).ToHashSet(StringComparer.Ordinal),
            roles.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Whether somebody, as Discord has them now, may be removed at the gate. Not when they are let in
    /// (see <see cref="IsLetIn"/>), are exempt, or have done every step and, live, accepted the
    /// server's rules: then the only thing between them and the role was a stored list running behind.
    /// Somebody who still holds the lock role is not let in, so they count as people who never passed.
    /// </summary>
    /// <param name="stepsDone">They have done every step the gate asks for (a moderator's Remove passes false).</param>
    /// <param name="lockRoleNotOn">The lock role Modbot was to put on never went on, so lacking it is not being let in.</param>
    public static bool MayRemove(
        DiscordMemberSnapshot live, string? memberRoleId, string? lockRoleId, Exemptions exempt, bool stepsDone = false, bool lockRoleNotOn = false)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(exempt);

        return !(IsLetIn(memberRoleId, lockRoleId, live.RoleIds) && !lockRoleNotOn)
               && !exempt.Covers(live.UserId, live.RoleIds, live.IsBot)
               && !(stepsDone && !live.IsPending);
    }

    /// <summary>
    /// Whether somebody holding these roles is let in as Discord has them: with the member role when
    /// one is set, otherwise without the lock role.
    /// </summary>
    public static bool IsLetIn(string? memberRoleId, string? lockRoleId, IReadOnlyCollection<string> roleIds)
    {
        ArgumentNullException.ThrowIfNull(roleIds);

        if (memberRoleId is not null)
            return roleIds.Contains(memberRoleId, StringComparer.Ordinal);

        return lockRoleId is not null && !roleIds.Contains(lockRoleId, StringComparer.Ordinal);
    }

    /// <summary>
    /// <see cref="IsLetIn"/> for a member as the stored list has them, counted from this time (the
    /// join, or when the lock role last went on). With no member role to look for, having no lock
    /// role counts only once <see cref="LockRoleSettle"/> has passed since. This is the one rule for
    /// "already in", for the gate's own pass and for the welcome that waits for it.
    /// </summary>
    public static bool LetInAlready(
        string? memberRoleId, string? lockRoleId, IReadOnlyCollection<string> roleIds, DateTimeOffset since, DateTimeOffset now)
        => IsLetIn(memberRoleId, lockRoleId, roleIds)
           && (memberRoleId is not null || now - since >= LockRoleSettle);

    /// <summary>
    /// <see cref="LetInAlready(string?, string?, IReadOnlyCollection{string}, DateTimeOffset, DateTimeOffset)"/>
    /// for a gate row. Where the server has Modbot put the lock role on, a row it has not gone on for
    /// is never let in for lacking it, and one it went on for only counts from then.
    /// </summary>
    private bool LetInAlready(GateSettings settings, DiscordGateEntry entry, string storedRoles, DateTimeOffset now)
    {
        // Only lock-only rows wait for the lock role, and for them missing is all "let in" would mean.
        if (LockRoleWaitingToGoOn(settings, entry))
            return false;

        var since = entry.JoinedAt;
        if (settings is { PutsOnLockRole: true } && _state.LockRoleOnSince(entry.Id) is { } on && on > since)
            since = on;

        return LetInAlready(settings.MemberRoleId, settings.LockRoleId, StoredRoles(storedRoles), since, now);
    }

    private async Task LetInInDiscordAsync(DiscordGateEntry entry, CancellationToken ct)
    {
        Close(entry, DiscordGateOutcomes.LetInInDiscord, null);
        await RecordAsync(FactType.DiscordGateLetIn, entry.DiscordUserId, null, new JsonObject
        {
            ["by"] = "discord",
            ["watchOnly"] = entry.WatchOnly,
        }, ct, cause: RuleCauses.JoinGateFeature).ConfigureAwait(false);
    }

    private async Task PassedAsync(GateSettings settings, DiscordGateEntry entry, CancellationToken ct)
    {
        Close(entry, DiscordGateOutcomes.Passed, null);
        await RecordAsync(FactType.DiscordGatePassed, entry.DiscordUserId, null, new JsonObject
        {
            ["roleId"] = settings.MemberRoleId,
            ["lockRoleId"] = settings.LockRoleId,
            ["steps"] = Steps(settings),
        }, ct, cause: RuleCauses.JoinGateStepsDone).ConfigureAwait(false);
    }

    public static string WelcomeText(string? serverName)
        => string.IsNullOrWhiteSpace(serverName)
            ? "Welcome!"
            : $"Welcome to **{CardText.Fit(CardText.EscapeName(serverName), CardText.MaxNameLength)}**!";

    public static string WarningText(string? serverName, DateTimeOffset deadline)
    {
        var server = string.IsNullOrWhiteSpace(serverName)
            ? "the server"
            : $"**{CardText.Fit(CardText.EscapeName(serverName), CardText.MaxNameLength)}**";

        return $"You have not finished getting in to {server}. Get in by {DiscordTime.Absolute(deadline)}, or you will be removed.";
    }

    private async Task<string?> ServerNameAsync(string? guildId, CancellationToken ct)
        => guildId is null
            ? null
            : await _db.DiscordServers.AsNoTracking()
                .Where(s => s.GuildId == guildId)
                .Select(s => s.Name)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

    /// <summary>The private answer to Get in: each step, done or not, with a button for what is left.</summary>
    private async Task<DiscordReply> StepsReplyAsync(GateSettings settings, DiscordGateEntry entry, (bool Linked, bool EighteenPlus) link, bool getIn, CancellationToken ct)
    {
        var server = await ServerNameAsync(settings.GuildId, ct).ConfigureAwait(false);
        var guild = settings.GuildId!;

        var fields = new List<DiscordEmbedField>
        {
            new("Rules", entry.AgreedAt is null ? "Not yet" : "Agreed", Inline: true),
        };

        if (settings.NeedsLink)
            fields.Add(new("VRChat account", link.Linked ? "Linked" : "Not linked", Inline: true));

        if (settings.NeedsEighteenPlus)
            fields.Add(new("18+", link.EighteenPlus ? "Verified on VRChat" : "Not verified on VRChat", Inline: true));

        if (settings.NeedsCaptcha)
            fields.Add(new("Captcha", entry.CaptchaPassedAt is null ? "Not done" : "Done", Inline: true));

        var actions = new List<DiscordActionButton>();
        if (entry.AgreedAt is null)
            actions.Add(new DiscordActionButton("I agree", DiscordActionButton.Marked(JoinGateButtons.Agree, guild)));
        actions.Add(new DiscordActionButton("Check", DiscordActionButton.Marked(JoinGateButtons.Check, guild)));

        var links = new List<DiscordLinkButton>();
        if (settings.NeedsLink && !link.Linked && DiscordInvite.LinkPageFor(settings.PublicAddress) is { } page)
            links.Add(new DiscordLinkButton(LinkPrompt.ButtonLabel, page));

        if (settings.NeedsCaptcha && settings.CaptchaReady && entry.CaptchaPassedAt is null
            && await CaptchaLinkAsync(settings, entry, getIn, ct).ConfigureAwait(false) is { } captchaPage)
        {
            links.Add(new DiscordLinkButton(CaptchaButtonLabel, captchaPage));
        }

        var embed = new DiscordEmbedContent(
            string.IsNullOrWhiteSpace(server) ? "Getting in" : CardText.Plain($"Getting in to {server}", 256),
            // The way in for anybody who cannot solve the captcha.
            settings.NeedsCaptcha && entry.CaptchaPassedAt is null ? AskStaff : null,
            CardColour.Violet,
            fields,
            null,
            null,
            null);

        return new DiscordReply(null, [embed], links, Actions: actions);
    }

    /// <summary>
    /// The captcha page with this person's own ticket, for the private reply only. Get in makes a
    /// new ticket, which ends the one before. I agree and Check show the one already sent while it
    /// still works, so they use up none of the hour's tickets and end nobody's open page. Get in
    /// with the hour's tickets used up shows it too. Null when no ticket can be had.
    /// </summary>
    private async Task<string?> CaptchaLinkAsync(GateSettings settings, DiscordGateEntry entry, bool getIn, CancellationToken ct)
    {
        if (!getIn && await StillWorkingAsync().ConfigureAwait(false) is { } sent)
            return CaptchaTickets.PageFor(settings.PublicAddress, sent);

        if (await _tickets.IssueAsync(entry.Id, ct).ConfigureAwait(false) is not { } ticket)
        {
            return await StillWorkingAsync().ConfigureAwait(false) is { } last
                ? CaptchaTickets.PageFor(settings.PublicAddress, last)
                : null;
        }

        _state.KeepCaptchaTicket(entry.Id, ticket, _clock.UtcNow);
        return CaptchaTickets.PageFor(settings.PublicAddress, ticket);

        // The ticket already sent for this person, while it still works.
        async Task<string?> StillWorkingAsync()
            => _state.SentCaptchaTicket(entry.Id) is { } kept
               && (await _tickets.ReadAsync(kept, ct).ConfigureAwait(false)).State == CaptchaTicketState.Open
                ? kept
                : null;
    }

    /// <summary>
    /// Keeps the one gate message in the gate channel while the gate is on, and takes it down when
    /// it is not. Rewritten when its words change, and looked at once an hour so a deleted one is
    /// put back.
    /// </summary>
    private async Task<string?> KeepMessageAsync(IDiscordGateway gateway, GateSettings settings, CancellationToken ct)
    {
        var row = await _db.Settings.FirstAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        var now = _clock.UtcNow;

        var wanted = settings.Mode == DiscordGateModes.On && settings.ChannelId is not null && settings.HasRole;

        // Gone from the old channel, or no longer wanted at all.
        if (settings.MessageId is { } oldId && settings.MessageChannelId is { } oldChannel
            && (!wanted || oldChannel != settings.ChannelId))
        {
            await gateway.DeleteMessageAsync(oldChannel, oldId, "Modbot: join gate message moved or turned off", ct).ConfigureAwait(false);
            row.DiscordGateMessageId = null;
            row.DiscordGateMessageChannelId = null;
            row.DiscordGateMessagePosted = null;
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            settings = settings with { MessageId = null, MessageChannelId = null, MessagePosted = null };
        }

        if (!wanted)
            return null;

        var server = await ServerNameAsync(settings.GuildId, ct).ConfigureAwait(false);
        var text = MessageText(settings.Message, server);
        var getIn = new[] { new DiscordActionButton(JoinGateButtons.GetInLabel, DiscordActionButton.Marked(JoinGateButtons.GetIn, settings.GuildId!)) };

        if (settings.MessageId is { } id)
        {
            var due = settings.MessagePosted != text || _state.MessageCheckedAt is not { } checkedAt || now - checkedAt >= TimeSpan.FromHours(1);
            if (!due)
                return null;

            var edit = await gateway.EditWithActionsAsync(settings.ChannelId!, id, text, [], null, getIn, ct).ConfigureAwait(false);

            if (edit.Sent)
            {
                _state.MessageCheckedAt = now;
                row.DiscordGateMessagePosted = text;
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                return null;
            }

            if (!edit.Permanent)
                return "Could not update the join gate message: " + edit.Error;

            // Deleted, or the bot may not touch it: post a new one.
            row.DiscordGateMessageId = null;
        }

        var post = await gateway.PostWithActionsAsync(settings.ChannelId!, text, [], null, getIn, ct).ConfigureAwait(false);

        if (!post.Sent)
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return "Could not post the join gate message: " + post.Error;
        }

        _state.MessageCheckedAt = now;
        row.DiscordGateMessageId = post.MessageId;
        row.DiscordGateMessageChannelId = settings.ChannelId;
        row.DiscordGateMessagePosted = text;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// The gate message's words: the operator's own, or the server's name when they wrote none,
    /// because Discord does not send a message that is only a button.
    /// </summary>
    public static string MessageText(string? message, string? serverName)
    {
        if (!string.IsNullOrWhiteSpace(message))
            return message.Trim();

        return string.IsNullOrWhiteSpace(serverName)
            ? "Welcome!"
            : $"**{CardText.Fit(CardText.EscapeName(serverName), CardText.MaxNameLength)}**";
    }

    /// <summary>
    /// A new "People joining Discord" alert: held by itself when the operator asked for that, and
    /// invites paused too when that is allowed. Each alert is looked at once.
    /// </summary>
    private async Task<string?> SpikeAsync(IDiscordGateway gateway, GateSettings settings, CancellationToken ct)
    {
        var seen = settings.SpikeSeenAt ?? settings.StartedAt ?? _clock.UtcNow;

        var newest = await _db.Alerts.AsNoTracking()
            .Where(a => a.Watcher == AlertWatchers.DiscordJoins && a.At > seen)
            .OrderByDescending(a => a.At)
            .Select(a => (DateTimeOffset?)a.At)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (newest is null)
            return null;

        var row = await _db.Settings.FirstAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        row.DiscordGateSpikeSeenAt = newest;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (!settings.HoldOnSpike)
            return null;

        // Inside the pass, which already holds the lock.
        await HoldWithinPassAsync(null, ct).ConfigureAwait(false);

        if (!settings.PauseInvites)
            return null;

        var paused = await PauseInvitesAsync(gateway, null, ct).ConfigureAwait(false);
        return paused.Done ? null : "Could not pause invites on a join spike: " + paused.Error;
    }

    /// <summary>
    /// People who joined while the bot was away: in the stored member list since the gate went on,
    /// not let in (no member role, or still holding the lock role), and with no row covering this
    /// time in the server. They get a row, from now, and so a place in the welcome queue.
    /// </summary>
    private async Task CatchUpAsync(IDiscordGateway gateway, GateSettings settings, CancellationToken ct)
    {
        if (settings.StartedAt is not { } started)
            return;

        var listed = await _db.DiscordServers.AsNoTracking()
            .AnyAsync(s => s.GuildId == settings.GuildId && s.MembersListedAt != null, ct)
            .ConfigureAwait(false);

        if (!listed)
            return;

        // Containment, as jsonb understands it: the stored list holds this role id. A string
        // Contains on the jsonb column would be sent as LIKE, which PostgreSQL has no operator for.
        // With a member role, the missed lack it; with only a lock role, they still hold it.
        var lockOnly = settings.MemberRoleId is null;
        var role = System.Text.Json.JsonSerializer.Serialize(new[] { settings.MemberRoleId ?? settings.LockRoleId });
        var guild = settings.GuildId!;
        var exempt = await ExemptionsAsync(gateway, guild, ct).ConfigureAwait(false);
        var staff = exempt.StaffIds.ToList();

        var missed = await _db.DiscordMembers.AsNoTracking()
            .Where(m => m.GuildId == guild && m.LeftAt == null && !m.IsBot
                        && m.JoinedAt != null && m.JoinedAt >= started
                        && ((lockOnly && EF.Functions.JsonContains(m.Roles, role)) || (!lockOnly && !EF.Functions.JsonContains(m.Roles, role)))
                        && !staff.Contains(m.UserId)
                        && !_db.DiscordGateEntries.Any(e => e.GuildId == guild && e.DiscordUserId == m.UserId
                                                            && (e.ClosedAt == null || e.ClosedAt >= m.JoinedAt)))
            .OrderBy(m => m.JoinedAt)
            .Take(MostCaughtUpAPass)
            .Select(m => new { m.UserId, m.Username, m.Roles, m.IsPending })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var member in missed)
        {
            // The owner and anybody holding a role that moderates are not gated.
            if (exempt.Covers(member.UserId, StoredRoles(member.Roles), isBot: false))
                continue;

            var entry = await StartAsync(settings, member.UserId, member.Username, _clock.UtcNow, ct).ConfigureAwait(false);
            entry.Pending = member.IsPending;
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Rows made under another mode, or while the gate was off, end as "gate changed".</summary>
    private async Task CloseOtherModesAsync(GateSettings settings, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var watch = settings.Mode == DiscordGateModes.Watch;
        var off = settings.Mode == DiscordGateModes.Off || !settings.HasRole;

        await _db.DiscordGateEntries
            .Where(e => e.ClosedAt == null && (off || e.WatchOnly != watch || e.GuildId != settings.GuildId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ClosedAt, now)
                .SetProperty(e => e.Outcome, DiscordGateOutcomes.GateChanged), ct)
            .ConfigureAwait(false);
    }

    /// <param name="cause">The gate step behind the fact. Ignored when a person is the actor: their click, not the gate's rule, did it.</param>
    private async Task RecordAsync(string type, string subjectId, Guid? actor, JsonObject data, CancellationToken ct, bool onServer = false, CauseRef? cause = null)
    {
        var now = _clock.UtcNow;
        await _partitions.EnsureForAsync(now, ct).ConfigureAwait(false);

        if (onServer)
            data["server"] = true;

        await _facts.WriteAsync(new FactRecord
            {
                Type = type,
                OccurredAt = now,
                SubjectPlatform = FactPlatform.Discord,
                SubjectId = subjectId,
                ActorPlatform = actor is null ? null : FactPlatform.Modbot,
                ActorId = actor?.ToString(),
                Source = actor is null ? FactSource.Modbot : FactSource.Manual,
                Data = data,
                CausedBy = actor is null && cause is { } c ? [c] : null,
            }, ct)
            .ConfigureAwait(false);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
