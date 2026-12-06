using Modbot.Core.Data.Entities;

namespace Modbot.Core.Live;

/// <summary>One presence fact, cut down to what working out an instance's people needs.</summary>
/// <param name="DeviceId">
/// Which paired client reported it, read from the fact's payload. Null for a fact no client
/// reported, which can never start a watch.
/// </param>
/// <param name="SignedInAs">
/// The VRChat account the reporting client's log was signed in as, read from the fact's payload. One
/// PC can run several VRChat clients, and this is what tells them apart. Null from an app that does
/// not send it, or when the app did not know the account yet.
/// </param>
public sealed record PresenceMark(
    string Type,
    string SubjectId,
    DateTimeOffset At,
    string? WorldId,
    string? InstanceId,
    Guid? DeviceId = null,
    string? DisplayName = null,
    string? SignedInAs = null);

/// <summary>
/// Which instance: VRChat's instance number, and the world when it is known.
/// </summary>
/// <remarks>
/// The world is optional because the overlay asks by instance number alone. A number is only
/// unique within a world, so a caller that knows the world should always give it.
/// </remarks>
public readonly record struct InstanceKey(string? WorldId, string InstanceId)
{
    public bool Holds(PresenceMark mark) =>
        string.Equals(mark.InstanceId, InstanceId, StringComparison.Ordinal)
        && (WorldId is null || string.Equals(mark.WorldId, WorldId, StringComparison.Ordinal));
}

/// <summary>A moderator whose client is in the instance right now.</summary>
/// <param name="Since">When this stretch of watching started; for an away moderator, when they went away.</param>
/// <param name="Away">
/// The moderator has been away for <see cref="InstanceWatching.AwayAfter"/> or longer. Still listed, but
/// not covering the instance.
/// </param>
public sealed record Watcher(string UserId, string? DisplayName, DateTimeOffset Since, bool Away = false);

/// <summary>Somebody in an instance.</summary>
/// <param name="Since">
/// When <paramref name="SeenArriving"/> is true, the moment they arrived. When false, they were
/// already there at this moment and arrived at some earlier time nobody saw.
/// </param>
public sealed record PersonHere(string UserId, string? DisplayName, DateTimeOffset Since, bool SeenArriving);

/// <summary>Who is watching an instance, who is in it, and who was in it when watching last stopped.</summary>
/// <param name="Here">Everyone present now. Empty whenever nobody is watching.</param>
/// <param name="LastWatchedAt">When the last moderator stopped watching. Null while somebody is.</param>
/// <param name="LastSeen">Who was there at <paramref name="LastWatchedAt"/>. Not "here now".</param>
public sealed record InstancePeople(
    IReadOnlyList<Watcher> Watching,
    IReadOnlyList<PersonHere> Here,
    DateTimeOffset? LastWatchedAt,
    IReadOnlyList<PersonHere> LastSeen)
{
    public static InstancePeople NeverWatched { get; } = new([], [], null, []);

    public bool IsWatched => Watching.Any(w => !w.Away);
}

