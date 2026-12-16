using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api;
using Modbot.Api.Auth;
using Modbot.Api.Conventions;
using Modbot.Api.Features.Companion;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Time;
using Modbot.Api.Tests.Fakes;
using Modbot.TestSupport;
using Modbot.VRChat;
using Modbot.VRChat.Scheduling;
using Modbot.VRChat.Sync;
using Modbot.VRChat.Users;
using Modbot.AI;
using Modbot.Moderation;

namespace Modbot.Api.Tests;

/// <summary>
/// A real ASP.NET Core pipeline over the real database, driven in-process.
/// </summary>
/// <remarks>
/// Built by hand rather than through <c>WebApplicationFactory</c> because Modbot.Api is a class
/// library with no entry point of its own -- composition is the host's job (spec 2.5). Probe
/// endpoints guarded by <c>RequiresFlag</c> live here rather than in the shipped surface, so the
/// authorisation tests do not depend on which real endpoints happen to exist yet.
/// </remarks>
public sealed class ApiTestHost : IAsyncDisposable
{
    public const string OpenProbe = "/probe/open";
    public const string AuditProbe = "/probe/audit";
    public const string TwoFlagProbe = "/probe/audit-and-settings";

    private readonly WebApplication _app;
    private readonly PostgresFixture _db;
    private int _disposed;

    private ApiTestHost(WebApplication app, HttpClient client, FakeClock clock, FakeVRChatGate gate, PostgresFixture db)
    {
        _app = app;
        _db = db;
        Client = client;
        Clock = clock;
        VRChat = gate;
    }

    public HttpClient Client { get; }

    public FakeClock Clock { get; }

    /// <summary>The scripted gate. Nothing in these tests reaches the real VRChat API.</summary>
    public FakeVRChatGate VRChat { get; }

    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// The code the setup wizard asks for while no account exists, or null once it has been
    /// dropped. Each host makes its own, as each process does.
    /// </summary>
    public string? SetupCode =>
        Services.GetRequiredService<Modbot.Api.Features.Onboarding.SetupCode>().Current;

    /// <summary>The in-process server, for what <see cref="Client"/> cannot do -- opening a WebSocket.</summary>
    public TestServer Server => _app.GetTestServer();

    /// <param name="configure">
    /// Last word on the container, after every registration the host makes: a test substitutes
    /// the email sender or the delay scheduler here, and the later registration wins.
    /// </param>
    /// <param name="companion">
    /// Also map the companion's surface, pairing codes and paired devices included. The shipped
    /// host maps it beside the API (<c>MapClientApi</c>); most tests here have no use for it.
    /// </param>
    /// <param name="outsideLimits">
    /// Also count and refuse requests the way the shipped host does (<c>UseOutsideLimits</c>). Off
    /// by default: a test that makes hundreds of requests from one address must not be refused.
    /// </param>
    public static async Task<ApiTestHost> StartAsync(
        PostgresFixture db,
        FakeVRChatGate? gate = null,
        Action<IServiceCollection>? configure = null,
        bool companion = false,
        bool outsideLimits = false)
    {
        var clock = new FakeClock();
        gate ??= new FakeVRChatGate();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();

        Register(builder, db.ConnectionString, clock, gate, configure, companion);

        var app = builder.Build();

        app.UseWebSockets();
        app.UseApiProblems();
        app.UseQueryAliases();
        app.UseOldApiPaths();
        app.UseApiCors();

        if (outsideLimits)
            app.UseOutsideLimits();

        app.UseOutsideBodyCaps();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapModbotApi();

        if (companion)
            app.MapClientApi();

        app.MapGet(OpenProbe, () => Results.Ok("open"));
        app.MapGet(AuditProbe, () => Results.Ok("audit"))
           .RequiresFlag(ModbotPermissions.ViewAuditLog);
        app.MapGet(TwoFlagProbe, () => Results.Ok("both"))
           .RequiresFlag(ModbotPermissions.ViewAuditLog | ModbotPermissions.ManageSettings);

        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        // https, because the session cookie is marked Secure and a cookie jar would refuse to
        // store it over plain http -- exactly as a browser would.
        var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");

        var host = new ApiTestHost(app, client, clock, gate, db);
        db.Track(host);
        return host;
    }

