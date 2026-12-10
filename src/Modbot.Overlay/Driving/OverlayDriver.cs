using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Sounds;
using Modbot.Companion.Talk;
using Modbot.Companion.Time;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.Shared.HeadsUps;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Overlay.Driving;

/// <summary>What one turn of the drive loop did.</summary>
/// <param name="Drew">
/// Whether a frame was actually rasterised and uploaded. False is the healthy common case: the
/// overlay is already showing the right thing.
/// </param>
/// <param name="ContextRefreshed">Whether a roster read was attempted this tick.</param>
/// <param name="AlertShown">Whether a new alert card was raised this tick.</param>
public readonly record struct OverlayTick(bool Drew, bool ContextRefreshed, bool AlertShown);

/// <summary>
/// Told what the loop learns that somebody other than the panel wants to hear: the companion's
/// voice, and the clip saver, today.
/// </summary>
/// <remarks>
/// Told after the loop has decided, so a listener hears exactly what the panel shows — an alert
/// the loop dropped as not this instance, or as a repeat, is not passed on either.
/// </remarks>
public interface IOverlayListener
{
    /// <summary>A flagged-join alert became a card.</summary>
    void AlertShown(FlaggedJoinAlert alert);

    /// <summary>A server rejected this device's token; reads from it have stopped.</summary>
    void TokenRejected(string label);

    /// <summary>
    /// The moderator's own Ask for help was taken by the server. A teammate's never reaches this.
    /// </summary>
    void HelpAsked();

    /// <summary>
    /// Another moderator's Ask for help became a card here. Told once per ask, with the name of
    /// the moderator who placed it.
    /// </summary>
    void HelpCalled(string placedBy)
    {
    }
}

/// <summary>
/// The loop that makes the overlay run: poll one server's roster, wait on its alerts, and push a
/// screen only when the screen would look different.
/// </summary>
/// <remarks>
/// <para><strong>Draw only on change, and that is a measurement rather than a preference.</strong>
/// An OpenVR overlay texture is submitted once and re-projected by the compositor at the headset's
/// own rate with the application uninvolved, so the cost that matters is per <em>change</em> — a
/// roster row, an alert, a freshness label ticking over — not per frame. A full 1024×1024 frame
/// costs about 1.3 ms end to end, which is affordable a few times a minute and wasteful ninety
/// times a second. This loop shares a machine with a game that wants every core and every spare
/// gigabyte, so a tick that would change nothing does nothing.</para>
/// <para><strong>It renders from the local cache and never from a live request.</strong> The reads
/// here fill the cache; the screen is built from whatever the cache holds, including when that is
/// old or when the server cannot be reached at all. The overlay's highest-value moment is a
/// flagged user arriving, which is also the moment the network is most likely to be hurting, so an
/// overlay that blanks in that window is backwards. Staleness is shown rather than hidden.</para>
/// <para><strong>The overlay follows the instance.</strong> With several servers paired, exactly
/// one of them manages the instance the moderator is standing in, and that is the only one this
/// loop reads a roster from, follows live, or shows. A moderator in a public, friends-only or
/// private instance, which is most of anybody's VRChat use, or in an instance of a group no paired
/// server manages, gets lists made from this PC's own copy of VRChat's log and marked as not synced
/// with the group. No roster or live read is made for it and nothing about that instance (its
/// number or its world) is sent: the one request that can go to a server there is the profile read
/// for a person the moderator taps, which names that person and nothing else. A moderator with no
/// server paired at all sees the idle screen, and nothing is contacted.</para>
/// <para><strong>Nothing here can be commanded.</strong> Every request is client-initiated, and
/// what comes back is data to display. There is no endpoint that tells this loop to do anything.</para>
/// </remarks>
public sealed class OverlayDriver : IDisposable
{
    /// <summary>
    /// How often the roster is re-read. Instance populations turn over in minutes, and this is
    /// also what the freshness label is measured against.
    /// </summary>
    public static readonly TimeSpan ContextRefreshInterval = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long an alert card stays up before clearing itself.
    /// </summary>
    /// <remarks>
    /// Alerts must be dismissible and rate-limited: an overlay that interrupts constantly gets
    /// disabled, and a disabled overlay notifies nobody. A card that never leaves is the same
    /// failure arriving slowly.
    /// </remarks>
    public static readonly TimeSpan AlertDwell = TimeSpan.FromSeconds(25);

    /// <summary>
    /// How long before the same person can raise another card.
    /// </summary>
    /// <remarks>
    /// Somebody rejoining repeatedly — which is exactly what a person being kicked does — would
    /// otherwise produce a card every time, turning the one channel that must not become noise
    /// into noise.
    /// </remarks>
    public static readonly TimeSpan AlertCooldown = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many live events the Events screen keeps. More than fits the panel, so scrolling has
    /// somewhere to go, and far less than a session's worth: this is what just happened, not a
    /// record. The record is the server's audit log.
    /// </summary>
    public const int MostEventsKept = 50;

    private readonly IOverlayReadClient _reads;
    private readonly ILiveSocketFactory? _sockets;
    private readonly IModbotClock _clock;
    private readonly IOverlayListener? _listener;
    private readonly PopUps? _popUps;
    private readonly IHeadsUpClient? _headsUpClient;
    private readonly IProblemAvatarClient? _avatarClient;
    private readonly List<Server> _servers = [];
    private readonly Dictionary<string, DateTimeOffset> _lastAlerted = new(StringComparer.Ordinal);

    // What belongs to the shown instance, and what is held for the other instances a running
    // client is in, so that going back to one finds it as it was left. With no instance shown,
    // _state is a spare one that is kept nowhere.
    private readonly Dictionary<InstanceLocation, InstanceState> _states = [];
    private InstanceState _state;

    // The instances the running clients were in when last told.
    private HashSet<InstanceLocation> _live = [];

    // Counted up every time another instance is shown, so that an answer asked for before then
    // can be told apart and dropped.
    private int _shownChanges;

    // When the moderator started looking at the shown instance, where they came to it with another
    // client in play; null for one moderator walking from place to place. A link that was closed or
    // pointed elsewhere carries on from where it was, so the server then sends what happened in
    // between, and that is not news.
    private DateTimeOffset? _lookingSince;

    // How much older than that an event may be and still count as news: the log is read, and the
    // loop told, a moment after the fact, and this PC's clock need not agree with the server's.
    private static readonly TimeSpan LateAllowance = TimeSpan.FromMinutes(1);

    private KnownPeople _known => _state.Known;

    private RecentLeavers _leavers => _state.Leavers;

    private Dictionary<string, DateTimeOffset?> _arrivedSeen => _state.ArrivedSeen;

    private List<LiveEvent> _events => _state.Events;

    private HashSet<LiveEvent> _testRows => _state.TestRows;

    // Who joined, left or was already here in an instance no paired server manages, as this PC's own log
    // said, newest first. It is the Audit Log there, where no server has anything to say. Each is
    // tagged with its instance, because the log is read a moment before the driver is told which
    // instance the moderator is in. Held in memory only, and never sent.
    private readonly List<LiveEvent> _localEvents = [];
    private int _localEventNumber;

    // The server that managed the last group instance the moderator stood in this run. Where a
    // person's card is asked for in an instance no paired server manages, so the answer is that group's own
    // view of them. With none, the first paired server is asked.
    private Server? _lastGroupServer;

    private InstanceLocation? _instance;

    // Every running VRChat client as last told, main first, and the log file of the one chosen to be
    // shown. With none chosen the first is shown.
    private IReadOnlyList<RunningClient> _clients = [];
    private string? _chosenClient;
    private FlaggedJoinAlert? _showing;
    private DateTimeOffset? _showingSince;

    // What a tap on the panel opened: a person's card, which screen is showing, and how far the
    // roster is scrolled.
    private UserSummary? _person;
    private string? _personWanted;

    // Why the last Mark avatar on the open card was refused, in words, or null.
    private string? _avatarProblem;

    // The group's rules as the server last listed them, the one a tap opened, and why the last read failed.
    private IReadOnlyList<RuleItem>? _rules;
    private RuleItem? _openRule;
    private string? _rulesProblem;
    private int _rosterSkip;
    private int _eventSkip;

    // Which list each is: counted up whenever the list goes back to its top (another instance, other
    // filters), so a panel that scrolls by pixels knows to go back to the top as well.
    private int _rosterListId;
    private int _eventListId;
    private readonly Func<string, StandingReport?>? _standing;

    private OverlayPage _page = OverlayPage.Instance;

    // The screen the open person was opened from, which Back goes to. The roster or the events list.
    private OverlayPage _personFrom = OverlayPage.Instance;

    // What each list is cut down to. Kept apart, so neither list looks empty for a reason set on
    // the other, and gone with the instance.
    private ListFilters _rosterFilters = ListFilters.None;
    private ListFilters _eventFilters = ListFilters.None;

    // The heads-up being written, if one is.
    private HeadsUpDraft? _draft;

    // The Find box: whether it is open, what is typed in it, the people it found, whether the
    // server has answered, and a count that makes an answer to an earlier search go unheard.
    private bool _findOpen;
    private string _findText = "";
    private IReadOnlyList<FoundPerson> _findMatches = [];
    private bool _findDone;
    private int _findVersion;

    // The search the server has yet to be asked, and when. Each change to the box moves the time
    // on, so a name typed letter by letter is asked once, after the typing stops.
    private string? _findAskTerm;
    private DateTimeOffset _findAskAt;

    /// <summary>How long the Find box waits after the last change before it asks the server.</summary>
    public static readonly TimeSpan FindPause = TimeSpan.FromMilliseconds(300);

    private HashSet<string> _headsUpsTold => _state.HeadsUpsTold;

    /// <summary>Reads VRChat's timestamps, which carry no zone, as instants on this PC's clock.</summary>
    private readonly LogTimestampConverter _timestamps = new();

    /// <summary>
    /// What the Save a clip control on the panel says, and whether it can be pressed. Set by the
    /// companion, which is the half that owns the recorder; the overlay never works it out itself
    /// and has no recorder to ask.
    /// </summary>
    /// <remarks>
    /// Hidden until the companion says otherwise, so a build with nothing wired to this — and a
    /// moderator who has never switched Clips on — gets no control at all.
    /// </remarks>
    public ClipButton Clips { get; set; } = ClipButton.None;

    /// <summary>
    /// Save a clip was pressed on either panel.
    /// </summary>
    /// <remarks>
    /// The loop does not save anything. It says that a moderator asked, and the companion — which
    /// owns the recorder, the folder and the limit on it — decides what happens. Nothing here
    /// reaches a server, and no server can raise this.
    /// </remarks>
    public event Action? SaveClipAsked;

    /// <summary>
    /// What the row of Talk buttons on the panel says. Set by the companion, which owns the
    /// controller; the overlay never works it out itself. Hidden until the companion says otherwise.
    /// </summary>
    public TalkRow Talk { get; set; }

