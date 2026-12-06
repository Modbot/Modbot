using Modbot.Companion.Crash;
using Modbot.Companion.Instances;
using Modbot.Companion.LogReading;
using Modbot.Core.Time;

namespace Modbot.Companion.Pipeline;

/// <summary>One running VRChat client, as its own log describes it right now.</summary>
/// <param name="LogFile">The log it writes.</param>
/// <param name="Instance">Where it is, or null while that is not known.</param>
/// <param name="WorldName">The readable name of that world, or null while it is not known.</param>
/// <param name="Roster">The ids of the people the log says are there.</param>
/// <param name="People">The same people with the names the log gave them.</param>
/// <param name="ArrivedAt">When each got here. See <see cref="InstanceSessionTracker.ArrivedAt"/>.</param>
/// <param name="ModeratorId">The VRChat id this client is signed in as, or null until its log says.</param>
/// <param name="ModeratorName">The display name it is signed in as, or null until its log says.</param>
/// <param name="IsMain">Whether this is the main client. See <see cref="PresenceObserver"/>.</param>
public sealed record RunningClient(
    string LogFile,
    InstanceLocation? Instance,
    string? WorldName,
    IReadOnlyCollection<string> Roster,
    IReadOnlyList<PersonHere> People,
    IReadOnlyDictionary<string, DateTime?> ArrivedAt,
    string? ModeratorId,
    string? ModeratorName,
    bool IsMain);

/// <summary>
/// The reading half of the client: log files in, presence facts out.
/// </summary>
/// <remarks>
/// <para><strong>The whole of what this observes.</strong> It pulls new lines from VRChat's own logs
/// (<see cref="VRChatLogTail"/>), keeps the <c>[Behaviour]</c> ones, recognises a short list of
/// shapes among those (<see cref="BehaviourEventParser"/>), and works out which of the recognised
/// arrivals and departures actually happened (<see cref="InstanceSessionTracker"/>).</para>
/// <para><strong>Nothing has been sent anywhere at this point.</strong> What comes out of here is
/// still on the moderator's machine, still unfiltered by group, and still in the machine's own
/// local time. Routing decides who is entitled to hear about any of it, and drops everything that
/// is not a group instance.</para>
/// <para><strong>Lines already in a file when Modbot started are read but not reported.</strong>
/// They are needed — they are how the client works out which instance the moderator is sitting in
/// right now — but reporting them would re-submit hours of old observations on every restart.</para>
/// <para><strong>The people those lines leave behind are reported, once.</strong> An evening's
/// arrivals and departures are over and are nobody's news, but the roster they end with is not
/// history: those people are standing in the instance now, and no later line will ever mention
/// them. So the first line written <em>after</em> the client caught up restates them as "already
/// here" — the same restatement a resumed log gets, for the same reason, and the reason it waits
/// for a live line is that a log VRChat stopped writing days ago must restate nobody.</para>
/// <para><strong>Several clients at once.</strong> Each log is its own VRChat client, with its own
/// instance, roster and signed-in account. Nothing learned from one log is ever applied to another,
/// and a log is never forgotten for going quiet: one that grows again carries on as it was.</para>
/// <para><strong>Which logs are live.</strong> VRChat writes a line about every ten seconds while it
/// runs, so a log is live while a line has been read from it within
/// <see cref="InstanceStaleAfter"/>. That is the whole rule on every system, Linux under Proton
/// included. Two things end it sooner, so that restarting VRChat does not leave the old session
/// standing for two minutes: when a new log appears, an older one that gained nothing in the same
/// pass and that no program holds open for writing is set aside; and so is every such log but the
/// newest one at the first look. A set-aside log is live again with its next new line. Linux cannot
/// say whether a file is held open, so there an older client that is still running is set aside for
/// the few seconds until it next writes.</para>
/// <para><strong>The main client.</strong> Where only one instance can be used, it is the live
/// client whose log does not show <c>--no-vr</c>, and among several or none of those, the one whose
/// log started first. Neither fact changes while a client runs, so taking turns to write never moves
/// it. With no live client it is the one that wrote last.</para>
/// <para><strong>Two clients in one instance see the same things.</strong> Each arrival, departure
/// and avatar change is reported once, whichever logs it is written in. So the "already here" list of
/// a client arriving beside another may be short, and is marked as such for the server
/// (<see cref="ObservedPresence.OtherClientHere"/>). One of them stopping while another stays is not
/// reported as a stop; see <c>ReportStops</c>. If it had told of somebody the ones that stay no
/// longer have, one full list follows in a group instance; see <c>ReportLeftOvers</c>. While more than one client is
/// running, each one in a group instance also says once per visit that it is there itself, whatever
/// the others have already said; see <c>ReportClientsHere</c>.</para>
/// </remarks>
public sealed class PresenceObserver
{
    /// <summary>
    /// How long the log may go completely silent before the client stops believing it knows where
    /// the moderator is standing.
    /// </summary>
    /// <remarks>
    /// <para><strong>The ordinary way a session ends is that the log simply stops.</strong> Users
    /// close VRChat, VRChat crashes, machines sleep. The observed sample ends with no
    /// <c>OnLeftRoom</c>, no <c>OnPlayerLeft</c> and no disconnect line of any kind — just two
    /// teardown lines and then nothing. A client that waited for a clean marker would go on
    /// believing the moderator was in that instance forever, and the overlay would keep fetching
    /// and showing a roster for an instance nobody is in.</para>
    /// <para><strong>Why a whole-file signal rather than a <c>[Behaviour]</c> one.</strong>
    /// <c>[Behaviour]</c> silence proves nothing: in the same sample there is a forty-five minute
    /// stretch with no <c>[Behaviour]</c> line at all while the moderator was demonstrably still
    /// present. The <em>file</em>, on the other hand, never goes quiet — VRChat writes an
    /// <c>[IK Debug Log]</c> frame-rate line roughly every ten seconds while it runs, and across
    /// the whole post-startup session the largest gap between consecutive lines of any tag is
    /// eleven seconds. So "the file has stopped growing" is a reliable ten-second-granularity
    /// liveness signal for VRChat itself, and it is what this measures.</para>
    /// <para>Two minutes is roughly twelve of those heartbeats: long enough to ride out a hitch, a
    /// long asset load or a suspended VM, short enough that the overlay stops talking about an instance
    /// the moderator walked out of. Erring long is the safer direction — the cost is a stale
    /// roster which says it is stale, not a wrong one.</para>
    /// </remarks>
    public static readonly TimeSpan InstanceStaleAfter = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How far apart two logs may date one happening. Both are written by one machine's clock about
    /// something the same server told both clients.
    /// </summary>
    private static readonly TimeSpan SameHappeningWithin = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long before a client started joining an instance something may have happened there and
    /// still be in that client's log.
    /// </summary>
    private static readonly TimeSpan BeforeJoiningSlack = TimeSpan.FromSeconds(5);

