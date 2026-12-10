using Modbot.Companion.Pairing;
using Modbot.Shared.Clips;

namespace Modbot.Companion.Ingest;

/// <summary>
/// One paired Modbot server: where it is, the token that talks to it, and the one group it manages.
/// </summary>
/// <remarks>
/// <para><strong>One of these per server, per device.</strong> A moderator staffing two groups
/// pairs the same client twice and holds two unrelated tokens; neither group's operator learns of
/// the other.</para>
/// <para><strong>The token is ingest-scoped.</strong> Stolen, it can submit presence facts and
/// nothing else — it cannot read the member list, cannot read a profile, and cannot ban anyone. A
/// moderator acting from the overlay goes through the normal API as themselves.</para>
/// <para><strong>Nothing here is transmitted except the token</strong>, as a bearer header, to the
/// one server it belongs to. What this client sends that token with is listed on the senders
/// themselves: the events, the small health report, and the requests the moderator makes by hand.</para>
/// </remarks>
public sealed record ServerPairing
{
    public ServerPairing(
        string serverId,
        Uri baseUri,
        string deviceToken,
        string managedGroupId,
        int apiVersion = 1)
    {
        // Plain HTTP is refused rather than warned about, except to this machine itself. Presence
        // data crossing a home network, a café, or a captive portal in clear text is not a risk
        // worth a checkbox, and a warning that can be clicked past is a warning that will be.
        if (!ServerAddresses.IsAllowed(baseUri))
            throw new ArgumentException(ServerAddresses.Refusal(baseUri), nameof(baseUri));

        ServerId = serverId;
        BaseUri = baseUri;
        DeviceToken = deviceToken;
        ManagedGroupId = managedGroupId;
        ApiVersion = apiVersion;
    }

    /// <summary>A local label for the moderator's benefit. Never sent anywhere.</summary>
    public string ServerId { get; }

    public Uri BaseUri { get; }

    /// <summary>
    /// Held in memory here; stored at rest with DPAPI under the current user, never in plaintext.
    /// Revocation is server-side and immediate — a 401 stops this pairing visibly rather than
    /// being retried, because a revoked moderator's client must stop, and be seen to stop.
    /// </summary>
    public string DeviceToken { get; }

    /// <summary>
    /// The group this server declared at pairing. Routing compares against it locally, which is why
    /// the client never has to ask anybody which group an instance belongs to.
    /// </summary>
    public string ManagedGroupId { get; }

    /// <summary>The group's name as the server gave it at pairing, or null for a pairing made before servers said.</summary>
    public string? ManagedGroupName { get; init; }

    /// <summary>The group's icon, as the server gave it at pairing, or null.</summary>
    public string? ManagedGroupIconUrl { get; init; }

    /// <summary>What to call this server on a screen: the group's name, or its id until a name is known.</summary>
    public string GroupLabel => string.IsNullOrWhiteSpace(ManagedGroupName) ? ManagedGroupId : ManagedGroupName;

    /// <summary>
    /// What the overlay calls this community: the group's name, falling back to the server's
    /// address.
    /// </summary>
    /// <remarks>
    /// A moderator knows their community by its name, not by the address of the machine their
    /// server runs on and not by <c>grp_</c> and thirty characters. The overlay used to be handed
    /// <see cref="ServerId"/>, which is whatever local label the pairing was saved under and is in
    /// practice the address — so the panel over VRChat said a hostname where it should have said
    /// the group. The address is what is left when a pairing was made before servers gave their
    /// group's name, and it is at least something a moderator can recognise.
    /// </remarks>
    public string OverlayLabel => string.IsNullOrWhiteSpace(ManagedGroupName) ? BaseUri.Authority : ManagedGroupName;

    /// <summary>Negotiated once, at pairing. A property of the pairing, not of each request.</summary>
    public int ApiVersion { get; init; }

    public Uri EventsEndpoint => new(BaseUri, $"/api/v{ApiVersion}/companion/events");

    public Uri TimeEndpoint => new(BaseUri, $"/api/v{ApiVersion}/companion/time");

