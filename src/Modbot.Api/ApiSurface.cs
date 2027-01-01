using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modbot.Api.Features.ApiKeys;
using Modbot.Api.Features.ProblemAvatars;
using Modbot.Api.Features.Proxy;
using Modbot.Api.Features.Events;
using Modbot.Api.Features.Webhooks;
using Modbot.Api.Features.Auth.Account;
using Modbot.Api.Features.Auth.Login;
using Modbot.Api.Features.Auth.Logout;
using Modbot.Api.Features.Auth.Me;
using Modbot.Api.Features.Auth.VRChatLink;
using Modbot.Api.Features.Analytics;
using Modbot.Api.Features.AutomaticRoles;
using Modbot.Api.Features.Audit;
using Modbot.Api.Features.BlueskyProfile;
using Modbot.Api.Features.Cases;
using Modbot.Api.Features.DiscordGate;
using Modbot.Api.Features.DiscordLink;
using Modbot.Api.Features.DiscordSync;
using Modbot.Api.Features.DiscordTickets;
using Modbot.Api.Features.DiscordStaffRoles;
using Modbot.Api.Features.DiscordLists;
using Modbot.Api.Features.DiscordMembers;
using Modbot.Api.Features.DiscordReports;
using Modbot.Api.Features.DiscordChannels;
using Modbot.Api.Features.DiscordInvites;
using Modbot.Api.Features.DiscordSnapshots;
using Modbot.Api.Features.Supporters;
using Modbot.Api.Features.DiscordRoleMenus;
using Modbot.Api.Features.AlertSignUp;
using Modbot.Api.Features.Chat;
using Modbot.Api.Features.Mcp;
using Modbot.Api.Features.DiscordRoutes;
using Modbot.Api.Features.Reviews;
using Modbot.Api.Features.Roles;
using Modbot.Api.Features.StaffTrials;
using Modbot.Api.Features.Users;
using Modbot.Api.Features.Votes;
using Modbot.Api.Features.Evidence;
using Modbot.Api.Features.Files;
using Modbot.Api.Features.Flags;
using Modbot.Api.Features.Health;
using Modbot.Api.Features.Imports;
using Modbot.Api.Features.Logs;
using Modbot.Api.Features.Members;
using Modbot.Api.Features.People;
using Modbot.Api.Features.Moderation;
using Modbot.Api.Features.Alerts;
using Modbot.Api.Features.Notifications;
using Modbot.Api.Features.Insights;
using Modbot.Api.Features.Profiles;
using Modbot.Api.Features.Settings;
using Modbot.Api.Features.Live;
using Modbot.Api.Features.Now;
using Modbot.Api.Features.Live.Stream;
using Modbot.Api.Features.Places;
using Modbot.Api.Features.Search;
using Modbot.Api.Features.Twitch;
using Modbot.Api.Features.Server;
using Modbot.Api.Features.Onboarding.Complete;
using Modbot.Api.Features.Onboarding.CreateAdmin;
using Modbot.Api.Features.Onboarding.Integrations;
using Modbot.Api.Features.Onboarding.SelectGroup;
using Modbot.Api.Features.Onboarding.Status;
using Modbot.Api.Features.Onboarding.TestConnection;
using Modbot.Api.Features.Onboarding.VerifyVRChat;
using Modbot.Core;
using Modbot.Core.Discord;

namespace Modbot.Api;

/// <summary>
/// Registers Modbot's HTTP surface and its OpenAPI document.
/// </summary>
/// <remarks>
/// <para>
/// The document is generated from the endpoints themselves, so it cannot drift from what the server
/// actually serves — which is the whole reason for generating rather than hand-writing it. It feeds
/// three consumers: the documentation site, generated API clients, and anyone integrating against a
/// deployment through an <c>ApiKey</c>.
/// </para>
/// <para>
/// Feature slices live under <c>Features/</c> and register themselves here (spec 2.8). A slice owns
/// its endpoint, contracts, validation and handler in one folder.
/// </para>
/// </remarks>
public static class ApiSurface
{
    public const string DocumentName = "v1";

    public static IServiceCollection AddModbotApi(this IServiceCollection services)
    {
        // The Health page's companion read asks for this on every host that maps the Health routes, not only
        // the ones that also serve the companion; the companion's own registration finds it already there.
        services.TryAddSingleton<Features.Companion.HealthReports.CompanionHealthMemory>();

        // Chat's loop and tools (AI chat design). Here rather than in the host because the tools are
        // this project's own read code, and they resolve everything scoped from the request.
        services.AddModbotChat();

        // The MCP server: the same tools for a person's own AI app (MCP server design).
        services.AddModbotMcp();

        // Scheduled backups' settings card (scheduled backups plan). The schedule itself is
        // registered by the host, which is the one place that decides what runs in the background.
        Modbot.Backups.BackupsServiceCollectionExtensions.AddModbotBackups(services);
        services.AddScoped<Features.Backups.BackupSettingsService>();

        // Every fact written on a request made with an API key says which key (API keys design §3).
        // After the host's fact writer is registered, which it always is before this.
        Auth.KeyAttributingFactWriterRegistration.AddKeyAttribution(services);

        // Discord account linking (design 2026-09-15). The signal is shared with the bot's role job,
        // which the host registers in the same container.
        services.AddScoped<Features.Auth.VRChatLink.VRChatBioCheck>();
        services.AddScoped<DiscordAccountLinks>();
        services.AddScoped<DiscordOAuth>();
        services.AddSingleton<LinkCookies>();
        services.AddSingleton<LinkCheckLimit>();

        // How often one visitor may ask for what answers without a sign-in (outside access list).
        services.TryAddSingleton<Features.OutsideAccess.RequestLimit>();
        services.TryAddSingleton<DiscordLinkSignal>();
        services.AddHttpClient(DiscordOAuth.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20));

