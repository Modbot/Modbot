using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modbot.Analytics;
using Microsoft.AspNetCore.DataProtection;
using Modbot.Api;
using Modbot.Api.Auth;
using Modbot.Api.Conventions;
using Modbot.Api.Features.Demo;
using Modbot.Core.Cloud;
using Modbot.Core.Configuration;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Core.Email;
using Modbot.Demo;
using Modbot.Api.Features.Companion;
using Modbot.Api.Features.Evidence;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Core.Logging;
using Modbot.Core.Logging.Store;
using Modbot.Core.Machine;
using Modbot.Core.Names;
using Modbot.AI;
using Modbot.Moderation;
using Modbot.Discord;
using Modbot.Evidence;
using Modbot.Evidence.Upload;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.Core.Updates;
using Modbot.VRChat;
using Modbot.Server.Data;
using Modbot.Server.Health;
using Modbot.Server.Startup;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;

var env = ModbotEnvironment.Read();

// The build writing the OpenAPI document runs this file too (BuildTimeDocument). It needs a
// database address to get past the check below, and never connects to it.
if (BuildTimeDocument.IsRunning)
    env = new ModbotEnvironment { DatabaseUrl = BuildTimeDocument.PlaceholderDatabaseUrl };

// Logging comes up before anything else, so a failure during startup is recorded rather than lost.
// The clock is constructed here rather than resolved from DI: logging must exist before the
// container does, and SystemModbotClock is the only implementation permitted to read the machine.
var clock = new SystemModbotClock();

// Where the logs would go, and whether anything written there survives a redeploy. The platform
// supplies a default; the marker file supplies evidence, and evidence wins -- so a volume mounted
// on a platform assumed ephemeral is treated as ephemeral for exactly one boot and correctly from
// the next restart onwards. See PersistenceProbe.
var platform = HostPlatform.Detect();
var bootId = Guid.NewGuid().ToString("n");

var persistence = PersistenceProbe.Probe(ModbotLogOptions.DefaultDirectory, bootId);

// Log files are written regardless of what the probe found. The probe reports; it does not
// decide. A managed platform is only evidence that the disk *might* be discarded -- Railway,
// Fly.io and Render all support volumes -- and silently withholding the files from an operator
// who mounted one takes away the artefact they went looking for, in the situation where they
// most need it. The warning below is the whole intervention.
var writeLogFiles = !persistence.IsUnwritable;

// LOG_LEVEL, when it is set, is the last word on how much is recorded and how much reaches the
// terminal. When it is not, MODBOT_DEBUG_LOGGING still means what it always did: the Debug streams
// fill up while the console stays at Information, so turning it on does not make the terminal
// unreadable.
var logLevel = ModbotConsoleLog.ReadLevel(env.DebugLogging ? LogEventLevel.Debug : LogEventLevel.Information);
var consoleLevel = ModbotConsoleLog.ReadLevel(LogEventLevel.Information);

// The fourth destination: the database, so the log can be read in the app by an operator with no
// Seq and no disk that survives a redeploy. Built here, before the database is known to be
// reachable, so the lines this startup writes are queued and land in the table once the migrations
// have made one. Connected below, after DatabaseMigrator has run.
var databaseLog = BuildTimeDocument.IsRunning ? null : new DatabaseLogSink(clock);

Log.Logger = ModbotLogging.Create(
    new ModbotLogOptions
    {
        Debug = env.DebugLogging,
        SeqUrl = env.SeqUrl,
        Level = logLevel,
        ConsoleLevel = consoleLevel,
        ConsoleMode = ModbotConsoleLog.ReadMode(),
        // The build writing the OpenAPI document leaves no log files behind.
        WriteFiles = writeLogFiles && !BuildTimeDocument.IsRunning,
        DatabaseSink = databaseLog,
    },
    clock);

// An exception on a thread nobody is awaiting kills the process with the sinks still holding what
// they had not written, so the one line saying why is the line that gets lost. Set up before
// anything that could throw on a background thread, which is everything below.
CrashGuard.Watch();

