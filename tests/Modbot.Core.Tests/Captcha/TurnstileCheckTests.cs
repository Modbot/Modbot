using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Core.Captcha;

namespace Modbot.Core.Tests.Captcha;

/// <summary>
/// How Cloudflare Turnstile's answers are read (join gate captcha step). A fake handler stands in
/// for Cloudflare; no request leaves the machine.
/// </summary>
public class TurnstileCheckTests
{
    private const string Secret = "1x0000000000000000000000000000000AA";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APassIsReadAndOnlyTheSecretAndTheTokenAreSent()
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"error-codes":[]}""");

        var result = await Check(cloudflare).CheckAsync(Secret, "the-token", Ct);

        Assert.Equal(CaptchaResult.Passed, result);
        Assert.Equal(TurnstileCheck.Address, cloudflare.Address);
        Assert.Equal("secret=" + Secret + "&response=the-token", cloudflare.Sent);
        Assert.Equal("application/x-www-form-urlencoded", cloudflare.ContentType);
    }

    [Theory]
    [InlineData("""{"success":false,"error-codes":["invalid-input-response"]}""")]
    [InlineData("""{"success":false,"error-codes":["missing-input-response"]}""")]
    [InlineData("""{"success":false,"error-codes":["timeout-or-duplicate"]}""")]
    public async Task ARefusedTokenIsABadToken(string body)
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, body);

        Assert.Equal(CaptchaResult.BadToken, await Check(cloudflare).CheckAsync(Secret, "the-token", Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":["bad-request"]}""")]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":["internal-error"]}""")]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":[]}""")]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":["something-new"]}""")]
    [InlineData(HttpStatusCode.OK, """{}""")]
    [InlineData(HttpStatusCode.OK, "<html></html>")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"success":true}""")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    public async Task AnAnswerThatSaysNothingAboutTheTokenIsAFailedCheck(HttpStatusCode status, string body)
    {
        var cloudflare = new FakeCloudflare(status, body);

        Assert.Equal(CaptchaResult.CheckFailed, await Check(cloudflare).CheckAsync(Secret, "the-token", Ct));

        // One request and no second try, a 429 included.
        Assert.Equal(1, cloudflare.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":["missing-input-secret"]}""")]
    [InlineData(HttpStatusCode.OK, """{"success":false,"error-codes":["invalid-input-secret","invalid-input-response"]}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"success":false,"error-codes":["invalid-input-secret"]}""")]
    public async Task ARefusedSecretKeyIsSaidApart(HttpStatusCode status, string body)
    {
        var cloudflare = new FakeCloudflare(status, body);

        Assert.Equal(CaptchaResult.KeysRefused, await Check(cloudflare).CheckAsync(Secret, "the-token", Ct));
        Assert.Equal(1, cloudflare.Requests);
    }

    [Fact]
    public async Task NoAnswerAndATimeOutAreAFailedCheck()
    {
        var gone = new FakeCloudflare(new HttpRequestException("no route"));
        var slow = new FakeCloudflare(new TaskCanceledException("too slow"));

        Assert.Equal(CaptchaResult.CheckFailed, await Check(gone).CheckAsync(Secret, "the-token", Ct));
        Assert.Equal(CaptchaResult.CheckFailed, await Check(slow).CheckAsync(Secret, "the-token", Ct));
    }

    [Fact]
    public async Task NothingIsSentForATokenCloudflareCannotHaveHandedOutOrWithoutASecret()
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, """{"success":true}""");
        var check = Check(cloudflare);

        Assert.Equal(CaptchaResult.BadToken, await check.CheckAsync(Secret, "", Ct));
        Assert.Equal(
            CaptchaResult.BadToken,
            await check.CheckAsync(Secret, new string('a', TurnstileCheck.MaxTokenLength + 1), Ct));
        Assert.Equal(CaptchaResult.KeysRefused, await check.CheckAsync("", "the-token", Ct));
        Assert.Equal(0, cloudflare.Requests);
    }

    private static TurnstileCheck Check(FakeCloudflare cloudflare)
        => new(new OneClient(cloudflare), NullLogger<TurnstileCheck>.Instance);

    private sealed class FakeCloudflare : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body = "";
        private readonly Exception? _error;

        public FakeCloudflare(HttpStatusCode status, string body) => (_status, _body) = (status, body);

        public FakeCloudflare(Exception error) => _error = error;

        public int Requests { get; private set; }

        public string? Address { get; private set; }

        public string? Sent { get; private set; }

        public string? ContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Address = request.RequestUri?.ToString();
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            ContentType = request.Content?.Headers.ContentType?.MediaType;

            if (_error is not null)
                throw _error;

            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class OneClient(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