        // How soon a moderator may search VRChat's worlds again (world lists design §2).
        services.TryAddSingleton<Features.WorldLists.WorldSearchWait>();

        // The calendar's public feed as last written, kept a minute (calendar design §6.1).
        services.TryAddSingleton<Features.Calendar.PublicCalendarFeedCache>();

        // Google Calendar: the service account sign-in and the Calendar API client, on their own
        // HTTP client with no redirects and no proxy (Google Calendar design §2).
        Core.Google.GoogleServices.AddGoogleCalendar(services);

        // The pass that sends events to Google Calendar (step 2). Its timer is the host's, with
        // AddGoogleCalendarSending, so a test host runs the pass itself.
        services.TryAddScoped(sp => new Features.Calendar.CalendarGooglePublisher(
            sp.GetRequiredService<Core.Data.ModbotContext>(),
            sp.GetRequiredService<Core.Time.IModbotClock>(),
            sp.GetRequiredService<Core.Security.ISecretProtector>(),
            sp.GetRequiredService<Core.Google.GoogleSignIn>(),
            sp.GetRequiredService<Core.Google.GoogleCalendarClient>(),
            sp.GetRequiredService<Modbot.VRChat.Calendar.CalendarFacts>()));

        // The pass that puts events on the Twitch schedule. Its timer is the host's, with
        // AddTwitchScheduleSending, so a test host runs the pass itself.
        services.TryAddScoped(sp => new Features.Calendar.CalendarTwitchPublisher(
            sp.GetRequiredService<Core.Data.ModbotContext>(),
            sp.GetRequiredService<Core.Time.IModbotClock>(),
            sp.GetRequiredService<Core.Security.ISecretProtector>(),
            sp.GetRequiredService<Core.Twitch.TwitchClient>(),
            sp.GetRequiredService<Core.Twitch.TwitchUserSignIn>(),
            sp.GetRequiredService<Modbot.VRChat.Calendar.CalendarFacts>()));

        // Bluesky (posts design §4.2c): the client, the account lookup and the one session owner, on
        // the guarded HTTP client, because the account's owner chooses the addresses it calls. The
        // sending pass is scoped; its timer is the host's, with AddBlueskyPosting, so a test host runs
        // the pass itself.
        Core.Bluesky.BlueskyServices.AddBluesky(services);
        services.TryAddScoped<Core.Posts.PostClaim>();
        services.TryAddScoped<Features.Posts.PostBlueskySender>();
        services.TryAddSingleton<Features.Posts.PostBlueskyCountsLastCall>();
        services.TryAddScoped<Features.Posts.PostBlueskyCounts>();
        services.TryAddScoped<Features.Posts.PostBlueskyReplies>();
        services.TryAddSingleton<Features.BlueskyProfile.BlueskyProfileMemory>();
        services.TryAddScoped<Features.BlueskyProfile.BlueskyProfileService>();
        services.TryAddScoped<Features.Calendar.CalendarBlueskyPlanner>();
        services.TryAddScoped<Features.Calendar.CalendarBlueskyFirstJoin>();
        services.TryAddScoped<Features.Calendar.CalendarBlueskyPin>();
        services.TryAddScoped<Features.Calendar.CalendarBlueskyLineupPass>();
        services.TryAddScoped<Core.Posts.IBlueskyPostActions, Core.Bluesky.BlueskyPostActions>();

        // Keep updated (posts design §8): the pass is scoped, the window it keeps is one for the
        // process, and its timer is the host's, with AddPostListUpdates.
        services.TryAddSingleton<Features.Posts.PostListWindow>();
        services.TryAddScoped<Features.Posts.PostListUpdater>();

        // Twitch (Twitch design): the client and the app token keeper, on the named client "twitch"
        // with no redirects or proxy. The poll's pass is scoped; its timer is the host's, with
        // AddTwitchLive, so a test host runs the pass itself.
        Core.Twitch.TwitchServices.AddTwitch(services);
        services.TryAddScoped<Features.Twitch.TwitchLivePass>();

        // The join gate's captcha check (captcha-on-join research §5), on the named client
        // "turnstile" with no redirects or proxy.
        Core.Captcha.CaptchaServices.AddCaptcha(services);
        services.TryAddSingleton<Features.DiscordGate.CaptchaPageLimit>();

        // The weekly spotlight (spotlight design): its pass is scoped; its timer is the host's, with
        // AddSpotlight, so a test host runs the pass itself.
        services.TryAddScoped<Features.Spotlight.SpotlightPass>();

        // "We're live" group posts: the pass is scoped; its timer is the host's, with AddLivePosts.
        services.TryAddScoped<Features.LivePosts.LivePostPass>();

        // Birthdays in Discord: the pass is scoped; its timer is the host's, with AddBirthdays.
        services.TryAddScoped<Features.Birthdays.BirthdayPass>();

        // Server snapshots on a schedule: the pass is scoped; its timer is the host's, with AddServerSnapshots.
        services.TryAddScoped<DiscordSnapshotPass>();