var crashDumps = CrashDumps.Read();
CrashGuard.PrepareDumpFolder(crashDumps);

try
{
    Log.Information("Modbot starting on port {Port}", env.Port);
    Log.Information(
        "Host looks like {Platform}{Evidence}. {Persistence}",
        platform.Name,
        platform.Evidence is null ? "" : $" (from {platform.Evidence})",
        persistence.Explanation);

    // Said on every boot, because the moment an operator wants to know whether dumps are on is
    // after the crash that would have written one, and the startup line is what they still have.
    Log.Information("{CrashDumps}", crashDumps.Explanation);

    if (crashDumps.On && platform.AssumeEphemeralFilesystem
        && persistence.Evidence != PersistenceEvidence.SurvivedRestart)
    {
        Log.Warning(
            "A crash dump written on {Platform} goes with the container filesystem unless a volume "
            + "is mounted where it is written. Point {Variable} inside a mounted volume.",
            platform.Name,
            CrashDumps.PathVariable);
    }

    if (!writeLogFiles)
    {
        Log.Error(
            "Log files are not being written. {Explanation} Console and Seq are unaffected.",
            persistence.Explanation);
    }
    else if (platform.AssumeEphemeralFilesystem
             && persistence.Evidence != PersistenceEvidence.SurvivedRestart)
    {
        // A warning, never a decision. If a volume is mounted this is a false alarm that the next
        // restart clears by itself, and the cost of being wrong in this direction is one log
        // line -- against losing the files entirely in the other.
        Log.Warning(
            "Log files are being written to {Directory}, but {Platform} discards the container "
            + "filesystem on redeploy unless a volume is mounted there. If you have not mounted "
            + "one, these files will not survive. {Seq}",
            ModbotLogOptions.DefaultDirectory,
            platform.Name,
            env.SeqUrl is null
                ? "Set SEQ_URL for a durable copy."
                : "SEQ_URL is set, so a durable copy is being shipped there.");
    }

    if (env.Validate() is { } problem)
    {
        // One clear sentence naming the variable -- the reader is looking at a hosting dashboard,
        // not a stack trace.
        Log.Fatal("{Problem}", problem);
        return 1;
    }

    string connectionString;
    try
    {
        // WithConnectionLimit stops Modbot promising a hundred database connections on a machine
        // that cannot serve them, and leaves an operator's own number alone. See DatabaseUrl.
        connectionString = DatabaseUrl.WithConnectionLimit(
            DatabaseUrl.ToConnectionString(env.DatabaseUrl!));
    }
    catch (FormatException e)
    {
        Log.Fatal("{Problem}", e.Message);
        return 1;
    }

    // Whether this is a public demo, decided before anything is registered: a demo composes a
    // different host -- no VRChat sync, no Discord bot, no mail -- and the decision depends on
    // what is already in the database (demo mode design §2). The build that writes the OpenAPI
    // document never reaches a database, so it is never a demo.
    var demo = BuildTimeDocument.IsRunning ? new DemoMode() : DemoMode.From(env);

    if (BuildTimeDocument.IsRunning)
        demo.Decide(hasStaffAccount: false, onboardingComplete: false, holdsDemoData: false);
    else
        Log.Information("{Explanation}", await DemoStartup.DecideAsync(demo, connectionString));

    // Whether this is the local test stack talking to a pretend VRChat, decided the same way and for
    // the same reason: what is registered below depends on it, and on what is already in the
    // database. A demo never talks to VRChat at all, so pretend VRChat is off for it, and the build
    // that writes the OpenAPI document never reaches a database. With the variable unset the database
    // is tried once and a failure is not an error here; a database set up with pretend VRChat is
    // locked after the migrations instead, so it keeps VRChat off when the variable is missing.
    var pretend = BuildTimeDocument.IsRunning || demo.IsOn ? new PretendVRChatMode() : PretendVRChatMode.From(env);

    if (BuildTimeDocument.IsRunning || demo.IsOn)
    {
        pretend.Decide(hostIsLocal: true, databaseHasRealVRChatSignIn: false, databaseIsMarkedPretend: false);
    }
    else
    {
        var explanation = await PretendVRChatStartup.DecideAsync(pretend, platform, connectionString);

        if (pretend.WasTurnedAway)
            Log.Error("{Explanation}", explanation);
        else
            Log.Information("{Explanation}", explanation);
    }

    var builder = WebApplication.CreateBuilder(args);

    // Serilog takes over the logging for everything ASP.NET Core and Entity Framework write, and
    // registering it on the services (rather than only as a provider) also registers the diagnostic
    // context that UseSerilogRequestLogging needs further down.
    //
    // The rule that used to be an ILoggerFactory filter here -- ASP.NET Core narrates four
    // Information lines per request, and the container's health probe is a request every thirty
    // seconds, which is eleven thousand lines a day of nothing in the stream section 4.4.1 calls
    // "the application record" -- is now a MinimumLevel.Override inside the logger itself
    // (ModbotConsoleLog.Start). Same effect, and it applies to the log files and Seq as well,
    // instead of only to what happens to pass through Microsoft.Extensions.Logging.
    // MODBOT_DEBUG_LOGGING and LOG_LEVEL=Debug both restore them.
    builder.Logging.ClearProviders();
    builder.Services.AddSerilog(Log.Logger);

    builder.WebHost.UseUrls($"http://0.0.0.0:{env.Port}");

    // Every request may carry 1 MiB and no more, unless its endpoint raises the cap for itself
    // (uploads and imports do). The server's own default is 30 MB, far more than anything a
    // stranger needs to send. The addresses open without a sign-in have tighter caps, set from
    // OutsideAccessList by UseOutsideBodyCaps below.
    builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = OutsideBodyCaps.HostDefault);

    builder.Services.AddSingleton(env);
    builder.Services.AddSingleton<IModbotClock>(clock);

    // The decision made above, for everything downstream to ask. Nothing else in Modbot works out
    // for itself whether this is a demo.
    builder.Services.AddSingleton(demo);
    builder.Services.AddSingleton<DemoState>();

    // Likewise whether pretend VRChat is on: nothing else works it out for itself.
    builder.Services.AddSingleton(pretend);

    // What startup worked out about its surroundings, so the settings page reports what this
    // process is actually doing rather than re-deriving it and possibly disagreeing with it.
    // The public address is read from the platform once, here, and only ever *suggested*: a
    // person confirms it on the settings page before any link is built from it (accounts and
    // access design §4.2). Same rule as the bucket variables in §8.1 -- a prefill, not a setting.
    builder.Services.AddSingleton(new DeploymentInfo(
        platform, persistence.Evidence, writeLogFiles,
        PublicAddress.Suggest(),
        BuildSource.Detect(BuildSource.ReadFrom(typeof(Program).Assembly))));

    // Which EF lines are written at which level is decided in ModbotContext.OnConfiguring, so
    // every construction path agrees -- the host, the test suites and `dotnet ef`. See
    // DatabaseLogLevels.
    builder.Services.AddDbContext<ModbotContext>(options => options.UseNpgsql(connectionString));

    // The key lives in the database and is created on first boot, so the protector cannot be
    // constructed until the schema exists. Resolution blocks once; the warm-up below makes that
    // once happen during startup rather than inside somebody's first request.
    builder.Services.AddSingleton<ISecretProtector>(services =>
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        return AesGcmSecretProtector.CreateAsync(db).GetAwaiter().GetResult();
    });

    // One answer for five seconds, so asking /health/ready in a loop is not a database check per ask.
    builder.Services.AddSingleton<DatabaseHealthCache>();

    builder.Services.AddHealthChecks()
        .AddCheck<DatabaseHealthCheck>(
            DatabaseHealthCheck.Name,
            tags: [DatabaseHealthCheck.ReadyTag]);

    // Before AddModbotAuth, whose fallback Discord messenger is a TryAdd: the real one has to be
    // registered first to win. Today it sends one person a direct message with the stored bot
    // token, which is all the forgot-password flow needs (accounts and access design §4.2).
    //
    // A demo registers neither the bot nor the messenger. The bot connects on its own schedule as
    // soon as a token is stored, so the only sure way to keep a demo off Discord is not to have one
    // (demo mode design §3.2); the messenger's place is taken by one that refuses, registered below.
    if (!demo.IsOn)
        builder.Services.AddModbotDiscord();
    else
        builder.Services.AddSingleton<IDiscordMessenger, DemoDiscordMessenger>();

    // Where this server talks to Modbot Cloud for its own purposes, and whether it does, from
    // MODBOT_CLOUD_ENDPOINT and MODBOT_CLOUD_DISABLED (central services spec 1.1). Companions
    // are never told it: they have their own settings.
    var cloud = ModbotCloudAddress.From(env);
    builder.Services.AddSingleton(cloud);

    // The term lists come from Cloud, and MODBOT_CLOUD_DISABLED stops the fetch. Registered before
    // AddModbotModeration, whose TryAdd would otherwise win with the default address.
    builder.Services.AddSingleton(new TermListHubOptions
    {
        Address = cloud.Endpoint.AbsoluteUri.EndsWith('/')
            ? cloud.Endpoint
            : new Uri(cloud.Endpoint.AbsoluteUri + "/"),
        Disabled = cloud.Disabled,
    });

    // Registers this server with Cloud and reports every six hours (central services spec 5). Not
    // through the VRChat gate and not through the egress proxy: Cloud is not VRChat, so a call to it
    // must not spend a VRChat rate-limit budget or leave by an address set aside for VRChat.
    builder.Services.AddHttpClient(CloudServerClient.HttpClientName);
    builder.Services.AddSingleton<CloudServerClient>();

    // The one fetch the MCP sign-in makes: an AI app's published metadata document, when the
    // app identifies itself by an address rather than by registering.
    // The address is a stranger's, so the fetch may only go to the public internet: no
    // redirects (a public address could send it somewhere private), and every connection is
    // made to an address checked at the moment of connecting.
    builder.Services.AddHttpClient(Modbot.Api.Features.Mcp.McpClientDocuments.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize = Modbot.Api.Features.Mcp.McpClientDocuments.MaxDocumentBytes;
        })
        .ConfigurePrimaryHttpMessageHandler(() => Modbot.Api.Features.Mcp.McpClientDocuments.PublicOnlyHandler());
    builder.Services.AddScoped<ServerReporter>();

    // A demo reports nothing. Its figures are made up and its group is somebody else's.
    if (!demo.IsOn)
        builder.Services.AddHostedService<ServerReportingService>();

    // AutoMod (AutoMod design): the engine reads its rules from the database on every check, so
    // it does nothing until an operator switches it on. Term lists run with AI off.
    builder.Services.AddModbotModeration();
    builder.Services.AddModbotModerationJobs();
    // What the newest Modbot release is. Deliberately on its own path rather than behind
    // ModbotCloudAddress: MODBOT_CLOUD_DISABLED turns off the Cloud features -- reporting, app
    // logs, term lists, the public instances listing -- and being told that a newer version exists
    // is not one of them. Nothing about this deployment is sent, so there is nothing for that
    // variable to protect, and the deployments least in touch with the project must not also be
    // the ones never told about a security fix. The switch that does turn this off is the
    // operator's own, on the settings row, and it defaults to on.
    builder.Services.AddSingleton(ModbotUpdateAddress.From(env));
    builder.Services.AddHttpClient(UpdateCheckClient.HttpClientName);
    builder.Services.AddSingleton<UpdateCheckClient>();
    builder.Services.AddScoped<UpdateChecker>();
    builder.Services.AddHostedService<UpdateCheckService>();

    // How hard this machine is working, for the bottom of Host & Database (machine usage design).
    // A window of readings in memory and nothing else: no table, no migration, and nothing that
    // survives a restart, because the question it answers is only ever about right now.
    builder.Services.AddSingleton<MachineUsageSampler>();
    builder.Services.AddHostedService<MachineUsageService>();

    // Where every AI feature gets its client (M8 section 4). It reads the settings row on each
    // call and hands out nothing while AI is off, so it needs nothing from startup. Adds the AI
    // half of AutoMod, topic checks, on top of the engine above.
    builder.Services.AddModbotAi();

    // Deletes call log rows past the operator's keep-for setting, once a day.
    builder.Services.AddModbotAiCallLogPrune();

    // Scheduled AI insights (AI insights design §3). Nothing is written while AI is off or no kind
    // of insight is switched on.
    builder.Services.AddModbotAiInsightSchedule();

    // Model prices from OpenRouter, once a day while AI is on and set to OpenRouter (AI chat design §10).
    builder.Services.AddModbotAiPriceFetch();

    builder.Services.AddModbotAuth();

    // Persist the data protection key ring in Postgres. Without this the keys live in memory and
    // are regenerated on every start, so every redeploy or container restart silently signs out
    // every moderator -- on a platform that restarts routinely, that is not an edge case.
    builder.Services
        .AddDataProtection()
        .SetApplicationName("Modbot")
        .PersistKeysToDbContext<ModbotContext>();
    builder.Services.AddModbotAnalytics();

    // The gate and everything it refuses to work without (spec 4.1). Registered here rather than
    // inside Modbot.Api because composition is the host's job (spec 2.5), and registered
    // unconditionally because it reads its credentials from the database -- an unconfigured
    // deployment gets a gate in the Unconfigured state, which is exactly what the onboarding
    // wizard needs to be able to ask.
    builder.Services.AddModbotVRChat();

    // The producers. Until this line existed, the three maintenance services above -- partitions,
    // daily totals, retention -- kept an empty fact log in perfect order, because nothing in Modbot
    // had ever written a fact.
    //
    // After AddModbotVRChat, because the audit-log and group-info jobs resolve IVRChatGate from
    // it and IFactWriter from AddModbotAnalytics. Safe on a fresh deployment: both read
    // Settings.ManagedGroupId, report NotConfigured and issue no requests at all until onboarding
    // has chosen a group.
    //
    // A demo runs none of it, and replaces the gate itself, so that nothing anywhere -- a sync job,
    // a chat tool, a kick from the members list -- can reach VRChat from a demo. Registered after
    // AddModbotVRChat so the later registration wins.
    if (demo.IsOn)
        builder.Services.AddSingleton<IVRChatGate>(new DemoVRChatGate(clock));
    else
        builder.Services.AddModbotVRChatSync();

    // Pretend VRChat on, or a pretend database started without it: the gate refuses everything, so
    // nothing can reach the real VRChat. When it is on there is no pretend client yet, so refusing
    // is all it can do for now. Asked on every call, because a pretend database can be found only
    // after the migrations. Not a demo (which has its own gate above); with the variable unset and
    // no marker, every call goes to the gate registered above.
    if (!demo.IsOn)
        PretendGuardedVRChatGate.Wrap(builder.Services, pretend, clock);

    // Evidence storage (evidence design §6). AddModbotEvidence resolves its options at
    // registration, which is before migrations have run and therefore before there is a Settings
    // row to read -- so it necessarily starts at EvidenceBackend.None.
    //
    // AddModbotEvidenceSettings is what makes the choice reachable: it puts the store behind a
    // holder that can be rebuilt, so LoadEvidenceSettingsAsync below can bind the saved row onto
    // the same options object after the schema exists, and so a backend chosen on the settings
    // page takes effect on the next request rather than the next deployment. That last part
    // matters more than convenience -- §8.4 keeps Modbot running through a lost store precisely
    // because the settings page is the only place to fix one, and a fix that needed a restart
    // would give most of that back.
    builder.Services.AddModbotEvidence();
    builder.Services.AddModbotEvidenceSettings();

    // Scheduled backups (scheduled backups plan, 2026-12-05): pg_dump over the same DATABASE_URL
    // connection, locked with the recovery key, to a folder or the evidence bucket. Never on a
    // demo, whose data is made up and reset on a timer.
    if (!demo.IsOn)
        Modbot.Backups.BackupsServiceCollectionExtensions.AddModbotBackupSchedule(builder.Services);

    // The Postgres side of it (§7). Modbot.Evidence owns no migrations by design, so it declares
    // IEvidenceMetadata and the table lives here.
    builder.Services.AddScoped<IEvidenceMetadata, DatabaseEvidenceMetadata>();

    // The client and overlay surface (M3 §4, client protocol §3-§6): pairing, batched ingest,
    // overlay reads and the alert long poll.
    //
    // Registered by the host rather than inside AddModbotApi, because it depends on IFactWriter
    // from AddModbotAnalytics and AddModbotApi cannot guarantee that ordering -- a caller that
    // wires the API without the analytics foundation gets endpoints whose parameters cannot be
    // resolved, and minimal APIs report that by throwing while mapping routes, taking every
    // other endpoint in the host down with it. Composition is the host's job (spec 2.5).
    builder.Services.AddClientApi();

    // Which of the group's instances anyone can join, sent to Cloud so modbot.co can list them
    // (central services design §4.6). On by default, off with the setting or MODBOT_CLOUD_DISABLED.
    //
    // Never on a demo. Its instances are made up, and a made-up event on a public page is a lie
    // somebody would try to join.
    if (!demo.IsOn)
        builder.Services.AddPublicInstances();

    // Fills the searchable form of every stored name for rows from before the columns existed,
    // and again after the folding rules change. Runs once after startup and stops.
    builder.Services.AddHostedService<NameCatchUpService>();

    // The log in the database: the sink itself, so the Health page can say how it is doing, and the
    // daily job that deletes lines past the keep-for setting.
    if (databaseLog is not null)
    {
        builder.Services.AddSingleton(databaseLog);
        builder.Services.AddHostedService<LogRetentionService>();

        // The same lines, sent on to Modbot Cloud. On unless the operator turns it off, and off
        // entirely when MODBOT_CLOUD_DISABLED is set -- the shipper checks both every pass, so a
        // change takes effect without a restart.
        builder.Services.AddScoped<CloudLogShipper>();
        builder.Services.AddHttpClient(CloudLogShipper.HttpClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        builder.Services.AddHostedService<CloudLogShipService>();
    }

    // The Credits page's sponsors, early adopters and contributors, read from Cloud and cached.
    // Registered by the host because it needs the Cloud address registered just above.
    builder.Services.AddSingleton<Modbot.Api.Features.Credits.CloudShowcase>();
    builder.Services.AddHttpClient(
        Modbot.Api.Features.Credits.CloudShowcase.HttpClientName,
        client => client.Timeout = TimeSpan.FromSeconds(15));

    builder.Services.AddModbotApi();

    // Sends new events to registered webhooks (API keys design §6). Reads the settings and the
    // fact log each pass, so a deployment with no webhooks does one small query every two seconds.
    builder.Services.AddWebhookDelivery();

    // Sends the calendar's events to the Google calendar in Settings (Google Calendar design, step
    // 2). Reads the settings row every twenty seconds and does nothing more until Google is set up
    // and Sending is on.
    builder.Services.AddGoogleCalendarSending();

    // Puts the calendar's events on the Twitch schedule. Reads the settings row every twenty seconds
    // and does nothing more until Twitch is set up and Keep Twitch schedule updated is on.
    builder.Services.AddTwitchScheduleSending();

    // Sends Marketing posts to Bluesky (posts design §4.2c). Reads the settings row and the waiting
    // posts every thirty seconds, and asks Bluesky nothing until an account passed Check and Posting
    // is on.
    builder.Services.AddBlueskyPosting();

    // Edits sent posts when an event in one of their lists changes, for the ones with Keep updated
    // (posts design §8). Reads one row every two minutes when none use it.
    builder.Services.AddPostListUpdates();

    // Asks Twitch once a minute whether the channel is live (Twitch design). Reads the settings row
    // and does nothing more until Twitch is set up and the poll is on.
    builder.Services.AddTwitchLive();

    // Asks Patreon for each new patron's Discord account and, once a day, for every current patron.
    // Reads the settings row and does nothing more until Patreon is on and its keys are saved.
    builder.Services.AddPatreonCatchUp();

    // Makes the member spotlight draft once a week (spotlight design). Reads the settings row and
    // does nothing more while the spotlight is off.
    builder.Services.AddSpotlight();

    // Makes the "we're live" group post for an instance with people in it. Reads the settings row
    // and does nothing more while the setting is off.
    builder.Services.AddLivePosts();

    // Posts the day's birthdays in Discord and gives the birthday role. Reads the settings row and one
    // small table every five minutes while birthdays are off.
    builder.Services.AddBirthdays();

    // Saves a snapshot of the Discord server's roles and channels on the schedule Settings chooses. Reads the
    // settings row every ten minutes while the schedule is off.
    builder.Services.AddServerSnapshots();

    // Sends email the daily email limit held back, when the 24 hours have room again (accounts and
    // access design §4.4). One small query every thirty seconds when nothing is waiting.
    builder.Services.AddEmailQueue();

    // The one pipeline everything that needs to reach a person goes through (foundation §4.5), and
    // the background pass that tries the channels. Registered before the health checks, because
    // those now raise notifications rather than sending their own email.
    builder.Services.AddNotifications();

    // Closes watches whose end day has passed and reminds whoever set a follow-up when its day
    // comes. One small query a minute when there is nothing to do.
    builder.Services.AddWatchReminders();

    // Says when Modbot stops working: VRChat unreachable, the Discord bot down, sync
    // stopped, storage past a line, a spending limit reached, email stuck, logs not reaching Cloud.
    // Everything is off until somebody turns it on and chooses who is told.
    builder.Services.AddHealthAlerts();

    // The demo: the seeder, the background fill-in and the reset schedule, plus the relay that
    // makes sure no demo ever sends an email. AddModbotAuth registers the SMTP relay with a
    // TryAdd, so this plain Add after it wins (demo mode design §3.2).
    builder.Services.AddModbotDemo();

    if (demo.IsOn)
        builder.Services.AddScoped<IMailRelay, DemoMailRelay>();

    if (BuildTimeDocument.IsRunning)
        BuildTimeDocument.RemoveBackgroundServices(builder.Services);

    var app = builder.Build();

    // Spec 8.2: migrations run here, before the first request, because a self-hosted appliance
    // must not require the operator to run a migration command. The partition maintainer starts
    // with the rest of the hosted services immediately afterwards, so the fact log has somewhere
    // to write from the first fact.
    if (!BuildTimeDocument.IsRunning)
    {
        if (await DatabaseMigrator.ApplyAsync(app.Services, connectionString, Log.Logger) is { } failure)
        {
            Log.Fatal("{Problem}", failure);
            return 1;
        }

        _ = app.Services.GetRequiredService<ISecretProtector>();

        // The table exists now, so the queued startup lines can be written and everything after
        // this goes straight in. Before this point the sink queues and writes nothing.
        databaseLog?.Start(connectionString);

        // The marker that keeps this database off the real VRChat from now on, written before the
        // first request and so before anything can sign in; and, for a database that already holds
        // it, the lock that startup could not always put on earlier.
        if (!demo.IsOn)
            await PretendVRChatStartup.SettleAsync(app.Services);

        // The demo's group, people, instances and team, written before the first request so nobody
        // ever sees an empty demo. The year of history behind it is written afterwards, by
        // DemoDataService, with a progress line on the Health page (demo mode design §5).
        await DemoStartup.SeedAsync(app.Services);

        // Until the first account exists, the setup wizard asks for this code, so whoever reaches
        // a fresh deployment first does not own it by being first (first-run setup code design).
        // Printed to the console only: the log files, Seq and the database log leave it out, the
        // last because it is sent on to Modbot Cloud. After the demo's seeding, which makes an
        // account, so a demo is never asked for one.
        await SetupCodeStartup.AnnounceAsync(app.Services);
    }

    // Now that the schema exists and the protector is warm, the stored evidence configuration can
    // be read and the store built from it, and the store marker probed (§8.3). Nothing here can
    // stop the host: a deployment whose evidence store is missing still ingests the audit log,
    // still records presence and still syncs bans -- §8.4 is explicit that trading live collection
    // that cannot be filled in later for a gesture about data already lost is the wrong trade.
    if (!BuildTimeDocument.IsRunning)
    {
        var evidence = await app.Services.LoadEvidenceSettingsAsync();
        Log.Information("Evidence store: {Explanation}", evidence.Explanation);
    }

    // One line per request, with the method, path, status and duration as properties. See
    // ModbotRequestLog for why the policy is shared and the wiring is not.
    app.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate = ModbotRequestLog.MessageTemplate;
        options.GetLevel = (context, _, error) => ModbotRequestLog.LevelFor(
            context.Request.Path.Value ?? "", context.Response.StatusCode, error is not null);
    });

    // The live event WebSocket (API keys design §5). Keep-alive pings are set per connection.
    app.UseWebSockets();

    // An error that leaves with no body gets the API's one error shape on the way out (API
    // conventions design §2). Ahead of authentication, so a 401 from sign-in is shaped too.
    app.UseApiProblems();

    // Routes that moved are rewritten to their new address first, so that the next step looks the
    // request up under the address the endpoint now has: its aliases are listed under that one.
    app.UseOldApiPaths();

    // One name for one kind of query parameter (API conventions design §3): `search`, `status`,
    // `vrchatUserId`, copied to the name each endpoint reads before it reads it.
    app.UseQueryAliases();

    // Before authentication, because what it turns away is signing in (demo mode design §3.2).
    app.UseDemoRefusals();

    // Other web addresses allowed to call the API with a key, when MODBOT_CORS_ORIGINS names any
    // (API conventions design §6). After routing, before sign-in, so a preflight is answered here.
    app.UseApiCors();

    // How often one visitor may ask for the addresses that answer without a sign-in. Before the
    // size caps and the files of the app, so a refused request costs as little as can be.
    app.UseOutsideLimits();

    // The size caps of the addresses that answer without a sign-in. After routing, which is what
    // tells it which address this is, and before sign-in, so an oversize body is turned away first.
    app.UseOutsideBodyCaps();

    app.UseAuthentication();
    app.UseAuthorization();

    app.MapModbotHealthChecks();
    app.MapModbotApi();

    // Mapped by the host for the same reason it is registered here: these endpoints resolve
    // IFactWriter, and a caller that maps the API without the analytics foundation would get a
    // route-mapping exception rather than a missing endpoint.
    app.MapClientApi();

    // The OpenAPI document is generated from the endpoints, so it cannot drift from what is
    // actually served. Scalar renders it for humans; the raw JSON feeds client generation.
    app.MapOpenApi("/api/openapi/{documentName}.json");
    app.MapScalarApiReference("/api/reference", options => options
        .WithTitle("Modbot API")
        .WithOpenApiRoutePattern("/api/openapi/{documentName}.json"));

    // The SPA is built into wwwroot by the Modbot.Web Vite build.
    app.UseDefaultFiles();
    app.UseStaticFiles();

    // Client-side routing needs every non-API path to return the app shell. Without this a
    // refresh on /setup -- which is where spec 7.1 sends a fresh deployment, so it is the very
    // first URL anybody sees -- returns a 404 from the static file middleware.
    app.MapFallbackToFile("index.html");

    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Modbot failed to start");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

// Exposed so WebApplicationFactory<Program> can boot the host in tests.
public partial class Program;
