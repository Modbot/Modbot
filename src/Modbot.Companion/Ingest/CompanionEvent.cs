using System.Text.Json.Serialization;

namespace Modbot.Companion.Ingest;

/// <summary>The things a client ever reports. Protocol section 4.2.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompanionEventType>))]
public enum CompanionEventType
{
    /// <summary>A genuine arrival, seen while the moderator was already watching. Exact.</summary>
    InstanceJoined,

    /// <summary>
    /// This person was already here when the moderator arrived. Arrival time unknown and earlier.
    /// This is the type that stops VRChat's phantom bursts becoming fake joins.
    /// </summary>
    InstancePresenceObserved,

    /// <summary>A genuine departure. Exact.</summary>
    InstanceLeft,

    /// <summary>An avatar display name. VRChat does not put avatar ids in the log.</summary>
    AvatarChanged,

    /// <summary>
    /// VRChat's log stopped while the moderator was in this instance. The subject is the moderator
    /// and the time is the log's last line. Sent once when the log stops, not repeated while it
    /// stays stopped, and never sent as a "still here" signal.
    /// </summary>
    /// <remarks>
    /// Added after the first servers shipped. A server that does not know it rejects this one
    /// event as malformed and accepts the rest of the batch (protocol section 4.2.1), so sending it
    /// to an older server costs one rejected line and nothing else.
    /// </remarks>
    LogStopped,

    /// <summary>
    /// The moderator saved a clip while they were in this instance. The subject is the moderator,
    /// the time is when they pressed Save, and <c>Data</c> carries the clip's SHA-256 and its size
    /// — never the clip, never a frame of it, never its file name. Sent only when the moderator
    /// ticked the box that says so (<c>ClipSettings.TellServer</c>), only to the server whose group
    /// owns the instance, and never to Modbot Cloud.
    /// </summary>
    /// <remarks>
    /// The fingerprint is what lets the moderator attach the same file later, in a browser, and
    /// have the server know it is the clip this PC saved rather than any video somebody chose
    /// (clips design spec §16). An older server rejects this one event as malformed and accepts the
    /// rest of the batch, the same as <see cref="LogStopped"/>.
    /// </remarks>
    ClipSaved,

    /// <summary>
    /// This VRChat client is in the instance. The subject is the account it is signed in as and the
    /// time is the first new line it wrote while there. Sent once per visit, and only by a PC running
    /// more than one VRChat. Only the who-is-watching rule on the server reads it.
    /// </summary>
    /// <remarks>
    /// An older server rejects this one event as malformed and accepts the rest of the batch, the
    /// same as <see cref="LogStopped"/>.
    /// </remarks>
    ClientHere,

    /// <summary>
    /// The moderator went away: VRChat's away value turned on. The subject is the moderator's account
    /// and the time is when the client heard it. Counts as nothing else on the server. An older server
    /// rejects this one event as malformed and accepts the rest of the batch.
    /// </summary>
    Away,

    /// <summary>The moderator came back after an <see cref="Away"/>. Same handling.</summary>
    Back,
}