    /// <summary>How long a reported happening is kept for a second log to be matched against.</summary>
    private static readonly TimeSpan HappeningsKeptFor = TimeSpan.FromMinutes(5);

    /// <summary>The argument VRChat logs when a client was started for the desktop only.</summary>
    private const string DesktopOnlyArgument = "Arg: --no-vr";

    /// <summary>Everything held about one log, which is one run of one VRChat client.</summary>
    private sealed class ClientLog(string file)
    {
        public string File { get; } = file;

        public InstanceSessionTracker Tracker { get; } = new();

        /// <summary>When a line was last read from it, by this program's clock.</summary>
        public DateTimeOffset? LastLineAt;

        /// <summary>VRChat's own timestamp on its first line.</summary>
        public DateTime? FirstWritten;

        /// <summary>VRChat's own timestamp on the last line read, of any tag. What a stop is dated at.</summary>
        public DateTime? LastLineWritten;

        /// <summary>VRChat's own timestamp on its latest <c>Joining</c> line.</summary>
        public DateTime? EnteredAt;

        public bool DesktopOnly;

        /// <summary>Taken to be over before its silence says so. Its next new line undoes it.</summary>
        public bool SetAside;

        /// <summary>
        /// Whether a line written <em>after</em> startup has been read from it. Replayed history is
        /// how the client learns where the moderator is, but a log that was already dead when
        /// Modbot started is not a log that stopped while anyone was watching.
        /// </summary>
        public bool SawLiveLine;

        /// <summary>
        /// Whether this silence has already been dealt with: its instance's stop was said, or no
        /// stop was owed because another client was still there. Decided once, not once per poll:
        /// this is not a heartbeat, and a client that repeated it would be one.
        /// </summary>
        public bool StopSettled;

        /// <summary>
        /// Whether its instance's stop was said while this log was silent, so that its next new line
        /// has to restate who is there.
        /// </summary>
        public bool StopSaid;

        /// <summary>
        /// Whether the people the replayed history left standing in the instance have been
        /// reported. Once per log: it says who was there when this client caught up.
        /// </summary>
        public bool ReportedPeopleAlreadyHere;

        /// <summary>
        /// The people this log has said are here in new lines, whether or not another log had said
        /// it first, each with VRChat's timestamp on the latest time it said so. Not the roster,
        /// which also holds people only history has mentioned, and never somebody this log has
        /// already shown leaving.
        /// </summary>
        public Dictionary<string, DateTime> Told { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether this client has said, for its present stay, that it is here itself.</summary>
        public bool Announced;

        /// <summary>
        /// VRChat's timestamp on the first new line read while this client was settled in the
        /// instance it is in: the earliest moment it is known to have been watching it.
        /// </summary>
        public DateTime? StayLiveFrom;

        /// <summary>
        /// The stay is over, or the servers were told its watch is: what comes next is a new one.
        /// </summary>
        public void ForgetStay()
        {
            Announced = false;
            StayLiveFrom = null;
        }
    }

    /// <summary>An arrival, departure or avatar change that has been reported, and the logs it was read in.</summary>
    private sealed record Happening(
        PresenceKind Kind,
        string SubjectId,
        string? AvatarName,
        DateTime WrittenAt,
        DateTimeOffset ReportedAt,
        string ReportedFrom)
    {
        public HashSet<string> ReadIn { get; } = new(StringComparer.OrdinalIgnoreCase) { ReportedFrom };
    }

    /// <summary>
    /// A client that stopped watching an instance while another one on this PC might still be in it:
    /// it went silent, was set aside, or walked out. Held until the clients that stay can say whether
    /// it had told of somebody who is no longer there. See <c>ReportLeftOvers</c>.
    /// </summary>
    /// <param name="Told">The people it had told of, less whoever has since been reported leaving.</param>
    /// <param name="LastWritten">VRChat's timestamp on the last line it had written there.</param>
    /// <param name="WalkedOut">
    /// It is still writing, and left. One that went silent or was set aside is watching again as soon
    /// as it writes.
    /// </param>
    private sealed record Unwatched(
        ClientLog Gone,
        (string World, string Instance) Place,
        Dictionary<string, DateTime> Told,
        DateTime LastWritten,
        bool WalkedOut);

    private readonly VRChatLogTail _tail;
    private readonly IModbotClock _clock;

    /// <summary>Replaced, never changed in place: other threads read it.</summary>
    private volatile ClientLog[] _clients = [];

    private readonly Dictionary<(string World, string Instance), List<Happening>> _happenings = [];

    /// <summary>Instances whose stopping has been reported and about which nothing has been said since.</summary>
    private readonly HashSet<(string World, string Instance)> _stoppedInstances = [];