    /// <summary>
    /// Every route the shipped API maps, as the framework built them, without a database and
    /// without starting anything.
    /// </summary>
    /// <remarks>
    /// The same registrations a running test host has, because a handler's parameters are worked
    /// out from what the container can provide: leave one out and mapping throws, or the
    /// parameter is read from the body instead. Nothing here opens a connection, so the string
    /// the context is given is never used.
    /// </remarks>
    public static IReadOnlyList<RouteEndpoint> MappedRoutes(bool companion = false)
    {
        var builder = WebApplication.CreateSlimBuilder();

        Register(builder, "Host=none;Database=none", new FakeClock(), new FakeVRChatGate(), configure: null, companion);

        var app = builder.Build();
        app.MapModbotApi();

        if (companion)
            app.MapClientApi();

        return [.. ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()];
    }

    private static void Register(
        WebApplicationBuilder builder,
        string connectionString,
        FakeClock clock,
        FakeVRChatGate gate,
        Action<IServiceCollection>? configure,
        bool companion)
    {
        builder.Logging.QuietForTests();

        builder.Services.AddDbContext<ModbotContext>(o => o.UseNpgsql(connectionString));
        builder.Services.AddSingleton<IModbotClock>(clock);

        // Elapsed time and wall-clock time are different questions (spec 4.4). The connection
        // check reports how long the attempt took, which is the monotonic one.
        builder.Services.AddSingleton<IMonotonicClock>(new StopwatchMonotonicClock());

        // The real protector, over the real database: the onboarding slices store encrypted
        // secrets and a test that substituted a passthrough would not prove they round-trip.
        builder.Services.AddSingleton<ISecretProtector>(services =>
        {
            using var scope = services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            return AesGcmSecretProtector.CreateAsync(context).GetAwaiter().GetResult();
        });

        builder.Services.AddSingleton<IVRChatGate>(gate);

        // Account events are facts, so the account slices write through the real writer against
        // real partitions -- without the hosted maintenance services, which would race the tests.
        builder.Services.AddScoped<Modbot.Analytics.Facts.IFactWriter, Modbot.Analytics.Facts.FactWriter>();
        builder.Services.AddScoped<Modbot.Analytics.Facts.EventPartitionMaintainer>();

        // ModerationEngine opens a review when a rule's dismissal rate calls for one, so it needs
        // the writer of the review facts too -- without the rest of AddModbotAnalytics, which
        // would also add the hosted maintenance services this host deliberately leaves out.
        builder.Services.AddScoped<Modbot.Analytics.Reviews.ReviewFacts>();

        // The giveaway endpoints check rules and draw winners, again without the rest of
        // AddModbotAnalytics.
        builder.Services.AddScoped<Modbot.Analytics.Giveaways.GiveawayRuleChecker>();
        builder.Services.AddScoped<Modbot.Analytics.Giveaways.GiveawayDrawer>();
        builder.Services.AddScoped<Modbot.Analytics.Lists.ListRolePlanner>();

        // Linking an account offers a group invite; the endpoint needs the offer and the invite sender.
        builder.Services.AddScoped<Modbot.VRChat.Invites.GroupInvites>();
        builder.Services.AddScoped<Modbot.VRChat.Invites.GroupAutoInvites>();

        // The one writer of vrchat_user rows, without the hosted sync that would drain its queue:
        // linking a VRChat account records the fetched profile as a sighting, and the test host
        // has to be able to resolve the recorder for that endpoint to map.
        var profileOptions = new UserProfileSyncOptions().Clamped();
        var refreshQueue = new UserRefreshQueue();
        builder.Services.AddSingleton(profileOptions);
        builder.Services.AddSingleton(refreshQueue);
        builder.Services.AddScoped(sp => new VRChatUserProfiles(
            sp.GetRequiredService<ModbotContext>(),
            sp.GetRequiredService<Modbot.Analytics.Facts.IFactWriter>(),
            sp.GetRequiredService<Modbot.Analytics.Facts.EventPartitionMaintainer>(),
            sp.GetRequiredService<IModbotClock>(),
            refreshQueue,
            profileOptions));

        builder.Services.AddModbotAuth();
        builder.Services.AddModbotModeration();
        builder.Services.AddModbotAi();
        builder.Services.AddModbotApi();

        // The Modbot Cloud term-list client has no handler of its own, so without this a test that
        // opens the Modbot Hub list (AutoModActionsTests' old-path check) made a real request to
        // cloud.modbot.co from the build machine. A test that wants an answer from it still sets its
        // own handler below, and that one, being later, wins.
        builder.Services.AddHttpClient(HubTermLists.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new NoOutsideNetwork());

        if (companion)
            builder.Services.AddClientApi();

        configure?.Invoke(builder.Services);
    }

