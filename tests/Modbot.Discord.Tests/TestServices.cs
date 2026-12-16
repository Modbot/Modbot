using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.Discord.Bot;
using Modbot.Discord.Commands;
using Modbot.Discord.ModerationLog;
using Modbot.Discord.Tests.Fakes;
using Modbot.TestSupport;

namespace Modbot.Discord.Tests;

/// <summary>
/// The pieces the bot resolves from a scope, wired over one isolated database: a context, the
/// fact writer, the command handler and the poster. No hosted services are started.
/// </summary>
public sealed class TestServices : IAsyncDisposable
{
    private TestServices(
        IsolatedDatabase database,
        ServiceProvider provider,
        FakeClock clock,
        DiscordBotStatus status,
        RecordingChecker checker,
        FakeVRChatActions vrchat)
    {
        Database = database;
        Provider = provider;
        Clock = clock;
        Status = status;
        Checker = checker;
        VRChat = vrchat;
    }

    /// <summary>What role and ban sync asked VRChat to do.</summary>
    public FakeVRChatActions VRChat { get; }

    public IsolatedDatabase Database { get; }

    public ServiceProvider Provider { get; }

    public FakeClock Clock { get; }

    public DiscordBotStatus Status { get; }

    /// <summary>Every message the handler passed to AI moderation.</summary>
    public RecordingChecker Checker { get; }

    public FakeSecretProtector Protector { get; } = new();

    /// <summary>What the staff menus, buttons and forms asked the API's services to do.</summary>
    public FakeStaffActions Staff { get; private init; } = new();

    /// <summary>What <c>/event</c> asked the API's calendar code to do.</summary>
    public FakeCalendarActions Calendar { get; private init; } = new();

    /// <summary>What <c>/post</c> asked the API's post code to do.</summary>
    public FakePostActions Posts { get; private init; } = new();

    /// <summary>What votes asked the bot's side to post, refresh and close.</summary>
    public FakeVoteActions Votes { get; private init; } = new();