    /// <summary>
    /// The group instances each account reported from and has not been seen to leave or stop in: the
    /// watches the server may still hold open for this PC.
    /// </summary>
    private readonly Dictionary<(string Account, (string World, string Instance) Place), (InstanceLocation Instance, string? DisplayName)> _openWatches = [];

    /// <summary>The latest time any log wrote, live, while standing in each instance.</summary>
    private readonly Dictionary<(string World, string Instance), DateTime> _lastThere = [];

    /// <summary>The clients that stopped watching and have not been checked against those that stayed.</summary>
    private readonly List<Unwatched> _unwatched = [];

    private int _redirections;

    /// <summary>What VRChat last said about the moderator being away. Set from the OSC thread, read by <see cref="Poll"/>.</summary>
    private volatile bool _away;

    /// <summary>The instance the main client's away was said in, until it is back or has moved on. Only <see cref="Poll"/> touches it.</summary>
    private (string World, string Instance)? _awaySaidIn;

    private long _behaviourLines;
    private long _recognisedEvents;
    private DateTimeOffset? _lastLineAt;
    private DateTimeOffset? _lastRecognisedAt;

    /// <summary>
    /// When a line last arrived in VRChat's own shape, and when a <c>[Behaviour]</c> line last did.
    /// Between them they are how <see cref="LogHealth.Evaluate"/> tells a quiet instance from a
    /// parser that has stopped matching; the counters beside them cannot, because they say how many
    /// and not when.
    /// </summary>
    private DateTimeOffset? _lastTimestampedLineAt;
    private DateTimeOffset? _lastBehaviourLineAt;

    public PresenceObserver(VRChatLogTail tail, IModbotClock clock)
    {
        _tail = tail;
        _clock = clock;
    }

    /// <summary>
    /// Whether VRChat is demonstrably still running and writing.
    /// </summary>
    /// <remarks>
    /// Measured from when a line was <em>read</em> rather than from the timestamp inside it,
    /// because the timestamps in the file are a wall clock with no offset and this question is
    /// about the here and now.
    /// </remarks>
    public bool LogIsLive => Main is { } main && IsLive(main);

    /// <summary>
    /// The instance the moderator is standing in, or <c>null</c> when that is not known. With
    /// several clients running, the main one's.
    /// </summary>
    /// <remarks>
    /// Null covers four different situations that all mean the same thing to a caller: VRChat is
    /// not running, VRChat stopped writing and is presumed gone (see
    /// <see cref="InstanceStaleAfter"/>), the moderator has left an instance and not yet entered
    /// another, or the log named a location this client could not read. The overlay treats every
    /// one of them as "nowhere to be": the idle screen, with nobody contacted.
    /// </remarks>
    public InstanceLocation? CurrentInstance => Main is { } main && IsLive(main) ? main.Tracker.CurrentInstance : null;

    /// <summary>
    /// The readable name of the world the moderator is in, or null when it is not known. Used to
    /// name a saved clip and for nothing else; see <see cref="InstanceSessionTracker.WorldName"/>.
    /// </summary>
    public string? CurrentWorldName => Main is { } main && IsLive(main) ? main.Tracker.WorldName : null;

    /// <summary>
    /// The moderator's own VRChat id, once the log has said which of the people in it is them, or
    /// null until then. With several clients running, the main one's; see <see cref="OwnIds"/>.
    /// </summary>
    public string? ModeratorId => Main?.Tracker.LocalUserId;

    /// <summary>
    /// Every VRChat id the running clients are signed in as. The voice and the pop-ups use it to
    /// keep quiet about the moderator's own comings and goings, whichever account they are.
    /// </summary>
    public IReadOnlyCollection<string> OwnIds
    {
        get
        {
            var main = Main;
            return [.. _clients
                .Where(c => c == main || IsLive(c))
                .Select(c => c.Tracker.LocalUserId)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)];
        }
    }

    /// <summary>The moderator's own display name, as the log last said it, or null until it has.</summary>
    public string? ModeratorName => Main?.Tracker.LocalDisplayName;

    /// <summary>Who is in it. Used by the overlay, which renders from local state only.</summary>
    public IReadOnlyCollection<string> Roster => Main?.Tracker.Roster ?? [];

    /// <summary>
    /// Who is in the instance, with the name the log gave each, while the log is live: the same
    /// answer as <see cref="Roster"/>, with names. Read by the overlay's list for an instance no
    /// group owns, and never sent.
    /// </summary>
    public IReadOnlyList<PersonHere> PeopleHere => Main is { } main && IsLive(main) ? main.Tracker.People : [];

    /// <summary>When each person in the instance got here. See <see cref="InstanceSessionTracker.ArrivedAt"/>.</summary>
    public IReadOnlyDictionary<string, DateTime?> ArrivedAt =>
        Main?.Tracker.ArrivedAt ?? new Dictionary<string, DateTime?>();

    /// <summary>
    /// Every client that is running, the main one first. Empty while VRChat is not running. Read on
    /// this PC only and never sent.
    /// </summary>
    public IReadOnlyList<RunningClient> Clients
    {
        get
        {
            var main = Main;
            return [.. _clients
                .Where(IsLive)
                .Order(Comparer<ClientLog>.Create(Rank))
                .Select(c => new RunningClient(
                    c.File,
                    c.Tracker.CurrentInstance,
                    c.Tracker.WorldName,
                    [.. c.Tracker.Roster],
                    c.Tracker.People,
                    new Dictionary<string, DateTime?>(c.Tracker.ArrivedAt, StringComparer.Ordinal),
                    c.Tracker.LocalUserId,
                    c.Tracker.LocalDisplayName,
                    c == main))];
        }
    }

