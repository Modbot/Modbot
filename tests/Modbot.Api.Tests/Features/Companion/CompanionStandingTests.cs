using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Core.AutomaticRoles;
using Modbot.Core.Data.Entities;
using Modbot.Shared.Clips;
using Modbot.Shared.Standing;
using Modbot.TestSupport;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Where a paired companion's owner stands on the automatic roles, as the companion window and the
/// headset read it (issue #44). Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionStandingTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Path = "/api/v1/companion/standing";

    private async Task<CompanionApiTestHost> StartHostAsync()
    {
        await CompanionApiTestHost.ResetAsync(db, Ct);

        await using (var context = db.NewContext())
        {
            await context.AutomaticRoleGrants.ExecuteDeleteAsync(Ct);
            await context.AutomaticRoles.ExecuteDeleteAsync(Ct);

            // The settings row is made on first read; made here, the host's own start-up work and the
            // first request cannot both try to make it.
            await context.GetSettingsAsync(Ct);
        }

        return await CompanionApiTestHost.StartAsync(db);
    }

    private async Task AddRuleAsync(AutomaticRole rule)
    {
        await using var context = db.NewContext();
        context.AutomaticRoles.Add(rule);
        await context.SaveChangesAsync(Ct);
    }

    private static async Task<StandingReport> ReadAsync(CompanionApiTestHost host, string token)
    {
        using var request = host.WithToken(HttpMethod.Get, Path, token);
        var response = await host.Client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<StandingReport>(Ct))!;
    }

    private static async Task<(string Token, Guid DeviceId, Guid OwnerId)> PairModeratorAsync(CompanionApiTestHost host)
    {
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion | ModbotPermissions.Ban, Ct);
        var (token, deviceId) = await host.PairDeviceToAsync(owner.Id, Ct);
        return (token, deviceId, owner.Id);
    }

    private async Task AddTakeAsync(Guid owner, DateTimeOffset takenAt, string reason, string roleId = "grol_test")
    {
        await using var context = db.NewContext();
        context.AutomaticRoleGrants.Add(new AutomaticRoleGrant
        {
            RuleId = Guid.NewGuid(),
            ModbotUserId = owner,
            Kind = AutomaticRoleKind.VRChat,
            RoleId = roleId,
            GivenAt = takenAt.AddHours(-1),
            TakenAt = takenAt,
            TakeReason = reason,
        });
        await context.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task WithoutAToken_ItIsRefused()
    {
        await using var host = await StartHostAsync();

        using var request = host.WithToken(HttpMethod.Get, Path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task WithNoRuleAndNoTake_ItIsEmpty()
    {
        await using var host = await StartHostAsync();
        var (token, _, _) = await PairModeratorAsync(host);

        var standing = await ReadAsync(host, token);

        Assert.Empty(standing.Rules);
        Assert.Empty(standing.Taken);
    }

    [Fact]
    public async Task EachCondition_HasTheWebsitesTickOrCross_AndTheCountedOnesHaveNoPress()
    {
        await using var host = await StartHostAsync();
        var (token, _, _) = await PairModeratorAsync(host);
        await AddRuleAsync(new AutomaticRole
        {
            Name = "Ban",
            InGroupInstance = true,
            DailyBanCap = true,
            DailyBanCapMax = 5,
        });

        var rule = Assert.Single((await ReadAsync(host, token)).Rules);

        Assert.Equal("Ban", rule.Name);
        Assert.False(rule.Met);

        var instance = Assert.Single(rule.Conditions, c => c.Label == "In a group instance");
        Assert.False(instance.Met);
        Assert.Equal(AutomaticRoleReasons.NotInGroupInstance, instance.Reason);
        Assert.Equal("Join a group instance", instance.Fix);
        Assert.Null(instance.FixKey);

        var cap = Assert.Single(rule.Conditions, c => c.Label == "Daily ban cap");
        Assert.True(cap.Met);
        Assert.Equal(0, cap.Count);
        Assert.Equal(5, cap.Max);
        Assert.Null(cap.Fix);
    }

    [Theory]
    [InlineData(false, 10, true, true, true, "Turn on Clips", FixKeys.Clips)]
    [InlineData(true, 5, true, true, true, "Set 10 minutes", FixKeys.Clips)]
    [InlineData(true, 10, false, true, true, "Tick Send clips for my actions", FixKeys.Clips)]
    [InlineData(true, 10, true, false, true, "Tick Discord's sound too", FixKeys.Clips)]
    [InlineData(true, 10, true, true, false, "Press Test clip", FixKeys.TestClip)]
    public async Task ClipsReady_NamesTheFirstStepStillMissing(
        bool on, int minutes, bool send, bool sound, bool testClip, string fix, string key)
    {
        await using var host = await StartHostAsync();
        var (token, deviceId, _) = await PairModeratorAsync(host);
        await AddRuleAsync(new AutomaticRole { ClipsReady = true });

        host.Services.GetRequiredService<ClipSettingsReports>()
            .Record(deviceId, new ClipSettingsReport(on, true, minutes, send, sound, testClip));

        var clips = Assert.Single(Assert.Single((await ReadAsync(host, token)).Rules).Conditions);

        Assert.False(clips.Met);
        Assert.Equal(fix, clips.Fix);
        Assert.Equal(key, clips.FixKey);
    }

    [Fact]
    public async Task ClipsReady_WithAnEarlierStepMissingToo_NamesTheEarlierOne()
    {
        await using var host = await StartHostAsync();
        var (token, deviceId, _) = await PairModeratorAsync(host);
        await AddRuleAsync(new AutomaticRole { ClipsReady = true });

        host.Services.GetRequiredService<ClipSettingsReports>()
            .Record(deviceId, new ClipSettingsReport(true, true, 10, false, false, false));

        var clips = Assert.Single(Assert.Single((await ReadAsync(host, token)).Rules).Conditions);

        Assert.Equal("Tick Send clips for my actions", clips.Fix);
    }

    [Fact]
    public async Task ClipsReady_WhenEverythingIsDone_IsATickWithNoPress()
    {
        await using var host = await StartHostAsync();
        var (token, deviceId, _) = await PairModeratorAsync(host);
        await AddRuleAsync(new AutomaticRole { ClipsReady = true });

        host.Services.GetRequiredService<ClipSettingsReports>()
            .Record(deviceId, new ClipSettingsReport(true, true, 10, true, true, true));

        var rule = Assert.Single((await ReadAsync(host, token)).Rules);
        var clips = Assert.Single(rule.Conditions);

        Assert.True(clips.Met);
        Assert.Null(clips.Fix);
        Assert.Null(clips.FixKey);
        Assert.True(rule.Met);
    }

    [Fact]
    public async Task Taken_ListsTheOwnersRolesTakenInTheLastTenMinutes_NewestFirst()
    {
        await using var host = await StartHostAsync();
        var (token, _, owner) = await PairModeratorAsync(host);
        var other = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion, Ct);

        await AddTakeAsync(owner, host.Clock.UtcNow.AddMinutes(-9), AutomaticRoleReasons.NotInGroupInstance);
        await AddTakeAsync(owner, host.Clock.UtcNow.AddMinutes(-2), AutomaticRoleReasons.ClipsTurnedOff);
        await AddTakeAsync(owner, host.Clock.UtcNow.AddMinutes(-11), AutomaticRoleReasons.TooManyMissedClips);
        await AddTakeAsync(other.Id, host.Clock.UtcNow.AddMinutes(-1), AutomaticRoleReasons.ClipsTurnedOff);

        var taken = (await ReadAsync(host, token)).Taken;

        Assert.Equal(
            [AutomaticRoleReasons.ClipsTurnedOff, AutomaticRoleReasons.NotInGroupInstance],
            taken.Select(t => t.Reason));
        Assert.Equal(2, taken.Select(t => t.Id).Distinct().Count());
    }
}
