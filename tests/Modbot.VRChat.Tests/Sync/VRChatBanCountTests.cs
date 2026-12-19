using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;
using Modbot.VRChat.Sync;

namespace Modbot.VRChat.Tests.Sync;

/// <summary>
/// Bans made directly in VRChat count for the person who made them. The risks are a ban counted
/// for the wrong person (Modbot's own account), a ban counted twice (pressed in Modbot, then read
/// back from the audit log), and old history locking somebody out.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class VRChatBanCountTests(PostgresFixture fixture) : SyncTestBase(fixture)
{
    private const string ModbotAccount = "usr_modbot";

    private sealed class NoPoster : IDiscordChannelPoster
    {
        public Task<bool> PostAsync(string channelId, string text, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RecordingHook : IBanLimitHook
    {
        public List<BanLimitPassed> Passed { get; } = [];

        public Task PassedAsync(BanLimitPassed passed, CancellationToken ct)
        {
            Passed.Add(passed);
            return Task.CompletedTask;
        }
    }

    private async Task ConfigureAsync(int perHour = 2)
    {
        await using var context = Database.NewContext();
        var settings = await context.GetSettingsAsync(Ct);

        settings.VRChatAccountUserId = ModbotAccount;
        settings.BanLimitsOn = true;
        settings.BanLimitsPerHour = perHour;
        settings.BanLimitsChannelId = "chan_staff";

        await context.SaveChangesAsync(Ct);
    }

    private BanLimiter NewLimiter(ModbotContext context, RecordingHook? hook = null)
        => new(
            context,
            new FactWriter(context, Clock),
            new EventPartitionMaintainer(context, Clock),
            Clock,
            new NoPoster(),
            hook is null ? [] : [hook],
            NullLogger<BanLimiter>.Instance);

    /// <summary>One audit-log pass with the ban counter on, the way the app wires it.</summary>
    private async Task RunWithCounterAsync(RecordingHook? hook = null, AuditLogSyncOptions? options = null)
    {
        await using var context = Database.NewContext();

        var sync = new GroupAuditLogSync(
            Gate,
            new FactWriter(context, Clock),
            new EventPartitionMaintainer(context, Clock),
            context,
            Clock,
            Diagnostics,
            options ?? NoCatchUp(),
            bans: new VRChatBanCounter(NewLimiter(context, hook), context, Clock));

        await sync.RunOnceAsync(Ct);
    }

    private async Task<List<BanLimitBan>> CountedAsync()
    {
        await using var context = Database.NewContext();

        return await context.BanLimitBans.AsNoTracking().ToListAsync(Ct);
    }

    [Fact]
    public async Task BansMadeInVRChat_CountForWhoMadeThem_AndPassingTheLimitIsReportedOnce()
    {
        await ConfigureAsync(perHour: 2);
        var hook = new RecordingHook();

        VRChat.Groups.Add(Entry("gaud_1", Now.AddMinutes(-30), target: "usr_a", actor: "usr_moderator"));
        VRChat.Groups.Add(Entry("gaud_2", Now.AddMinutes(-20), target: "usr_b", actor: "usr_moderator"));
        VRChat.Groups.Add(Entry("gaud_3", Now.AddMinutes(-10), target: "usr_c", actor: "usr_moderator"));

        await RunWithCounterAsync(hook);

        var counted = await CountedAsync();

        Assert.Equal(3, counted.Count);
        Assert.All(counted, b => Assert.Equal("vrchat:usr_moderator", b.PersonKey));
        Assert.All(counted, b => Assert.Equal("vrchat", b.Source));

        // The third is over the limit of two: a ban already made, so it is counted, never refused.
        var passed = Assert.Single(hook.Passed);
        Assert.Equal("vrchat:usr_moderator", passed.PersonKey);
        Assert.False(passed.Refused);

        await using var context = Database.NewContext();
        var locked = await NewLimiter(context).LockedAsync(Ct);
        Assert.Contains(locked, p => p.PersonKey == "vrchat:usr_moderator");
    }

    [Fact]
    public async Task ABanPressedInModbot_CountsOnce_ForTheModerator()
    {
        await ConfigureAsync(perHour: 10);

        ModbotUser moderator;
        await using (var context = Database.NewContext())
        {
            moderator = await TestAccounts.CreateAsync(context, "mod", TestAccounts.Password, ModbotPermissions.Ban, ct: Ct);
            moderator.VRChatUserId = "usr_mod_linked";
            await context.SaveChangesAsync(Ct);

            // What the ban button does before it asks VRChat.
            await NewLimiter(context).ReserveAsync(
                new BanLimitWho(moderator.Id, null, null, moderator.Username), "moderation-ban:1", "modbot", Ct);
        }

        // Modbot's own account made the ban in VRChat; the audit log shows it. It must not count again.
        VRChat.Groups.Add(Entry("gaud_1", Now.AddMinutes(-1), target: "usr_a", actor: ModbotAccount));

        // The same moderator banning in VRChat itself does count, for the same person.
        VRChat.Groups.Add(Entry("gaud_2", Now.AddMinutes(-2), target: "usr_b", actor: "usr_mod_linked"));

        await RunWithCounterAsync();

        var counted = await CountedAsync();

        Assert.Equal(2, counted.Count);
        Assert.All(counted, b => Assert.Equal(BanLimitPeople.ModbotKey(moderator.Id), b.PersonKey));
        Assert.Contains(counted, b => b.SourceKey == "moderation-ban:1");
        Assert.Contains(counted, b => b.SourceKey == "vrchat-audit:gaud_2");
        Assert.DoesNotContain(counted, b => b.SourceKey == "vrchat-audit:gaud_1");
    }

    [Fact]
    public async Task OldEntriesReadDuringCatchUp_LockNobody()
    {
        await ConfigureAsync(perHour: 2);
        var hook = new RecordingHook();

        for (var i = 0; i < 5; i++)
            VRChat.Groups.Add(Entry($"gaud_old{i}", Now.AddDays(-3).AddMinutes(i), target: $"usr_old{i}", actor: "usr_moderator"));

        await RunWithCounterAsync(hook, new AuditLogSyncOptions());

        Assert.Empty(await CountedAsync());
        Assert.Empty(hook.Passed);

        await using var context = Database.NewContext();
        Assert.Empty(await NewLimiter(context).LockedAsync(Ct));

        // They are still recorded as facts: only the counting skips them.
        Assert.Equal(5, (await FactsOfTypeAsync(FactType.MemberBanned)).Count);
    }
}