        // A host with the bot registers the real one first and wins; a host without it answers
        // that there is no bot rather than pretending there is nothing to sync.
        services.TryAddSingleton<IDiscordSyncRunner, NoDiscordSyncRunner>();
        services.TryAddSingleton<IStaffRoleRunner, NoStaffRoleRunner>();
        services.TryAddSingleton<IDiscordOnlineCount, NoDiscordOnlineCount>();
        services.TryAddSingleton<IDiscordServerEvents, NoDiscordServerEvents>();
        services.TryAddScoped<ILinkedDiscordBans, NoLinkedDiscordBans>();
        services.TryAddSingleton<IDiscordMemberActions, NoDiscordMemberActions>();
        services.TryAddSingleton<IJoinGateActions, NoJoinGateActions>();
        services.TryAddSingleton<IDiscordTicketPanel, NoDiscordTicketPanel>();
        services.TryAddSingleton<Core.Posts.IDiscordPostActions, Core.Posts.NoDiscordPostActions>();
        services.TryAddSingleton<Core.Discord.IDiscordRoleMenuActions, Core.Discord.NoDiscordRoleMenuActions>();
        services.TryAddSingleton<Core.Discord.IDiscordInviteActions, Core.Discord.NoDiscordInviteActions>();
        services.TryAddSingleton<Core.Discord.IDiscordChannelActions, Core.Discord.NoDiscordChannelActions>();
        services.TryAddSingleton<Core.Discord.IDiscordLiveReads, Core.Discord.NoDiscordLiveReads>();
        services.TryAddSingleton<Core.Discord.IDiscordSnapshotActions, Core.Discord.NoDiscordSnapshotActions>();
        services.TryAddSingleton<Core.Discord.IDiscordVoteActions, Core.Discord.NoDiscordVoteActions>();
        services.TryAddScoped<Core.Votes.VoteService>();

        // Supporter perks: Ko-fi's payment messages are taken in here; the bot's job gives the roles and is woken by the signal.
        services.TryAddSingleton<Core.Supporters.SupporterSignal>();
        services.TryAddScoped<Core.Supporters.SupporterIntake>();
        Core.Supporters.PatreonServices.AddPatreon(services);
        services.TryAddScoped<Core.Supporters.PatreonCatchUp>();
        services.TryAddSingleton<Core.Discord.IDiscordBirthdayActions, Core.Discord.NoDiscordBirthdayActions>();
        services.TryAddSingleton<Core.Discord.IDiscordChannelPoster, Core.Discord.NoDiscordChannelPoster>();
        services.TryAddSingleton<Core.Discord.IDiscordAutomaticRoleActions, Core.Discord.NoDiscordAutomaticRoleActions>();
        services.TryAddSingleton<Core.Discord.IDiscordAgeActions, Core.Discord.NoDiscordAgeActions>();
        services.TryAddScoped<Core.Users.IAgeCheck, Features.AgeChecks.AgeCheck>();
        services.TryAddSingleton<Core.Posts.IVRChatPostActions, Core.Posts.NoVRChatPostActions>();
        services.TryAddSingleton<Core.Discord.IDiscordMessageReactions, Core.Discord.NoDiscordMessageReactions>();

        // What the bot's right-click menus, forms and card buttons do: the moderation and note
        // services, built as the endpoints build them (acting from Discord design §5).
        services.AddScoped<IStaffActions, Features.Moderation.StaffActionsForDiscord>();

        // Cancelling an event or one date: the endpoints' rules and writes, in one service the
        // endpoints and /event in Discord both call (Discord commands design §3.7, step 7).
        services.AddScoped<Features.Calendar.CalendarCancellations>();
        services.AddScoped<Core.Calendar.ICalendarActions, Features.Calendar.CalendarActionsForDiscord>();

        // What /post does: the Marketing tab's own checks and rows (Discord commands design §3.7, step 8).
        services.AddScoped<Core.Posts.IPostActions, Features.Posts.PostActionsForDiscord>();

        // Whether this is a demo. The host decides it during startup and registers the decided one
        // before this runs; these are the fallbacks for a host that maps the API without demo mode,
        // and an undecided DemoMode is never on -- so the fallback cannot serve anybody as an
        // administrator (demo mode design §3).
        services.TryAddSingleton<Core.Configuration.DemoState>();
        services.TryAddSingleton(sp => Core.Configuration.DemoMode.From(
            sp.GetService<Core.Configuration.ModbotEnvironment>() ?? new Core.Configuration.ModbotEnvironment()));

        services.TryAddSingleton<Features.Onboarding.SetupCodeSlowdown>();

        // What the setup wizard asks for until the first account exists: MODBOT_SETUP_CODE, or a
        // random one made once per process (first-run setup code design).
        services.TryAddSingleton(sp => new Features.Onboarding.SetupCode(
            sp.GetService<Core.Configuration.ModbotEnvironment>()?.SetupCode));

        // Pictures and video fetched from VRChat on Modbot's session, and the disk cache that
        // keeps them (VRChat files design). The folder sits under the same /app/data mount the
        // evidence store uses, because it is the same disk.
        services.TryAddSingleton(sp => VRChatFileCacheOptions.Under(
            sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.ContentRootPath
            ?? AppContext.BaseDirectory));
        services.TryAddSingleton(sp => new Features.Files.VRChatFileCache(
            sp.GetRequiredService<VRChatFileCacheOptions>(),
            sp.GetRequiredService<Modbot.Core.Time.IModbotClock>()));

        // Its wording, sign-in schemes, error shape and section order are in OpenApiReference.
        services.AddOpenApi(DocumentName, options => options.AddModbotReference());

        // Other web addresses the operator allows to call the API with a key (API conventions
        // design §6). Registers nothing that answers unless MODBOT_CORS_ORIGINS names one.
        Conventions.ApiCors.AddApiCors(services);

        // A refused request says which permission it needed, in the one error shape (API
        // conventions design §2). Replaces the framework's handler, which it still runs first.
        services.Replace(ServiceDescriptor.Singleton<
            Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler,
            Conventions.ProblemAuthorizationResultHandler>());

        // The live event WebSocket (API keys design §5). Tickets and the connection count are held
        // in memory: a restart forgets both, and so do the connections they belong to.
        services.TryAddSingleton(new EventSocketOptions());
        services.TryAddSingleton<Modbot.Analytics.Facts.FactSignal>();
        services.TryAddSingleton<EventTickets>();
        services.TryAddSingleton<EventConnections>();