/// <summary>
/// Works out, from presence facts alone, whether a moderator is watching an instance and who is in it.
/// </summary>
/// <remarks>
/// <para><strong>Why "watching" exists.</strong> A client only reports people while its moderator
/// is in the instance. When the last moderator leaves, nobody is told that anyone else left -- VRChat
/// logs a leave for everyone still there, and the client rightly drops those as not real. A roster
/// built as "last fact per person wins" therefore kept everyone the last moderator saw "present"
/// for as long as it looked back, long after the instance had closed. So a roster is only believed
/// while somebody is watching, and only from facts reported during the current watch.</para>
/// <para><strong>When a watch starts.</strong> When a paired client reports anything at all in this
/// instance. A client only ever reports what its own moderator's VRChat log shows, and that log only
/// shows the instance they are standing in, so a fact here from a client <em>is</em> that client
/// being here. The watch is credited to the moderator the client belongs to.</para>
/// <para><strong>Why it is the client and not the subject.</strong> Until 2026-09-19 a watch needed
/// a fact whose subject was the reporting moderator themselves -- their own arrival or "already
/// here". That fact is sent exactly once per stay, in the arrival burst, and a client that starts
/// while VRChat is already in an instance never sends it: the burst is in the part of the log it
/// replays to learn where it is, and replayed lines are read but not reported. Such a client then
/// reports every later arrival and departure from inside the instance while the server holds no
/// fact about the moderator at all, and the instance read as unwatched with its own moderators
/// standing in it -- head count eight, "nobody watching". Watching answers "can the people list be
/// trusted", and the answer turns on a client reporting from inside the instance, not on whose
/// account the reports happen to be about. The team analytics coverage query has counted cover this
/// way since it was written.</para>
/// <para><strong>One PC, several VRChat clients.</strong> A paired app follows every VRChat client
/// on its PC, and each can be in a different instance. A report names the account its client is
/// signed in as, and each device and account together is watched on its own, so one client's report
/// from elsewhere does not end another's watch. The watch is still credited to the moderator the
/// device belongs to. A report that names no account could be from any client on its device: from
/// another instance it can end the watch of any of them, as any report did before accounts were
/// named, but it only starts the watch of the device's unnamed client.</para>
/// <para><strong>"Client here".</strong> What several clients on one PC all see is stored once, so
/// one of them may have no stored report naming its account. While two or more run, each says once
/// per visit that it is there (<see cref="FactType.InstanceClientHere"/>). It starts that client's
/// watch and counts as its account's presence, and nothing but this rule acts on it.</para>
/// <para><strong>When it ends</strong>, whichever comes first: the client's account leaving, whoever
/// reports it (two reports of one leave are stored once, so the stored one may be somebody else's);
/// the device saying VRChat's log stopped here, which the app only says when none of its running
/// clients is left; that client reporting from a different instance; its account's presence turning
/// up in a different instance; the instance closing. For a client that named its account, "log
/// stopped" from a different instance never ends the watch. A client that really moved reports from
/// the new instance first, which has already ended the old watch. And the app can send that report
/// late, about a client closed earlier, so it says nothing about here, like a leave elsewhere.</para>
/// <para><strong>A device's unnamed watch</strong> (reports naming no account) keeps the older
/// rule: its account is the device's owner, only that device's reports of the owner leaving count,
/// and any report from the device elsewhere ends it. It also ends when the device reports a client's
/// own account leaving, so a client that named its account only part way through a stay does not
/// leave the unnamed watch open. That is not routine: the app sets a log's account once and never
/// resets it. Another device's stored copy of the same leave is not covered.</para>
/// <para><strong>Away.</strong> A client says when VRChat's own away value turns on (the headset off, a
/// SteamVR menu open or the End key) and off again (<see cref="FactType.InstanceAway"/>,
/// <see cref="FactType.InstanceBack"/>). After <see cref="AwayAfter"/> away its stretch ends, as if the
/// moderator had stopped watching, and the client's later reports do not start another until it says
/// it is back. Back before then changes nothing. A moderator still in the instance but away is listed
/// with <see cref="Watcher.Away"/> set while somebody else is watching; an instance with nobody but away
/// moderators reads as not watched. The end of an open stretch needs to know the time, so a caller
/// passes it as <c>now</c>; without it only a later report from the client can show it ran out.</para>
/// <para><strong>Overlapping watches are one watch.</strong> Moderator A arrives at eight, B at
/// half past, A leaves at nine: the instance has been watched without a break since eight, and the
/// roster is built from everything reported since eight.</para>
/// <para><strong>Nothing is invented.</strong> Somebody first seen in a watch's arrival burst is
/// "here before" that moment, never "arrived" at it. The facts are read, not rewritten, and
/// nothing here changes how the analytics count time.</para>
/// <para>Pure: no database and no clock, so the rule can be read and tested on its own.</para>
/// </remarks>
public static class InstanceWatching
{
    /// <summary>
    /// How far before a watch's start a fact may be and still count towards it.
    /// </summary>
    /// <remarks>
    /// VRChat logs everyone already present a moment <em>before</em> the moderator's own join, and
    /// its timestamps are whole seconds, so a burst can straddle a second. Ten seconds covers that
    /// with room to spare and is far too short to reach back into an earlier watch's facts.
    /// </remarks>
    public static readonly TimeSpan ArrivalBurstAllowance = TimeSpan.FromSeconds(10);

    /// <summary>How long a moderator has to be away before they stop counting as watching.</summary>
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The VRChat accounts of the clients that reported something in this instance -- the only
    /// people whose facts elsewhere can matter. Callers use it to decide what else to load.
    /// </summary>
    /// <remarks>
    /// Not always the moderators' linked accounts: a client signed in as another account is listed
    /// under that account, because that is whose moves its reports are about.
    /// </remarks>
    public static IReadOnlyList<string> PossibleWatchers(
        InstanceKey instance,
        IEnumerable<PresenceMark> marks,
        IReadOnlyDictionary<Guid, string> deviceOwners)
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(deviceOwners);

        return ClientsHere(instance, marks, deviceOwners)
            .Select(client => client.SignedInAs ?? deviceOwners[client.Device])
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The clients that reported anything in this instance, in the order they first did: each paired
    /// device, once for every signed-in account its reports name.
    /// </summary>
    /// <remarks>
    /// A client Modbot cannot name an owner for is left out: there would be nobody to credit the
    /// watch to. Pairing requires a linked VRChat account, so in practice every live client has one.
    /// </remarks>
    private static List<(Guid Device, string? SignedInAs)> ClientsHere(
        InstanceKey instance,
        IEnumerable<PresenceMark> marks,
        IReadOnlyDictionary<Guid, string> deviceOwners)
        => marks
            .Where(instance.Holds)
            .Where(m => m.DeviceId is { } device && deviceOwners.ContainsKey(device))
            .Select(m => (m.DeviceId!.Value, m.SignedInAs))
            .Distinct()
            .ToList();

