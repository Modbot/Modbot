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

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status));
    }
}
