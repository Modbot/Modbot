using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Modbot.Companion.Ingest;
using Modbot.Shared.Companion;

namespace Modbot.Companion.Health;

/// <summary>
/// Sends the companion's health report to one paired server (companion health, issue #5).
/// </summary>
/// <remarks>
/// <para><strong>What this sends.</strong> One POST of <see cref="CompanionHealthReport"/> to the one
/// paired server, with the device token as a bearer header: word states and warning and error lines
/// already reduced to fixed wording. Never log contents, names, paths or the text of an exception.</para>
/// <para>Only called while the moderator has the health switch on and this server is not paused, apart
/// from the one last note before a pause, and never in a test copy.</para>
/// </remarks>
public sealed class HttpCompanionHealthClient : ICompanionHealthClient
{
    /// <summary>A report that has not been answered by now is counted as failed.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public HttpCompanionHealthClient(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
    }

    public async Task<CompanionHealthOutcome> SendAsync(
        ServerPairing pairing, CompanionHealthReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pairing);
        ArgumentNullException.ThrowIfNull(report);

        using var request = new HttpRequestMessage(HttpMethod.Post, pairing.HealthEndpoint())
        {
            Content = JsonContent.Create(report, options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.DeviceToken);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        try
        {
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);

            return response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => CompanionHealthOutcome.Sent,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => CompanionHealthOutcome.Refused,
                HttpStatusCode.NotFound => CompanionHealthOutcome.NotSupported,
                HttpStatusCode.TooManyRequests => CompanionHealthOutcome.TooSoon,
                _ => CompanionHealthOutcome.Failed,
            };
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return CompanionHealthOutcome.Failed;
        }
    }
}