    /// <param name="instance">The instance being asked about.</param>
    /// <param name="marks">
    /// Presence facts in this instance, plus any facts placing its <see cref="PossibleWatchers"/> in
    /// other instances. Facts in other instances about anybody else are ignored.
    /// </param>
    /// <param name="deviceOwners">Device id to the VRChat account linked to whoever it was issued to.</param>
    /// <param name="closedAt">When the instance closed, or null while it is open.</param>
    /// <param name="now">The time it is asked at, so a stretch whose moderator has been away long enough can end; null for none.</param>
    public static InstancePeople Work(
        InstanceKey instance,
        IEnumerable<PresenceMark> marks,
        IReadOnlyDictionary<Guid, string> deviceOwners,
        DateTimeOffset? closedAt,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(deviceOwners);

        // Stable, so facts sharing a timestamp keep the order they were recorded in -- which is
        // the order the client saw them.
        var ordered = marks.OrderBy(m => m.At).ToList();
        var inInstance = ordered.Where(instance.Holds).ToList();

        var stretches = new List<(string UserId, DateTimeOffset Start, DateTimeOffset? End)>();

        // Moderators still in the instance whose client has been away long enough, and since when.
        var awayHere = new List<(string UserId, DateTimeOffset Since)>();
        var asOf = closedAt ?? now;

        // One stretch per client, not per moderator: a moderator running two PCs, or two VRChat
        // clients on one PC, is watching twice over, and the stretches start and end independently.
        foreach (var (device, signedInAs) in ClientsHere(instance, inInstance, deviceOwners))
        {
            var moderator = deviceOwners[device];
            var account = signedInAs ?? moderator;
            DateTimeOffset? start = null;

            // When this client said its moderator went away, until it says back or its stretch really ends.
            DateTimeOffset? awayAt = null;

            foreach (var mark in ordered)
            {
                if (closedAt is { } closed && mark.At > closed)
                    break;

                // Away long enough by the time of this report: the stretch ended when that ran out.
                if (start is { } open && awayAt is { } wentAway && mark.At >= wentAway + AwayAfter)
                {
                    stretches.Add((moderator, open, wentAway + AwayAfter));
                    start = null;
                }

                var fromThisDevice = mark.DeviceId == device;
                var namesThisClient = fromThisDevice
                    && string.Equals(mark.SignedInAs, signedInAs, StringComparison.Ordinal);

                // A report naming no account, or any report when this client has none, could be
                // this client's.
                var mayBeThisClient = namesThisClient
                    || (fromThisDevice && (signedInAs is null || mark.SignedInAs is null));
                var aboutTheAccount = string.Equals(mark.SubjectId, account, StringComparison.Ordinal);

                if (instance.Holds(mark))
                {
                    // The app says the log stopped only when none of its running clients is left
                    // here, so it ends every watch the device has here, whichever client it names.
                    // The account's own leave ends its watch. Anybody else's leave is just news
                    // from inside, and the client is still there to report it.
                    var stops = mark.Type switch
                    {
                        FactType.InstanceLogStopped => fromThisDevice,
                        FactType.InstanceLeft when signedInAs is not null => aboutTheAccount,
                        FactType.InstanceLeft => fromThisDevice
                            && (aboutTheAccount
                                || string.Equals(mark.SubjectId, mark.SignedInAs, StringComparison.Ordinal)),
                        _ => false,
                    };

                    if (!stops)
                    {
                        // Somebody else's client saying the account is here says where the account
                        // is, not where this client is, and only this client's own reports can tell
                        // us that.
                        if (namesThisClient)
                        {
                            if (mark.Type == FactType.InstanceAway)
                                awayAt ??= mark.At;
                            else if (mark.Type == FactType.InstanceBack)
                                awayAt = null;

                            // Away for long enough starts nothing: only its Back does.
                            if (!(awayAt is { } since && mark.At >= since + AwayAfter))
                                start ??= mark.At;
                        }

                        continue;
                    }
                }
                else if ((signedInAs is not null && mark.Type == FactType.InstanceLogStopped)
                    || (!mayBeThisClient && !(aboutTheAccount && IsPresent(mark.Type))))
                {
                    // Elsewhere: this client reporting from another instance is it having moved,
                    // and so is its account's presence turning up in one. A leave somewhere else
                    // says nothing about here, and for a named client nor does a log stopping
                    // there, which the app can say late, after the client has moved here.
                    continue;
                }

                // A real end of the stretch: nothing is left to be away from.
                awayAt = null;

                if (start is { } began)
                {
                    stretches.Add((moderator, began, mark.At));
                    start = null;
                }
            }

            if (start is { } stillOpen && (closedAt is null || stillOpen <= closedAt))
            {
                if (awayAt is { } openAway && asOf is { } until && until >= openAway + AwayAfter)
                    stretches.Add((moderator, stillOpen, openAway + AwayAfter));
                else
                    stretches.Add((moderator, stillOpen, closedAt));
            }

            if (awayAt is { } awaySince && asOf is { } asked && asked >= awaySince + AwayAfter)
                awayHere.Add((moderator, awaySince));
        }

        if (stretches.Count == 0)
            return InstancePeople.NeverWatched;

        // Overlapping stretches are one unbroken watch.
        var watches = new List<(DateTimeOffset Start, DateTimeOffset? End)>();
        foreach (var stretch in stretches.OrderBy(s => s.Start))
        {
            if (watches.Count > 0 && (watches[^1].End is not { } lastEnd || stretch.Start <= lastEnd))
            {
                var last = watches[^1];
                watches[^1] = (last.Start, last.End is { } a && stretch.End is { } b ? Later(a, b) : null);
            }
            else
            {
                watches.Add((stretch.Start, stretch.End));
            }
        }

        var current = watches[^1];
        var names = LatestNames(ordered);

        if (current.End is null)
        {
            // One line per moderator, however many of their clients are in the instance, dated at
            // the earliest of them -- a reader wants to know who is here, not how many PCs they run.
            var watching = stretches
                .Where(s => s.End is null)
                .GroupBy(s => s.UserId, StringComparer.Ordinal)
                .Select(g => new Watcher(g.Key, names.GetValueOrDefault(g.Key), g.Min(s => s.Start)))
                .OrderBy(w => w.Since)
                .ToList();

            // Listed as away only when somebody else is watching, so an instance of nothing but away
            // moderators reads as not watched. One line per moderator, even with two clients away.
            foreach (var away in awayHere.GroupBy(a => a.UserId, StringComparer.Ordinal))
            {
                if (!watching.Any(w => w.UserId == away.Key))
                    watching.Add(new Watcher(away.Key, names.GetValueOrDefault(away.Key), away.Min(a => a.Since), Away: true));
            }

            return new InstancePeople(watching, WhoWasThere(inInstance, current.Start, until: null), null, []);
        }

        return new InstancePeople([], [], current.End, WhoWasThere(inInstance, current.Start, until: current.End));
    }

