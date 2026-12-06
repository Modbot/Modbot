using System.Net;
using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Shared.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// What each of the server's replies comes to. A 400 is read two ways: on an answer it is a word the
/// server does not take, as an older one does not take "not recording"; on an upload it is a failure.
/// </summary>
public sealed class HttpClipUploaderTests
{
    private static readonly ServerPairing Pairing =
        new("cats", new Uri("https://modbot.example"), "SECRET-TOKEN", "grp_cats");

    [Theory]
    [InlineData(HttpStatusCode.OK, ClipUploadResult.Accepted)]
    [InlineData(HttpStatusCode.BadRequest, ClipUploadResult.WordRefused)]
    [InlineData(HttpStatusCode.NotFound, ClipUploadResult.NotOpen)]
    [InlineData(HttpStatusCode.InternalServerError, ClipUploadResult.Failed)]
    public async Task AReplyToAnAnswer(HttpStatusCode status, ClipUploadResult expected)
    {
        using var http = new HttpClient(new Handler(status));

        var result = await new HttpClipUploader(http).AnswerAsync(
            Pairing, Guid.NewGuid(), ClipRequestWire.NotRecording, "Clips was not recording", TestContext.Current.CancellationToken);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, ClipUploadResult.Accepted)]
    [InlineData(HttpStatusCode.BadRequest, ClipUploadResult.Failed)]
    [InlineData(HttpStatusCode.NotFound, ClipUploadResult.NotOpen)]
    [InlineData(HttpStatusCode.InternalServerError, ClipUploadResult.Failed)]
    public async Task AReplyToAnUpload(HttpStatusCode status, ClipUploadResult expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"modbot-clip-upload-{Guid.NewGuid():N}.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);

        try
        {
            using var http = new HttpClient(new Handler(status));

            var result = await new HttpClipUploader(http).UploadAsync(
                Pairing, Guid.NewGuid(), path, TestContext.Current.CancellationToken);

            Assert.Equal(expected, result);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TheAnswerCarriesTheWordAndTheReason()
    {
        var handler = new Handler(HttpStatusCode.OK);
        using var http = new HttpClient(handler);

        await new HttpClipUploader(http).AnswerAsync(
            Pairing, Guid.NewGuid(), ClipRequestWire.NotRecording, "VRChat is minimised", TestContext.Current.CancellationToken);

        using var body = System.Text.Json.JsonDocument.Parse(handler.Body!);
        Assert.Equal(ClipRequestWire.NotRecording, body.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("VRChat is minimised", body.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task AFailedUploadSaysWhichHttpAnswerCame()
    {
        var detail = await FailedUploadDetail(new Handler(HttpStatusCode.InternalServerError));

        Assert.Equal("HTTP 500 Internal Server Error", detail);
    }

    [Fact]
    public async Task AFailedUploadWithNoConnectionSaysSo()
    {
        var detail = await FailedUploadDetail(new Handler(new HttpRequestException("secret detail about a host")));

        Assert.Equal("No connection", detail);
    }

    [Fact]
    public async Task AFailedUploadThatTimedOutSaysSo()
    {
        var detail = await FailedUploadDetail(new Handler(new TaskCanceledException("timed out")));

        Assert.Equal("Timed out", detail);
    }

    private static async Task<string?> FailedUploadDetail(Handler handler)
    {
        var path = Path.Combine(Path.GetTempPath(), $"modbot-clip-upload-{Guid.NewGuid():N}.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);

        try
        {
            using var http = new HttpClient(handler);
            string? detail = null;

            var result = await new HttpClipUploader(http).UploadAsync(
                Pairing, Guid.NewGuid(), path, TestContext.Current.CancellationToken, why => detail = why);

            Assert.Equal(ClipUploadResult.Failed, result);
            return detail;
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly Exception? _throws;

        public Handler(HttpStatusCode status) => _status = status;

        public Handler(Exception throws) => _throws = throws;

        /// <summary>What the last request carried, when it carried text.</summary>
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_throws is not null)
                throw _throws;

            if (request.Content is not null && request.Content.Headers.ContentType?.MediaType == "application/json")
                Body = await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(_status);
        }
    }
}
