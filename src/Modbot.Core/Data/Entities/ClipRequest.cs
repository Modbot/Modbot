namespace Modbot.Core.Data.Entities;

/// <summary>Which kind of action a clip is asked for. <strong>Stored. Never renumber one.</strong></summary>
public enum ClipAction
{
    Ban = 0,

    /// <summary>Removed from the group, or kicked from a group instance.</summary>
    Kick = 1,

    Warning = 2,
}

/// <summary>
/// Where a clip request stands. <strong>These values are stored. Never renumber one.</strong>
/// </summary>
public enum ClipStatus
{
    /// <summary>Sent (or about to be sent) to the moderator's companion; no answer yet.</summary>
    Asked = 0,

    /// <summary>"Clip attached".</summary>
    Attached = 1,

    /// <summary>"Clip failed to upload".</summary>
    UploadFailed = 2,

    /// <summary>"Clip couldn't be cut".</summary>
    CouldNotCut = 3,

    /// <summary>"Companion didn't answer": nothing came back inside <see cref="ClipRequest.AnswerWindow"/>.</summary>
    DidNotAnswer = 4,

    /// <summary>"Clips was off": the companion answered that Clips, or sending clips for its actions, was off.</summary>
    ClipsOff = 5,

    /// <summary>"Not in the instance": nobody's companion was there, so no clip was asked for.</summary>
    NotInInstance = 6,

    /// <summary>
    /// "Not recording": the companion answered that Clips was set to send clips, but it was not
    /// recording, or the action was not in the recording.
    /// </summary>
    NotRecording = 7,
}

/// <summary>The words each <see cref="ClipStatus"/> shows as, and which of them count as a missed clip.</summary>
public static class ClipStatusLabels
{
    public static string Of(ClipStatus status) => status switch
    {
        ClipStatus.Asked => "Waiting for the clip",
        ClipStatus.Attached => "Clip attached",
        ClipStatus.UploadFailed => "Clip failed to upload",
        ClipStatus.CouldNotCut => "Clip couldn't be cut",
        ClipStatus.DidNotAnswer => "Companion didn't answer",
        ClipStatus.ClipsOff => "Clips was off",
        ClipStatus.NotInInstance => "Not in the instance",
        ClipStatus.NotRecording => "Not recording",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>
    /// A missed clip is "Clip failed to upload", "Clip couldn't be cut", "Companion didn't
    /// answer" or "Not recording". "Clips was off" is not one: the automatic roles' "Clips ready"
    /// condition already covers clips not being set up. A request still waiting is not one either.
    /// </summary>
    public static bool IsMissed(ClipStatus status) => status
        is ClipStatus.UploadFailed or ClipStatus.CouldNotCut or ClipStatus.DidNotAnswer
        or ClipStatus.NotRecording;

    /// <summary>The statuses <see cref="IsMissed"/> is true for, for a database query.</summary>
    public static readonly ClipStatus[] Missed =
        [ClipStatus.UploadFailed, ClipStatus.CouldNotCut, ClipStatus.DidNotAnswer, ClipStatus.NotRecording];

    /// <summary>
    /// The moment from which a request's delivery was recorded. Older requests have no delivery
    /// time, so they cannot be told "never reached" from "reached, no answer". A fixed instant,
    /// not a clock read.
    /// </summary>
    public static readonly DateTimeOffset DeliveryRecordedFrom = new(2026, 12, 6, 3, 30, 0, TimeSpan.Zero);

    /// <summary>
    /// The one short detail that goes beside the label of a missed clip, or null. "Companion didn't
    /// answer" says whether the request reached the PC; the other missed ones say the companion's
    /// own reason, when it gave one. Never for a clip that was not missed. A "Companion didn't
    /// answer" request made before <see cref="DeliveryRecordedFrom"/> has no detail: nothing
    /// recorded its delivery, so "Never reached the PC" would be a guess.
    /// </summary>
    public static string? DetailOf(
        ClipStatus status, DateTimeOffset? requestedAt, DateTimeOffset? deliveredAt, string? reason)
    {
        if (!IsMissed(status))
            return null;

        if (status == ClipStatus.DidNotAnswer)
        {
            if (requestedAt is null || requestedAt < DeliveryRecordedFrom)
                return null;

            return deliveredAt is null ? "Never reached the PC" : "Reached the PC, no answer";
        }

        return string.IsNullOrWhiteSpace(reason) ? null : reason;
    }

    /// <summary>What a companion may answer a request with.</summary>
    public static bool IsAnswer(ClipStatus status) => status
        is ClipStatus.Attached or ClipStatus.UploadFailed or ClipStatus.CouldNotCut or ClipStatus.ClipsOff
        or ClipStatus.NotRecording;
}

/// <summary>
/// One action that a clip was (or would have been) asked for, and how that went.
/// </summary>
/// <remarks>
/// <para>
/// One row per action fact. The row is written when Modbot decides, so an action nobody could
/// clip still shows <see cref="ClipStatus.NotInInstance"/> rather than nothing. A row with
/// <see cref="ClipStatus.Asked"/> is the message for the moderator's companion: the live
/// connection sends it, and the companion's upload answers it, by <see cref="Id"/>.
/// </para>
/// <para>
/// The clip itself is not in this row: <see cref="BlobHash"/> names the stored evidence file, set
/// when the answer is accepted.
/// </para>
/// </remarks>
public class ClipRequest
{
    /// <summary>How long a companion has to answer. After that the request is "Companion didn't answer".</summary>
    public static readonly TimeSpan AnswerWindow = TimeSpan.FromMinutes(15);

    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The fact of the action (<c>modbot_event.id</c>). One request per fact.</summary>
    public long FactId { get; set; }