    /// <summary>
    /// Everyone present at the end of a watch, from the facts reported during it.
    /// </summary>
    /// <remarks>
    /// A person's time is the <em>first</em> fact of their current stay. If one moderator saw them
    /// arrive and another later found them already there, both facts are stored (the duplicate
    /// check matches type), and the exact arrival is the one that comes first.
    /// </remarks>
    private static List<PersonHere> WhoWasThere(List<PresenceMark> inInstance, DateTimeOffset watchStart, DateTimeOffset? until)
    {
        var from = watchStart - ArrivalBurstAllowance;
        var here = new Dictionary<string, PersonHere>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var mark in inInstance)
        {
            if (mark.At < from)
                continue;

            if (until is { } end && mark.At > end)
                break;

            if (mark.DisplayName is { Length: > 0 } name)
                names[mark.SubjectId] = name;

            switch (mark.Type)
            {
                case FactType.InstanceJoined or FactType.InstancePresenceObserved or FactType.InstanceClientHere:
                    if (!here.ContainsKey(mark.SubjectId))
                        here[mark.SubjectId] = new PersonHere(mark.SubjectId, null, mark.At, mark.Type == FactType.InstanceJoined);
                    break;

                // A stopped log is the moderator's own client going dark. Whether they are still
                // standing there is no longer known, so they are not listed as here.
                case FactType.InstanceLeft or FactType.InstanceLogStopped:
                    here.Remove(mark.SubjectId);
                    break;
            }
        }

        return here.Values
            .Select(p => p with { DisplayName = names.GetValueOrDefault(p.UserId) })
            .OrderBy(p => p.Since)
            .ThenBy(p => p.DisplayName ?? p.UserId, StringComparer.Ordinal)
            .ToList();
    }

    private static Dictionary<string, string> LatestNames(IEnumerable<PresenceMark> ordered)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mark in ordered)
        {
            if (mark.DisplayName is { Length: > 0 } name)
                names[mark.SubjectId] = name;
        }

        return names;
    }

    private static bool IsPresent(string type) =>
        type is FactType.InstanceJoined or FactType.InstancePresenceObserved or FactType.InstanceClientHere;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
