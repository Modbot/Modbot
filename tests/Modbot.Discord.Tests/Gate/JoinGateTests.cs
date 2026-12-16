using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Captcha;
using Modbot.Core.Data.Entities;
using Modbot.Discord.Gate;
using Modbot.Discord.Gateway;
using Modbot.Discord.Tests.Fakes;
using Modbot.TestSupport;

namespace Modbot.Discord.Tests.Gate;

/// <summary>
/// The join gate (join gate design): a new member is welcomed with Get in, gets the member role
/// once the steps are done, is warned halfway and removed at the end, and is never removed while
/// Modbot is the reason they are stuck. Watch only does nothing in Discord.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class JoinGateTests
{
    private const string Guild = "700";
    private const string Role = "800";
    private const string Channel = "900";

    private readonly PostgresFixture _db;

    public JoinGateTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<TestServices> SetUpAsync(
        PostgresFixture db, string mode = DiscordGateModes.On, int? removeAfter = null, Action<Settings>? more = null)
    {
        var services = await TestServices.CreateAsync(db, Ct);
        await services.ConfigureAsync(s =>
        {
            s.DiscordGuildId = Guild;
            s.DiscordGateMode = mode;
            s.DiscordGateMemberRoleId = Role;
            s.DiscordGateChannelId = Channel;
            s.DiscordGateRemoveAfterMinutes = removeAfter;
            s.DiscordGateStartedAt = services.Clock.UtcNow;
            more?.Invoke(s);
        }, Ct);
        return services;
    }

    /// <summary>Somebody joins, and their welcome goes out at once.</summary>
    private static async Task<bool> JoinAsync(TestServices services, FakeGateway gateway, string userId, params string[] roles)
    {
        var took = await JoinOnlyAsync(services, gateway, userId, roles);
        await WelcomeNowAsync(services, gateway);
        return took;
    }

    /// <summary>Somebody joins; their welcome is left waiting its turn.</summary>
    private static async Task<bool> JoinOnlyAsync(TestServices services, FakeGateway gateway, string userId, params string[] roles)
    {
        using var scope = services.Scope();
        var member = new DiscordMemberSnapshot(userId, "newcomer", "newcomer", null, false, services.Clock.UtcNow, roles, null);
        return await scope.ServiceProvider.GetRequiredService<JoinGate>()
            .JoinedAsync(gateway, new DiscordMemberJoin(Guild, userId, "newcomer", false, member), Ct);
    }

    private static async Task<TimeSpan?> WelcomeNextAsync(TestServices services, FakeGateway gateway)
    {
        using var scope = services.Scope();
        return await scope.ServiceProvider.GetRequiredService<JoinGate>().WelcomeNextAsync(gateway, Ct);
    }

    /// <summary>Sends the next waiting welcome without waiting out the gap since the last one.</summary>
    private static async Task WelcomeNowAsync(TestServices services, FakeGateway gateway)
    {
        using (var scope = services.Scope())
            scope.ServiceProvider.GetRequiredService<JoinGateState>().NextWelcomeAt = null;

        await WelcomeNextAsync(services, gateway);
    }

    private static async Task<JoinGatePass> PassAsync(TestServices services, FakeGateway gateway)
    {
        using var scope = services.Scope();
        return await scope.ServiceProvider.GetRequiredService<JoinGate>().RunAsync(gateway, Ct);
    }

    private static async Task<DiscordReply> PressAsync(TestServices services, FakeGateway gateway, string userId, string button)
    {
        using var scope = services.Scope();
        var press = new DiscordButtonPress(userId, "newcomer", DiscordActionButton.Marked(button, Guild), (_, _) => Task.CompletedTask);
        return await scope.ServiceProvider.GetRequiredService<JoinGate>().PressAsync(gateway, press, Ct);
    }

    private static async Task<DiscordGateEntry> EntryAsync(TestServices services, string userId)
    {
        await using var db = services.Database.NewContext();
        return await db.DiscordGateEntries.AsNoTracking()
            .Where(e => e.DiscordUserId == userId)
            .OrderByDescending(e => e.JoinedAt)
            .FirstAsync(Ct);
    }

    [Fact]
    public async Task ANewMember_IsWelcomedWithGetIn_AndWaits()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();

        Assert.True(await JoinAsync(services, gateway, "1001"));

        var dm = Assert.Single(gateway.ActionMessages);
        Assert.Equal("1001", dm.UserId);
        var button = Assert.Single(dm.Actions);
        Assert.Equal(JoinGateButtons.GetInLabel, button.Label);
        Assert.Equal(JoinGateButtons.GetIn, DiscordActionButton.Plain(button.Id));

        var entry = await EntryAsync(services, "1001");
        Assert.Null(entry.ClosedAt);
        Assert.False(entry.WatchOnly);
        Assert.Empty(gateway.RoleChanges);
    }

    [Fact]
    public async Task SomebodyWhoJoinsWithTheMemberRole_IsNotGated()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();

        Assert.False(await JoinAsync(services, gateway, "1002", Role));

        Assert.Empty(gateway.ActionMessages);
        await using var db = services.Database.NewContext();
        Assert.False(await db.DiscordGateEntries.AnyAsync(Ct));
    }

    [Fact]
    public async Task WatchOnly_RecordsTheJoin_AndSendsNothing()
    {
        await using var services = await SetUpAsync(_db, DiscordGateModes.Watch);
        var gateway = new FakeGateway();

        Assert.False(await JoinAsync(services, gateway, "1003"));

        Assert.Empty(gateway.ActionMessages);
        Assert.True((await EntryAsync(services, "1003")).WatchOnly);
    }

    [Fact]
    public async Task IAgree_GivesTheMemberRole_AndRecordsThePass()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1004");

        var steps = await PressAsync(services, gateway, "1004", JoinGateButtons.GetIn);
        Assert.Contains(steps.Actions ?? [], a => DiscordActionButton.Plain(a.Id) == JoinGateButtons.Agree);
        Assert.Empty(gateway.RoleChanges);

        var reply = await PressAsync(services, gateway, "1004", JoinGateButtons.Agree);

        Assert.Equal(JoinGate.YoureIn, reply.Text);
        var change = Assert.Single(gateway.RoleChanges);
        Assert.True(change.Added);
        Assert.Equal(Role, change.RoleId);
        Assert.Contains(JoinGate.PassedReason, gateway.RoleReasons);

        Assert.Equal(DiscordGateOutcomes.Passed, (await EntryAsync(services, "1004")).Outcome);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGatePassed, Ct));

        var cause = Assert.Single(await services.CausesOfTypeAsync(FactType.DiscordGatePassed, Ct));
        Assert.Equal(CauseFeatures.JoinGate, cause.Feature);
        Assert.Equal("steps-done", cause.RuleId);
        Assert.Equal("Steps done", cause.RuleName);
    }

    /// <summary>A moderator letting somebody in is a person's act, so the gate's rule is not named.</summary>
    [Fact]
    public async Task AModeratorLettingSomebodyIn_NamesNoCause()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1012");

        using (var scope = services.Scope())
        {
            var outcome = await scope.ServiceProvider.GetRequiredService<JoinGate>()
                .LetInAsync(gateway, "1012", Guid.NewGuid(), Ct);
            Assert.True(outcome.Done);
        }

        var fact = Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGateLetIn, Ct));
        Assert.Equal(FactSource.Manual, fact.Source);
        Assert.Empty(await services.CausesOfTypeAsync(FactType.DiscordGateLetIn, Ct));
    }

    [Fact]
    public async Task WhileHeld_NobodyGetsInByThemselves()
    {
        await using var services = await SetUpAsync(_db, more: s => s.DiscordGateHeldAt = new DateTimeOffset(2026, 9, 13, 11, 0, 0, TimeSpan.Zero));
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1005");

        var reply = await PressAsync(services, gateway, "1005", JoinGateButtons.Agree);
        await PassAsync(services, gateway);

        Assert.Equal(JoinGate.Held, reply.Text);
        Assert.Empty(gateway.RoleChanges);
        Assert.Null((await EntryAsync(services, "1005")).ClosedAt);
    }

    [Fact]
    public async Task SomebodyWhoNeverFinishes_IsWarnedHalfway_AndRemovedAtTheEnd()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1006");
        gateway.ActionMessages.Clear();

        // A pass a minute: time counts a minute at a time.
        for (var minute = 0; minute < 16; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);
        }

        var warning = Assert.Single(gateway.ActionMessages);
        Assert.Equal("1006", warning.UserId);
        Assert.Empty(gateway.Moderation);

        for (var minute = 0; minute < 15; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);
        }

        var removal = Assert.Single(gateway.Moderation);
        Assert.Equal("remove", removal.Action);
        Assert.Equal(JoinGate.RemovedReason, removal.Reason);
        Assert.Equal(DiscordGateOutcomes.Removed, (await EntryAsync(services, "1006")).Outcome);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGateRemoved, Ct));

        var removed = Assert.Single(await services.CausesOfTypeAsync(FactType.DiscordGateRemoved, Ct));
        Assert.Equal(CauseFeatures.JoinGate, removed.Feature);
        Assert.Equal("time-limit", removed.RuleId);
        Assert.Equal("Time limit", removed.RuleName);

        var warned = Assert.Single(await services.CausesOfTypeAsync(FactType.DiscordGateWarned, Ct));
        Assert.Equal("time-limit", warned.RuleId);
    }

    /// <summary>A day without a pass -- Modbot down -- counts as two minutes, not a day.</summary>
    [Fact]
    public async Task ADayWithoutAPass_CountsAsTwoMinutes()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1007");

        services.Clock.Advance(TimeSpan.FromDays(1));
        await PassAsync(services, gateway);

        var entry = await EntryAsync(services, "1007");
        Assert.Equal(JoinGate.MostMinutesAPass, entry.MinutesCounted);
        Assert.Null(entry.ClosedAt);
        Assert.Empty(gateway.Moderation);
    }

    [Fact]
    public async Task WhileTheBotCannotGiveTheRole_TimeDoesNotCount()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };
        await JoinAsync(services, gateway, "1008");
        await JoinAsync(services, gateway, "1009");

        // One person is done and the role is refused: Modbot is the reason, for everybody.
        await PressAsync(services, gateway, "1008", JoinGateButtons.Agree);

        for (var minute = 0; minute < 40; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);
        }

        Assert.Empty(gateway.Moderation);
        Assert.Equal(0, (await EntryAsync(services, "1009")).MinutesCounted);
    }

    [Fact]
    public async Task WatchOnly_RecordsWhenItWouldHaveRemoved_AndRemovesNobody()
    {
        await using var services = await SetUpAsync(_db, DiscordGateModes.Watch, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1010");

        for (var minute = 0; minute < 31; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);
        }

        var entry = await EntryAsync(services, "1010");
        Assert.NotNull(entry.WarnedAt);
        Assert.NotNull(entry.WouldRemoveAt);
        Assert.Null(entry.ClosedAt);
        Assert.Empty(gateway.Moderation);
        Assert.Empty(gateway.ActionMessages);
        Assert.Empty(gateway.ActionPosts);
    }

    [Fact]
    public async Task TheMemberRoleGivenInDiscord_CountsAsLetIn()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "1011");

        await using (var db = services.Database.NewContext())
        {
            var now = services.Clock.UtcNow;
            db.DiscordMembers.Add(new DiscordMember
            {
                GuildId = Guild,
                UserId = "1011",
                Username = "newcomer",
                DisplayName = "newcomer",
                Roles = $"[\"{Role}\"]",
                FirstSeenAt = now,
                JoinedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync(Ct);
        }

        await PassAsync(services, gateway);

        Assert.Equal(DiscordGateOutcomes.LetInInDiscord, (await EntryAsync(services, "1011")).Outcome);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGateLetIn, Ct));
        Assert.Empty(gateway.RoleChanges);

        var cause = Assert.Single(await services.CausesOfTypeAsync(FactType.DiscordGateLetIn, Ct));
        Assert.Equal(CauseFeatures.JoinGate, cause.Feature);
        Assert.Equal(string.Empty, cause.RuleId);
    }

    [Fact]
    public async Task TheGateMessage_IsPostedOnce_WithGetIn()
    {
        await using var services = await SetUpAsync(_db, more: s => s.DiscordGateMessage = "Read the rules.");
        var gateway = new FakeGateway();

        await PassAsync(services, gateway);
        await PassAsync(services, gateway);

        var post = Assert.Single(gateway.ActionPosts);
        Assert.Equal(Channel, post.ChannelId);
        Assert.Equal("Read the rules.", post.Text);
        Assert.Equal(JoinGateButtons.GetIn, DiscordActionButton.Plain(Assert.Single(post.Actions).Id));
    }

    [Fact]
    public async Task HoldFromAnAlert_NeedsManageTheJoinGate()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await services.LinkedAccountAsync("5001", ModbotPermissions.ViewMembers, ct: Ct);
        await services.LinkedAccountAsync("5002", ModbotPermissions.ManageJoinGate, ct: Ct);

        var refused = await PressAsync(services, gateway, "5001", JoinGateButtons.Hold);
        Assert.Contains("Manage the join gate", refused.Text, StringComparison.Ordinal);
        Assert.Null((await services.SettingsAsync(Ct)).DiscordGateHeldAt);

        await PressAsync(services, gateway, "5002", JoinGateButtons.Hold);
        Assert.NotNull((await services.SettingsAsync(Ct)).DiscordGateHeldAt);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGateHeld, Ct));
    }

    private static async Task MinutesAsync(TestServices services, FakeGateway gateway, int minutes)
    {
        for (var minute = 0; minute < minutes; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);
        }
    }

    /// <summary>Review, 2026-10-02: a warning that never reached them holds the removal back, however long.</summary>
    [Fact]
    public async Task AWarningThatCouldNotBeDelivered_IsTriedAgain_AndNobodyIsRemovedBeforeIt()
    {
        // DMs closed and no gate channel to mention them in: the warning cannot reach them.
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: s => s.DiscordGateChannelId = null);
        var gateway = new FakeGateway { DirectMessagesClosed = true };
        await JoinAsync(services, gateway, "2001");

        await MinutesAsync(services, gateway, 45);

        var entry = await EntryAsync(services, "2001");
        Assert.Null(entry.WarnedAt);
        Assert.NotNull(entry.Problem);
        Assert.Null(entry.ClosedAt);
        Assert.Empty(gateway.Moderation);
        Assert.Empty(await services.FactsOfTypeAsync(FactType.DiscordGateWarned, Ct));

        // Their DMs open again: the warning goes out on the next pass, and the removal comes no
        // sooner than the warning window after it, although their time ran out long ago.
        gateway.DirectMessagesClosed = false;
        await MinutesAsync(services, gateway, 1);
        Assert.NotNull((await EntryAsync(services, "2001")).WarnedAt);

        await MinutesAsync(services, gateway, (int)DiscordGateTimes.WarningWindow(30).TotalMinutes - 1);
        Assert.Empty(gateway.Moderation);

        await MinutesAsync(services, gateway, 1);
        Assert.Single(gateway.Moderation);
    }

    [Fact]
    public async Task TheWarningAndTheRemoval_NeverLandInOnePass()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "2002");
        gateway.ActionMessages.Clear();

        DateTimeOffset? warnedAt = null;
        DateTimeOffset? removedAt = null;

        for (var minute = 0; minute < 60 && removedAt is null; minute++)
        {
            services.Clock.Advance(TimeSpan.FromMinutes(1));
            await PassAsync(services, gateway);

            if (warnedAt is null && gateway.ActionMessages.Count > 0)
                warnedAt = services.Clock.UtcNow;

            if (gateway.Moderation.Count > 0)
                removedAt = services.Clock.UtcNow;
        }

        Assert.NotNull(warnedAt);
        Assert.NotNull(removedAt);
        Assert.True(removedAt - warnedAt >= DiscordGateTimes.WarningWindow(30));
    }

    [Fact]
    public async Task WithRemovalSetToNever_NoTimeIsCounted()
    {
        await using var services = await SetUpAsync(_db, removeAfter: null);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "2003");

        await MinutesAsync(services, gateway, 20);

        Assert.Equal(0, (await EntryAsync(services, "2003")).MinutesCounted);
    }

    /// <summary>Review, 2026-10-02: the stored list can be a minute old; the kick looks at Discord itself.</summary>
    [Fact]
    public async Task SomebodyWhoHasTheMemberRoleByTheTimeOfRemoval_IsLetInNotRemoved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "2004");

        // Given the role in Discord a moment ago; the stored member list has not heard yet.
        gateway.LiveMembers["2004"] = new DiscordMemberSnapshot("2004", "newcomer", "newcomer", null, false, null, [Role], null);

        await MinutesAsync(services, gateway, 45);

        Assert.Empty(gateway.Moderation);
        Assert.Equal(DiscordGateOutcomes.LetInInDiscord, (await EntryAsync(services, "2004")).Outcome);
    }

    [Fact]
    public async Task SomebodyHoldingARoleThatModerates_IsNeverRemoved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();

        await using (var db = services.Database.NewContext())
        {
            db.DiscordRoles.Add(new DiscordRole
            {
                GuildId = Guild,
                RoleId = "950",
                Name = "Mods",
                Permissions = 1L << 1,
            });
            await db.SaveChangesAsync(Ct);
        }

        await JoinAsync(services, gateway, "2005");
        gateway.LiveMembers["2005"] = new DiscordMemberSnapshot("2005", "mod", "mod", null, false, null, ["950"], null);

        await MinutesAsync(services, gateway, 45);

        Assert.Empty(gateway.Moderation);
        Assert.Equal(DiscordGateOutcomes.NotGated, (await EntryAsync(services, "2005")).Outcome);
    }

    [Fact]
    public async Task StaffJoining_AreNotGated()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await services.LinkedAccountAsync("2006", ModbotPermissions.ViewMembers, ct: Ct);

        Assert.False(await JoinAsync(services, gateway, "2006"));

        await using var db = services.Database.NewContext();
        Assert.False(await db.DiscordGateEntries.AnyAsync(e => e.DiscordUserId == "2006", Ct));
    }

    /// <summary>
    /// Review, 2026-10-02 (a) and round 2 (d): somebody the gate did not see join -- already in the
    /// server, or whose member role a moderator took away -- gets no clock and no role from Get in.
    /// Only staff let them in.
    /// </summary>
    [Fact]
    public async Task SomebodyTheGateDidNotSeeJoin_IsToldToAskStaff_AndNoClockStarts()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();

        var getIn = await PressAsync(services, gateway, "2007", JoinGateButtons.GetIn);
        var agree = await PressAsync(services, gateway, "2007", JoinGateButtons.Agree);
        await MinutesAsync(services, gateway, 60);

        Assert.Equal(JoinGate.AskStaff, getIn.Text);
        Assert.Equal(JoinGate.AskStaff, agree.Text);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(gateway.Moderation);
        Assert.Empty(gateway.ActionMessages);

        await using var db = services.Database.NewContext();
        Assert.False(await db.DiscordGateEntries.AnyAsync(e => e.DiscordUserId == "2007", Ct));
    }

    /// <summary>Round 2 (e): done with the steps and, live, through Discord's rules: not removed.</summary>
    [Fact]
    public async Task SomebodyDoneWhoAcceptedTheRulesSinceTheListWasRead_IsNotRemoved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();

        // They joined still in Discord's rules screening, and agreed straight away.
        using (var scope = services.Scope())
        {
            var joining = new DiscordMemberSnapshot("2010", "newcomer", "newcomer", null, false, services.Clock.UtcNow, [], null, IsPending: true);
            await scope.ServiceProvider.GetRequiredService<JoinGate>()
                .JoinedAsync(gateway, new DiscordMemberJoin(Guild, "2010", "newcomer", false, joining), Ct);
        }

        Assert.Equal(JoinGate.RulesFirst, (await PressAsync(services, gateway, "2010", JoinGateButtons.Agree)).Text);

        // Pending as far as Modbot has stored, so time counts; live, they have accepted the rules.
        gateway.LiveMembers["2010"] = new DiscordMemberSnapshot("2010", "newcomer", "newcomer", null, false, null, [], null, IsPending: false);
        await MinutesAsync(services, gateway, 45);

        Assert.Empty(gateway.Moderation);
        var entry = await EntryAsync(services, "2010");
        Assert.NotEqual(DiscordGateOutcomes.Removed, entry.Outcome);
        Assert.Contains(gateway.RoleChanges, c => c.UserId == "2010" && c.Added);
    }

    /// <summary>
    /// Phase 2, 2026-10-02: the catch-up's "does not hold the member role" ran as LIKE on the jsonb
    /// roles column and PostgreSQL refused it, failing every pass. This runs the query against the
    /// real database: only the joiner the bot missed, without the role, is gated.
    /// </summary>
    [Fact]
    public async Task TheCatchUp_GatesOnlyJoinersTheBotMissed_WithoutTheMemberRole()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        var started = services.Clock.UtcNow;

        await using (var db = services.Database.NewContext())
        {
            db.DiscordServers.Add(new DiscordServer { GuildId = Guild, Name = "Server", RefreshedAt = started, UpdatedAt = started, MembersListedAt = started });

            DiscordMember Member(string id, DateTimeOffset joined, string roles) => new()
            {
                GuildId = Guild,
                UserId = id,
                Username = "user" + id,
                DisplayName = "user" + id,
                Roles = roles,
                FirstSeenAt = joined,
                JoinedAt = joined,
                UpdatedAt = joined,
            };

            db.DiscordMembers.Add(Member("3001", started.AddMinutes(5), "[\"901\", \"902\"]"));     // missed, no member role
            db.DiscordMembers.Add(Member("3002", started.AddMinutes(5), $"[\"901\", \"{Role}\"]")); // already let in
            db.DiscordMembers.Add(Member("3003", started.AddDays(-30), "[]"));                     // here before the gate
            db.DiscordMembers.Add(Member("3004", started.AddMinutes(5), "[]"));                     // missed, no roles at all
            await db.SaveChangesAsync(Ct);
        }

        services.Clock.Advance(TimeSpan.FromMinutes(10));
        var pass = await PassAsync(services, gateway);
        Assert.Null(pass.Problem);
        await WelcomeNowAsync(services, gateway);
        await WelcomeNowAsync(services, gateway);

        await using var check = services.Database.NewContext();
        var gated = await check.DiscordGateEntries.AsNoTracking()
            .Where(e => e.ClosedAt == null)
            .Select(e => e.DiscordUserId)
            .OrderBy(id => id)
            .ToListAsync(Ct);

        Assert.Equal(["3001", "3004"], gated);
        Assert.Equal(["3001", "3004"], gateway.ActionMessages.Select(m => m.UserId).Order().ToList());
    }

    [Fact]
    public async Task ManyJoinsAtOnce_AreWelcomedOneAtATime_OldestFirst()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();

        foreach (var userId in new[] { "4001", "4002", "4003" })
        {
            Assert.True(await JoinOnlyAsync(services, gateway, userId));
            services.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Empty(gateway.ActionMessages);

        Assert.Equal(JoinGateState.WelcomeGap, await WelcomeNextAsync(services, gateway));
        await WelcomeNextAsync(services, gateway);
        Assert.Equal("4001", Assert.Single(gateway.ActionMessages).UserId);

        services.Clock.Advance(JoinGateState.WelcomeGap);
        await WelcomeNextAsync(services, gateway);
        services.Clock.Advance(JoinGateState.WelcomeGap);
        await WelcomeNextAsync(services, gateway);
        services.Clock.Advance(JoinGateState.WelcomeGap);

        Assert.Null(await WelcomeNextAsync(services, gateway));
        Assert.Equal(["4001", "4002", "4003"], gateway.ActionMessages.Select(m => m.UserId).ToList());
        Assert.NotNull((await EntryAsync(services, "4003")).WelcomedAt);
    }

    [Fact]
    public async Task AWelcomeThatFailsForAnyReason_GetsOneMentionInTheGateChannel()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway { NextDirectMessageOutcome = DiscordPostOutcome.Failed("Discord answered 500.") };

        await JoinAsync(services, gateway, "4004");
        await WelcomeNowAsync(services, gateway);

        var mention = Assert.Single(gateway.Mentions);
        Assert.Equal(Channel, mention.ChannelId);
        Assert.Equal("4004", mention.UserId);
        Assert.Empty(gateway.DirectMessages);
        Assert.NotNull((await EntryAsync(services, "4004")).WelcomedAt);
    }

    [Fact]
    public async Task WhenDiscordSaysTooFast_TheQueuePauses_AndThatDirectMessageIsNotSentAgain()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway { NextDirectMessageOutcome = DiscordPostOutcome.TooManyRequests("Too fast.") };
        await JoinOnlyAsync(services, gateway, "4005");
        services.Clock.Advance(TimeSpan.FromSeconds(1));
        await JoinOnlyAsync(services, gateway, "4006");

        Assert.Equal(JoinGateState.WelcomePauseAfterRateLimit, await WelcomeNextAsync(services, gateway));
        Assert.Equal("4005", Assert.Single(gateway.Mentions).UserId);

        services.Clock.Advance(JoinGateState.WelcomeGap);
        await WelcomeNextAsync(services, gateway);
        Assert.Empty(gateway.DirectMessages);

        services.Clock.Advance(JoinGateState.WelcomePauseAfterRateLimit);
        await WelcomeNextAsync(services, gateway);
        Assert.Equal("4006", Assert.Single(gateway.DirectMessages).UserId);
    }

    [Fact]
    public async Task WhenDiscordSaysTheMentionIsTooFast_TheQueuePauses()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway { NextDirectMessageOutcome = DiscordPostOutcome.Failed("Discord answered 500.") };
        gateway.AnswerNextMention(DiscordPostOutcome.TooManyRequests("Too fast."));
        await JoinOnlyAsync(services, gateway, "4008");
        services.Clock.Advance(TimeSpan.FromSeconds(1));
        await JoinOnlyAsync(services, gateway, "4009");

        Assert.Equal(JoinGateState.WelcomePauseAfterRateLimit, await WelcomeNextAsync(services, gateway));
        Assert.Equal(["4008"], gateway.WelcomeMentionTries);
        Assert.NotNull((await EntryAsync(services, "4008")).WelcomedAt);

        services.Clock.Advance(JoinGateState.WelcomeGap);
        await WelcomeNextAsync(services, gateway);
        Assert.Empty(gateway.DirectMessages);
        Assert.Equal(["4008"], gateway.WelcomeMentionTries);
    }

    [Fact]
    public async Task PressingAButtonFirst_DropsTheWaitingWelcome()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await JoinOnlyAsync(services, gateway, "4010");

        await PressAsync(services, gateway, "4010", JoinGateButtons.GetIn);

        Assert.NotNull((await EntryAsync(services, "4010")).WelcomedAt);
        Assert.Null(await WelcomeNextAsync(services, gateway));
        Assert.Empty(gateway.DirectMessages);
        Assert.Empty(gateway.WelcomeMentionTries);
    }

    [Fact]
    public async Task SomebodyListedAsGone_OrHoldingTheMemberRole_GetsNoWelcome()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();

        foreach (var userId in new[] { "4011", "4012", "4013" })
        {
            await JoinOnlyAsync(services, gateway, userId);
            services.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await using (var db = services.Database.NewContext())
        {
            var now = services.Clock.UtcNow;

            foreach (var (userId, roles, leftAt) in new (string, string, DateTimeOffset?)[]
                     {
                         ("4011", "[]", now),
                         ("4012", $"[\"{Role}\"]", null),
                     })
            {
                db.DiscordMembers.Add(new DiscordMember
                {
                    GuildId = Guild,
                    UserId = userId,
                    Username = "newcomer",
                    DisplayName = "newcomer",
                    Roles = roles,
                    FirstSeenAt = now,
                    JoinedAt = now,
                    LeftAt = leftAt,
                    UpdatedAt = now,
                });
            }

            await db.SaveChangesAsync(Ct);
        }

        await WelcomeNextAsync(services, gateway);

        Assert.Equal("4013", Assert.Single(gateway.DirectMessages).UserId);
        services.Clock.Advance(JoinGateState.WelcomeGap);
        Assert.Null(await WelcomeNextAsync(services, gateway));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWelcomeThatReachesNobody_IsStillMarked(bool gateChannel)
    {
        await using var services = await SetUpAsync(
            _db, more: s => s.DiscordGateChannelId = gateChannel ? Channel : null);
        var gateway = new FakeGateway { NextDirectMessageOutcome = DiscordPostOutcome.Failed("Discord answered 500.") };
        if (gateChannel)
            gateway.AnswerNextMention(DiscordPostOutcome.Failed("Missing Permissions"));

        await JoinOnlyAsync(services, gateway, "4014");
        await WelcomeNextAsync(services, gateway);

        Assert.Empty(gateway.Mentions);
        Assert.Equal(gateChannel ? 1 : 0, gateway.WelcomeMentionTries.Count);
        Assert.NotNull((await EntryAsync(services, "4014")).WelcomedAt);

        services.Clock.Advance(JoinGateState.WelcomeGap);
        Assert.Null(await WelcomeNextAsync(services, gateway));
    }

    [Fact]
    public async Task TimeSpentWaitingForTheWelcome_DoesNotCount()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinOnlyAsync(services, gateway, "4007");

        await MinutesAsync(services, gateway, 45);

        var waiting = await EntryAsync(services, "4007");
        Assert.Equal(0, waiting.MinutesCounted);
        Assert.Null(waiting.WarnedAt);

        await WelcomeNowAsync(services, gateway);
        await MinutesAsync(services, gateway, 1);

        Assert.Equal(1, (await EntryAsync(services, "4007")).MinutesCounted);
    }

    [Fact]
    public void TheEarliestRemoval_IsNeverSoonerThanAWarningWindowAfterTheWarning()
    {
        var now = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
        var window = DiscordGateTimes.WarningWindow(30);

        // Time ran out long ago, but the warning never reached them: a full window from now.
        var overdue = new DiscordGateEntry { MinutesCounted = 45 };
        Assert.Equal(now + window, DiscordGateTimes.EarliestRemoval(overdue, 30, now));

        // Warned five minutes ago with time run out: the rest of the window.
        var warned = new DiscordGateEntry { MinutesCounted = 30, WarnedAt = now.AddMinutes(-5) };
        Assert.Equal(now.AddMinutes(-5) + window, DiscordGateTimes.EarliestRemoval(warned, 30, now));

        // Just joined: when their time runs out.
        Assert.Equal(now.AddMinutes(30), DiscordGateTimes.EarliestRemoval(new DiscordGateEntry(), 30, now));

        // Never, and Watch only: nothing to show.
        Assert.Null(DiscordGateTimes.EarliestRemoval(new DiscordGateEntry(), null, now));
        Assert.Null(DiscordGateTimes.EarliestRemoval(new DiscordGateEntry { WatchOnly = true }, 30, now));
    }

    /// <summary>Review, 2026-10-02 (b).</summary>
    [Fact]
    public async Task LeavingAndJoiningAgain_StartsANewTimeThroughTheGate()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "2008");
        await MinutesAsync(services, gateway, 20);

        await JoinAsync(services, gateway, "2008");

        await using var db = services.Database.NewContext();
        var rows = await db.DiscordGateEntries.AsNoTracking()
            .Where(e => e.DiscordUserId == "2008")
            .OrderBy(e => e.JoinedAt)
            .ToListAsync(Ct);

        Assert.Equal(2, rows.Count);
        Assert.Equal(DiscordGateOutcomes.Left, rows[0].Outcome);
        Assert.Null(rows[1].ClosedAt);
        Assert.Equal(0, rows[1].MinutesCounted);
        Assert.Null(rows[1].WarnedAt);
    }

    /// <summary>Review, 2026-10-02 (c).</summary>
    [Fact]
    public async Task ARemovalDiscordRefuses_ClosesTheRowOnce_AndIsNotTriedAgain()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30);
        var gateway = new FakeGateway { ModerationRefused = "Missing Permissions" };
        await JoinAsync(services, gateway, "2009");

        await MinutesAsync(services, gateway, 60);

        var entry = await EntryAsync(services, "2009");
        Assert.Equal(DiscordGateOutcomes.CannotRemove, entry.Outcome);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGateRemoveRefused, Ct));
        Assert.Empty(await services.FactsOfTypeAsync(FactType.DiscordGateRemoved, Ct));
    }

    // ── The captcha step ─────────────────────────────────────────────────────────────────────

    /// <summary>A gate that asks for the captcha, with everything it needs to be checked.</summary>
    private static void AsksForCaptcha(Settings s)
    {
        s.DiscordGateNeedsCaptcha = true;
        s.DiscordGateTurnstileSiteKey = "site-key";
        s.DiscordGateTurnstileSecretEncrypted = "protected-secret";
        s.PublicAddress = "https://modbot.example";
    }

    /// <summary>Solves the captcha for their open row, as the page does.</summary>
    private static async Task SolveAsync(TestServices services, string userId)
    {
        var entry = await EntryAsync(services, userId);

        using var scope = services.Scope();
        var tickets = scope.ServiceProvider.GetRequiredService<CaptchaTickets>();
        var ticket = await tickets.IssueAsync(entry.Id, Ct);

        Assert.NotNull(ticket);
        Assert.True(await tickets.PassAsync(ticket, Ct));
    }

    private static string CaptchaLine(DiscordReply reply)
        => Assert.Single(Assert.Single(reply.Embeds).Fields, f => f.Name == "Captcha").Value;

    [Fact]
    public async Task TheCaptcha_IsAStep_AndNobodyPassesBeforeIt()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4001");

        var reply = await PressAsync(services, gateway, "4001", JoinGateButtons.Agree);
        await PassAsync(services, gateway);

        Assert.Equal("Not done", CaptchaLine(reply));
        Assert.Equal(JoinGate.AskStaff, Assert.Single(reply.Embeds).Description);
        Assert.Empty(gateway.RoleChanges);
        Assert.Null((await EntryAsync(services, "4001")).ClosedAt);

        await SolveAsync(services, "4001");
        await PassAsync(services, gateway);

        Assert.Single(gateway.RoleChanges);
        Assert.Equal(DiscordGateOutcomes.Passed, (await EntryAsync(services, "4001")).Outcome);

        var fact = Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGatePassed, Ct));
        var steps = JsonNode.Parse(fact.Data)!["steps"]!.AsArray().Select(step => step!.GetValue<string>());
        Assert.Contains("captcha", steps);
    }

    [Fact]
    public async Task TheCaptchaSolved_StillNeedsIAgree()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4002");

        await SolveAsync(services, "4002");
        await PassAsync(services, gateway);
        var reply = await PressAsync(services, gateway, "4002", JoinGateButtons.GetIn);

        Assert.Equal("Done", CaptchaLine(reply));
        Assert.Contains(reply.Actions ?? [], a => DiscordActionButton.Plain(a.Id) == JoinGateButtons.Agree);
        Assert.Empty(gateway.RoleChanges);

        var agreed = await PressAsync(services, gateway, "4002", JoinGateButtons.Agree);

        Assert.Equal(JoinGate.YoureIn, agreed.Text);
        Assert.Single(gateway.RoleChanges);
    }

    [Fact]
    public async Task SomebodyWhoComesBack_SolvesTheCaptchaAgain()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4003");
        await SolveAsync(services, "4003");
        await PressAsync(services, gateway, "4003", JoinGateButtons.Agree);
        Assert.Single(gateway.RoleChanges);

        services.Clock.Advance(TimeSpan.FromMinutes(5));
        await JoinAsync(services, gateway, "4003");
        await PassAsync(services, gateway);

        var entry = await EntryAsync(services, "4003");
        Assert.NotNull(entry.AgreedAt);
        Assert.Null(entry.CaptchaPassedAt);
        Assert.Null(entry.ClosedAt);
        Assert.Single(gateway.RoleChanges);

        await SolveAsync(services, "4003");
        await PassAsync(services, gateway);

        Assert.Equal(2, gateway.RoleChanges.Count);
    }

    [Theory]
    [InlineData("nothing", 10)]
    [InlineData("site key", 0)]
    [InlineData("secret", 0)]
    [InlineData("public address", 0)]
    public async Task WhileTheCaptchaIsNotSetUp_TimeDoesNotCount(string missing, int counted)
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: s =>
        {
            AsksForCaptcha(s);
            if (missing == "site key")
                s.DiscordGateTurnstileSiteKey = null;
            if (missing == "secret")
                s.DiscordGateTurnstileSecretEncrypted = null;
            if (missing == "public address")
                s.PublicAddress = null;
        });
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4004");

        await MinutesAsync(services, gateway, 10);

        Assert.Equal(counted, (await EntryAsync(services, "4004")).MinutesCounted);
    }

    [Fact]
    public async Task WhileTheCaptchaCheckFails_TimeDoesNotCount_ForAnHour()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4005");
        services.Provider.GetRequiredService<CaptchaCheckState>().Report(CaptchaResult.CheckFailed, services.Clock.UtcNow);

        await MinutesAsync(services, gateway, 10);
        services.Clock.Advance(TimeSpan.FromMinutes(49));
        await PassAsync(services, gateway);

        Assert.Equal(0, (await EntryAsync(services, "4005")).MinutesCounted);

        // An hour after the failure, with nobody having tried again.
        await MinutesAsync(services, gateway, 5);

        Assert.Equal(5, (await EntryAsync(services, "4005")).MinutesCounted);
    }

    [Fact]
    public async Task ARefusedSecretKey_KeepsTimeFromCounting_UntilTheSettingsAreSaved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4007");
        var check = services.Provider.GetRequiredService<CaptchaCheckState>();
        check.Report(CaptchaResult.KeysRefused, services.Clock.UtcNow);
        check.Report(CaptchaResult.CheckFailed, services.Clock.UtcNow);

        services.Clock.Advance(TimeSpan.FromHours(2));
        await MinutesAsync(services, gateway, 5);

        Assert.Equal(0, (await EntryAsync(services, "4007")).MinutesCounted);

        check.Clear();
        await MinutesAsync(services, gateway, 5);

        Assert.Equal(5, (await EntryAsync(services, "4007")).MinutesCounted);
    }

    [Theory]
    [InlineData(CaptchaResult.Passed)]
    [InlineData(CaptchaResult.BadToken)]
    public async Task ALaterCheckThatWorks_LetsTimeCountAgain(CaptchaResult later)
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4006");
        var check = services.Provider.GetRequiredService<CaptchaCheckState>();
        check.Report(CaptchaResult.CheckFailed, services.Clock.UtcNow);
        await MinutesAsync(services, gateway, 10);

        check.Report(later, services.Clock.UtcNow);
        await MinutesAsync(services, gateway, 5);

        Assert.Equal(5, (await EntryAsync(services, "4006")).MinutesCounted);
    }

    [Fact]
    public async Task SomebodyWhoSolvesItWhileThePassIsRemoving_IsNotRemoved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4008");
        await JoinAsync(services, gateway, "4009");

        // While the first of them is being removed, the other solves the captcha on the page.
        gateway.BeforeCheckedRemoval = async removed =>
        {
            await using var db = services.Database.NewContext();
            await db.DiscordGateEntries
                .Where(e => e.ClosedAt == null && e.DiscordUserId != removed)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.CaptchaPassedAt, services.Clock.UtcNow), Ct);
        };

        for (var minute = 0; minute < 60 && gateway.Moderation.Count == 0; minute++)
            await MinutesAsync(services, gateway, 1);

        Assert.Single(gateway.Moderation);
    }

    // ── The captcha link ─────────────────────────────────────────────────────────────────────

    private const string CaptchaPage = "https://modbot.example/verify#";

    /// <summary>The captcha link's ticket in a reply, or null when the reply has no such link.</summary>
    private static string? CaptchaTicketIn(DiscordReply reply)
    {
        var link = (reply.Links ?? []).SingleOrDefault(l => l.Label == JoinGate.CaptchaButtonLabel);

        if (link is null)
            return null;

        Assert.StartsWith(CaptchaPage, link.Url);
        return link.Url[CaptchaPage.Length..];
    }

    private static async Task<CaptchaTicketState> TicketStateAsync(TestServices services, string? ticket)
    {
        using var scope = services.Scope();
        return (await scope.ServiceProvider.GetRequiredService<CaptchaTickets>().ReadAsync(ticket, Ct)).State;
    }

    [Fact]
    public async Task GetIn_GivesTheCaptchaLink_AndIAgreeAndCheckKeepIt()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4101");

        var first = CaptchaTicketIn(await PressAsync(services, gateway, "4101", JoinGateButtons.GetIn));
        var agreed = CaptchaTicketIn(await PressAsync(services, gateway, "4101", JoinGateButtons.Agree));

        for (var i = 0; i < CaptchaTickets.MostTicketsAnHour + 2; i++)
            Assert.Equal(first, CaptchaTicketIn(await PressAsync(services, gateway, "4101", JoinGateButtons.Check)));

        Assert.Equal(first, agreed);
        Assert.Equal(CaptchaTicketState.Open, await TicketStateAsync(services, first));
        Assert.Equal(1, (await EntryAsync(services, "4101")).CaptchaTickets);

        var second = CaptchaTicketIn(await PressAsync(services, gateway, "4101", JoinGateButtons.GetIn));

        Assert.NotEqual(first, second);
        Assert.Equal(CaptchaTicketState.Unknown, await TicketStateAsync(services, first));
        Assert.Equal(CaptchaTicketState.Open, await TicketStateAsync(services, second));
    }

    [Fact]
    public async Task Check_AfterTheLinkRanOut_GivesANewOne()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4102");
        var first = CaptchaTicketIn(await PressAsync(services, gateway, "4102", JoinGateButtons.GetIn));

        services.Clock.Advance(CaptchaTickets.Lifetime);
        var later = CaptchaTicketIn(await PressAsync(services, gateway, "4102", JoinGateButtons.Check));

        Assert.NotNull(later);
        Assert.NotEqual(first, later);
        Assert.Equal(CaptchaTicketState.Open, await TicketStateAsync(services, later));
    }

    [Fact]
    public async Task WithNoTicketsLeftThisHour_GetInShowsTheLastLinkWhileItWorks()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4105");
        string? last = null;

        for (var i = 0; i < CaptchaTickets.MostTicketsAnHour; i++)
            last = CaptchaTicketIn(await PressAsync(services, gateway, "4105", JoinGateButtons.GetIn));

        Assert.NotNull(last);
        Assert.Equal(last, CaptchaTicketIn(await PressAsync(services, gateway, "4105", JoinGateButtons.GetIn)));
        Assert.Equal(CaptchaTicketState.Open, await TicketStateAsync(services, last));
    }

    [Fact]
    public async Task WithNoTicketsLeftThisHour_AndTheLastRunOut_ThereIsNoLink_OnlyAskStaff()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4103");

        for (var i = 0; i < CaptchaTickets.MostTicketsAnHour; i++)
            Assert.NotNull(CaptchaTicketIn(await PressAsync(services, gateway, "4103", JoinGateButtons.GetIn)));

        services.Clock.Advance(CaptchaTickets.Lifetime);
        var reply = await PressAsync(services, gateway, "4103", JoinGateButtons.GetIn);

        Assert.Null(CaptchaTicketIn(reply));
        Assert.Equal(JoinGate.AskStaff, Assert.Single(reply.Embeds).Description);
    }

    [Fact]
    public async Task OnceTheCaptchaIsDone_ThereIsNoLink()
    {
        await using var services = await SetUpAsync(_db, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4104");
        await SolveAsync(services, "4104");

        var reply = await PressAsync(services, gateway, "4104", JoinGateButtons.GetIn);

        Assert.Equal("Done", CaptchaLine(reply));
        Assert.Null(CaptchaTicketIn(reply));
    }

    [Theory]
    [InlineData("step off")]
    [InlineData("no address")]
    [InlineData("no site key")]
    public async Task WithoutTheCaptchaStepSetUp_ThereIsNoLink(string missing)
    {
        await using var services = await SetUpAsync(_db, more: s =>
        {
            AsksForCaptcha(s);

            if (missing == "step off")
                s.DiscordGateNeedsCaptcha = false;
            else if (missing == "no address")
                s.PublicAddress = null;
            else
                s.DiscordGateTurnstileSiteKey = null;
        });
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4105");

        var reply = await PressAsync(services, gateway, "4105", JoinGateButtons.GetIn);

        Assert.Null(CaptchaTicketIn(reply));
        Assert.Equal(0, (await EntryAsync(services, "4105")).CaptchaTickets);
    }

    [Fact]
    public async Task InWatchOnly_NobodyIsGivenALink()
    {
        await using var services = await SetUpAsync(_db, DiscordGateModes.Watch, more: AsksForCaptcha);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "4106");

        var reply = await PressAsync(services, gateway, "4106", JoinGateButtons.GetIn);

        Assert.Equal(JoinGate.GateOff, reply.Text);
        Assert.Null(reply.Links);
    }

    [Theory]
    [InlineData("https://modbot.example", "https://modbot.example/verify#abc")]
    [InlineData(" https://modbot.example/ ", "https://modbot.example/verify#abc")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TheCaptchaPagesAddress_PutsTheTicketAfterTheHash(string? publicAddress, string? page)
        => Assert.Equal(page, CaptchaTickets.PageFor(publicAddress, "abc"));

    [Theory]
    [InlineData(0.5, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(90, 2)]
    public void TimeCounts_InWholeMinutes_AtMostTwoAPass(double minutesSince, int counted)
    {
        var start = new DateTimeOffset(2026, 9, 13, 12, 0, 0, TimeSpan.Zero);
        var entry = new DiscordGateEntry { LastCountedAt = start };

        JoinGate.CountTime(entry, start.AddMinutes(minutesSince), counts: true);

        Assert.Equal(counted, entry.MinutesCounted);
    }

    [Fact]
    public void TimeThatDoesNotCount_StartsTheClockAgain()
    {
        var start = new DateTimeOffset(2026, 9, 13, 12, 0, 0, TimeSpan.Zero);
        var entry = new DiscordGateEntry { LastCountedAt = start };

        JoinGate.CountTime(entry, start.AddMinutes(10), counts: false);

        Assert.Equal(0, entry.MinutesCounted);
        Assert.Equal(start.AddMinutes(10), entry.LastCountedAt);
    }

    private const string Lock = "810";

    private static void LockRoleOnly(Settings s)
    {
        s.DiscordGateMemberRoleId = null;
        s.DiscordGateLockRoleId = Lock;
    }

    private static void BothRoles(Settings s) => s.DiscordGateLockRoleId = Lock;

    [Fact]
    public async Task WithOnlyALockRole_APassTakesItAway_AndClosesTheRowAsPassed()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnly);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3001", Lock);
        await PressAsync(services, gateway, "3001", JoinGateButtons.GetIn);

        var reply = await PressAsync(services, gateway, "3001", JoinGateButtons.Agree);

        Assert.Equal(JoinGate.YoureIn, reply.Text);
        var change = Assert.Single(gateway.RoleChanges);
        Assert.False(change.Added);
        Assert.Equal(Lock, change.RoleId);
        Assert.Contains(JoinGate.PassedReason, gateway.RoleReasons);
        Assert.Equal(DiscordGateOutcomes.Passed, (await EntryAsync(services, "3001")).Outcome);
        Assert.Single(await services.FactsOfTypeAsync(FactType.DiscordGatePassed, Ct));
    }

    [Fact]
    public async Task WithBothRoles_APassGivesTheMemberRole_AndTakesTheLockRoleAway()
    {
        await using var services = await SetUpAsync(_db, more: BothRoles);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3002", Lock);
        await PressAsync(services, gateway, "3002", JoinGateButtons.GetIn);

        await PressAsync(services, gateway, "3002", JoinGateButtons.Agree);

        Assert.Equal(2, gateway.RoleChanges.Count);
        Assert.Contains(gateway.RoleChanges, c => c.Added && c.RoleId == Role);
        Assert.Contains(gateway.RoleChanges, c => !c.Added && c.RoleId == Lock);
        Assert.Equal(DiscordGateOutcomes.Passed, (await EntryAsync(services, "3002")).Outcome);
    }

    [Fact]
    public async Task WithNoLockRole_APassOnlyGivesTheMemberRole()
    {
        await using var services = await SetUpAsync(_db);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3003");
        await PressAsync(services, gateway, "3003", JoinGateButtons.GetIn);

        await PressAsync(services, gateway, "3003", JoinGateButtons.Agree);

        var change = Assert.Single(gateway.RoleChanges);
        Assert.True(change.Added);
        Assert.Equal(Role, change.RoleId);
    }

    [Fact]
    public async Task APassTheBotCannotTakeTheLockRoleOn_IsNotRecordedAsPassed()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnly);
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };
        await JoinAsync(services, gateway, "3004", Lock);
        await PressAsync(services, gateway, "3004", JoinGateButtons.GetIn);

        await PressAsync(services, gateway, "3004", JoinGateButtons.Agree);

        var entry = await EntryAsync(services, "3004");
        Assert.NotEqual(DiscordGateOutcomes.Passed, entry.Outcome);
        Assert.Contains("lock role", entry.Problem);
    }

    [Fact]
    public async Task SomebodyStillHoldingTheLockRole_IsRemovedAtTheEnd()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: LockRoleOnly);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3005", Lock);
        gateway.LiveMembers["3005"] = new DiscordMemberSnapshot("3005", "newcomer", "newcomer", null, false, null, [Lock], null);

        await MinutesAsync(services, gateway, 45);

        var removal = Assert.Single(gateway.Moderation);
        Assert.Equal("3005", removal.UserId);
    }

    [Fact]
    public async Task SomebodyWhoseLockRoleWasTakenAwayInDiscord_IsLetInNotRemoved()
    {
        await using var services = await SetUpAsync(_db, removeAfter: 30, more: LockRoleOnly);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3006", Lock);
        gateway.LiveMembers["3006"] = new DiscordMemberSnapshot("3006", "newcomer", "newcomer", null, false, null, [], null);

        await MinutesAsync(services, gateway, 45);

        Assert.Empty(gateway.Moderation);
        Assert.Equal(DiscordGateOutcomes.LetInInDiscord, (await EntryAsync(services, "3006")).Outcome);
    }

    [Fact]
    public async Task WithTheSwitchOn_ANewMemberIsGivenTheLockRole()
    {
        await using var services = await SetUpAsync(_db, more: s =>
        {
            BothRoles(s);
            s.DiscordGatePutsOnLockRole = true;
        });
        var gateway = new FakeGateway();

        Assert.True(await JoinAsync(services, gateway, "3007"));

        var change = Assert.Single(gateway.RoleChanges);
        Assert.True(change.Added);
        Assert.Equal(Lock, change.RoleId);
        Assert.Contains(JoinGate.LockedReason, gateway.RoleReasons);
    }

    [Fact]
    public async Task WithTheSwitchOff_ANewMemberIsNotGivenTheLockRole()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnly);
        var gateway = new FakeGateway();

        await JoinAsync(services, gateway, "3008");

        Assert.Empty(gateway.RoleChanges);
    }

    [Fact]
    public async Task WithTheSwitchOn_ANewMemberWhoAlreadyHoldsTheLockRoleIsNotGivenItAgain()
    {
        await using var services = await SetUpAsync(_db, more: s =>
        {
            LockRoleOnly(s);
            s.DiscordGatePutsOnLockRole = true;
        });
        var gateway = new FakeGateway();

        await JoinAsync(services, gateway, "3009", Lock);

        Assert.Empty(gateway.RoleChanges);
    }

    [Fact]
    public async Task InWatchOnly_TheLockRoleIsNotPutOn()
    {
        await using var services = await SetUpAsync(_db, DiscordGateModes.Watch, more: s =>
        {
            BothRoles(s);
            s.DiscordGatePutsOnLockRole = true;
        });
        var gateway = new FakeGateway();

        await JoinAsync(services, gateway, "3010");

        Assert.Empty(gateway.RoleChanges);
    }

    private static void LockRoleOnlyPutOn(Settings s)
    {
        LockRoleOnly(s);
        s.DiscordGatePutsOnLockRole = true;
    }

    /// <summary>The stored member list's row for somebody, with these role ids (a JSON list).</summary>
    private static async Task StoreMemberAsync(TestServices services, string userId, string roles)
    {
        await using var db = services.Database.NewContext();
        var now = services.Clock.UtcNow;
        var member = await db.DiscordMembers.FirstOrDefaultAsync(m => m.GuildId == Guild && m.UserId == userId, Ct);

        if (member is null)
        {
            db.DiscordMembers.Add(new DiscordMember
            {
                GuildId = Guild,
                UserId = userId,
                Username = "newcomer",
                DisplayName = "newcomer",
                Roles = roles,
                FirstSeenAt = now,
                JoinedAt = now,
                UpdatedAt = now,
            });
        }
        else
        {
            member.Roles = roles;
            member.UpdatedAt = now;
        }

        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task WithTheSwitchOn_ALockRoleThatCouldNotBePutOn_IsNotAPass_AndIsTriedAgainAfterTheHold()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnlyPutOn);
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };
        await JoinAsync(services, gateway, "3011");
        await StoreMemberAsync(services, "3011", "[]");
        Assert.Equal(1, gateway.RoleReasons.Count(r => r == JoinGate.LockedReason));

        // Well past the settling time: no lock role on them, but it never went on, so not let in.
        await MinutesAsync(services, gateway, 5);

        var entry = await EntryAsync(services, "3011");
        Assert.Null(entry.ClosedAt);
        Assert.Null(entry.Outcome);
        Assert.Contains("lock role", entry.Problem);
        Assert.Contains("Missing Permissions", entry.Problem);
        Assert.Empty(await services.FactsOfTypeAsync(FactType.DiscordGateLetIn, Ct));

        // Not asked again inside the hold for refused role changes, asked once it has passed.
        Assert.Equal(1, gateway.RoleReasons.Count(r => r == JoinGate.LockedReason));
        await MinutesAsync(services, gateway, 6);
        Assert.Equal(2, gateway.RoleReasons.Count(r => r == JoinGate.LockedReason));
        Assert.Null((await EntryAsync(services, "3011")).ClosedAt);
    }

    [Fact]
    public async Task WithTheSwitchOn_ALockRoleThatGoesOnAtALaterPass_ThenLetsTheGateWorkNormally()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnlyPutOn);
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };
        await JoinAsync(services, gateway, "3012");
        await StoreMemberAsync(services, "3012", "[]");

        await MinutesAsync(services, gateway, 9);
        gateway.RoleError = null;
        await MinutesAsync(services, gateway, 1);

        // The retry put it on. The stored list has not caught up yet: that is not a pass either.
        var change = Assert.Single(gateway.RoleChanges);
        Assert.True(change.Added);
        Assert.Equal(Lock, change.RoleId);
        await MinutesAsync(services, gateway, 1);
        var entry = await EntryAsync(services, "3012");
        Assert.Null(entry.ClosedAt);
        Assert.Null(entry.Problem);

        // The list catches up, they press the buttons, and the gate takes the lock role away.
        await StoreMemberAsync(services, "3012", $"[\"{Lock}\"]");
        await PressAsync(services, gateway, "3012", JoinGateButtons.GetIn);
        await PressAsync(services, gateway, "3012", JoinGateButtons.Agree);

        Assert.Contains(gateway.RoleChanges, c => !c.Added && c.RoleId == Lock);
        Assert.Equal(DiscordGateOutcomes.Passed, (await EntryAsync(services, "3012")).Outcome);
    }

    [Fact]
    public async Task WithTheSwitchOff_ANewMemberWithNoLockRole_IsLetInOnceTheSettlingTimeHasPassed()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnly);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3013");
        await StoreMemberAsync(services, "3013", "[]");

        await MinutesAsync(services, gateway, 1);
        Assert.Null((await EntryAsync(services, "3013")).ClosedAt);

        await MinutesAsync(services, gateway, 2);

        Assert.Empty(gateway.RoleChanges);
        Assert.Equal(DiscordGateOutcomes.LetInInDiscord, (await EntryAsync(services, "3013")).Outcome);
    }

    [Fact]
    public async Task WithTheSwitchOn_ALockRoleThatWentOn_ThenTakenAwayByAnotherBot_IsLetIn()
    {
        await using var services = await SetUpAsync(_db, more: LockRoleOnlyPutOn);
        var gateway = new FakeGateway();
        await JoinAsync(services, gateway, "3014");
        await StoreMemberAsync(services, "3014", "[]");

        await MinutesAsync(services, gateway, 3);

        Assert.Equal(DiscordGateOutcomes.LetInInDiscord, (await EntryAsync(services, "3014")).Outcome);
    }

    [Fact]
    public void ThePassAndTheWelcomeShareOneRuleForAlreadyIn()
    {
        var joined = new DateTimeOffset(2026, 9, 13, 12, 0, 0, TimeSpan.Zero);

        // A member role is looked for at once; no lock role counts only after the settling time.
        Assert.True(JoinGate.LetInAlready(Role, null, [Role], joined, joined));
        Assert.False(JoinGate.LetInAlready(null, Lock, [], joined, joined.AddMinutes(1)));
        Assert.True(JoinGate.LetInAlready(null, Lock, [], joined, joined + JoinGate.LockRoleSettle));
        Assert.False(JoinGate.LetInAlready(null, Lock, [Lock], joined, joined.AddHours(1)));
    }

    [Theory]
    [InlineData(Role, null, new[] { Role }, true)]
    [InlineData(Role, null, new string[0], false)]
    [InlineData(Role, Lock, new[] { Lock }, false)]
    [InlineData(Role, Lock, new[] { Role, Lock }, true)]
    [InlineData(null, Lock, new[] { Lock }, false)]
    [InlineData(null, Lock, new string[0], true)]
    [InlineData(null, Lock, new[] { "1" }, true)]
    [InlineData(null, null, new string[0], false)]
    public void LetIn_MeansTheMemberRole_OrNoLockRoleWhenThereIsNoMemberRole(
        string? memberRole, string? lockRole, string[] held, bool letIn)
        => Assert.Equal(letIn, JoinGate.IsLetIn(memberRole, lockRole, held));

    [Fact]
    public void SomebodyStillHoldingTheLockRole_MayBeRemoved_AndWithoutItMayNot()
    {
        var exempt = new JoinGate.Exemptions(null, new HashSet<string>(), new HashSet<string>());
        var holding = new DiscordMemberSnapshot("1", "a", "a", null, false, null, [Lock], null);
        var free = new DiscordMemberSnapshot("2", "b", "b", null, false, null, [], null);

        Assert.True(JoinGate.MayRemove(holding, null, Lock, exempt));
        Assert.False(JoinGate.MayRemove(free, null, Lock, exempt));
        Assert.True(JoinGate.MayRemove(free, Role, Lock, exempt));
    }
}
