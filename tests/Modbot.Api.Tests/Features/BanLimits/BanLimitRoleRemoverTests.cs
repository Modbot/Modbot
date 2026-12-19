using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Api.Tests.Fakes;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;
using Modbot.VRChat;
using Modbot.VRChat.Moderation;
using Modbot.VRChat.Sync;

namespace Modbot.Api.Tests.Features.BanLimits;

/// <summary>
/// What happens to a person's VRChat roles when they pass the ban limit: nothing with the switch off,
/// only the roles that can ban with it on, nothing for the group's owner, and a refusal named.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class BanLimitRoleRemoverTests
{
    private const string Group = "grp_ban_limit_roles_test";
    private const string Channel = "chan_ban_limits";
    private const string Owner = "usr_the_group_owner";

    private const string CanBanRole = "grol_a_can_ban";
    private const string EveryRole = "grol_b_every_permission";
    private const string PlainRole = "grol_c_plain";

    private static readonly DateTimeOffset Noon = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public BanLimitRoleRemoverTests(PostgresFixture db) => _db = db;

    /// <summary>Remembers every message it is asked to post.</summary>
    private sealed class RecordingPoster : IDiscordChannelPoster
    {
        public List<(string ChannelId, string Text)> Posts { get; } = [];

        public Task<bool> PostAsync(string channelId, string text, CancellationToken ct = default)
        {
            Posts.Add((channelId, text));
            return Task.FromResult(true);
        }
    }

    private sealed record Scene(string UserId, string PersonKey, FakeClock Clock, FakeVRChatGate Gate, RecordingPoster Poster);

    /// <summary>
    /// A clean slate: one member who holds a role that can ban, a role with every permission and a
    /// plain one, in a stored group owned by somebody else. The switch and the channel are as asked.
    /// </summary>
    private async Task<Scene> StartAsync(bool switchOn, CancellationToken ct, bool ownsTheGroup = false, bool channel = true)
    {
        await using var db = _db.NewContext();
        var clock = new FakeClock(Noon);
        await new EventPartitionMaintainer(db, clock).EnsureAsync(ct);
        await db.GroupMembers.Where(m => m.GroupId == Group).ExecuteDeleteAsync(ct);

        var userId = $"usr_{Guid.NewGuid():N}";

        db.GroupMembers.Add(new GroupMember
        {
            GroupId = Group,
            UserId = userId,
            FirstSeenAt = Noon,
            LastSeenAt = Noon,
            Roles = $"[\"{PlainRole}\",\"{EveryRole}\",\"{CanBanRole}\"]",
        });

        var settings = await db.GetSettingsAsync(ct);
        settings.ManagedGroupId = Group;
        settings.BanLimitsRemovesRoles = switchOn;
        settings.BanLimitsChannelId = channel ? Channel : null;
        settings.GroupInfoSnapshot = new GroupInfoSnapshot(
            "Test group", null, null, null, null, ownsTheGroup ? userId : Owner, null, null, false, 3, 0,
            [
                Role(CanBanRole, "Moderator", VRChatGroupPermissions.ManageBans, VRChatGroupPermissions.ViewAuditLog),
                Role(EveryRole, "Admin", VRChatGroupPermissions.Every),
                Role(PlainRole, "Member", VRChatGroupPermissions.ViewAuditLog),
            ]).ToJson();
        await db.SaveChangesAsync(ct);

        var gate = new FakeVRChatGate().SignedInAs();
        return new Scene(userId, $"vrchat:{userId}", clock, gate, new RecordingPoster());
    }

    private static GroupRoleSnapshot Role(string id, string name, params string[] permissions)
        => new(id, name, null, 1, false, false, false, false, permissions);

    private async Task RunAsync(Scene scene, bool refused, CancellationToken ct, BanLimitWho? who = null)
    {
        await using var db = _db.NewContext();
        var remover = new BanLimitRoleRemover(
            db,
            new GroupRoles(scene.Gate),
            new FactWriter(db, scene.Clock),
            new EventPartitionMaintainer(db, scene.Clock),
            scene.Clock,
            scene.Poster);

        who ??= new BanLimitWho(null, scene.UserId, null, "Alex");

        await remover.PassedAsync(
            new BanLimitPassed(who, scene.PersonKey, refused, Count: 11, Window: "hour", Limit: 10, FreeAt: Noon.AddHours(1)),
            ct);
    }

    /// <summary>The facts the remover wrote about this person, as their data.</summary>
    private async Task<List<JsonObject>> FactsAsync(Scene scene, CancellationToken ct)
    {
        await using var db = _db.NewContext();
        var rows = await db.Events.AsNoTracking()
            .Where(e => e.Type == FactType.BanLimitRolesRemoved && e.SubjectId == scene.PersonKey)
            .Select(e => e.Data)
            .ToListAsync(ct);

        return [.. rows.Select(d => JsonNode.Parse(d)!.AsObject())];
    }

    private static List<string> Strings(JsonNode? array)
        => array is JsonArray items ? [.. items.Select(i => i!.GetValue<string>())] : [];

    [Fact]
    public async Task With_the_switch_off_VRChat_is_not_asked_and_nothing_is_written()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: false, ct);

        await RunAsync(scene, refused: false, ct);

        Assert.Empty(scene.Gate.Calls);
        Assert.Empty(scene.Poster.Posts);
        Assert.Empty(await FactsAsync(scene, ct));
    }

    [Fact]
    public async Task With_the_switch_on_only_the_roles_that_can_ban_are_taken()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct);
        scene.Gate.Returns("RemoveGroupMemberRole", VRChatResult<List<string>>.Ok([], 200, "[]"));

        await RunAsync(scene, refused: false, ct);

        // Three roles held; the plain one is left alone, so two calls: the role that can ban and the one with every permission.
        Assert.Equal(2, scene.Gate.Calls.Count);
        Assert.All(scene.Gate.Calls, c => Assert.Equal("RemoveGroupMemberRole", c.Endpoint.Operation));

        var post = Assert.Single(scene.Poster.Posts);
        Assert.Equal(Channel, post.ChannelId);
        Assert.Contains("Moderator", post.Text);
        Assert.Contains("Admin", post.Text);
        Assert.DoesNotContain("Member", post.Text);

        var fact = Assert.Single(await FactsAsync(scene, ct));
        Assert.Equal("Done", fact["result"]!.GetValue<string>());
        Assert.Equal(["Moderator", "Admin"], Strings(fact["removed"]));
    }

    [Fact]
    public async Task The_group_owner_is_only_told_about_and_nothing_is_taken()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct, ownsTheGroup: true);
        scene.Gate.Returns("RemoveGroupMemberRole", VRChatResult<List<string>>.Ok([], 200, "[]"));

        await RunAsync(scene, refused: false, ct);

        Assert.Empty(scene.Gate.Calls);

        var post = Assert.Single(scene.Poster.Posts);
        Assert.Contains("owns the VRChat group", post.Text);

        var fact = Assert.Single(await FactsAsync(scene, ct));
        Assert.Equal("Owner", fact["result"]!.GetValue<string>());
        Assert.Empty(Strings(fact["removed"]));
    }

    [Fact]
    public async Task A_role_VRChat_refuses_is_named_with_the_ones_not_tried_and_no_more_calls_are_made()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct);
        scene.Gate.Returns("RemoveGroupMemberRole", VRChatResult<List<string>>.Failure(403, "No permission to do that"));

        await RunAsync(scene, refused: false, ct);

        Assert.Single(scene.Gate.Calls);

        var post = Assert.Single(scene.Poster.Posts);
        Assert.Contains("VRChat refused taking away Moderator", post.Text);
        Assert.Contains("No permission to do that", post.Text);
        Assert.Contains("Not tried: Admin", post.Text);

        var fact = Assert.Single(await FactsAsync(scene, ct));
        Assert.Equal("Refused", fact["result"]!.GetValue<string>());
        Assert.Equal("Moderator", fact["refusedRole"]!.GetValue<string>());
        Assert.Equal("No permission to do that", fact["refusedWhy"]!.GetValue<string>());
        Assert.Equal(["Admin"], Strings(fact["notTried"]));
        Assert.Empty(Strings(fact["removed"]));
    }

    [Fact]
    public async Task A_rate_limit_stops_the_rest_and_is_not_retried()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct);
        scene.Gate.Returns(
            "RemoveGroupMemberRole",
            VRChatResult<List<string>>.Failure(429, "Too many requests", kind: VRChatFailureKind.RateLimited));

        await RunAsync(scene, refused: false, ct);

        Assert.Single(scene.Gate.Calls);
        Assert.Equal("Refused", Assert.Single(await FactsAsync(scene, ct))["result"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_ban_Modbot_refused_takes_nothing_and_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct);
        scene.Gate.Returns("RemoveGroupMemberRole", VRChatResult<List<string>>.Ok([], 200, "[]"));

        await RunAsync(scene, refused: true, ct);

        Assert.Empty(scene.Gate.Calls);
        Assert.Empty(scene.Poster.Posts);
        Assert.Empty(await FactsAsync(scene, ct));
    }

    [Fact]
    public async Task Somebody_with_no_VRChat_account_and_no_Modbot_account_is_left_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = await StartAsync(switchOn: true, ct);
        scene.Gate.Returns("RemoveGroupMemberRole", VRChatResult<List<string>>.Ok([], 200, "[]"));

        await RunAsync(scene, refused: false, ct, new BanLimitWho(null, null, "discord-only", "Alex"));

        Assert.Empty(scene.Gate.Calls);
        Assert.Empty(scene.Poster.Posts);
        Assert.Empty(await FactsAsync(scene, ct));
    }
}
