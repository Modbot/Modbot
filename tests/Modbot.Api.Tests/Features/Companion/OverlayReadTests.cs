using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modbot.Analytics.Facts;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.Context;
using Modbot.Api.Features.Companion.Events;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Users;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// What the overlay reads, and the one thing it is pushed.
/// </summary>
/// <remarks>
/// These fill a cache the overlay renders from; it never calls them while drawing. So the property
/// that matters here is not latency under load — it is that the answers are small, complete, and
/// derived from this deployment's own fact log rather than from a VRChat call a moderator's glance
/// would be spending the group's shared API budget on.
/// </remarks>
[Collection(nameof(PostgresCollection))]
public class OverlayReadTests
{
    private readonly PostgresFixture _db;

    public OverlayReadTests(PostgresFixture db) => _db = db;

    private const string Group = "grp_cats";

    private const string Instance = "39911";

    private static readonly DateTimeOffset Noon = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    private async Task<(CompanionApiTestHost Host, string Token)> ReadyAsync(CancellationToken ct)
    {
        await CompanionApiTestHost.ResetAsync(_db, ct);
        var host = await CompanionApiTestHost.StartAsync(_db);
        await host.ConfigureGroupAsync(_db, Group, ct);

        return (host, await host.PairDeviceAsync(ct));
    }

