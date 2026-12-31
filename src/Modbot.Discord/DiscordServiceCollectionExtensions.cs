using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Core.Moderation;
using Modbot.Core.Time;
using Modbot.Discord.Alerts;
using Modbot.Discord.Bot;
using Modbot.Discord.Commands;
using Modbot.Discord.Gateway;
using Modbot.Discord.Insights;
using Modbot.Discord.Instances;
using Modbot.Discord.Members;
using Modbot.Discord.Linking;
using Modbot.Discord.Messages;
using Modbot.Discord.ModerationLog;
using Modbot.Discord.ServerIndex;

namespace Modbot.Discord;

/// <summary>
/// Registers what Modbot does with Discord: a direct message to one person, and the bot of
/// foundation §9 -- a gateway session, three slash commands, and events sent to channels by route.
/// </summary>
/// <remarks>
/// Registered unconditionally, like the VRChat gate: the bot reads its token from the database
/// and does nothing until one is stored, so a deployment without Discord pays for one settings
/// read every ten seconds and nothing else.
/// </remarks>
public static class DiscordServiceCollectionExtensions
{
    public static IServiceCollection AddModbotDiscord(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpClient(nameof(DiscordRestMessenger));
        services.AddScoped<IDiscordMessenger, DiscordRestMessenger>();

        services.TryAddSingleton<DiscordBotOptions>();
        services.TryAddSingleton<ModerationLogOptions>();
        // IPictures, when the VRChat side is there, so an event cover linked from VRChat can be
        // fetched with its session (calendar design §15.2).
        services.TryAddSingleton<IDiscordGatewayFactory>(p => new DiscordNetGatewayFactory(p.GetService<Core.Files.IPictures>(), p.GetService<IModbotClock>()));

        // The pictures on cards (Discord embeds design §3). A singleton, so what one pass fetched
        // the next one does not fetch again. IPictures comes from the VRChat side and is absent in
        // a host without it; every card then goes without a picture rather than failing to post.
        services.TryAddSingleton(p => new Cards.CardPictures(p.GetService<Core.Files.IPictures>()));

        services.AddSingleton<DiscordBotStatus>();
        services.AddSingleton<IDiscordBotStatus>(p => p.GetRequiredService<DiscordBotStatus>());

        services.AddSingleton<DiscordBotService>();
        services.AddHostedService(p => p.GetRequiredService<DiscordBotService>());
        services.AddHostedService<ModerationLogService>();

        // Its own loop: a deleted announcements channel must not hold up the
        // moderation log, which is the record rather than a notice board.
        services.AddHostedService<InstanceAnnounceService>();

        // Old calendar posts Discord would not let the bot delete, kept between passes so each is
        // asked about once a day and not every twenty seconds.
        services.TryAddSingleton<Calendar.OldPostRefusals>();

        // The calendar's server events and channel posts (calendar design §9). Its own loop too.
        services.AddScoped<Calendar.CalendarDiscordPublisher>();
        services.AddScoped<Calendar.CalendarFirstJoinPost>();
        services.AddScoped<Calendar.CalendarInviteMessages>();
        services.AddScoped<Calendar.EventRecapPost>();
        services.AddScoped<Calendar.EventInterestSnapshot>();
        services.AddScoped<Calendar.EventSummaryPost>();
        services.AddScoped<Calendar.MemberMilestonePost>();
        services.AddHostedService<Calendar.CalendarDiscordService>();

        // Posts from the Marketing tab (posts design §3.5): its own loop, the calendar's shape, and
        // the Marketing tab's edit, delete and publish on a post already on Discord.
        services.TryAddScoped<Core.Posts.PostClaim>();
        services.AddScoped<Posts.PostDiscordSender>();
        services.AddHostedService<Posts.PostDiscordService>();
        services.AddSingleton<Core.Posts.IDiscordPostActions>(
            p => new Posts.DiscordPostActions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));
        services.AddScoped<RoleMenus.RoleMenuPress>();