    /// <summary>
    /// The instance and the people in it as VRChat's log last described them, whether or not the
    /// log is still being written.
    /// </summary>
    /// <remarks>
    /// <para>Unlike <see cref="CurrentInstance"/>, this does not go blank two minutes after the log
    /// stops — that is the point of it. It is read by <strong>Copy crash details</strong>, and the
    /// moment a moderator wants the instance they were crashed out of is the moment VRChat stopped
    /// writing. With several clients running it is the main one's: the live log picked as main, or
    /// the most recently written one when none is live. So with one client it goes blank when VRChat
    /// opens a new log, which is a new session.</para>
    /// <para>Nothing is sent from it. The moderator copies it, and pastes it where they choose.</para>
    /// </remarks>
    public CrashScene LastLoggedScene => Main is { } main
        ? new(main.Tracker.WorldName, main.Tracker.CurrentInstance, main.Tracker.People)
        : new(null, null, []);

    /// <summary>The main client's log, or null before one has been found.</summary>
    public string? LogFile => Main?.File ?? _tail.CurrentFile;

    public LogHealth Health => new(
        _tail.LinesRead,
        _behaviourLines,
        _recognisedEvents,
        _lastLineAt,
        _lastRecognisedAt,
        _lastTimestampedLineAt,
        _lastBehaviourLineAt);

    /// <summary>
    /// Reads whatever VRChat has written since the last call and returns the facts it completes.
    /// Safe to call as often as you like; it does no work when no file has grown.
    /// </summary>
    public IReadOnlyList<ObservedPresence> Poll()
    {
        var observations = new List<ObservedPresence>();
        var batches = _tail.ReadLogs();

        // Pointing the reader at a different folder is a fresh start in every sense: the logs
        // sitting in it are replayed as history, and owed the same one report of who they leave
        // standing there.
        if (_redirections != _tail.Redirections)
        {
            _redirections = _tail.Redirections;
            _clients = [];
            _happenings.Clear();
            _stoppedInstances.Clear();
            _openWatches.Clear();
            _lastThere.Clear();
            _unwatched.Clear();
        }

        ForgetOldHappenings();

        var read = Match(batches);
        SetAsideFinishedLogs(read);

        foreach (var (log, batch) in read)
        {
            foreach (var line in batch.Lines)
                Take(log, line, observations);
        }

        // Only once every log has been read: whether a stop is worth reporting depends on whether
        // another client is still in that instance.
        ReportStops(observations);
        ReportLeftOvers(observations);
        ReportClientsHere(observations);
        ReportOwedStops(observations);
        ReportAway(observations);

        return observations;
    }

    /// <summary>
    /// Takes what VRChat says about the moderator being away (the headset off, a SteamVR menu open
    /// or the End key). Safe to call from any thread; the next <see cref="Poll"/> reports it.
    /// </summary>
    public void SetAway(bool away) => _away = away;

    /// <summary>
    /// Says once per change that the main client's moderator went away or came back, in the group
    /// instance they stand in; says it again after a move to another instance while still away.
    /// </summary>
    /// <remarks>Not passed through <c>Report</c>: it is about the moderator's own client, so no other log can have said it first.</remarks>
    private void ReportAway(List<ObservedPresence> observations)
    {
        var away = _away;
        var main = Main;

        if (main is null
            || !IsLive(main)
            || main.Tracker.LocalUserId is not { } account
            || main.Tracker.CurrentInstance is not { IsGroupInstance: true } instance)
        {
            // Nowhere to be away from; the leave or stop that put them there ends it.
            _awaySaidIn = null;
            return;
        }

        var place = Place(instance);

        if (_awaySaidIn is { } said && said != place)
            _awaySaidIn = null;

        if (away == _awaySaidIn.HasValue)
            return;

        var now = _clock.UtcNow;
        observations.Add(new ObservedPresence(
            away ? PresenceKind.Away : PresenceKind.Back,
            now.ToLocalTime().DateTime,
            account,
            main.Tracker.LocalDisplayName,
            instance,
            SignedInAs: account,
            Quiet: true));

        _awaySaidIn = away ? place : null;
    }

    private List<(ClientLog Log, LogBatch Batch)> Match(IReadOnlyList<LogBatch> batches)
    {
        var clients = _clients.ToList();
        var read = new List<(ClientLog, LogBatch)>(batches.Count);

        foreach (var batch in batches)
        {
            var log = clients.Find(c => string.Equals(c.File, batch.File, StringComparison.OrdinalIgnoreCase));
            if (log is null)
            {
                log = new ClientLog(batch.File);
                clients.Add(log);
            }

            read.Add((log, batch));
        }

        if (clients.Count != _clients.Length)
            _clients = [.. clients];

        return read;
    }

    /// <summary>
    /// VRChat opens a new log on every launch, and there is a minute or two between that and the
    /// first world load. A log it replaced must not go on placing the moderator in last session's
    /// instance for that long. See "Which logs are live" above.
    /// </summary>
    private void SetAsideFinishedLogs(List<(ClientLog Log, LogBatch Batch)> read)
    {
        foreach (var (log, batch) in read)
        {
            if (!batch.IsNew)
                continue;

            if (batch.AtStartup
                && !string.Equals(batch.File, _tail.CurrentFile, StringComparison.OrdinalIgnoreCase)
                && !_tail.IsHeldByWriter(batch.File))
            {
                log.SetAside = true;
            }

            if (!batch.Launched)
                continue;

            foreach (var other in _clients)
            {
                if (other != log
                    && IsLive(other)
                    && !read.Any(r => r.Log == other && r.Batch.Grew)
                    && !_tail.IsHeldByWriter(other.File))
                {
                    other.SetAside = true;

                    if (other.Tracker.CurrentInstance is { } watched)
                        StoppedWatching(other, Place(watched), walkedOut: false);
                }
            }
        }
    }

