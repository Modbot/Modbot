using System.Net;
using System.Text;
using Modbot.Companion.Ingest;
using Modbot.Companion.Overlay;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Overlay;

/// <summary>
/// The overlay's read of the group's rules: the server's list becomes the rows of the Rules tab, and a
/// refused token is told apart from a server that did not answer.
/// </summary>
public class RulesReadTests
{
    private sealed class AnswersWith(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static readonly ServerPairing Pairing = new("cats", new Uri("https://cats.example"), "token", "grp_cats");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheServersRulesBecomeRuleItems()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var handler = new AnswersWith(
            HttpStatusCode.OK,
            $$"""[{"id":"{{id}}","number":1,"title":"Be kind","text":"Treat everyone with kindness.","updatedAt":"2026-12-06T10:00:00Z"}]""");
        using var http = new HttpClient(handler);
        var reads = new HttpOverlayReadClient(http, new FakeClock());

        var read = await reads.GetRulesAsync(Pairing, Ct);

        Assert.Equal(ReadOutcome.Fetched, read.Outcome);
        var rule = Assert.Single(read.Value!);
        Assert.Equal(new RuleItem(id, 1, "Be kind", "Treat everyone with kindness."), rule);
        Assert.Equal(Pairing.RulesEndpoint(), handler.Asked);
    }

    [Fact]
    public async Task ARefusedTokenIsUnauthorised()
    {
        using var http = new HttpClient(new AnswersWith(HttpStatusCode.Unauthorized, "{}"));
        var reads = new HttpOverlayReadClient(http, new FakeClock());

        var read = await reads.GetRulesAsync(Pairing, Ct);

        Assert.Equal(ReadOutcome.Unauthorised, read.Outcome);
    }
}