        // Webhooks (API keys design §6). The sender is here because "Send test" needs it; the
        // service that delivers on a timer is added by the host, with AddWebhookDelivery.
        services.TryAddSingleton(new WebhookOptions());
        services.TryAddSingleton(sp => new WebhookSender(
            sp.GetRequiredService<Modbot.Core.Time.IModbotClock>(),
            sp.GetRequiredService<WebhookOptions>(),
            sp.GetService<Modbot.VRChat.Scheduling.IMonotonicClock>()));
        services.TryAddScoped<WebhookDispatcher>();

        // Watching a person (watching a person design). The fact log resolves optionally, as it
        // does for notes: a host without one reads watches and refuses to change them. The pass
        // that closes watches and raises follow-ups is registered by the host, AddWatchReminders.
        services.TryAddScoped(sp => new Features.Watches.WatchService(
            sp.GetRequiredService<Core.Data.ModbotContext>(),
            sp.GetRequiredService<Core.Time.IModbotClock>(),
            sp.GetService<Modbot.Analytics.Facts.IFactWriter>(),
            sp.GetService<Modbot.Analytics.Facts.EventPartitionMaintainer>()));
        services.TryAddScoped(sp => new Features.Watches.WatchPass(
            sp.GetRequiredService<Core.Data.ModbotContext>(),
            sp.GetRequiredService<Core.Time.IModbotClock>(),
            sp.GetRequiredService<Features.Watches.WatchService>(),
            sp.GetService<Core.Notifications.INotifier>()));

        // Signing somebody up for the project's news when they tick the box while making their
        // account (server info and account email design §5). The Cloud client and the Cloud
        // address are the host's registrations: a host that maps the API without them gets the
        // subscriber that does nothing, and the checkbox is not shown.
        services.TryAddScoped<Modbot.Core.Cloud.IUpdatesSubscriber>(sp =>
        {
            var client = sp.GetService<Modbot.Core.Cloud.CloudServerClient>();
            var cloud = sp.GetService<Core.Configuration.ModbotCloudAddress>();
            var protector = sp.GetService<Core.Security.ISecretProtector>();

            if (client is null || cloud is null || protector is null)
                return new Modbot.Core.Cloud.NoUpdatesSubscriber();

            return new Modbot.Core.Cloud.CloudUpdatesSubscriber(
                sp.GetRequiredService<Core.Data.ModbotContext>(),
                client,
                cloud,
                protector,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Modbot.Core.Cloud.CloudUpdatesSubscriber>>());
        });

        // Imports of old data (import design §8): the upload endpoint queues, the hosted loop
        // runs, and the signal is how the first tells the second not to wait out its poll.
        services.TryAddSingleton<Features.Imports.ImportSignal>();
        services.TryAddScoped<Features.Imports.ImportRunner>();
        services.AddHostedService<Features.Imports.ImportService>();