    private void Take(ClientLog log, TailedLine line, List<ObservedPresence> observations)
    {
        log.LastLineAt = _clock.UtcNow;
        _lastLineAt = _clock.UtcNow;

        if (!VRChatLogLineParser.TryParse(line.Text, out var parsed))
            return;

        log.FirstWritten ??= parsed.Timestamp;
        log.LastLineWritten = parsed.Timestamp;
        _lastTimestampedLineAt = _clock.UtcNow;

        if (!line.IsReplay)
        {
            log.SetAside = false;
            log.SawLiveLine = true;

            // It had only gone quiet, so it is watching again and answers for its own list.
            _unwatched.RemoveAll(u => u.Gone == log && !u.WalkedOut);

            // The history this client replayed to find out where the moderator is standing also
            // told it who is standing there with them. Those people are here now, and nothing
            // later in the log will mention them again -- a moderator who started Modbot in a busy
            // instance would otherwise be reported as alone in it until somebody happened to walk
            // in. So they are restated once, as "already here", which is all that is known: they
            // arrived at some earlier time nobody saw.
            //
            // Held until a live line rather than done the moment the replay runs out, because a
            // log VRChat stopped writing on Friday still ends with a roster, and restating it on
            // Monday would put people in an instance that closed days ago.
            if (!log.ReportedPeopleAlreadyHere)
            {
                log.ReportedPeopleAlreadyHere = true;
                Report(log, log.Tracker.SeenAgain(parsed.Timestamp), observations);
            }

            // The log had stopped and this client said so; now it is growing again -- a slept
            // laptop woke, a paused VM resumed. The server ended the watch at the stop, so the
            // instance is restated once, dated at this line. Before this line's own event is
            // applied, so that a leave on this very line still takes effect afterwards.
            // A silence nobody was told about restates nothing.
            if (log.StopSaid)
                Report(log, log.Tracker.SeenAgain(parsed.Timestamp), observations);

            // It was away long enough to count as stopped, so it has only been watching again
            // since this line.
            if (log.StopSettled)
                log.ForgetStay();

            log.StopSettled = false;
            log.StopSaid = false;
        }

        // Before the line is applied, so the line that leaves an instance still counts for it.
        if (!line.IsReplay && log.Tracker.CurrentInstance is { } standingIn)
        {
            var there = Place(standingIn);
            if (!_lastThere.TryGetValue(there, out var latest) || parsed.Timestamp > latest)
                _lastThere[there] = parsed.Timestamp;
        }

        Apply(log, line, parsed, observations);

        // After the line is applied, so that the line that settles a client in an instance counts.
        if (!line.IsReplay && log.StayLiveFrom is null && log.Tracker.SeenAgain(parsed.Timestamp).Count > 0)
            log.StayLiveFrom = parsed.Timestamp;
    }

    /// <summary>What one line says happened, put into its log's state and, when new, reported.</summary>
    private void Apply(ClientLog log, TailedLine line, VRChatLogLine parsed, List<ObservedPresence> observations)
    {
        if (parsed.Tag is null && parsed.Message.Trim() == DesktopOnlyArgument)
            log.DesktopOnly = true;

        // The tag filter. Every other tag in the file -- tracking, asset downloads, OSC, Steam,
        // VRChat's own HTTP -- is skipped here, unread. That is roughly 96% of the file.
        if (!string.Equals(parsed.Tag, "Behaviour", StringComparison.Ordinal))
            return;

        _behaviourLines++;
        _lastBehaviourLineAt = _clock.UtcNow;

        if (BehaviourEventParser.Parse(parsed) is not { } logEvent)
            return;

        _recognisedEvents++;
        _lastRecognisedAt = _clock.UtcNow;

        var standingIn = log.Tracker.CurrentInstance;
        var completed = log.Tracker.Observe(logEvent).ToList();

        // Replayed history rebuilds the tracker's state and is then discarded. The client reports
        // what it sees happen, not what it finds already written down.
        if (!line.IsReplay)
            Report(log, completed, observations);

        if (logEvent is JoiningInstanceEvent or LocalPlayerLeftRoomEvent)
        {
            // It walks out with whatever it never logged leaving: a client that lost its connection
            // lists nobody's departure first.
            if (!line.IsReplay && standingIn is not null)
                StoppedWatching(log, Place(standingIn), walkedOut: true);

            log.Told.Clear();
            log.ForgetStay();
        }

        if (logEvent is JoiningInstanceEvent)
            log.EnteredAt = parsed.Timestamp;
    }

    /// <summary>Passes on what one log completed, leaving out what another log already said.</summary>
    private void Report(ClientLog log, IEnumerable<ObservedPresence> completed, List<ObservedPresence> observations)
    {
        foreach (var observation in completed)
        {
            var repeated = observation.Kind is PresenceKind.PresenceObserved
                ? AlreadyKnownHere(log, observation)
                : ReadInAnotherLog(log, observation);

            if (observation.Kind is PresenceKind.Joined or PresenceKind.PresenceObserved
                && !observation.LeftWhileArriving)
            {
                log.Told[observation.SubjectId] = observation.OccurredAtLocal;
            }
            else if (observation.Kind is PresenceKind.Left)
            {
                log.Told.Remove(observation.SubjectId);
            }

            var place = Place(observation.Instance);

            if (observation.Kind is PresenceKind.Left)
                AccountForLeave(log, observation.SubjectId, place, observation.OccurredAtLocal, repeated);

            // Even when another log already reported the leave: the server ends the watch whoever says it.
            if (observation.Kind is PresenceKind.Left)
                _openWatches.Remove((observation.SubjectId, place));

            if (repeated)
                continue;

            _stoppedInstances.Remove(place);

            // Beside another client that has told of people here, this one's "already here" list
            // holds only what that one had not, so it is marked as not being the whole room.
            var beside = observation.Kind is PresenceKind.PresenceObserved
                && _clients.Any(other => other != log && other.Told.Count > 0 && IsLiveIn(other, place));

            if (observation.Kind is PresenceKind.PresenceObserved && !beside)
                ReplacedLists(place);

            observations.Add(observation with { SignedInAs = log.Tracker.LocalUserId, OtherClientHere = beside });

            if (observation.Instance.IsGroupInstance
                && log.Tracker.LocalUserId is { } account
                && !(observation.Kind is PresenceKind.Left
                    && string.Equals(observation.SubjectId, account, StringComparison.Ordinal)))
            {
                _openWatches[(account, place)] = (observation.Instance, log.Tracker.LocalDisplayName);
            }
        }
    }

