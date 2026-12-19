using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.BanLimits;
using Modbot.Api.Tests.Fakes;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;

using VRChatGroupMember = VRChat.API.Model.GroupMember;
using VRChatSuccess = VRChat.API.Model.Success;

namespace Modbot.Api.Tests.Features.DiscordMembers;

/// <summary>
/// The ban limit on Discord bans, through the bot's way into the Discord member service (the same
/// service the <c>/api/discord</c> endpoints call): the 11th ban in an hour is refused before Discord
/// is asked, the check says the same, a ban Discord did not make uses no place, and group and Discord
/// bans are one count.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class BanLimitDiscordTests
{
    private const string Group = "grp_1";
    private const string Guild = "100000000000000001";
    private const string ModbotAccount = "usr_modbot";
    private const string Limit = "10 people in the last hour";

    private static readonly DateTimeOffset Day = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _db;

    public BanLimitDiscordTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records what it was asked and answers as told.</summary>
    private sealed class FakeDiscord : IDiscordMemberActions
    {
        public List<(string Action, string UserId)> Asked { get; } = [];

        public DiscordMemberOutcome Answer { get; set; } = DiscordMemberOutcome.Ok;

        public Task<DiscordOffLimits> OffLimitsAsync(string guildId, CancellationToken ct = default)
            => Task.FromResult(DiscordOffLimits.None);

        public Task<DiscordMemberOutcome> BanAsync(string guildId, string userId, string reason, int deleteMessageDays, CancellationToken ct = default)
        {
            Asked.Add(("ban", userId));
            return Task.FromResult(Answer);
        }

        public Task<DiscordMemberOutcome> UnbanAsync(string guildId, string userId, string reason, CancellationToken ct = default)
        {
            Asked.Add(("unban", userId));
            return Task.FromResult(Answer);
        }

        public Task<DiscordMemberOutcome> KickAsync(string guildId, string userId, string reason, CancellationToken ct = default)
        {
            Asked.Add(("kick", userId));
            return Task.FromResult(Answer);
        }

        public Task<DiscordMemberOutcome> TimeOutAsync(string guildId, string userId, TimeSpan duration, string reason, CancellationToken ct = default)
        {
            Asked.Add(("timeout", userId));
            return Task.FromResult(Answer);
        }
    }

    private async Task<(ReadSurfaceTestHost Host, StaffMember By)> StartAsync(FakeDiscord discord, ModbotPermissions held)
    {
        var gate = new FakeVRChatGate()
            .SignedInAs()
            .Returns("KickGroupMember", new VRChatSuccess())
            .Returns("BanGroupMember", new VRChatGroupMember());

        var host = await ReadSurfaceTestHost.StartAsync(
            _db,
            gate,
            configure: services =>
            {
                services.AddSingleton<IDiscordMemberActions>(discord);
                services.AddScoped<BanLimiter>();
            });

        await host.ResetAsync(Ct);
        host.Clock.UtcNow = Day;

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var settings = await db.GetSettingsAsync(Ct);
            settings.ManagedGroupId = Group;
            settings.VRChatSessionUserId = ModbotAccount;
            settings.DiscordGuildId = Guild;
            await db.SaveChangesAsync(Ct);
        }

        var user = await host.CreateUserAsync($"u_{Guid.NewGuid():N}", "hunter2", held, Ct);
        return (host, new StaffMember(user.Id, user.Username, held));
    }

    private static async Task<T> InScopeAsync<T>(ReadSurfaceTestHost host, Func<IStaffActions, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<IStaffActions>());
    }

    /// <summary>A Discord id of the right shape, different for every number.</summary>
    private static string Member(int number) => $"2000000000000{number:D5}";

    private static Task<StaffActionAnswer> BanAsync(ReadSurfaceTestHost host, StaffMember by, int member)
        => InScopeAsync(host, s => s.DiscordBanAsync(Member(member), "Spam links", 0, by, Ct));

    /// <summary>Bans <paramref name="count"/> different members, numbered from <paramref name="first"/>, and checks each went through.</summary>
    private static async Task BanManyAsync(ReadSurfaceTestHost host, StaffMember by, int first, int count)
    {
        for (var i = first; i < first + count; i++)
            Assert.True((await BanAsync(host, by, i)).Done, $"ban {i - first + 1} of {count}");
    }

    private static async Task<int> CountedAsync(ReadSurfaceTestHost host, StaffMember by)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var key = BanLimitPeople.ModbotKey(by.UserId);
        return await db.BanLimitBans.AsNoTracking().CountAsync(b => b.PersonKey == key, Ct);
    }

    [Fact]
    public async Task TheEleventhDiscordBanInAnHour_IsRefusedWithoutAskingDiscord_AndTheCheckSaysTheSame()
    {
        var discord = new FakeDiscord();
        var (host, by) = await StartAsync(discord, ModbotPermissions.DiscordBan | ModbotPermissions.DiscordKick);
        await using var _ = host;

        await BanManyAsync(host, by, first: 1, count: 10);
        Assert.Equal(10, discord.Asked.Count(a => a.Action == "ban"));

        var refused = await BanAsync(host, by, 11);

        Assert.False(refused.Done);
        Assert.True(refused.Refused);
        Assert.Contains(Limit, refused.Error, StringComparison.Ordinal);
        Assert.Equal(10, discord.Asked.Count(a => a.Action == "ban"));
        Assert.Equal(10, await CountedAsync(host, by));

        // The check the bot makes before it shows a confirmation says the same, and counts nothing.
        Assert.Equal(refused.Error, await InScopeAsync(host, s => s.DiscordCheckAsync("ban", Member(11), by, Ct)));
        Assert.Equal(10, await CountedAsync(host, by));

        // Removing somebody from the server is not a ban.
        Assert.Null(await InScopeAsync(host, s => s.DiscordCheckAsync("kick", Member(11), by, Ct)));
        Assert.True((await InScopeAsync(host, s => s.DiscordKickAsync(Member(11), "Raid", by, Ct))).Done);

        // An hour on, the bans have aged out and the same ban goes through.
        host.Clock.UtcNow = Day.AddMinutes(61);
        Assert.Null(await InScopeAsync(host, s => s.DiscordCheckAsync("ban", Member(11), by, Ct)));
        Assert.True((await BanAsync(host, by, 11)).Done);
    }

    [Fact]
    public async Task ADiscordBanThatWasNotMade_UsesNoPlace()
    {
        var discord = new FakeDiscord();
        var (host, by) = await StartAsync(discord, ModbotPermissions.DiscordBan);
        await using var _ = host;

        // Discord says no, the bot is away, or the person was banned already: ten tries, no bans.
        for (var i = 1; i <= 10; i++)
        {
            discord.Answer = (i % 3) switch
            {
                0 => DiscordMemberOutcome.Already,
                1 => DiscordMemberOutcome.Failed("The bot may not ban that person."),
                _ => DiscordMemberOutcome.Offline,
            };

            await BanAsync(host, by, i);
        }

        Assert.Equal(0, await CountedAsync(host, by));

        // So all ten places are still there.
        discord.Answer = DiscordMemberOutcome.Ok;
        await BanManyAsync(host, by, first: 11, count: 10);

        Assert.True((await BanAsync(host, by, 21)).Refused);
        Assert.Equal(10, await CountedAsync(host, by));
    }

    [Fact]
    public async Task GroupBansAndDiscordBans_AreOneCount()
    {
        var discord = new FakeDiscord();
        var (host, by) = await StartAsync(discord, ModbotPermissions.Ban | ModbotPermissions.DiscordBan);
        await using var _ = host;

        var reasons = await InScopeAsync(host, s => s.ReasonsAsync("ban", Ct));
        var reason = reasons.Reasons.First(r => r.Label == "Harassment").Id;

        for (var i = 0; i < 5; i++)
            Assert.True((await InScopeAsync(host, s => s.RunAsync("ban", $"mix-{i}", $"usr_mix_{i}", [reason], "Slurs.", by, Ct))).Done);

        await BanManyAsync(host, by, first: 1, count: 5);
        Assert.Equal(10, await CountedAsync(host, by));

        // Ten between the two: the next one is refused on either side.
        Assert.True((await BanAsync(host, by, 6)).Refused);

        var group = await InScopeAsync(host, s => s.RunAsync("ban", "mix-5", "usr_mix_5", [reason], "Slurs.", by, Ct));
        Assert.True(group.Refused);
        Assert.Contains(Limit, group.Error, StringComparison.Ordinal);
    }
}