    /// <summary>
    /// The roster-with-context read the overlay's local cache is filled from. Read-only and small.
    /// </summary>
    /// <remarks>
    /// An instance is its world and its number, and a number alone is only unique inside one world,
    /// so the world goes with it. It is left off only when it is not known.
    /// </remarks>
    public Uri ContextEndpoint(string instanceId, string? worldId = null)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/context?{Address(instanceId, worldId)}");

    /// <summary>The group's rules, in order, for the panel's Rules page.</summary>
    public Uri RulesEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/rules");

    /// <summary>Whether this device's owner may use AI Chat on the paired server right now.</summary>
    public Uri ChatEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/chat");

    /// <summary>Where a dictated message is sent to AI Chat; the answer comes back as a stream.</summary>
    public Uri ChatMessagesEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/chat/messages");

    /// <summary>Where this device's owner stands on the paired server's automatic roles, and the roles it took from them lately.</summary>
    public Uri StandingEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/standing");

    /// <summary>Whether this device's owner may send feedback on the paired server, and whether AI tidies it.</summary>
    public Uri FeedbackEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/feedback");

    /// <summary>Where the words that were said are sent to be tidied into a draft.</summary>
    public Uri FeedbackTidyEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/feedback/tidy");

    /// <summary>Where the health report goes: how this companion is doing, in words (see <c>CompanionHealthSender</c>).</summary>
    public Uri HealthEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/health");

    /// <summary>Where a heads-up is placed, in the instance the moderator is standing in.</summary>
    public Uri HeadsUpsEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/heads-ups");

    /// <summary>Where Mark avatar on a person's card sends the person whose avatar goes on the problem avatar list.</summary>
    public Uri ProblemAvatarsEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/problem-avatars");

    /// <summary>Where the written-out speech of a clip the moderator saved is sent, when they asked the group's Modbot to be told of their clips.</summary>
    public Uri ClipTextsEndpoint()
        => new(BaseUri, $"/api/v{ApiVersion}/companion/clip-texts");

    /// <summary>Where the clip for one clip request is sent, as the raw file.</summary>
    public Uri ClipUploadEndpoint(Guid requestId)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/clip-requests/{requestId:D}/clip");

    /// <summary>Where the answer to one clip request is sent when there is no clip to send.</summary>
    public Uri ClipAnswerEndpoint(Guid requestId)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/clip-requests/{requestId:D}/answer");

    /// <summary>Where one heads-up is cleared.</summary>
    public Uri ClearHeadsUpEndpoint(string id)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/heads-ups/{Uri.EscapeDataString(id)}/clear");

    /// <summary>One person's profile summary — prior actions, roles, join date, times seen, notes, current flags.</summary>
    public Uri UserEndpoint(string subjectId)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/user/{Uri.EscapeDataString(subjectId)}");

    /// <summary>The people on record whose name holds <paramref name="query"/>, at most <paramref name="limit"/>.</summary>
    public Uri FindEndpoint(string query, int limit)
        => new(BaseUri, $"/api/v{ApiVersion}/companion/find?q={Uri.EscapeDataString(query)}&limit={limit}");

    /// <summary>
    /// The address of one person's page in the server's web app: its audit page with that person's
    /// popup open, which is what the links Modbot posts to Discord open.
    /// </summary>
    /// <remarks>
    /// Built from this pairing's own address and the person's id alone, with the id escaped. Nothing
    /// the server sends, and no display name, ever takes part in an address that is opened.
    /// </remarks>
    public Uri PersonPage(string subjectId)
        => new(BaseUri, $"/audit?subject={Uri.EscapeDataString(subjectId)}");

    /// <summary>The start of every path the server's own picture route has, one person's id after it.</summary>
    public string PictureRoutePrefix => $"/api/v{ApiVersion}/companion/picture/";