    private static async Task WriteAsync(CompanionApiTestHost host, params FactRecord[] facts)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFactWriter>().WriteManyAsync(facts);
    }

    private static FactRecord Fact(
        string type,
        string subject,
        DateTimeOffset at,
        string? displayName = null,
        string? instance = Instance,
        Guid? device = null,
        string world = "wrld_4b34")
    {
        var data = new System.Text.Json.Nodes.JsonObject();
        if (displayName is not null)
            data["displayName"] = displayName;
        if (device is { } reporter)
            data["deviceId"] = reporter.ToString();

        return new()
        {
            Type = type,
            OccurredAt = at,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = subject,
            WorldId = world,
            InstanceId = instance,
            Source = FactSource.Modbot,
            Data = data.Count == 0 ? null : data,
        };
    }

    private static async Task<T> GetAsync<T>(
        CompanionApiTestHost host, string token, string path, CancellationToken ct)
    {
        var response = await host.Client.SendAsync(host.WithToken(HttpMethod.Get, path, token), ct);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<T>(ct))!;
    }

    /// <summary>
    /// Puts a device in an instance, the way a running overlay does.
    /// </summary>
    /// <remarks>
    /// Alerts are scoped to the instance a device is standing in, and a device says where that is
    /// by reading that instance's roster — which an overlay does every twenty seconds whether or
    /// not anything is happening. Nothing extra goes on the wire to establish it, which is exactly
    /// why this is a roster read and not a new call.
    /// </remarks>
    private static async Task StandingInAsync(
        CompanionApiTestHost host, string token, string instance, CancellationToken ct, string? world = null)
    {
        var response = await host.Client.SendAsync(
            host.WithToken(
                HttpMethod.Get,
                $"/api/v1/companion/context?instanceId={instance}" + (world is null ? "" : $"&worldId={world}"),
                token),
            ct);

        response.EnsureSuccessStatusCode();
    }

    private static async Task ReportJoinAsync(
        CompanionApiTestHost host,
        string token,
        string subject,
        CancellationToken ct,
        string instance = Instance,
        string? displayName = null,
        string world = "wrld_4b34")
    {
        var report = host.WithToken(HttpMethod.Post, "/api/v1/companion/events", token);
        report.Content = JsonContent.Create(new EventBatchDto(
            Guid.NewGuid().ToString("n"), "2026.9.0", 0, "good",
            [
                new CompanionEventDto(
                    Guid.NewGuid().ToString("n"), "InstanceJoined", Noon, null, subject,
                    world, instance, Group,
                    displayName is null ? null : new Dictionary<string, string> { ["displayName"] = displayName }),
            ]));

        var response = await host.Client.SendAsync(report, ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task ReportPresenceAsync(
        CompanionApiTestHost host, string token, string subject, CancellationToken ct)
    {
        var report = host.WithToken(HttpMethod.Post, "/api/v1/companion/events", token);
        report.Content = JsonContent.Create(new EventBatchDto(
            Guid.NewGuid().ToString("n"), "2026.9.0", 0, "good",
            [
                new CompanionEventDto(
                    Guid.NewGuid().ToString("n"), "InstancePresenceObserved", Noon, null, subject,
                    "wrld_4b34", Instance, Group, null),
            ]));

        (await host.Client.SendAsync(report, ct)).EnsureSuccessStatusCode();
    }

    private static Task<HttpResponseMessage> PollAsync(
        CompanionApiTestHost host, string token, CancellationToken ct, int wait = 1)
        => host.Client.SendAsync(host.WithToken(HttpMethod.Get, $"/api/v1/companion/alerts?wait={wait}", token), ct);

    [Fact]
    public async Task ARosterIsWhoIsStillHere()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_stay", Noon.AddMinutes(-30), "Staying", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_gone", Noon.AddMinutes(-25), "Leaving", device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, "usr_gone", Noon.AddMinutes(-5), "Leaving", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal(2, roster.Members.Count);
        var member = Assert.Single(roster.Members, m => m.SubjectId != moderator.VRChatUserId);
        Assert.Equal("usr_stay", member.SubjectId);
        Assert.Equal("Staying", member.DisplayName);

        // Nobody here is on a member list or has joined the group, so the row says so for the overlay's
        // "Not invited" mark (no invite or join request anywhere).
        Assert.False(member.IsMember);
        Assert.Equal("NotInvited", member.Invitation);
    }

    /// <summary>
    /// The row says whose own companion is running: a device that is not revoked and was heard from within
    /// the window. Somebody with no companion, an idle one, a revoked one or a disabled account is not.
    /// </summary>
    [Fact]
    public async Task ARosterSaysWhoseCompanionIsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);
        var now = host.Clock.UtcNow;

        async Task<ModbotUser> OwnerWithDeviceAsync(DateTimeOffset? lastSeenAt, bool revoked = false, bool disabled = false)
        {
            var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion, ct);
            var (_, deviceId) = await host.PairDeviceToAsync(owner.Id, ct, lastSeenAt: lastSeenAt);

            if (revoked)
                await host.Devices.RevokeAsync(deviceId, now, ct);

            if (disabled)
            {
                await using var database = host.Database;
                await database.Users.Where(u => u.Id == owner.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsDisabled, true), ct);
            }

            return owner;
        }

        // Last heard from just inside the window (a write is up to five minutes old), and just outside it.
        var running = await OwnerWithDeviceAsync(now - ContextHandler.CompanionRunningWindow + TimeSpan.FromSeconds(30));
        var idle = await OwnerWithDeviceAsync(now - ContextHandler.CompanionRunningWindow - TimeSpan.FromSeconds(30));
        var revoked = await OwnerWithDeviceAsync(now - TimeSpan.FromMinutes(1), revoked: true);
        var disabled = await OwnerWithDeviceAsync(now - TimeSpan.FromMinutes(1), disabled: true);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, running.VRChatUserId!, Noon.AddMinutes(-30), "Running", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, idle.VRChatUserId!, Noon.AddMinutes(-30), "Idle", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, revoked.VRChatUserId!, Noon.AddMinutes(-30), "Revoked", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, disabled.VRChatUserId!, Noon.AddMinutes(-30), "Disabled", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_nocompanion", Noon.AddMinutes(-30), "Nobody", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        bool? RunningOf(string subjectId) => Assert.Single(roster.Members, m => m.SubjectId == subjectId).CompanionRunning;

        Assert.True(RunningOf(running.VRChatUserId!));
        Assert.False(RunningOf(idle.VRChatUserId!));
        Assert.False(RunningOf(revoked.VRChatUserId!));
        Assert.False(RunningOf(disabled.VRChatUserId!));
        Assert.False(RunningOf("usr_nocompanion"));

        // The card says the same as the row.
        Assert.True((await GetAsync<UserSummaryDto>(
            host, token, $"/api/v1/companion/user/{running.VRChatUserId}", ct)).CompanionRunning);
        Assert.False((await GetAsync<UserSummaryDto>(
            host, token, $"/api/v1/companion/user/{idle.VRChatUserId}", ct)).CompanionRunning);
    }

    /// <summary>
    /// The row says who is on a first visit: nothing puts them in another instance. Somebody who left and came
    /// back to this same instance is still on it; somebody seen in another instance earlier is not.
    /// </summary>
    [Fact]
    public async Task ARosterSaysWhoIsOnAFirstVisit()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_first", Noon.AddMinutes(-30), "First", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_back", Noon.AddMinutes(-30), "Back", device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, "usr_back", Noon.AddMinutes(-20), "Back", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_back", Noon.AddMinutes(-10), "Back", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_regular", Noon.AddHours(-3), "Regular", instance: "11111", device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, "usr_regular", Noon.AddHours(-2), "Regular", instance: "11111", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_regular", Noon.AddMinutes(-30), "Regular", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        bool? FirstVisitOf(string subjectId) => Assert.Single(roster.Members, m => m.SubjectId == subjectId).FirstVisit;

        Assert.True(FirstVisitOf("usr_first"));
        Assert.True(FirstVisitOf("usr_back"));
        Assert.False(FirstVisitOf("usr_regular"));
    }

    /// <summary>
    /// VRChat reuses a number, so a fact in this number from before the newest instance opened belongs to an
    /// earlier instance and counts as another visit.
    /// </summary>
    [Fact]
    public async Task AFactFromAnEarlierInstanceWithTheSameNumber_IsNotThisVisit()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var moderator = await host.PairModeratorAsync(ct);

        await using (var database = host.Database)
        {
            database.VRChatInstances.Add(new VRChatInstance
            {
                Id = Guid.NewGuid(),
                Location = $"wrld_4b34:{Instance}",
                WorldId = "wrld_4b34",
                VRChatInstanceId = Instance,
                GroupId = Group,
                Type = "group",
                OpenedAt = Noon.AddHours(-1),
                LastSeenAt = Noon,
            });
            await database.SaveChangesAsync(ct);
        }

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_first", Noon.AddMinutes(-30), "First", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_earlier", Noon.AddHours(-5), "Earlier", device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, "usr_earlier", Noon.AddHours(-4), "Earlier", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_earlier", Noon.AddMinutes(-30), "Earlier", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        bool? FirstVisitOf(string subjectId) => Assert.Single(roster.Members, m => m.SubjectId == subjectId).FirstVisit;

        Assert.True(FirstVisitOf("usr_first"));
        Assert.False(FirstVisitOf("usr_earlier"));
    }

    /// <summary>
    /// The ghost-roster bug. When the last moderator walks out nobody is told that anybody else
    /// left, so "last fact per person wins" kept everyone they saw present for twelve hours, long
    /// after the instance had closed.
    /// </summary>
    /// <summary>
    /// An instance is its world and its number, and a number alone is only unique inside one world.
    /// Two open instances both called "39911", one in each of two worlds.
    /// </summary>
    [Fact]
    public async Task TwoOpenInstancesWithTheSameNumberInTwoWorlds_AreTwoRosters()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var inA = await host.PairModeratorAsync(ct);
        var inB = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, inA.VRChatUserId, Noon.AddMinutes(-40), device: inA.DeviceId, world: "wrld_a"),
            Fact(FactType.InstanceJoined, "usr_ana", Noon.AddMinutes(-30), "Ana", device: inA.DeviceId, world: "wrld_a"),
            Fact(FactType.InstanceJoined, inB.VRChatUserId, Noon.AddMinutes(-40), device: inB.DeviceId, world: "wrld_b"),
            Fact(FactType.InstanceJoined, "usr_bob", Noon.AddMinutes(-30), "Bob", device: inB.DeviceId, world: "wrld_b"));

        var inWorldA = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}&worldId=wrld_a", ct);
        Assert.Contains(inWorldA.Members, m => m.SubjectId == "usr_ana");
        Assert.DoesNotContain(inWorldA.Members, m => m.SubjectId == "usr_bob");

        var inWorldB = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}&worldId=wrld_b", ct);
        Assert.Contains(inWorldB.Members, m => m.SubjectId == "usr_bob");
        Assert.DoesNotContain(inWorldB.Members, m => m.SubjectId == "usr_ana");

        // A client that sends no world is answered by the number alone, as it always was, and an
        // empty world counts as none.
        foreach (var path in (string[])[
            $"/api/v1/companion/context?instanceId={Instance}",
            $"/api/v1/companion/context?instanceId={Instance}&worldId="])
        {
            var merged = await GetAsync<InstanceContextDto>(host, token, path, ct);
            Assert.Contains(merged.Members, m => m.SubjectId == "usr_ana");
            Assert.Contains(merged.Members, m => m.SubjectId == "usr_bob");
        }

        // A world nobody has reported that number in has nobody in it.
        Assert.Empty((await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}&worldId=wrld_nowhere", ct)).Members);
    }

    [Fact]
    public async Task WhenTheLastModeratorLeaves_NobodyIsStillListedAsHere()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddHours(-3), device: moderator.DeviceId),
            Fact(FactType.InstancePresenceObserved, "usr_ghost", Noon.AddHours(-3), "Ghost", device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, moderator.VRChatUserId, Noon.AddHours(-2), device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Empty(roster.Members);
    }

    [Fact]
    public async Task PresenceNoModeratorWasWatching_IsNotARoster()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        await WriteAsync(host, Fact(FactType.InstanceJoined, "usr_seen", Noon.AddMinutes(-5), "Seen"));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Empty(roster.Members);
    }

    [Fact]
    public async Task AModeratorsLogStopping_EndsTheRoster()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-30), device: moderator.DeviceId),
            Fact(FactType.InstancePresenceObserved, "usr_there", Noon.AddMinutes(-30), device: moderator.DeviceId));

        Assert.Equal(2, (await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct)).Members.Count);

        await WriteAsync(host,
            Fact(FactType.InstanceLogStopped, moderator.VRChatUserId, Noon.AddMinutes(-10), device: moderator.DeviceId));

        Assert.Empty((await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct)).Members);
    }

    [Fact]
    public async Task SomebodyWhoLeftAndCameBackIsInTheRoster()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_back", Noon.AddMinutes(-30), device: moderator.DeviceId),
            Fact(FactType.InstanceLeft, "usr_back", Noon.AddMinutes(-20), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_back", Noon.AddMinutes(-10), device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Contains(roster.Members, m => m.SubjectId == "usr_back");
    }

    [Fact]
    public async Task SomebodyWithPriorActionsIsFlagged()
    {
        // The highest-value thing the overlay shows, and the reason the roster carries standing
        // rather than just names.
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.MemberKicked, "usr_flag", Noon.AddDays(-40), instance: null),
            Fact(FactType.MemberKicked, "usr_flag", Noon.AddDays(-20), instance: null),
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-10), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_flag", Noon.AddMinutes(-5), "Trouble", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        var member = Assert.Single(roster.Members, m => m.SubjectId == "usr_flag");
        Assert.Equal("Flagged", member.Standing);
        Assert.Equal(2, member.PriorActions);
        Assert.Equal("2 kicks or bans", Assert.Single(member.Flags));
    }

    private static Task ClearMemberListAsync(CompanionApiTestHost host, CancellationToken ct)
        => MemberListFixtures.ClearAsync(host.Services, Group, ct);

    private static string StandingOf(InstanceContextDto roster, string subjectId)
        => Assert.Single(roster.Members, m => m.SubjectId == subjectId).Standing;

    private static string? InvitationOf(InstanceContextDto roster, string subjectId)
        => Assert.Single(roster.Members, m => m.SubjectId == subjectId).Invitation;

    /// <summary>
    /// The bug the owner reported: their staff, themselves included, showed grey. Everybody here
    /// joined before Modbot started recording, so none of them has a join fact; the member list and
    /// the group's roles are what say who they are.
    /// </summary>
    [Fact]
    public async Task TheMemberListSaysWhoIsAMemberAndWhoIsStaff_WithNoJoinOnRecord()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;
        await ClearMemberListAsync(host, ct);

        var moderator = await host.PairModeratorAsync(ct);
        var swept = Noon.AddHours(-1);

        await MemberListFixtures.GroupAsync(host.Services, "usr_roster_owner", swept, ct);
        await MemberListFixtures.ListAsync(host.Services, ct,
            MemberListFixtures.Listed(Group, "usr_founder", swept),
            MemberListFixtures.Listed(Group, "usr_unworded", swept, status: null),
            MemberListFixtures.Listed(Group, "usr_fan", swept, "member", null, MemberListFixtures.SupporterRole),
            MemberListFixtures.Listed(Group, "usr_mod", swept, "member", null, MemberListFixtures.ModeratorRole),
            MemberListFixtures.Listed(Group, "usr_modflag", swept, "member", null, MemberListFixtures.ModeratorRole));

        await WriteAsync(host,
            // Two kicks long before the list last read them: flagged, and still on the list.
            Fact(FactType.MemberKicked, "usr_modflag", Noon.AddDays(-40), instance: null),
            Fact(FactType.MemberKicked, "usr_modflag", Noon.AddDays(-30), instance: null),
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-20), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_founder", Noon.AddMinutes(-10), "Founder", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_unworded", Noon.AddMinutes(-10), "Unworded", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_fan", Noon.AddMinutes(-10), "Fan", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_mod", Noon.AddMinutes(-10), "Mod", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_modflag", Noon.AddMinutes(-10), "Modflag", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_roster_owner", Noon.AddMinutes(-10), "Owner", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal("Member", StandingOf(roster, "usr_founder"));
        Assert.Equal("Member", StandingOf(roster, "usr_unworded"));

        // A role that cannot kick, remove or ban is not staff.
        Assert.Equal("Member", StandingOf(roster, "usr_fan"));

        Assert.Equal("Staff", StandingOf(roster, "usr_mod"));
        Assert.Equal("Staff", StandingOf(roster, "usr_roster_owner"));

        // Flagged still beats Staff.
        Assert.Equal("Flagged", StandingOf(roster, "usr_modflag"));

        // The one word above hides membership for staff and flagged people, so it travels beside it:
        // all of these are members, and only those who are not get the overlay's group mark.
        Assert.All(["usr_founder", "usr_unworded", "usr_fan", "usr_mod", "usr_modflag", "usr_roster_owner"],
            id => Assert.True(Assert.Single(roster.Members, m => m.SubjectId == id).IsMember, id));

        // A member has no invitation word.
        Assert.All(["usr_founder", "usr_unworded", "usr_fan", "usr_mod", "usr_modflag", "usr_roster_owner"],
            id => Assert.Null(Assert.Single(roster.Members, m => m.SubjectId == id).Invitation));

        // The card reads the same answer as the row it opens from.
        Assert.Equal("Staff", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_mod", ct)).Standing);
        Assert.Equal("Member", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_founder", ct)).Standing);

        await ClearMemberListAsync(host, ct);
    }

    [Fact]
    public async Task LeftBannedInvitedAndRecentlyGone_AreNotMembers_AndARecentJoinIs()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;
        await ClearMemberListAsync(host, ct);

        var moderator = await host.PairModeratorAsync(ct);
        var swept = Noon.AddHours(-1);

        await MemberListFixtures.GroupAsync(host.Services, "usr_roster_owner", swept, ct);
        await MemberListFixtures.ListAsync(host.Services, ct,
            MemberListFixtures.Listed(Group, "usr_left", swept.AddDays(-1), leftAt: swept),
            MemberListFixtures.Listed(Group, "usr_banned", swept, "member", null, MemberListFixtures.ModeratorRole),
            MemberListFixtures.Listed(Group, "usr_invited", swept, "invited"),
            MemberListFixtures.Listed(Group, "usr_requested", swept, "requested"),
            MemberListFixtures.Listed(Group, "usr_quit", swept, "member", null, MemberListFixtures.ModeratorRole));
        await MemberListFixtures.BanAsync(host.Services, Group, "usr_banned", Noon.AddMinutes(-30), ct);

        await WriteAsync(host,
            // Newer than the list: the leave wins over the row that still lists them.
            Fact(FactType.MemberLeft, "usr_quit", Noon.AddMinutes(-30), instance: null),
            // Newer than the last sweep: a member the list has not caught up with.
            Fact(FactType.MemberJoined, "usr_new", Noon.AddMinutes(-20), instance: null),
            // Older than the last sweep, which did not list them: long gone.
            Fact(FactType.MemberJoined, "usr_stale", Noon.AddDays(-30), instance: null),
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-15), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_left", Noon.AddMinutes(-10), "Left", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_banned", Noon.AddMinutes(-10), "Banned", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_invited", Noon.AddMinutes(-10), "Invited", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_requested", Noon.AddMinutes(-10), "Requested", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_quit", Noon.AddMinutes(-10), "Quit", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_new", Noon.AddMinutes(-10), "New", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_stale", Noon.AddMinutes(-10), "Stale", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal("Ordinary", StandingOf(roster, "usr_left"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_banned"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_invited"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_requested"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_quit"));
        Assert.Equal("Member", StandingOf(roster, "usr_new"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_stale"));

        // The list's own word: invited and requested say so; left, banned and quit are not invited.
        Assert.Equal("Invited", InvitationOf(roster, "usr_invited"));
        Assert.Equal("AskedToJoin", InvitationOf(roster, "usr_requested"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_left"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_banned"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_quit"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_stale"));
        Assert.Null(InvitationOf(roster, "usr_new"));

        // The card says what its row says.
        Assert.Equal("Invited", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_invited", ct)).Invitation);
        Assert.Equal("AskedToJoin", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_requested", ct)).Invitation);
        Assert.Equal("NotInvited", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_left", ct)).Invitation);
        Assert.Null((await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_new", ct)).Invitation);

        await ClearMemberListAsync(host, ct);
    }

    /// <summary>
    /// With no member list row, the newest invite or join request fact decides, and anything that
    /// answers it (a leave, a refusal, a cancelled invite) puts the person back to not invited.
    /// </summary>
    [Fact]
    public async Task WithNoListRow_TheNewestInviteOrJoinRequestFactDecidesTheInvitation()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;
        await ClearMemberListAsync(host, ct);

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.InviteCreated, "usr_sent", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.JoinRequestCreated, "usr_asked", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.InviteCreated, "usr_leftagain", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.MemberLeft, "usr_leftagain", Noon.AddMinutes(-50), instance: null),
            Fact(FactType.JoinRequestCreated, "usr_refused", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.JoinRequestRejected, "usr_refused", Noon.AddMinutes(-50), instance: null),
            Fact(FactType.InviteCreated, "usr_cancelled", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.GroupInviteCancelled, "usr_cancelled", Noon.AddMinutes(-50), instance: null),
            Fact(FactType.InviteCreated, "usr_reinvited", Noon.AddMinutes(-60), instance: null),
            Fact(FactType.MemberLeft, "usr_reinvited", Noon.AddMinutes(-50), instance: null),
            Fact(FactType.InviteCreated, "usr_reinvited", Noon.AddMinutes(-40), instance: null),
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-15), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_sent", Noon.AddMinutes(-10), "Sent", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_asked", Noon.AddMinutes(-10), "Asked", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_leftagain", Noon.AddMinutes(-10), "Left again", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_refused", Noon.AddMinutes(-10), "Refused", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_cancelled", Noon.AddMinutes(-10), "Cancelled", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_reinvited", Noon.AddMinutes(-10), "Reinvited", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal("Invited", InvitationOf(roster, "usr_sent"));
        Assert.Equal("AskedToJoin", InvitationOf(roster, "usr_asked"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_leftagain"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_refused"));
        Assert.Equal("NotInvited", InvitationOf(roster, "usr_cancelled"));
        Assert.Equal("Invited", InvitationOf(roster, "usr_reinvited"));

        Assert.Equal("AskedToJoin", (await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_asked", ct)).Invitation);
    }

    /// <summary>
    /// Before the first sweep has finished there is no list to go by, and the fact log is the
    /// answer exactly as it was before the list was read at all.
    /// </summary>
    [Fact]
    public async Task BeforeTheFirstSweep_TheJoinAndLeaveFactsDecide()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;
        await ClearMemberListAsync(host, ct);

        var moderator = await host.PairModeratorAsync(ct);

        await WriteAsync(host,
            Fact(FactType.MemberJoined, "usr_joined", Noon.AddDays(-30), instance: null),
            Fact(FactType.MemberJoined, "usr_gone", Noon.AddDays(-30), instance: null),
            Fact(FactType.MemberLeft, "usr_gone", Noon.AddDays(-20), instance: null),
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-15), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_joined", Noon.AddMinutes(-10), "Joined", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_gone", Noon.AddMinutes(-10), "Gone", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal("Member", StandingOf(roster, "usr_joined"));
        Assert.Equal("Ordinary", StandingOf(roster, "usr_gone"));
    }

    /// <summary>
    /// The rank comes off the stored profile row, not the facts: it is the one thing on a roster
    /// row that the fact log does not carry, and a moderator glancing at a headset wants it.
    /// </summary>
    [Fact]
    public async Task ARosterRowCarriesTheTrustRankOffTheStoredProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            db.VRChatUsers.Add(new VRChatUser
            {
                UserId = "usr_ranked",
                DisplayName = "Ranked",
                Tags = """["system_trust_trusted"]""",
                TrustRank = TrustRank.KnownUser,
                FirstSeenAt = Noon.AddDays(-1),
                LastSeenAt = Noon,
                LastUserReadAt = Noon.AddDays(-1),
            });
            await db.SaveChangesAsync(ct);
        }

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-10), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_ranked", Noon.AddMinutes(-5), "Ranked", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_unread", Noon.AddMinutes(-4), "Unread", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.Equal(TrustRank.KnownUser, Assert.Single(roster.Members, m => m.SubjectId == "usr_ranked").TrustRank);
        Assert.Null(Assert.Single(roster.Members, m => m.SubjectId == "usr_unread").TrustRank);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_ranked", ct);
        Assert.Equal(TrustRank.KnownUser, summary.TrustRank);
    }

    /// <summary>
    /// The 18+ mark is Modbot's sticky one, off the stored profile row. Somebody whose age status
    /// has never been read is sent as unknown, not as "not 18+", so the companion can tell the two
    /// apart when deciding whether to keep waiting.
    /// </summary>
    [Fact]
    public async Task ARosterRowCarriesTheEighteenPlusMarkOffTheStoredProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var moderator = await host.PairModeratorAsync(ct);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

            // Profile rows outlive a test: the ingest tests leave these two ids behind.
            await db.VRChatUsers
                .Where(u => u.UserId == "usr_marked" || u.UserId == "usr_plain")
                .ExecuteDeleteAsync(ct);

            db.VRChatUsers.AddRange(
                new VRChatUser
                {
                    // Hidden today, but seen as 18+ once: the mark stays.
                    UserId = "usr_marked",
                    DisplayName = "Marked",
                    AgeVerificationStatus = "hidden",
                    Is18PlusVerified = true,
                    FirstSeenAt = Noon.AddDays(-1),
                    LastSeenAt = Noon,
                    LastRefreshedAt = Noon.AddDays(-1),
                },
                new VRChatUser
                {
                    UserId = "usr_plain",
                    DisplayName = "Plain",
                    AgeVerificationStatus = "hidden",
                    FirstSeenAt = Noon.AddDays(-1),
                    LastSeenAt = Noon,
                    LastRefreshedAt = Noon.AddDays(-1),
                });
            await db.SaveChangesAsync(ct);
        }

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, Noon.AddMinutes(-10), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_marked", Noon.AddMinutes(-6), "Marked", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_plain", Noon.AddMinutes(-5), "Plain", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_unread", Noon.AddMinutes(-4), "Unread", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.True(Assert.Single(roster.Members, m => m.SubjectId == "usr_marked").EighteenPlus);
        Assert.False(Assert.Single(roster.Members, m => m.SubjectId == "usr_plain").EighteenPlus);
        Assert.Null(Assert.Single(roster.Members, m => m.SubjectId == "usr_unread").EighteenPlus);
    }

    [Fact]
    public async Task AnInstanceNobodyHasReportedIsAnEmptyRosterRatherThanAnError()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var roster = await GetAsync<InstanceContextDto>(
            host, token, "/api/v1/companion/context?instanceId=nobody-here", ct);

        Assert.Empty(roster.Members);
    }

    [Fact]
    public async Task SomebodyWithNothingOnRecordIsASuccessfulEmptyAnswerRatherThanA404()
    {
        // The overlay would have to translate a 404 into "nothing known", and a card that says
        // "not found" reads as a fault rather than as the ordinary answer it is.
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_nobody", ct);

        Assert.Equal("usr_nobody", summary.SubjectId);
        Assert.Equal(0, summary.PriorActions);
        Assert.Empty(summary.Flags);
    }

    [Fact]
    public async Task AProfileSummaryCarriesWhatFitsOnAHeadsetCard()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        await WriteAsync(host,
            Fact(FactType.MemberJoined, "usr_sub", Noon.AddDays(-25), "Rin", instance: null),
            Fact(FactType.MemberKicked, "usr_sub", Noon.AddDays(-10), instance: null));

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_sub", ct);

        Assert.Equal("Flagged", summary.Standing);
        Assert.Equal(1, summary.PriorActions);
        Assert.Equal(Noon.AddDays(-25), summary.JoinedAt);
        Assert.Equal("Rin", summary.DisplayName);
        Assert.Equal("1 kick or ban", Assert.Single(summary.Flags));
    }

    private static FactRecord NoteFact(string subject, DateTimeOffset at) => new()
    {
        Type = FactType.NoteAdded,
        OccurredAt = at,
        SubjectPlatform = FactPlatform.VRChat,
        SubjectId = subject,
        Source = FactSource.Manual,
        Data = new System.Text.Json.Nodes.JsonObject { ["text"] = "Keep an eye out." },
    };

    [Fact]
    public async Task AProfileSummaryCountsStandingNotesNamesTheLastActionAndSaysWhoIsWatched()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        // Two notes at different times, one of them taken back, so only one stands. Then a kick and,
        // later, a ban: the ban is the last action.
        await WriteAsync(host,
            NoteFact("usr_noted", Noon.AddDays(-9)),
            NoteFact("usr_noted", Noon.AddDays(-8)),
            Fact(FactType.MemberKicked, "usr_noted", Noon.AddDays(-7), "Pip", instance: null),
            Fact(FactType.MemberBanned, "usr_noted", Noon.AddDays(-2), instance: null));

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var firstNote = await db.Events
                .Where(e => e.SubjectId == "usr_noted" && e.Type == FactType.NoteAdded)
                .OrderBy(e => e.OccurredAt)
                .Select(e => e.Id)
                .FirstAsync(ct);

            await scope.ServiceProvider.GetRequiredService<IFactWriter>().WriteManyAsync(
            [
                new FactRecord
                {
                    Type = FactType.NoteTakenBack,
                    OccurredAt = Noon.AddDays(-5),
                    SubjectPlatform = FactPlatform.VRChat,
                    SubjectId = "usr_noted",
                    Source = FactSource.Manual,
                    Data = new System.Text.Json.Nodes.JsonObject { ["noteFactId"] = firstNote },
                },
            ],
            ct);

            db.PersonWatches.RemoveRange(db.PersonWatches);
            db.PersonWatches.Add(new PersonWatch
            {
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = "usr_noted",
                Reason = "Said they would come back with alts",
                SetByUserId = Guid.NewGuid(),
                SetByUsername = "mira",
                SetAt = Noon.AddDays(-1),
            });
            await db.SaveChangesAsync(ct);
        }

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_noted", ct);

        Assert.Equal(1, summary.NoteCount);
        Assert.Equal("Ban", summary.LastAction);
        Assert.Equal(Noon.AddDays(-2), summary.LastActionAt);
        Assert.True(summary.Watched);
    }

    [Fact]
    public async Task AProfileSummaryCountsHowOftenAndWhenTheyWereFirstSeenArriving()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var start = Noon.AddDays(-3);
        await WriteAsync(host,
            Fact(FactType.InstanceJoined, "usr_often", start, "Wren", instance: "1", world: "wrld_a"),
            Fact(FactType.InstanceLeft, "usr_often", start.AddMinutes(30), instance: "1", world: "wrld_a"),
            Fact(FactType.InstanceJoined, "usr_often", start.AddHours(2), instance: "7", world: "wrld_b"),
            Fact(FactType.InstanceLeft, "usr_often", start.AddHours(2).AddMinutes(15), instance: "7", world: "wrld_b"));

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_often", ct);

        Assert.Equal(2, summary.TimesSeen);
        Assert.Equal(start, summary.FirstSeenAt);
    }

    [Fact]
    public async Task AProfileSummaryLeavesOutWhatThereIsNothingOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        await WriteAsync(host, Fact(FactType.MemberJoined, "usr_plain", Noon.AddDays(-25), "Rin", instance: null));

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_plain", ct);
        var nobody = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_nobody", ct);

        foreach (var s in new[] { summary, nobody })
        {
            Assert.Null(s.TimesSeen);
            Assert.Null(s.FirstSeenAt);
            Assert.Null(s.NoteCount);
            Assert.Null(s.LastAction);
            Assert.Null(s.LastActionAt);
            Assert.NotEqual(true, s.Watched);
        }
    }

    [Fact]
    public async Task PeopleWhoJoinedWithinTenSecondsOfEachOtherShareAGroupNumberOnTheRoster()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var moderator = await host.PairModeratorAsync(ct);
        var now = host.Clock.UtcNow;

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, now.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_a", now.AddMinutes(-30), "A", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_b", now.AddMinutes(-30).AddSeconds(5), "B", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_alone", now.AddMinutes(-20), "Alone", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_c", now.AddMinutes(-10), "C", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_d", now.AddMinutes(-10).AddSeconds(9), "D", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        int? GroupOf(string id) => roster.Members.Single(m => m.SubjectId == id).CameInGroup;

        Assert.Equal(1, GroupOf("usr_a"));
        Assert.Equal(1, GroupOf("usr_b"));
        Assert.Equal(2, GroupOf("usr_c"));
        Assert.Equal(2, GroupOf("usr_d"));
        Assert.Null(GroupOf("usr_alone"));
    }

    [Fact]
    public async Task TheRosterLeavesOutFirstVisits_ForSomebodyWhoMayNotReadTheAuditLog()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion, ct);

        var moderator = await host.PairModeratorAsync(ct);
        var now = host.Clock.UtcNow;

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, now.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_new", now.AddMinutes(-30), "New", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.NotEmpty(roster.Members);
        Assert.All(roster.Members, m => Assert.Null(m.FirstVisit));
    }

    [Fact]
    public async Task TheRosterLeavesOutGroupNumbers_ForSomebodyWhoMayNotReadTheAuditLog()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion, ct);

        var moderator = await host.PairModeratorAsync(ct);
        var now = host.Clock.UtcNow;

        await WriteAsync(host,
            Fact(FactType.InstanceJoined, moderator.VRChatUserId, now.AddMinutes(-40), device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_a", now.AddMinutes(-30), "A", device: moderator.DeviceId),
            Fact(FactType.InstanceJoined, "usr_b", now.AddMinutes(-30).AddSeconds(5), "B", device: moderator.DeviceId));

        var roster = await GetAsync<InstanceContextDto>(
            host, token, $"/api/v1/companion/context?instanceId={Instance}", ct);

        Assert.NotEmpty(roster.Members);
        Assert.All(roster.Members, m => Assert.Null(m.CameInGroup));
    }

    /// <summary>
    /// "usr_subject" joined three separate instances with "usr_a" a few seconds apart, and in the last one also
    /// with "usr_c" (who is flagged). "usr_far" joined that last instance a minute later.
    /// </summary>
    private static async Task SeedCameInTogetherAsync(CompanionApiTestHost host)
    {
        var now = host.Clock.UtcNow;

        await WriteAsync(host,
            Fact(FactType.MemberKicked, "usr_c", now.AddDays(-40), instance: null),
            Fact(FactType.MemberKicked, "usr_c", now.AddDays(-20), instance: null),
            Fact(FactType.InstanceJoined, "usr_subject", now.AddDays(-30), "Subject", instance: "801"),
            Fact(FactType.InstanceJoined, "usr_a", now.AddDays(-30).AddSeconds(3), "Aldric", instance: "801"),
            Fact(FactType.InstanceJoined, "usr_subject", now.AddDays(-20), "Subject", instance: "802"),
            Fact(FactType.InstanceJoined, "usr_a", now.AddDays(-20).AddSeconds(3), "Aldric", instance: "802"),
            Fact(FactType.InstanceJoined, "usr_subject", now.AddDays(-2), "Subject", instance: "803"),
            Fact(FactType.InstanceJoined, "usr_a", now.AddDays(-2).AddSeconds(2), "Aldric", instance: "803"),
            Fact(FactType.InstanceJoined, "usr_c", now.AddDays(-2).AddSeconds(6), "Cosima", instance: "803"),
            Fact(FactType.InstanceJoined, "usr_far", now.AddDays(-2).AddSeconds(66), "Far", instance: "803"));
    }

    [Fact]
    public async Task ACardNamesWhoCameInWithAndWhoIsOftenHereWith_ForSomebodyWhoMayReadTheAuditLog()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedCameInTogetherAsync(host);
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_subject", ct);

        // Only the latest visit, in the order they arrived; the one a minute later is not with them.
        Assert.Equal(["usr_a", "usr_c"], summary.CameInWith!.Select(p => p.SubjectId));
        Assert.Equal("Aldric", summary.CameInWith![0].DisplayName);
        Assert.Null(summary.CameInWith![0].Visits);

        // Three separate visits: usr_a is often here with them, usr_c (one visit) is not.
        var often = Assert.Single(summary.OftenWith!);
        Assert.Equal("usr_a", often.SubjectId);
        Assert.Equal(3, often.Visits);
    }

    [Fact]
    public async Task ACardLeavesOutBothLines_ForSomebodyWhoMayNotReadTheAuditLog()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedCameInTogetherAsync(host);
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_subject", ct);

        Assert.Null(summary.CameInWith);
        Assert.Null(summary.OftenWith);
    }

    [Fact]
    public async Task APersonNamedOnACardCarriesTheirOwnFlag()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedCameInTogetherAsync(host);
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_subject", ct);

        Assert.Null(summary.CameInWith!.Single(p => p.SubjectId == "usr_a").Flag);
        Assert.Equal("2 kicks or bans", summary.CameInWith!.Single(p => p.SubjectId == "usr_c").Flag);
    }

    [Fact]
    public async Task ACardWithNobodyWhoCameInWithThemLeavesBothLinesOut()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await WriteAsync(host, Fact(FactType.InstanceJoined, "usr_solo", host.Clock.UtcNow.AddDays(-1), "Solo", instance: "811"));
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_solo", ct);

        Assert.Null(summary.CameInWith);
        Assert.Null(summary.OftenWith);
    }

    [Fact]
    public async Task CameInWithOnlyLooksBackNinetyDays()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        var now = host.Clock.UtcNow;
        await WriteAsync(host,
            Fact(FactType.InstanceJoined, "usr_old", now.AddDays(-30), "Old", instance: "821"),
            Fact(FactType.InstanceJoined, "usr_oldmate", now.AddDays(-30).AddSeconds(2), "Mate", instance: "821"));
        var token = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewAuditLog, ct);

        // The log has no month far enough back, so the clock moves on instead: the joins are now 100 days old.
        host.Clock.Advance(TimeSpan.FromDays(70));

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_old", ct);

        Assert.Null(summary.CameInWith);
        Assert.Null(summary.OftenWith);
    }

    private const ModbotPermissions ReadsPeople =
        ModbotPermissions.PairCompanion | ModbotPermissions.ViewProfile | ModbotPermissions.ViewReports;

    /// <summary>A device paired to an owner holding exactly these permissions.</summary>
    private static async Task<string> PairOwnedAsync(CompanionApiTestHost host, ModbotPermissions permissions, CancellationToken ct)
    {
        var owner = await host.CreateOwnerAsync(permissions, ct);
        var (token, _) = await host.PairDeviceToAsync(owner.Id, ct);
        return token;
    }

    /// <summary>The account, link, name changes and report the person card's extra lines come from.</summary>
    private static async Task SeedPersonCardAsync(
        CompanionApiTestHost host, string reportState, CancellationToken ct)
    {
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        // The database is shared and the reset leaves these tables alone, so clear what an earlier
        // test of the card wrote under the same ids.
        await database.MemberReports.Where(r => r.ReportedVRChatUserId == "usr_card").ExecuteDeleteAsync(ct);
        await database.DiscordAccountLinks.Where(l => l.VRChatUserId == "usr_card" || l.DiscordUserId == "7001").ExecuteDeleteAsync(ct);
        await database.VRChatUsers.Where(u => u.UserId == "usr_card").ExecuteDeleteAsync(ct);
        await database.Users.Where(u => u.DiscordUserId == "7001").ExecuteUpdateAsync(
            s => s.SetProperty(u => u.DiscordUserId, (string?)null), ct);

        database.VRChatUsers.Add(new VRChatUser
        {
            UserId = "usr_card",
            DisplayName = "Rin",
            DateJoined = new DateOnly(2021, 4, 9),
            Is18PlusVerified = true,
            Is18PlusVerifiedAt = Noon.AddDays(-40),
            FirstSeenAt = Noon.AddDays(-30),
            LastSeenAt = Noon,
            LastRefreshedAt = Noon,
        });
        database.DiscordAccountLinks.Add(new DiscordAccountLink
        {
            DiscordUserId = "7001",
            DiscordUsername = "rin",
            VRChatUserId = "usr_card",
            LinkedAt = Noon.AddDays(-20),
        });
        database.MemberReports.Add(new MemberReport
        {
            ReporterDiscordId = "7002",
            ReporterName = "Quillfeather",
            ReportedDiscordId = "7001",
            ReportedVRChatUserId = "usr_card",
            Text = "they were rude",
            State = reportState,
            CreatedAt = Noon.AddDays(-1),
            ClosedAt = reportState == MemberReportStates.Closed ? Noon : null,
            ClosedByUsername = reportState == MemberReportStates.Closed ? "alice" : null,
        });
        await database.SaveChangesAsync(ct);

        await WriteAsync(
            host,
            new FactRecord
            {
                Type = FactType.UserProfileFirstSeen,
                OccurredAt = Noon.AddDays(-30),
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = "usr_card",
                Source = FactSource.SyncDiff,
                Data = new JsonObject { ["baseline"] = new JsonObject { ["displayName"] = "Neo" } },
            },
            new FactRecord
            {
                Type = FactType.UserProfileChanged,
                OccurredAt = Noon.AddDays(-10),
                OccurredBefore = Noon.AddDays(-9),
                SubjectPlatform = FactPlatform.VRChat,
                SubjectId = "usr_card",
                Source = FactSource.SyncDiff,
                Data = new JsonObject
                {
                    ["changed"] = new JsonObject
                    {
                        ["displayName"] = new JsonObject { ["old"] = "Trinity", ["new"] = "Rin" },
                    },
                },
            });
    }

    [Fact]
    public async Task APersonCardCarriesTheAccountDateDiscordLinkEighteenPlusDateOlderNamesAndAnOpenReport()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedPersonCardAsync(host, MemberReportStates.Open, ct);
        var token = await PairOwnedAsync(host, ReadsPeople, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_card", ct);

        Assert.Equal(new DateOnly(2021, 4, 9), summary.AccountMadeOn);
        Assert.True(summary.DiscordLinked);
        Assert.Equal(Noon.AddDays(-40), summary.EighteenPlusCheckedAt);
        Assert.Equal(["Trinity", "Neo"], summary.OlderNames);
        Assert.True(summary.OpenReport);
    }

    [Fact]
    public async Task AClosedReportGivesNoOpenReportLine()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedPersonCardAsync(host, MemberReportStates.Closed, ct);
        var token = await PairOwnedAsync(host, ReadsPeople, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_card", ct);

        Assert.Null(summary.OpenReport);
    }

    [Fact]
    public async Task APersonCardHoldsBackWhatTheOwnerMayNotRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedPersonCardAsync(host, MemberReportStates.Open, ct);
        var plain = await PairOwnedAsync(host, ModbotPermissions.PairCompanion, ct);
        var profilesOnly = await PairOwnedAsync(host, ModbotPermissions.PairCompanion | ModbotPermissions.ViewProfile, ct);

        var withNothing = await GetAsync<UserSummaryDto>(host, plain, "/api/v1/companion/user/usr_card", ct);
        var withProfiles = await GetAsync<UserSummaryDto>(host, profilesOnly, "/api/v1/companion/user/usr_card", ct);

        // The account date and the 18+ date carry no link or report, so they are not held back.
        Assert.Null(withNothing.DiscordLinked);
        Assert.Null(withNothing.OlderNames);
        Assert.Null(withNothing.OpenReport);

        Assert.True(withProfiles.DiscordLinked);
        Assert.Equal(["Trinity", "Neo"], withProfiles.OlderNames);
        Assert.Null(withProfiles.OpenReport);
    }

    [Fact]
    public async Task AReportAboutAStaffAccountIsNotOnTheCardOfSomebodyWithoutReviewTickets()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedPersonCardAsync(host, MemberReportStates.Open, ct);

        // The reported Discord account (7001) belongs to a staff account whose Discord is proven.
        using (var scope = host.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var staff = await TestAccounts.CreateAsync(
                database, "staffer_card", TestAccounts.Password, ModbotPermissions.ViewMembers, linked: true, ct);
            staff.DiscordUserId = "7001";
            staff.DiscordVerifiedAt = Noon.AddDays(-5);
            await database.SaveChangesAsync(ct);
        }

        var withoutReview = await PairOwnedAsync(host, ReadsPeople, ct);
        var withReview = await PairOwnedAsync(host, ReadsPeople | ModbotPermissions.ReviewTickets, ct);

        var held = await GetAsync<UserSummaryDto>(host, withoutReview, "/api/v1/companion/user/usr_card", ct);
        var seen = await GetAsync<UserSummaryDto>(host, withReview, "/api/v1/companion/user/usr_card", ct);

        Assert.Null(held.OpenReport);
        Assert.True(seen.OpenReport);
    }

    [Fact]
    public async Task APersonCardNeverCarriesWhoMadeTheReport()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await SeedPersonCardAsync(host, MemberReportStates.Open, ct);
        var token = await PairOwnedAsync(host, ReadsPeople, ct);

        var response = await host.Client.SendAsync(
            host.WithToken(HttpMethod.Get, "/api/v1/companion/user/usr_card", token), ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        Assert.Contains("\"openReport\":true", body);
        Assert.DoesNotContain("Quillfeather", body);
        Assert.DoesNotContain("7002", body);
        Assert.DoesNotContain("they were rude", body);
    }

    [Fact]
    public async Task APersonCardWithNothingExtraLeavesTheNewLinesOut()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var _ = host;
        await WriteAsync(host, Fact(FactType.MemberJoined, "usr_plain", Noon.AddDays(-25), "Rin", instance: null));
        var token = await PairOwnedAsync(host, ReadsPeople, ct);

        var summary = await GetAsync<UserSummaryDto>(host, token, "/api/v1/companion/user/usr_plain", ct);

        Assert.Null(summary.AccountMadeOn);
        Assert.Equal(false, summary.DiscordLinked);
        Assert.Null(summary.EighteenPlusCheckedAt);
        Assert.Null(summary.OlderNames);
        Assert.Null(summary.OpenReport);
    }

    [Fact]
    public async Task TheReadsRefuseAnUnknownToken()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, _) = await ReadyAsync(ct);
        await using var __ = host;

        foreach (var path in (string[])
            [$"/api/v1/companion/context?instanceId={Instance}", "/api/v1/companion/user/usr_x", "/api/v1/companion/alerts?wait=1"])
        {
            var response = await host.Client.SendAsync(host.WithToken(HttpMethod.Get, path, "nope"), ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task AQuietLongPollAnswers204AfterWaitingRatherThanReturningAtOnce()
    {
        // 204 rather than an empty 200, so a quiet evening cannot look like an alert whose body
        // failed to parse. And it really waits: a long poll that returned immediately would be an
        // ordinary poll wearing a costume.
        var ct = TestContext.Current.CancellationToken;
        var (host, token) = await ReadyAsync(ct);
        await using var _ = host;

        var stopwatch = Stopwatch.StartNew();
        var response = await host.Client.SendAsync(
            host.WithToken(HttpMethod.Get, "/api/v1/companion/alerts?wait=1", token), ct);
        stopwatch.Stop();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(800), $"returned after {stopwatch.Elapsed}");
    }


    [Fact]
    public async Task AFlaggedUserJoiningWakesTheOtherModeratorsInThatInstance()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, watcher, Instance, ct);

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));

        // The watcher is already waiting when the join is reported, which is the real shape of it.
        var waiting = PollAsync(host, watcher, ct, wait: 20);

        await ReportJoinAsync(host, reporter, "usr_flag", ct, displayName: "Trouble");

        var response = await waiting;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var alert = await response.Content.ReadFromJsonAsync<FlaggedJoinAlertDto>(ct);
        Assert.Equal("usr_flag", alert!.SubjectId);
        Assert.Equal("Trouble", alert.DisplayName);
        Assert.Equal(1, alert.PriorActions);
    }

    [Fact]
    public async Task AModeratorInADifferentInstanceIsNotToldAboutIt()
    {
        // The scoping rule, and it is a data-minimisation one before it is a bandwidth one: a
        // moderator standing somewhere else cannot act on the card, and telling them anyway hands
        // their machine a colleague's instance and the name of somebody who just walked into it.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var elsewhere = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, elsewhere, "77777", ct);

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, elsewhere, ct)).StatusCode);
    }

    [Fact]
    public async Task AFlaggedArrivalInAnotherWorldWithTheSameNumberIsNotQueuedForADeviceHere()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var here = await host.PairDeviceAsync(ct);
        var older = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, here, Instance, ct, world: "wrld_a");

        // A client built before the world was sent names the number alone, and is matched by it.
        await StandingInAsync(host, older, Instance, ct);

        await WriteAsync(host,
            Fact(FactType.MemberBanned, "usr_flag_a", Noon.AddDays(-10), instance: null),
            Fact(FactType.MemberBanned, "usr_flag_b", Noon.AddDays(-10), instance: null));

        await ReportJoinAsync(host, reporter, "usr_flag_b", ct, world: "wrld_b");

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, here, ct)).StatusCode);

        var forOlder = await PollAsync(host, older, ct);
        Assert.Equal(HttpStatusCode.OK, forOlder.StatusCode);
        Assert.Equal("wrld_b", (await forOlder.Content.ReadFromJsonAsync<FlaggedJoinAlertDto>(ct))!.WorldId);

        // The same device is told about its own world's instance.
        await ReportJoinAsync(host, reporter, "usr_flag_a", ct, world: "wrld_a");

        var alert = await (await PollAsync(host, here, ct)).Content.ReadFromJsonAsync<FlaggedJoinAlertDto>(ct);
        Assert.Equal("usr_flag_a", alert!.SubjectId);
        Assert.Equal("wrld_a", alert.WorldId);
    }

    [Fact]
    public async Task AnIngestBatchPlacesADeviceByWorldAndNumber()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await ReportJoinAsync(host, watcher, "usr_ordinary", ct, world: "wrld_a");

        await WriteAsync(host,
            Fact(FactType.MemberBanned, "usr_flag_a", Noon.AddDays(-10), instance: null),
            Fact(FactType.MemberBanned, "usr_flag_b", Noon.AddDays(-10), instance: null));

        await ReportJoinAsync(host, reporter, "usr_flag_b", ct, world: "wrld_b");
        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, watcher, ct)).StatusCode);

        await ReportJoinAsync(host, reporter, "usr_flag_a", ct, world: "wrld_a");
        Assert.Equal(HttpStatusCode.OK, (await PollAsync(host, watcher, ct)).StatusCode);
    }

    [Fact]
    public async Task ADeviceThatHasNotSaidWhereItIsIsToldNothing()
    {
        // Fail closed. A device that has not named an instance is one whose VRChat is closed, or
        // whose client is paused, or which has only just paired -- none of which wants a card, and
        // all of which would otherwise receive every alert this deployment raises.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var idle = await host.PairDeviceAsync(ct);

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, idle, ct)).StatusCode);
    }

    [Fact]
    public async Task ReportingPresenceIsEnoughToBePlacedInAnInstance()
    {
        // The other way a device says where it is, and the one that needs no overlay running: the
        // ingest batch already names the instance its observations came from. Neither route adds a
        // byte to the wire, which is what keeps this from becoming a second presence channel.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await ReportJoinAsync(host, watcher, "usr_ordinary", ct);

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.OK, (await PollAsync(host, watcher, ct)).StatusCode);
    }

    [Fact]
    public async Task WalkingIntoAnotherInstanceMovesWhichAlertsAModeratorGets()
    {
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var wanderer = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, wanderer, Instance, ct);

        // A roster read alone drops nothing, because the PC may run another client that is still
        // there. A report from an app that names no account is what moves it: that app runs one.
        await ReportJoinAsync(host, wanderer, "usr_ordinary", ct, instance: "77777");

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, wanderer, ct)).StatusCode);
    }

    [Fact]
    public async Task ADeviceThatStoppedReportingHoursAgoIsNoLongerCreditedWithAnInstance()
    {
        // The ordinary way a session ends is that it stops: VRChat is closed, crashes, or the
        // machine sleeps, and no client sends a goodbye. A location that never expired would have
        // this deployment broadcasting to moderators who went to bed last night.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var gone = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, gone, Instance, ct);

        host.Clock.Advance(DeviceLocations.RememberedFor + TimeSpan.FromMinutes(1));

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, gone, ct)).StatusCode);
    }

    [Fact]
    public async Task TheClientThatReportedTheJoinIsNotAlertedAboutIt()
    {
        // It read the arrival out of its own log a moment ago. Telling it again would put a card
        // in front of the one moderator who does not need one.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        await StandingInAsync(host, reporter, Instance, ct);
        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));
        await ReportJoinAsync(host, reporter, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, reporter, ct)).StatusCode);
    }

    [Fact]
    public async Task AnOrdinaryJoinRaisesNothing()
    {
        // An overlay that interrupts constantly gets disabled, and a disabled overlay notifies
        // nobody.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, watcher, Instance, ct);

        await ReportJoinAsync(host, reporter, "usr_ordinary", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, watcher, ct)).StatusCode);
    }

    [Fact]
    public async Task AFlaggedPersonAlreadyThereWhenAModeratorArrives_AlertsOnce()
    {
        // Somebody already in the instance is told like an arrival, but only when the rules match
        // them: the card is for the one nobody saw walk in.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, watcher, Instance, ct);
        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));

        await ReportPresenceAsync(host, reporter, "usr_flag", ct);

        var alert = await (await PollAsync(host, watcher, ct)).Content.ReadFromJsonAsync<FlaggedJoinAlertDto>(ct);
        Assert.Equal("usr_flag", alert!.SubjectId);
        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, watcher, ct)).StatusCode);
    }

    [Fact]
    public async Task AnOrdinaryPersonAlreadyThereRaisesNothing()
    {
        // Otherwise every moderator walking in would fire a card for the whole instance.
        var ct = TestContext.Current.CancellationToken;
        var (host, reporter) = await ReadyAsync(ct);
        await using var _ = host;

        var watcher = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, watcher, Instance, ct);

        await ReportPresenceAsync(host, reporter, "usr_ordinary", ct);

        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, watcher, ct)).StatusCode);
    }

    [Fact]
    public async Task ASecondReportOfTheSameJoinDoesNotAlertAgain()
    {
        // Six moderators reporting one arrival must interrupt once, not six times.
        var ct = TestContext.Current.CancellationToken;
        var (host, first) = await ReadyAsync(ct);
        await using var _ = host;

        var second = await host.PairDeviceAsync(ct);
        var watcher = await host.PairDeviceAsync(ct);
        await StandingInAsync(host, watcher, Instance, ct);

        await WriteAsync(host, Fact(FactType.MemberBanned, "usr_flag", Noon.AddDays(-10), instance: null));

        foreach (var token in (string[])[first, second])
            await ReportJoinAsync(host, token, "usr_flag", ct);

        Assert.Equal(HttpStatusCode.OK, (await PollAsync(host, watcher, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PollAsync(host, watcher, ct)).StatusCode);
    }
}
