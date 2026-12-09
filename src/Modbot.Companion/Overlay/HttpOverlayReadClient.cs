using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Modbot.Companion.Ingest;
using Modbot.Core.Time;

namespace Modbot.Companion.Overlay;

/// <summary>How a read or a long poll ended.</summary>
public enum ReadOutcome
{
    /// <summary>Fresh data came back.</summary>
    Fetched,

    /// <summary>
    /// The long poll ended with nothing to report. Normal, and by far the commonest answer.
    /// </summary>
    NothingWaiting,

    /// <summary>
    /// The token was rejected. Terminal for this pairing — surfaced, never retried, because a
    /// revoked moderator's client must stop and be seen to stop.
    /// </summary>
    Unauthorised,

    /// <summary>
    /// The server is unreachable, slow, or mid-deploy. The overlay keeps rendering the cache and
    /// says how old it is; it does not go blank, because a blank overlay helps nobody.
    /// </summary>
    Unreachable,
}

/// <param name="Elapsed">
/// How long the request actually took. Load-bearing for the long poll: a failure that arrives
/// after nearly the whole requested wait is an idle-connection timeout somewhere in the middle,
/// not a broken server.
/// </param>
public sealed record ReadResult<T>(ReadOutcome Outcome, T? Value = default, TimeSpan Elapsed = default);

/// <summary>The overlay's three read endpoints. Read-only, small, and never a write.</summary>
public interface IOverlayReadClient
{
    Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken);

    Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken);

    /// <summary>
    /// Live updates by long polling: the events after <paramref name="after"/> for the instance
    /// named (its number and its world), answered at once or after a wait of up to
    /// <paramref name="waitSeconds"/>. The backup for the WebSocket, with the same events.
    /// </summary>
    Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken);

    /// <summary>
    /// The same long poll with no instance named, for the clip link: the answer lists the clip requests
    /// still open and no presence. A client that cannot do this reports <see cref="ReadOutcome.Unreachable"/>.
    /// </summary>
    Task<ReadResult<LivePollPage>> PollRequestsAsync(ServerPairing pairing, string? after, int waitSeconds, CancellationToken cancellationToken)
        => Task.FromResult(new ReadResult<LivePollPage>(ReadOutcome.Unreachable));

    /// <summary>
    /// The people on the server's records whose name holds <paramref name="query"/>, for the Find box.
    /// A client that cannot do this reports <see cref="ReadOutcome.Unreachable"/>.
    /// </summary>
    Task<ReadResult<FindResults>> FindPeopleAsync(ServerPairing pairing, string query, int limit, CancellationToken cancellationToken)
        => Task.FromResult(new ReadResult<FindResults>(ReadOutcome.Unreachable));

    /// <summary>
    /// The group's rules, in order. A client that cannot read them reports <see cref="ReadOutcome.Unreachable"/>.
    /// </summary>
    Task<ReadResult<IReadOnlyList<RuleItem>>> GetRulesAsync(ServerPairing pairing, CancellationToken cancellationToken)
        => Task.FromResult(new ReadResult<IReadOnlyList<RuleItem>>(ReadOutcome.Unreachable));
}

