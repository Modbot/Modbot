using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.BanLimits;
using Modbot.Api.Tests.Fakes;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;
using Modbot.VRChat;

using VRChatGroupMember = VRChat.API.Model.GroupMember;
using VRChatSuccess = VRChat.API.Model.Success;

namespace Modbot.Api.Tests.Features.Moderation;

/// <summary>
/// The ban limit on the group's bans, through the bot's way into the moderation service (the same
/// service the web app's endpoint calls): the 11th ban in an hour is refused before VRChat is asked,
/// the check says the same, a ban VRChat did not take uses no place, and a repeated key is not a
/// second ban.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class BanLimitModerationTests
{
    private const string Group = "grp_1";
    private const string ModbotAccount = "usr_modbot";
    private const string Limit = "10 people in the last hour";

    private static readonly DateTimeOffset Day = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public BanLimitModerationTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingLinkedDiscord : ILinkedDiscordBans
    {
        public List<string> Banned { get; } = [];

        public Task<LinkedDiscordOutcome> BanAsync(
            string vrchatUserId, string by, string? why, long? causedByFactId, CancellationToken ct = default)
        {
            Banned.Add(vrchatUserId);
            return Task.FromResult(new LinkedDiscordOutcome(LinkedDiscordStatus.Done));
        }

        public Task<LinkedDiscordOutcome> UnbanAsync(
            string vrchatUserId, string by, string? why, long? causedByFactId, CancellationToken ct = default)
            => Task.FromResult(new LinkedDiscordOutcome(LinkedDiscordStatus.Done));
    }

    private static FakeVRChatGate Accepting()
        => new FakeVRChatGate()
            .SignedInAs()
            .Returns("KickGroupMember", new VRChatSuccess())
            .Returns("BanGroupMember", new VRChatGroupMember());

    private async Task<(ReadSurfaceTestHost Host, StaffMember By, Guid Reason)> StartAsync(
        FakeVRChatGate gate, RecordingLinkedDiscord? linked = null)
    {
        var host = await ReadSurfaceTestHost.StartAsync(
            _db,
            gate,
            configure: services =>
            {
                services.AddScoped<BanLimiter>();

                if (linked is not null)
                    services.AddScoped<ILinkedDiscordBans>(_ => linked);
            });

        await host.ResetAsync(Ct);
        host.Clock.UtcNow = Day;

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var settings = await db.GetSettingsAsync(Ct);
            settings.ManagedGroupId = Group;
            settings.VRChatSessionUserId = ModbotAccount;
            await db.SaveChangesAsync(Ct);
        }

        var held = ModbotPermissions.Ban | ModbotPermissions.Kick;
        var user = await host.CreateUserAsync($"u_{Guid.NewGuid():N}", "hunter2", held, Ct);
        var by = new StaffMember(user.Id, user.Username, held);

        var reasons = await InScopeAsync(host, s => s.ReasonsAsync("ban", Ct));
        return (host, by, reasons.Reasons.First(r => r.Label == "Harassment").Id);
    }

    private static async Task<T> InScopeAsync<T>(ReadSurfaceTestHost host, Func<IStaffActions, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<IStaffActions>());
    }

    private static Task<StaffActionAnswer> BanAsync(ReadSurfaceTestHost host, StaffMember by, Guid reason, string key, string person)
        => InScopeAsync(host, s => s.RunAsync("ban", key, person, [reason], "Slurs.", by, Ct));

    /// <summary>Bans <paramref name="count"/> different people, each under its own key, and checks each one went through.</summary>
    private static async Task BanManyAsync(ReadSurfaceTestHost host, StaffMember by, Guid reason, int count, string prefix)
    {
        for (var i = 0; i < count; i++)
            Assert.True((await BanAsync(host, by, reason, $"{prefix}-{i}", $"usr_{prefix}_{i}")).Done, $"ban {i + 1} of {count}");
    }

    private static int BansSent(FakeVRChatGate gate)
        => gate.Calls.Count(c => c.Endpoint.Operation == "BanGroupMember");

    private static async Task<int> CountedAsync(ReadSurfaceTestHost host, StaffMember by)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var key = BanLimitPeople.ModbotKey(by.UserId);
        return await db.BanLimitBans.AsNoTracking().CountAsync(b => b.PersonKey == key, Ct);
    }

    private static async Task<bool> KeyIsClaimedAsync(ReadSurfaceTestHost host, string key)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        return await db.ModerationActions.AsNoTracking().AnyAsync(a => a.Key == key, Ct);
    }

    [Fact]
    public async Task TheEleventhBanInAnHour_IsRefusedBeforeVRChatIsAsked_AndItsKeyCanBeUsedAgain()
    {
        var gate = Accepting();
        var (host, by, reason) = await StartAsync(gate);
        await using var _ = host;

        await BanManyAsync(host, by, reason, 10, "a");
        Assert.Equal(10, BansSent(gate));

        var refused = await BanAsync(host, by, reason, "a-10", "usr_a_10");

        Assert.False(refused.Done);
        Assert.True(refused.Refused);
        Assert.Contains(Limit, refused.Error, StringComparison.Ordinal);
        Assert.Equal(10, BansSent(gate));
        Assert.Equal(10, await CountedAsync(host, by));

        // Nothing was written for it, so the key is still free: an hour on, the same key bans.
        Assert.False(await KeyIsClaimedAsync(host, "a-10"));

        host.Clock.UtcNow = Day.AddMinutes(61);
        var later = await BanAsync(host, by, reason, "a-10", "usr_a_10");

        Assert.True(later.Done);
        Assert.False(later.Repeat);
        Assert.Equal(11, BansSent(gate));
    }

    [Fact]
    public async Task TheCheck_GivesTheSameRefusal_CountsNothing_AndLeavesKicksAlone()
    {
        var gate = Accepting();
        var (host, by, reason) = await StartAsync(gate);
        await using var _ = host;

        await BanManyAsync(host, by, reason, 10, "b");

        var refused = await BanAsync(host, by, reason, "b-10", "usr_b_10");
        var check = await InScopeAsync(host, s => s.CheckAsync("ban", "usr_b_10", [reason], "Slurs.", by, Ct));

        Assert.NotNull(check);
        Assert.Equal(refused.Error, check);
        Assert.Equal(10, await CountedAsync(host, by));

        // Kicks are not covered.
        Assert.Null(await InScopeAsync(host, s => s.CheckAsync("kick", "usr_b_10", [], string.Empty, by, Ct)));

        // Somebody else is not held back by this person's count.
        var other = await host.CreateUserAsync($"o_{Guid.NewGuid():N}", "hunter2", ModbotPermissions.Ban, Ct);
        var otherStaff = new StaffMember(other.Id, other.Username, ModbotPermissions.Ban);
        Assert.Null(await InScopeAsync(host, s => s.CheckAsync("ban", "usr_b_10", [reason], "Slurs.", otherStaff, Ct)));
    }

    [Fact]
    public async Task ABanVRChatDoesNotTake_UsesNoPlace()
    {
        var gate = new FakeVRChatGate()
            .SignedInAs()
            .Returns("BanGroupMember", VRChatResult<VRChatGroupMember>.Failure(404, "404 Not Found"));

        var (host, by, reason) = await StartAsync(gate);
        await using var _ = host;

        // Ten bans that VRChat refuses: none of them is a ban, so none of them counts.
        for (var i = 0; i < 10; i++)
        {
            var failed = await BanAsync(host, by, reason, $"c-{i}", $"usr_c_{i}");

            Assert.False(failed.Done);
            Assert.False(failed.Refused);
        }

        Assert.Equal(0, await CountedAsync(host, by));

        // So all ten places are still there: ten bans go through, and only then the 11th is refused.
        gate.Returns("BanGroupMember", new VRChatGroupMember());
        await BanManyAsync(host, by, reason, 10, "d");

        var refused = await BanAsync(host, by, reason, "d-10", "usr_d_10");
        Assert.True(refused.Refused);
        Assert.Equal(10, await CountedAsync(host, by));
    }

    [Fact]
    public async Task TheSameKeyAtTheLimit_IsTheFirstAnswer_NotARefusal_AndCountsOnce()
    {
        var gate = Accepting();
        var (host, by, reason) = await StartAsync(gate);
        await using var _ = host;

        await BanManyAsync(host, by, reason, 10, "e");

        // The 10th ban's confirmation, sent again after it put the person at the limit.
        var again = await BanAsync(host, by, reason, "e-9", "usr_e_9");

        Assert.True(again.Done);
        Assert.True(again.Repeat);
        Assert.False(again.Refused);
        Assert.Equal(10, BansSent(gate));
        Assert.Equal(10, await CountedAsync(host, by));
    }

    [Fact]
    public async Task ABanWithALinkedDiscordAccount_IsOneBan_NotTwo()
    {
        var linked = new RecordingLinkedDiscord();
        var gate = Accepting();
        var (host, by, reason) = await StartAsync(gate, linked);
        await using var _ = host;

        // If the Discord half counted too, the sixth ban would already be the 11th.
        await BanManyAsync(host, by, reason, 10, "f");

        Assert.Equal(10, linked.Banned.Count);
        Assert.Equal(10, await CountedAsync(host, by));
        Assert.True((await BanAsync(host, by, reason, "f-10", "usr_f_10")).Refused);
    }
}