    /// <summary>Answers every request as a dropped connection, so a test never reaches the real internet by accident.</summary>
    private sealed class NoOutsideNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"The test host has no outside network ({request.RequestUri?.Host}).");
    }

    /// <summary>
    /// Puts the deployment back to "nobody has ever set this up".
    /// </summary>
    /// <remarks>
    /// The settings row is a singleton and the user table is shared by every test in the class,
    /// so onboarding tests -- which are almost entirely about the difference between
    /// "no staff account exists" and "one does" -- have to establish that difference rather than
    /// inherit whatever the previous test left. Safe because each test class has a database of
    /// its own (<see cref="PostgresFixture"/>) and a class's tests run one after another.
    /// </remarks>
    public static async Task ResetDeploymentAsync(PostgresFixture db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var context = db.NewContext();
        await context.Users.ExecuteDeleteAsync(ct);
        await context.Settings.ExecuteDeleteAsync(ct);

        // AI spend limits apply to every feature, so one test's limit for everyone would stop the
        // next test's AI call in a different feature.
        await context.AiSpendLimits.ExecuteDeleteAsync(ct);
        await context.AiFeatureLimits.ExecuteDeleteAsync(ct);
        await context.AiUsage.ExecuteDeleteAsync(ct);
        await context.AiModelPrices.ExecuteDeleteAsync(ct);
        await context.AiFetchedPrices.ExecuteDeleteAsync(ct);
        await context.AiLimitsReached.ExecuteDeleteAsync(ct);

        // The notification pipeline says a thing once and then counts repeats, and it decides that
        // from rows rather than from anything in memory -- which is the point of it, since a
        // pipeline that forgets on restart says everything twice. So one test's notification is
        // the next test's repeat, and its sends are counted against the next test's daily email
        // limit. Cleared in dependency order.
        await context.NotificationSends.ExecuteDeleteAsync(ct);
        await context.NotificationsForPeople.ExecuteDeleteAsync(ct);
        await context.Notifications.ExecuteDeleteAsync(ct);
        await context.NotificationChoices.ExecuteDeleteAsync(ct);
        await context.NotificationSettings.ExecuteDeleteAsync(ct);

        // The Discord server, its roles and the sync's own marker are part of "set up", so a
        // deployment put back to untouched has none of them. Without this, the second test to seed
        // the same server and role hits the primary key, and the sync marker a previous test moved
        // is the one the next test reads back.
        await context.CopiedActions.ExecuteDeleteAsync(ct);
        await context.DiscordRolePairs.ExecuteDeleteAsync(ct);
        await context.DiscordStaffRoles.ExecuteDeleteAsync(ct);
        await context.DiscordSyncState.ExecuteDeleteAsync(ct);
        await context.DiscordRoles.ExecuteDeleteAsync(ct);
        await context.DiscordChannels.ExecuteDeleteAsync(ct);
        await context.DiscordServers.ExecuteDeleteAsync(ct);

        // Several test files reuse the same VRChat and Discord ids ("author-1" and the like) for
        // an unrelated person in an unrelated scenario, the same way ReadSurfaceTestHost.ResetAsync
        // already has to for the audit-log tests. Without this, a fact one test wrote survives to
        // be counted by the next test that asks about the same id.
        await context.Database.ExecuteSqlRawAsync("DELETE FROM modbot_event", ct);

        await ClearEmailQueueAsync(db, ct);
    }

    /// <summary>
    /// Marks the outside access warning accepted, for a test that turns a warned switch on but is
    /// not about the warning itself (outside exposure plan, Part 2). Call it after
    /// <see cref="ResetDeploymentAsync"/>, which clears it with the rest of the settings.
    /// </summary>
    public static async Task AcceptOutsideAccessAsync(PostgresFixture db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var context = db.NewContext();
        var settings = await context.GetSettingsAsync(ct);
        settings.OutsideAccessAcceptedAt = DateTimeOffset.UnixEpoch;
        settings.OutsideAccessWarningVersion = OutsideAccessWarning.Version;
        await context.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Empties the email queue and puts the daily email limit back to its default. Every test's
    /// fake clock starts at the same instant, so one test's sends would count against the next
    /// test's limit.
    /// </summary>
    public static async Task ClearEmailQueueAsync(PostgresFixture db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var context = db.NewContext();
        await context.EmailQueue.ExecuteDeleteAsync(ct);
        await context.Settings.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.EmailLimitPer24Hours, Modbot.Core.Email.EmailLimit.Default), ct);
    }

    /// <summary>Signs in and returns the raw session cookie, ready for a <c>Cookie</c> header.</summary>
    public async Task<string> LoginAsync(string username, string password, CancellationToken ct)
    {
        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { username, password }, ct);

        response.EnsureSuccessStatusCode();

        return SessionCookie(response);
    }

    public static string SessionCookie(HttpResponseMessage response)
    {
        var setCookie = Assert.Single(
            response.Headers.GetValues("Set-Cookie"),
            v => v.StartsWith(ModbotAuth.CookieName, StringComparison.Ordinal));

        return setCookie.Split(';')[0];
    }

    public HttpRequestMessage Authenticated(HttpMethod method, string path, string cookie)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", cookie);
        return request;
    }

    /// <summary>One request with an optional JSON body and an optional session.</summary>
    public Task<HttpResponseMessage> SendJsonAsync(
        HttpMethod method, string path, object? body, string? cookie, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, path);

        if (cookie is not null)
            request.Headers.Add("Cookie", cookie);

        if (body is not null)
        {
            request.Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(body),
                System.Text.Encoding.UTF8,
                "application/json");
        }

        return Client.SendAsync(request, ct);
    }

    public static async Task<System.Text.Json.JsonElement> BodyOf(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        return System.Text.Json.JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>
    /// A fact's payload, parsed. PostgreSQL rewrites jsonb on the way in -- spaces after colons,
    /// keys reordered -- so asserting on the raw string is asserting on Postgres's formatter.
    /// </summary>
    public static System.Text.Json.JsonElement DataOf(ModbotEvent fact)
        => System.Text.Json.JsonDocument.Parse(fact.Data).RootElement.Clone();

    /// <summary>The facts of one type about one subject, newest first, straight from the log.</summary>
    public async Task<List<ModbotEvent>> FactsAsync(string type, string subjectId, CancellationToken ct)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();

        return await db.Events.AsNoTracking()
            .Where(e => e.Type == type && e.SubjectId == subjectId)
            .OrderByDescending(e => e.Id)
            .ToListAsync(ct);
    }

    /// <summary>Signs in as a freshly created, linked account holding these permissions.</summary>
    public async Task<(ModbotUser User, string Cookie)> SignedInAsync(
        ModbotPermissions permissions, CancellationToken ct, bool linked = true)
    {
        var name = $"u_{Guid.NewGuid():N}";
        var user = await CreateUserAsync(name, TestAccounts.Password, permissions, ct, linked);
        return (user, await LoginAsync(name, TestAccounts.Password, ct));
    }

    /// <summary>
    /// An account holding exactly these permissions, linked to a VRChat account unless a test
    /// says otherwise -- the link is required everywhere but the link endpoints themselves.
    /// </summary>
    public async Task<ModbotUser> CreateUserAsync(
        string username, string password, ModbotPermissions permissions, CancellationToken ct, bool linked = true)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        return await TestAccounts.CreateAsync(db, username, password, permissions, linked, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _db.Untrack(this);
        await _app.StopAsync();
        Client.Dispose();
        await _app.DisposeAsync();
    }
}

internal static class HttpContentJson
{
    public static Task<HttpResponseMessage> PostAsJsonAsync<T>(
        this HttpClient client, string path, T value, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(value);
        var content = new StringContent(json);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return client.PostAsync(path, content, ct);
    }
}