    /// <summary>
    /// Somebody was reported leaving, so no client that stopped watching still has them to answer
    /// for. The first report of it also covers the other clients standing there: one that froze
    /// before logging it must not count them as left over. A leave from before a client said they
    /// were here, as a log read late may hold, is an earlier visit and leaves that client's word be.
    /// </summary>
    private void AccountForLeave(
        ClientLog log, string subject, (string World, string Instance) place, DateTime leftAt, bool repeated)
    {
        var others = repeated ? [] : _clients.Where(c => c != log && IsIn(c, place)).Select(c => c.Told);

        foreach (var told in others.Concat(_unwatched.Where(u => u.Place == place).Select(u => u.Told)))
        {
            if (told.TryGetValue(subject, out var saidAt) && saidAt <= leftAt + SameHappeningWithin)
                told.Remove(subject);
        }
    }

    /// <summary>
    /// A full "already here" list is going out, which replaces everything the PC said about this
    /// instance before: whoever the clients that stopped watching had told of is covered by it.
    /// </summary>
    private void ReplacedLists((string World, string Instance) place)
    {
        foreach (var log in _clients.Where(c => !IsLive(c) && IsIn(c, place)))
            log.Told.Clear();

        _unwatched.RemoveAll(u => u.Place == place);
    }

    private void StoppedWatching(ClientLog log, (string World, string Instance) place, bool walkedOut)
    {
        if (log.Told.Count == 0 || log.LastLineWritten is not { } lastWritten)
            return;

        _unwatched.Add(new Unwatched(
            log, place, new Dictionary<string, DateTime>(log.Told, StringComparer.Ordinal), lastWritten, walkedOut));
    }

    /// <summary>
    /// The one full "already here" list that makes good on the marked ones, sent when a client stops
    /// watching beside another and had told of somebody the ones that stay no longer have.
    /// </summary>
    /// <remarks>
    /// <para>The server only adds from a marked list, because the other client was watching and would
    /// report whoever left. A client that froze, was set aside by a relaunch or lost its connection
    /// breaks that: somebody may have left unseen, before the others arrived. The full list removes
    /// them. Nobody who is still there can be on the wrong side of it, because it is every roster the
    /// clients that stay have, and a client that was there when somebody left reports the leave.</para>
    /// <para><strong>Only when somebody is left over.</strong> A repeated list raises the server's
    /// alerts about flagged people again. And only in a group instance, the one kind a server hears
    /// about.</para>
    /// <para><strong>Never to answer for itself alone.</strong> A client that walked out and straight
    /// back, read in one go, is not made good on by its own roster: until another client is settled
    /// there the check waits, so a PC running one client does not send this list on that account.
    /// </para>
    /// <para><strong>Only once the clients that stay have caught up.</strong> Each settled one must
    /// have written more than <see cref="SameHappeningWithin"/> past the last line of every client
    /// being checked, or its log may not yet hold the newest arrival. Until then, and while none of
    /// them is settled, the check is left for a later read.</para>
    /// </remarks>
    private void ReportLeftOvers(List<ObservedPresence> observations)
    {
        foreach (var gone in _unwatched.GroupBy(u => u.Place).ToList())
        {
            var place = gone.Key;
            var staying = _clients.Where(c => IsLiveIn(c, place)).ToList();

            if (staying.Count == 0)
            {
                _unwatched.RemoveAll(u => u.Place == place);
                continue;
            }

            var settled = staying
                .Where(c => c.SawLiveLine
                    && c.LastLineWritten is { } written
                    && c.Tracker.SeenAgain(written).Count > 0)
                .OrderByDescending(c => c.LastLineWritten)
                .ToList();

            var caughtUp = gone.Max(u => u.LastWritten) + SameHappeningWithin;

            if (settled.Count == 0 || settled.Any(c => c.LastLineWritten <= caughtUp))
                continue;

            if (gone.All(u => settled.All(c => c == u.Gone)))
                continue;

            var latest = settled[0].LastLineWritten!.Value;
            var here = new Dictionary<string, (ObservedPresence Person, ClientLog SeenBy)>(StringComparer.Ordinal);

            foreach (var log in settled)
            {
                foreach (var person in log.Tracker.SeenAgain(latest))
                {
                    if (!LeftAndNotYetReadIn(log, place, person.SubjectId))
                        here.TryAdd(person.SubjectId, (person, log));
                }
            }

            var leftOver = gone.Any(u => u.Told.Keys.Any(subject => !here.ContainsKey(subject)));
            _unwatched.RemoveAll(u => u.Place == place);

            if (!leftOver || here.Count == 0)
                continue;

            var instance = here.Values.First().Person.Instance;
            if (!instance.IsGroupInstance)
                continue;

            ReplacedLists(place);
            _stoppedInstances.Remove(place);

            var speaker = settled[0];

            foreach (var (subject, (person, seenBy)) in here)
            {
                seenBy.Told[subject] = latest;
                observations.Add(person with { SignedInAs = speaker.Tracker.LocalUserId, Quiet = true });
            }

            if (speaker.Tracker.LocalUserId is { } account)
                _openWatches[(account, place)] = (instance, speaker.Tracker.LocalDisplayName);
        }
    }

