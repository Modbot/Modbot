using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Modbot.Companion.Ingest;
using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.Standing;

/// <summary>Reads where this device's owner stands on a paired server's automatic roles.</summary>
public interface IStandingClient
{
    /// <summary>
    /// The owner's standing on that server, or null when it could not be read now (the server is
    /// out of reach, refused the device or answered something unreadable).
    /// </summary>
    Task<StandingReport?> GetAsync(ServerPairing pairing, CancellationToken cancellationToken);
}

/// <summary>
/// Standing's way to the paired server: one GET with the device token as a bearer header, asking
/// where the device's owner stands on the automatic roles and which roles were taken from them in
/// the last few minutes.
/// </summary>
/// <remarks>
/// <para><strong>What this sends.</strong> A GET with no body to the one paired server. Nothing about
/// this PC.</para>
/// <para><strong>Nothing that comes back is a command.</strong> The answer is words and numbers to
/// show; none of it is run, opened or followed.</para>
/// </remarks>
public sealed class HttpStandingClient : IStandingClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public HttpStandingClient(HttpClient http) => _http = http;

    public async Task<StandingReport?> GetAsync(ServerPairing pairing, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pairing.StandingEndpoint());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.DeviceToken);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            var standing = await response.Content.ReadFromJsonAsync<StandingReport>(Json, cancellationToken).ConfigureAwait(false);

            // A server built before this answers 404 above; one that answers null or with no lists is not understood.
            return standing is { Rules: not null, Taken: not null } ? standing : null;
        }
        catch (Exception e) when (IsTransient(e, cancellationToken))
        {
            return null;
        }
    }

    private static bool IsTransient(Exception e, CancellationToken cancellationToken)
        => e is HttpRequestException or JsonException or InvalidOperationException or NotSupportedException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested);
}
