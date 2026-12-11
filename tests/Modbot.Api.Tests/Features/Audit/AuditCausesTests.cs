using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Audit;

/// <summary>
/// Which automatic feature and rule caused an entry, shown on the log and filtered by on it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class AuditCausesTests
{
    private const string Session = "usr_modbot_session";
    private const string Role = "grol_test";

    private readonly PostgresFixture _db;

    public AuditCausesTests(PostgresFixture db) => _db = db;

    private async Task<ReadSurfaceTestHost> StartAsync(CancellationToken ct)
    {
        var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(ct);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        await context.AutomaticRoles.ExecuteDeleteAsync(ct);

        var settings = await context.GetSettingsAsync(ct);
        settings.VRChatSessionUserId = Session;
        await context.SaveChangesAsync(ct);

        return host;
    }

    private static FactRecord AutomaticRoleGiven(string person, DateTimeOffset at, string ruleId, string ruleName)
        => new()
        {
            Type = FactType.AutomaticRoleGiven,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.Modbot,
            Data = new JsonObject
            {
                ["platform"] = "VRChat",
                ["roleId"] = Role,
                ["ruleId"] = ruleId,
                ["ruleName"] = ruleName,
            },
            CausedBy = [new CauseRef(CauseFeatures.AutomaticRoles, ruleId, ruleName)],
        };

    /// <summary>VRChat's own entry for the same change, made by the account Modbot signs in as.</summary>
    private static FactRecord VRChatRoleGranted(string person, DateTimeOffset at)
        => new()
        {
            Type = FactType.RoleGranted,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            ActorPlatform = FactPlatform.VRChat,
            ActorId = Session,
            Source = FactSource.AuditLog,
            Data = new JsonObject { ["roleId"] = Role },
        };

    private static FactRecord MemberBanned(string person, DateTimeOffset at)
        => new()
        {
            Type = FactType.MemberBanned,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = person,
            Source = FactSource.AuditLog,
        };

    private async Task<Guid> AddRuleAsync(ReadSurfaceTestHost host, string name, CancellationToken ct)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        var rule = new AutomaticRole
        {
            Name = name,
            VRChatRoleId = Role,
            CreatedAt = host.Clock.UtcNow,
            UpdatedAt = host.Clock.UtcNow,
        };

        context.AutomaticRoles.Add(rule);
        await context.SaveChangesAsync(ct);

        return rule.Id;
    }

    [Fact]
    public async Task FilteringByFeature_ReturnsVRChatsEntryAndModbotsFact_AndNothingElse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);
        var ruleId = await AddRuleAsync(host, "Long-time members", ct);

        var at = host.Clock.UtcNow.AddMinutes(-20);
        await host.WriteFactAsync(AutomaticRoleGiven("usr_ada", at, ruleId.ToString(), "Long-time members"), ct);
        await host.WriteFactAsync(VRChatRoleGranted("usr_ada", at.AddSeconds(4)), ct);
        await host.WriteFactAsync(MemberBanned("usr_bob", at.AddMinutes(1)), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var page = await host.GetJsonAsync<AuditPage>("/api/audit?causedBy=automatic-roles&limit=200", cookie, ct);

        Assert.Equal(2, page.Entries.Count);
        Assert.DoesNotContain(page.Entries, e => e.Type == FactType.MemberBanned);

        var entry = Assert.Single(page.Entries, e => e.Type == FactType.RoleGranted);
        Assert.Equal(nameof(FactSource.AuditLog), entry.Source);
        Assert.Equal(Session, entry.ActorId);

        var fact = Assert.Single(page.Entries, e => e.Type == FactType.AutomaticRoleGiven);

        foreach (var shown in new[] { entry, fact })
        {
            var cause = Assert.Single(shown.CausedBy!);
            Assert.Equal(CauseFeatures.AutomaticRoles, cause.Feature);
            Assert.Equal(ruleId.ToString(), cause.RuleId);
            Assert.Equal("Long-time members", cause.RuleName);
            Assert.False(cause.RuleDeleted);
        }
    }

    [Fact]
    public async Task FilteringByRuleId_SurvivesARename_AndShowsTheNewName()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);
        var ruleId = await AddRuleAsync(host, "Old name", ct);
        var otherId = await AddRuleAsync(host, "Some other rule", ct);

        var at = host.Clock.UtcNow.AddMinutes(-20);
        await host.WriteFactAsync(AutomaticRoleGiven("usr_ada", at, ruleId.ToString(), "Old name"), ct);
        await host.WriteFactAsync(AutomaticRoleGiven("usr_bob", at.AddMinutes(1), otherId.ToString(), "Some other rule"), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var url = $"/api/audit?causedBy=automatic-roles&rule={ruleId}&limit=200";

        var before = await host.GetJsonAsync<AuditPage>(url, cookie, ct);
        Assert.Equal("Old name", Assert.Single(Assert.Single(before.Entries).CausedBy!).RuleName);

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var rule = await context.AutomaticRoles.SingleAsync(r => r.Id == ruleId, ct);
            rule.Name = "New name";
            await context.SaveChangesAsync(ct);
        }

        var after = await host.GetJsonAsync<AuditPage>(url, cookie, ct);
        var cause = Assert.Single(Assert.Single(after.Entries).CausedBy!);
        Assert.Equal(ruleId.ToString(), cause.RuleId);
        Assert.Equal("New name", cause.RuleName);
        Assert.False(cause.RuleDeleted);
    }

    [Fact]
    public async Task ADeletedRule_IsMarkedDeleted_AndKeepsTheNameSavedWithTheEntry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);
        var goneId = Guid.NewGuid();

        await host.WriteFactAsync(
            AutomaticRoleGiven("usr_ada", host.Clock.UtcNow.AddMinutes(-20), goneId.ToString(), "Saved name"), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var page = await host.GetJsonAsync<AuditPage>("/api/audit?causedBy=automatic-roles&limit=200", cookie, ct);

        var cause = Assert.Single(Assert.Single(page.Entries).CausedBy!);
        Assert.True(cause.RuleDeleted);
        Assert.Equal("Saved name", cause.RuleName);
        Assert.Equal(goneId.ToString(), cause.RuleId);
    }

    [Fact]
    public async Task AnUnknownFeatureKey_IsDroppedRatherThanRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);

        var at = host.Clock.UtcNow.AddMinutes(-20);
        await host.WriteFactAsync(AutomaticRoleGiven("usr_ada", at, Guid.NewGuid().ToString(), "Rule"), ct);
        await host.WriteFactAsync(MemberBanned("usr_bob", at.AddMinutes(1)), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var page = await host.GetJsonAsync<AuditPage>("/api/audit?causedBy=not-a-feature&limit=200", cookie, ct);

        Assert.Equal(2, page.Entries.Count);
    }

    [Fact]
    public async Task AnEntryTheCallerMayNotRead_StaysHidden_WhenFilteredByItsCause()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);

        await host.WriteFactAsync(
            AutomaticRoleGiven("usr_ada", host.Clock.UtcNow.AddMinutes(-20), Guid.NewGuid().ToString(), "Rule"), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewOperationalLog, ct);
        var page = await host.GetJsonAsync<AuditPage>("/api/audit?causedBy=automatic-roles&limit=200", cookie, ct);

        Assert.Empty(page.Entries);

        var filters = await host.GetJsonAsync<AuditFilters>("/api/audit/filters", cookie, ct);
        Assert.Empty(filters.Causes);
    }

    [Fact]
    public async Task TheFilterList_OffersTheFeatureAndItsRuleUnderTheirCurrentNames()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);
        var ruleId = await AddRuleAsync(host, "Long-time members", ct);

        await host.WriteFactAsync(
            AutomaticRoleGiven("usr_ada", host.Clock.UtcNow.AddMinutes(-20), ruleId.ToString(), "Long-time members"), ct);

        var cookie = await host.SignedInAsync(ModbotPermissions.ViewAuditLog, ct);
        var filters = await host.GetJsonAsync<AuditFilters>("/api/audit/filters", cookie, ct);

        var option = Assert.Single(filters.Causes);
        Assert.Equal(CauseFeatures.AutomaticRoles, option.Feature);
        Assert.Equal(new AuditCauseRule(ruleId.ToString(), "Long-time members"), Assert.Single(option.Rules));
    }

    [Fact]
    public async Task APageOfTwoHundred_TakesTheSameNumberOfQueriesAsAPageOfTwenty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(ct);
        var ruleId = await AddRuleAsync(host, "Long-time members", ct);

        var start = host.Clock.UtcNow.AddHours(-5);
        for (var i = 0; i < 200; i++)
        {
            await host.WriteFactAsync(
                AutomaticRoleGiven($"usr_{i:D3}", start.AddSeconds(i * 10), ruleId.ToString(), "Long-time members"), ct);
        }

        var counter = new QueryCounter();
        var options = new DbContextOptionsBuilder<ModbotContext>()
            .UseNpgsql(_db.ConnectionString)
            .AddInterceptors(counter)
            .Options;

        const ModbotPermissions held = ModbotPermissions.ViewAuditLog;

        async Task<(int Entries, int Queries)> ReadAsync(int limit)
        {
            await using var context = new ModbotContext(options);
            var request = new AuditRequest(
                AuditVisibility.VisibleTypes(held), [], null, null, null, null, null, null, null, limit,
                CausedBy: [CauseFeatures.AutomaticRoles]);

            counter.Reset();
            var page = await new AuditQuery(context, held).PageAsync(request, host.Clock.UtcNow, ct);

            Assert.All(page.Entries, e => Assert.Single(e.CausedBy!));
            return (page.Entries.Count, counter.Count);
        }

        var small = await ReadAsync(20);
        var large = await ReadAsync(200);

        Assert.Equal(20, small.Entries);
        Assert.Equal(200, large.Entries);
        Assert.Equal(small.Queries, large.Queries);
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}
