using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Discord.Tests.Fakes;
using Modbot.TestSupport;

namespace Modbot.Discord.Tests.Sync;

/// <summary>
/// Role sync: the deciding side wins, a pair nobody decides only reports, unlinked members are
/// untouched, and a dry run changes nothing (M5 §3).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class RoleSyncTests
{
    private const string Person = "usr_person";
    private const string Discord = "5001";

    private readonly PostgresFixture _db;

    public RoleSyncTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<TestServices> OnAsync(PostgresFixture db)
        => SyncSetUp.CreateAsync(db, s => s.DiscordRoleSyncOn = true, Ct);

    [Fact]
    public async Task WhenVRChatDecidesTheDiscordRoleFollows()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Given);
        var (added, _, userId, roleId) = Assert.Single(gateway.RoleChanges);
        Assert.True(added);
        Assert.Equal(Discord, userId);
        Assert.Equal(SyncSetUp.DiscordRole, roleId);

        Assert.Empty(services.VRChat.Actions);
        Assert.Single(await services.FactsOfTypeAsync(FactType.CopiedRoleGiven, Ct));
    }

    [Fact]
    public async Task WhenDiscordDecidesTheGroupRoleFollows()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Given);
        var (what, userId, roleId) = Assert.Single(services.VRChat.Actions);
        Assert.Equal("role-given", what);
        Assert.Equal(Person, userId);
        Assert.Equal(SyncSetUp.GroupRole, roleId);

        Assert.Empty(gateway.RoleChanges);
    }

    /// <summary>
    /// The deciding side does not have it, so the mirror loses it. This is the revert §3.1 asks
    /// for, and the fact is how it is reported.
    /// </summary>
    [Fact]
    public async Task ARoleTheDecidingSideDoesNotHaveIsTakenAway()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Taken);
        var (added, _, _, _) = Assert.Single(gateway.RoleChanges);
        Assert.False(added);
        Assert.Single(await services.FactsOfTypeAsync(FactType.CopiedRoleTaken, Ct));
    }

    /// <summary>A copy toward Discord and one toward VRChat both name the pair that asked for them.</summary>
    [Theory]
    [InlineData(RoleSyncDecides.VRChat)]
    [InlineData(RoleSyncDecides.Discord)]
    public async Task ACopyInEitherDirectionNamesThePair(string decides)
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, decides, Ct);

        if (decides == RoleSyncDecides.VRChat)
            await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);
        else
            await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var pass = await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);
        Assert.Equal(1, pass.Given);

        await using var db = services.Database.NewContext();
        var pair = await db.DiscordRolePairs.AsNoTracking().SingleAsync(Ct);

        var cause = Assert.Single(await services.CausesOfTypeAsync(FactType.CopiedRoleGiven, Ct));
        Assert.Equal(CauseFeatures.RoleSync, cause.Feature);
        Assert.Equal(pair.Id.ToString(), cause.RuleId);
        Assert.Equal("Staff and Staff", cause.RuleName);
    }

    [Fact]
    public async Task ATakeNamesThePair()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);
        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        await using var db = services.Database.NewContext();
        var pair = await db.DiscordRolePairs.AsNoTracking().SingleAsync(Ct);

        var cause = Assert.Single(await services.CausesOfTypeAsync(FactType.CopiedRoleTaken, Ct));
        Assert.Equal(CauseFeatures.RoleSync, cause.Feature);
        Assert.Equal(pair.Id.ToString(), cause.RuleId);
        Assert.Equal("Staff and Staff", cause.RuleName);
    }

    [Fact]
    public async Task ADisagreementNamesThePair()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Nobody, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);
        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        await using var db = services.Database.NewContext();
        var pair = await db.DiscordRolePairs.AsNoTracking().SingleAsync(Ct);

        var cause = Assert.Single(await services.CausesOfTypeAsync(FactType.RolesDisagree, Ct));
        Assert.Equal(CauseFeatures.RoleSync, cause.Feature);
        Assert.Equal(pair.Id.ToString(), cause.RuleId);
        Assert.Equal("Staff and Staff", cause.RuleName);
    }

    [Fact]
    public async Task WhenNobodyDecidesNothingChangesAndTheDisagreementIsRecorded()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Nobody, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Disagreed);
        Assert.Equal(0, pass.Given);
        Assert.Equal(0, pass.Taken);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(services.VRChat.Actions);
        Assert.Single(await services.FactsOfTypeAsync(FactType.RolesDisagree, Ct));
    }

    /// <summary>A pair nobody decides says so once, not once a minute forever.</summary>
    [Fact]
    public async Task ADisagreementIsNotRepeatedOnEveryPass()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Nobody, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);
        await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Single(await services.FactsOfTypeAsync(FactType.RolesDisagree, Ct));
    }

    /// <summary>The out of step list says who holds what where, with the pair's rank, and does nothing else.</summary>
    [Fact]
    public async Task OutOfStepListsALinkedPersonWithTheirRank_AndChangesNothing()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct, rank: "Moderator");
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var list = await SyncSetUp.OutOfStepAsync(services, Ct);

        Assert.Equal(1, list.Total);
        var member = Assert.Single(list.Members);
        Assert.Equal("Moderator", member.Rank);
        Assert.Equal(Person, member.VRChatUserId);
        Assert.Equal(Discord, member.DiscordUserId);
        Assert.Equal(SyncPlatforms.VRChat, member.HeldIn);
        Assert.Equal("Staff", member.VRChatRoleName);
        Assert.Equal("Staff", member.DiscordRoleName);

        Assert.Empty(services.VRChat.Actions);
        Assert.Empty(await services.FactsOfTypeAsync(FactType.RolesDisagree, Ct));
        Assert.Empty(await services.FactsOfTypeAsync(FactType.CopiedRoleGiven, Ct));
    }

    [Fact]
    public async Task OutOfStepNamesTheSideThatHoldsTheRole()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Nobody, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var member = Assert.Single((await SyncSetUp.OutOfStepAsync(services, Ct)).Members);

        Assert.Null(member.Rank);
        Assert.Equal(SyncPlatforms.Discord, member.HeldIn);
    }

    /// <summary>Agreement, no link and a pair switched off are none of the list's business.</summary>
    [Fact]
    public async Task OutOfStepIsEmptyWhenEveryoneAgrees_IsNotLinked_OrThePairIsOff()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Nobody, Ct, rank: "Member");
        await SyncSetUp.LinkAsync(
            services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [SyncSetUp.DiscordRole], ct: Ct);
        await SyncSetUp.UnlinkedMemberAsync(services, "6001", [SyncSetUp.DiscordRole], Ct);

        Assert.Equal(0, (await SyncSetUp.OutOfStepAsync(services, Ct)).Total);

        await SyncSetUp.SetServerRolesAsync(services, Discord, [], Ct);
        Assert.Equal(1, (await SyncSetUp.OutOfStepAsync(services, Ct)).Total);

        await using (var db = services.Database.NewContext())
        {
            await db.DiscordRolePairs.ExecuteUpdateAsync(u => u.SetProperty(p => p.Enabled, false), Ct);
        }

        var off = await SyncSetUp.OutOfStepAsync(services, Ct);
        Assert.Equal(0, off.Total);
        Assert.Empty(off.Members);
    }

    [Fact]
    public async Task AMemberWithNoLinkIsNeverTouched()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);

        // They hold the paired Discord role and have no VRChat account tied to them at all. The
        // deciding side says nothing about them, and nothing may be taken away.
        await SyncSetUp.UnlinkedMemberAsync(services, "6001", [SyncSetUp.DiscordRole], Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(services.VRChat.Actions);
    }

    /// <summary>A role nobody paired is not Modbot's business, whoever holds it.</summary>
    [Fact]
    public async Task AnUnpairedRoleIsNeverTouched()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: ["9999"], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    [Fact]
    public async Task ADryRunListsTheChangesAndMakesNone()
    {
        // The switch is off, which is exactly when somebody wants to see what turning it on would
        // do. A dry run answers anyway; only applying is gated on the switch.
        await using var services = await SyncSetUp.CreateAsync(_db, null, Ct);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: false, Ct);

        Assert.Equal(1, pass.Found);
        Assert.Single(pass.Changes);
        Assert.Equal(0, pass.Given);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(services.VRChat.Actions);
        Assert.Empty(await SyncSetUp.CopiesAsync(services, Ct));
        Assert.Empty(await services.FactsOfTypeAsync(FactType.CopiedRoleGiven, Ct));
    }

    [Fact]
    public async Task WithTheSwitchOffNothingIsApplied()
    {
        await using var services = await SyncSetUp.CreateAsync(_db, null, Ct);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    /// <summary>
    /// A role the bot cannot assign is a setup problem named on the pair, not one refusal per
    /// member per pass (M5 §3.3).
    /// </summary>
    [Fact]
    public async Task ARoleTheBotCannotAssignIsReportedOnThePair()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        await using (var db = services.Database.NewContext())
        {
            await db.DiscordRoles
                .Where(r => r.RoleId == SyncSetUp.DiscordRole)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.BotCanAssign, false), Ct);
        }

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Given);
        Assert.NotNull(pass.Problem);
        Assert.Empty(gateway.RoleChanges);

        await using var check = services.Database.NewContext();
        var pair = await check.DiscordRolePairs.AsNoTracking().SingleAsync(Ct);
        Assert.NotNull(pair.Problem);
    }

    /// <summary>
    /// Somebody linked but no longer in the group cannot have a group role mirrored onto them, so
    /// they are skipped rather than refused once a minute forever.
    /// </summary>
    [Fact]
    public async Task SomebodyNoLongerInTheGroupIsSkipped()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: null, inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(services.VRChat.Actions);
    }

    /// <summary>A second pass over a settled deployment does nothing and asks nothing of anybody.</summary>
    [Fact]
    public async Task OnceBothSidesAgreeThePassDoesNothing()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    // ── The group owner's group roles are left alone ───────────────────────────────────────

    private const string Owner = "usr_owner";
    private const string OwnerDiscord = "5009";
    private const string Refused = "Forbidden";

    /// <summary>The group info Modbot has stored, naming <see cref="Owner"/> as the owner.</summary>
    private static Task StoreOwnerAsync(TestServices services)
        => services.ConfigureAsync(s => s.GroupInfoSnapshot = $$"""{"OwnerId":"{{Owner}}"}""", Ct);

    private static async Task<string?> PairProblemAsync(TestServices services)
    {
        await using var db = services.Database.NewContext();
        return (await db.DiscordRolePairs.AsNoTracking().SingleAsync(Ct)).Problem;
    }

    private static async Task SetPairProblemAsync(TestServices services, string problem)
    {
        await using var db = services.Database.NewContext();
        await db.DiscordRolePairs.ExecuteUpdateAsync(u => u.SetProperty(p => p.Problem, problem), Ct);
    }

    /// <summary>The copy record a refused change to somebody's group role leaves.</summary>
    private static async Task RecordRefusalAsync(TestServices services, string vrchatUserId, string error)
    {
        using var scope = services.Scope();
        await scope.ServiceProvider.GetRequiredService<Modbot.Discord.Sync.CopyRecords>().RecordAsync(
            CopyDirections.ToVRChat, CopyKinds.RoleGiven, vrchatUserId, OwnerDiscord, SyncSetUp.GroupRole, false, error, Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheOwnersGroupRoleIsNeitherGivenNorTaken_AndOthersStillAre(bool give)
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);

        IReadOnlyList<string> inGroup = give ? [] : [SyncSetUp.GroupRole];
        IReadOnlyList<string> inServer = give ? [SyncSetUp.DiscordRole] : [];
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup, inServer, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup, inServer, Ct);

        var pass = await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        var (what, userId, _) = Assert.Single(services.VRChat.Actions);
        Assert.Equal(give ? "role-given" : "role-taken", what);
        Assert.Equal(Person, userId);

        Assert.Equal(1, pass.Found);
        Assert.Equal(1, pass.Given + pass.Taken);
        Assert.Equal(0, pass.Left);
        Assert.Null(pass.Problem);
        Assert.Null(await PairProblemAsync(services));
        Assert.True(Assert.Single(pass.Changes, c => c.VRChatUserId == Owner).GroupOwner);
        Assert.False(Assert.Single(pass.Changes, c => c.VRChatUserId == Person).GroupOwner);
        Assert.Equal(Person, Assert.Single(await SyncSetUp.CopiesAsync(services, Ct)).SubjectId);
        Assert.Empty(await services.FactsOfTypeAsync(FactType.CopyFailed, Ct));
        Assert.Single(await services.FactsOfTypeAsync(give ? FactType.CopiedRoleGiven : FactType.CopiedRoleTaken, Ct));
    }

    [Fact]
    public async Task WithNoStoredGroupInfoNobodyIsLeftOut()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var pass = await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        Assert.Equal(1, pass.Given);
        Assert.Equal(Owner, Assert.Single(services.VRChat.Actions).UserId);
        Assert.False(Assert.Single(pass.Changes).GroupOwner);
    }

    [Fact]
    public async Task TheOwnersDiscordRoleStillFollows()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Given);
        Assert.Equal(OwnerDiscord, Assert.Single(gateway.RoleChanges).UserId);
        Assert.False(Assert.Single(pass.Changes).GroupOwner);
    }

    [Fact]
    public async Task ADryRunMarksTheOwnersChangeAndDoesNotCountIt()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);

        var pass = await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: false, Ct);

        Assert.Equal(0, pass.Found);
        Assert.True(Assert.Single(pass.Changes).GroupOwner);
        Assert.Empty(services.VRChat.Actions);
    }

    [Fact]
    public async Task TheOutOfStepListMarksOnlyTheOwner()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var list = await SyncSetUp.OutOfStepAsync(services, Ct);

        Assert.True(Assert.Single(list.Members, m => m.VRChatUserId == Owner).GroupOwner);
        Assert.False(Assert.Single(list.Members, m => m.VRChatUserId == Person).GroupOwner);
    }

    /// <summary>Nothing asks for the owner's change any more, so nothing else would ever clear it.</summary>
    [Fact]
    public async Task TheOwnersOldRefusalIsTakenOffThePair_ButNotByADryRun()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await RecordRefusalAsync(services, Owner, Refused);
        await SetPairProblemAsync(services, Refused);

        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: false, Ct);
        Assert.Equal(Refused, await PairProblemAsync(services));

        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);
        Assert.Null(await PairProblemAsync(services));
    }

    [Fact]
    public async Task ARefusalSomebodyElseMetSinceStaysOnThePair()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await RecordRefusalAsync(services, Owner, Refused);
        services.Clock.Advance(TimeSpan.FromMinutes(1));
        await RecordRefusalAsync(services, Person, Refused);
        await SetPairProblemAsync(services, Refused);

        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        Assert.Equal(Refused, await PairProblemAsync(services));
    }

    [Fact]
    public async Task AProblemThatIsNotTheOwnersRefusalStaysOnThePair()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await RecordRefusalAsync(services, Owner, Refused);
        await SetPairProblemAsync(services, "Missing Permissions");

        await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        Assert.Equal("Missing Permissions", await PairProblemAsync(services));
    }

    [Fact]
    public async Task ARefusalMetInTheSamePassIsKept()
    {
        await using var services = await OnAsync(_db);
        await StoreOwnerAsync(services);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.Discord, Ct);
        await SyncSetUp.LinkAsync(services, Owner, OwnerDiscord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [], inServer: [SyncSetUp.DiscordRole], ct: Ct);
        await RecordRefusalAsync(services, Owner, Refused);
        await SetPairProblemAsync(services, Refused);
        services.VRChat.Error = Refused;

        var pass = await SyncSetUp.RolePassAsync(services, new FakeGateway(), apply: true, Ct);

        Assert.Equal(Refused, pass.Problem);
        Assert.Equal(Refused, await PairProblemAsync(services));
    }

    // ── Unlinking takes back what Modbot gave ──────────────────────────────────────────────

    /// <summary>The Discord role Modbot gave a linked person, held now, with the link since ended.</summary>
    private async Task<(TestServices Services, FakeGateway Gateway)> GaveARoleThenUnlinkedAsync()
    {
        var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [], ct: Ct);

        var gateway = new FakeGateway();
        var first = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);
        Assert.Equal(1, first.Given);

        // Discord now shows them holding it, and then they unlink.
        await SyncSetUp.SetServerRolesAsync(services, Discord, [SyncSetUp.DiscordRole], Ct);
        await SyncSetUp.UnlinkAsync(services, Discord, Ct);

        gateway.RoleChanges.Clear();
        return (services, gateway);
    }

    [Fact]
    public async Task UnlinkingTakesBackTheDiscordRoleModbotGave_AndLeavesTheGroupRoleAlone()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(1, pass.Taken);
        var (added, _, userId, roleId) = Assert.Single(gateway.RoleChanges);
        Assert.False(added);
        Assert.Equal(Discord, userId);
        Assert.Equal(SyncSetUp.DiscordRole, roleId);

        // Option B: the group role stays. They are still in the group.
        Assert.Empty(services.VRChat.Actions);

        var taken = Assert.Single(await services.FactsOfTypeAsync(FactType.CopiedRoleTaken, Ct));
        Assert.Equal("unlinked", System.Text.Json.JsonDocument.Parse(taken.Data ?? "{}").RootElement.GetProperty("because").GetString());
        Assert.Contains("unlinked", gateway.RoleReasons[^1], StringComparison.Ordinal);

        // Recorded like any copy, so the next pass sees the last word is "taken".
        var last = (await SyncSetUp.CopiesAsync(services, Ct))[^1];
        Assert.Equal(CopyKinds.RoleTaken, last.Kind);
        Assert.Equal(CopyDirections.ToDiscord, last.Direction);
    }

    [Fact]
    public async Task ARoleTakenBackIsNotTakenAgainOnTheNextPass()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);
        await SyncSetUp.SetServerRolesAsync(services, Discord, [], Ct);
        gateway.RoleChanges.Clear();

        var again = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, again.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    /// <summary>
    /// A role somebody gave by hand, or that they held before the sync ever ran, is not one Modbot
    /// gave, and is never touched.
    /// </summary>
    [Fact]
    public async Task ARoleModbotNeverGaveIsLeftAloneWhenTheyUnlink()
    {
        await using var services = await OnAsync(_db);
        await SyncSetUp.PairAsync(services, RoleSyncDecides.VRChat, Ct);
        await SyncSetUp.LinkAsync(services, Person, Discord, inGroup: [SyncSetUp.GroupRole], inServer: [SyncSetUp.DiscordRole], ct: Ct);
        await SyncSetUp.UnlinkAsync(services, Discord, Ct);

        var gateway = new FakeGateway();
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    /// <summary>A role Modbot took away since is not Modbot's to take again, whatever was given before.</summary>
    [Fact]
    public async Task ARoleAlreadyTakenBackIsNotTakenAgain()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        using (var scope = services.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<Modbot.Discord.Sync.CopyRecords>().RecordAsync(
                CopyDirections.ToDiscord, CopyKinds.RoleTaken, Discord, Person, SyncSetUp.DiscordRole, true, null, Ct);
        }

        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    /// <summary>Somebody who links again is the ordinary pass's business, not a take-back.</summary>
    [Fact]
    public async Task ARelinkedPersonIsNotTakenFrom()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        await SyncSetUp.RelinkAsync(services, Person, Discord, Ct);

        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        // Group role held, Discord role held: the two sides agree and nothing is asked of anybody.
        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }

    [Fact]
    public async Task ADryRunListsTheTakeBackAndMakesNone()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        var copiesBefore = (await SyncSetUp.CopiesAsync(services, Ct)).Count;
        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: false, Ct);

        Assert.Equal(1, pass.Found);
        var change = Assert.Single(pass.Changes);
        Assert.Equal(CopyKinds.RoleTaken, change.What);
        Assert.Equal(SyncPlatforms.Discord, change.Platform);
        Assert.Equal(Discord, change.DiscordUserId);

        Assert.Empty(gateway.RoleChanges);
        Assert.Equal(copiesBefore, (await SyncSetUp.CopiesAsync(services, Ct)).Count);
        Assert.Empty(await services.FactsOfTypeAsync(FactType.CopiedRoleTaken, Ct));
    }

    /// <summary>Only paired roles count. A pair switched off is not Modbot's business any more.</summary>
    [Fact]
    public async Task APairThatIsSwitchedOffTakesNothingBack()
    {
        var (services, gateway) = await GaveARoleThenUnlinkedAsync();
        await using var owned = services;

        await using (var db = services.Database.NewContext())
        {
            await db.DiscordRolePairs.ExecuteUpdateAsync(u => u.SetProperty(p => p.Enabled, false), Ct);
        }

        var pass = await SyncSetUp.RolePassAsync(services, gateway, apply: true, Ct);

        Assert.Equal(0, pass.Found);
        Assert.Empty(gateway.RoleChanges);
    }
}
