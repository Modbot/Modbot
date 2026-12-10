using System.Net;
using System.Text.Json;
using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// Sending what was said in a saved clip to the group's own server: what goes on the wire, and how
/// each answer reads.
/// </summary>
public class ClipTextsTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static readonly ServerPairing Pairing = new("cats", new Uri("https://modbot.example"), "token", "grp_cats");

    private static readonly ClipReport Clip = new(
        "usr_mod", "Alex", "wrld_cat", "98874", "grp_cats",
        new DateTimeOffset(2026, 12, 8, 21, 14, 0, TimeSpan.Zero), Hash, 52_428_800);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }

    [Fact]
    public async Task OnlyTheFingerprintTheInstanceAndTheWordsAreSentWithTheDeviceToken()
    {
        var handler = new Handler(HttpStatusCode.NoContent);

        var result = await new HttpClipTextClient(new HttpClient(handler)).SendAsync(Pairing, Clip, "[0:04] he said he would ban everyone", Ct);

        Assert.Equal(ClipTextResult.Accepted, result);
        Assert.Equal("Bearer token", handler.Request!.Headers.Authorization!.ToString());
        Assert.Equal(HttpMethod.Post, handler.Request.Method);
        Assert.Equal("/api/v1/companion/clip-texts", handler.Request.RequestUri!.AbsolutePath);

        // The whole of the body: no file name, no folder, no moderator, no sound.
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(["hash", "instanceId", "text", "worldId"], body.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Hash, body.RootElement.GetProperty("hash").GetString());
        Assert.Equal("wrld_cat", body.RootElement.GetProperty("worldId").GetString());
        Assert.Equal("98874", body.RootElement.GetProperty("instanceId").GetString());
        Assert.Equal("[0:04] he said he would ban everyone", body.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task NothingIsSentWhenNothingWasSaidOrTheTextIsTooLong()
    {
        var handler = new Handler(HttpStatusCode.NoContent);
        var client = new HttpClipTextClient(new HttpClient(handler));

        Assert.Equal(ClipTextResult.NotKept, await client.SendAsync(Pairing, Clip, "  ", Ct));
        Assert.Equal(ClipTextResult.NotKept, await client.SendAsync(Pairing, Clip, new string('a', HttpClipTextClient.MostCharacters + 1), Ct));
        Assert.Null(handler.Request);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ClipTextResult.NotKept)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, ClipTextResult.NotKept)]
    [InlineData(HttpStatusCode.Unauthorized, ClipTextResult.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, ClipTextResult.Failed)]
    public async Task EachAnswerReadsAsKeptNotKeptOrFailed(HttpStatusCode status, ClipTextResult expected)
    {
        var result = await new HttpClipTextClient(new HttpClient(new Handler(status))).SendAsync(Pairing, Clip, "hello", Ct);

        Assert.Equal(expected, result);
    }
}