    /// <summary>
    /// Whether another log has reported this person leaving and this one has not got to that line yet,
    /// so its roster still holds them.
    /// </summary>
    private bool LeftAndNotYetReadIn(ClientLog log, (string World, string Instance) place, string subject) =>
        _happenings.TryGetValue(place, out var past)
        && past.Any(h => h.Kind is PresenceKind.Left
            && string.Equals(h.SubjectId, subject, StringComparison.Ordinal)
            && !h.ReadIn.Contains(log.File)
            && (log.EnteredAt is not { } entered || h.WrittenAt >= entered - BeforeJoiningSlack)
            && log.LastLineWritten <= h.WrittenAt + SameHappeningWithin);

    /// <summary>
    /// Whether "this person is here" adds nothing: another running client in the same instance has
    /// said so, or another log has since said they left.
    /// </summary>
    private bool AlreadyKnownHere(ClientLog log, ObservedPresence observation)
    {
        var place = Place(observation.Instance);

        if (_clients.Any(other => other != log
            && IsLiveIn(other, place)
            && other.Told.ContainsKey(observation.SubjectId)))
        {
            return true;
        }

        return _happenings.TryGetValue(place, out var past)
            && past.Any(h => h.Kind is PresenceKind.Left
                && string.Equals(h.SubjectId, observation.SubjectId, StringComparison.Ordinal)
                && !string.Equals(h.ReportedFrom, log.File, StringComparison.OrdinalIgnoreCase)
                && h.WrittenAt >= observation.OccurredAtLocal);
    }

    /// <summary>
    /// Whether this happening has been reported from another client's log in the same instance. Each
    /// log claims one reported happening at most once, oldest first, so somebody who really leaves
    /// and comes back is reported each time. A happening seen for the first time is remembered.
    /// </summary>
    private bool ReadInAnotherLog(ClientLog log, ObservedPresence observation)
    {
        var place = Place(observation.Instance);
        if (!_happenings.TryGetValue(place, out var past))
        {
            past = [];
            _happenings[place] = past;
        }

        var match = past.Find(h => h.Kind == observation.Kind
            && string.Equals(h.SubjectId, observation.SubjectId, StringComparison.Ordinal)
            && string.Equals(h.AvatarName, observation.AvatarName, StringComparison.Ordinal)
            && !h.ReadIn.Contains(log.File)
            && (observation.OccurredAtLocal - h.WrittenAt).Duration() <= SameHappeningWithin
            && (log.EnteredAt is not { } entered || h.WrittenAt >= entered - BeforeJoiningSlack));

        if (match is not null)
        {
            match.ReadIn.Add(log.File);
            return true;
        }

        past.Add(new Happening(
            observation.Kind,
            observation.SubjectId,
            observation.AvatarName,
            observation.OccurredAtLocal,
            _clock.UtcNow,
            log.File));
        return false;
    }

    private void ForgetOldHappenings()
    {
        foreach (var (place, past) in _happenings.ToList())
        {
            past.RemoveAll(h => _clock.UtcNow - h.ReportedAt > HappeningsKeptFor);
            if (past.Count == 0)
                _happenings.Remove(place);
        }
    }

    /// <summary>
    /// The one report that an instance is no longer being watched, for each instance whose last
    /// client's log has stopped.
    /// </summary>
    /// <remarks>
    /// <para><strong>Once per stop.</strong> The client says the log stopped and then says nothing
    /// until it starts again. It never sends "still here" while the log is growing: a moderator's
    /// whereabouts are a by-product of what they observe, not something reported on a timer
    /// (see <c>DeviceLocations</c> on the server, which records why that was rejected).</para>
    /// <para><strong>Only a stop worth reporting.</strong> The log must have grown while this client
    /// was running, the moderator must be settled in an instance, and their own id must be known --
    /// otherwise there is no watch on the server for this to end, and no subject to name. A log set
    /// aside because VRChat was started again reports nothing.</para>
    /// <para><strong>Once per instance.</strong> A log that stops while another running client is
    /// still in the instance owes no stop report, then or later: the instance is still being watched
    /// (<c>ReportLeftOvers</c> may owe a full list in its place). Should it write again it carries
    /// on, restating nothing. When several logs for one instance
    /// have stopped, one report is made, from the one that wrote last, and it covers them all: the
    /// watch it ends is theirs too, so any of them that writes again restates who is there, one
    /// that had owed nothing included.</para>
    /// <para>Dated at VRChat's own timestamp on the last line, which is the last moment anything
    /// was actually seen, rather than two minutes later when the silence was noticed.</para>
    /// </remarks>
    private void ReportStops(List<ObservedPresence> observations)
    {
        foreach (var log in _clients.OrderByDescending(c => c.LastLineWritten))
        {
            if (log.StopSettled || !CanHaveStopped(log))
                continue;

            if (log.LastLineWritten is not { } lastWritten
                || log.Tracker.CurrentInstance is not { } instance
                || log.Tracker.LocalUserId is not { } moderator)
            {
                continue;
            }

            var place = Place(instance);
            if (_clients.Any(other => other != log && IsLiveIn(other, place)))
            {
                log.StopSettled = true;
                StoppedWatching(log, place, walkedOut: false);
                continue;
            }

            // The stop ends everything this PC said about the instance.
            _unwatched.RemoveAll(u => u.Place == place);

            // This log, and every other silent one still standing in the instance.
            foreach (var silent in _clients.Where(c => CanHaveStopped(c) && IsIn(c, place)))
            {
                silent.StopSettled = true;
                silent.StopSaid = true;
                silent.Told.Clear();
            }

            if (_stoppedInstances.Add(place))
            {
                var at = _lastThere.TryGetValue(place, out var there) && there > lastWritten ? there : lastWritten;
                observations.Add(new ObservedPresence(
                    PresenceKind.LogStopped, at, moderator, log.Tracker.LocalDisplayName, instance,
                    SignedInAs: moderator));
                ForgetWatches(place);
                ForgetStays(place);
            }
        }
    }

