using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.DiscordLink;
using Modbot.Api.Tests.Fakes;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Security;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.AlertSignUp;

/// <summary>
/// The member alert sign-up page: signing in with Discord from the page and coming back to it, listing
/// the offered alerts with the ones a member holds, and switching one on or off by giving or taking
/// its role -- only for an offered role, and giving only one that is still safe to give.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class AlertSignUpPageTests
{
    private const string PublicAddress = "https://modbot.example.com";
    private const string ClientId = "1111222233334444";
    private const string ClientSecret = "the-client-secret";

    private const string Guild = "700";
    private const string Red = "811";
    private const string Blue = "815";
    private const string Other = "816";

    private const long Community = (1L << 10) | (1L << 11);
    private const long Administrator = 1L << 3;

    private readonly PostgresFixture _db;

    public AlertSignUpPageTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeRoleActions : IDiscordAutomaticRoleActions
    {
        public DiscordAutomaticRoleOutcome Outcome { get; set; } = DiscordAutomaticRoleOutcome.Ok;

        public List<(string Guild, string User, string Role, string Reason)> Added { get; } = [];

        public List<(string Guild, string User, string Role, string Reason)> Removed { get; } = [];

        public Task<DiscordAutomaticRoleOutcome> AddRoleAsync(string guildId, string userId, string roleId, string reason, CancellationToken ct = default)
        {
            Added.Add((guildId, userId, roleId, reason));
            return Task.FromResult(Outcome);
        }

        public Task<DiscordAutomaticRoleOutcome> RemoveRoleAsync(string guildId, string userId, string roleId, string reason, CancellationToken ct = default)
        {
            Removed.Add((guildId, userId, roleId, reason));
            return Task.FromResult(Outcome);
        }
    }

    private sealed record Harness(ApiTestHost Host, FakeDiscordOAuthHandler Discord, FakeRoleActions Roles) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// A server with roles Red and Blue offered as alerts (Blue first), a third role that is not
    /// offered, and the signed-in person a member who holds Red.
    /// </summary>
    private async Task<Harness> StartAsync()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);

        await using (var clean = _db.NewContext())
        {
            await clean.EventAlertOptions.ExecuteDeleteAsync(Ct);
            await clean.DiscordMembers.ExecuteDeleteAsync(Ct);
        }

        var discord = new FakeDiscordOAuthHandler { UserId = RandomNumberGenerator.GetInt32(100_000_000, int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture) + "77" };
        var roles = new FakeRoleActions();

        var host = await ApiTestHost.StartAsync(_db, new FakeVRChatGate().SignedInAs(), services =>
        {
            services.AddHttpClient(DiscordOAuth.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => discord);
            services.AddSingleton<IDiscordAutomaticRoleActions>(roles);
        });

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();

        var settings = await db.GetSettingsAsync(Ct);
        settings.PublicAddress = PublicAddress;
        settings.DiscordOAuthClientId = ClientId;
        settings.DiscordOAuthClientSecretEncrypted = protector.Protect(ClientSecret);
        settings.DiscordGuildId = Guild;

        var at = host.Clock.UtcNow;

        db.DiscordRoles.AddRange(
            Role(Red, "Red", Community, at),
            Role(Blue, "Blue", Community, at),
            Role(Other, "Other", Community, at));

        db.EventAlertOptions.AddRange(
            new EventAlertOption { RoleId = Blue, Name = "Movie night", Position = 0 },
            new EventAlertOption { RoleId = Red, Name = "Game night", Position = 1 });

        db.DiscordMembers.Add(new DiscordMember
        {
            GuildId = Guild,
            UserId = discord.UserId,
            Username = "member_one",
            DisplayName = "Member One",
            FirstSeenAt = at,
            UpdatedAt = at,
            Roles = $"[\"{Red}\"]",
        });

        await db.SaveChangesAsync(Ct);

        return new Harness(host, discord, roles);
    }

    private static DiscordRole Role(string id, string name, long permissions, DateTimeOffset at) => new()
    {
        RoleId = id,
        GuildId = Guild,
        Name = name,
        Permissions = permissions,
        BotCanAssign = true,
        FirstSeenAt = at,
        UpdatedAt = at,
    };

    private static HttpRequestMessage Get(string path, params string?[] cookies)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        var present = cookies.OfType<string>().ToArray();
        if (present.Length > 0)
            request.Headers.Add("Cookie", string.Join("; ", present));

        return request;
    }

    private static string? CookieFrom(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            return null;

        var last = values.LastOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal));
        if (last is null)
            return null;

        var pair = last.Split(';')[0];
        return pair.Length == name.Length + 1 ? null : pair;
    }

    /// <summary>Signs in with Discord from the given page, returning where the callback sent the browser and the session cookie.</summary>
    private static async Task<(string Location, string Session)> SignInAsync(Harness h, string? page)
    {
        var path = page is null ? "/api/discord-link/sign-in" : $"/api/discord-link/sign-in?page={page}";
        var start = await h.Host.Client.SendAsync(Get(path), Ct);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);

        var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        var signInCookie = CookieFrom(start, LinkCookies.SignInCookie);
        Assert.NotNull(signInCookie);

        var callback = await h.Host.Client.SendAsync(
            Get($"/api/discord-link/callback?code=the-code&state={Uri.EscapeDataString(query["state"]!)}", signInCookie),
            Ct);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return (callback.Headers.Location!.OriginalString, CookieFrom(callback, LinkCookies.SessionCookie)!);
    }

    private static Task<HttpResponseMessage> SwitchAsync(Harness h, string roleId, bool on, string? session)
        => h.Host.SendJsonAsync(HttpMethod.Put, $"/api/discord-link/alerts/{roleId}", new { on }, session, Ct);

    private static async Task<JsonElement> ErrorBodyAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        var body = await ApiTestHost.BodyOf(response, Ct);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
        return body;
    }

    [Fact]
    public async Task SigningInFromTheAlertsPage_ComesBackToIt_AndFromAnythingElseToTheLinkPage()
    {
        await using var h = await StartAsync();

        Assert.Equal("/alerts", (await SignInAsync(h, "alerts")).Location);
        Assert.Equal("/link", (await SignInAsync(h, null)).Location);
        Assert.Equal("/link", (await SignInAsync(h, "somewhere-else")).Location);
    }

    [Fact]
    public async Task WithoutASession_ThePageHasNoAlertsAndNoPerson()
    {
        await using var h = await StartAsync();

        var body = await ApiTestHost.BodyOf(await h.Host.Client.SendAsync(Get("/api/discord-link/alerts"), Ct), Ct);

        Assert.True(body.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("discord").ValueKind);
        Assert.Equal(0, body.GetProperty("alerts").GetArrayLength());
    }

    [Fact]
    public async Task SignedIn_TheAlertsAreListedInOrder_WithTheOnesTheMemberHoldsOn()
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        var body = await ApiTestHost.BodyOf(await h.Host.Client.SendAsync(Get("/api/discord-link/alerts", session), Ct), Ct);

        Assert.Equal(h.Discord.UserId, body.GetProperty("discord").GetProperty("userId").GetString());

        var alerts = body.GetProperty("alerts").EnumerateArray().ToList();
        Assert.Equal([Blue, Red], alerts.Select(a => a.GetProperty("roleId").GetString()));
        Assert.Equal(["Movie night", "Game night"], alerts.Select(a => a.GetProperty("name").GetString()));
        Assert.Equal([false, true], alerts.Select(a => a.GetProperty("on").GetBoolean()));
    }

    [Fact]
    public async Task SwitchingWithoutASession_IsTurnedAway()
    {
        await using var h = await StartAsync();

        await ErrorBodyAsync(await SwitchAsync(h, Blue, true, null), HttpStatusCode.Unauthorized);

        Assert.Empty(h.Roles.Added);
        Assert.Empty(h.Roles.Removed);
    }

    [Fact]
    public async Task SwitchingOn_GivesTheRole_AndAnswersWithTheAlertOn()
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        var response = await SwitchAsync(h, Blue, true, session);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var added = Assert.Single(h.Roles.Added);
        Assert.Equal((Guild, h.Discord.UserId, Blue, "Modbot: event alert"), added);
        Assert.Empty(h.Roles.Removed);

        var alerts = (await ApiTestHost.BodyOf(response, Ct)).GetProperty("alerts").EnumerateArray().ToList();
        Assert.True(alerts.Single(a => a.GetProperty("roleId").GetString() == Blue).GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task SwitchingOff_TakesTheRoleAway_AndAnswersWithTheAlertOff()
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        var response = await SwitchAsync(h, Red, false, session);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var removed = Assert.Single(h.Roles.Removed);
        Assert.Equal((Guild, h.Discord.UserId, Red, "Modbot: event alert"), removed);
        Assert.Empty(h.Roles.Added);

        var alerts = (await ApiTestHost.BodyOf(response, Ct)).GetProperty("alerts").EnumerateArray().ToList();
        Assert.False(alerts.Single(a => a.GetProperty("roleId").GetString() == Red).GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task ARoleThatIsNotOffered_IsNotFound_AndNothingIsTried()
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        await ErrorBodyAsync(await SwitchAsync(h, Other, true, session), HttpStatusCode.NotFound);
        await ErrorBodyAsync(await SwitchAsync(h, Other, false, session), HttpStatusCode.NotFound);

        Assert.Empty(h.Roles.Added);
        Assert.Empty(h.Roles.Removed);
    }

    [Fact]
    public async Task ARoleThatLaterGainedAdministrator_CannotBeSwitchedOn_ButCanStillBeSwitchedOff()
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        await using (var context = _db.NewContext())
        {
            await context.DiscordRoles
                .Where(r => r.RoleId == Red)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Permissions, Community | Administrator), Ct);
        }

        await ErrorBodyAsync(await SwitchAsync(h, Red, true, session), HttpStatusCode.Conflict);
        Assert.Empty(h.Roles.Added);

        Assert.Equal(HttpStatusCode.OK, (await SwitchAsync(h, Red, false, session)).StatusCode);
        Assert.Single(h.Roles.Removed);
    }

    [Theory]
    [InlineData("left", HttpStatusCode.Conflict)]
    [InlineData("gone", HttpStatusCode.Conflict)]
    [InlineData("offline", HttpStatusCode.ServiceUnavailable)]
    [InlineData("failed", HttpStatusCode.BadGateway)]
    public async Task WhenDiscordCannotDoIt_TheAnswerSaysWhyAndTheSwitchStaysPut(string kind, HttpStatusCode expected)
    {
        await using var h = await StartAsync();
        var (_, session) = await SignInAsync(h, "alerts");

        h.Roles.Outcome = kind switch
        {
            "left" => DiscordAutomaticRoleOutcome.Left,
            "gone" => DiscordAutomaticRoleOutcome.Gone,
            "offline" => DiscordAutomaticRoleOutcome.Offline,
            _ => DiscordAutomaticRoleOutcome.Failed("Discord said no."),
        };

        await ErrorBodyAsync(await SwitchAsync(h, Blue, true, session), expected);
    }
}
