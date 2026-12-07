using System.Net;
using Modbot.Companion.Ingest;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>Check my setup's one call to a paired site: what is sent, and what each answer means.</summary>
public class SetupSiteProbeTests
{
    private sealed class Site(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.Method} {request.RequestUri} {request.Headers.Authorization}");
            return Task.FromResult(answer());
        }
    }

    private static readonly ServerPairing Pairing =
        new("cats", new Uri("https://modbot.example/"), "token", "grp_cats");

    [Theory]
    [InlineData(HttpStatusCode.OK, SetupSiteAnswer.Reached)]
    [InlineData(HttpStatusCode.Unauthorized, SetupSiteAnswer.SignedOut)]
    [InlineData(HttpStatusCode.Forbidden, SetupSiteAnswer.SignedOut)]
    [InlineData(HttpStatusCode.Conflict, SetupSiteAnswer.TooOld)]
    [InlineData(HttpStatusCode.InternalServerError, SetupSiteAnswer.SiteError)]
    public async Task TheStatusDecidesTheAnswer(HttpStatusCode status, SetupSiteAnswer expected)
    {
        var site = new Site(() => new HttpResponseMessage(status));
        using var http = new HttpClient(site);

        var answer = await SetupSiteProbe.AskAsync(http, Pairing, TestContext.Current.CancellationToken);

        Assert.Equal(expected, answer);
        Assert.Equal("GET https://modbot.example/api/v1/companion/rules Bearer token", Assert.Single(site.Asked));
    }

    [Fact]
    public async Task ASiteThatCannotBeReachedIsNoNetwork()
    {
        using var http = new HttpClient(new Site(() => throw new HttpRequestException("no route")));

        var answer = await SetupSiteProbe.AskAsync(http, Pairing, TestContext.Current.CancellationToken);

        Assert.Equal(SetupSiteAnswer.NoNetwork, answer);
    }
}