/// <summary>
/// The overlay's reads: roster context, one profile summary, and live updates by long polling.
/// </summary>
/// <remarks>
/// <para><strong>What this sends.</strong> Three kinds of GET, each to one paired server, each
/// carrying a bearer token and no body. The context read and the live poll name the instance the
/// moderator is standing in, by its world and its number (a number alone is only unique inside one
/// world) — which that server already knows about, because it is that group's
/// own instance and the client has been reporting presence for it — and the poll adds the cursor
/// of the last event received. The profile read names one VRChat user the moderator chose to look
/// up.</para>
/// <para><strong>Clips settings.</strong> The live poll also carries four values, the Clips switches
/// and the length (<see cref="Modbot.Shared.Clips.ClipSettingsReport"/>), so the server knows whether
/// this device can send a clip for its owner's actions. No file, name or folder.</para>
/// <para><strong>What it does not send.</strong> Nothing about the moderator's machine, nothing
/// from the log, and nothing about instances belonging to any other group. A pairing sees exactly
/// one group's context.</para>
/// <para><strong>Pictures.</strong> The roster may carry, for each person, the path of their picture
/// on that same server. It is read here and made into the server's whole address, and nothing is
/// fetched by this class: the window's picture store asks for the picture later, with the same token,
/// from the same server and from no one else.</para>
/// <para><strong>Nothing that comes back is a command, with one exception.</strong> These are
/// reads. The live poll's answer may list clip requests (since 2026-10-24), each asking this client
/// to send the clip for one action; they are acted on only when the moderator ticked "Send clips for
/// my actions automatically". The server can ask for nothing else, which is what keeps the client's
/// behaviour fully described by its own source.</para>
/// <para><strong>The clip link's poll</strong> (<see cref="IOverlayReadClient.PollRequestsAsync"/>)
/// names no instance: just the cursor, the wait and the four Clips settings.</para>
/// <para><strong>The overlay never calls this while drawing.</strong> It renders from the local
/// cache these responses fill, so a server that is slow or down produces stale data with its age
/// shown, never a spinner.</para>
/// </remarks>
public sealed class HttpOverlayReadClient : IOverlayReadClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly IModbotClock _clock;
    private readonly ClipSettingsFeed? _clips;

    public HttpOverlayReadClient(HttpClient http, IModbotClock clock, ClipSettingsFeed? clips = null)
    {
        _http = http;
        _clock = clock;
        _clips = clips;
    }

    public async Task<ReadResult<InstanceContext>> GetContextAsync(
        ServerPairing pairing,
        string instanceId,
        string? worldId,
        CancellationToken cancellationToken)
    {
        var read = await GetAsync<InstanceContext>(pairing, pairing.ContextEndpoint(instanceId, worldId), cancellationToken)
            .ConfigureAwait(false);

        return read.Value is { } context
            ? read with { Value = WithWholePictureAddresses(pairing, context) }
            : read;
    }

    /// <summary>
    /// The roster with each person's picture path made into the paired server's whole address for it,
    /// and dropped where the path is not the server's own picture route (<see cref="ServerPairing.PictureAddress"/>).
    /// </summary>
    private static InstanceContext WithWholePictureAddresses(ServerPairing pairing, InstanceContext context)
        => context.Members.Any(member => member.PictureUrl is not null)
            ? context with { Members = [.. context.Members.Select(member => member with { PictureUrl = pairing.PictureAddress(member.PictureUrl) })] }
            : context;

    public Task<ReadResult<UserSummary>> GetUserAsync(
        ServerPairing pairing,
        string subjectId,
        CancellationToken cancellationToken)
        => TestPeople.IsTest(subjectId)

            // Somebody the Debug page made up: nobody to ask about, so nobody is asked.
            ? Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable))
            : GetAsync<UserSummary>(pairing, pairing.UserEndpoint(subjectId), cancellationToken);

    public Task<ReadResult<LivePollPage>> PollLiveAsync(
        ServerPairing pairing,
        string instanceId,
        string? worldId,
        string? after,
        int waitSeconds,
        CancellationToken cancellationToken)
        => GetAsync<LivePollPage>(pairing, pairing.LivePollEndpoint(instanceId, after, waitSeconds, worldId, _clips?.Current), cancellationToken);

    public Task<ReadResult<LivePollPage>> PollRequestsAsync(
        ServerPairing pairing,
        string? after,
        int waitSeconds,
        CancellationToken cancellationToken)
        => GetAsync<LivePollPage>(pairing, pairing.LivePollEndpoint(null, after, waitSeconds, clips: _clips?.Current), cancellationToken);

    public Task<ReadResult<FindResults>> FindPeopleAsync(
        ServerPairing pairing,
        string query,
        int limit,
        CancellationToken cancellationToken)
        => GetAsync<FindResults>(pairing, pairing.FindEndpoint(query, limit), cancellationToken);

    public async Task<ReadResult<IReadOnlyList<RuleItem>>> GetRulesAsync(ServerPairing pairing, CancellationToken cancellationToken)
    {
        var read = await GetAsync<List<RuleItem>>(pairing, pairing.RulesEndpoint(), cancellationToken).ConfigureAwait(false);

        return new ReadResult<IReadOnlyList<RuleItem>>(read.Outcome, read.Value, read.Elapsed);
    }

    private async Task<ReadResult<T>> GetAsync<T>(ServerPairing pairing, Uri endpoint, CancellationToken cancellationToken)
    {
        var startedAt = _clock.UtcNow;

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.DeviceToken);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var elapsed = _clock.UtcNow - startedAt;

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new ReadResult<T>(ReadOutcome.Unauthorised, Elapsed: elapsed);

            // The long poll's ordinary ending: the wait expired with nothing to say.
            if (response.StatusCode is HttpStatusCode.NoContent)
                return new ReadResult<T>(ReadOutcome.NothingWaiting, Elapsed: elapsed);

            if (!response.IsSuccessStatusCode)
                return new ReadResult<T>(ReadOutcome.Unreachable, Elapsed: elapsed);

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
                return new ReadResult<T>(ReadOutcome.NothingWaiting, Elapsed: elapsed);

            var value = JsonSerializer.Deserialize<T>(body, Json);
            return value is null
                ? new ReadResult<T>(ReadOutcome.NothingWaiting, Elapsed: elapsed)
                : new ReadResult<T>(ReadOutcome.Fetched, value, elapsed);
        }
        catch (HttpRequestException)
        {
            return new ReadResult<T>(ReadOutcome.Unreachable, Elapsed: _clock.UtcNow - startedAt);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ReadResult<T>(ReadOutcome.Unreachable, Elapsed: _clock.UtcNow - startedAt);
        }
        catch (JsonException)
        {
            return new ReadResult<T>(ReadOutcome.Unreachable, Elapsed: _clock.UtcNow - startedAt);
        }
    }
}