        return services;
    }

    /// <summary>Delivers webhooks in the background. Needs the database, the clock and the secret protector.</summary>
    public static IServiceCollection AddWebhookDelivery(this IServiceCollection services)
    {
        services.AddHostedService<WebhookDeliveryService>();

        // Wakes WebSocket connections and long polls when a fact commits (API keys design §5.5).
        services.AddHostedService<FactFeedWatcher>();
        return services;
    }

    /// <summary>
    /// Sends the calendar's events to Google Calendar every twenty seconds (Google Calendar design,
    /// step 2). Needs the VRChat calendar's facts writer, which the VRChat services register.
    /// </summary>
    public static IServiceCollection AddGoogleCalendarSending(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Calendar.CalendarGoogleService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>
    /// Puts the calendar's events on the Twitch schedule every twenty seconds. Needs the VRChat
    /// calendar's facts writer, which the VRChat services register.
    /// </summary>
    public static IServiceCollection AddTwitchScheduleSending(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Calendar.CalendarTwitchService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>
    /// Sends posts to Bluesky every thirty seconds (posts design §4.2c). Needs the fact writer the
    /// analytics services register.
    /// </summary>
    public static IServiceCollection AddBlueskyPosting(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Posts.PostBlueskyService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>
    /// Edits posts that keep their event lists updated, every two minutes (posts design §8). Needs
    /// the fact writer the analytics services register.
    /// </summary>
    public static IServiceCollection AddPostListUpdates(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Posts.PostListService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>
    /// Asks Twitch once a minute whether the channel is live (Twitch design). Needs the fact writer
    /// the analytics services register.
    /// </summary>
    public static IServiceCollection AddTwitchLive(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Twitch.TwitchLiveService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>
    /// Asks Patreon for each new patron's Discord account and, once a day, for every current patron (Patreon
    /// design, step 2). Reads the settings row every half minute and does nothing more until Patreon is on
    /// and its keys are saved.
    /// </summary>
    public static IServiceCollection AddPatreonCatchUp(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Supporters.PatreonCatchUpService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>Makes the week's member spotlight draft when its time comes (spotlight design).</summary>
    public static IServiceCollection AddSpotlight(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Spotlight.SpotlightService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>Makes the "we're live" group post for an instance with people in it.</summary>
    public static IServiceCollection AddLivePosts(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.LivePosts.LivePostService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>Posts the day's birthdays in Discord and gives the birthday role (birthdays).</summary>
    public static IServiceCollection AddBirthdays(this IServiceCollection services)
    {
        services.AddHostedService(sp => new Features.Birthdays.BirthdayService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>Saves a snapshot of the Discord server's roles and channels on the schedule Settings chooses (server snapshots).</summary>
    public static IServiceCollection AddServerSnapshots(this IServiceCollection services)
    {
        services.AddHostedService(sp => new DiscordSnapshotService(
            sp.GetRequiredService<IServiceScopeFactory>()));
        return services;
    }

    /// <summary>Sends queued email in the background. Needs what <see cref="Auth.ModbotAuth.AddModbotAuth"/> registers.</summary>
    public static IServiceCollection AddEmailQueue(this IServiceCollection services)
    {
        services.AddHostedService<Modbot.Core.Email.EmailQueueService>();
        return services;
    }

    /// <summary>
    /// The notification pipeline and its channels (foundation §4.5).
    /// </summary>
    /// <remarks>
    /// The channels are registered here rather than beside the things they wrap, so that the list
    /// the pipeline sees is one list in one place: adding a channel is one line, and nothing that
    /// raises a notification has to know what it is.
    /// </remarks>
    public static IServiceCollection AddNotifications(this IServiceCollection services)
    {
        services.TryAddSingleton(new Modbot.Core.Notifications.NotificationPassOptions());
        services.AddScoped<Modbot.Core.Notifications.INotificationChannel, Modbot.Core.Notifications.EmailNotificationChannel>();
        services.AddScoped<Modbot.Core.Notifications.INotificationChannel, Modbot.Core.Notifications.DiscordNotificationChannel>();
        services.AddScoped<Modbot.Core.Notifications.INotifier, Modbot.Core.Notifications.Notifier>();
        services.AddScoped<Modbot.Core.Notifications.NotificationPass>();
        services.AddHostedService<Modbot.Core.Notifications.NotificationService>();
        return services;
    }

    /// <summary>
    /// Closes watches whose end day has passed and raises follow-up reminders, once a minute
    /// (watching a person design §5). Registered by the host so a test host drives the pass itself.
    /// </summary>
    public static IServiceCollection AddWatchReminders(this IServiceCollection services)
    {
        services.AddHostedService<Features.Watches.WatchReminderService>();
        return services;
    }

    /// <summary>
    /// Watches Modbot's own health and emails the staff accounts that asked. Registered by the host
    /// rather than by <see cref="AddModbotApi"/>, because the checker reads the gate, the Discord
    /// bot, AI spend and the log store, and only the host knows which of those it registered.
    /// </summary>
    public static IServiceCollection AddHealthAlerts(this IServiceCollection services)
    {
        services.AddScoped<Features.Health.Alerts.HealthAlertChecker>();
        services.AddScoped<Features.Health.Alerts.CompanionQuietChecker>();
        services.AddHostedService<Features.Health.Alerts.HealthAlertService>();
        return services;
    }

    /// <summary>
    /// Routes that moved, answered at their old address. Before routing, so the endpoint that
    /// answers is the one at the new address and the API document lists each route once.
    /// </summary>
    /// <remarks>
    /// <c>/api/settings/ai/moderation</c> became <c>/api/settings/automod</c> when AutoMod got its
    /// own tab (AutoMod design §3). A rewrite rather than a second mapping, because a second
    /// mapping would be every handler twice under a second set of names.
    /// </remarks>
    public static IApplicationBuilder UseOldApiPaths(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Features.Settings.AutoModEndpoints.OldPath, out var rest))
                context.Request.Path = Features.Settings.AutoModEndpoints.Path + rest;

            return next(context);
        });

        // WebApplication inserts its automatic UseRouting() at the very start of the pipeline --
        // before every Use() the host calls, no matter where in source order it calls them (see
        // "Middleware added automatically by WebApplication"). Left implicit, routing would match
        // the request's original path before the rewrite above ever ran, and an old-path request
        // would 404. Calling UseRouting() here, right after the rewrite, makes this the position
        // route matching actually happens; WebApplication then does not add its own.
        return app.UseRouting();
    }

    public static IEndpointRouteBuilder MapModbotApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Everything below sits in one group with no address of its own, so that one filter gives
        // every endpoint the same error shape (API conventions design §2) without each feature
        // having to remember it.
        var all = app.MapGroup(string.Empty);
        all.AddEndpointFilter(Conventions.ProblemFilter.ShapeAsync);

        MapEverything(all);
        return app;
    }

    private static void MapEverything(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").WithTags("Version");

        api.MapGet("/version", () => Results.Ok(new VersionResponse(
                ModbotVersion.Release,
                ModbotVersion.Api,
                ModbotVersion.ApiMinimum)))
            .AllowAnonymous()
            .WithName("GetVersion")
            .WithSummary("Get version")
            .WithDescription(
                "Server and API version. "
                + "Unauthenticated so a client can negotiate compatibility before it holds "
                + "credentials. Clients compare their own supported range against "
                + "apiVersionMinimum..apiVersion and use the highest both support.")
            .Produces<VersionResponse>();

        // Feature slices map themselves (spec 2.8); this list is the only place that knows they
        // all exist, and adding a feature is adding one line here plus one folder.
        app.MapLogin();
        app.MapLogout();
        app.MapMe();

        // Accounts and access (design 2026-09-13): the signed-in person's own account, the
        // required VRChat link, staff management, roles, invite and reset links.
        app.MapAccount();
        app.MapDiscordConnect();
        app.MapVRChatLink();
        app.MapUsers();
        app.MapStaffTrials();
        app.MapNewStaffChecklistSettings();
        app.MapInvites();
        app.MapResetLinks();
        app.MapRoles();

        // Keys for programs (API keys design §3). A key is accepted by every endpoint mapped here,
        // through the same authorisation a session goes through.
        app.MapApiKeys();

        // Requests forwarded to VRChat's own API, as the service account, and the switch that turns
        // the route on (VRChat proxy design).
        app.MapVRChatProxy();
        app.MapVRChatProxySettings();

        // Pictures and video fetched from VRChat, because a browser cannot fetch one itself
        // (VRChat files design).
        app.MapVRChatFiles();

        // Uploads of old data from another platform (import design §4).
        app.MapImports();

        // What this Modbot is, for my.modbot.co and anyone else who asks (server info and account
        // email design §2). Anonymous, and the one endpoint readable from another origin.
        app.MapServerInfo();

        app.MapDataSettings();
        app.MapPurge();
        app.MapFalseLeaveRepair();
        app.MapSyncSettings();
        app.MapPublicAddressSettings();
        Features.OutsideAccess.OutsideAccessWarningEndpoints.MapOutsideRisk(app);
        app.MapServerSettings();
        app.MapPublicInstancesSettings();
        app.MapVRChatPictureSettings();
        app.MapAutoInviteSettings();
        app.MapRepeatOffenderSettings();
        app.MapFlagRuleSettings();
        app.MapProblemAvatars();
        app.MapCloudSettings();
        app.MapUpdateSettings();
        app.MapEmailSettings();
        app.MapAiSettings();
        app.MapGoogleCalendarSettings();
        app.MapBlueskySettings();
        app.MapBlueskyProfile();
        app.MapBlueskyOAuth();
        app.MapTwitchSettings();
        app.MapTwitchSignIn();
        app.MapSpotlightSettings();
        app.MapLivePostSettings();
        app.MapTwitch();
        app.MapAiChatSettings();
        app.MapAutoModSettings();
        app.MapModerationFlags();
        app.MapAiLimitsSettings();
        app.MapAiAllowanceSettings();
        app.MapAiCatalog();
        app.MapAiCallLog();

        // The Discord server's channels and roles as the bot last stored them, so a setting picks
        // a channel by name and sees which permission the bot lacks there (M5 spec §7).
        app.MapDiscordLists();

        // Making and changing channels and categories, reading their messages live, and the
        // server's scheduled events as Discord holds them.
        app.MapDiscordChannels();
        app.MapDiscordRoutes();

        // The Discord server's members, current and past, as the bot keeps them.
        app.MapDiscordMembers();

        // The Discord page's Roles and Channels tabs: read-only reports for tidying the server
        // (Discord tidy-up design).
        app.MapDiscordReports();

        // The Discord server's bans, standing and lifted, as the bot keeps them.
        app.MapDiscordBans();

        // Banning, unbanning, removing and timing out one member, for a group's own tools (API
        // conventions design §8). One permission each, one request each, a fact each.
        app.MapDiscordMemberActions();

        // AI insights: reading them, and when they are written (AI insights design).
        app.MapInsights();

        // Unusual-activity alerts and what is watched for them (AI insights design §8).
        app.MapAlerts();
        app.MapNotifications();

        // Linking a member's Discord and VRChat accounts: the public link page's API, the moderator's
        // view and unlink, and the settings (Discord account linking design).
        app.MapDiscordLink();
        app.MapDiscordLinkModeration();
        app.MapDiscordLinkingSettings();

        // Who is told when a Discord role or member gains a dangerous permission, and whether it is removed.
        app.MapDiscordPermissionWatchSettings();
        app.MapBanLimitSettings();

        // The staff channel Discord message edits and deletes are posted in.
        app.MapDiscordMessageLogSettings();

        // The channel members post gallery pictures in.
        app.MapDiscordGallerySettings();

        // Which actions ask the moderator's companion for a clip.
        app.MapClipRequestSettings();
        app.MapAutomaticRoleSettings();
        app.MapMyAutomaticRoles();

        // The ready-made messages staff can send a reporter when they close a report.
        app.MapReportReplySettings();

        // Tickets members open from a panel's buttons: the types, the transcript channel, the panel.
        app.MapDiscordTickets();

        // The daily birthday post and the birthday role.
        app.MapDiscordBirthdaySettings();
        app.MapAgeCheckSettings();

        // The recap posted when an event's instance has closed.
        app.MapDiscordEventRecapSettings();
        app.MapDiscordEventSummarySettings();
        app.MapDiscordEventsChannelSettings();
        app.MapDiscordInviteTrackingSettings();
        app.MapDiscordSnapshotSettings();
        app.MapSupporterSettings();

        // Member milestones: the posts and the Regular role.
        app.MapDiscordMilestoneSettings();

        // Which of the bot's commands are on (Discord commands design §3.8).
        app.MapDiscordCommandsSettings();

        // The join gate: its settings, who is waiting, and what staff do there (join gate design).
        app.MapDiscordGateSettings();
        app.MapDiscordGate();

        // The captcha page's two endpoints, open to anybody holding a ticket.
        app.MapCaptchaPage();

        // The next steps a new member is sent, picked by rules on their roles (smart welcome design).
        app.MapDiscordWelcomeSettings();

        // Messages with buttons or a drop-down list that give people roles.
        app.MapDiscordRoleMenus();

        // The page where members switch event alerts on and off, each alert a Discord role.
        app.MapAlertSignUpSettings();
        app.MapAlertSignUpPage();
        app.MapDiscordInvites();
        app.MapDiscordSnapshots();

        // What share of the group and the server has linked, and the one-time reminder to link.
        app.MapDiscordLinkShare();

        // Votes: a question with a button for each option, posted in a channel.
        app.MapVotes();

        // Supporters: Ko-fi's and Patreon's messages in, tiers and the roles each gives, who pays.
        app.MapKofiWebhook();
        app.MapPatreonWebhook();
        app.MapSupporters();

        // Which group role goes with which Discord role, which side decides, and whether bans
        // cross over (M5 §3, §4).
        app.MapDiscordSync();

        // Which Discord roles give which Modbot roles (staff roles from Discord design).
        app.MapStaffRoles();

        // Which saved list gives which Discord role (roles from lists design).
        app.MapListRoles();

        // The read surface over the fact log and the daily totals derived from it. Sync health resolves
        // SyncDiagnostics optionally, so a host that maps the API without registering the
        // producers still starts and still answers -- it reports that nothing is syncing here
        // rather than failing to map.
        app.MapAuditLog();
        app.MapPersonVisits();
        app.MapPersonMilestones();
        app.MapAnalytics();
        app.MapSyncHealth();
        app.MapCompanionHealth();

        // How hard the machine itself is working, for the bottom of Host & Database (machine usage
        // design). Resolves its sampler optionally, so a host without the background services
        // answers with an empty window rather than failing at request time.
        app.MapMachineUsage();

        // Modbot's own log, for a deployment with no Seq and no disk that survives a redeploy.
        app.MapLogs();

        // The emails Modbot sends about its own health, and what it watches.
        Features.Health.Alerts.HealthAlertEndpoints.MapHealthAlerts(app);

        // The people the project thanks, read from Modbot Cloud for the Credits page.
        Features.Credits.CreditsEndpoints.MapCredits(app);

        app.MapEvidence();

        // Settings → Server → Backups. Never serves a backup itself.
        Features.Backups.BackupEndpoints.MapBackups(app);

        // One VRChat user's stored profile and the 18+ flag (user profile sync design §6). The
        // queue and the record writer resolve optionally, like SyncDiagnostics does above.
        app.MapVRChatUsers();

        // One person's VRChat, Discord and Modbot accounts, tied together from whichever one a
        // link named, so the popup opens on the human being rather than on one of their accounts
        // (one view per person design §3). Its own address under /api/people, because the list
        // below answers a different question and the two were built at the same time.
        app.MapPersonLookup();

        // One world and one instance, for the popup that opens when somebody clicks either (spec
        // 10.2). Read entirely from Modbot's own tables -- opening a popup costs no VRChat
        // budget, however often a moderator does it.
        app.MapPlaces();

        // People, Discord people and worlds by name, for the command palette. One round trip,
        // narrowed per kind by the permission that gates the page each would be found on.
        app.MapSearch();

        // Live: the group's open instances right now and who is in each. From Modbot's own tables
        // only, so a page that refreshes every five seconds costs no VRChat budget.
        app.MapLive();

        // Messages to everyone in one of the group's open instances, sent now or at a time, from
        // the Live page. Send now is one request to VRChat; a scheduled one goes from the
        // calendar's loop. The sender and the fact log resolve optionally, like the writes below.
        Features.Announcements.AnnouncementEndpoints.MapAnnouncements(app);

        // Now: the front page's own data, when each person last looked and what happened since.
        // The rest of the page is read from the endpoints above it, under their own permissions.
        app.MapNow();

        // Live updates: the Live page's and the notifications' stream, a WebSocket with long
        // polling behind it (live updates design). The host must call UseWebSockets before this.
        app.MapLiveStream();

        // Chat: questions answered by the configured model, using tools that run with the asking
        // person's own permissions (AI chat design §3.1). Conversations are the owner's alone.
        app.MapChat();
        app.MapModbotMcp();

        // AI briefs: what Modbot recorded about one instance or one person, summarised from the
        // entries the popup's Activity tab shows the asker, as a Chat call (AI chat design §14).
        Features.Briefs.BriefEndpoints.MapBriefs(app);

        // Every new fact, as it is written, to a connected program (API keys design §5). The host
        // must call UseWebSockets before mapping this.
        app.MapEvents();

        // The same stream by long polling, for programs that can hold neither (API keys design §5.6).
        app.MapEventPoll();

        // The same events, sent to addresses the operator registers (API keys design §6).
        app.MapWebhooks();

        // Moderation accountability (spec 5.8): people acted on more than once, and the reviews
        // that open when a moderator's pattern looks unusual. Read from caches the review job
        // rebuilds; closing a review resolves ReviewFacts optionally, like the sync pieces above.
        app.MapRepeatOffenders();
        app.MapReviews();

        // The member list and the ban list as the sweeps last read them (member and ban sync
        // design §5), with search.
        app.MapMembers();

        // Everyone Modbot has a record of, member or not: the rest of vrchat_user, which the
        // member list by definition leaves out (everyone Modbot has seen design).
        app.MapPeople();

        // Ban case files (spec 5.8.3): the write-up of each ban, and the reason list moderators
        // pick from. The fact writer and the profile sync's recorder resolve optionally, like
        // the review close does; a host without them reads case files and refuses to write one.
        app.MapBanReasons();

        // Member profiles (member profiles design): the fields an admin sets up, and a member's
        // answers as staff read them.
        app.MapProfileFields();
        app.MapMemberProfiles();
        app.MapCaseFiles();

        // Kick, ban and unban (M4 §4). The only endpoints that change anything in VRChat, so the
        // gate and the fact log resolve optionally and a host without them refuses to act rather
        // than pretending to.
        app.MapModerationActions();

        // Notes: one moderator's own words about a person (notes design). Modbot-side only --
        // nothing here reaches VRChat -- so the fact log is the whole feature, and a host without
        // a fact writer reads notes and refuses to write one.
        Features.Notes.NoteEndpoints.MapNotes(app);

        // Watching a person: a moderator's "keep an eye on them", which flags them and tells the
        // team when they arrive (watching a person design). Nothing here reaches VRChat either.
        Features.Watches.WatchEndpoints.MapWatches(app);

        // Appeals against bans, logged by hand, and the yearly report (batch 3, step G). Staff
        // only, and nothing here reaches VRChat either.
        Features.Appeals.AppealEndpoints.MapAppeals(app);
        Features.Points.MemberPointEndpoints.MapMemberPoints(app);

        // The people waiting to be let into the group, read from VRChat when a moderator opens
        // the screen, and the two answers to one of them (join requests design). The gate and the
        // fact log resolve optionally here for the same reason they do above.
        Features.Requests.RequestEndpoints.MapJoinRequests(app);

        // The group's own page on VRChat: its profile, posts, roles, sent invites and gallery, changed from the VRChat
        // page. Each write is one request a person pressed a button for; the gate and the fact log
        // resolve optionally for the same reason they do above.
        Features.GroupPage.GroupProfileEndpoints.MapGroupProfile(app);
        Features.GroupPage.GroupPostEndpoints.MapGroupPosts(app);
        Features.GroupPage.GroupRoleEndpoints.MapGroupRoles(app);
        Features.GroupPage.GroupInviteEndpoints.MapGroupInvites(app);
        Features.GroupPage.GroupMemberRoleEndpoints.MapGroupMemberRoles(app);
        Features.GroupPage.GroupGalleryEndpoints.MapGroupGallery(app);
        Features.GroupPage.GroupGallerySubmissionEndpoints.MapGroupGallerySubmissions(app);

        // Planned events, and the calendar feed (calendar design). Publishing and opening happen in
        // the calendar's own loops; these only store what a person decides.
        Features.Calendar.CalendarEndpoints.MapCalendar(app);
        // Event templates: a name and the event form's fields without its dates (calendar templates plan).
        Features.Calendar.CalendarTemplateEndpoints.MapCalendarTemplates(app);
        // The public feed: the events visible to everyone, behind a switch (calendar design §6.1).
        Features.Calendar.PublicCalendarFeedEndpoints.MapPublicCalendarFeed(app);
        // What each time an event ran did: its instance, who came and who joined the group.
        Features.Calendar.CalendarResultsEndpoints.MapCalendarResults(app);
        Features.Calendar.CalendarSeriesEndpoints.MapCalendarSeries(app);
        // Lists of worlds, and an event's world picked from one: Pick again, and Next game during
        // the event (world lists design).
        Features.WorldLists.WorldListEndpoints.MapWorldLists(app);
        // The categories admins make for events, on top of VRChat's own list.
        Features.Calendar.CalendarCategoryEndpoints.MapCalendarCategories(app);
        // Members told before an event: the switch, the ways and the channel (event alerts design §3).
        Features.Calendar.EventAlertSettingsEndpoints.MapEventAlertSettings(app);
        Features.Calendar.WorldPickEndpoints.MapWorldPicks(app);

        // Giveaways: their rules, who entered, and the draws (giveaways design). Drawing happens
        // here because a person pressed Draw; a draw whose time simply came round is made by the
        // giveaway's own loop, through the same drawer.
        Features.Giveaways.GiveawayEndpoints.MapGiveaways(app);

        // Saved lists: a name and the giveaway rules, who is in each right now, and the export
        // (lists design). A list never does anything by itself; a giveaway or auto-invites can
        // name one among their rules.
        Features.Lists.ListEndpoints.MapLists(app);

        // Availability: the hours of the week each person on the team is free, entered by each person
        // for themselves, and the team's hours together (availability design). Modbot's own tables
        // only; nothing here reaches VRChat or Discord.
        Features.Availability.AvailabilityEndpoints.MapAvailability(app);

        // Partners: the other groups this one works with, kept by staff on the Partners page. Modbot's
        // own table only; nothing here reaches VRChat.
        Features.Partners.PartnerEndpoints.MapPartners(app);

        // Feedback: what staff sent with the Feedback button, read and marked by the admins. Modbot's
        // own table only; nothing here leaves this server.
        Features.Feedback.FeedbackEndpoints.MapFeedback(app);

        // Terms and rules: the words and the rules staff type on the Terms and rules page, which
        // /term and /rule answer from. Modbot's own tables only; nothing here reaches Discord.
        Features.TermsAndRules.TermsAndRulesEndpoints.MapTermsAndRules(app);

        // What members told the mods with /report and Report to mods, and closing it with a note
        // (Discord commands design §3.4). Reports about a staff account need Review tickets too.
        Features.Reports.ReportEndpoints.MapReports(app);

        // Posts on the Marketing tab, and its Settings topic (posts design). Sending happens in each
        // site's own loop; these store what a person decides, and edit or delete a post on a site.
        Features.Posts.PostEndpoints.MapPosts(app);
        app.MapPostSettings();

        // The weekly member spotlight's draft waiting for staff to pick a member (spotlight design).
        Features.Spotlight.SpotlightEndpoints.MapSpotlight(app);

        // Whether this deployment is a demo, and the control that puts its data back (demo mode
        // design §6). Mapped everywhere; on anything but a demo it answers "no" and refuses the
        // reset, because the web app asks it on every load to decide whether to show the marker.
        Features.Demo.DemoEndpoints.MapDemo(app);

        // Onboarding (spec 7.1). Each step is its own slice because each one is independently
        // re-runnable from settings later -- they are not stages of a single transaction, and
        // modelling them as one endpoint with a step counter would make the "re-run just the
        // connection check" case the awkward one instead of the ordinary one.
        app.MapOnboardingStatus();
        app.MapCreateAdmin();
        app.MapVerifyVRChat();
        app.MapTestConnection();
        app.MapSelectGroup();
        app.MapIntegrations();
        app.MapCompleteOnboarding();
    }
}

/// <param name="Version">Calendar release version, <c>YYYY.M.PATCH</c>.</param>
/// <param name="ApiVersion">Highest API version this server speaks.</param>
/// <param name="ApiVersionMinimum">Lowest API version this server still speaks.</param>
public sealed record VersionResponse(string Version, int ApiVersion, int ApiVersionMinimum);