    /// <summary>
    /// While more than one client is running, has each one in a group instance say once per visit
    /// that it is there itself.
    /// </summary>
    /// <remarks>
    /// <para>The server holds a watch for each account, started only by a report naming it. What
    /// several clients all see is reported once, so one of them may never have reported under its own
    /// account, and when the others went the PC would have no watch there although this one stayed.</para>
    /// <para>Not passed through <c>Report</c>: it is about the client that says it, so no other log
    /// can have said it first, and it says nothing about anybody's arrival or stay. Dated at the first
    /// new line that client wrote while settled in the instance, so that its watch starts when it
    /// really began, which is no later than any other client's leave that follows.</para>
    /// <para>A log that only replayed history, or was set aside, does not count as running, so a PC
    /// with one client never says this.</para>
    /// </remarks>
    private void ReportClientsHere(List<ObservedPresence> observations)
    {
        var running = _clients.Where(c => c.SawLiveLine && IsLive(c)).ToArray();
        if (running.Length < 2)
            return;

        foreach (var log in running)
        {
            if (log.Announced
                || log.StayLiveFrom is not { } since
                || log.Tracker.LocalUserId is not { } account)
            {
                continue;
            }

            // Nothing unless the client is settled in the instance, not merely joining it.
            var itself = log.Tracker.SeenAgain(since)
                .FirstOrDefault(p => string.Equals(p.SubjectId, account, StringComparison.Ordinal));

            if (itself is null || !itself.Instance.IsGroupInstance)
                continue;

            var place = Place(itself.Instance);
            log.Announced = true;
            _stoppedInstances.Remove(place);
            _openWatches[(account, place)] = (itself.Instance, log.Tracker.LocalDisplayName);
            observations.Add(itself with { Kind = PresenceKind.ClientHere, SignedInAs = account, Quiet = true });
        }
    }

    /// <summary>
    /// Says the stop still owed for an instance an account reported from and no running client stands
    /// in any more. A restart into another account, or a client closed while a second one stayed,
    /// leaves nothing else that would ever end that account's watch. One report per instance is
    /// enough: the server ends every watch this PC has there.
    /// </summary>
    private void ReportOwedStops(List<ObservedPresence> observations)
    {
        if (_openWatches.Count == 0)
            return;

        // Set-aside logs count too: one that is still writing may be a client that is still running.
        var writing = _clients.Where(WroteRecently).ToArray();

        // A log that has not said who it is may be about to say where it is.
        if (writing.Any(c => c.Tracker.LocalUserId is null))
            return;

        foreach (var watches in _openWatches.GroupBy(w => w.Key.Place).ToList())
        {
            var place = watches.Key;
            if (_stoppedInstances.Contains(place) || writing.Any(c => IsIn(c, place)))
                continue;

            var (key, watch) = watches.First();
            var at = _lastThere.GetValueOrDefault(place);

            foreach (var standing in _clients.Where(c => IsIn(c, place)))
            {
                if (standing.LastLineWritten is { } written && written > at)
                    at = written;

                standing.StopSettled = true;
                standing.StopSaid = true;
                standing.Told.Clear();
            }

            _stoppedInstances.Add(place);
            _unwatched.RemoveAll(u => u.Place == place);
            observations.Add(new ObservedPresence(
                PresenceKind.LogStopped, at, key.Account, watch.DisplayName, watch.Instance,
                SignedInAs: key.Account, Quiet: true));
            ForgetWatches(place);
            ForgetStays(place);
        }
    }

    private void ForgetWatches((string World, string Instance) place)
    {
        foreach (var key in _openWatches.Keys.Where(k => k.Place == place).ToList())
            _openWatches.Remove(key);
    }

    /// <summary>
    /// A stop ends every watch this PC has in an instance, so any client still standing there has to
    /// say it is there again.
    /// </summary>
    private void ForgetStays((string World, string Instance) place)
    {
        foreach (var log in _clients.Where(c => IsIn(c, place)))
            log.ForgetStay();
    }

    /// <summary>Whether it grew while this client was watching, has gone silent since, and was not set aside.</summary>
    private bool CanHaveStopped(ClientLog log) => log.SawLiveLine && !log.SetAside && !IsLive(log);

    private ClientLog? Main
    {
        get
        {
            var clients = _clients;

            return clients.Where(IsLive).Order(Comparer<ClientLog>.Create(Rank)).FirstOrDefault()
                ?? Array.Find(clients, c => string.Equals(c.File, _tail.CurrentFile, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The order the main client is picked in: not desktop-only first, then the log that started first.</summary>
    private static int Rank(ClientLog first, ClientLog second)
    {
        var byDevice = first.DesktopOnly.CompareTo(second.DesktopOnly);
        if (byDevice != 0)
            return byDevice;

        var byStart = (first.FirstWritten ?? DateTime.MaxValue).CompareTo(second.FirstWritten ?? DateTime.MaxValue);
        return byStart != 0 ? byStart : StringComparer.OrdinalIgnoreCase.Compare(first.File, second.File);
    }

    private bool IsLive(ClientLog log) => !log.SetAside && WroteRecently(log);

    private bool WroteRecently(ClientLog log) =>
        log.LastLineAt is { } last && _clock.UtcNow - last <= InstanceStaleAfter;

    private bool IsLiveIn(ClientLog log, (string World, string Instance) place) => IsLive(log) && IsIn(log, place);

    private static bool IsIn(ClientLog log, (string World, string Instance) place) =>
        log.Tracker.CurrentInstance is { } instance && Place(instance) == place;

    private static (string World, string Instance) Place(InstanceLocation instance) =>
        (instance.WorldId, instance.InstanceId);
}