    public static async Task<TestServices> CreateAsync(PostgresFixture fixture, CancellationToken ct)
    {
        var database = await IsolatedDatabase.CreateAsync(fixture, ct);
        var clock = new FakeClock(new DateTimeOffset(2026, 9, 13, 12, 0, 0, TimeSpan.Zero));
        var status = new DiscordBotStatus();
        var protector = new FakeSecretProtector();
        var checker = new RecordingChecker();
        var vrchat = new FakeVRChatActions();
        var staff = new FakeStaffActions();
        var calendar = new FakeCalendarActions();
        var posts = new FakePostActions();
        var votes = new FakeVoteActions();

        var services = new ServiceCollection();
        services.AddSingleton<Modbot.Core.Discord.IStaffActions>(staff);
        services.AddSingleton<Modbot.Core.Calendar.ICalendarActions>(calendar);
        services.AddSingleton<Modbot.Core.Posts.IPostActions>(posts);
        services.AddSingleton<Modbot.Core.Discord.IDiscordVoteActions>(votes);
        services.AddScoped<Modbot.Core.Votes.VoteService>();
        services.AddScoped<Modbot.Discord.Votes.VotePress>();
        services.AddScoped<VoteCommand>();
        services.AddSingleton(p => new Modbot.Discord.Votes.VoteRefresher(
            p.GetRequiredService<IServiceScopeFactory>(),
            TimeSpan.FromMilliseconds(50)));
        services.AddSingleton<Modbot.Discord.Interactions.PendingConfirmations<PendingDateCancel, Modbot.Core.Calendar.CalendarCancelAnswer>>();
        services.AddSingleton<Modbot.Discord.Interactions.PendingConfirmations<PendingPost, Modbot.Core.Posts.PostNowAnswer>>();
        services.AddScoped<EventCommand>();
        services.AddScoped<PostCommand>();
        services.AddSingleton<Modbot.Discord.Interactions.PendingStaffActions>();
        services.AddScoped<Modbot.Discord.Interactions.StaffInteractionHandler>();
        services.AddDbContext<ModbotContext>(o => o.UseNpgsql(database.ConnectionString));
        services.AddSingleton<IModbotClock>(clock);
        services.AddSingleton<ISecretProtector>(protector);
        services.AddSingleton(status);
        services.AddScoped<IFactWriter, FactWriter>();
        services.AddScoped<EventPartitionMaintainer>();
        services.AddScoped<LookupQuery>();
        services.AddScoped<Modbot.Analytics.Reviews.ReviewFacts>();
        services.AddSingleton<MemberCommandLimits>();
        services.AddScoped<MeCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(VerifyCommand.LimitsKey);
        services.AddScoped<VerifyCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(EventsCommand.LimitsKey);
        services.AddScoped<EventsCommand>();
        services.AddScoped<GateCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(RemindMeCommand.LimitsKey);
        services.AddScoped<RemindMeCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(NotifyCommand.LimitsKey);
        services.AddScoped<NotifyCommand>();
        services.AddScoped<Modbot.Discord.Calendar.EventReminderMessages>();

        // /report and Report to mods, with the real notification pipeline (no channels): the tests
        // read what it wrote.
        services.AddScoped<Modbot.Core.Notifications.INotifier>(p => new Modbot.Core.Notifications.Notifier(
            p.GetRequiredService<ModbotContext>(),
            p.GetRequiredService<IModbotClock>(),
            []));
        services.AddScoped<Modbot.Analytics.Reports.MemberReports>();
        services.AddSingleton<Modbot.Discord.Interactions.PendingReports>();
        services.AddScoped<ReportCommand>();
        services.AddScoped<ProfileCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(FindCommand.LimitsKey);
        services.AddScoped<FindCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(BirthdayCommand.LimitsKey);
        services.AddScoped<BirthdayCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(TermCommand.LimitsKey);
        services.AddScoped<TermCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(RuleCommand.LimitsKey);
        services.AddScoped<RuleCommand>();
        services.AddKeyedSingleton<MemberCommandLimits>(SupporterCodeCommand.LimitsKey);
        services.AddScoped<SupporterCodeCommand>();
        services.AddScoped<DiscordCommandHandler>();
        services.AddScoped<ModerationLogPoster>();
        services.AddScoped<Modbot.Discord.Instances.InstanceAnnouncer>();
        services.AddSingleton<Modbot.Discord.Calendar.OldPostRefusals>();
        services.AddScoped<Modbot.Discord.Calendar.CalendarDiscordPublisher>();
        services.AddScoped<Modbot.Core.Posts.PostClaim>();
        services.AddScoped<Modbot.Discord.Posts.PostDiscordSender>();
        services.AddScoped<Modbot.Analytics.Giveaways.GiveawayRuleChecker>();
        services.AddScoped<Modbot.Analytics.Giveaways.GiveawayDrawer>();
        services.AddScoped<Modbot.Discord.Giveaways.GiveawayReactions>();
        services.AddScoped<Modbot.Discord.Giveaways.GiveawayDiscordPublisher>();
        services.AddScoped<Modbot.Discord.ServerIndex.DiscordServerIndex>();
        services.AddScoped<Modbot.Discord.Permissions.DiscordPermissionWatch>();
        services.AddSingleton<Modbot.Discord.Messages.MessageRemovalLedger>();
        services.AddScoped<Modbot.Discord.Messages.DiscordMessageLog>(sp => new Modbot.Discord.Messages.DiscordMessageLog(
            sp.GetRequiredService<ModbotContext>(), sp.GetRequiredService<IModbotClock>(), TimeSpan.Zero,
            ledger: sp.GetRequiredService<Modbot.Discord.Messages.MessageRemovalLedger>()));
        services.AddSingleton<Modbot.Core.Discord.DiscordLinkSignal>();
        services.AddScoped<Modbot.Discord.Linking.LinkedRoles>();
        services.AddScoped<Modbot.Discord.Linking.LinkPrompt>();
        services.AddScoped<Modbot.Discord.Linking.LinkNudges>();
        services.AddSingleton<Modbot.Discord.Welcome.OnboardingCheck>();
        services.AddScoped<Modbot.Discord.Welcome.SmartWelcome>();
        services.AddSingleton<Modbot.Discord.Gate.JoinGateState>();
        services.AddSingleton<Modbot.Core.Captcha.CaptchaCheckState>();
        services.AddScoped<Modbot.Core.Captcha.CaptchaTickets>();
        services.AddScoped<Modbot.Discord.Gate.JoinGate>();
        services.AddScoped<Modbot.Discord.Tickets.DiscordTickets>();
        services.AddScoped<Modbot.Analytics.Messages.MessagePartitionMaintainer>();
        services.AddScoped<Modbot.Discord.Messages.DiscordMessageStore>();
        services.AddScoped<Modbot.Discord.Messages.DiscordMessageHandler>();
        services.AddScoped<Modbot.Discord.Members.DiscordEventRecorder>();
        services.AddScoped<Modbot.Discord.Members.DiscordBanList>();
        services.AddScoped<Modbot.Analytics.DailyTotals.IDailyTotalCounter, Modbot.Analytics.DailyTotals.DailyTotalCounter>();
        services.AddSingleton(checker);
        services.AddScoped<Modbot.Core.Moderation.IModerationChecker>(p => p.GetRequiredService<RecordingChecker>());
        services.AddSingleton<Modbot.Core.Moderation.IVRChatModerationActions>(vrchat);
        services.AddScoped<Modbot.Discord.Sync.CopyRecords>();
        services.AddScoped<Modbot.Discord.Sync.RoleSync>();
        services.AddScoped<Modbot.Discord.Sync.BanSync>();
        services.AddScoped<Modbot.Discord.Sync.StaffRoleSync>();
        services.AddScoped<Modbot.Analytics.Lists.ListRolePlanner>();
        services.AddScoped<Modbot.Discord.Sync.ListRoleSync>();
        services.AddScoped<Modbot.Core.Supporters.SupporterIntake>();
        services.AddScoped<Modbot.Discord.Supporters.SupporterRoles>();
        services.AddScoped<Modbot.Discord.RoleMenus.RoleMenuPress>();
        services.AddScoped<Modbot.Discord.Invites.InviteTracker>();

        var provider = services.BuildServiceProvider();
        var built = new TestServices(database, provider, clock, status, checker, vrchat)
        {
            Staff = staff,
            Calendar = calendar,
            Posts = posts,
            Votes = votes,
        };

        // Facts in these tests all fall around the fake clock's month.
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<EventPartitionMaintainer>().EnsureAsync(ct);

        return built;
    }

