namespace Modbot.Companion.Instances;

/// <summary>
/// What kind of thing was observed, which is also a statement about how precisely it is known.
/// </summary>
public enum PresenceKind
{
    /// <summary>
    /// Somebody arrived while the moderator was already watching. <c>OccurredAt</c> is exact.
    /// </summary>
    Joined,

    /// <summary>
    /// Somebody was already in the instance when the moderator arrived. They are here <em>at</em>
    /// this time; they arrived at some unknown, earlier time. This distinction is the entire
    /// defence against phantom bursts turning one moderator walking into an instance into forty fake
    /// arrivals.
    /// </summary>
    PresenceObserved,

    /// <summary>Somebody left while the moderator was still watching. Exact.</summary>
    Left,

    /// <summary>Somebody changed avatar while the moderator was watching. Exact.</summary>
    AvatarChanged,

    /// <summary>
    /// VRChat's log stopped growing while the moderator was in this instance, so this client can
    /// no longer see who is there. The subject is the moderator; the time is the last line the log
    /// wrote. Sent once per stop, never repeated.
    /// </summary>
    /// <remarks>
    /// The ordinary way a session ends is that the log simply stops (research note §7): VRChat is
    /// closed, crashes, or the machine sleeps, and no leave of any kind is written. Without this the
    /// server would go on believing a moderator was watching an instance they had long since stopped
    /// seeing, and would show everyone they last saw as still being there.
    /// </remarks>
    LogStopped,

    /// <summary>
    /// This VRChat client is in the instance. The subject is the account it is signed in as. Said
    /// once per visit and only while the PC runs more than one client; says nothing about when
    /// anybody arrived or how long they stayed.
    /// </summary>
    ClientHere,

    /// <summary>
    /// The moderator went away: VRChat's own away value turned on (the headset off, a SteamVR menu
    /// open or the End key). The subject is the moderator. Said once per change, and again after a
    /// move to another instance while still away; says nothing about anybody else.
    /// </summary>
    Away,

    /// <summary>The moderator came back: VRChat's away value turned off after an <see cref="Away"/> said here.</summary>
    Back,
}

/// <summary>
/// One thing the client saw happen, after the phantom-burst rules have been applied but before
/// routing decides whether any server is entitled to hear about it.
/// </summary>
/// <param name="OccurredAtLocal">
/// VRChat's own timestamp: the moderator's local wall clock, with no offset. Converting it to an
/// instant and then to server time happens later, in one place.
/// </param>
/// <param name="DisplayName">
/// Captured opportunistically. Identity is the id; the name is history — it is what lets a
/// moderator searching for a name somebody used six months ago find them. Never used as identity,
/// because names are mutable and collide.
/// </param>
/// <param name="SignedInAs">
/// The VRChat id the log this was read from is signed in as, or null until that log has said. One PC
/// can run several VRChat clients, and this is what says which of them saw it.
/// </param>
/// <param name="Quiet">
/// Said to keep the servers right, not because something new happened: a stop report owed for a client
/// closed earlier, sent when the PC leaves the instance, or a client saying it is here while the PC
/// runs more than one. True, but not news to the user, so it goes to the servers and the journal and
/// not to the backup, voice or notices. Also the full "already here" list sent when a client stopped
/// watching beside another one and left somebody over.
/// </param>
/// <param name="OtherClientHere">
/// Set on an "already here" report read while another VRChat client on this PC was already reporting
/// from the instance. Each person is told once for the whole PC, so such a list may leave people out,
/// and the server must only add from it.
/// </param>
public sealed record ObservedPresence(
    PresenceKind Kind,
    DateTime OccurredAtLocal,
    string SubjectId,
    string? DisplayName,
    InstanceLocation Instance,
    string? AvatarName = null,
    string? SignedInAs = null,
    bool Quiet = false,
    bool OtherClientHere = false)
{
    /// <summary>
    /// A report from an arrival list about somebody this log had already shown leaving by the time
    /// the list was made. It is still reported; the client just no longer has them to answer for.
    /// </summary>
    public bool LeftWhileArriving { get; init; }
}

/// <summary>One person in the moderator's instance, as the log last described them.</summary>
/// <param name="UserId">Their VRChat id. Opaque; never validated for shape.</param>
/// <param name="DisplayName">The name the log gave them.</param>
/// <param name="AvatarName">The avatar the log last said they were wearing, or null when it has not said.</param>
public sealed record PersonHere(string UserId, string DisplayName, string? AvatarName);
