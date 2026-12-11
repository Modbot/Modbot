using System.Net;
using Modbot.Api.Auth;
using Modbot.Api.Features.OutsideAccess;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.OutsideAccess;

/// <summary>
/// A visitor who asks too often is refused with a 429 and a <c>Retry-After</c>, before sign-in. The
/// host here is started with the limits on (<c>outsideLimits: true</c>); every other test host has
/// them off, so a test that makes many requests from one address is never refused. The fake clock
/// moves time, so none of this waits. The test server has no remote address, so every request
/// comes from the one unknown visitor.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class OutsideLimitsTests
{
    private readonly PostgresFixture _db;

    public OutsideLimitsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Version_IsAnsweredUpToTheLimit_ThenRefusedWithRetryAfter_ThenAnsweredAgainAMinuteLater()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, "/api/version", 120);

        using var refused = await host.Client.GetAsync("/api/version", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(1), refused.Headers.RetryAfter?.Delta);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        Assert.Equal("too-many-requests", (await ApiTestHost.BodyOf(refused, Ct)).GetProperty("code").GetString());

        host.Clock.Advance(TimeSpan.FromMinutes(1));

        using var again = await host.Client.GetAsync("/api/version", Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task ARefusalSaysHowLongIsLeft_NotTheWholeWindow()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, "/api/version", 120);
        host.Clock.Advance(TimeSpan.FromSeconds(20));

        using var refused = await host.Client.GetAsync("/api/version", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(40), refused.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task EachGroupCountsApart_SoARefusedVersionDoesNotRefuseTheRest()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, "/api/version", 120);

        using var version = await host.Client.GetAsync("/api/version", Ct);
        using var login = await host.Client.GetAsync("/api/auth/forgot-password", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, version.StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, login.StatusCode);
    }

    [Fact]
    public async Task TheCompanion_IsRefusedInItsOwnErrorShape()
    {
        await using var host = await ApiTestHost.StartAsync(_db, companion: true, outsideLimits: true);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, "/api/v1/companion/time", 600);

        using var refused = await host.Client.GetAsync("/api/v1/companion/time", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Equal("too_many_requests", (await ApiTestHost.BodyOf(refused, Ct)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task TwentyBadDeviceTokens_AreAnswered401_ThenTheVisitorIsTurnedAwayWith429AndAWait()
    {
        await using var host = await ApiTestHost.StartAsync(_db, companion: true, outsideLimits: true);
        const string path = "/api/v1/companion/standing";

        for (var i = 1; i <= 20; i++)
        {
            using var bad = await Send(host, HttpMethod.Get, path, "not-a-device-token");
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        using var turnedAway = await Send(host, HttpMethod.Get, path, "not-a-device-token");

        Assert.Equal(HttpStatusCode.TooManyRequests, turnedAway.StatusCode);
        Assert.NotNull(turnedAway.Headers.RetryAfter);
        Assert.Equal("too_many_requests", (await ApiTestHost.BodyOf(turnedAway, Ct)).GetProperty("code").GetString());

        // The wait is a window, not a lockout: a minute later the visitor is looked at again.
        host.Clock.Advance(TimeSpan.FromMinutes(1));

        using var again = await Send(host, HttpMethod.Get, path, "not-a-device-token");
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }

    [Fact]
    public async Task KofiPosts_AreLimitedOnlyByTheTotalOf300AMinute()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);
        var path = OutsideAccessList.Groups.Single(group => group.Key == "kofi-webhook").Routes.Single().Pattern;

        // The switch is off, so each of these is answered 404 by the route itself, before any secret
        // is checked. Nothing is counted as a wrong try, so only the total can refuse.
        await AssertNoneRefusedAsync(host, HttpMethod.Post, path, 300);

        using var refused = await Send(host, HttpMethod.Post, path);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
    }

    [Fact]
    public async Task TheProxyWithNoKey_IsLimitedTo20AMinute()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);
        const string path = "/api/proxy/vrchat/users/me";

        await AssertNoneRefusedAsync(host, HttpMethod.Get, path, 20);

        using var refused = await Send(host, HttpMethod.Get, path);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
    }

    [Fact]
    public async Task TheProxyWithAKey_IsLimitedTo120AMinute_NotTo20()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);
        const string path = "/api/proxy/vrchat/users/me";
        var key = ApiKeySecrets.Prefix + new string('a', 40);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, path, 120, key);

        using var refused = await Send(host, HttpMethod.Get, path, key);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    [Fact]
    public async Task MakingUpANewKeyEachTime_DoesNotGetPastTheLimit()
    {
        await using var host = await ApiTestHost.StartAsync(_db, outsideLimits: true);
        const string path = "/api/proxy/vrchat/users/me";

        // Each key is new, so no key's own count gets near 120; the visitor's count is the one that stops it.
        for (var i = 0; i < 120; i++)
        {
            using var response = await Send(host, HttpMethod.Get, path, ApiKeySecrets.Prefix + new string('a', 30) + i.ToString("D10"));
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
        }

        using var refused = await Send(host, HttpMethod.Get, path, ApiKeySecrets.Prefix + new string('b', 40));

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    [Fact]
    public async Task WithTheLimitsOff_NothingIsRefused()
    {
        await using var host = await ApiTestHost.StartAsync(_db);

        await AssertNoneRefusedAsync(host, HttpMethod.Get, "/api/version", 150);
    }

    private static async Task AssertNoneRefusedAsync(ApiTestHost host, HttpMethod method, string path, int times, string? key = null)
    {
        for (var i = 1; i <= times; i++)
        {
            using var response = await Send(host, method, path, key);
            Assert.True(response.StatusCode != HttpStatusCode.TooManyRequests, $"Request {i} of {times} to {path} was refused.");
        }
    }

    private static Task<HttpResponseMessage> Send(ApiTestHost host, HttpMethod method, string path, string? key = null)
    {
        var request = new HttpRequestMessage(method, path);

        if (method == HttpMethod.Post)
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        if (key is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);

        return host.Client.SendAsync(request, Ct);
    }
}
