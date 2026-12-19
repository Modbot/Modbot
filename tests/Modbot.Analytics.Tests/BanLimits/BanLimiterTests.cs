using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;

namespace Modbot.Analytics.Tests.BanLimits;

/// <summary>
/// How many people one person may ban in an hour and a day. The risk is a ban that slips past the
/// limit (two at once, a ban counted twice, one that is not counted), and a lock nobody can lift.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class BanLimiterTests : AnalyticsTestBase
{
    private const string Channel = "chan_staff";

    public BanLimiterTests(PostgresFixture fixture) : base(fixture) { }

    private sealed class RecordingPoster : IDiscordChannelPoster
    {
        private readonly List<(string Channel, string Text)> _posts = [];

        public IReadOnlyList<(string Channel, string Text)> Posts
        {
            get
            {
                lock (_posts)
                    return _posts.ToList();
            }
        }

        public Task<bool> PostAsync(string channelId, string text, CancellationToken ct = default)
        {
            lock (_posts)
                _posts.Add((channelId, text));

            return Task.FromResult(true);
        }
    }

    private sealed class RecordingHook : IBanLimitHook
    {
        private readonly List<BanLimitPassed> _passed = [];

        public IReadOnlyList<BanLimitPassed> Passed
        {
            get
            {
                lock (_passed)
                    return _passed.ToList();
            }
        }

        public Task PassedAsync(BanLimitPassed passed, CancellationToken ct)
        {
            lock (_passed)
                _passed.Add(passed);

            return Task.CompletedTask;
        }
    }

    private BanLimiter NewLimiter(ModbotContext context, RecordingPoster poster, RecordingHook? hook = null)
        => new(
            context,
            new FactWriter(context, Clock),
            new EventPartitionMaintainer(context, Clock),
            Clock,
            poster,
            hook is null ? [] : [hook],
            NullLogger<BanLimiter>.Instance);

    private async Task ConfigureAsync(Action<Settings> change)
    {
        await using var context = Database.NewContext();
        var settings = await context.GetSettingsAsync(Ct);

        settings.BanLimitsChannelId = Channel;
        change(settings);

        await context.SaveChangesAsync(Ct);
    }

    private async Task<ModbotUser> NewAccountAsync(string name, ModbotPermissions permissions = ModbotPermissions.Ban)
    {
        await using var context = Database.NewContext();

        return await TestAccounts.CreateAsync(context, name, TestAccounts.Password, permissions, ct: Ct);
    }

    private static BanLimitWho Who(ModbotUser user) => new(user.Id, null, null, user.Username);

    private static string KeyOf(ModbotUser user) => BanLimitPeople.ModbotKey(user.Id);

    /// <summary>Reserves <paramref name="count"/> bans one after the other, each with its own key.</summary>
    private static async Task<BanLimitDecision> ReserveManyAsync(BanLimiter limiter, ModbotUser user, int count, string prefix)
    {
        BanLimitDecision? last = null;

        for (var i = 0; i < count; i++)
            last = await limiter.ReserveAsync(Who(user), $"{prefix}-{i}", "modbot", Ct);

        return last!;
    }

    private async Task<int> FactCountAsync(string type, string personKey)
    {
        await using var context = Database.NewContext();

        return await context.Events.AsNoTracking().CountAsync(e => e.Type == type && e.SubjectId == personKey, Ct);
    }

    [Fact]
    public async Task EleventhBanInAnHour_IsRefused_AlertsOnce_AndWritesOneLockEntry()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var poster = new RecordingPoster();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster);

        var tenth = await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.True(tenth.Allowed);
        Assert.Equal(10, tenth.InHour);
        Assert.Empty(poster.Posts);

        var eleventh = await limiter.ReserveAsync(Who(alice), "ban-10", "modbot", Ct);
        Assert.False(eleventh.Allowed);
        Assert.True(eleventh.PassedNow);
        Assert.Equal(10, eleventh.InHour);
        Assert.NotNull(eleventh.FreeAt);

        var twelfth = await limiter.ReserveAsync(Who(alice), "ban-11", "modbot", Ct);
        Assert.False(twelfth.Allowed);
        Assert.False(twelfth.PassedNow);

        var post = Assert.Single(poster.Posts);
        Assert.Equal(Channel, post.Channel);
        Assert.Contains("alice", post.Text);
        Assert.Contains("10", post.Text);

        Assert.Equal(1, await FactCountAsync(FactType.BanLimitLocked, KeyOf(alice)));

        await using var check = Database.NewContext();
        Assert.Equal(10, await check.BanLimitBans.CountAsync(b => b.PersonKey == KeyOf(alice), Ct));
    }

    [Fact]
    public async Task ThirtyFirstBanInADay_IsRefused()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        // Three batches of ten, an hour apart, so the hourly limit is never the one that stops them.
        for (var batch = 0; batch < 3; batch++)
        {
            var last = await ReserveManyAsync(limiter, alice, 10, $"batch{batch}");
            Assert.True(last.Allowed);
            Clock.Advance(TimeSpan.FromMinutes(61));
        }

        var decision = await limiter.ReserveAsync(Who(alice), "one-too-many", "modbot", Ct);

        Assert.False(decision.Allowed);
        Assert.Equal(30, decision.InDay);
        Assert.Equal(0, decision.InHour);

        await using var check = Database.NewContext();
        var person = await check.BanLimitPeople.AsNoTracking().SingleAsync(p => p.PersonKey == KeyOf(alice), Ct);
        Assert.Equal("day", person.LockedWhy);
    }

    [Fact]
    public async Task TwoBansAtOnce_OnSeparateConnections_OnlyOneTakesTheLastPlace()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using (var first = Database.NewContext())
            await ReserveManyAsync(NewLimiter(first, new RecordingPoster()), alice, 9, "early");

        await using var contextA = Database.NewContext();
        await using var contextB = Database.NewContext();
        var limiterA = NewLimiter(contextA, new RecordingPoster());
        var limiterB = NewLimiter(contextB, new RecordingPoster());

        var decisions = await Task.WhenAll(
            Task.Run(() => limiterA.ReserveAsync(Who(alice), "race-a", "modbot", Ct), Ct),
            Task.Run(() => limiterB.ReserveAsync(Who(alice), "race-b", "discord", Ct), Ct));

        Assert.Equal(1, decisions.Count(d => d.Allowed));

        await using var check = Database.NewContext();
        Assert.Equal(10, await check.BanLimitBans.CountAsync(b => b.PersonKey == KeyOf(alice), Ct));
    }

    [Fact]
    public async Task TheLockEnds_WhenTheOldBansAgeOut()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct)).Allowed);

        var locked = Assert.Single(await limiter.LockedAsync(Ct));
        Assert.Equal(KeyOf(alice), locked.PersonKey);
        Assert.Equal("hour", locked.Window);

        Clock.Advance(TimeSpan.FromMinutes(61));

        Assert.Empty(await limiter.LockedAsync(Ct));

        var after = await limiter.ReserveAsync(Who(alice), "later", "modbot", Ct);
        Assert.True(after.Allowed);
        Assert.Equal(1, after.InHour);
    }

    [Fact]
    public async Task TheSameBanKey_CountsOnce()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        var first = await limiter.ReserveAsync(Who(alice), "same", "modbot", Ct);
        var second = await limiter.ReserveAsync(Who(alice), "same", "modbot", Ct);

        Assert.True(first.Allowed);
        Assert.False(first.AlreadyCounted);
        Assert.True(second.Allowed);
        Assert.True(second.AlreadyCounted);
        Assert.Equal(1, second.InHour);

        await using var check = Database.NewContext();
        Assert.Equal(1, await check.BanLimitBans.CountAsync(b => b.SourceKey == "same", Ct));
    }

    [Fact]
    public async Task ABanReservedInModbot_AndReadBackFromVRChat_CountsOnce()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        var madeAt = Clock.UtcNow;
        await limiter.ReserveAsync(Who(alice), "vrchat:grp_x:usr_target", "modbot", Ct);

        Clock.Advance(TimeSpan.FromMinutes(2));

        // The audit log names her by her VRChat id, which her account is linked to.
        var readBack = await limiter.RecordAsync(
            new BanLimitWho(null, alice.VRChatUserId, null, alice.Username),
            madeAt,
            "vrchat:grp_x:usr_target",
            "vrchat",
            Ct);

        Assert.True(readBack.AlreadyCounted);
        Assert.Equal(KeyOf(alice), readBack.PersonKey);
        Assert.Equal(1, readBack.InHour);

        await using var check = Database.NewContext();
        Assert.Equal(1, await check.BanLimitBans.CountAsync(Ct));
    }

    [Fact]
    public async Task BansMadeInVRChat_CountWithModbotBans_AndTheHookFiresOnTheEleventh()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var poster = new RecordingPoster();
        var hook = new RecordingHook();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster, hook);

        await ReserveManyAsync(limiter, alice, 5, "modbot");

        Clock.Advance(TimeSpan.FromMinutes(30));
        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);

        BanLimitDecision? last = null;
        for (var i = 0; i < 5; i++)
        {
            last = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromMinutes(10 + i), $"vrchat-{i}", "vrchat", Ct);
            Assert.True(last.Allowed);
            Assert.False(last.PassedNow);
        }

        // Ten in all: at the limit, not over it.
        Assert.Equal(10, last!.InHour);
        Assert.Empty(hook.Passed);
        Assert.Empty(poster.Posts);

        var eleventh = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromMinutes(20), "vrchat-5", "vrchat", Ct);

        Assert.True(eleventh.Allowed);
        Assert.True(eleventh.PassedNow);
        Assert.Equal(11, eleventh.InHour);

        var passed = Assert.Single(hook.Passed);
        Assert.False(passed.Refused);
        Assert.Equal(KeyOf(alice), passed.PersonKey);
        Assert.Equal(11, passed.Count);
        Assert.Equal("hour", passed.Window);

        Assert.Single(poster.Posts);
        Assert.Equal(1, await FactCountAsync(FactType.BanLimitLocked, KeyOf(alice)));
    }

    [Fact]
    public async Task RefusedInModbot_ThenABanMadeInVRChat_AlertsAndFiresTheHook_OncePerStretch()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var poster = new RecordingPoster();
        var hook = new RecordingHook();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster, hook);

        await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct)).Allowed);

        var refusal = Assert.Single(hook.Passed);
        Assert.True(refusal.Refused);
        Assert.Single(poster.Posts);

        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);
        Clock.Advance(TimeSpan.FromMinutes(1));

        var first = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromSeconds(10), "vrchat-0", "vrchat", Ct);
        Assert.True(first.Allowed);
        Assert.True(first.PassedNow);

        Assert.Equal(2, hook.Passed.Count);
        var made = hook.Passed[1];
        Assert.False(made.Refused);
        Assert.Equal(KeyOf(alice), made.PersonKey);
        Assert.Equal(11, made.Count);
        Assert.Equal("hour", made.Window);
        Assert.Equal(2, poster.Posts.Count);
        Assert.Equal(2, await FactCountAsync(FactType.BanLimitLocked, KeyOf(alice)));

        // The same stretch: more bans made in VRChat tell nobody again.
        var second = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromSeconds(5), "vrchat-1", "vrchat", Ct);
        Assert.False(second.PassedNow);
        Assert.Equal(2, hook.Passed.Count);
        Assert.Equal(2, poster.Posts.Count);
        Assert.Equal(2, await FactCountAsync(FactType.BanLimitLocked, KeyOf(alice)));
    }

    [Fact]
    public async Task RefusedInModbot_ThenABanMadeInVRChat_WithTheRoleSwitchOff_StillAlerts()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(s => s.BanLimitsRemovesRoles = false);
        var poster = new RecordingPoster();
        var hook = new RecordingHook();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster, hook);

        await ReserveManyAsync(limiter, alice, 10, "ban");
        await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct);

        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);
        var made = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromSeconds(10), "vrchat-0", "vrchat", Ct);

        // The limiter does not know the role switch: it tells staff and the hook, and the hook decides.
        Assert.True(made.PassedNow);
        Assert.Equal(2, poster.Posts.Count);
        Assert.False(hook.Passed[^1].Refused);
    }

    [Fact]
    public async Task TheSameVRChatBanTwice_ActsOnce_AlsoWhenTwoArriveTogether()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var hookA = new RecordingHook();
        var hookB = new RecordingHook();

        await using (var first = Database.NewContext())
        {
            var limiter = NewLimiter(first, new RecordingPoster());
            await ReserveManyAsync(limiter, alice, 10, "ban");
            await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct);
        }

        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);
        var madeAt = Clock.UtcNow - TimeSpan.FromSeconds(10);

        await using var contextA = Database.NewContext();
        await using var contextB = Database.NewContext();
        var limiterA = NewLimiter(contextA, new RecordingPoster(), hookA);
        var limiterB = NewLimiter(contextB, new RecordingPoster(), hookB);

        var decisions = await Task.WhenAll(
            Task.Run(() => limiterA.RecordAsync(vrchatWho, madeAt, "vrchat-same", "vrchat", Ct), Ct),
            Task.Run(() => limiterB.RecordAsync(vrchatWho, madeAt, "vrchat-same", "vrchat", Ct), Ct));

        Assert.Equal(1, decisions.Count(d => d.PassedNow));
        Assert.Equal(1, hookA.Passed.Count + hookB.Passed.Count);

        await using var check = Database.NewContext();
        Assert.Equal(11, await check.BanLimitBans.CountAsync(b => b.PersonKey == KeyOf(alice), Ct));

        var again = await limiterA.RecordAsync(vrchatWho, madeAt, "vrchat-same", "vrchat", Ct);
        Assert.True(again.AlreadyCounted);
        Assert.False(again.PassedNow);
        Assert.Equal(1, hookA.Passed.Count + hookB.Passed.Count);
    }

    [Fact]
    public async Task AfterAnUnlock_ANewStretchActsAgain()
    {
        var alice = await NewAccountAsync("alice");
        var bob = await NewAccountAsync("bob", ModbotPermissions.ManageSettings);
        await ConfigureAsync(_ => { });
        var hook = new RecordingHook();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster(), hook);

        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);

        await ReserveManyAsync(limiter, alice, 10, "ban");
        await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct);
        Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromSeconds(10), "vrchat-0", "vrchat", Ct)).PassedNow);
        Assert.Equal(2, hook.Passed.Count);

        Assert.Equal(BanLimitUnlockResult.Unlocked, await limiter.UnlockAsync(KeyOf(alice), bob.Id, bob.Username, Ct));

        // A new stretch: ten more in Modbot, refused, then one made in VRChat.
        Clock.Advance(TimeSpan.FromSeconds(1));
        await ReserveManyAsync(limiter, alice, 10, "again");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused-again", "modbot", Ct)).Allowed);
        Assert.Equal(3, hook.Passed.Count);

        Clock.Advance(TimeSpan.FromSeconds(30));
        var made = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromSeconds(5), "vrchat-1", "vrchat", Ct);

        Assert.True(made.PassedNow);
        Assert.Equal(4, hook.Passed.Count);
        Assert.False(hook.Passed[3].Refused);
    }

    [Fact]
    public async Task RefusedInModbot_ThenAnOldBanReadFromVRChat_TellsNobody()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var hook = new RecordingHook();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster(), hook);

        await ReserveManyAsync(limiter, alice, 10, "ban");
        await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct);

        var vrchatWho = new BanLimitWho(null, alice.VRChatUserId, null, alice.Username);
        var old = await limiter.RecordAsync(vrchatWho, Clock.UtcNow - TimeSpan.FromHours(25), "vrchat-old", "vrchat", Ct);

        Assert.False(old.PassedNow);
        Assert.Single(hook.Passed);
    }

    [Fact]
    public async Task ABanOlderThanADay_IsNotCounted()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        var old = await limiter.RecordAsync(Who(alice), Clock.UtcNow - TimeSpan.FromHours(25), "old", "vrchat", Ct);

        Assert.Equal(0, old.InDay);
        Assert.Equal(0, old.InHour);

        var tenth = await ReserveManyAsync(limiter, alice, 10, "fresh");
        Assert.True(tenth.Allowed);
        Assert.Equal(10, tenth.InHour);
    }

    [Fact]
    public async Task Unlock_IsRefusedForYourself_AndLiftedByAnotherAccount_Once()
    {
        var alice = await NewAccountAsync("alice");
        var bob = await NewAccountAsync("bob", ModbotPermissions.ManageSettings);
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct)).Allowed);

        var self = await limiter.UnlockAsync(KeyOf(alice), alice.Id, alice.Username, Ct);
        Assert.Equal(BanLimitUnlockResult.Yourself, self);
        Assert.Single(await limiter.LockedAsync(Ct));
        Assert.Equal(0, await FactCountAsync(FactType.BanLimitUnlocked, KeyOf(alice)));

        var lifted = await limiter.UnlockAsync(KeyOf(alice), bob.Id, bob.Username, Ct);
        Assert.Equal(BanLimitUnlockResult.Unlocked, lifted);
        Assert.Empty(await limiter.LockedAsync(Ct));
        Assert.Equal(1, await FactCountAsync(FactType.BanLimitUnlocked, KeyOf(alice)));

        // The count starts again from the moment of the unlock.
        Clock.Advance(TimeSpan.FromSeconds(1));
        var again = await limiter.ReserveAsync(Who(alice), "after-unlock", "modbot", Ct);
        Assert.True(again.Allowed);
        Assert.Equal(1, again.InHour);

        var further = await limiter.UnlockAsync(KeyOf(alice), bob.Id, bob.Username, Ct);
        Assert.Equal(BanLimitUnlockResult.NotLocked, further);
        Assert.Equal(1, await FactCountAsync(FactType.BanLimitUnlocked, KeyOf(alice)));
    }

    [Fact]
    public async Task WithTheLimitsOff_NothingIsCounted()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(s => s.BanLimitsOn = false);
        var poster = new RecordingPoster();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster);

        var last = await ReserveManyAsync(limiter, alice, 15, "ban");
        var recorded = await limiter.RecordAsync(Who(alice), Clock.UtcNow, "vrchat-ban", "vrchat", Ct);

        Assert.True(last.Allowed);
        Assert.Null(last.PersonKey);
        Assert.Equal(0, last.InHour);
        Assert.True(recorded.Allowed);
        Assert.Empty(poster.Posts);

        await using var check = Database.NewContext();
        Assert.Equal(0, await check.BanLimitBans.CountAsync(Ct));
    }

    [Fact]
    public async Task Check_CountsNothing_AndRefusesOnlyAtTheLimit_AlertingOnce()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });
        var poster = new RecordingPoster();

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, poster);

        await ReserveManyAsync(limiter, alice, 9, "ban");

        var below = await limiter.CheckAsync(Who(alice), Ct);
        Assert.True(below.Allowed);
        Assert.Equal(9, below.InHour);

        await limiter.ReserveAsync(Who(alice), "ban-9", "modbot", Ct);

        var at = await limiter.CheckAsync(Who(alice), Ct);
        Assert.False(at.Allowed);
        Assert.True(at.PassedNow);
        Assert.Equal(10, at.InHour);
        Assert.NotNull(at.FreeAt);

        var again = await limiter.CheckAsync(Who(alice), Ct);
        Assert.False(again.Allowed);
        Assert.False(again.PassedNow);

        Assert.Single(poster.Posts);
        Assert.Equal(1, await FactCountAsync(FactType.BanLimitLocked, KeyOf(alice)));

        await using var check = Database.NewContext();
        Assert.Equal(10, await check.BanLimitBans.CountAsync(b => b.PersonKey == KeyOf(alice), Ct));
    }

    [Fact]
    public async Task Check_WithTheLimitsOff_AllowsAndCountsNothing()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(s => s.BanLimitsOn = false);

        await using var context = Database.NewContext();
        var decision = await NewLimiter(context, new RecordingPoster()).CheckAsync(Who(alice), Ct);

        Assert.True(decision.Allowed);
        Assert.Null(decision.PersonKey);
    }

    [Fact]
    public async Task Release_GivesBackThePlaceOfABanThatWasNeverMade()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        await ReserveManyAsync(limiter, alice, 10, "ban");
        await limiter.ReleaseAsync("ban-9", Ct);

        var next = await limiter.ReserveAsync(Who(alice), "replacement", "modbot", Ct);

        Assert.True(next.Allowed);
        Assert.Equal(10, next.InHour);

        await using var check = Database.NewContext();
        Assert.Equal(0, await check.BanLimitBans.CountAsync(b => b.SourceKey == "ban-9", Ct));
    }

    [Fact]
    public async Task IsLocked_IsTrueOnlyForTheLockedPerson_AndFalseOnceTheLimitsAreOff()
    {
        var alice = await NewAccountAsync("alice");
        var bob = await NewAccountAsync("bob");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct)).Allowed);

        Assert.True(await limiter.IsLockedAsync(Who(alice), Ct));
        Assert.False(await limiter.IsLockedAsync(Who(bob), Ct));

        // Her VRChat id reaches the same person, so the role switch finds her under it too.
        Assert.True(await limiter.IsLockedAsync(new BanLimitWho(null, alice.VRChatUserId, null, alice.Username), Ct));

        await ConfigureAsync(s => s.BanLimitsOn = false);

        await using var fresh = Database.NewContext();
        Assert.False(await NewLimiter(fresh, new RecordingPoster()).IsLockedAsync(Who(alice), Ct));
    }

    [Fact]
    public async Task Locked_ListsNobodyOnceTheLimitsAreOff_AndHerAgainWhenTheyAreBackOn()
    {
        var alice = await NewAccountAsync("alice");
        await ConfigureAsync(_ => { });

        await using var context = Database.NewContext();
        var limiter = NewLimiter(context, new RecordingPoster());

        await ReserveManyAsync(limiter, alice, 10, "ban");
        Assert.False((await limiter.ReserveAsync(Who(alice), "refused", "modbot", Ct)).Allowed);
        Assert.Single(await limiter.LockedAsync(Ct));

        await ConfigureAsync(s => s.BanLimitsOn = false);

        await using var off = Database.NewContext();
        Assert.Empty(await NewLimiter(off, new RecordingPoster()).LockedAsync(Ct));

        await ConfigureAsync(s => s.BanLimitsOn = true);

        await using var on = Database.NewContext();
        Assert.Single(await NewLimiter(on, new RecordingPoster()).LockedAsync(Ct));
    }
}
