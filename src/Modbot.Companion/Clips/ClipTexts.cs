using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modbot.Companion.Ingest;

namespace Modbot.Companion.Clips;

/// <summary>How sending the text of a saved clip ended.</summary>
public enum ClipTextResult
{
    /// <summary>The server took it.</summary>
    Accepted,

    /// <summary>The server will not keep it (it was not told of that clip, or the text is too long). Nothing more to do.</summary>
    NotKept,

    /// <summary>It did not get through: no connection, a refused token or a server error. It is not tried again.</summary>
    Failed,
}

/// <summary>Sends the text of a saved clip to the group's own server.</summary>
public interface IClipTextClient
{
    Task<ClipTextResult> SendAsync(ServerPairing pairing, ClipReport clip, string text, CancellationToken ct);
}

/// <summary>
/// Sends what was said in a saved clip, written out on this PC, to the server of the group whose
/// instance it was saved in.
/// </summary>
/// <remarks>
/// <para><strong>What this sends.</strong> One POST per saved clip, to the one paired server whose
/// group owns the instance, with the device token: the clip's SHA-256, the world and instance it was
/// saved in, and the words. <strong>What it does not send:</strong> the clip, any frame or sound of
/// it, its file name or where it is on the disk. The words were written on this PC by the speech
/// model Dictate downloaded; nothing is handed to an outside service for that.</para>
/// <para><strong>Only with the box ticked:</strong> <strong>Tell the group's Modbot when I save a
/// clip</strong>. The caller checks that and that reporting to the server is not paused or stopped
/// (<c>ServerConnection.MayTellAboutClip</c>). This is the one upload of its own that clips design
/// spec §6 allows, owner decision 2026-12-08.</para>
/// <para>Text over <see cref="MostCharacters"/> is not sent. A failure is not tried again.</para>
/// </remarks>
public sealed class HttpClipTextClient : IClipTextClient
{
    /// <summary>The most characters of text one clip may send: the server's own limit.</summary>
    public const int MostCharacters = 60_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public HttpClipTextClient(HttpClient http) => _http = http;

    public async Task<ClipTextResult> SendAsync(ServerPairing pairing, ClipReport clip, string text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pairing);
        ArgumentNullException.ThrowIfNull(clip);

        if (string.IsNullOrWhiteSpace(text) || text.Length > MostCharacters)
            return ClipTextResult.NotKept;

        using var request = new HttpRequestMessage(HttpMethod.Post, pairing.ClipTextsEndpoint())
        {
            Content = JsonContent.Create(new Body(clip.Hash, clip.WorldId, clip.InstanceId, text), options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.DeviceToken);

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
                return ClipTextResult.Accepted;

            return response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.RequestEntityTooLarge
                ? ClipTextResult.NotKept
                : ClipTextResult.Failed;
        }
        catch (HttpRequestException)
        {
            return ClipTextResult.Failed;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return ClipTextResult.Failed;
        }
    }

    private sealed record Body(
        [property: JsonPropertyName("hash")] string Hash,
        [property: JsonPropertyName("worldId")] string WorldId,
        [property: JsonPropertyName("instanceId")] string InstanceId,
        [property: JsonPropertyName("text")] string Text);
}
