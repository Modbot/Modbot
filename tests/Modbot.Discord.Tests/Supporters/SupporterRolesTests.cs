using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data.Entities;
using Modbot.Core.Supporters;
using Modbot.Discord.Gateway;
using Modbot.Discord.Supporters;
using Modbot.Discord.Tests.Fakes;
using Modbot.Discord.Tests.Sync;
using Modbot.TestSupport;

namespace Modbot.Discord.Tests.Supporters;

/// <summary>
/// The supporter role pass: a paid-up supporter gets the tier's Discord role, and the VRChat group
/// role once their Discord account is linked to a VRChat one; both are taken back the set number of days
/// after the paid month is up (3 to start, 0, or never, per site); and a role Modbot did not give is never taken.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class SupporterRolesTests
{
    private const string Member = "5001";
    private const string VRChatUser = "usr_supporter";

    private readonly PostgresFixture _db;

    public SupporterRolesTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(TestServices Services, Guid SupporterId) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    /// <summary>A supporter who paid <paramref name="paidDaysAgo"/> days ago, on a tier giving both roles.</summary>
    private async Task<Setup> SetUpAsync(
        int paidDaysAgo = 1,
        bool linkVRChat = true,
        string? thanks = "Thanks {name}, {tier}!",
        Action<Settings>? configure = null,
        string provider = SupporterProviders.Kofi)
    {
        var services = await SyncSetUp.CreateAsync(_db, s =>
        {
            s.SupporterThanksText = thanks;
            configure?.Invoke(s);
        }, Ct);
        var now = services.Clock.UtcNow;

        if (linkVRChat)
            await SyncSetUp.LinkAsync(services, VRChatUser, Member, ct: Ct);

        await using var db = services.Database.NewContext();

        var tier = new SupporterTier
        {
            Provider = provider,
            Key = "gold",
            Name = "Gold",
            DiscordRoleId = SyncSetUp.DiscordRole,
            VRChatRoleId = SyncSetUp.GroupRole,
            CreatedAt = now,
        };
        db.SupporterTiers.Add(tier);

        var paidAt = now.AddDays(-paidDaysAgo);
        var supporter = new Supporter
        {
            Provider = provider,
            PayerId = "payer",
            Name = "Sam",
            DiscordUserId = Member,
            TierId = tier.Id,
            State = SupporterStates.Active,
            FirstPaidAt = paidAt,
            LastPaidAt = paidAt,
            PaidThrough = SupporterRules.PaidThrough(paidAt),
            UpdatedAt = now,
        };
        db.Supporters.Add(supporter);

        await db.SaveChangesAsync(Ct);
        return new Setup(services, supporter.Id);
    }

    private static async Task<SupporterPass> PassAsync(TestServices services, FakeGateway gateway)
    {
        using var scope = services.Scope();
        return await scope.ServiceProvider.GetRequiredService<SupporterRoles>().RunAsync(gateway, Ct);
    }

    private static async Task<Supporter> ReadAsync(Setup setup)
    {
        await using var db = setup.Services.Database.NewContext();
        return await db.Supporters.AsNoTracking().SingleAsync(s => s.Id == setup.SupporterId, Ct);
    }

    [Fact]
    public async Task APaidUpSupporterIsGivenBothRoles_AndThankedOnce()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Given);
        var (added, _, userId, roleId) = Assert.Single(gateway.RoleChanges);
        Assert.True(added);
        Assert.Equal(Member, userId);
        Assert.Equal(SyncSetUp.DiscordRole, roleId);
        Assert.Equal(("role-given", VRChatUser, SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
        Assert.Equal("Thanks Sam, Gold!", Assert.Single(gateway.DirectMessages).Text);

        var supporter = await ReadAsync(setup);
        Assert.Equal(SyncSetUp.DiscordRole, supporter.GivenDiscordRoleId);
        Assert.Equal(SyncSetUp.GroupRole, supporter.GivenVRChatRoleId);
        Assert.Equal(VRChatUser, supporter.GivenVRChatUserId);
        Assert.NotNull(supporter.ThanksSentAt);

        // A second pass finds nothing to do.
        var again = await PassAsync(setup.Services, gateway);
        Assert.Equal(0, again.Given + again.Taken + again.Thanked);
        Assert.Single(gateway.RoleChanges);
        Assert.Single(gateway.DirectMessages);
    }

    [Fact]
    public async Task TheRolesAreTakenBackThreeDaysAfterThePaidMonthIsUp()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));

        // Two days after the month: still paid up.
        setup.Services.Clock.UtcNow = through.AddDays(2);
        await PassAsync(setup.Services, gateway);
        Assert.Equal(SupporterStates.Active, (await ReadAsync(setup)).State);
        Assert.Single(gateway.RoleChanges);

        // Three days after: both roles come off.
        setup.Services.Clock.UtcNow = through.AddDays(3);
        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Taken);
        Assert.Contains(gateway.RoleChanges, c => !c.Added && c.UserId == Member && c.RoleId == SyncSetUp.DiscordRole);
        Assert.Contains(setup.Services.VRChat.Actions, a => a == ("role-taken", VRChatUser, SyncSetUp.GroupRole));

        var supporter = await ReadAsync(setup);
        Assert.Equal(SupporterStates.Ended, supporter.State);
        Assert.Null(supporter.GivenDiscordRoleId);
        Assert.Null(supporter.GivenVRChatRoleId);
    }

    [Theory]
    [InlineData(SupporterProviders.Kofi)]
    [InlineData(SupporterProviders.Patreon)]
    public async Task TheRolesAreTakenBackTheSetNumberOfDaysAfterThePaidMonthIsUp(string provider)
    {
        await using var setup = await SetUpAsync(
            configure: s =>
            {
                s.KofiRolesOffDays = 10;
                s.PatreonRolesOffDays = 10;
            },
            provider: provider);
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));

        // Nine days after the month (past the old three): still paid up.
        setup.Services.Clock.UtcNow = through.AddDays(9);
        await PassAsync(setup.Services, gateway);
        Assert.Equal(SupporterStates.Active, (await ReadAsync(setup)).State);
        Assert.Single(gateway.RoleChanges);

        setup.Services.Clock.UtcNow = through.AddDays(10);
        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Taken);
        Assert.Equal(SupporterStates.Ended, (await ReadAsync(setup)).State);
    }

    [Fact]
    public async Task WithZeroDays_TheRolesComeOffWhenThePaidMonthIsUp()
    {
        await using var setup = await SetUpAsync(configure: s => s.KofiRolesOffDays = 0);
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));
        setup.Services.Clock.UtcNow = through;
        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Taken);
        Assert.Equal(SupporterStates.Ended, (await ReadAsync(setup)).State);
    }

    [Theory]
    [InlineData(SupporterProviders.Kofi)]
    [InlineData(SupporterProviders.Patreon)]
    public async Task WithNever_TheSupporterEndsButKeepsTheRolesModbotGave(string provider)
    {
        await using var setup = await SetUpAsync(
            configure: s =>
            {
                s.KofiRolesOffDays = SupporterLimits.RolesNeverOff;
                s.PatreonRolesOffDays = SupporterLimits.RolesNeverOff;
            },
            provider: provider);
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));
        setup.Services.Clock.UtcNow = through.AddDays(400);
        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(0, pass.Taken);
        Assert.Single(gateway.RoleChanges);
        Assert.DoesNotContain(setup.Services.VRChat.Actions, a => a.Item1 == "role-taken");

        var supporter = await ReadAsync(setup);
        Assert.Equal(SupporterStates.Ended, supporter.State);
        Assert.Equal(SyncSetUp.DiscordRole, supporter.GivenDiscordRoleId);
        Assert.Equal(SyncSetUp.GroupRole, supporter.GivenVRChatRoleId);
    }

    [Fact]
    public async Task AKofiSupporterIsNotHeldByPatreonsSetting()
    {
        await using var setup = await SetUpAsync(configure: s => s.PatreonRolesOffDays = SupporterLimits.RolesNeverOff);
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));
        setup.Services.Clock.UtcNow = through.AddDays(3);
        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Taken);
    }

    [Fact]
    public async Task TheVRChatRoleFollowsTheLink()
    {
        await using var setup = await SetUpAsync(linkVRChat: false);
        var gateway = new FakeGateway();

        var first = await PassAsync(setup.Services, gateway);

        Assert.Equal(1, first.Given);
        Assert.Single(gateway.RoleChanges);
        Assert.Empty(setup.Services.VRChat.Actions);

        await SyncSetUp.LinkAsync(setup.Services, VRChatUser, Member, ct: Ct);
        var second = await PassAsync(setup.Services, gateway);

        Assert.Equal(1, second.Given);
        Assert.Single(gateway.RoleChanges);
        Assert.Equal(("role-given", VRChatUser, SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
    }

    [Fact]
    public async Task ASupporterMovedToAnotherAccount_HasTheRoleTakenFromTheOldOne_AndGivenToTheNewOne()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        Assert.Equal(Member, (await ReadAsync(setup)).GivenDiscordUserId);

        const string NewMember = "5002";
        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, NewMember), Ct);
        }

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(2, pass.Taken);
        Assert.Contains(gateway.RoleChanges, c => !c.Added && c.UserId == Member && c.RoleId == SyncSetUp.DiscordRole);
        Assert.Contains(gateway.RoleChanges, c => c.Added && c.UserId == NewMember && c.RoleId == SyncSetUp.DiscordRole);
        var supporter = await ReadAsync(setup);
        Assert.Equal(SyncSetUp.DiscordRole, supporter.GivenDiscordRoleId);
        Assert.Equal(NewMember, supporter.GivenDiscordUserId);

        // The VRChat group role went with the old account's link: taken from that VRChat account, not given again.
        Assert.Contains(setup.Services.VRChat.Actions, a => a == ("role-taken", VRChatUser, SyncSetUp.GroupRole));
        Assert.Null(supporter.GivenVRChatRoleId);

        var again = await PassAsync(setup.Services, gateway);
        Assert.Equal(0, again.Given + again.Taken);
    }

    [Fact]
    public async Task ARoleModbotDidNotGiveIsNeverTaken()
    {
        // Paid long ago and ended, but Modbot never gave anything: it must not remove a role somebody gave by hand.
        await using var setup = await SetUpAsync(paidDaysAgo: 90);
        var gateway = new FakeGateway();

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(0, pass.Taken);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(setup.Services.VRChat.Actions);
        Assert.Equal(SupporterStates.Ended, (await ReadAsync(setup)).State);
    }

    [Fact]
    public async Task ARoleThePersonAlreadyHoldsIsNotRecorded_SoItIsNeverTakenBack()
    {
        // Held already (by hand, or from Ko-fi's own Discord link): Discord's add would say Ok, but Modbot gave nothing.
        await using var setup = await SetUpAsync(linkVRChat: false);
        await SyncSetUp.LinkAsync(setup.Services, VRChatUser, Member, [SyncSetUp.GroupRole], [SyncSetUp.DiscordRole], Ct);
        var gateway = new FakeGateway();

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(0, pass.Given);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(setup.Services.VRChat.Actions);
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenDiscordRoleId);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.GivenVRChatUserId);

        // The month runs out: nothing was given, so nothing is taken.
        setup.Services.Clock.Advance(TimeSpan.FromDays(90));
        var later = await PassAsync(setup.Services, gateway);
        Assert.Equal(0, later.Taken);
        Assert.Empty(gateway.RoleChanges);
        Assert.Empty(setup.Services.VRChat.Actions);
        Assert.Equal(SupporterStates.Ended, (await ReadAsync(setup)).State);
    }

    [Fact]
    public async Task ARoleHeldByHandIsGivenOnceItIsGone()
    {
        await using var setup = await SetUpAsync(linkVRChat: false);
        await SyncSetUp.LinkAsync(setup.Services, VRChatUser, Member, [], [SyncSetUp.DiscordRole], Ct);
        var gateway = new FakeGateway();

        await PassAsync(setup.Services, gateway);
        Assert.Empty(gateway.RoleChanges);

        await SyncSetUp.SetServerRolesAsync(setup.Services, Member, [], Ct);
        await PassAsync(setup.Services, gateway);

        Assert.Equal(SyncSetUp.DiscordRole, (await ReadAsync(setup)).GivenDiscordRoleId);
        Assert.Single(gateway.RoleChanges);
    }

    [Fact]
    public async Task ASupporterWithNoDiscordAccountIsEndedWhenTheMonthRunsOut()
    {
        await using var setup = await SetUpAsync(paidDaysAgo: 90);
        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, (string?)null), Ct);
        }

        await PassAsync(setup.Services, new FakeGateway());

        Assert.Equal(SupporterStates.Ended, (await ReadAsync(setup)).State);
    }

    [Fact]
    public async Task ASupporterWhoseDiscordAccountWasCleared_HasTheVRChatRoleTakenBack_AndTheRecordsCleared()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        Assert.NotNull((await ReadAsync(setup)).GivenVRChatRoleId);

        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, (string?)null), Ct);
        }

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(1, pass.Taken);
        Assert.Contains(setup.Services.VRChat.Actions, a => a == ("role-taken", VRChatUser, SyncSetUp.GroupRole));
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenDiscordRoleId);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.GivenVRChatUserId);

        // Nothing is left on record, so the next pass has nothing to do.
        var again = await PassAsync(setup.Services, gateway);
        Assert.Equal(0, again.Taken);
    }

    [Fact]
    public async Task AVRChatRefusalForAClearedSupporter_KeepsTheRecord_AndIsTriedAgainLater()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, (string?)null), Ct);
        }

        setup.Services.VRChat.Error = "Not allowed";
        await PassAsync(setup.Services, gateway);

        var refused = await ReadAsync(setup);
        Assert.Equal(SyncSetUp.GroupRole, refused.GivenVRChatRoleId);
        Assert.Equal("Not allowed", refused.Problem);
        Assert.NotNull(refused.TryAgainAt);

        setup.Services.VRChat.Error = null;
        setup.Services.Clock.Advance(SupporterRoles.TryAgainAfter + TimeSpan.FromMinutes(1));
        await PassAsync(setup.Services, gateway);

        Assert.Null((await ReadAsync(setup)).GivenVRChatRoleId);
    }

    [Fact]
    public async Task ARefusedRoleIsShownOnTheSupporter_AndNotTriedAgainAtOnce()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };

        await PassAsync(setup.Services, gateway);

        var supporter = await ReadAsync(setup);
        Assert.NotNull(supporter.Problem);
        Assert.NotNull(supporter.TryAgainAt);
        Assert.Null(supporter.GivenDiscordRoleId);

        gateway.RoleError = null;
        var soon = await PassAsync(setup.Services, gateway);
        Assert.Equal(0, soon.Given);

        setup.Services.Clock.Advance(SupporterRoles.TryAgainAfter + TimeSpan.FromMinutes(1));
        var later = await PassAsync(setup.Services, gateway);
        Assert.Equal(2, later.Given);
        Assert.Null((await ReadAsync(setup)).Problem);
    }

    // ── The audit log ──────────────────────────────────────────────────────────────────────

    private static JsonElement Payload(ModbotEvent fact) => JsonDocument.Parse(fact.Data).RootElement;

    private static async Task<Guid> TierIdAsync(Setup setup)
    {
        await using var db = setup.Services.Database.NewContext();
        return await db.SupporterTiers.AsNoTracking().Select(t => t.Id).SingleAsync(Ct);
    }

    private static async Task<IReadOnlyList<ModbotEvent>> RoleFactsAsync(Setup setup)
    {
        var given = await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleGiven, Ct);
        var taken = await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleTaken, Ct);
        return [.. given, .. taken];
    }

    [Fact]
    public async Task AGiveOnEachPlatformIsWritten_WithTheTierAsItsCause()
    {
        await using var setup = await SetUpAsync();

        await PassAsync(setup.Services, new FakeGateway());

        var tierId = await TierIdAsync(setup);
        var facts = await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleGiven, Ct);
        Assert.Equal(2, facts.Count);

        var discord = Assert.Single(facts, f => Payload(f).GetProperty("platform").GetString() == "Discord");
        Assert.Equal(FactPlatform.Discord, discord.SubjectPlatform);
        Assert.Equal(Member, discord.SubjectId);
        Assert.Null(discord.ActorId);
        var discordData = Payload(discord);
        Assert.Equal(SyncSetUp.DiscordRole, discordData.GetProperty("roleId").GetString());
        Assert.Equal("Staff", discordData.GetProperty("roleName").GetString());
        Assert.Equal(tierId.ToString(), discordData.GetProperty("tierId").GetString());
        Assert.False(discordData.TryGetProperty("vrchatUserId", out _));

        var vrchat = Assert.Single(facts, f => Payload(f).GetProperty("platform").GetString() == "VRChat");
        Assert.Equal(FactPlatform.Discord, vrchat.SubjectPlatform);
        Assert.Equal(Member, vrchat.SubjectId);
        var vrchatData = Payload(vrchat);
        Assert.Equal(SyncSetUp.GroupRole, vrchatData.GetProperty("roleId").GetString());
        Assert.Equal(VRChatUser, vrchatData.GetProperty("vrchatUserId").GetString());
        Assert.Equal(tierId.ToString(), vrchatData.GetProperty("tierId").GetString());

        var causes = await setup.Services.CausesOfTypeAsync(FactType.SupporterRoleGiven, Ct);
        Assert.Equal(2, causes.Count);
        Assert.All(causes, c =>
        {
            Assert.Equal(CauseFeatures.Supporters, c.Feature);
            Assert.Equal(tierId.ToString(), c.RuleId);
            Assert.Equal("Gold", c.RuleName);
        });
    }

    [Fact]
    public async Task ATakeOnEachPlatformIsWritten_WithTheTierAsItsCause()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));
        setup.Services.Clock.UtcNow = through.AddDays(3);
        await PassAsync(setup.Services, gateway);

        var tierId = await TierIdAsync(setup);
        var facts = await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleTaken, Ct);
        Assert.Equal(2, facts.Count);
        Assert.All(facts, f => Assert.Equal(Member, f.SubjectId));

        var discordData = Payload(Assert.Single(facts, f => Payload(f).GetProperty("platform").GetString() == "Discord"));
        Assert.Equal(SyncSetUp.DiscordRole, discordData.GetProperty("roleId").GetString());

        var vrchatData = Payload(Assert.Single(facts, f => Payload(f).GetProperty("platform").GetString() == "VRChat"));
        Assert.Equal(SyncSetUp.GroupRole, vrchatData.GetProperty("roleId").GetString());
        Assert.Equal(VRChatUser, vrchatData.GetProperty("vrchatUserId").GetString());

        var causes = await setup.Services.CausesOfTypeAsync(FactType.SupporterRoleTaken, Ct);
        Assert.Equal(2, causes.Count);
        Assert.All(causes, c =>
        {
            Assert.Equal(CauseFeatures.Supporters, c.Feature);
            Assert.Equal(tierId.ToString(), c.RuleId);
            Assert.Equal("Gold", c.RuleName);
        });
    }

    [Fact]
    public async Task ATakeForASupporterWithNoDiscordAccountIsWrittenOnTheVRChatAccount()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, (string?)null), Ct);
        }

        await PassAsync(setup.Services, gateway);

        var fact = Assert.Single(await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleTaken, Ct));
        Assert.Equal(FactPlatform.VRChat, fact.SubjectPlatform);
        Assert.Equal(VRChatUser, fact.SubjectId);
        Assert.Equal("VRChat", Payload(fact).GetProperty("platform").GetString());
        Assert.Equal("Gold", Assert.Single(await setup.Services.CausesOfTypeAsync(FactType.SupporterRoleTaken, Ct)).RuleName);
    }

    [Fact]
    public async Task ARefusedDiscordCallWritesNothing()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway { RoleError = "Missing Permissions" };

        await PassAsync(setup.Services, gateway);

        Assert.Empty(await RoleFactsAsync(setup));
    }

    [Fact]
    public async Task ARefusedVRChatCallWritesNothing_AndTheDiscordRoleStillIs()
    {
        await using var setup = await SetUpAsync();
        setup.Services.VRChat.Error = "Not allowed";

        await PassAsync(setup.Services, new FakeGateway());

        var fact = Assert.Single(await RoleFactsAsync(setup));
        Assert.Equal(FactType.SupporterRoleGiven, fact.Type);
        Assert.Equal("Discord", Payload(fact).GetProperty("platform").GetString());
    }

    [Fact]
    public async Task ARefusedTakeWritesNothing()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        setup.Services.VRChat.Error = "Not allowed";
        gateway.RoleError = "Missing Permissions";
        var through = SupporterRules.PaidThrough(setup.Services.Clock.UtcNow.AddDays(-1));
        setup.Services.Clock.UtcNow = through.AddDays(3);
        await PassAsync(setup.Services, gateway);

        Assert.Empty(await setup.Services.FactsOfTypeAsync(FactType.SupporterRoleTaken, Ct));
    }

    // ── The group owner's group roles are left alone ───────────────────────────────────────

    /// <summary>The group info Modbot has stored, naming <paramref name="ownerId"/> as the owner.</summary>
    private static Task StoreOwnerAsync(TestServices services, string ownerId)
        => services.ConfigureAsync(s => s.GroupInfoSnapshot = $$"""{"OwnerId":"{{ownerId}}"}""", Ct);

    /// <summary>The supporter's Discord account, linked to a different VRChat account from now on.</summary>
    private static async Task LinkToAsync(Setup setup, string vrchatUserId)
    {
        await SyncSetUp.UnlinkAsync(setup.Services, Member, Ct);
        await SyncSetUp.RelinkAsync(setup.Services, vrchatUserId, Member, Ct);
    }

    [Fact]
    public async Task TheOwnerIsNotGivenTheVRChatRole_AndEverythingElseGoesOn()
    {
        await using var setup = await SetUpAsync();
        await StoreOwnerAsync(setup.Services, VRChatUser);
        var gateway = new FakeGateway();

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(1, pass.Given);
        Assert.Empty(setup.Services.VRChat.Actions);
        Assert.Single(gateway.RoleChanges);
        Assert.Single(gateway.DirectMessages);
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.GivenVRChatUserId);
        Assert.Null(supporter.Problem);
        Assert.Null(supporter.TryAgainAt);
    }

    [Fact]
    public async Task TheOwnerIsSkipped_SoNoVRChatRowIsWritten()
    {
        await using var setup = await SetUpAsync();
        await StoreOwnerAsync(setup.Services, VRChatUser);

        await PassAsync(setup.Services, new FakeGateway());

        var fact = Assert.Single(await RoleFactsAsync(setup));
        Assert.Equal("Discord", Payload(fact).GetProperty("platform").GetString());
    }

    [Fact]
    public async Task SomebodyWhoIsNotTheOwnerIsStillGivenTheVRChatRole()
    {
        await using var setup = await SetUpAsync();
        await StoreOwnerAsync(setup.Services, "usr_owner");

        await PassAsync(setup.Services, new FakeGateway());

        Assert.Equal(("role-given", VRChatUser, SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
    }

    [Fact]
    public async Task TheRecordOfARoleStillWantedOnTheOwnerIsKept_AndTakenBackIfTheOwnerChanges()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.VRChat.Actions.Clear();

        await PassAsync(setup.Services, gateway);

        Assert.Empty(setup.Services.VRChat.Actions);
        Assert.Equal(SyncSetUp.GroupRole, (await ReadAsync(setup)).GivenVRChatRoleId);

        await StoreOwnerAsync(setup.Services, "usr_owner");
        setup.Services.Clock.Advance(TimeSpan.FromDays(90));
        await PassAsync(setup.Services, gateway);

        Assert.Equal(("role-taken", VRChatUser, SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
        Assert.Null((await ReadAsync(setup)).GivenVRChatRoleId);
    }

    [Fact]
    public async Task ARoleNoLongerWantedOnTheOwnerIsForgotten_WithoutAskingVRChat()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.VRChat.Actions.Clear();
        setup.Services.Clock.Advance(TimeSpan.FromDays(90));

        var pass = await PassAsync(setup.Services, gateway);

        Assert.Equal(1, pass.Taken);
        Assert.Contains(gateway.RoleChanges, c => !c.Added && c.UserId == Member);
        Assert.Empty(setup.Services.VRChat.Actions);
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.GivenVRChatUserId);
        Assert.Null(supporter.Problem);
        Assert.Null(supporter.TryAgainAt);
    }

    [Fact]
    public async Task ForgettingTheOwnersRoleLetsItBeGivenToAnotherAccount()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.VRChat.Actions.Clear();
        await LinkToAsync(setup, "usr_second");

        await PassAsync(setup.Services, gateway);

        Assert.Equal(("role-given", "usr_second", SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
        Assert.Equal("usr_second", (await ReadAsync(setup)).GivenVRChatUserId);
    }

    [Fact]
    public async Task MovingToTheOwnersAccountStillTakesTheRoleFromTheOtherOne()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        await StoreOwnerAsync(setup.Services, "usr_owner");
        setup.Services.VRChat.Actions.Clear();
        await LinkToAsync(setup, "usr_owner");

        await PassAsync(setup.Services, gateway);

        Assert.Equal(("role-taken", VRChatUser, SyncSetUp.GroupRole), Assert.Single(setup.Services.VRChat.Actions));
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.Problem);
    }

    [Fact]
    public async Task WithNoDiscordAccountARoleRecordedOnTheOwnerIsCleared_WithoutAskingVRChat()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.VRChat.Actions.Clear();

        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(u => u.SetProperty(s => s.DiscordUserId, (string?)null), Ct);
        }

        await PassAsync(setup.Services, gateway);

        Assert.Empty(setup.Services.VRChat.Actions);
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.GivenVRChatRoleId);
        Assert.Null(supporter.GivenVRChatUserId);
        Assert.Null(supporter.Problem);
        Assert.Null(supporter.TryAgainAt);
    }

    /// <summary>VRChat refused before the owner was left out: the refusal goes once the wait is over.</summary>
    [Fact]
    public async Task AnOldRefusalForTheOwnerIsClearedOnceTheWaitIsOver()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway();
        setup.Services.VRChat.Error = "Forbidden";
        await PassAsync(setup.Services, gateway);
        Assert.Equal("Forbidden", (await ReadAsync(setup)).Problem);

        setup.Services.VRChat.Error = null;
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.Clock.Advance(SupporterRoles.TryAgainAfter + TimeSpan.FromMinutes(1));
        await PassAsync(setup.Services, gateway);

        Assert.Empty(setup.Services.VRChat.Actions);
        var supporter = await ReadAsync(setup);
        Assert.Null(supporter.Problem);
        Assert.Null(supporter.TryAgainAt);
    }

    /// <summary>
    /// The take was refused and the same role is then due on that account again: nothing is left to
    /// try, so the refusal goes with the wait.
    /// </summary>
    [Fact]
    public async Task ARefusedTakeIsClearedWhenTheRoleIsDueOnTheOwnerAgain()
    {
        await using var setup = await SetUpAsync();

        // The VRChat role only, so a Discord change cannot be what clears the refusal.
        await using (var db = setup.Services.Database.NewContext())
        {
            await db.SupporterTiers.ExecuteUpdateAsync(u => u.SetProperty(t => t.DiscordRoleId, (string?)null), Ct);
        }

        var gateway = new FakeGateway();
        await PassAsync(setup.Services, gateway);

        setup.Services.VRChat.Error = "Forbidden";
        setup.Services.Clock.Advance(TimeSpan.FromDays(90));
        await PassAsync(setup.Services, gateway);
        Assert.Equal("Forbidden", (await ReadAsync(setup)).Problem);

        var paidThrough = setup.Services.Clock.UtcNow.AddDays(30);
        await using (var db = setup.Services.Database.NewContext())
        {
            await db.Supporters.ExecuteUpdateAsync(
                u => u.SetProperty(s => s.State, SupporterStates.Active).SetProperty(s => s.PaidThrough, paidThrough),
                Ct);
        }

        setup.Services.VRChat.Error = null;
        setup.Services.VRChat.Actions.Clear();
        await StoreOwnerAsync(setup.Services, VRChatUser);
        setup.Services.Clock.Advance(SupporterRoles.TryAgainAfter + TimeSpan.FromMinutes(1));
        await PassAsync(setup.Services, gateway);

        Assert.Empty(setup.Services.VRChat.Actions);
        var supporter = await ReadAsync(setup);
        Assert.Equal(SyncSetUp.GroupRole, supporter.GivenVRChatRoleId);
        Assert.Null(supporter.Problem);
        Assert.Null(supporter.TryAgainAt);
    }

    [Fact]
    public async Task TheNoteThatAThankYouWasNotSentStaysOnTheOwner()
    {
        await using var setup = await SetUpAsync();
        var gateway = new FakeGateway { NextDirectMessageOutcome = DiscordPostOutcome.TooManyRequests("Slow down.") };
        await PassAsync(setup.Services, gateway);

        // The thank-you is tried again and refused; the wait that held it back stays on the row.
        gateway.DirectMessagesClosed = true;
        setup.Services.Clock.Advance(SupporterRoles.TryAgainAfter + TimeSpan.FromMinutes(1));
        await PassAsync(setup.Services, gateway);
        Assert.NotNull((await ReadAsync(setup)).TryAgainAt);

        await StoreOwnerAsync(setup.Services, VRChatUser);
        await PassAsync(setup.Services, gateway);

        var supporter = await ReadAsync(setup);
        Assert.StartsWith("The thank-you was not sent", supporter.Problem, StringComparison.Ordinal);
        Assert.Null(supporter.TryAgainAt);
    }

    [Fact]
    public async Task WithNoThankYouMessageNoneIsSent_AndNobodyIsThankedLaterForOldPayments()
    {
        await using var setup = await SetUpAsync(thanks: null);
        var gateway = new FakeGateway();

        await PassAsync(setup.Services, gateway);

        Assert.Empty(gateway.DirectMessages);
        Assert.NotNull((await ReadAsync(setup)).ThanksSentAt);
    }
}
