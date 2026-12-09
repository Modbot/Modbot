using Modbot.Companion.CloudBackup;
using Modbot.Companion.Crash;
using Modbot.Companion.Journal;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Routing;
using Modbot.Companion.Time;
using Modbot.Core.Time;

namespace Modbot.Companion.Pipeline;

/// <summary>What one turn of the client's loop did.</summary>
/// <param name="Dropped">
/// Observations no server was entitled to hear about — a moderator's own private, friends-only and
/// public VRChat use, and any group no paired server manages.
/// </param>
public readonly record struct EngineTick(int Observed, int Routed, int Dropped, int BatchesSent);

/// <summary>
/// The whole client, assembled: read the logs once, decide who may hear about what, and report.
/// </summary>
/// <remarks>
/// <para><strong>Each log is read once, not once per server.</strong> Every running VRChat client's
/// log is followed. A moderator staffing several groups runs one Modbot client, not one per group —
/// otherwise they would have several tray icons, several updaters and several parsers on one
/// machine, for the same log files.</para>
/// <para><strong>Everything after the read is per-server and separate:</strong> its own device
/// token, its own negotiated API version, its own buffer, its own clock offset, its own pause
/// switch. One group's operator cannot see another's instances, and pausing one does not pause the
/// other.</para>
/// <para><strong>Nothing is pushed to this client.</strong> Every request is client-initiated;
/// there is no command channel from any server, so what this program does is fully described by
/// this source and nothing a server sends can change it. The one exception is a clip request for an
/// action the moderator made, answered only while "Send clips for my actions automatically" is on
/// (see ClipLinks and ClipSender).</para>
/// </remarks>
public sealed class CompanionEngine
{
    private readonly PresenceObserver _observer;
    private readonly EventRouter _router;
    private readonly IServerTimeProbe? _timeProbe;
    private readonly IModbotClock _clock;
    private readonly IObservationSink? _backup;

    /// <summary>
    /// The voice, when there is one. It hears every observation the backup hears and says only
    /// what it is set to say; it sends nothing anywhere.
    /// </summary>
    private readonly IObservationSink? _voice;

    /// <summary>
    /// The pop-up overlay and the bleep, when there is one. It hears the same observations and
    /// offers them to the two surfaces, which ask the moderator's filters; it sends nothing
    /// anywhere.
    /// </summary>
    private readonly IObservationSink? _notices;

    /// <summary>Where an observation in a group nobody manages is written down as seen, when there is one.</summary>
    private readonly SentJournal? _journal;
    private readonly Dictionary<string, DateTimeOffset> _lastClockCheck = new(StringComparer.Ordinal);

    /// <summary>How often each server's clock offset is re-measured. Not per batch.</summary>
    public static readonly TimeSpan ClockCheckInterval = TimeSpan.FromHours(2);

    public CompanionEngine(
        PresenceObserver observer,
        IModbotClock clock,
        IEnumerable<ServerConnection>? connections = null,
        IServerTimeProbe? timeProbe = null,
        IObservationSink? backup = null,
        SentJournal? journal = null,
        IObservationSink? voice = null,
        IObservationSink? notices = null)
    {
        _observer = observer;
        _backup = backup;
        _voice = voice;
        _notices = notices;
        _journal = journal;
        _clock = clock;
        _timeProbe = timeProbe;
        _router = new EventRouter();
        Connections = [];

        foreach (var connection in connections ?? [])
            Add(connection);
    }

    public List<ServerConnection> Connections { get; }

    /// <summary>
    /// Raised once per turn that saw something, with what the log completed, before anything is
    /// routed: the overlay's list for an instance no group owns is made from it.
    /// </summary>
    /// <remarks>
    /// A listener only reads. Nothing a listener does here is sent, and an observation in an
    /// instance no group owns is still dropped by the router below exactly as before.
    /// </remarks>
    public event Action<IReadOnlyList<ObservedPresence>>? Observed;

    public LogHealth LogHealth => _observer.Health;

    /// <summary>
    /// Where the moderator is standing, as the log last said, or <c>null</c> when that is not
    /// known.
    /// </summary>
    /// <remarks>
    /// <para>This is the engine's one output that is <em>not</em> about reporting. The overlay
    /// follows the moderator: whichever paired server manages this instance is the only one it
    /// reads a roster from or shows a card for. A moderator who is not in a group instance — most
    /// of anybody's VRChat use — gets a list of the people from this PC's own log, marked as not
    /// synced, and no roster, live link or heads-up is asked of any server for it.</para>
    /// <para>Nothing is transmitted to obtain this. It is the same parse of the same log lines the
    /// reporting half already made, read a second time by a different consumer.</para>
    /// </remarks>
    public InstanceLocation? CurrentInstance => _observer.CurrentInstance;

    /// <summary>
    /// Whether VRChat has written to its log lately. VRChat never logs a clean exit, so this going
    /// from true to false is as close as the companion gets to seeing it close.
    /// </summary>
    public bool LogIsLive => _observer.LogIsLive;

    /// <summary>
    /// The readable name of the world the moderator is in, or null while it is not known. Nothing
    /// is transmitted to obtain it and nothing is decided by it — it names a saved clip so the
    /// right one can be found afterwards. See <see cref="PresenceObserver.CurrentWorldName"/>.
    /// </summary>
    public string? CurrentWorldName => _observer.CurrentWorldName;