    /// <summary>
    /// One of the Talk buttons was pressed on either panel. The loop presses nothing: this is the
    /// companion's to act on, the way Save a clip is.
    /// </summary>
    public event Action<TalkButton>? TalkAsked;

    /// <summary>
    /// Open in Modbot was pressed on a person's card, on either panel. The address is the paired
    /// server's own page for that person. The loop opens nothing: the browser is the companion's.
    /// </summary>
    public event Action<Uri>? OpenPageAsked;

    /// <summary>
    /// Copy name was pressed on a person's card, on either panel. The loop touches no clipboard: it
    /// hands over the name exactly as the card has it, and the clipboard is the companion's.
    /// </summary>
    public event Action<string>? CopyTextAsked;

    /// <summary>
    /// Put in chat was pressed on an open rule, on either panel. The loop types nothing: it hands over the
    /// rule's title exactly as the rule has it, and the way into VRChat's chat box is the companion's.
    /// </summary>
    public event Action<string>? ChatTextAsked;

    /// <param name="listener">Told when an alert becomes a card and when a server rejects the token. Optional.</param>
    /// <param name="sockets">
    /// Opens the live WebSocket. Null means the link only ever long-polls, which is what the tests
    /// use and what a build without a socket would do.
    /// </param>
    /// <param name="popUps">
    /// The notification overlay's stack, when there is one. The loop puts a pop-up up for a
    /// flagged arrival, a heads-up and a Modbot fault; everything else stays on the main panel.
    /// </param>
    /// <param name="headsUps">
    /// Places and clears heads-ups. Null leaves the panel able to show them and not to place or
    /// clear one, which is what the tests that are not about them get.
    /// </param>
    /// <param name="avatars">
    /// Marks a person's avatar as a problem avatar from their card. Null leaves the card without the
    /// button, which is what the tests that are not about it get.
    /// </param>
    /// <param name="standing">
    /// The last standing read for a server, by its id, or null when nothing has been read. Null leaves the
    /// Standing tab empty, which is what the tests that are not about it get.
    /// </param>
    public OverlayDriver(
        IOverlayPresenter presenter,
        IOverlayReadClient reads,
        IModbotClock clock,
        IOverlayListener? listener = null,
        ILiveSocketFactory? sockets = null,
        PopUps? popUps = null,
        IHeadsUpClient? headsUps = null,
        IProblemAvatarClient? avatars = null,
        Func<string, StandingReport?>? standing = null)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        Presenter = presenter;
        _reads = reads;
        _clock = clock;
        _listener = listener;
        _sockets = sockets;
        _popUps = popUps;
        _headsUpClient = headsUps;
        _avatarClient = avatars;
        _standing = standing;
        _state = new InstanceState(clock);
    }

    /// <summary>
    /// Where the screen goes. Swapped when the main panel is switched on or off, because the loop
    /// keeps running for the notification overlay either way (<see cref="NoPanel"/>).
    /// </summary>
    public IOverlayPresenter Presenter { get; set; }

    /// <summary>Adds a paired server the overlay may speak for.</summary>
    /// <param name="label">
    /// What to call this community on the panel, so somebody seeing a flag knows whose flag it is:
    /// the group's name, falling back to the server's address
    /// (<see cref="ServerPairing.OverlayLabel"/>). It used to be handed the pairing's local id,
    /// which is in practice the server's hostname — a panel saying a Railway address where it
    /// should have said the group.
    /// </param>
    public void Add(ServerPairing pairing, string label)
    {
        ArgumentNullException.ThrowIfNull(pairing);

        _servers.Add(new Server
        {
            Pairing = pairing,
            Label = label,
            Cache = new OverlayCache(_clock),
            Link = new LiveLink(_sockets, _reads, _clock, pairing),
        });
    }

    public void Remove(string serverId)
    {
        if (_servers.FirstOrDefault(s => s.Pairing.ServerId == serverId) is not { } server)
            return;

        // Its cached roster goes with it. Group context is the operator's data, not the
        // moderator's, and it has no business outliving the pairing.
        server.Cache.Clear();
        server.Link.Dispose();
        _servers.Remove(server);

        if (ReferenceEquals(_lastGroupServer, server))
            _lastGroupServer = null;

        // And what it said about each person. Only one server covers an instance, but forgetting
        // everyone costs nothing: the next roster read notes them again. What is held for the
        // instances not shown goes whole.
        _state.ForgetPeople();

        foreach (var held in _states.Where(pair => !ReferenceEquals(pair.Value, _state)).Select(pair => pair.Key).ToList())
            _states.Remove(held);
    }

    /// <summary>Each paired server's live link, in one word, for the Servers card.</summary>
    public IReadOnlyDictionary<string, string> LiveWords()
        => _servers.ToDictionary(s => s.Pairing.ServerId, s => s.Link.Word, StringComparer.Ordinal);

    /// <summary>
    /// Tells the loop which instance the moderator is in, as the log reader last understood it.
    /// </summary>
    public void EnteredInstance(InstanceLocation? instance)
    {
        _clients = [];
        _chosenClient = null;
        MoveTo(instance, instance is null ? [] : [instance]);
    }

    /// <summary>
    /// Tells the loop about every running VRChat client, main first. The panel follows the chosen one,
    /// or the first while none is chosen, and shows no instance while that one is between worlds.
    /// </summary>
    public void FollowClients(IReadOnlyList<RunningClient> clients)
    {
        ArgumentNullException.ThrowIfNull(clients);

        _clients = [.. clients];

        if (!_clients.Any(c => c.LogFile == _chosenClient))
            _chosenClient = null;

        ApplyShownClient();
    }

    /// <summary>
    /// Shows the instance of the client with this log file, and keeps following that client as it
    /// moves. A client that is not running, or is in no instance, changes nothing.
    /// </summary>
    public void ChooseInstance(string client)
    {
        if (!_clients.Any(c => c.LogFile == client && c.Instance is not null))
            return;

        _chosenClient = client;

        // A choice can land before the loop has heard where the clients are now, while the log's
        // rows for where one has just gone are already in. Nobody has left an instance by being
        // chosen between, so nothing held is dropped here.
        ApplyShownClient(dropGone: false);
    }

    private RunningClient? ShownClient()
        => _clients.FirstOrDefault(c => c.LogFile == _chosenClient) ?? (_clients.Count > 0 ? _clients[0] : null);

    private void ApplyShownClient(bool dropGone = true)
    {
        var shown = ShownClient();

        MoveTo(shown?.Instance, [.. _clients.Select(c => c.Instance).OfType<InstanceLocation>().Distinct()], dropGone);

        ArrivedAt = shown?.ArrivedAt;
        ModeratorId = shown?.ModeratorId;
        PeopleHere = shown?.People;

        NoteWhoLeftElsewhere();
    }

    /// <summary>
    /// Keeps who has just left up to date for the instances not shown that this PC's log is the
    /// only word on. One a paired server manages waits until it is shown: nothing is read from a
    /// server for it until then.
    /// </summary>
    private void NoteWhoLeftElsewhere()
    {
        if (SyncServer() is null)
            return;

        foreach (var group in _clients.Where(c => c.Instance is not null).GroupBy(c => c.Instance!))
        {
            var instance = group.Key;

            if (Equals(instance, _instance) || (instance.GroupId is { } groupId && Manages(groupId)))
                continue;

            StateOf(instance).NoteHere(LocalMembers(group.First().People), _clock.UtcNow);
        }
    }

    private InstanceState StateOf(InstanceLocation instance)
    {
        if (!_states.TryGetValue(instance, out var state))
            _states[instance] = state = new InstanceState(_clock);

        return state;
    }

    /// <summary>
    /// The instances there are to choose between, in the order of the clients, or null while there are
    /// fewer than two. While the shown client is in none and another client is in one, even a single
    /// entry is offered, because choosing it is the only way to that instance.
    /// </summary>
    private IReadOnlyList<InstanceChoice>? InstanceChoices()
    {
        var shown = ShownClient();

        var entries = _clients
            .Where(c => c.Instance is not null)
            .GroupBy(c => c.Instance!)
            .Select(group =>
            {
                var client = group.FirstOrDefault(c => c.LogFile == shown?.LogFile) ?? group.First();
                var name = CleanLabel(client.WorldName);

                return (
                    Client: client.LogFile,
                    Instance: group.Key,
                    Name: name.Length > 0 ? name : CleanLabel(group.Key.WorldId));
            })
            .ToList();

        // With nothing shown, every entry is another client's.
        var onlyWayThere = _instance is null && _clients.Count > 1 && entries.Count > 0;

        if (entries.Count < 2 && !onlyWayThere)
            return null;

        return [.. entries.Select(entry => new InstanceChoice(
            entry.Client,
            entry.Name,
            Equals(entry.Instance, _instance),
            entries.Count(other => other.Name == entry.Name) > 1
                ? CleanLabel(entry.Instance.InstanceId, LongestInstanceNumber)
                : null))];
    }

    private const int LongestWorldName = 64;
    private const int LongestInstanceNumber = 32;

    /// <summary>
    /// Text out of a log, made safe to draw: no control or formatting characters, which can reorder or
    /// hide what is around them, and no longer than <paramref name="longest"/>.
    /// </summary>
    private static string CleanLabel(string? text, int longest = LongestWorldName)
    {
        var clean = new System.Text.StringBuilder();

        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            if (System.Text.Rune.IsControl(rune)
                || System.Text.Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format)
                continue;

            if (clean.Length + rune.Utf16SequenceLength > longest)
                break;

            clean.Append(rune.ToString());
        }

        return clean.ToString().Trim();
    }

    /// <param name="shown">The instance the panel is to show, or null for none.</param>
    /// <param name="live">Every instance a running client is in.</param>
    private void MoveTo(InstanceLocation? shown, IReadOnlyCollection<InstanceLocation> live, bool dropGone = true)
    {
        var previous = _instance;
        var changed = !Equals(previous, shown);

        if (!changed && _live.SetEquals(live))
            return;

        var wasLive = _live;
        _live = [.. live];

        // What is held about an instance no client is in any more goes. What this PC's log said
        // about the one about to be shown stays even before a client is told to be in it: the log
        // is read a moment before this is told where the moderator is, and the people who were
        // already here are in what it just said.
        var held = new HashSet<InstanceLocation>(_live);
        if (shown is not null)
            held.Add(shown);

        if (dropGone)
        {
            _localEvents.RemoveAll(e => !held.Any(instance => IsIn(instance, e.InstanceId, e.WorldId)));

            foreach (var gone in _states.Keys.Where(instance => !held.Contains(instance)).ToList())
                _states.Remove(gone);
        }

        if (!changed)
            return;

        // Whether a client other than the one being followed is in an instance, before or after.
        // With none, this is one moderator walking from one place to the next.
        var othersLive = wasLive.Any(instance => !Equals(instance, previous))
            || _live.Any(instance => !Equals(instance, shown));

        _instance = shown;
        _shownChanges++;
        // The same while several clients run, even with all of them between worlds: the next one to
        // arrive brings what its link had missed, and some of that has been told already.
        _lookingSince = othersLive || _clients.Count > 1 ? _clock.UtcNow : null;
        _state = shown is null ? new InstanceState(_clock) : StateOf(shown);

        // A list of who was here that long ago says nothing about who has just left.
        if (_state.LeaversNotedAt is { } noted && _clock.UtcNow - noted >= RecentLeavers.Stay)
            _state.Leavers.Forget();

        // The roster of the instance now shown is due at once.
        if (Current() is { } next)
            next.LastContextAttempt = null;

        // A card about the instance you just left is worse than no card. Leaving clears it, and
        // so does an open person card, the screen, the filters and the scroll position:
        // another instance, another list.
        _showing = null;
        _showingSince = null;
        _person = null;
        _personWanted = null;
        _avatarProblem = null;
        _rules = null;
        _openRule = null;
        _rulesProblem = null;
        _rosterSkip = 0;
        _eventSkip = 0;
        _rosterListId++;
        _eventListId++;
        _page = OverlayPage.Instance;
        _personFrom = OverlayPage.Instance;
        _rosterFilters = ListFilters.None;
        _eventFilters = ListFilters.None;
        _draft = null;
        ClearFind(closeBox: true);

        // Pop-ups about another live instance still stand.
        if (!othersLive)
        {
            _popUps?.ClearAll();

            foreach (var server in _servers)
                server.ProblemShown = null;
        }
    }

    private static bool IsIn(InstanceLocation instance, string? instanceId, string? worldId)
        => string.Equals(instanceId, instance.InstanceId, StringComparison.Ordinal)
            && (worldId is null || string.Equals(worldId, instance.WorldId, StringComparison.Ordinal));

    /// <summary>The moderator waved the card away. It does not come back.</summary>
    public void Dismiss()
    {
        _showing = null;
        _showingSince = null;
    }

    /// <summary>The person card that is open, or null.</summary>
    public UserSummary? Person => _person;

    /// <summary>The rule that is open, or null.</summary>
    public RuleItem? OpenRule => _openRule;

    /// <summary>The group's rules as last read, or null while none have been.</summary>
    public IReadOnlyList<RuleItem>? Rules => _rules;

    /// <summary>How many roster rows are scrolled past.</summary>
    public int RosterSkip => _rosterSkip;

    /// <summary>How many Audit Log rows are scrolled past.</summary>
    public int EventSkip => _eventSkip;

    /// <summary>Which screen the main panel is on.</summary>
    public OverlayPage Page => _page;

    /// <summary>What the live link has heard here, newest first.</summary>
    public IReadOnlyList<LiveEvent> Events => _events;

    /// <summary>What the Instance list is cut down to.</summary>
    public ListFilters RosterFilters => _rosterFilters;

    /// <summary>What the Audit Log is cut down to.</summary>
    public ListFilters EventFilters => _eventFilters;

    /// <summary>The heads-up being written, or null.</summary>
    public HeadsUpDraft? Draft => _draft;

    /// <summary>
    /// The words of the heads-up being written, as typed on SteamVR's keyboard or the desktop
    /// window. Cut at the longest a heads-up may be; nothing is sent until Place.
    /// </summary>
    public void SetHeadsUpText(string? text)
    {
        if (_draft is not { Sending: false } draft)
            return;

        var typed = text ?? string.Empty;
        if (typed.Length > HeadsUpRules.MaxTextLength)
            typed = typed[..HeadsUpRules.MaxTextLength];

        _draft = draft with { Text = typed, Problem = null };
    }

    /// <summary>
    /// When each person in the moderator's instance got here, as this PC's copy of VRChat's log
    /// says: VRChat's own timestamp, or null for somebody who was already here when the moderator
    /// arrived. Set by the companion, which reads the log; the overlay has no log of its own.
    /// </summary>
    /// <remarks>
    /// Read, never sent. It puts a join time on each roster row and is what the Joined filter
    /// measures, and nothing else.
    /// </remarks>
    public IReadOnlyDictionary<string, DateTime?>? ArrivedAt { get; set; }

    /// <summary>
    /// The moderator's own VRChat id as the log reading last said, or null while it is not known.
    /// Their entry in <see cref="ArrivedAt"/> is when they got into the instance, which is how long
    /// somebody who was already here has been here at the least.
    /// </summary>
    /// <remarks>Read, never sent. Set by the companion with <see cref="ArrivedAt"/>.</remarks>
    public string? ModeratorId { get; set; }

    /// <summary>
    /// When the moderator got into the instance, as an instant, or null when the log has no record of it
    /// (the overlay was switched on after they arrived, or the id is not known yet). Never guessed.
    /// </summary>
    private DateTimeOffset? ModeratorArrived()
        => ModeratorId is { } id && ArrivedAt is { } arrived && arrived.TryGetValue(id, out var at) && at is { } local
            ? _timestamps.ToInstant(local)
            : null;

    /// <summary>
    /// Who is in the moderator's instance, with the names VRChat's log gave them. Set by the
    /// companion, which reads the log, and the only source of the Instance list in an instance no
    /// group owns.
    /// </summary>
    /// <remarks>
    /// Read, never sent. It carries ids and names and nothing else: no rank, flags or standing,
    /// which only a group's server knows.
    /// </remarks>
    public IReadOnlyList<PersonHere>? PeopleHere { get; set; }

    /// <summary>
    /// Takes what the log completed this turn. Who joined, left or was already here in an
    /// instance no paired server manages becomes a row on the Audit Log there; everything else is
    /// ignored, because the Audit Log of an instance a paired server manages comes from that server.
    /// </summary>
    /// <remarks>
    /// <para>Made from what the log said and nothing a server did, and not sent anywhere. A change
    /// of avatar and the log going quiet are not rows.</para>
    /// <para>The log can state who is here a second time, when it has stopped and started again.
    /// Somebody already listed as here or as having joined, and not since gone, is not listed as
    /// already here again.</para>
    /// </remarks>
    public void NoteObserved(IReadOnlyList<ObservedPresence> observed)
    {
        ArgumentNullException.ThrowIfNull(observed);

        foreach (var seen in observed)
        {
            if (seen.Instance.GroupId is { } groupId && Manages(groupId))
                continue;

            var kind = seen.Kind switch
            {
                PresenceKind.Joined => LiveEventKinds.PersonJoined,
                PresenceKind.PresenceObserved => LiveEventKinds.PersonHere,
                PresenceKind.Left => LiveEventKinds.PersonLeft,
                _ => null,
            };

            if (kind is null)
                continue;

            if (kind == LiveEventKinds.PersonHere
                && _localEvents.FirstOrDefault(e => string.Equals(e.Person?.SubjectId, seen.SubjectId, StringComparison.Ordinal)
                    && string.Equals(e.InstanceId, seen.Instance.InstanceId, StringComparison.Ordinal)
                    && string.Equals(e.WorldId, seen.Instance.WorldId, StringComparison.Ordinal)) is { Kind: not LiveEventKinds.PersonLeft })
            {
                continue;
            }

            _localEvents.Insert(0, new LiveEvent(
                "log-" + ++_localEventNumber,
                string.Empty,
                kind,
                _timestamps.ToInstant(seen.OccurredAtLocal),
                seen.Instance.InstanceId,
                new LivePerson(seen.SubjectId, seen.DisplayName, null, RosterStanding.Ordinary, 0, []),
                Flagged: false,
                Reason: null,
                ByThisDevice: true,
                WorldId: seen.Instance.WorldId));
        }

        // Counted for each instance on its own, newest first, so that a second VRChat client in a
        // busy instance cannot push the rows of the one being shown off the list.
        var kept = new Dictionary<(string? World, string? Instance), int>();
        _localEvents.RemoveAll(e =>
        {
            var key = (e.WorldId, e.InstanceId);
            return (kept[key] = kept.GetValueOrDefault(key) + 1) > MostEventsKept;
        });
    }

    /// <summary>
    /// The name a list is searched for, as typed on SteamVR's keyboard or the desktop window.
    /// Blank clears it. The list goes back to its top, because the rows above are different rows.
    /// </summary>
    public void SetName(OverlayPage list, string? name)
    {
        var clean = ListFilters.CleanName(name);
        Change(list, filters => filters with { Name = clean });
    }

    /// <summary>Whether the Find box is open.</summary>
    public bool FindOpen => _findOpen;

    /// <summary>What is typed in the Find box.</summary>
    public string FindText => _findText;

    /// <summary>The people the Find box found, best first, at most five.</summary>
    public IReadOnlyList<FoundPerson> FoundPeople => _findMatches;

    /// <summary>False while the server's answer to the last search is still on its way.</summary>
    public bool FindDone => _findDone;

    /// <summary>
    /// What the Find box is searched for, as typed on SteamVR's keyboard or the desktop window, or
    /// spoken. The people seen here tonight are matched at once; the server's records are asked
    /// for the rest, and an answer to an earlier search is dropped. Blank clears the box.
    /// </summary>
    public void SetFind(string? text)
    {
        var typed = text ?? "";
        var term = typed.Trim();
        _findText = typed;
        _findVersion++;
        _findAskTerm = null;

        if (term.Length == 0)
        {
            _findMatches = [];
            _findDone = false;
            return;
        }

        _findOpen = true;
        var server = Current() ?? (NotSynced ? SyncServer() : null);
        _findMatches = Matched(term, []);
        _findDone = server is null;

        // The server is asked on the next turn after the pause, not now: the desktop box sends
        // every key, and nine letters are one search, not nine.
        if (server is not null)
        {
            _findAskTerm = term;
            _findAskAt = _clock.UtcNow + FindPause;
        }
    }

    /// <summary>Asks the server for the search that has waited out the pause, if one has.</summary>
    private void AskFindIfDue()
    {
        if (_findAskTerm is not { } term || _clock.UtcNow < _findAskAt)
            return;

        _findAskTerm = null;
        var server = Current() ?? (NotSynced ? SyncServer() : null);

        if (server is null)
        {
            _findDone = true;
            return;
        }

        _ = FindAsync(server, term, _findVersion);
    }

    private void ClearFind(bool closeBox)
    {
        _findVersion++;
        _findAskTerm = null;
        _findText = "";
        _findMatches = [];
        _findDone = false;

        if (closeBox)
            _findOpen = false;
    }

    private IReadOnlyList<FoundPerson> Matched(string term, IEnumerable<FoundPerson> fromServer)
        => FindMatches.Combine(term, SeenTonight(), fromServer);

    /// <summary>Everybody this client knows from the instance it is in, as the Find box lists them.</summary>
    private IEnumerable<FoundPerson> SeenTonight()
    {
        var seen = new List<FoundPerson>();

        if (RosterHere() is { } context)
            seen.AddRange(context.Members.Select(m => new FoundPerson(m.SubjectId, m.DisplayName)));

        seen.AddRange(_leavers.Current().Select(l => new FoundPerson(l.Member.SubjectId, l.Member.DisplayName)));

        foreach (var person in (NotSynced ? _localEvents : _events).Select(e => e.Person))
        {
            if (person is not null)
                seen.Add(new FoundPerson(person.SubjectId, person.DisplayName));
        }

        seen.AddRange(LocalMembers().Select(m => new FoundPerson(m.SubjectId, m.DisplayName)));
        return seen;
    }

    private async Task FindAsync(Server server, string term, int version)
    {
        IReadOnlyList<FoundPerson> fromServer = [];

        try
        {
            var read = await _reads.FindPeopleAsync(server.Pairing, term, FindMatches.Limit, CancellationToken.None);
            if (read.Outcome == ReadOutcome.Fetched && read.Value is { } found)
                fromServer = [.. found.People.Where(p => !TestPeople.IsTest(p.SubjectId))];
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
        }

        if (version != _findVersion)
            return;

        _findMatches = Matched(term, fromServer);
        _findDone = true;
    }

    private void Change(OverlayPage list, Func<ListFilters, ListFilters> change)
    {
        if (list is OverlayPage.Events)
        {
            var before = _eventFilters;
            _eventFilters = change(_eventFilters);

            if (before.Picks != _eventFilters.Picks)
            {
                _eventSkip = 0;
                _eventListId++;
            }
        }
        else
        {
            var before = _rosterFilters;
            _rosterFilters = change(_rosterFilters);

            if (before.Picks != _rosterFilters.Picks)
            {
                _rosterSkip = 0;
                _rosterListId++;
            }
        }
    }

    /// <summary>
    /// A tap on a list's filter row: open or close a filter, take a choice, or clear the lot.
    /// </summary>
    private void Filter(OverlayTarget target)
    {
        switch (target)
        {
            // Closing takes any open choices with it, so the list is in view again.
            case OverlayTarget.FiltersToggle toggle:
                Change(toggle.List, filters => filters.IsExpanded ? filters with { Open = null, Shown = false } : filters with { Shown = true });
                break;

            case OverlayTarget.Filter chip:
                Change(chip.List, filters => filters with { Open = filters.Open == chip.Part ? null : chip.Part, Shown = true });
                break;

            // The filters stay as open as they were; only what they pick goes back.
            case OverlayTarget.ClearFilters clear:
                Change(clear.List, filters => ListFilters.None with { Shown = filters.IsExpanded });
                break;

            case OverlayTarget.Pick pick:
                Change(pick.List, filters => Picked(filters, pick));
                break;
        }
    }

    /// <summary>
    /// A choice taken. One-choice filters close once it is taken, so the list is in view again;
    /// rank and kind stay open for the next tick.
    /// </summary>
    private static ListFilters Picked(ListFilters filters, OverlayTarget.Pick pick) => pick.Part switch
    {
        FilterPart.Who when Enum.IsDefined((Who)pick.Choice) => filters with { Who = (Who)pick.Choice, Open = null },
        FilterPart.EighteenPlus when Enum.IsDefined((EighteenPlusPick)pick.Choice) => filters with { EighteenPlus = (EighteenPlusPick)pick.Choice, Open = null },
        FilterPart.Time when Enum.IsDefined((TimeWindow)pick.Choice) => filters with { Time = (TimeWindow)pick.Choice, Open = null },
        FilterPart.Sort when Enum.IsDefined((RosterOrder)pick.Choice) => filters with { Order = (RosterOrder)pick.Choice, Open = null },
        FilterPart.Rank => filters with { Ranks = filters.Ranks.Toggle(pick.Choice < 0 ? null : (TrustRank)pick.Choice) },
        FilterPart.Kind when pick.Choice >= 0 && pick.Choice < KindPick.Offered.Count
            => filters with { Kinds = filters.Kinds.Toggle(KindPick.Offered[pick.Choice]) },
        FilterPart.Name => filters with { Name = null, Open = null },
        _ => filters,
    };

    /// <summary>Shows one of the panel's screens, as a tab does.</summary>
    public void GoTo(OverlayPage page)
    {
        // The Person screen with nobody open is a blank card. Asking for it shows the roster. A rule with
        // none open shows the rules.
        _page = page switch
        {
            OverlayPage.Person when _person is null => OverlayPage.Instance,
            OverlayPage.Rule when _openRule is null => OverlayPage.Rules,
            _ => page,
        };

        // Read each time the tab is opened; nothing polls.
        if (page is OverlayPage.Rules)
            _ = LoadRulesAsync();
    }

    /// <summary>
    /// A tap on the panel. The alert card dismisses, a tab shows that screen, a roster or event
    /// row opens that person, Back returns to the screen the person was opened from (the person
    /// stays open as a tab), Refresh reads that person again, Open in Modbot and Copy name ask the
    /// companion to open that person's page and to copy their name, and Save a clip asks the
    /// companion to keep the last few minutes.
    /// </summary>
    public void Tap(OverlayTarget? target)
    {
        switch (target)
        {
            case OverlayTarget.DismissAlert:
                Dismiss();
                break;

            // Only while something is actually being kept. A tap that arrived from a stale frame,
            // drawn a moment before VRChat closed, must not look like it saved anything.
            case OverlayTarget.SaveClip when Clips.CanPress:
                SaveClipAsked?.Invoke();
                break;
            case OverlayTarget.Talk talk when Talk.IsVisible:
                TalkAsked?.Invoke(talk.Button);
                break;
            case OverlayTarget.GoTo tab:
                GoTo(tab.Page);
                break;
            case OverlayTarget.ShowInstance instance:
                ChooseInstance(instance.Client);
                break;
            case OverlayTarget.Person person:
                _ = OpenPersonAsync(person.SubjectId);
                break;
            case OverlayTarget.RefreshPerson when _person is { } open:
                _ = OpenPersonAsync(open.SubjectId);
                break;
            case OverlayTarget.BackFromPerson:
                _page = _personFrom;
                break;
            // Somebody the Debug page made up has no page on any server, so there is nothing to open.
            case OverlayTarget.OpenPersonPage when _person is { } open && !TestPeople.IsTest(open.SubjectId)
                && (Current() ?? (NotSynced ? SyncServer() : null)) is { } server:
                OpenPageAsked?.Invoke(server.Pairing.PersonPage(open.SubjectId));
                break;
            case OverlayTarget.CopyName when _person is { } named:
                CopyTextAsked?.Invoke(named.DisplayName ?? named.SubjectId);
                break;
            case OverlayTarget.MarkAvatar:
                _ = MarkAvatarAsync();
                break;
            case OverlayTarget.Rule row when _rules?.FirstOrDefault(r => r.Id.ToString() == row.RuleId) is { } rule:
                _openRule = rule;
                _page = OverlayPage.Rule;
                break;
            case OverlayTarget.BackFromRule:
                _page = OverlayPage.Rules;
                break;
            case OverlayTarget.PutRuleInChat when _openRule is { } putting:
                ChatTextAsked?.Invoke(putting.Title);
                break;
            case OverlayTarget.BackToTop top:
                if (top.List is OverlayPage.Events)
                    _eventSkip = 0;
                else
                    _rosterSkip = 0;
                break;
            case OverlayTarget.FiltersToggle or OverlayTarget.Filter or OverlayTarget.Pick or OverlayTarget.ClearFilters:
                // A filter's choices and a heads-up being written share the space under the tabs.
                _draft = _draft is { Sending: true } ? _draft : null;
                Filter(target);
                break;
            case OverlayTarget.FindToggle:
                if (_findOpen)
                    ClearFind(closeBox: true);
                else
                    _findOpen = true;
                break;
            case OverlayTarget.FindClear:
                ClearFind(closeBox: false);
                break;
            case OverlayTarget.AddHeadsUp add:
                StartHeadsUp(add.SubjectId);
                break;
            case OverlayTarget.HeadsUpKindPick kind when _draft is { Sending: false } draft:
                _draft = draft with { Kind = kind.Kind, Problem = null };
                break;
            case OverlayTarget.HeadsUpAboutPick about when _draft is { Sending: false } draft:
                _draft = draft with { OnInstance = about.Instance, Problem = null };
                break;
            case OverlayTarget.HeadsUpPlacePick place when _draft is { Sending: false } draft:
                _draft = draft with { Place = HeadsUpRules.Place(place.Place), Problem = null };
                break;
            case OverlayTarget.PlaceHeadsUp:
                _ = PlaceHeadsUpAsync();
                break;
            case OverlayTarget.CancelHeadsUp when _draft is { Sending: false }:
                _draft = null;
                break;
            case OverlayTarget.ClearHeadsUp clear:
                _ = ClearHeadsUpAsync(clear.Id);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Opens the strip for writing a heads-up from one roster row, with Message picked. Any open
    /// filter's choices close, because the strip takes their place.
    /// </summary>
    private void StartHeadsUp(string subjectId)
    {
        if (Current() is not { } server || _instance is null || _draft is { Sending: true })
            return;

        var member = server.Cache.Context(_instance.InstanceId, _instance.WorldId).Value?.Members
            .FirstOrDefault(m => string.Equals(m.SubjectId, subjectId, StringComparison.Ordinal));

        _rosterFilters = _rosterFilters with { Open = null, Shown = false };
        _page = OverlayPage.Instance;
        _draft = new HeadsUpDraft(subjectId, member?.DisplayName);
    }

    /// <summary>
    /// Place: sends the heads-up being written to the server whose instance this is, and closes
    /// the strip once it has been taken. A refusal stays on the strip, in the server's words.
    /// </summary>
    /// <remarks>
    /// This is the one moment a heads-up leaves the PC. The roster is read again straight after,
    /// so the moderator sees it standing as everybody else will.
    /// </remarks>
    public async Task PlaceHeadsUpAsync()
    {
        if (_draft is not { Sending: false } draft || Current() is not { } server || _instance is not { } here)
            return;

        if (draft.Missing is { } missing)
        {
            _draft = draft with { Problem = missing };
            return;
        }

        if (_headsUpClient is null || server.TokenRejected)
        {
            _draft = draft with { Problem = "Heads-ups cannot be placed from here." };
            return;
        }

        // A made-up person from the Debug page is never sent to a server (TestPeople).
        if (draft.AboutPerson && TestPeople.IsTest(draft.SubjectId))
        {
            _draft = draft with { Problem = "Not placed: test person." };
            return;
        }

        _draft = draft with { Sending = true, Problem = null };
        var asked = _shownChanges;

        HeadsUpSent sent;
        try
        {
            sent = await _headsUpClient.PlaceAsync(server.Pairing, here.InstanceId, here.WorldId, draft, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            sent = new HeadsUpSent(HeadsUpSendOutcome.Unreachable);
        }

        // Told before the walked-away check below: the help was placed whether or not the strip is
        // still there.
        if (sent.Outcome is HeadsUpSendOutcome.Done && draft.Kind is HeadsUpKind.AskForHelp)
            _listener?.HelpAsked();

        // The moderator walked somewhere else while it was on its way: the strip is gone already.
        if (asked != _shownChanges || _draft is not { Sending: true } waiting)
            return;

        switch (sent.Outcome)
        {
            case HeadsUpSendOutcome.Done:
                _draft = null;
                server.LastContextAttempt = null;
                break;
            case HeadsUpSendOutcome.Unauthorised:
                _draft = null;
                RejectToken(server);
                break;
            case HeadsUpSendOutcome.Refused:
                _draft = waiting with { Sending = false, Problem = sent.Message ?? "Not placed." };
                break;
            default:
                _draft = waiting with { Sending = false, Problem = $"Cannot reach {server.Label}. Not placed." };
                break;
        }
    }

    /// <summary>
    /// Mark avatar: asks the server to put the avatar the open card's person was last seen wearing on its
    /// problem avatar list, and shows the card as Problem avatar once it has been taken. A refusal stays on
    /// the card, in the server's words.
    /// </summary>
    public async Task MarkAvatarAsync()
    {
        if (_person is not { AvatarName: not null, AvatarListed: not true } open
            || _avatarClient is null || Current() is not { } server || server.TokenRejected)
            return;

        _avatarProblem = null;
        var asked = _shownChanges;

        AvatarMarked sent;
        try
        {
            sent = await _avatarClient.MarkAsync(server.Pairing, open.SubjectId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            sent = new AvatarMarked(MarkAvatarOutcome.Unreachable);
        }

        // The moderator opened somebody else, or another instance, while it was on its way: this
        // card is gone already.
        if (asked != _shownChanges || _person is not { } current || current.SubjectId != open.SubjectId)
            return;

        switch (sent.Outcome)
        {
            case MarkAvatarOutcome.Done:
                _person = current with { AvatarListed = true };
                break;
            case MarkAvatarOutcome.Unauthorised:
                RejectToken(server);
                break;
            case MarkAvatarOutcome.Refused:
                _avatarProblem = sent.Message ?? "Not marked.";
                break;
            default:
                _avatarProblem = $"Cannot reach {server.Label}. Not marked.";
                break;
        }
    }

    /// <summary>Clear: takes a standing heads-up down for everybody in the instance.</summary>
    public async Task ClearHeadsUpAsync(string id)
    {
        if (_headsUpClient is null || Current() is not { } server || server.TokenRejected)
            return;

        HeadsUpSent sent;
        try
        {
            sent = await _headsUpClient.ClearAsync(server.Pairing, id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return;
        }

        if (sent.Outcome is HeadsUpSendOutcome.Unauthorised)
        {
            RejectToken(server);
            return;
        }

        // Done or refused, the list on the panel is read again: a refusal here means it is gone.
        _popUps?.Clear("heads-up:" + id);
        server.LastContextAttempt = null;
    }

    /// <summary>
    /// Whether a panel keeps the moderator's own row at the top, in a banner, and scrolls only the
    /// rest under it (the desktop window). Set by the companion while that window is up.
    /// </summary>
    /// <remarks>
    /// Such a panel's scrolling counts the rows under the banner, so the roster's own count leaves the
    /// moderator's row out and the last row can be reached without a wheel step that does nothing. The
    /// headset pins the row too, but moves its list by pixels and ignores the rows skipped here.
    /// </remarks>
    public bool PinsModeratorRow { get; set; }

    /// <summary>
    /// Scrolls the list the panel is showing by whole rows, inside what the filters leave of it: the
    /// Audit Log when that is the screen, the roster otherwise.
    /// </summary>
    public void ScrollRoster(int rows)
    {
        if (_page is OverlayPage.Events)
        {
            ScrollEvents(rows);
            return;
        }

        var count = 0;

        if (RosterHere() is { } context)
        {
            var shown = ListFiltering.Roster(Everyone(context), _rosterFilters, Arrivals(context), _clock.UtcNow);
            count = shown.Count;

            // The moderator's own row, when it is a row of somebody present and a banner takes it.
            if (PinsModeratorRow
                && ModeratorId is { Length: > 0 } own
                && context.Members.Any(member => string.Equals(member.SubjectId, own, StringComparison.Ordinal))
                && shown.Any(member => string.Equals(member.SubjectId, own, StringComparison.Ordinal)))
            {
                count--;
            }
        }

        _rosterSkip = Math.Clamp(_rosterSkip + rows, 0, Math.Max(0, count - 1));
    }

    private void ScrollEvents(int rows)
    {
        // The same rows the screen is built from, cut down by the same filters.
        var here = NotSynced
            ? ListFiltering.WithoutRepeatedHere([.. _localEvents.Where(e => IsHere(e.InstanceId, e.WorldId))], ModeratorId)
            : ListFiltering.WithoutRepeatedHere(_events, ModeratorId);
        var count = ListFiltering.Events(here, _eventFilters, _clock.UtcNow).Count;

        _eventSkip = Math.Clamp(_eventSkip + rows, 0, Math.Max(0, count - 1));
    }

    /// <summary>
    /// When each person on the roster got here, as instants, for the people the log has
    /// mentioned. A person on the server's roster whose arrival this PC never saw is left out,
    /// and their row says nothing about when they came.
    /// </summary>
    private Dictionary<string, DateTimeOffset?> Arrivals(InstanceContext context)
    {
        var arrivals = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        if (ArrivedAt is not { Count: > 0 } arrived)
            return arrivals;

        foreach (var member in context.Members)
        {
            if (arrived.TryGetValue(member.SubjectId, out var at))
            {
                arrivals[member.SubjectId] = at is { } local ? _timestamps.ToInstant(local) : null;
                _arrivedSeen[member.SubjectId] = arrivals[member.SubjectId];
            }
        }

        // Somebody who just left: the log may have let go of them already, so what it said while
        // they were here stands in.
        foreach (var leaver in _leavers.Current())
        {
            var id = leaver.Member.SubjectId;
            if (arrivals.ContainsKey(id))
                continue;

            if (arrived.TryGetValue(id, out var at))
                arrivals[id] = at is { } local ? _timestamps.ToInstant(local) : null;
            else if (_arrivedSeen.TryGetValue(id, out var seen))
                arrivals[id] = seen;
        }

        return arrivals;
    }

    /// <summary>
    /// Everybody the Instance list may show: who the roster says is here, then who left in the last
    /// minute and is not back.
    /// </summary>
    private IReadOnlyList<RosterMember> Everyone(InstanceContext context)
        => ListFiltering.Everyone(context.Members, _leavers.Current());

    /// <summary>
    /// Opens a person's card: the roster's own row at once, then the server's profile read when it
    /// lands. A card for someone the moderator has since tapped away from is not shown.
    /// </summary>
    /// <remarks>
    /// One GET to the current server, for the one person tapped, with the device token; the
    /// answer is shown and kept only while the card is open. Nothing is asked about anyone who
    /// was not tapped. In an instance no paired server manages the server is the one that managed the last
    /// group instance this run, or the first paired one (<see cref="SyncServer"/>); the request
    /// names the person only, never the instance the moderator is in.
    /// </remarks>
    public async Task OpenPersonAsync(string subjectId)
    {
        var server = Current() ?? (NotSynced ? SyncServer() : null);
        if (server is null || _instance is null)
            return;

        _personWanted = subjectId;
        _avatarProblem = null;

        // Back goes to wherever the person was opened from. Refresh opens again from the card
        // itself, which is not a place to go back to.
        if (_page is not OverlayPage.Person)
            _personFrom = _page is OverlayPage.Events ? OverlayPage.Events : OverlayPage.Instance;

        _page = OverlayPage.Person;

        // A row still on the list for somebody who just left opens too: their row is what is known.
        var known = (Current() is not null
                ? server.Cache.Context(_instance.InstanceId, _instance.WorldId).Value?.Members.FirstOrDefault(m => m.SubjectId == subjectId)
                : LocalMembers().FirstOrDefault(m => m.SubjectId == subjectId))
            ?? _leavers.Find(subjectId);
        _person = known is null
            ? new UserSummary(subjectId, _findMatches.FirstOrDefault(m => m.SubjectId == subjectId)?.DisplayName, RosterStanding.Ordinary, 0, null, [], [])
            : new UserSummary(known.SubjectId, known.DisplayName, known.Standing, known.PriorActions, null, known.Flags, [], Invitation: known.Invitation, CompanionRunning: known.CompanionRunning);

        // Somebody the Debug page made up exists only on this PC: their card is what the Events
        // list holds about them, and the server is never asked (TestPeople).
        if (TestPeople.IsTest(subjectId))
        {
            if (_events.Select(e => e.Person).FirstOrDefault(p => p?.SubjectId == subjectId) is { } heard)
                _person = new UserSummary(subjectId, heard.DisplayName, heard.Standing, heard.PriorActions, null, heard.Flags, []);

            return;
        }

        var asked = _shownChanges;

        ReadResult<UserSummary> read;
        try
        {
            read = await _reads.GetUserAsync(server.Pairing, subjectId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return;
        }

        if (read.Outcome == ReadOutcome.Fetched && read.Value is { } summary
            && asked == _shownChanges && _personWanted == subjectId)
            _person = summary;
    }

    /// <summary>
    /// Reads the group's rules from the current server, as the Rules tab is opened. One GET with the device
    /// token, naming nothing about the moderator or the instance; the answer is kept only while this instance
    /// is shown. A rule that is open is swapped for what the server now says, or closed when it is gone.
    /// </summary>
    public async Task LoadRulesAsync()
    {
        var server = Current() ?? (NotSynced ? SyncServer() : null);
        if (server is null)
            return;

        var asked = _shownChanges;

        ReadResult<IReadOnlyList<RuleItem>> read;
        try
        {
            read = await _reads.GetRulesAsync(server.Pairing, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            read = new ReadResult<IReadOnlyList<RuleItem>>(ReadOutcome.Unreachable);
        }

        if (asked != _shownChanges)
            return;

        if (read.Outcome == ReadOutcome.Fetched && read.Value is { } rules)
        {
            _rules = rules;
            _rulesProblem = null;

            _openRule = _openRule is { } open ? rules.FirstOrDefault(r => r.Id == open.Id) : null;
            if (_openRule is null && _page is OverlayPage.Rule)
                _page = OverlayPage.Rules;

            return;
        }

        _rulesProblem = read.Outcome == ReadOutcome.Unauthorised
            ? "This server has turned this PC away."
            : "The rules could not be read.";
    }

    /// <summary>The server whose group owns the instance the moderator is standing in.</summary>
    /// <remarks>
    /// Null when they are in a public, friends-only or private instance, which is most of anybody's
    /// VRChat use, and null when the group is one no paired server manages. Nothing is read from
    /// any server for the instance in either case. The panel lists the people from this PC's log
    /// and says it is not synced.
    /// </remarks>
    public ServerPairing? CurrentServer => Current()?.Pairing;

    /// <summary>
    /// A person's VRChat trust rank and 18+ mark, as the server that manages the moderator's
    /// instance last said them, or null when it has said neither.
    /// </summary>
    /// <remarks>
    /// Read from what is already held — the roster and the live events for this instance, then
    /// what they said about somebody who has since left (<see cref="KnownPeople"/>) — and never
    /// asked of the server. A person who has only just walked in is usually not known yet; the
    /// server learns of them from this client's own report a couple of seconds later.
    /// </remarks>
    public PersonInfo? InfoOf(string subjectId)
    {
        if (Current() is not { } server || _instance is null)
            return null;

        var member = server.Cache.Context(_instance.InstanceId, _instance.WorldId).Value?.Members
            .FirstOrDefault(m => string.Equals(m.SubjectId, subjectId, StringComparison.Ordinal));
        if (member is not null && PersonInfo.Of(member.TrustRank, member.EighteenPlus) is { } listed)
            return listed;

        var heard = _events
            .Select(e => e.Person)
            .FirstOrDefault(p => p is not null
                && (p.TrustRank is not null || p.EighteenPlus is not null)
                && string.Equals(p.SubjectId, subjectId, StringComparison.Ordinal));

        return heard is not null
            ? InfoOf(heard)
            : _known.InfoOf(subjectId);
    }

    /// <summary>
    /// The same, for somebody in <paramref name="instance"/>, which with several VRChat clients
    /// running need not be the one shown. For another one it is what the server managing it last
    /// listed, if its roster is still held, then what was heard while it was shown. Nothing is asked
    /// of any server, and what was said about the shown instance is never the answer. Null for the
    /// instance means the one shown.
    /// </summary>
    public PersonInfo? InfoOf(string subjectId, InstanceLocation? instance)
    {
        if (AsShown(instance))
            return InfoOf(subjectId);

        var member = ManagerOf(instance!)?.Cache.Context(instance!.InstanceId, instance.WorldId).Value?.Members
            .FirstOrDefault(m => string.Equals(m.SubjectId, subjectId, StringComparison.Ordinal));
        if (member is not null && PersonInfo.Of(member.TrustRank, member.EighteenPlus) is { } listed)
            return listed;

        if (!_states.TryGetValue(instance!, out var state))
            return null;

        var heard = state.Events
            .Select(e => e.Person)
            .FirstOrDefault(p => p is not null
                && (p.TrustRank is not null || p.EighteenPlus is not null)
                && string.Equals(p.SubjectId, subjectId, StringComparison.Ordinal));

        return heard is not null
            ? InfoOf(heard)
            : state.Known.InfoOf(subjectId);
    }

    /// <summary>
    /// Whether the info about somebody who has just joined <paramref name="instance"/> can still
    /// arrive, so a card is worth holding for it. Only for the shown instance, when a paired server
    /// covers it: nothing is read from a server for any other.
    /// </summary>
    public bool InfoComing(InstanceLocation instance) => AsShown(instance) && Current() is not null;

    /// <summary>The instance the panel is showing, or null.</summary>
    public InstanceLocation? ShownInstance => _instance;

    // With fewer than two clients there is only one instance to mean, and the log is read a moment
    // before the loop is told the moderator has moved to another.
    private bool AsShown(InstanceLocation? instance)
        => instance is null || _clients.Count < 2 || Equals(instance, _instance);

    private Server? ManagerOf(InstanceLocation instance)
        => instance.GroupId is { } groupId
            ? _servers.FirstOrDefault(s =>
                string.Equals(s.Pairing.ManagedGroupId, groupId, StringComparison.Ordinal))
            : null;

    private static PersonInfo? InfoOf(LivePerson person)
        => PersonInfo.Of(person.TrustRank is { } word ? TrustRanks.Parse(word) : null, person.EighteenPlus);

    /// <summary>
    /// One turn. Safe to call on a timer; it does nothing at all when nothing is due.
    /// </summary>
    public async Task<OverlayTick> TickAsync(CancellationToken cancellationToken = default)
    {
        AskFindIfDue();

        var server = Current();

        if (server is null)
        {
            // Not in any paired group's instance: no roster or live read is made, and a link that
            // was open for the instance just left is closed.
            foreach (var paired in _servers)
            {
                FileQueued(paired, null);
                paired.Link.Follow(null);
            }

            ExpireAlert();

            // A public, friends-only or private instance, or one of a group no paired server
            // manages, with a server to look people up on: the lists come from this PC's own log,
            // and the panel says it is not synced.
            return new OverlayTick(Presenter.Update(BuildWithoutServer()), false, false);
        }

        _lastGroupServer = server;

        foreach (var other in _servers.Where(s => s != server))
        {
            FileQueued(other, null);
            other.Link.Follow(null);
        }

        // No ConfigureAwait(false) on these two, on purpose. What follows them builds Avalonia
        // controls, and Avalonia allows that only on the thread that owns them. The tick is called
        // from the UI thread; these awaits are the two places it could come back on a thread-pool
        // thread instead, and did: "Call from invalid thread" every tick that reached a server.
        var asked = _shownChanges;

        var raised = await PumpLiveAsync(server, cancellationToken);

        // Another instance shown while that was on its way: the next tick reads for it.
        var refreshed = asked == _shownChanges && await RefreshContextAsync(server, cancellationToken);

        ExpireAlert();

        var screen = Current() is { } now ? Build(now) : BuildWithoutServer();

        return new OverlayTick(Presenter.Update(screen), refreshed, raised);
    }

    /// <summary>The screen when no paired server manages the instance shown, or there is none.</summary>
    private OverlayScreen BuildWithoutServer()
    {
        if (NotSynced)
            return BuildNotSynced();

        // Still idle — the panel says nothing about a group it is not in. Save a clip travels
        // with it, because the recorder runs wherever VRChat does.
        return OverlayScreen.Idle with { Clips = Clips, Talk = Talk, Instances = InstanceChoices() };
    }

    public void Show() => Presenter.Show();

    public void Hide() => Presenter.Hide();

    public void Dispose()
    {
        foreach (var server in _servers)
        {
            server.Cache.Clear();
            server.Link.Dispose();
        }

        _servers.Clear();
        _localEvents.Clear();
        _lastGroupServer = null;
        _states.Clear();
        _state = new InstanceState(_clock);
        _popUps?.ClearAll();
    }

    private Server? Current() => _instance is { } here ? ManagerOf(here) : null;

    /// <summary>
    /// Whether the moderator is in an instance no paired server manages (no group owns it, or its
    /// group is one no paired server manages), with a paired server to look people up on. The
    /// overlay then lists the people from this PC's log (<see cref="BuildNotSynced"/>).
    /// </summary>
    /// <remarks>
    /// An instance of a group no paired server manages is treated exactly like one no group owns;
    /// the panel used to stay idle for it, as somebody else's group, and that was dropped because
    /// it left the panel blank. With no server paired there is nothing to look people up on, so
    /// that is idle.
    /// </remarks>
    private bool NotSynced => _instance is not null && Current() is null && SyncServer() is not null;

    /// <summary>Whether a paired server manages this group.</summary>
    private bool Manages(string groupId)
        => _servers.Any(s => string.Equals(s.Pairing.ManagedGroupId, groupId, StringComparison.Ordinal));

    /// <summary>
    /// The server a person's card is asked of when no group owns the instance: the one that managed
    /// the last group instance the moderator stood in this run, else the first paired.
    /// </summary>
    private Server? SyncServer()
        => _lastGroupServer is { } last && _servers.Contains(last) ? last : _servers.FirstOrDefault();

    /// <summary>
    /// The people the log says are in the instance, as rows with nothing known about them: no
    /// standing, prior actions, flags or rank, which only a group's server holds.
    /// </summary>
    private IReadOnlyList<RosterMember> LocalMembers() => LocalMembers(PeopleHere ?? []);

    private static IReadOnlyList<RosterMember> LocalMembers(IReadOnlyList<PersonHere> people)
        => [.. people.Select(person => new RosterMember(
            person.UserId,
            string.IsNullOrWhiteSpace(person.DisplayName) ? null : person.DisplayName,
            RosterStanding.Ordinary,
            0,
            []))];

    /// <summary>
    /// Who the Instance list is made from: the server's roster for a group instance, this PC's log
    /// for one no group owns, and nothing otherwise.
    /// </summary>
    private InstanceContext? RosterHere()
    {
        if (_instance is null)
            return null;

        if (Current() is { } server)
            return server.Cache.Context(_instance.InstanceId, _instance.WorldId).Value;

        return NotSynced ? new InstanceContext(_instance.InstanceId, LocalMembers()) : null;
    }

    /// <summary>
    /// Re-reads the roster when it is due, and records a failure as a failure rather than as an
    /// empty roster.
    /// </summary>
    /// <remarks>
    /// Nothing cached is discarded on a failure. What was last known is still the best thing to
    /// show, and it is now shown with its age.
    /// </remarks>
    private async Task<bool> RefreshContextAsync(Server server, CancellationToken cancellationToken)
    {
        if (server.LastContextAttempt is { } last && _clock.UtcNow - last < ContextRefreshInterval)
            return false;

        if (server.TokenRejected)
            return false;

        server.LastContextAttempt = _clock.UtcNow;

        // Kept under the address this was asked for. The moderator may have walked into another
        // instance while the read was on its way, and its answer belongs to the one it named.
        var worldId = _instance!.WorldId;

        // No ConfigureAwait(false): what follows files the answer under the instance shown, and a tap
        // on an instance tab changes that on the UI thread. Resuming there keeps the check of which
        // instance the answer is for and the filing of it in one piece.
        var result = await _reads
            .GetContextAsync(server.Pairing, _instance!.InstanceId, _instance.WorldId, cancellationToken);

        switch (result.Outcome)
        {
            case ReadOutcome.Fetched when result.Value is not null:
                server.Cache.RecordContext(server.Label, result.Value, worldId);
                Remember(result.Value, worldId);
                NoteWhoLeft(result.Value, worldId);
                TellHeadsUps(result.Value, worldId);
                break;

            case ReadOutcome.Unauthorised:
                // Terminal for this pairing. Surfaced on the overlay, and not retried: a revoked
                // moderator's client must stop, and be seen to stop.
                RejectToken(server);
                break;

            default:
                server.Cache.RecordUnreachable();
                break;
        }

        return true;
    }

    /// <summary>
    /// Keeps the current server's live link following the instance the moderator is in, and
    /// harvests what it received: a roster that needs re-reading, and flagged joins that become
    /// cards.
    /// </summary>
    /// <remarks>
    /// <para>Nothing here is awaited across the network. The link holds at most one request in
    /// flight and a tick only harvests what finished, so the loop keeps redrawing however slow the
    /// server is.</para>
    /// <para>A join or a leave means the roster on screen is out of date, so the next roster read
    /// is due at once rather than at the next twenty-second mark. That is what turns the roster
    /// from a poll into something that follows the instance.</para>
    /// </remarks>
    private async Task<bool> PumpLiveAsync(Server server, CancellationToken cancellationToken)
    {
        if (server.TokenRejected)
        {
            FileQueued(server, null);
            server.Link.Follow(null);
            return false;
        }

        var asked = _shownChanges;

        FileQueued(server, _instance);
        server.Link.Follow(_instance!.InstanceId, _instance.WorldId);
        await server.Link.PumpAsync(cancellationToken).ConfigureAwait(false);

        if (server.Link.IsStopped)
        {
            // Terminal for this pairing. Surfaced on the overlay, and not retried.
            RejectToken(server);
            return false;
        }

        // What arrived was for the instance shown before, and must not be filed under this one.
        if (asked != _shownChanges)
            return false;

        // The server said the heads-ups here changed. The roster read carries them.
        if (server.Link.TakeHeadsUpsChanged())
            server.LastContextAttempt = null;

        var raised = false;

        foreach (var @event in server.Link.Drain())
        {
            if (LiveEventKinds.ChangesRoster(@event.Kind) && IsHere(@event.InstanceId, @event.WorldId))
            {
                server.LastContextAttempt = null;
            }

            if (Take(server, @event))
                raised = true;
        }

        return raised;
    }

    /// <summary>
    /// What one live event does here: a line on the Events screen, the person's rank and 18+ mark
    /// kept, a card for a flagged join, and a card for somebody a Keep an eye stands on.
    /// </summary>
    /// <returns>True when a flagged join became a card.</returns>
    private bool Take(Server server, LiveEvent @event)
    {
        var raised = false;

        ListRow(@event, _instance, _state);

        // A flagged join is a card here even when this client reported the join itself. It
        // used to be skipped on the grounds that the reporting client "already knows", but
        // what it read out of its own log is that somebody joined, not that the group has
        // kicked or banned them: the moderator alone in an instance, whose client is always
        // the one reporting, was the one moderator never warned. The cooldown in Accept still
        // keeps it to one card per person.
        //
        // What happened before the moderator started looking is only a row: no card, sound or voice,
        // and it does not start the cooldown that would hold back a card for a rejoin now.
        if (HappenedBeforeLooking(@event))
            return false;

        if (@event.ToAlert() is { } alert && Accept(alert))
            raised = true;

        if (@event.Kind is LiveEventKinds.PersonJoined or LiveEventKinds.FlaggedJoin && IsHere(@event.InstanceId, @event.WorldId))
            TellKeptAnEyeOn(server, @event);

        return raised;
    }

    private bool HappenedBeforeLooking(LiveEvent @event)
        => _lookingSince is { } since && @event.At < since - LateAllowance;

    /// <summary>
    /// Puts an event on the Events screen of the instance it belongs to: the one the link was
    /// following when it names that, else another one a running client is in when it names that.
    /// A moderation row naming neither stays with the one followed. Anything else is dropped.
    /// </summary>
    /// <remarks>
    /// The link can still hold, or be sent, rows for the instance it followed before, and they must
    /// not turn up under the one followed now.
    /// </remarks>
    private void ListRow(LiveEvent @event, InstanceLocation? followed, InstanceState followedState)
    {
        InstanceState state;

        if (followed is not null && IsIn(followed, @event.InstanceId, @event.WorldId))
        {
            state = followedState;
        }
        else if (_live.FirstOrDefault(i => IsIn(i, @event.InstanceId, @event.WorldId)) is { } named)
        {
            state = StateOf(named);
        }
        else
        {
            // A moderation row about somebody from the instance followed: the group they joined,
            // the Discord they joined, a kick in an instance no client of this PC is in. It names
            // no instance or another one; the server sent it only because it is about somebody
            // seen here. Nothing else is done with it: it is a line to read, never a roster
            // change, a card or a keep-an-eye.
            if (@event.IsModeration)
                Keep(@event, followedState);

            return;
        }

        // The Events screen. Newest first, and a fixed number of them: this is what just
        // happened, not a record. The record is the server's audit log.
        Keep(@event, state);

        if (@event.Person is { } person)
            state.Known.Note(person.SubjectId, InfoOf(person));
    }

    /// <summary>
    /// Puts an event at the top of an Events screen, and drops the oldest past <see cref="MostEventsKept"/>.
    /// A moderation row the screen already has (the same event sent again after a reconnect) is not added twice.
    /// </summary>
    private static void Keep(LiveEvent @event, InstanceState state)
    {
        var events = state.Events;

        if (@event.IsModeration && events.Any(kept => kept.IsModeration && string.Equals(kept.Id, @event.Id, StringComparison.Ordinal)))
            return;

        events.Insert(0, @event);
        if (events.Count > MostEventsKept)
            events.RemoveRange(MostEventsKept, events.Count - MostEventsKept);
    }

    /// <summary>
    /// Called before a link is told what to follow. Where it was following an instance that a
    /// client is still in, what it has queued is put on that instance's list first, because
    /// afterwards the moderation rows are dropped and the rest no longer counts as here. They are
    /// only rows: no card is raised for an instance no longer followed.
    /// </summary>
    private void FileQueued(Server server, InstanceLocation? next)
    {
        var followed = server.Following;
        server.Following = next;

        if (followed is null || Equals(followed, next) || !_live.Contains(followed))
            return;

        var state = StateOf(followed);

        // An answer that has arrived and not been taken yet counts as queued.
        server.Link.CollectFinishedPoll();

        foreach (var @event in server.Link.Drain())
            ListRow(@event, followed, state);
    }

    /// <summary>
    /// Takes a made-up live event from the Debug page's test events as if the paired server had
    /// just sent it, so the main panel, the notification overlay and the sound all show it the way
    /// they show a real one.
    /// </summary>
    /// <remarks>
    /// <para>Only when a paired server covers the instance the moderator is in, because only then
    /// is there a panel for it to be on; false otherwise, and the caller puts the card up itself.
    /// The event is placed in that instance whatever it said.</para>
    /// <para>Nothing is asked of any server and nothing is sent: a real join or leave also makes
    /// the roster due for a read, and a test one does not. The person's last flagged card is
    /// forgotten first, so a test flagged join is never held back by the five-minute rule.</para>
    /// </remarks>
    /// <returns>True when the event was taken.</returns>
    public bool TakeTestEvent(LiveEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (Current() is not { } server || _instance is not { } here || server.TokenRejected)
            return false;

        var placed = @event with { InstanceId = here.InstanceId, WorldId = here.WorldId };
        if (placed.Person is { } person)
            _lastAlerted.Remove(person.SubjectId);

        _testRows.Add(placed);
        Take(server, placed);
        return true;
    }

    /// <summary>
    /// The Debug page was switched off: takes its made-up rows off the Events list, and its test
    /// flagged join's card off the panel.
    /// </summary>
    /// <remarks>
    /// A row goes only if it is the very one <see cref="TakeTestEvent"/> put there (a moderation row
    /// names no person to tell it by), and the card only if it is about a made-up person, so nothing
    /// a server sent can be taken.
    /// </remarks>
    public void ForgetTestEvents()
    {
        foreach (var state in _states.Values.Append(_state))
        {
            state.Events.RemoveAll(state.TestRows.Contains);
            state.TestRows.Clear();
        }

        if (_showing is { } alert && TestPeople.IsTest(alert.SubjectId))
            Dismiss();
    }

    /// <summary>
    /// Keeps each listed person's rank and 18+ mark, so they outlast the person's row. Only a read
    /// for the instance the moderator is still in: an answer for the one just left is about other
    /// people.
    /// </summary>
    private void Remember(InstanceContext context, string? worldId)
    {
        if (_instance is not { } here
            || !string.Equals(context.InstanceId, here.InstanceId, StringComparison.Ordinal)
            || !string.Equals(worldId, here.WorldId, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var member in context.Members)
            _known.Note(member.SubjectId, PersonInfo.Of(member.TrustRank, member.EighteenPlus));
    }

    /// <summary>
    /// Tells the leavers about a roster read for the instance the moderator is still in, so whoever
    /// the read no longer lists is kept as having just left. An answer for an instance already left
    /// is about other people.
    /// </summary>
    private void NoteWhoLeft(InstanceContext context, string? worldId)
    {
        if (_instance is not { } here
            || !string.Equals(context.InstanceId, here.InstanceId, StringComparison.Ordinal)
            || !string.Equals(worldId, here.WorldId, StringComparison.Ordinal))
        {
            return;
        }

        _state.NoteHere(context.Members, _clock.UtcNow);
    }

    /// <summary>
    /// A card for each heads-up a roster read for this instance brought that has not had one yet,
    /// and that another moderator placed.
    /// </summary>
    /// <remarks>
    /// Walking into an instance where heads-ups already stand tells them too: an ask for help placed
    /// a minute before is still one. Ones placed from this PC raise nothing here, because the
    /// moderator who pressed Place already knows.
    /// </remarks>
    /// <param name="worldId">The world the read was asked for, which its answer belongs to.</param>
    private void TellHeadsUps(InstanceContext context, string? worldId)
    {
        if (_instance is null
            || !string.Equals(context.InstanceId, _instance.InstanceId, StringComparison.Ordinal)
            || !string.Equals(worldId, _instance.WorldId, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var headsUp in context.HeadsUpsOrNone)
        {
            if (!_headsUpsTold.Add(headsUp.Id) || headsUp.Mine || headsUp.KindOrNull is not { } kind)
                continue;

            var info = headsUp.SubjectId is { } subject ? InfoOf(subject) : null;

            var card = PopUp.HeadsUp(headsUp.Id, kind, headsUp.PlacedBy, headsUp.About, headsUp.Text, info);
            if (kind is not HeadsUpKind.AskForHelp)
            {
                _popUps?.Show(card);
                continue;
            }

            _popUps?.Show(card, NotificationKind.HelpCall);
            _listener?.HelpCalled(headsUp.PlacedBy);
        }
    }

    /// <summary>
    /// Somebody a Keep an eye stands on has just walked in again: a card, for everybody here,
    /// placer included, because coming back is what the heads-up was for.
    /// </summary>
    private void TellKeptAnEyeOn(Server server, LiveEvent @event)
    {
        if (@event.Person is not { } person || _instance is null)
            return;

        var headsUp = server.Cache.Context(_instance.InstanceId, _instance.WorldId).Value?.HeadsUpsOrNone
            .FirstOrDefault(h => h.KindOrNull is HeadsUpKind.KeepAnEye
                && string.Equals(h.SubjectId, person.SubjectId, StringComparison.Ordinal));

        if (headsUp is null)
            return;

        var info = InfoOf(person.SubjectId);

        _popUps?.Show(new PopUp(
            "heads-up-joined:" + person.SubjectId,
            "Keep an eye · joined",
            person.DisplayName ?? headsUp.SubjectName ?? person.SubjectId,
            headsUp.Text,
            PopUpTone.Plain,
            info?.Rank,
            info?.EighteenPlus == true));
    }

    /// <summary>
    /// Whether something the server named by this number (and this world) happened in the instance
    /// the moderator is standing in.
    /// </summary>
    /// <remarks>
    /// A number is only unique inside one world, so two instances in two worlds can share one, and
    /// a card about the other one is somebody else's. A server that did not say the world (an
    /// older one) leaves nothing to compare, and then the number alone decides, as it always did.
    /// </remarks>
    private bool IsHere(string? instanceId, string? worldId)
        => _instance is { } here && IsIn(here, instanceId, worldId);

    /// <summary>
    /// Decides whether an alert becomes a card.
    /// </summary>
    /// <remarks>
    /// <para><strong>The answer to "several servers, one headset".</strong> The headset has room
    /// for one card, and two paired servers can have something to say at once. The rule is that an
    /// alert is shown only when it names the instance the moderator is standing in — which means
    /// at most one server can ever qualify, because a person is in one instance at a time. That is
    /// the same boundary the roster already follows, and it is the right one on its own merits:
    /// a flagged user walking into an instance the moderator is not in is not something they can act
    /// on, and interrupting them with it would spend the only push channel there is on something
    /// they cannot use.</para>
    /// <para>Alerts that do not qualify are dropped rather than queued. An alert is about a
    /// moment; one delivered later interrupts a moderator with news from twenty minutes ago, and
    /// the instance it referred to has usually emptied.</para>
    /// </remarks>
    private bool Accept(FlaggedJoinAlert alert)
    {
        // Not this instance. The moderator cannot act on it, so it is not worth the one card.
        if (!IsHere(alert.InstanceId, alert.WorldId))
            return false;

        // Somebody rejoining repeatedly is exactly what being kicked looks like, and a card each
        // time would turn the channel into noise. A possible crash has no person, so the instance
        // is what repeats.
        var who = alert.IsCrash ? "crash:" + alert.InstanceId : alert.SubjectId;

        if (_lastAlerted.TryGetValue(who, out var previous)
            && _clock.UtcNow - previous < AlertCooldown)
        {
            return false;
        }

        _lastAlerted[who] = _clock.UtcNow;
        _showing = alert;
        _showingSince = _clock.UtcNow;
        _listener?.AlertShown(alert);

        // The same news on the notification overlay, where a moderator who is not looking at the
        // main panel will actually see it. Same rule, one decision: an alert the loop dropped is
        // not put up here either. It carries the person's rank and 18+ mark like every other card
        // about a person: from the event itself, already on the Events list, or from the roster.
        // The reason stays the small line.
        _popUps?.Show(
            PopUp.FlaggedJoin(alert, Current()?.Label, InfoOf(alert.SubjectId)) with { Instance = _instance },
            NotificationKind.FlaggedJoin);

        return true;
    }

    /// <summary>Sticky, and told once: the same rejection reaching both reads does not say it twice.</summary>
    private void RejectToken(Server server)
    {
        if (server.TokenRejected)
            return;

        server.TokenRejected = true;
        _listener?.TokenRejected(server.Label);
    }

    private void ExpireAlert()
    {
        if (_showingSince is { } since && _clock.UtcNow - since >= AlertDwell)
            Dismiss();
    }

    /// <summary>
    /// The screen for an instance no group owns: the people the log names, the log's own Joined,
    /// Left and Already here rows, and the note that none of it is from the group.
    /// </summary>
    /// <remarks>
    /// <para>No rank, flags, standing or heads-ups: a server that knows nothing about the instance
    /// has told this client nothing, and the "+" and the Place control stay off
    /// (<see cref="OverlayScreen.CanPlaceHeadsUps"/>). The roster is Fresh because it is as current as
    /// the log; there is no server to be out of date with.</para>
    /// <para>Who has just left is worked out here, each turn, by comparing the log's people with
    /// the turn before, the way a roster read does for a group instance.</para>
    /// </remarks>
    private OverlayScreen BuildNotSynced()
    {
        var members = LocalMembers();
        _state.NoteHere(members, _clock.UtcNow);

        var context = new InstanceContext(_instance!.InstanceId, members);

        return new OverlayScreen(
            null,
            new Cached<InstanceContext>(context, Freshness.Fresh, TimeSpan.Zero),
            Freshness.Fresh,
            Person: _person,
            Rules: _rules,
            OpenRule: _openRule,
            RulesProblem: _rulesProblem,
            RosterSkip: _rosterSkip,
            Page: _page,
            Events: [.. ListFiltering.WithoutRepeatedHere([.. _localEvents.Where(e => IsHere(e.InstanceId, e.WorldId))], ModeratorId)],
            Clips: Clips,
            Talk: Talk,
            RosterFilters: _rosterFilters,
            EventFilters: _eventFilters,
            EventSkip: _eventSkip,
            RosterListId: _rosterListId,
            EventListId: _eventListId,
            Arrivals: Arrivals(context),
            Now: _clock.UtcNow,
            CanPlaceHeadsUps: false,
            Left: _leavers.Current(),
            NotSynced: true,
            OtherGroup: _instance.IsGroupInstance,
            ModeratorArrived: ModeratorArrived(),
            ModeratorId: ModeratorId,
            Instances: InstanceChoices(),
            Find: FindBoxNow());
    }

    private FindBox FindBoxNow() => new(_findOpen, _findText, _findMatches, _findDone);

    private OverlayScreen Build(Server server)
    {
        var roster = server.Cache.Context(_instance!.InstanceId, _instance.WorldId);
        var problem = Health(server, roster);

        // A fault is the other thing worth a pop-up: inside VRChat there is no email, no Discord
        // and no browser. Said once per problem, not once per tick.
        // Kept for each server, so that going between instances does not say it again. While the
        // server is still out of reach, a roster that is only fresh because it was read before
        // that is not the problem being over.
        if (problem != server.ProblemShown && !(problem is null && server.Cache.ServerUnreachable))
        {
            server.ProblemShown = problem;
            // A card for each server: one being back must not take down another's.
            var card = "problem:" + server.Pairing.ServerId;
            if (problem is { Length: > 0 })
                _popUps?.Show(new PopUp(card, "Modbot", problem, null, PopUpTone.Problem), NotificationKind.Problem);
            else
                _popUps?.Clear(card);
        }

        return new OverlayScreen(
            server.Label,
            roster,
            roster.Freshness,
            _showing,
            problem,
            Person: _person,
            Rules: _rules,
            OpenRule: _openRule,
            RulesProblem: _rulesProblem,
            AvatarProblem: _avatarProblem,
            RosterSkip: _rosterSkip,
            Page: _page,

            // A copy, not the list itself. The screen is a snapshot, and one that kept changing
            // under the compositor would compare equal to itself and never redraw.
            Events: [.. ListFiltering.WithoutRepeatedHere(_events, ModeratorId)],
            Clips: Clips,
            Talk: Talk,

            // The address the server gave at pairing. The panel draws the picture the companion
            // already holds for it; nothing here fetches anything.
            GroupIconUrl: server.Pairing.ManagedGroupIconUrl,
            RosterFilters: _rosterFilters,
            EventFilters: _eventFilters,
            EventSkip: _eventSkip,
            RosterListId: _rosterListId,
            EventListId: _eventListId,
            Arrivals: roster.Value is { } context ? Arrivals(context) : null,
            Now: _clock.UtcNow,
            HeadsUps: roster.Value?.HeadsUpsOrNone,
            Draft: _draft,
            CanPlaceHeadsUps: _headsUpClient is not null && !server.TokenRejected,
            CanMarkAvatar: _avatarClient is not null && !server.TokenRejected,
            Left: _leavers.Current(),
            ModeratorArrived: ModeratorArrived(),
            ModeratorId: ModeratorId,
            Instances: InstanceChoices(),
            Find: FindBoxNow(),
            Standing: _standing?.Invoke(server.Pairing.ServerId));
    }

    /// <summary>
    /// The line worth interrupting for, or null.
    /// </summary>
    /// <remarks>
    /// Inside VRChat there is no email, no Discord and no browser, so for the person doing
    /// moderation at the moment it matters this is the entire notification surface. It is
    /// therefore kept for the two things that mean presence has actually stopped, rather than used
    /// for every transient hiccup — the roster's own age already says when data is merely old.
    /// </remarks>
    private static string? Health(Server server, Cached<InstanceContext> roster)
    {
        if (server.TokenRejected)
        {
            return $"{server.Label} rejected this device. Reporting and lookups have stopped; "
                + "if you were removed from that group's staff, this is expected.";
        }

        if (server.Cache.ServerUnreachable && roster.Freshness != Freshness.Fresh)
            return $"Cannot reach {server.Label}. Showing what was last known.";

        return null;
    }

    private sealed class Server
    {
        public required ServerPairing Pairing { get; init; }

        public required string Label { get; init; }

        public required OverlayCache Cache { get; init; }

        /// <summary>Live updates for this server: the socket first, long polling behind it.</summary>
        public required LiveLink Link { get; init; }

        /// <summary>The instance <see cref="Link"/> was last told to follow, or null.</summary>
        public InstanceLocation? Following { get; set; }

        /// <summary>Null when the roster is due now: never read, or a live event changed it.</summary>
        public DateTimeOffset? LastContextAttempt { get; set; }

        /// <summary>Sticky. A 401 is terminal for a pairing and is never retried into.</summary>
        public bool TokenRejected { get; set; }

        /// <summary>Which problem the notification overlay was last told about, so it is said once.</summary>
        public string? ProblemShown { get; set; }
    }

    /// <summary>What belongs to one instance. Held in memory only, while a running client is in it.</summary>
    private sealed class InstanceState(IModbotClock clock)
    {
        /// <summary>What the live link has heard for this instance, newest first.</summary>
        public List<LiveEvent> Events { get; } = [];

        /// <summary>The made-up ones among them, told apart by being the very object (ForgetTestEvents).</summary>
        public HashSet<LiveEvent> TestRows { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>The heads-ups a card has already been raised for here, so each is told once.</summary>
        public HashSet<string> HeadsUpsTold { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// When each person was last known to have got here, for a row that outlives the log's own
        /// note of it: somebody who just left is still placed by their arrival where the list is
        /// ordered by it, so the order does not jump as they go.
        /// </summary>
        public Dictionary<string, DateTimeOffset?> ArrivedSeen { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Each person's rank and 18+ mark as last said here, kept a few minutes after they leave, so
        /// the card about somebody leaving can carry them once the roster has dropped them.
        /// </summary>
        public KnownPeople Known { get; } = new(clock);

        /// <summary>Who left in the last minute, kept so their rows can stay on the list, greyed.</summary>
        public RecentLeavers Leavers { get; } = new(clock);

        /// <summary>When <see cref="Leavers"/> was last told who is here, or null if never.</summary>
        public DateTimeOffset? LeaversNotedAt { get; private set; }

        public void NoteHere(IReadOnlyList<RosterMember> present, DateTimeOffset now)
        {
            Leavers.Update(present);
            LeaversNotedAt = now;
        }

        public void ForgetPeople()
        {
            Known.Forget();
            Leavers.Forget();
            ArrivedSeen.Clear();
        }
    }
}
