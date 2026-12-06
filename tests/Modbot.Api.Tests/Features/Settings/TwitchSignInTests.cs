using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.Core.Twitch;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Settings;

/// <summary>
/// Sign in to Twitch as the channel owner (calendar on the Twitch schedule, step 1): the callback leaves
/// a waiting sign-in alone for a wrong state, accepts only the checked channel and the schedule scope,
/// the tokens are renewed with the new refresh token kept first, a refused refresh asks to sign in
/// again, and a rate limit on a refresh is never sent twice.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class TwitchSignInTests
{
    private const string Path = "/api/settings/twitch";
    private const string Callback = "/api/twitch/callback";

    private readonly PostgresFixture _db;

    public TwitchSignInTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(ApiTestHost Host, FakeTwitch Twitch, string Cookie)> StartAsync()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);

        var twitch = new FakeTwitch();
        var host = await ApiTestHost.StartAsync(_db, configure: services =>
            services.AddHttpClient(TwitchClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => twitch));

        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        // Saved and checked, with a public address, which is what the button needs.
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(
            HttpMethod.Put, Path, new { clientId = FakeTwitch.ClientId, clientSecret = FakeTwitch.ClientSecret, channel = FakeTwitch.Login }, cookie, Ct)).StatusCode);

        await using (var context = _db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.PublicAddress = "https://modbot.example.com";
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct)).StatusCode);

        return (host, twitch, cookie);
    }

    private static async Task<string> StartSignInAsync(ApiTestHost host, string cookie)
    {
        var response = await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var url = new Uri((await ApiTestHost.BodyOf(response, Ct)).GetProperty("url").GetString()!);
        Assert.Equal("id.twitch.tv", url.Host);
        Assert.Contains("scope=channel%3Amanage%3Aschedule", url.Query, StringComparison.Ordinal);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("https://modbot.example.com/api/twitch/callback"), url.Query, StringComparison.Ordinal);

        return Uri.UnescapeDataString(url.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("state=", StringComparison.Ordinal))[6..]);
    }

    private static async Task<string> BackAsync(ApiTestHost host, string cookie, string code, string state)
    {
        var response = await host.SendJsonAsync(
            HttpMethod.Get, $"{Callback}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}", null, cookie, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    private async Task<Core.Data.Entities.Settings> SettingsAsync()
    {
        await using var context = _db.NewContext();
        return await context.GetSettingsAsync(Ct);
    }

    private async Task<(ApiTestHost Host, FakeTwitch Twitch, string Cookie)> SignedInAsync()
    {
        var started = await StartAsync();
        var state = await StartSignInAsync(started.Host, started.Cookie);

        Assert.Equal("/settings?twitch=signed-in#twitch", await BackAsync(started.Host, started.Cookie, FakeTwitch.OwnerCode, state));
        return started;
    }

    [Fact]
    public async Task ASignInIsOfferedOnlyWithAPublicAddress()
    {
        var (host, _, cookie) = await StartAsync();
        await using var running = host;

        await using (var context = _db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.PublicAddress = null;
            await context.SaveChangesAsync(Ct);
        }

        var response = await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("callbackAddress").ValueKind);
    }

    [Fact]
    public async Task AWrongState_LeavesTheWaitingSignInAlone()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        var state = await StartSignInAsync(host, cookie);

        Assert.Equal("/settings?twitch=expired#twitch", await BackAsync(host, cookie, FakeTwitch.OwnerCode, "not-the-state"));
        Assert.NotNull((await SettingsAsync()).TwitchSignInPendingEncrypted);
        Assert.Equal(0, twitch.UserTokensMade);

        Assert.Equal("/settings?twitch=signed-in#twitch", await BackAsync(host, cookie, FakeTwitch.OwnerCode, state));
        Assert.Null((await SettingsAsync()).TwitchSignInPendingEncrypted);
    }

    [Fact]
    public async Task AFinishedSignIn_CannotBeFinishedAgain()
    {
        var (host, _, cookie) = await StartAsync();
        await using var running = host;
        var state = await StartSignInAsync(host, cookie);

        await BackAsync(host, cookie, FakeTwitch.OwnerCode, state);

        Assert.Equal("/settings?twitch=expired#twitch", await BackAsync(host, cookie, FakeTwitch.OwnerCode, state));
    }

    [Fact]
    public async Task AnotherAccountOnTwitch_IsTheWrongChannel_AndStoresNothing()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        twitch.OwnerId = "999";
        twitch.OwnerLogin = "someoneelse";
        var state = await StartSignInAsync(host, cookie);

        Assert.Equal("/settings?twitch=wrong-channel#twitch", await BackAsync(host, cookie, FakeTwitch.OwnerCode, state));

        var settings = await SettingsAsync();
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
        Assert.Null(settings.TwitchSignedInLogin);
    }

    [Fact]
    public async Task ATokenWithoutTheScheduleScope_IsRefused()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        twitch.GrantedScopes = [];
        var state = await StartSignInAsync(host, cookie);

        Assert.Equal("/settings?twitch=refused#twitch", await BackAsync(host, cookie, FakeTwitch.OwnerCode, state));
        Assert.Null((await SettingsAsync()).TwitchUserTokenEncrypted);
    }

    [Fact]
    public async Task SigningIn_StoresBothTokensEncrypted_AndTheChannelsKind()
    {
        var (host, _, cookie) = await SignedInAsync();
        await using var running = host;

        var settings = await SettingsAsync();
        var protector = host.Services.GetRequiredService<ISecretProtector>();

        Assert.DoesNotContain("user-access-1", settings.TwitchUserTokenEncrypted, StringComparison.Ordinal);
        Assert.Equal("user-access-1", protector.Unprotect(settings.TwitchUserTokenEncrypted));
        Assert.Equal("user-refresh-1", protector.Unprotect(settings.TwitchRefreshTokenEncrypted));
        Assert.Equal("affiliate", settings.TwitchChannelKind);

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        var text = view.GetRawText();
        Assert.Equal(FakeTwitch.Login, view.GetProperty("signedInAs").GetString());
        Assert.DoesNotContain("user-access-1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("user-refresh-1", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANearlyEndedToken_IsRenewed_AndTheNewRefreshTokenIsKept()
    {
        var (host, twitch, cookie) = await SignedInAsync();
        await using var running = host;
        host.Clock.Advance(TimeSpan.FromHours(4));

        var checkedAgain = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct), Ct);

        Assert.Equal(1, twitch.RefreshRequests);
        Assert.Equal(2, twitch.UserTokensMade);
        Assert.Equal(FakeTwitch.Login, checkedAgain.GetProperty("signedInAs").GetString());
        Assert.Equal(JsonValueKind.Null, checkedAgain.GetProperty("signInProblem").ValueKind);

        var settings = await SettingsAsync();
        var protector = host.Services.GetRequiredService<ISecretProtector>();
        Assert.Equal("user-access-2", protector.Unprotect(settings.TwitchUserTokenEncrypted));
        Assert.Equal("user-refresh-2", protector.Unprotect(settings.TwitchRefreshTokenEncrypted));
    }

    [Fact]
    public async Task ARefreshTwitchAnswers401To_ClearsTheTokens_AndAsksToSignInAgain()
    {
        var (host, twitch, cookie) = await SignedInAsync();
        await using var running = host;
        twitch.RefreshStatus = HttpStatusCode.Unauthorized;
        host.Clock.Advance(TimeSpan.FromHours(4));

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct), Ct);

        Assert.Equal("Sign in to Twitch again.", view.GetProperty("signInProblem").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("signedInAs").ValueKind);

        var settings = await SettingsAsync();
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
    }

    [Fact]
    public async Task ARefreshThatIsLimited_IsNotSentAgain()
    {
        var (host, twitch, cookie) = await SignedInAsync();
        await using var running = host;
        twitch.RefreshStatus = HttpStatusCode.TooManyRequests;
        twitch.RefreshResetAt = host.Clock.UtcNow.AddHours(5).ToUnixTimeSeconds();
        host.Clock.Advance(TimeSpan.FromHours(4));

        await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct);
        await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct);

        Assert.Equal(1, twitch.RefreshRequests);
        Assert.Equal(1, twitch.LimitedRequests);
        Assert.NotNull((await SettingsAsync()).TwitchStoppedUntil);

        // The sign-in is kept: a limit is not a refusal.
        Assert.NotNull((await SettingsAsync()).TwitchUserTokenEncrypted);
    }

    [Fact]
    public async Task Check_ReadsTheScheduleWithTheOwnersToken_AndAMissingScheduleIsFine()
    {
        var (host, twitch, cookie) = await SignedInAsync();
        await using var running = host;
        twitch.ScheduleStatus = HttpStatusCode.NotFound;
        twitch.Requests.Clear();

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct), Ct);

        Assert.Equal(JsonValueKind.Null, view.GetProperty("signInProblem").ValueKind);
        var schedule = Assert.Single(twitch.Requests, r => r.Uri.AbsolutePath == "/helix/schedule");
        Assert.Equal("Bearer user-access-1", schedule.Authorization);
    }

    [Fact]
    public async Task ASignedInTokenTwitchRefuses_SaysToSignInAgain()
    {
        var (host, twitch, cookie) = await SignedInAsync();
        await using var running = host;
        twitch.AcceptedUserToken = "some-other-token";

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct), Ct);

        Assert.Equal("Sign in to Twitch again.", view.GetProperty("signInProblem").GetString());
    }

    [Fact]
    public async Task SignOut_ForgetsTheTokens_ButKeepsTheApp()
    {
        var (host, _, cookie) = await SignedInAsync();
        await using var running = host;

        var view = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Delete, Path + "/sign-in", null, cookie, Ct), Ct);

        Assert.Equal(JsonValueKind.Null, view.GetProperty("signedInAs").ValueKind);
        Assert.Equal(FakeTwitch.ClientId, view.GetProperty("clientId").GetString());

        var settings = await SettingsAsync();
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
        Assert.NotNull(settings.TwitchClientSecretEncrypted);
    }

    [Fact]
    public async Task ChangingTheChannel_SignsTheOwnerOut()
    {
        var (host, _, cookie) = await SignedInAsync();
        await using var running = host;

        await host.SendJsonAsync(HttpMethod.Put, Path, new { channel = "someoneelse" }, cookie, Ct);

        var settings = await SettingsAsync();
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchSignedInLogin);
        Assert.Null(settings.TwitchChannelKind);
    }
}
