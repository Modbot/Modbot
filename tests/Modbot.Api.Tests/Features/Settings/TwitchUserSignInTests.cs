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
/// The channel owner's sign-in to Twitch (Twitch schedule design, 4.2) against a scripted Twitch:
/// offered only after a Check that passed and with an address Twitch can send the browser back to, the
/// narrow scope, a callback that finishes only for the same person, the same state and the channel's
/// owner, a refresh token that is spent and replaced, and a sign-in that ends cleanly when Twitch
/// refuses the refresh.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class TwitchUserSignInTests(PostgresFixture db)
{
    private const string Path = "/api/settings/twitch";
    private const string Public = "https://modbot.example.com";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(ApiTestHost Host, FakeTwitch Twitch, string Cookie)> StartAsync(string? publicAddress = Public, bool checkedFirst = true)
    {
        await ApiTestHost.ResetDeploymentAsync(db, Ct);

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.PublicAddress = publicAddress;
            await context.SaveChangesAsync(Ct);
        }

        var twitch = new FakeTwitch();
        var host = await ApiTestHost.StartAsync(db, configure: services =>
            services.AddHttpClient(TwitchClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => twitch));

        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        await OkAsync(await host.SendJsonAsync(
            HttpMethod.Put, Path, new { clientId = FakeTwitch.ClientId, clientSecret = FakeTwitch.ClientSecret, channel = FakeTwitch.Login }, cookie, Ct));

        if (checkedFirst)
            await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));

        return (host, twitch, cookie);
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ApiTestHost.BodyOf(response, Ct);
    }

    private static async Task<Uri> StartSignInAsync(ApiTestHost host, string cookie)
    {
        var started = await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, cookie, Ct));
        return new Uri(started.GetProperty("url").GetString()!);
    }

    private static string StateOf(Uri url) => QueryOf(url)["state"];

    private static Dictionary<string, string> QueryOf(Uri url) => url.Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    private static Task<HttpResponseMessage> CallbackAsync(ApiTestHost host, string? cookie, string state, string code = FakeTwitch.Code)
    {
        var query = $"?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}";
        return host.SendJsonAsync(HttpMethod.Get, TwitchUserSignIn.CallbackPath + query, null, cookie, Ct);
    }

    private static string Back(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static async Task<string> SignedInAsync(ApiTestHost host, string cookie)
    {
        var url = await StartSignInAsync(host, cookie);
        var back = Back(await CallbackAsync(host, cookie, StateOf(url)));
        Assert.Equal("/settings?twitch=signed-in#twitch", back);
        return back;
    }

    [Fact]
    public async Task TheViewOffersTheCallbackAddress_AndSaysNobodyIsSignedIn()
    {
        var (host, _, cookie) = await StartAsync();
        await using var running = host;

        var view = await OkAsync(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct));

        Assert.Equal(Public + TwitchUserSignIn.CallbackPath, view.GetProperty("callbackAddress").GetString());
        Assert.False(view.GetProperty("signedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("signedInLogin").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("signInProblem").ValueKind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://modbot.example.com")]
    [InlineData("https://modbot.example.com/some/path")]
    [InlineData("https://10.0.0.5")]
    public async Task WithoutAnAddressTwitchCanUse_SignInIsNotOffered_AndNothingIsSent(string? publicAddress)
    {
        var (host, twitch, cookie) = await StartAsync(publicAddress);
        await using var running = host;
        var before = twitch.Requests.Count;

        var view = await OkAsync(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("callbackAddress").ValueKind);

        var start = await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, cookie, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
        Assert.Equal(TwitchUserSignIn.NeedsPublicAddress, (await ApiTestHost.BodyOf(start, Ct)).GetProperty("error").GetString());
        Assert.Equal(before, twitch.Requests.Count);
    }

    [Fact]
    public async Task BeforeACheckThatPassed_SignInIsRefused()
    {
        var (host, _, cookie) = await StartAsync(checkedFirst: false);
        await using var running = host;

        var start = await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, cookie, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
        Assert.Equal(TwitchUserSignIn.CheckFirst, (await ApiTestHost.BodyOf(start, Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task StartingSendsNothingToTwitch_AsksForTheScheduleScopeOnly_AndKeepsTheWaitingSignInEncrypted()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        var before = twitch.Requests.Count;

        var url = await StartSignInAsync(host, cookie);
        var query = QueryOf(url);

        Assert.Equal(TwitchUserSignIn.AuthorizeAddress, url.GetLeftPart(UriPartial.Path));
        Assert.Equal(FakeTwitch.ClientId, query["client_id"]);
        Assert.Equal(Public + TwitchUserSignIn.CallbackPath, query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("channel:manage:schedule", query["scope"]);
        Assert.Equal("true", query["force_verify"]);
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.Equal(before, twitch.Requests.Count);

        await using var context = db.NewContext();
        var settings = await context.GetSettingsAsync(Ct);
        Assert.NotNull(settings.TwitchSignInPendingEncrypted);
        Assert.DoesNotContain(query["state"], settings.TwitchSignInPendingEncrypted, StringComparison.Ordinal);
        Assert.Null(settings.TwitchUserTokenEncrypted);
    }

    [Fact]
    public async Task TheCallbackStoresTheTokensEncrypted_ForTheChannelsOwner_AndTheViewSaysSo()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;

        await SignedInAsync(host, cookie);

        var trade = twitch.Requests.Last(r => r.Form.GetValueOrDefault("grant_type") == "authorization_code");
        Assert.Equal(Public + TwitchUserSignIn.CallbackPath, trade.Form["redirect_uri"]);
        Assert.Equal(FakeTwitch.Code, trade.Form["code"]);

        await using var context = db.NewContext();
        var settings = await context.GetSettingsAsync(Ct);
        var protector = host.Services.GetRequiredService<ISecretProtector>();

        Assert.Null(settings.TwitchSignInPendingEncrypted);
        Assert.Equal(twitch.CurrentUserToken, protector.Unprotect(settings.TwitchUserTokenEncrypted));
        Assert.Equal(twitch.CurrentRefreshToken, protector.Unprotect(settings.TwitchRefreshTokenEncrypted));
        Assert.DoesNotContain(twitch.CurrentUserToken!, settings.TwitchUserTokenEncrypted, StringComparison.Ordinal);
        Assert.DoesNotContain(twitch.CurrentRefreshToken!, settings.TwitchRefreshTokenEncrypted, StringComparison.Ordinal);
        Assert.Equal("channel:manage:schedule", settings.TwitchTokenScope);
        Assert.Equal(FakeTwitch.Login, settings.TwitchSignedInLogin);
        Assert.Null(settings.TwitchSignInProblem);

        var view = await OkAsync(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct));
        var text = view.GetRawText();
        Assert.True(view.GetProperty("signedIn").GetBoolean());
        Assert.Equal(FakeTwitch.Login, view.GetProperty("signedInLogin").GetString());
        Assert.DoesNotContain(twitch.CurrentUserToken!, text, StringComparison.Ordinal);
        Assert.DoesNotContain(twitch.CurrentRefreshToken!, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStateThatDoesNotMatch_GivesExpired_AndLeavesTheWaitingSignInAlone()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;

        var url = await StartSignInAsync(host, cookie);

        Assert.Equal("/settings?twitch=expired#twitch", Back(await CallbackAsync(host, cookie, "made-up")));
        Assert.Equal("/settings?twitch=expired#twitch", Back(await CallbackAsync(host, null, "made-up")));
        Assert.DoesNotContain(twitch.Requests, r => r.Form.GetValueOrDefault("grant_type") == "authorization_code");

        await using (var context = db.NewContext())
            Assert.NotNull((await context.GetSettingsAsync(Ct)).TwitchSignInPendingEncrypted);

        Assert.Equal("/settings?twitch=signed-in#twitch", Back(await CallbackAsync(host, cookie, StateOf(url))));
    }

    [Fact]
    public async Task ASignInOlderThanTenMinutes_GivesExpired_AndTradesNothing()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;

        var url = await StartSignInAsync(host, cookie);
        host.Clock.Advance(TwitchUserSignIn.PendingLifetime + TimeSpan.FromSeconds(1));

        Assert.Equal("/settings?twitch=expired#twitch", Back(await CallbackAsync(host, cookie, StateOf(url))));
        Assert.DoesNotContain(twitch.Requests, r => r.Form.GetValueOrDefault("grant_type") == "authorization_code");

        await using var context = db.NewContext();
        Assert.Null((await context.GetSettingsAsync(Ct)).TwitchUserTokenEncrypted);
    }

    [Fact]
    public async Task ACallbackFromAnotherPersonOrNobody_IsRefused_AndLeavesTheSignInForThePersonWhoStartedIt()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        var (_, other) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var state = StateOf(await StartSignInAsync(host, cookie));

        Assert.Equal("/settings?twitch=signed-out#twitch", Back(await CallbackAsync(host, other, state)));
        Assert.Equal("/settings?twitch=signed-out#twitch", Back(await CallbackAsync(host, null, state)));
        Assert.DoesNotContain(twitch.Requests, r => r.Form.GetValueOrDefault("grant_type") == "authorization_code");

        Assert.Equal("/settings?twitch=signed-in#twitch", Back(await CallbackAsync(host, cookie, state)));
    }

    [Fact]
    public async Task TheSameStateUsedASecondTime_IsRefused_AndTheCodeIsNotTradedAgain()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;

        var state = StateOf(await StartSignInAsync(host, cookie));

        Assert.Equal("/settings?twitch=signed-in#twitch", Back(await CallbackAsync(host, cookie, state)));
        Assert.NotEqual("/settings?twitch=signed-in#twitch", Back(await CallbackAsync(host, cookie, state)));
        Assert.Equal(1, twitch.UserTokensMade);
    }

    [Fact]
    public async Task ASignInByAnotherTwitchUser_GivesWrongUser_AndStoresNoToken()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        twitch.UserId = "99999";
        twitch.UserLogin = "someoneelse";

        var state = StateOf(await StartSignInAsync(host, cookie));

        Assert.Equal("/settings?twitch=wrong-user#twitch", Back(await CallbackAsync(host, cookie, state)));

        await using var context = db.NewContext();
        var settings = await context.GetSettingsAsync(Ct);
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
        Assert.Null(settings.TwitchSignedInLogin);
        Assert.Null(settings.TwitchSignInPendingEncrypted);
    }

    [Fact]
    public async Task ASignInWithoutTheScheduleScope_IsRefused_AndStoresNoToken()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        twitch.UserScopes = [];

        var state = StateOf(await StartSignInAsync(host, cookie));

        Assert.Equal("/settings?twitch=refused#twitch", Back(await CallbackAsync(host, cookie, state)));

        await using var context = db.NewContext();
        Assert.Null((await context.GetSettingsAsync(Ct)).TwitchUserTokenEncrypted);
    }

    [Fact]
    public async Task ANoFromTheOwnerOnTwitchsPage_GivesCancelled()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;

        var state = StateOf(await StartSignInAsync(host, cookie));
        var response = await host.SendJsonAsync(
            HttpMethod.Get,
            TwitchUserSignIn.CallbackPath + "?error=access_denied&state=" + Uri.EscapeDataString(state),
            null, cookie, Ct);

        Assert.Equal("/settings?twitch=cancelled#twitch", Back(response));
        Assert.DoesNotContain(twitch.Requests, r => r.Form.GetValueOrDefault("grant_type") == "authorization_code");
    }

    [Fact]
    public async Task ARefreshNearTheEnd_SpendsTheRefreshToken_AndStoresTheNewOneBeforeTheNewAccessToken()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        var userSignIn = host.Services.GetRequiredService<TwitchUserSignIn>();
        var protector = host.Services.GetRequiredService<ISecretProtector>();
        var first = twitch.CurrentUserToken;
        var spent = twitch.CurrentRefreshToken;

        // Far from its end: the stored token is used as it is, and Twitch hears nothing.
        await using (var context = db.NewContext())
        {
            var fresh = await userSignIn.AccessTokenAsync(context, null, Ct);
            Assert.Equal(first, fresh.Value);
        }

        Assert.Equal(1, twitch.UserTokensMade);

        host.Clock.Advance(TimeSpan.FromSeconds(twitch.UserTokenLasts) - TwitchUserSignIn.RefreshBefore + TimeSpan.FromSeconds(1));

        await using (var context = db.NewContext())
        {
            var renewed = await userSignIn.AccessTokenAsync(context, null, Ct);

            Assert.Equal(twitch.CurrentUserToken, renewed.Value);
            Assert.NotEqual(first, renewed.Value);
        }

        Assert.Equal(2, twitch.UserTokensMade);
        Assert.NotEqual(spent, twitch.CurrentRefreshToken);

        await using var check = db.NewContext();
        var settings = await check.GetSettingsAsync(Ct);
        Assert.Equal(twitch.CurrentRefreshToken, protector.Unprotect(settings.TwitchRefreshTokenEncrypted));
        Assert.Equal(twitch.CurrentUserToken, protector.Unprotect(settings.TwitchUserTokenEncrypted));
        Assert.True(settings.TwitchTokenExpiresAt > host.Clock.UtcNow + TwitchUserSignIn.RefreshBefore);
        Assert.Null(settings.TwitchSignInProblem);

        // Used once more: no second refresh, so the new refresh token is not spent twice.
        await using (var context = db.NewContext())
            Assert.Equal(twitch.CurrentUserToken, (await userSignIn.AccessTokenAsync(context, null, Ct)).Value);

        Assert.Equal(2, twitch.UserTokensMade);
    }

    [Fact]
    public async Task ATokenTwitchAnswered401To_IsRenewedEvenFarFromItsEnd()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        var userSignIn = host.Services.GetRequiredService<TwitchUserSignIn>();
        var refused = twitch.CurrentUserToken;

        await using var context = db.NewContext();
        var renewed = await userSignIn.AccessTokenAsync(context, refused, Ct);

        Assert.NotEqual(refused, renewed.Value);
        Assert.Equal(twitch.CurrentUserToken, renewed.Value);
    }

    [Fact]
    public async Task ARefreshTwitchRefuses401To_ClearsTheTokens_AndKeepsTheSignInProblemApartFromTheAppProblem()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        twitch.RefuseRefresh = true;
        host.Clock.Advance(TimeSpan.FromSeconds(twitch.UserTokenLasts));

        var userSignIn = host.Services.GetRequiredService<TwitchUserSignIn>();

        await using (var context = db.NewContext())
        {
            var result = await userSignIn.AccessTokenAsync(context, null, Ct);

            Assert.Null(result.Value);
            Assert.Equal(TwitchProblem.SignInNeeded, result.Failure!.Problem);
        }

        await using var check = db.NewContext();
        var settings = await check.GetSettingsAsync(Ct);
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
        Assert.Null(settings.TwitchTokenExpiresAt);
        Assert.Null(settings.TwitchTokenScope);
        Assert.Null(settings.TwitchSignedInLogin);
        Assert.Equal("Sign in to Twitch again.", settings.TwitchSignInProblem);
        Assert.Null(settings.TwitchProblem);

        var view = await OkAsync(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct));
        Assert.False(view.GetProperty("signedIn").GetBoolean());
        Assert.Equal("Sign in to Twitch again.", view.GetProperty("signInProblem").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("check").GetProperty("problem").ValueKind);
    }

    [Fact]
    public async Task CheckAfterARefusedRefresh_KeepsTheAppPassing_AndSaysSignInAgain()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        twitch.RefuseRefresh = true;
        host.Clock.Advance(TimeSpan.FromSeconds(twitch.UserTokenLasts));

        var body = await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));

        Assert.Equal(JsonValueKind.Null, body.GetProperty("check").GetProperty("problem").ValueKind);
        Assert.Equal("Sign in to Twitch again.", body.GetProperty("signInProblem").GetString());
        Assert.False(body.GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task CheckProvesTheSignInWithValidate_AndAClearedProblemStaysCleared()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        var body = await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));

        Assert.True(body.GetProperty("signedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("signInProblem").ValueKind);

        // Validate, not Get Schedule: that answers 404 for a channel with no schedule yet.
        Assert.Contains(twitch.Requests, r => r.Uri.Host == "id.twitch.tv" && r.Uri.AbsolutePath == "/oauth2/validate");
        Assert.DoesNotContain(twitch.Requests, r => r.Uri.AbsolutePath.Contains("/schedule", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CheckWithATokenTwitchRevoked_SaysSignInAgain_AndSignsOutLeavingTheAppPassing()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        twitch.UserTokenRevoked = true;
        twitch.RefuseRefresh = true;

        var body = await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));

        Assert.Equal("Sign in to Twitch again.", body.GetProperty("signInProblem").GetString());
        Assert.False(body.GetProperty("signedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("check").GetProperty("problem").ValueKind);
    }

    [Theory]
    [InlineData("affiliate", "affiliate")]
    [InlineData("partner", "partner")]
    [InlineData("", "none")]
    public async Task CheckReadsTheChannelKind(string broadcasterType, string expected)
    {
        var (host, twitch, cookie) = await StartAsync(checkedFirst: false);
        await using var running = host;
        twitch.ChannelKind = broadcasterType;

        var body = await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));

        Assert.Equal(expected, body.GetProperty("channelKind").GetString());

        await using var context = db.NewContext();
        Assert.Equal(expected, (await context.GetSettingsAsync(Ct)).TwitchChannelKind);
    }

    [Fact]
    public async Task SignOutForgetsTheTokensAndTheLogin_AndKeepsTheAppAndTheChannel()
    {
        var (host, _, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        var body = await OkAsync(await host.SendJsonAsync(HttpMethod.Delete, Path + "/sign-in", null, cookie, Ct));

        Assert.False(body.GetProperty("signedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("signedInLogin").ValueKind);
        Assert.Equal(FakeTwitch.ClientId, body.GetProperty("clientId").GetString());
        Assert.True(body.GetProperty("secretStored").GetBoolean());

        await using var context = db.NewContext();
        var settings = await context.GetSettingsAsync(Ct);
        Assert.Null(settings.TwitchUserTokenEncrypted);
        Assert.Null(settings.TwitchRefreshTokenEncrypted);
        Assert.Null(settings.TwitchTokenExpiresAt);
        Assert.Null(settings.TwitchTokenScope);
        Assert.Null(settings.TwitchSignedInLogin);
        Assert.Null(settings.TwitchSignInPendingEncrypted);
        Assert.NotNull(settings.TwitchClientSecretEncrypted);
        Assert.Equal(FakeTwitch.Login, settings.TwitchChannelLogin);
    }

    [Fact]
    public async Task ChangingTheChannelOrForgettingTheApp_SignsOutToo()
    {
        var (host, _, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);

        await OkAsync(await host.SendJsonAsync(HttpMethod.Put, Path, new { channel = "someoneelse" }, cookie, Ct));

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            Assert.Null(settings.TwitchUserTokenEncrypted);
            Assert.Null(settings.TwitchSignedInLogin);
        }

        await OkAsync(await host.SendJsonAsync(HttpMethod.Put, Path, new { channel = FakeTwitch.Login }, cookie, Ct));
        await OkAsync(await host.SendJsonAsync(HttpMethod.Post, Path + "/check", null, cookie, Ct));
        await SignedInAsync(host, cookie);

        await OkAsync(await host.SendJsonAsync(HttpMethod.Delete, Path, null, cookie, Ct));

        await using var after = db.NewContext();
        var forgotten = await after.GetSettingsAsync(Ct);
        Assert.Null(forgotten.TwitchUserTokenEncrypted);
        Assert.Null(forgotten.TwitchRefreshTokenEncrypted);
    }

    [Fact]
    public async Task SigningInAndOut_AreAudited_WithoutAnyToken()
    {
        var (host, twitch, cookie) = await StartAsync();
        await using var running = host;
        await SignedInAsync(host, cookie);
        await OkAsync(await host.SendJsonAsync(HttpMethod.Delete, Path + "/sign-in", null, cookie, Ct));

        var facts = await host.FactsAsync(FactType.SettingsChanged, "settings", Ct);
        var signIns = facts.Select(ApiTestHost.DataOf)
            .Where(d => d.GetProperty("setting").GetString() == "twitch" && d.GetProperty("changed").TryGetProperty("twitchSignIn", out _))
            .ToList();

        Assert.Equal(2, signIns.Count);
        Assert.All(signIns, d =>
        {
            Assert.True(d.GetProperty("changed").GetProperty("twitchSignIn").GetProperty("secret").GetBoolean());
            Assert.DoesNotContain(twitch.CurrentUserToken!, d.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(twitch.CurrentRefreshToken!, d.GetRawText(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task StartingIsRefusedWithoutThePermission()
    {
        var (host, _, _) = await StartAsync();
        await using var running = host;
        var (_, plain) = await host.SignedInAsync(ModbotPermissions.None, Ct);

        var start = await host.SendJsonAsync(HttpMethod.Post, Path + "/sign-in", null, plain, Ct);
        var signOut = await host.SendJsonAsync(HttpMethod.Delete, Path + "/sign-in", null, plain, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, signOut.StatusCode);
    }
}
