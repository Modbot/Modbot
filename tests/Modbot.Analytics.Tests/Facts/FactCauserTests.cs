using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Analytics.Tests.Facts;

/// <summary>
/// VRChat's and Discord's own entries for a role change, and a ban VRChat lists, take the cause of
/// the Modbot fact behind them. Fixtures only: nothing here reads live data.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class FactCauserTests : FactTestBase
{
    private const string Session = "usr_modbot_session";
    private const string Role = "grol_test";

    public FactCauserTests(PostgresFixture db) : base(db) { }

    private async Task SetSessionAsync(string? userId)
    {
        await using var context = Db.NewContext();
        var settings = await context.GetSettingsAsync(TestContext.Current.CancellationToken);
        settings.VRChatSessionUserId = userId;
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<long> WriteAsync(FactRecord fact)
    {
        await using var context = Db.NewContext();
        var result = await NewWriter(context, new FakeClock(Now.AddHours(2))).WriteAsync(fact, TestContext.Current.CancellationToken);
        return result.Id;
    }

    private async Task<List<FactCause>> RowsAsync(long factId)
    {
        await using var context = Db.NewContext();
        return await context.FactCauses.AsNoTracking()
            .Where(c => c.FactId == factId)
            .OrderBy(c => c.Feature).ThenBy(c => c.RuleId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static FactRecord VRChatEntry(
        string person, bool give, DateTimeOffset at, string? actor = Session, FactSource source = FactSource.AuditLog,
        DateTimeOffset? before = null)
        => new()
        {
            Type = give ? FactType.RoleGranted : FactType.RoleRevoked,
            OccurredAt = at,
            OccurredBefore = before,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            ActorPlatform = actor is null ? null : FactPlatform.VRChat,
            ActorId = actor,
            Source = source,
            Data = new JsonObject { ["roleId"] = Role },
        };

    private static FactRecord DiscordEntry(
        string person, bool give, DateTimeOffset at, FactSource source = FactSource.Discord, DateTimeOffset? before = null)
        => new()
        {
            Type = give ? FactType.DiscordRoleGranted : FactType.DiscordRoleRevoked,
            OccurredAt = at,
            OccurredBefore = before,
            SubjectPlatform = FactPlatform.Discord,
            SubjectId = person,
            Source = source,
            Data = new JsonObject { ["roleId"] = Role },
        };

    /// <summary>An automatic role Modbot gave or took in VRChat, with the rule that did it.</summary>
    private static FactRecord AutomaticRole(string person, bool give, DateTimeOffset at, string ruleId, bool withCause = true)
        => new()
        {
            Type = give ? FactType.AutomaticRoleGiven : FactType.AutomaticRoleTaken,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.Modbot,
            Data = new JsonObject
            {
                ["platform"] = "VRChat",
                ["roleId"] = Role,
                ["ruleId"] = ruleId,
                ["ruleName"] = $"Rule {ruleId}",
            },
            CausedBy = withCause ? [new CauseRef(CauseFeatures.AutomaticRoles, ruleId, $"Rule {ruleId}")] : null,
        };

    private async Task AssertCausedAsync(long entryId, long modbotId, string ruleId)
    {
        var rows = await RowsAsync(entryId);

        var row = Assert.Single(rows);
        Assert.Equal(CauseFeatures.AutomaticRoles, row.Feature);
        Assert.Equal(ruleId, row.RuleId);
        Assert.Equal($"Rule {ruleId}", row.RuleName);
        Assert.Equal(modbotId, row.SourceFactId);
    }

    [Fact]
    public async Task AGiveAndATakeFiftyThreeMinutesApart_EachMatchTheirOwnModbotFact()
    {
        await SetSessionAsync(Session);
        var person = UniqueId("usr");

        var given = await WriteAsync(AutomaticRole(person, give: true, Now, "give-rule"));
        var taken = await WriteAsync(AutomaticRole(person, give: false, Now.AddMinutes(53), "take-rule"));

        var granted = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(4)));
        var revoked = await WriteAsync(VRChatEntry(person, give: false, Now.AddMinutes(53).AddSeconds(4)));

        await AssertCausedAsync(granted, given, "give-rule");
        await AssertCausedAsync(revoked, taken, "take-rule");
    }

    [Fact]
    public async Task TwoGivesThreeMinutesApartOnTwoPeople_DoNotCross()
    {
        await SetSessionAsync(Session);
        var first = UniqueId("usr");
        var second = UniqueId("usr");

        var firstFact = await WriteAsync(AutomaticRole(first, give: true, Now, "rule-first"));
        var secondFact = await WriteAsync(AutomaticRole(second, give: true, Now.AddMinutes(3), "rule-second"));

        // The entries come in the other way round, and each person's entry is nearer the other's fact.
        var secondEntry = await WriteAsync(VRChatEntry(second, give: true, Now.AddSeconds(5)));
        var firstEntry = await WriteAsync(VRChatEntry(first, give: true, Now.AddMinutes(3).AddSeconds(5)));

        await AssertCausedAsync(firstEntry, firstFact, "rule-first");
        await AssertCausedAsync(secondEntry, secondFact, "rule-second");
    }

    [Fact]
    public async Task AnEntryThatArrivesBeforeTheModbotFact_AndOneThatArrivesAfter_BothMatch()
    {
        await SetSessionAsync(Session);
        var early = UniqueId("usr");
        var late = UniqueId("usr");

        var entryFirst = await WriteAsync(VRChatEntry(early, give: true, Now.AddSeconds(3)));
        var factSecond = await WriteAsync(AutomaticRole(early, give: true, Now, "rule-early"));

        var factFirst = await WriteAsync(AutomaticRole(late, give: true, Now, "rule-late"));
        var entrySecond = await WriteAsync(VRChatEntry(late, give: true, Now.AddSeconds(3)));

        await AssertCausedAsync(entryFirst, factSecond, "rule-early");
        await AssertCausedAsync(entrySecond, factFirst, "rule-late");
    }

    [Fact]
    public async Task AnAssignByAnotherActor_DoesNotMatch()
    {
        await SetSessionAsync(Session);
        var person = UniqueId("usr");

        await WriteAsync(AutomaticRole(person, give: true, Now, "rule"));
        var byOther = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(3), actor: "usr_somebody_else"));
        var byNobody = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(4), actor: null));

        Assert.Empty(await RowsAsync(byOther));
        Assert.Empty(await RowsAsync(byNobody));
    }

    [Fact]
    public async Task WithNoSessionUserId_NoVRChatEntryMatches()
    {
        await SetSessionAsync(null);

        try
        {
            var person = UniqueId("usr");

            await WriteAsync(AutomaticRole(person, give: true, Now, "rule"));
            var entry = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(3), actor: ""));

            Assert.Empty(await RowsAsync(entry));
        }
        finally
        {
            await SetSessionAsync(Session);
        }
    }

    [Fact]
    public async Task ASyncDiffEntry_NeverMatches()
    {
        await SetSessionAsync(Session);
        var vrchat = UniqueId("usr");
        var discord = UniqueId("dis");

        await WriteAsync(AutomaticRole(vrchat, give: true, Now, "rule-v"));
        await WriteAsync(DiscordRoleFact(discord, give: true, Now, "rule-d"));

        var vrchatDiff = await WriteAsync(VRChatEntry(
            vrchat, give: true, Now.AddSeconds(3), source: FactSource.SyncDiff, before: Now.AddMinutes(1)));
        var discordDiff = await WriteAsync(DiscordEntry(
            discord, give: true, Now.AddSeconds(3), source: FactSource.SyncDiff, before: Now.AddMinutes(1)));

        // A sync diff that carries no window is still not an audit entry, and does not match either.
        var vrchatDiffExact = await WriteAsync(VRChatEntry(vrchat, give: true, Now.AddSeconds(4), source: FactSource.SyncDiff));
        var discordDiffExact = await WriteAsync(DiscordEntry(discord, give: true, Now.AddSeconds(4), source: FactSource.SyncDiff));

        Assert.Empty(await RowsAsync(vrchatDiff));
        Assert.Empty(await RowsAsync(discordDiff));
        Assert.Empty(await RowsAsync(vrchatDiffExact));
        Assert.Empty(await RowsAsync(discordDiffExact));
    }

    /// <summary>A role Modbot gave in Discord (a role menu), about a Discord person.</summary>
    private static FactRecord DiscordRoleFact(string person, bool give, DateTimeOffset at, string menuId)
        => new()
        {
            Type = give ? FactType.RoleMenuRoleGiven : FactType.RoleMenuRoleTaken,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.Discord,
            SubjectId = person,
            Source = FactSource.Modbot,
            Data = new JsonObject { ["menuId"] = menuId, ["menuName"] = $"Menu {menuId}", ["roleId"] = Role },
            CausedBy = [new CauseRef(CauseFeatures.RoleMenus, menuId, $"Menu {menuId}")],
        };

    [Fact]
    public async Task ADiscordEntry_TakesTheCauseOfTheMenuPressBehindIt()
    {
        var person = UniqueId("dis");

        var fact = await WriteAsync(DiscordRoleFact(person, give: true, Now, "menu-1"));
        var entry = await WriteAsync(DiscordEntry(person, give: true, Now.AddSeconds(2)));

        var row = Assert.Single(await RowsAsync(entry));
        Assert.Equal(CauseFeatures.RoleMenus, row.Feature);
        Assert.Equal("menu-1", row.RuleId);
        Assert.Equal(fact, row.SourceFactId);
    }

    [Fact]
    public async Task AModbotFactAboutAModbotUser_IsMatchedByThePersonInItsPayload()
    {
        var person = UniqueId("dis");

        var fact = await WriteAsync(new FactRecord
        {
            Type = FactType.AutomaticRoleGiven,
            OccurredAt = Now,
            SubjectPlatform = FactPlatform.Modbot,
            SubjectId = UniqueId("acct"),
            Source = FactSource.Modbot,
            Data = new JsonObject
            {
                ["platform"] = "discord",
                ["roleId"] = Role,
                ["discordUserId"] = person,
                ["ruleId"] = "rule-x",
                ["ruleName"] = "Rule rule-x",
            },
            CausedBy = [new CauseRef(CauseFeatures.AutomaticRoles, "rule-x", "Rule rule-x")],
        });

        var entry = await WriteAsync(DiscordEntry(person, give: true, Now.AddSeconds(2)));

        await AssertCausedAsync(entry, fact, "rule-x");
    }

    [Fact]
    public async Task AModbotFactIsTakenByOneEntryOnly()
    {
        await SetSessionAsync(Session);
        var person = UniqueId("usr");

        var fact = await WriteAsync(AutomaticRole(person, give: true, Now, "rule"));
        var near = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(3)));
        var far = await WriteAsync(VRChatEntry(person, give: true, Now.AddMinutes(4)));

        await AssertCausedAsync(near, fact, "rule");
        Assert.Empty(await RowsAsync(far));
    }

    [Fact]
    public async Task AGroupRoleChangeThroughModbot_TakesItsEntryAndGivesItNothing()
    {
        await SetSessionAsync(Session);
        var person = UniqueId("usr");

        await WriteAsync(new FactRecord
        {
            Type = FactType.GroupRoleGiven,
            OccurredAt = Now,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.Modbot,
            Data = new JsonObject { ["roleId"] = Role },
        });

        var entry = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(3)));

        Assert.Empty(await RowsAsync(entry));
    }

    [Fact]
    public async Task AnAutoModBanMainEntry_CopiesTheCauseOfItsFollower_InEitherOrder()
    {
        var banFirst = UniqueId("usr");
        var followerFirst = UniqueId("usr");

        var cause = new CauseRef(CauseFeatures.AutoMod, "rule-ban", "Scam links");

        FactRecord Ban(string person, DateTimeOffset at) => new()
        {
            Type = FactType.MemberBanned,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.AuditLog,
        };

        FactRecord Follower(string person, DateTimeOffset at) => new()
        {
            Type = FactType.AutoModGroupBan,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.Modbot,
            Data = new JsonObject { ["rules"] = new JsonArray(new JsonObject { ["ruleId"] = "rule-ban", ["ruleName"] = "Scam links" }) },
            CausedBy = [cause],
        };

        var mainA = await WriteAsync(Ban(banFirst, Now.AddSeconds(2)));
        var followerA = await WriteAsync(Follower(banFirst, Now));

        var followerB = await WriteAsync(Follower(followerFirst, Now));
        var mainB = await WriteAsync(Ban(followerFirst, Now.AddSeconds(2)));

        foreach (var (main, follower) in new[] { (mainA, followerA), (mainB, followerB) })
        {
            var row = Assert.Single(await RowsAsync(main));
            Assert.Equal(CauseFeatures.AutoMod, row.Feature);
            Assert.Equal("rule-ban", row.RuleId);
            Assert.Equal("Scam links", row.RuleName);
            Assert.Equal(follower, row.SourceFactId);
        }
    }

    [Fact]
    public async Task TheRebuild_RunTwice_GivesTheSameRows()
    {
        var ct = TestContext.Current.CancellationToken;
        await SetSessionAsync(Session);
        var person = UniqueId("usr");

        var fact = await WriteAsync(AutomaticRole(person, give: true, Now, "rule"));
        var entry = await WriteAsync(VRChatEntry(person, give: true, Now.AddSeconds(3)));

        // Forget the entry's row, as though the run that found it had never happened.
        await using (var context = Db.NewContext())
            await context.FactCauses.Where(c => c.FactId == entry).ExecuteDeleteAsync(ct);

        Assert.Empty(await RowsAsync(entry));

        await using (var context = Db.NewContext())
            await FactCauser.RebuildAsync(context, Now.AddHours(3), lockKey: null, ct);

        var afterFirst = await RowsAsync(entry);
        await AssertCausedAsync(entry, fact, "rule");

        int second;
        await using (var context = Db.NewContext())
            second = await FactCauser.RebuildAsync(context, Now.AddHours(4), lockKey: null, ct);

        Assert.Equal(0, second);

        var afterSecond = await RowsAsync(entry);
        Assert.Equal(afterFirst.Select(r => (r.FactId, r.Feature, r.RuleId, r.RuleName, r.SourceFactId, r.FoundAt)),
            afterSecond.Select(r => (r.FactId, r.Feature, r.RuleId, r.RuleName, r.SourceFactId, r.FoundAt)));
        Assert.Single(await RowsAsync(fact));
    }

    [Fact]
    public async Task AnOldFactWithARuleNameInItsPayload_GetsItsRowFromTheRebuild()
    {
        var ct = TestContext.Current.CancellationToken;

        // Written before causes existed: the payload names the rule, no row was written.
        var old = await WriteAsync(AutomaticRole(UniqueId("usr"), give: true, Now, "old-rule", withCause: false));
        var nameless = await WriteAsync(new FactRecord
        {
            Type = FactType.AutomaticRoleGiven,
            OccurredAt = Now,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = UniqueId("usr"),
            Source = FactSource.Modbot,
            Data = new JsonObject { ["platform"] = "VRChat", ["roleId"] = Role, ["roleName"] = "Helper", ["ruleId"] = "nameless-rule" },
        });
        var noRule = await WriteAsync(new FactRecord
        {
            Type = FactType.AutomaticRoleGiven,
            OccurredAt = Now,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = UniqueId("usr"),
            Source = FactSource.Modbot,
            Data = new JsonObject { ["platform"] = "VRChat", ["roleId"] = Role },
        });

        Assert.Empty(await RowsAsync(old));

        await using (var context = Db.NewContext())
            await FactCauser.RebuildAsync(context, Now.AddHours(3), lockKey: null, ct);

        var row = Assert.Single(await RowsAsync(old));
        Assert.Equal(CauseFeatures.AutomaticRoles, row.Feature);
        Assert.Equal("old-rule", row.RuleId);
        Assert.Equal("Rule old-rule", row.RuleName);
        Assert.Null(row.SourceFactId);

        Assert.Equal("Rule for Helper", Assert.Single(await RowsAsync(nameless)).RuleName);

        // Nothing is made up where the payload names no rule.
        Assert.Empty(await RowsAsync(noRule));
    }
}
