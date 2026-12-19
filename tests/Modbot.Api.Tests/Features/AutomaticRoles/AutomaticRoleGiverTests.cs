using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.AutomaticRoles;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.ClipRequests;
using Modbot.Api.Features.Companion.Live;
using Modbot.Core.AutomaticRoles;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Moderation;
using Modbot.TestSupport;
using Modbot.VRChat.Sync;

namespace Modbot.Api.Tests.Features.AutomaticRoles;

/// <summary>
/// Giving and taking the VRChat role of a rule that holds while nobody has banned today ("daily ban
/// cap" of 0), with the group's stored members as the only view of who holds what.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class AutomaticRoleGiverTests
{
    private const string Group = "grp_automatic_roles_test";

    private static readonly DateTimeOffset Noon = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public AutomaticRoleGiverTests(PostgresFixture db) => _db = db;

    /// <summary>Remembers every VRChat call, including the ones it fails.</summary>
    private sealed class FakeVRChat : IVRChatModerationActions
    {
        public List<(string What, string UserId, string RoleId)> Attempts { get; } = [];

        public bool Fails { get; set; }

        public Task<VRChatActionOutcome> BanFromGroupAsync(string userId, string reason, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<VRChatActionOutcome> RemoveFromGroupAsync(string userId, string reason, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<VRChatActionOutcome> UnbanFromGroupAsync(string userId, string reason, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<VRChatActionOutcome> GiveGroupRoleAsync(string userId, string roleId, CancellationToken ct = default)
            => Do("give", userId, roleId);

        public Task<VRChatActionOutcome> TakeGroupRoleAsync(string userId, string roleId, CancellationToken ct = default)
            => Do("take", userId, roleId);

        private Task<VRChatActionOutcome> Do(string what, string userId, string roleId)
        {
            Attempts.Add((what, userId, roleId));
            return Task.FromResult(Fails ? VRChatActionOutcome.Failed("VRChat said no") : VRChatActionOutcome.Ok);
        }
    }

    /// <summary>Remembers every Discord call, and does them all.</summary>
    private sealed class FakeDiscord : IDiscordAutomaticRoleActions
    {
        public List<(string What, string UserId, string RoleId)> Attempts { get; } = [];

        public Task<DiscordAutomaticRoleOutcome> AddRoleAsync(string guildId, string userId, string roleId, string reason, CancellationToken ct = default)
        {
            Attempts.Add(("give", userId, roleId));
            return Task.FromResult(DiscordAutomaticRoleOutcome.Ok);
        }

        public Task<DiscordAutomaticRoleOutcome> RemoveRoleAsync(string guildId, string userId, string roleId, string reason, CancellationToken ct = default)
        {
            Attempts.Add(("take", userId, roleId));
            return Task.FromResult(DiscordAutomaticRoleOutcome.Ok);
        }
    }

    private sealed record Scene(FakeClock Clock, FakeVRChat VRChat, AutomaticRole Rule, ModbotUser Moderator, string Role);

    /// <summary>A clean slate: no rules, grants or group members, and one moderator in the group who holds nothing.</summary>
    private async Task<Scene> StartAsync(CancellationToken ct, bool onTakeBackList = false)
    {
        await using var db = _db.NewContext();
        var clock = new FakeClock(Noon);

        await new EventPartitionMaintainer(db, clock).EnsureAsync(ct);
        await db.AutomaticRoleGrants.ExecuteDeleteAsync(ct);
        await db.AutomaticRoles.ExecuteDeleteAsync(ct);
        await db.GroupMembers.Where(m => m.GroupId == Group).ExecuteDeleteAsync(ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.ManagedGroupId = Group;
        settings.GroupInfoSnapshot = null;
        settings.DiscordGuildId = null;
        await db.SaveChangesAsync(ct);

        var moderator = await TestAccounts.CreateAsync(
            db, $"giver_{Guid.NewGuid():N}", TestAccounts.Password, ModbotPermissions.Ban, linked: true, ct);

        var role = $"grol_{Guid.NewGuid():N}";
        var rule = new AutomaticRole
        {
            Name = "Quiet day",
            VRChatRoleId = role,
            WholeTeam = true,
            DailyBanCap = true,
            DailyBanCapMax = 0,
            TakeBackUserIds = onTakeBackList ? [moderator.Id] : [],
            CreatedAt = Noon,
            UpdatedAt = Noon,
        };
        db.AutomaticRoles.Add(rule);
        await db.SaveChangesAsync(ct);

        return new Scene(clock, new FakeVRChat(), rule, moderator, role);
    }

    private async Task SetRolesAsync(Scene scene, bool holds, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        var member = await db.GroupMembers.SingleOrDefaultAsync(m => m.GroupId == Group && m.UserId == scene.Moderator.VRChatUserId, ct);
        if (member is null)
        {
            member = new GroupMember { GroupId = Group, UserId = scene.Moderator.VRChatUserId!, FirstSeenAt = Noon, LastSeenAt = Noon };
            db.GroupMembers.Add(member);
        }

        member.Roles = holds ? $"[\"{scene.Role}\"]" : "[]";
        await db.SaveChangesAsync(ct);
    }

    private async Task BanAsync(Scene scene, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        db.Events.Add(new ModbotEvent
        {
            Type = FactType.ActionBan,
            OccurredAt = scene.Clock.UtcNow.AddHours(-1),
            ObservedAt = scene.Clock.UtcNow.AddHours(-1),
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = $"usr_banned_{Guid.NewGuid():N}",
            ActorPlatform = FactPlatform.Modbot,
            ActorId = scene.Moderator.Id.ToString(),
            Source = FactSource.Manual,
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task OpenGrantAsync(Scene scene, DateTimeOffset givenAt, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        await new AutomaticRoleGrantStore(db).OpenAsync(
            scene.Rule.Id, scene.Moderator.Id, AutomaticRoleKind.VRChat, scene.Role, givenAt, ct);
    }

    /// <summary>Makes the scene's moderator the owner of the group, as the stored group info says it.</summary>
    private async Task OwnTheGroupAsync(Scene scene, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        var settings = await db.GetSettingsAsync(ct);
        settings.GroupInfoSnapshot = new GroupInfoSnapshot(
            "Test group", null, null, null, null, scene.Moderator.VRChatUserId, null, null, false, 1, 0, []).ToJson();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The group's stored roles say the scene's role holds these permissions (the SDK's names, as stored).</summary>
    private async Task StoreRolePermissionsAsync(Scene scene, string[] permissions, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        var settings = await db.GetSettingsAsync(ct);
        settings.GroupInfoSnapshot = new GroupInfoSnapshot(
            "Test group", null, null, null, null, "usr_somebody_else", null, null, false, 1, 0,
            [new GroupRoleSnapshot(scene.Role, "Moderator", null, 1, false, false, false, false, permissions)]).ToJson();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Puts the scene's moderator at the ban limit: one ban an hour, one made, the second refused and locked.</summary>
    private async Task LockTheModeratorAsync(Scene scene, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        await db.BanLimitBans.ExecuteDeleteAsync(ct);
        await db.BanLimitPeople.ExecuteDeleteAsync(ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BanLimitsOn = true;
        settings.BanLimitsPerHour = 1;
        settings.BanLimitsPerDay = 30;
        await db.SaveChangesAsync(ct);

        var limiter = NewBanLimiter(db, scene);
        var who = new BanLimitWho(scene.Moderator.Id, null, null, scene.Moderator.Username);
        Assert.True((await limiter.ReserveAsync(who, $"giver-{scene.Role}-0", "modbot", ct)).Allowed);
        Assert.False((await limiter.ReserveAsync(who, $"giver-{scene.Role}-1", "modbot", ct)).Allowed);
    }

    private static BanLimiter NewBanLimiter(ModbotContext db, Scene scene)
        => new(
            db,
            new FactWriter(db, scene.Clock),
            new EventPartitionMaintainer(db, scene.Clock),
            scene.Clock,
            new NoDiscordChannelPoster(),
            [],
            NullLogger<BanLimiter>.Instance);

    private async Task RunAsync(
        Scene scene, DateTimeOffset startedAt, CancellationToken ct, IDiscordAutomaticRoleActions? discord = null, bool withBanLimits = false)
    {
        await using var db = _db.NewContext();
        var giver = new AutomaticRoleGiver(
            db,
            scene.Clock,
            new ModeratorFactsGatherer(
                db, scene.Clock, new DeviceLocations(), new CompanionConnections(), new ClipSettingsReports(), new ClipRequestStore(db)),
            new AutomaticRoleGrantStore(db),
            scene.VRChat,
            discord ?? new NoDiscordAutomaticRoleActions(),
            new FactWriter(db, scene.Clock),
            new EventPartitionMaintainer(db, scene.Clock),
            withBanLimits ? NewBanLimiter(db, scene) : null);

        await giver.RunOnceAsync(startedAt, ct);
    }

    private async Task<AutomaticRoleGrant> GrantAsync(Scene scene, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        return await db.AutomaticRoleGrants.AsNoTracking().SingleAsync(g => g.ModbotUserId == scene.Moderator.Id, ct);
    }

    private async Task<int> FactsAsync(Scene scene, string type, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        return await db.Events.CountAsync(e => e.Type == type && e.SubjectId == scene.Moderator.Id.ToString(), ct);
    }

    /// <summary>The one cause row of the one fact of this type about the scene's moderator.</summary>
    private async Task<FactCause> CauseAsync(Scene scene, string type, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        var fact = await db.Events.SingleAsync(e => e.Type == type && e.SubjectId == scene.Moderator.Id.ToString(), ct);
        return await db.FactCauses.SingleAsync(c => c.FactId == fact.Id && c.OccurredAt == fact.OccurredAt, ct);
    }

    private static readonly DateTimeOffset LongAgo = Noon.AddHours(-3);

    [Fact]
    public void ARuleWithNoNameIsCalledRuleForItsRole()
    {
        Assert.Equal("Quiet day", AutomaticRoleGiver.CauseName("Quiet day", "Moderators"));
        Assert.Equal("Rule for Moderators", AutomaticRoleGiver.CauseName(null, "Moderators"));
        Assert.Equal("Rule for Moderators", AutomaticRoleGiver.CauseName("  ", "Moderators"));
    }

    [Fact]
    public async Task AGiveNamesItsRuleInTheAuditLog()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);

        await RunAsync(scene, LongAgo, ct);

        var cause = await CauseAsync(scene, FactType.AutomaticRoleGiven, ct);
        Assert.Equal(CauseFeatures.AutomaticRoles, cause.Feature);
        Assert.Equal(scene.Rule.Id.ToString(), cause.RuleId);
        Assert.Equal("Quiet day", cause.RuleName);
    }

    [Fact]
    public async Task ARuleWithNoNameIsNamedAfterItsRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await using (var db = _db.NewContext())
        {
            await db.AutomaticRoles.Where(r => r.Id == scene.Rule.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, (string?)null), ct);
        }

        await RunAsync(scene, LongAgo, ct);

        // No group info is stored in this scene, so the role has no name to read and its id stands in.
        var cause = await CauseAsync(scene, FactType.AutomaticRoleGiven, ct);
        Assert.Equal(scene.Rule.Id.ToString(), cause.RuleId);
        Assert.Equal($"Rule for {scene.Role}", cause.RuleName);
    }

    [Fact]
    public async Task ATakeNamesTheRuleThatGaveTheRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await BanAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct);

        var cause = await CauseAsync(scene, FactType.AutomaticRoleTaken, ct);
        Assert.Equal(CauseFeatures.AutomaticRoles, cause.Feature);
        Assert.Equal(scene.Rule.Id.ToString(), cause.RuleId);
        Assert.Equal("Quiet day", cause.RuleName);
    }

    [Fact]
    public async Task ATakeForARuleThatWasDeletedKeepsTheRuleIdAndFallsBackToTheRoleName()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await using (var db = _db.NewContext())
        {
            await db.AutomaticRoles.Where(r => r.Id == scene.Rule.Id).ExecuteDeleteAsync(ct);
        }

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("take", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
        var cause = await CauseAsync(scene, FactType.AutomaticRoleTaken, ct);
        Assert.Equal(scene.Rule.Id.ToString(), cause.RuleId);
        Assert.Equal($"Rule for {scene.Role}", cause.RuleName);
    }

    [Fact]
    public async Task ALockedPersonIsNotGivenARoleThatCanBan()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_bans_manage"], ct);
        await LockTheModeratorAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Empty(scene.VRChat.Attempts);
        Assert.Equal(0, await FactsAsync(scene, FactType.AutomaticRoleGiven, ct));
    }

    [Fact]
    public async Task ARoleWithEveryPermissionCountsAsABanRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_all"], ct);
        await LockTheModeratorAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Empty(scene.VRChat.Attempts);
    }

    [Fact]
    public async Task ALockedPersonIsStillGivenARoleThatCannotBan()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_instance_moderate"], ct);
        await LockTheModeratorAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
    }

    [Fact]
    public async Task ALockedPersonIsGivenARoleThatCanBanOnceTheLimitsAreSwitchedOff()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_bans_manage"], ct);
        await LockTheModeratorAsync(scene, ct);
        await using (var db = _db.NewContext())
        {
            (await db.GetSettingsAsync(ct)).BanLimitsOn = false;
            await db.SaveChangesAsync(ct);
        }

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
    }

    [Fact]
    public async Task APersonWhoIsNotLockedIsGivenARoleThatCanBan()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_bans_manage"], ct);
        await using (var db = _db.NewContext())
        {
            await db.BanLimitBans.ExecuteDeleteAsync(ct);
            await db.BanLimitPeople.ExecuteDeleteAsync(ct);
        }

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
    }

    [Fact]
    public async Task TheRoleIsGivenOnceTheLockEnds()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await StoreRolePermissionsAsync(scene, ["group_bans_manage"], ct);
        await LockTheModeratorAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct, withBanLimits: true);
        Assert.Empty(scene.VRChat.Attempts);

        scene.Clock.Advance(TimeSpan.FromMinutes(61));
        await RunAsync(scene, LongAgo, ct, withBanLimits: true);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
    }

    [Fact]
    public async Task GivesTheRoleWhenTheRuleHolds()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
        var grant = await GrantAsync(scene, ct);
        Assert.Equal(scene.Rule.Id, grant.RuleId);
        Assert.Null(grant.TakenAt);
        Assert.Equal(1, await FactsAsync(scene, FactType.AutomaticRoleGiven, ct));
    }

    [Fact]
    public async Task ARoleJustGivenIsNotGivenAgainWhileTheStoredViewLags()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);

        await RunAsync(scene, LongAgo, ct);
        scene.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(scene, LongAgo, ct);

        Assert.Single(scene.VRChat.Attempts);
    }

    [Fact]
    public async Task TakesTheRoleModbotGaveAndRecordsWhy()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await BanAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("take", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
        var grant = await GrantAsync(scene, ct);
        Assert.Equal(Noon, grant.TakenAt);
        Assert.Equal(AutomaticRoleReasons.DailyBanCapReached, grant.TakeReason);
        Assert.Equal(1, await FactsAsync(scene, FactType.AutomaticRoleTaken, ct));
    }

    [Fact]
    public async Task AFailedVRChatCallIsNotRetriedAndStopsVRChatForThePass()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);

        // A second moderator who also needs the role: the pass must not even try for them.
        await using (var db = _db.NewContext())
        {
            var other = await TestAccounts.CreateAsync(
                db, $"giver_{Guid.NewGuid():N}", TestAccounts.Password, ModbotPermissions.Ban, linked: true, ct);
            db.GroupMembers.Add(new GroupMember { GroupId = Group, UserId = other.VRChatUserId!, FirstSeenAt = Noon, LastSeenAt = Noon });
            await db.SaveChangesAsync(ct);
        }

        scene.VRChat.Fails = true;

        await RunAsync(scene, LongAgo, ct);

        Assert.Single(scene.VRChat.Attempts);
        await using var check = _db.NewContext();
        Assert.Empty(await check.AutomaticRoleGrants.ToListAsync(ct));
        Assert.Equal(0, await FactsAsync(scene, FactType.AutomaticRoleGiven, ct));
    }

    [Fact]
    public async Task NothingIsTakenInTheFirstTwoMinutesAfterModbotStarts()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await BanAsync(scene, ct);

        await RunAsync(scene, Noon.AddMinutes(-1), ct);

        Assert.Empty(scene.VRChat.Attempts);
        Assert.Null((await GrantAsync(scene, ct)).TakenAt);
    }

    [Fact]
    public async Task ARoleGivenByHandIsLeftAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await BanAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Empty(scene.VRChat.Attempts);
    }

    [Fact]
    public async Task ARoleGivenByHandIsTakenWhenThePersonIsOnTheTakeBackList()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct, onTakeBackList: true);
        await SetRolesAsync(scene, holds: true, ct);
        await BanAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("take", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
        var grant = await GrantAsync(scene, ct);
        Assert.Equal(Noon, grant.TakenAt);
        Assert.Equal(AutomaticRoleReasons.DailyBanCapReached, grant.TakeReason);
    }

    [Fact]
    public async Task TheRoleIsGivenBackOnlyAMinuteAfterItWasTaken()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await using (var db = _db.NewContext())
        {
            await new AutomaticRoleGrantStore(db).RecordTakeAsync(
                scene.Rule.Id, scene.Moderator.Id, AutomaticRoleKind.VRChat, scene.Role, Noon.AddSeconds(-30), "Test", ct);
        }

        await RunAsync(scene, LongAgo, ct);
        Assert.Empty(scene.VRChat.Attempts);

        scene.Clock.Advance(TimeSpan.FromSeconds(40));
        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("give", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
    }

    [Fact]
    public async Task NoCallIsMadeWhenNothingChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Empty(scene.VRChat.Attempts);
    }

    [Fact]
    public async Task TakesTheRoleFromAnAccountThatWasTurnedOff()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await using (var db = _db.NewContext())
        {
            await db.Users.Where(u => u.Id == scene.Moderator.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true), ct);
        }

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("take", scene.Moderator.VRChatUserId!, scene.Role)], scene.VRChat.Attempts);
        Assert.Equal(AutomaticRoleReasons.AccountTurnedOff, (await GrantAsync(scene, ct)).TakeReason);
    }

    [Fact]
    public async Task TheGroupsOwnerIsGivenNoVRChatRoleWhileAnotherModeratorIs()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await OwnTheGroupAsync(scene, ct);

        // A second moderator who also meets every condition and does not own the group.
        string otherId;
        await using (var db = _db.NewContext())
        {
            var other = await TestAccounts.CreateAsync(
                db, $"giver_{Guid.NewGuid():N}", TestAccounts.Password, ModbotPermissions.Ban, linked: true, ct);
            otherId = other.VRChatUserId!;
            db.GroupMembers.Add(new GroupMember { GroupId = Group, UserId = otherId, FirstSeenAt = Noon, LastSeenAt = Noon });
            await db.SaveChangesAsync(ct);
        }

        await RunAsync(scene, LongAgo, ct);

        Assert.Equal([("give", otherId, scene.Role)], scene.VRChat.Attempts);
        Assert.Equal(0, await FactsAsync(scene, FactType.AutomaticRoleGiven, ct));
    }

    [Fact]
    public async Task NoVRChatRoleIsTakenFromTheGroupsOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct, onTakeBackList: true);
        await SetRolesAsync(scene, holds: true, ct);
        await OpenGrantAsync(scene, Noon.AddHours(-2), ct);
        await BanAsync(scene, ct);
        await OwnTheGroupAsync(scene, ct);

        await RunAsync(scene, LongAgo, ct);

        Assert.Empty(scene.VRChat.Attempts);
        Assert.Null((await GrantAsync(scene, ct)).TakenAt);
    }

    [Fact]
    public async Task TheGroupsOwnerIsStillGivenTheDiscordRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(ct);
        await SetRolesAsync(scene, holds: false, ct);
        await OwnTheGroupAsync(scene, ct);

        const string guild = "automatic_roles_test_guild";
        var discordUserId = $"discord_{Guid.NewGuid():N}";
        var discordRole = $"role_{Guid.NewGuid():N}";
        await using (var db = _db.NewContext())
        {
            var settings = await db.GetSettingsAsync(ct);
            settings.DiscordGuildId = guild;

            var account = await db.Users.SingleAsync(u => u.Id == scene.Moderator.Id, ct);
            account.DiscordUserId = discordUserId;
            account.DiscordVerifiedAt = Noon;

            var rule = await db.AutomaticRoles.SingleAsync(r => r.Id == scene.Rule.Id, ct);
            rule.DiscordRoleId = discordRole;

            db.DiscordMembers.Add(new DiscordMember
            {
                GuildId = guild, UserId = discordUserId, Username = "owner", DisplayName = "Owner", FirstSeenAt = Noon, UpdatedAt = Noon,
            });
            await db.SaveChangesAsync(ct);
        }

        var discord = new FakeDiscord();
        await RunAsync(scene, LongAgo, ct, discord);

        Assert.Empty(scene.VRChat.Attempts);
        Assert.Equal([("give", discordUserId, discordRole)], discord.Attempts);
    }
}