/// <summary>
/// One fact, as it goes onto the wire.
/// </summary>
/// <remarks>
/// <para><strong>This type is the complete list of what leaves the machine.</strong> If a field is
/// not here, it is not transmitted — and that is the check worth making when reading this client
/// with suspicion. There is no raw log line here, no chat, no friends list, no avatar id, no instance secret, no file path, no machine
/// name, and no process list.</para>
/// <para>Concretely, per event: an opaque VRChat user id, the world and instance it happened in,
/// the group that owns that instance, a timestamp, and — in <c>Data</c> — the display name that
/// user had at the time, plus the avatar name for an avatar change. The display name is carried
/// because the pairing of id to name at a point in time is useful history: it is what lets a
/// moderator searching for a name somebody used six months ago find them. It is never used as
/// identity, because names are mutable and collide.</para>
/// <para>An event sent to a paired server also carries <c>signedInAs</c>: the moderator's own VRChat
/// id, as signed in on the VRChat client the event came from. An "already here" event for a paired
/// server also carries <c>otherClientHere</c> when another client on the same PC is reporting from
/// that instance. The Modbot Cloud backup carries neither.</para>
/// <para>One event is about the moderator rather than about anybody they saw: a saved clip, sent
/// only when they ticked the box for it. Its <c>Data</c> is <c>clipHash</c> (the SHA-256 of the
/// file) and <c>clipBytes</c> (its size), plus their own display name. The clip itself, its file
/// name and where it is on the disk are not here, so they are not sent.</para>
/// <para><strong>Where it goes.</strong> To a paired Modbot server, only for that server's group's
/// instances. And, separately and unless it is turned off on this PC, to Modbot Cloud as a backup for
/// every instance the moderator is in, group or not (<c>CloudEventBackup</c>).</para>
/// </remarks>
public sealed record CompanionEvent
{
    /// <summary>
    /// The idempotency key. Generated once, when the event is first created, and kept through every
    /// retry — including across a client restart, because it is written to the durable buffer
    /// alongside the event. A retried batch is therefore safe: the server recognises the repeat.
    /// </summary>
    /// <remarks>
    /// This is not the same mechanism as the server's windowed deduplication, and neither
    /// substitutes for the other. This one handles <em>this</em> client retrying after a timeout;
    /// the window handles six moderators reporting the same join. Protocol section 4.3.
    /// </remarks>
    [JsonPropertyName("companionEventId")]
    public required string CompanionEventId { get; init; }

    [JsonPropertyName("type")]
    public required CompanionEventType Type { get; init; }

    /// <summary>
    /// When it happened, already corrected to the server's clock. For
    /// <see cref="CompanionEventType.InstancePresenceObserved"/> this is the moment the person was
    /// seen, not the moment they arrived — which is unknown and earlier.
    /// </summary>
    [JsonPropertyName("occurredAt")]
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>
    /// The upper bound of an uncertainty window, or <c>null</c> when the timestamp is exact.
    /// Always null here: the client's imprecise case is presence-observed, whose <em>lower</em>
    /// bound is the unknown one, and there is no upper bound to state.
    /// </summary>
    [JsonPropertyName("occurredBefore")]
    public DateTimeOffset? OccurredBefore { get; init; }

    /// <summary>The VRChat user this is about. Opaque; never validated for shape.</summary>
    [JsonPropertyName("subjectId")]
    public required string SubjectId { get; init; }

    [JsonPropertyName("worldId")]
    public required string WorldId { get; init; }

    /// <summary>Unique within the world, not globally, which is why both are sent.</summary>
    [JsonPropertyName("instanceId")]
    public required string InstanceId { get; init; }

    /// <summary>
    /// The owning group — the routing decision, already made on this machine. Never null in an event
    /// sent to a Modbot server: an event with no group is never created for one. Null only in the
    /// Modbot Cloud backup, which carries every instance, group or not (cloud event backup spec 2).
    /// </summary>
    [JsonPropertyName("groupId")]
    public required string? GroupId { get; init; }

    /// <summary>
    /// The VRChat id the VRChat client this came from is signed in as. One PC can run several
    /// clients, each in its own instance, and the server needs this to tell them apart. Left out
    /// while the log has not said, and always left out of the Modbot Cloud backup.
    /// </summary>
    [JsonPropertyName("signedInAs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SignedInAs { get; init; }

    /// <summary>
    /// Only on <see cref="CompanionEventType.InstancePresenceObserved"/>: another VRChat client on
    /// this PC is reporting from the same instance, so this client leaves out whoever has been told
    /// of already, and the list may be short. The server then only adds the person, and removes
    /// nobody for not being on the list. Left out when false, and always left out of the Modbot Cloud
    /// backup.
    /// </summary>
    [JsonPropertyName("otherClientHere")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OtherClientHere { get; init; }

    /// <summary>Type-specific, small, and enumerated in the remarks on this type.</summary>
    [JsonPropertyName("data")]
    public IReadOnlyDictionary<string, string> Data { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}
