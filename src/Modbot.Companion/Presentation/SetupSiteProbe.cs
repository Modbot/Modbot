using System.Net;
using System.Net.Http.Headers;
using Modbot.Companion.Ingest;

namespace Modbot.Companion.Presentation;

/// <summary>
/// Check my setup's one call to a paired site: is it there, and does it still take this device.
/// </summary>
/// <remarks>
/// <para><strong>What is sent:</strong> a read of the group's rules with this device's token, which is
/// the same read the panel's Rules page makes. Nothing about the moderator, the PC or VRChat is sent
/// with it, and what comes back is thrown away: only the status is looked at.</para>
/// <para>It is sent only when somebody presses Check my setup.</para>
/// </remarks>
public static class SetupSiteProbe
{
    /// <summary>Calls the site. Never throws for a site that is down or says no.</summary>
    public static async Task<SetupSiteAnswer> AskAsync(HttpClient http, ServerPairing pairing, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(pairing);

        using var request = new HttpRequestMessage(HttpMethod.Get, pairing.RulesEndpoint());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.DeviceToken);

        try
        {
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => SetupSiteAnswer.SignedOut,
                HttpStatusCode.Conflict => SetupSiteAnswer.TooOld,
                _ => response.IsSuccessStatusCode ? SetupSiteAnswer.Reached : SetupSiteAnswer.SiteError,
            };
        }
        catch (HttpRequestException)
        {
            return SetupSiteAnswer.NoNetwork;
        }
        catch (OperationCanceledException)
        {
            // The client's own timeout, or the check's: either way nothing answered in time.
            return SetupSiteAnswer.NoNetwork;
        }
    }
}