    /// <summary>The moderator's own VRChat id as the log last said, or null while unknown. See <see cref="PresenceObserver.ModeratorId"/>.</summary>
    public string? ModeratorId => _observer.ModeratorId;

    /// <summary>The moderator's own display name as the log last said it, or null while unknown.</summary>
    public string? ModeratorName => _observer.ModeratorName;

    /// <summary>Every VRChat id the running clients are signed in as. See <see cref="PresenceObserver.OwnIds"/>.</summary>
    public IReadOnlyCollection<string> OwnIds => _observer.OwnIds;

    /// <summary>
    /// Every running VRChat client and the instance each is in, the main one first. The other
    /// answers here (<see cref="CurrentInstance"/> and the rest) are the main one's. See
    /// <see cref="PresenceObserver.Clients"/>.
    /// </summary>
    public IReadOnlyList<RunningClient> Clients => _observer.Clients;

    /// <summary>
    /// Who is in the moderator's instance, with the names the log gave them. Like
    /// <see cref="CurrentInstance"/>, read by the overlay and never sent. See
    /// <see cref="PresenceObserver.PeopleHere"/>.
    /// </summary>
    public IReadOnlyList<PersonHere> PeopleHere => _observer.PeopleHere;

    /// <summary>
    /// When each person in the moderator's instance got here, as the log said. Like
    /// <see cref="CurrentInstance"/>, read by the overlay and never sent. See
    /// <see cref="InstanceSessionTracker.ArrivedAt"/>.
    /// </summary>
    public IReadOnlyDictionary<string, DateTime?> ArrivedAt => _observer.ArrivedAt;

    /// <summary>
    /// What <strong>Copy crash details</strong> puts together: the instance and the people in it as
    /// the log last described them, and the log's own <c>[Behaviour]</c> lines from the last few
    /// minutes. Read from this PC only and handed back as text; nothing is transmitted.
    /// </summary>
    /// <returns>The block to copy, or null when the log has not named an instance or written a line.</returns>
    public string? CrashDetailsText(TimeSpan utcOffset)
        => CrashDetails.Write(
            _observer.LastLoggedScene,
            RecentBehaviourLines.Read(_observer.LogFile, CrashDetails.Window),
            utcOffset);

    public void Add(ServerConnection connection)
    {
        Connections.Add(connection);
        _router.Add(connection);
    }

    /// <summary>
    /// Removes a pairing and forgets what was queued for it, so a moderator who unpairs a server
    /// leaves nothing of that group's data behind on their disk.
    /// </summary>
    public void Remove(ServerConnection connection, FileEventBuffer buffer)
    {
        Connections.Remove(connection);
        _router.Remove(connection);
        buffer.Clear();
    }

    /// <summary>
    /// One turn: read whatever VRChat has written, route it, and send anything due. Called on a
    /// timer; it does nothing when the log has not grown and no batch is due.
    /// </summary>
    public async Task<EngineTick> TickAsync(CancellationToken cancellationToken = default)
    {
        var observations = _observer.Poll();

        // Two separate flows. The Modbot Cloud backup hears about every observation, whichever
        // instance it is in, and whether or not anything is paired; the servers below hear only about
        // their own group's. Offer only queues, so it costs this turn nothing.
        // A quiet observation (see ObservedPresence.Quiet) is for the servers, not news to the user.
        IReadOnlyList<ObservedPresence> news = observations.Any(o => o.Quiet)
            ? [.. observations.Where(o => !o.Quiet)]
            : observations;
        _backup?.Offer(news);
        _voice?.Offer(news);
        _notices?.Offer(news);

        if (observations.Count > 0)
            Observed?.Invoke(observations);

        // What no server hears about still goes on the Events screen, without a group: the
        // moderator can see the companion saw it, and see that it went nowhere.
        var unmatched = _journal is null ? null : new List<ObservedPresence>();
        var dropped = _router.DispatchAll(observations, unmatched);
        foreach (var observation in unmatched ?? [])
            _journal!.RecordSeen(observation);

        var sent = 0;
        foreach (var connection in Connections)
        {
            await MaybeResyncClockAsync(connection, cancellationToken).ConfigureAwait(false);

            if (await connection.PumpAsync(cancellationToken).ConfigureAwait(false) is not null)
                sent++;
        }

        return new EngineTick(observations.Count, observations.Count - dropped, dropped, sent);
    }

    private async Task MaybeResyncClockAsync(ServerConnection connection, CancellationToken cancellationToken)
    {
        if (_timeProbe is null || connection.IsPaused || connection.State is ConnectionState.Stopped)
            return;

        if (_lastClockCheck.TryGetValue(connection.ServerId, out var last)
            && _clock.UtcNow - last < ClockCheckInterval)
        {
            return;
        }

        _lastClockCheck[connection.ServerId] = _clock.UtcNow;

        if (await _timeProbe.MeasureAsync(connection.Pairing, cancellationToken).ConfigureAwait(false) is { } sample)
            connection.ServerClock.Add(sample);
    }
}