    public ClipAction Action { get; set; }

    /// <summary>The VRChat account the action was taken against. Opaque; never parsed.</summary>
    public string SubjectId { get; set; } = string.Empty;

    /// <summary>The Modbot account of the moderator who took the action.</summary>
    public Guid ModeratorUserId { get; set; }

    /// <summary>When the action happened: VRChat's time, or Modbot's own for a press in Modbot.</summary>
    public DateTimeOffset ActionAt { get; set; }

    /// <summary>The instance the person was in, when known. The companion must have been in it too.</summary>
    public string? WorldId { get; set; }

    public string? InstanceId { get; set; }

    public ClipStatus Status { get; set; }

    /// <summary>When Modbot decided. Missed clips are counted from this.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The moderator's companion that was asked. Null when nothing was asked.</summary>
    public Guid? DeviceId { get; set; }

    /// <summary>When the request was made, which the 15 minutes run from. Null when nothing was asked.</summary>
    public DateTimeOffset? RequestedAt { get; set; }

    /// <summary>
    /// When the request was first sent down the device's live connection, or first listed to it by a
    /// poll. Null when it never was, which is what "Never reached the PC" is told from "Reached the
    /// PC, no answer" by.
    /// </summary>
    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>When the answer was taken, or the wait ran out.</summary>
    public DateTimeOffset? AnsweredAt { get; set; }

    /// <summary>Longest <see cref="Reason"/> kept.</summary>
    public const int ReasonMaxLength = 200;

    /// <summary>The short words the companion gave with a refusal, cut to <see cref="ReasonMaxLength"/> characters.</summary>
    public string? Reason { get; set; }

    /// <summary>The evidence file holding the clip, once <see cref="ClipStatus.Attached"/>.</summary>
    public string? BlobHash { get; set; }
}

/// <summary>
/// How far the clip requests have read the fact log. One row, like <see cref="Settings"/>.
/// </summary>
public class ClipRequestCursor
{
    /// <summary>Always 1. Enforced by a database check constraint.</summary>
    public int Id { get; set; } = 1;

    /// <summary>The last fact id read. Facts before it are never looked at again.</summary>
    public long ReadThrough { get; set; }
}