        // Which invite each new member used, and the Invites tab's read and make (invite tracking).
        services.AddScoped<Invites.InviteTracker>();
        services.AddSingleton<Core.Discord.IDiscordInviteActions>(
            p => new Invites.DiscordInviteActions(
                () => p.GetRequiredService<DiscordBotService>().ReadyGateway,
                p.GetRequiredService<IServiceScopeFactory>()));
        // Server snapshots: the page's read of the roles and channels, and putting permissions back.
        services.AddSingleton<Core.Discord.IDiscordSnapshotActions>(
            p => new Snapshots.DiscordSnapshotActions(
                () => p.GetRequiredService<DiscordBotService>().ReadyGateway,
                p.GetRequiredService<IServiceScopeFactory>()));
        // The API's channel writes and live reads of messages and server events: one class, two faces.
        services.AddSingleton(
            p => new Channels.DiscordChannelActions(
                () => p.GetRequiredService<DiscordBotService>().ReadyGateway,
                p.GetRequiredService<IServiceScopeFactory>()));
        services.AddSingleton<Core.Discord.IDiscordChannelActions>(p => p.GetRequiredService<Channels.DiscordChannelActions>());
        services.AddSingleton<Core.Discord.IDiscordLiveReads>(p => p.GetRequiredService<Channels.DiscordChannelActions>());
        services.AddSingleton<Core.Discord.IDiscordRoleMenuActions>(
            p => new RoleMenus.DiscordRoleMenuActions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // Votes: the buttons on a vote's message, /vote, and the code that posts and closes a vote.
        services.TryAddScoped<Core.Votes.VoteService>();
        services.AddScoped<Votes.VotePress>();
        services.TryAddSingleton<Votes.VoteRefresher>();
        services.AddScoped<VoteCommand>();
        services.AddSingleton<Core.Discord.IDiscordVoteActions>(
            p => new Votes.DiscordVoteActions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // The event form's preview of the Discord event and the channel post, from the same
        // builders (calendar design §14).
        services.AddSingleton<Core.Calendar.ICalendarDiscordPreview, Calendar.CalendarDiscordPreviewer>();

        // Giveaway posts and winner announcements (giveaways design §7). Its own loop as well; the
        // closing and drawing themselves are not Discord's business and live in Modbot.Analytics.
        services.AddScoped<Giveaways.GiveawayReactions>();
        services.AddScoped<Giveaways.GiveawayDiscordPublisher>();
        services.AddHostedService<Giveaways.GiveawayDiscordService>();

        // Scheduled AI insights that name a channel (AI insights design §4). Its own loop too.
        services.AddHostedService<InsightPostService>();

        // Unusual-activity alerts (AI insights design §8.4). Its own loop as well, because an alert
        // is worth posting in the next minute and an insight is not.
        services.AddHostedService<AlertPostService>();

        // The day-30 Council reminder and the 30-day inactive check-in (new staff tracker). Its own loop too.
        services.AddHostedService<StaffReminders.StaffReminderService>();

        // Linked members' roles (Discord account linking design §6). The signal is shared with the
        // API, which wakes the job when it saves or ends a link.
        services.TryAddSingleton<DiscordLinkSignal>();
        services.AddHostedService<LinkedRoleService>();
        services.AddScoped<LinkedRoles>();
        services.AddScoped<LinkPrompt>();

        // Supporter perks: the roles each tier gives, taken back when a payment does not come, and the
        // thank-you message. The signal is shared with the API, which wakes the job on a payment.
        services.TryAddSingleton<Core.Supporters.SupporterSignal>();
        services.AddScoped<Supporters.SupporterRoles>();
        services.AddHostedService<Supporters.SupporterRoleService>();

        // The one-time reminder to link, sent slowly to members who have not (account links).
        services.AddScoped<LinkNudges>();
        services.AddHostedService<LinkNudgeService>();

        // The next steps a new member is sent (smart welcome design).
        services.TryAddSingleton<Welcome.OnboardingCheck>();
        services.AddScoped<Welcome.SmartWelcome>();

        // Telling staff when a role or a member gains a dangerous permission.
        services.AddScoped<Permissions.DiscordPermissionWatch>();
        services.TryAddSingleton<Messages.MessageRemovalLedger>();
        services.AddScoped<Messages.DiscordMessageLog>();

        // The join gate (join gate design). Its own loop as well; the state is shared by the loop,
        // the buttons and the API's actions, so one change to a person's row happens at a time.
        services.TryAddSingleton<Gate.JoinGateState>();
        services.TryAddSingleton<Core.Captcha.CaptchaCheckState>();
        services.AddScoped<Gate.JoinGate>();
        services.AddScoped<Alerts.SecondInstancePress>();
        services.AddHostedService<Gate.JoinGateService>();
        services.AddSingleton<IJoinGateActions, Gate.JoinGateActions>();

        // Role and ban sync (M5 §3 and §4). Its own loop again, and everything it does is off
        // until somebody switches a direction on.
        services.AddScoped<Sync.CopyRecords>();
        services.AddScoped<Sync.RoleSync>();
        services.AddScoped<Sync.BanSync>();

        // Discord roles from saved lists, on the same loop, off until its own switch is on.
        services.AddScoped<Sync.ListRoleSync>();
        services.AddHostedService<Sync.DiscordSyncService>();
        services.AddSingleton<IDiscordSyncRunner, Sync.DiscordSyncRunner>();

        // Staff roles from Discord (design 2026-10-02). Runs in the same loop, after role and ban
        // sync, and does nothing until somebody maps a role and turns the switch on.
        services.AddScoped<Sync.StaffRoleSync>();
        services.AddSingleton<IStaffRoleRunner, Sync.StaffRoleRunner>();

        // A ban or unban made through Modbot reaches the person's linked Discord account too,
        // whatever the ban sync switches say. Registered after the API's and the AutoMod engine's
        // stand-ins, so it is the one they get where the bot exists.
        services.AddScoped<ILinkedDiscordBans>(provider => new Sync.LinkedDiscordBans(
            provider.GetRequiredService<ModbotContext>(),
            provider.GetRequiredService<IModbotClock>(),
            provider.GetRequiredService<IFactWriter>(),
            provider.GetRequiredService<EventPartitionMaintainer>(),
            provider.GetRequiredService<Sync.CopyRecords>(),
            () => provider.GetRequiredService<DiscordBotService>().ReadyGateway));

        services.AddScoped<LookupQuery>();
        services.TryAddSingleton<MemberCommandLimits>();
        services.AddScoped<MeCommand>();

        // /verifyaccount counts its own tries, apart from /me's (Discord account linking design §14).
        services.TryAddKeyedSingleton<MemberCommandLimits>(VerifyCommand.LimitsKey);
        services.AddScoped<VerifyCommand>();

        // /events counts its own tries too, and /gate runs the join gate's own code.
        services.TryAddKeyedSingleton<MemberCommandLimits>(EventsCommand.LimitsKey);
        services.AddScoped<EventsCommand>();
        services.AddScoped<GateCommand>();

        // /ageverified: the check itself is the API's (IAgeCheck); the roles and the ticket go through the bot's session.
        services.AddScoped<AgeVerifiedCommand>();
        services.AddSingleton<Core.Discord.IDiscordAgeActions>(
            p => new AgeChecks.DiscordAgeActions(
                () => p.GetRequiredService<DiscordBotService>().ReadyGateway,
                p.GetRequiredService<IServiceScopeFactory>(),
                p.GetRequiredService<Core.Time.IModbotClock>()));

        // /remindme counts its own tries too; its messages go out from the calendar's Discord loop.
        services.TryAddKeyedSingleton<MemberCommandLimits>(RemindMeCommand.LimitsKey);
        services.AddScoped<RemindMeCommand>();

        // /notify and the Notify me button count their own tries, apart from the others'.
        services.TryAddKeyedSingleton<MemberCommandLimits>(NotifyCommand.LimitsKey);
        services.AddScoped<NotifyCommand>();
        services.AddScoped<Calendar.EventReminderMessages>();
        services.AddScoped<Calendar.EventAlertMessages>();

        // /event and /post: the calendar's and the Marketing tab's own code, which the API
        // implements (ICalendarActions, IPostActions), and the questions waiting on a press.
        services.TryAddSingleton<Interactions.PendingConfirmations<PendingDateCancel, Modbot.Core.Calendar.CalendarCancelAnswer>>();
        services.TryAddSingleton<Interactions.PendingConfirmations<PendingPost, Modbot.Core.Posts.PostNowAnswer>>();
        services.AddScoped<EventCommand>();
        services.AddScoped<PostCommand>();

        // /report and Report to mods. The forms waiting to be sent are held in memory, per process;
        // the limits and everything else it keeps are in the database (Discord commands design §3.4).
        services.TryAddSingleton<Interactions.PendingReports>();
        services.AddScoped<ReportCommand>();

        // /profile: its buttons and forms are answered by the same class (member profiles design §4).
        services.AddScoped<ProfileCommand>();

        // /find counts its own tries too, and its View profile button shows /profile's card.
        services.TryAddKeyedSingleton<MemberCommandLimits>(FindCommand.LimitsKey);
        services.AddScoped<FindCommand>();

        // /birthday counts its own tries too; the daily post and the role are the API's pass, through the bot's session.
        services.TryAddKeyedSingleton<MemberCommandLimits>(BirthdayCommand.LimitsKey);
        services.AddScoped<BirthdayCommand>();
        services.AddSingleton<Core.Discord.IDiscordBirthdayActions>(
            p => new Birthdays.DiscordBirthdayActions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // Flagged alerts: the API posts one line in the chosen channel through the bot's session.
        services.AddSingleton<Core.Discord.IDiscordChannelPoster>(
            p => new DiscordChannelPoster(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // Automatic roles: the API's job gives and takes a role through the bot's session.
        services.AddSingleton<Core.Discord.IDiscordAutomaticRoleActions>(
            p => new AutomaticRoles.DiscordAutomaticRoleActions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // /term and /rule count their own tries too; they read the tables the Terms and rules page writes.
        services.TryAddKeyedSingleton<MemberCommandLimits>(TermCommand.LimitsKey);
        services.AddScoped<TermCommand>();
        services.TryAddKeyedSingleton<MemberCommandLimits>(RuleCommand.LimitsKey);
        services.AddScoped<RuleCommand>();

        // /supporter-code: the code a Ko-fi supporter pastes into Ko-fi's message box; there while Ko-fi is on.
        services.TryAddKeyedSingleton<MemberCommandLimits>(SupporterCodeCommand.LimitsKey);
        services.AddScoped<SupporterCodeCommand>();
        services.AddScoped<DiscordCommandHandler>();

        // Acting from Discord: right-click menus, card buttons, forms and the confirmations waiting
        // on a press (acting from Discord design). IStaffActions, which does the work, is the API's.
        services.TryAddSingleton<Interactions.PendingStaffActions>();
        services.AddScoped<Interactions.StaffInteractionHandler>();
        services.AddScoped<ModerationLogPoster>();
        services.AddScoped<InstanceAnnouncer>();
        services.AddScoped<DiscordServerIndex>();
        services.AddScoped<InsightPoster>();
        services.AddScoped<AlertPoster>();
        services.AddScoped<StaffReminders.StaffReminderPoster>();

        // What an AI moderation rule set to act does on Discord (M8 §2), through the live session.
        services.AddSingleton<IDiscordModerationActions, DiscordModerationActions>();

        // Ban, unban, remove and time out one member because somebody asked through the API (API
        // conventions design §8), through the same live session.
        services.AddSingleton<IDiscordMemberActions, DiscordMemberActions>();

        // Member tickets: the buttons that open, close and delete a private thread with staff, and
        // the panel that carries the opening buttons.
        services.AddScoped<Tickets.DiscordTickets>();
        services.AddSingleton<IDiscordTicketPanel>(
            p => new Tickets.DiscordTicketPanel(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));

        // Discord's online count for the server header, asked on page open and kept five minutes.
        services.AddSingleton<IDiscordOnlineCount, DiscordOnlineCount>();

        // The server's scheduled events, for the calendar's possible duplicates (calendar design
        // §16). Asked on page open and kept five minutes, the same way.
        services.AddSingleton<IDiscordServerEvents, DiscordServerEvents>();

        // Messages, stored in full (M5 spec §5.1), and checked by AI moderation. The checker that
        // checks nothing stands in when AI moderation is not registered; when it is, it wins.
        services.AddScoped<DiscordMessageStore>();
        services.AddScoped<DiscordMessageHandler>();
        services.AddScoped<Gallery.GallerySubmissionIntake>();
        services.AddSingleton<Core.Discord.IDiscordMessageReactions>(
            p => new Gallery.DiscordMessageReactions(() => p.GetRequiredService<DiscordBotService>().ReadyGateway));
        services.AddScoped<DiscordEventRecorder>();
        services.AddScoped<DiscordBanList>();
        services.TryAddScoped<IModerationChecker, NoModerationChecker>();

        return services;
    }
}