    /// <summary>
    /// The whole address of a picture the server named by its path, or null when the path is not one of
    /// the server's own picture routes.
    /// </summary>
    /// <remarks>
    /// Only a path of the form <see cref="PictureRoutePrefix"/> is taken, and it is joined to this
    /// pairing's own address, so a picture is only ever fetched from the server it was named by:
    /// a whole address, another host, or any other path in the roster is dropped rather than followed.
    /// </remarks>
    public string? PictureAddress(string? path)
    {
        if (path is not { Length: > 0 } || !path.StartsWith(PictureRoutePrefix, StringComparison.Ordinal))
            return null;

        // A path with a second slash at the start is a host in disguise; one with dot segments could
        // climb out of the route. Neither is ever sent by the server.
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') || path.Contains("//", StringComparison.Ordinal))
            return null;

        return Uri.TryCreate(BaseUri, path, out var address) && address.Authority == BaseUri.Authority
            ? address.AbsoluteUri
            : null;
    }

    /// <summary>
    /// Whether an address is one of this server's own picture routes: the one place the device token
    /// goes besides the server's other endpoints, and only to this server.
    /// </summary>
    public bool IsPictureAddress(Uri address)
        => address.IsAbsoluteUri
            && address.Scheme == BaseUri.Scheme
            && address.Authority == BaseUri.Authority
            && address.AbsolutePath.StartsWith(PictureRoutePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Live updates over a WebSocket: who joins and leaves the instance the moderator is standing
    /// in, flagged joins included. <paramref name="after"/> is the cursor to carry on from.
    /// </summary>
    public Uri LiveSocketEndpoint(string? instanceId, string? after, string? worldId = null)
    {
        var scheme = BaseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        var builder = new UriBuilder(BaseUri) { Scheme = scheme, Path = $"/api/v{ApiVersion}/companion/ws", Query = Query(instanceId, worldId, after) };
        return builder.Uri;
    }

    /// <summary>
    /// The same updates by long polling, the backup for the WebSocket. With <paramref name="clips"/>
    /// the poll also tells the server the Clips settings, the way the socket does.
    /// </summary>
    /// <remarks>
    /// With no instance named, both live endpoints name none: the clip link (automatic clips,
    /// 2026-10-24) is open whatever the moderator stands in, and the server then sends it clip
    /// requests and no presence.
    /// </remarks>
    public Uri LivePollEndpoint(string? instanceId, string? after, int waitSeconds, string? worldId = null, ClipSettingsReport? clips = null)
    {
        var query = Query(instanceId, worldId, after);
        return new(BaseUri, $"/api/v{ApiVersion}/companion/poll?" + (query.Length == 0 ? "" : query + "&") + $"wait={waitSeconds}" + ClipsQuery(clips));
    }

    private static string ClipsQuery(ClipSettingsReport? clips)
        => clips is null
            ? ""
            : $"&clipsOn={Bool(clips.On)}&clipsRecording={Bool(clips.Recording)}&clipsMinutes={clips.Minutes}&clipsSendForActions={Bool(clips.SendForActions)}&clipsDiscordSound={Bool(clips.DiscordSound)}" + (clips.TestClip is { } test ? $"&clipsTestClip={Bool(test)}" : "");

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Address(string instanceId, string? worldId)
        => $"instanceId={Uri.EscapeDataString(instanceId)}"
            + (worldId is { Length: > 0 } ? $"&worldId={Uri.EscapeDataString(worldId)}" : "");

    /// <summary>
    /// The live feed's query. With an instance it always asks for moderation events
    /// (<c>moderation=true</c>): the Audit Log tab shows them, and the server sends them only to an
    /// owner who may see the audit log. With no instance there are none to ask for.
    /// </summary>
    private static string Query(string? instanceId, string? worldId, string? after)
    {
        var parts = new List<string>();

        if (instanceId is { Length: > 0 })
            parts.Add(Address(instanceId, worldId));

        if (after is not null)
            parts.Add($"after={Uri.EscapeDataString(after)}");

        if (instanceId is { Length: > 0 })
            parts.Add("moderation=true");

        return string.Join('&', parts);
    }

    public override string ToString() => $"{ServerId} ({BaseUri})";
}