    public IServiceScope Scope() => Provider.CreateScope();

    public async Task ConfigureAsync(Action<Settings> change, CancellationToken ct)
    {
        await using var db = Database.NewContext();
        var settings = await db.GetSettingsAsync(ct);
        change(settings);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Adds a route sending to <paramref name="channelId"/>. Every moderation action unless told otherwise.</summary>
    public async Task<DiscordEventRoute> AddRouteAsync(
        string channelId,
        IEnumerable<string>? types = null,
        Action<DiscordEventRoute>? more = null,
        CancellationToken ct = default)
    {
        await using var db = Database.NewContext();
        var position = await db.DiscordEventRoutes.MaxAsync(r => (int?)r.Position, ct) ?? -1;

        var route = new DiscordEventRoute
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            EventTypes = (types ?? Modbot.Core.Discord.ModerationLogEvents.Allowed).ToList(),
            Position = position + 1,
        };
        more?.Invoke(route);

        db.DiscordEventRoutes.Add(route);
        await db.SaveChangesAsync(ct);
        return route;
    }

    public async Task ChangeRouteAsync(Guid id, Action<DiscordEventRoute> change, CancellationToken ct)
    {
        await using var db = Database.NewContext();
        var route = await db.DiscordEventRoutes.FirstAsync(r => r.Id == id, ct);
        change(route);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Where a channel has got to, or null when it has no row.</summary>
    public async Task<DiscordEventChannel?> ChannelPlaceAsync(string channelId, CancellationToken ct)
    {
        await using var db = Database.NewContext();
        return await db.DiscordEventChannels.AsNoTracking().FirstOrDefaultAsync(c => c.ChannelId == channelId, ct);
    }

    public async Task<Settings> SettingsAsync(CancellationToken ct)
    {
        await using var db = Database.NewContext();
        return await db.Settings.AsNoTracking().FirstAsync(s => s.Id == 1, ct);
    }

    /// <summary>Writes one audit-log style fact, shaped like the ones the audit sync produces.</summary>
    public async Task<long> WriteAuditFactAsync(
        string type,
        string subjectId,
        string? actorId = null,
        string? actorDisplayName = null,
        string? description = null,
        DateTimeOffset? at = null,
        CancellationToken ct = default)
    {
        var data = new JsonObject
        {
            ["eventType"] = "group." + type[(type.LastIndexOf('.') + 1)..],
            ["auditEntryId"] = "gaud_" + Guid.NewGuid().ToString("n"),
        };

        if (actorDisplayName is not null)
            data["actorDisplayName"] = actorDisplayName;

        if (description is not null)
            data["description"] = description;

        return await WriteFactAsync(new FactRecord
        {
            Type = type,
            OccurredAt = at ?? Clock.UtcNow,
            SubjectPlatform = FactPlatform.VRChat,
            SubjectId = subjectId,
            ActorPlatform = actorId is null ? null : FactPlatform.VRChat,
            ActorId = actorId,
            Source = FactSource.AuditLog,
            Data = data,
        }, ct);
    }

    public async Task<long> WriteFactAsync(FactRecord fact, CancellationToken ct)
    {
        using var scope = Scope();
        await scope.ServiceProvider.GetRequiredService<EventPartitionMaintainer>().EnsureForAsync(fact.OccurredAt, ct);
        var result = await scope.ServiceProvider.GetRequiredService<IFactWriter>().WriteAsync(fact, ct);
        return result.Id;
    }

    public async Task<IReadOnlyList<ModbotEvent>> FactsOfTypeAsync(string type, CancellationToken ct)
    {
        await using var db = Database.NewContext();
        return await db.Events.AsNoTracking().Where(e => e.Type == type).OrderBy(e => e.Id).ToListAsync(ct);
    }

    /// <summary>The cause rows of every fact of this type, oldest fact first.</summary>
    public async Task<IReadOnlyList<FactCause>> CausesOfTypeAsync(string type, CancellationToken ct)
    {
        await using var db = Database.NewContext();
        var facts = db.Events.AsNoTracking().Where(e => e.Type == type).Select(e => e.Id);
        return await db.FactCauses.AsNoTracking().Where(c => facts.Contains(c.FactId)).OrderBy(c => c.FactId).ToListAsync(ct);
    }

    public async Task<long> NewestFactIdAsync(CancellationToken ct)
    {
        await using var db = Database.NewContext();
        return await db.Events.AsNoTracking().MaxAsync(e => (long?)e.Id, ct) ?? 0;
    }

    public async Task AddProfileAsync(string userId, string displayName, Action<VRChatUser>? more = null, CancellationToken ct = default)
    {
        await using var db = Database.NewContext();
        var user = new VRChatUser
        {
            UserId = userId,
            DisplayName = displayName,
            FirstSeenAt = Clock.UtcNow,
            LastSeenAt = Clock.UtcNow,
            LastRefreshedAt = Clock.UtcNow,
        };
        more?.Invoke(user);
        db.VRChatUsers.Add(user);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A Modbot account with this Discord account connected, holding these permissions.</summary>
    /// <param name="proven">
    /// False for an id typed in before proving existed, which counts only until
    /// <see cref="StaffDiscord.TypedIdsEnd"/>.
    /// </param>
    public async Task<ModbotUser> LinkedAccountAsync(
        string discordUserId, ModbotPermissions permissions, bool disabled = false, CancellationToken ct = default, bool proven = true)
    {
        await using var db = Database.NewContext();
        var user = await TestAccounts.CreateAsync(db, "user_" + Guid.NewGuid().ToString("n")[..8], TestAccounts.Password, permissions, linked: true, ct);
        user.DiscordUserId = discordUserId;
        user.DiscordUsername = proven ? "someone" : null;
        user.DiscordVerifiedAt = proven ? Clock.UtcNow : null;
        user.IsDisabled = disabled;
        await db.SaveChangesAsync(ct);
        return user;
    }

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        await Database.DisposeAsync();
    }
}
