using System.Net;
using System.Text;
using Modbot.Companion.Ingest;
using Modbot.Companion.Standing;

namespace Modbot.Companion.Tests.Standing;

/// <summary>
/// The standing read: one GET with the device token, and an answer only when the server's words
/// can be understood. Written, not run.
/// </summary>
public sealed class StandingClientTests
{
    private static readonly ServerPairing Pairing = new("cats", new Uri("https://modbot.example"), "token", "grp_cats");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpStandingClient ClientAnswering(HttpStatusCode status, string body, Action<HttpRequestMessage>? seen = null)
        => new(new HttpClient(new Handler(status, body, seen)));

    [Fact]
    public async Task AGoodAnswer_IsRead_WithTheDeviceTokenAsABearer()
    {
        HttpRequestMessage? sent = null;
        var client = ClientAnswering(
            HttpStatusCode.OK,
            """
            {"rules":[{"name":"Mods","met":false,"conditions":[{"label":"Clips ready","met":false,"reason":"Clips not ready","fix":"Press Test clip","fixKey":"test-clip","count":null,"max":null,"days":null}]}],
             "taken":[{"id":"g1","role":"Mod","reason":"Clips not ready","takenAt":"2026-12-06T12:00:00+00:00"}]}
            """,
            r => sent = r);

        var standing = await client.GetAsync(Pairing, Ct);

        Assert.NotNull(standing);
        var rule = Assert.Single(standing.Rules);
        Assert.False(rule.Met);
        Assert.Equal("test-clip", Assert.Single(rule.Conditions).FixKey);
        Assert.Equal("Mod", Assert.Single(standing.Taken).Role);
        Assert.Equal(Pairing.StandingEndpoint(), sent!.RequestUri);
        Assert.Equal("Bearer", sent.Headers.Authorization!.Scheme);
        Assert.Equal("token", sent.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task AServerThatDoesNotKnowTheEndpoint_GivesNull()
        => Assert.Null(await ClientAnswering(HttpStatusCode.NotFound, "").GetAsync(Pairing, Ct));

    [Fact]
    public async Task AnUnauthorisedDevice_GivesNull()
        => Assert.Null(await ClientAnswering(HttpStatusCode.Unauthorized, "").GetAsync(Pairing, Ct));

    [Fact]
    public async Task ABadAnswer_GivesNull()
        => Assert.Null(await ClientAnswering(HttpStatusCode.OK, "not json").GetAsync(Pairing, Ct));

    [Fact]
    public async Task AnAnswerWithNoLists_GivesNull()
        => Assert.Null(await ClientAnswering(HttpStatusCode.OK, "{}").GetAsync(Pairing, Ct));

    private sealed class Handler(HttpStatusCode status, string body, Action<HttpRequestMessage>? seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen?.Invoke(request);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
