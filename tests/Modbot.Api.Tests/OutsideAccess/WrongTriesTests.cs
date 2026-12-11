using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Api.Features.Supporters;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.OutsideAccess;

/// <summary>
/// Wrong tries (a bad secret, a bad device token) use up a visitor's own limit and nobody else's.
/// Right ones are never counted. A fake clock moves time; no database.
/// </summary>
public class WrongTriesTests
{
    private static (IServiceProvider Services, FakeClock Clock) Start()
    {
        var clock = new FakeClock();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new RequestLimit(clock))
            .BuildServiceProvider();

        return (services, clock);
    }

    private static DefaultHttpContext Post(IServiceProvider services, string path, string? address = null)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask, RoutePatternFactory.Parse(path.Replace("/api/v1/", "/api/v{apiVersion:int}/", StringComparison.Ordinal)), 0, EndpointMetadataCollection.Empty, path));

        if (address is not null)
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);

        return context;
    }

    [Fact]
    public void KofiWrongSecrets_AreAnsweredUpToTen_ThenTheNextIsRefusedWithAWait()
    {
        var (services, _) = Start();

        for (var i = 1; i <= 10; i++)
            Assert.True(WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1")).Allowed, $"wrong try {i}");

        var eleventh = WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1"));

        Assert.False(eleventh.Allowed);
        Assert.Equal(TimeSpan.FromMinutes(1), eleventh.RetryAfter);
    }

    [Fact]
    public void AnotherVisitorsWrongSecrets_DoNotCountAgainstMe()
    {
        var (services, _) = Start();

        for (var i = 0; i < 12; i++)
            WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1"));

        Assert.True(WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.2")).Allowed);
    }

    [Fact]
    public void KofiAndPatreon_CountApart()
    {
        var (services, _) = Start();

        for (var i = 0; i < 12; i++)
            WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1"));

        Assert.True(WrongTries.Record(Post(services, PatreonWebhookEndpoint.Path, "10.0.0.1")).Allowed);
    }

    [Fact]
    public void AfterTheWindow_TheVisitorCountsAgain()
    {
        var (services, clock) = Start();

        for (var i = 0; i < 12; i++)
            WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1"));

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1")).Allowed);
    }

    [Fact]
    public void AskingBeforeATry_CountsNothing()
    {
        var (services, _) = Start();

        // The companion asks before it looks the token up. A good token is never counted, so asking
        // a thousand times leaves the visitor where it was.
        for (var i = 0; i < 1_000; i++)
            Assert.True(WrongTries.Refused(Post(services, "/api/v1/companion/standing", "10.0.0.1")).Allowed);

        for (var i = 0; i < 20; i++)
            Assert.True(WrongTries.Record(Post(services, "/api/v1/companion/standing", "10.0.0.1")).Allowed);
    }

    [Fact]
    public void ACompanionWithTwentyBadTokens_IsTurnedAwayBeforeTheTwentyFirstIsLookedAt()
    {
        var (services, clock) = Start();
        const string path = "/api/v1/companion/standing";

        for (var i = 0; i < 20; i++)
            WrongTries.Record(Post(services, path, "10.0.0.1"));

        var turnedAway = WrongTries.Refused(Post(services, path, "10.0.0.1"));

        Assert.False(turnedAway.Allowed);
        Assert.True(turnedAway.RetryAfter > TimeSpan.Zero);
        Assert.True(WrongTries.Refused(Post(services, path, "10.0.0.2")).Allowed);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(WrongTries.Refused(Post(services, path, "10.0.0.1")).Allowed);
    }

    [Fact]
    public void AGroupWithNoWrongTriesLimit_NeverRefuses()
    {
        var (services, _) = Start();

        for (var i = 0; i < 100; i++)
            Assert.True(WrongTries.Record(Post(services, "/api/version", "10.0.0.1")).Allowed);
    }

    [Fact]
    public void ARefusedWrongTry_IsCountedInTheGroupsRefusals()
    {
        var (services, _) = Start();

        for (var i = 0; i < 12; i++)
            WrongTries.Record(Post(services, KofiWebhookEndpoint.Path, "10.0.0.1"));

        Assert.Equal(2, services.GetRequiredService<RequestLimit>().RefusedInLastHour("kofi-webhook"));
    }
}
