using System.Net;
using System.Text;
using Modbot.Companion.Ingest;
using Modbot.Companion.Overlay;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Overlay;

/// <summary>
/// The Find box's five: people seen tonight first, then the rest, each by how well the name matches;
/// and the read that asks the server for the rest.
/// </summary>
public class FindMatchesTests
{
    private sealed class Records(string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static readonly ServerPairing Pairing = new("cats", new Uri("https://cats.example"), "token", "grp_cats");

    private static FoundPerson P(string id, string? name) => new(id, name);

    [Fact]
    public void PeopleSeenTonightComeBeforeTheRest_EvenWhenTheRestMatchBetter()
    {
        var result = FindMatches.Combine(
            "fox",
            seenTonight: [P("usr_seen", "Nightfox")],
            fromServer: [P("usr_far", "Fox"), P("usr_seen", "Nightfox")]);

        Assert.Equal(["usr_seen", "usr_far"], result.Select(p => p.SubjectId));
    }

    [Fact]
    public void WithinAGroup_WholeNameThenStartOfNameThenStartOfAWordThenAnywhere()
    {
        var result = FindMatches.Combine(
            "fox",
            seenTonight: [],
            fromServer: [P("usr_in", "Nightfox"), P("usr_word", "Little Fox"), P("usr_start", "Foxglove"), P("usr_whole", "FOX")]);

        Assert.Equal(["usr_whole", "usr_start", "usr_word", "usr_in"], result.Select(p => p.SubjectId));
    }

    [Fact]
    public void ASeenTonightPersonWhoseNameDoesNotHoldTheTextIsLeftOut_ButTheServersAnswerIsKept()
    {
        var result = FindMatches.Combine(
            "fox",
            seenTonight: [P("usr_rin", "Rin")],
            fromServer: [P("usr_id", "Someone")]);

        Assert.Equal(["usr_id"], result.Select(p => p.SubjectId));
    }

    [Fact]
    public void NobodyIsListedTwice_AndOnlyFiveAreTaken()
    {
        var people = Enumerable.Range(1, 8).Select(i => P($"usr_{i}", $"Fox {i}")).ToList();

        var result = FindMatches.Combine("fox", people, people);

        Assert.Equal(5, result.Count);
        Assert.Equal(5, result.Select(p => p.SubjectId).Distinct().Count());
    }

    [Fact]
    public void NothingTyped_FindsNobody()
        => Assert.Empty(FindMatches.Combine("  ", [P("usr_a", "Rin")], [P("usr_b", "Rin")]));

    [Fact]
    public async Task TheServerIsAskedForTheTextEscaped_AndItsPeopleComeBack()
    {
        var records = new Records("""{"people":[{"subjectId":"usr_a","displayName":"Little Fox"}]}""");
        using var http = new HttpClient(records);
        var reads = new HttpOverlayReadClient(http, new FakeClock());

        var read = await reads.FindPeopleAsync(Pairing, "little fox&", 5, TestContext.Current.CancellationToken);

        Assert.Equal(ReadOutcome.Fetched, read.Outcome);
        Assert.Equal("usr_a", read.Value!.People[0].SubjectId);
        Assert.Equal("/api/v1/companion/find", records.Asked!.AbsolutePath);
        Assert.Equal("?q=little%20fox%26&limit=5", records.Asked.Query);
    }
}
