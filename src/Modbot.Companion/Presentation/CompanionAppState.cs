using Modbot.Companion.Clips;
using Modbot.Companion.Credits;
using Modbot.Companion.Ingest;
using Modbot.Companion.Journal;
using Modbot.Companion.Listening;
using Modbot.Companion.LogReading;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pairing;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Sounds;
using Modbot.Companion.Startup;
using Modbot.Companion.Talk;
using Modbot.Companion.Updating;
using Modbot.Companion.Voice;
using Modbot.Core.Time;

namespace Modbot.Companion.Presentation;

/// <summary>One paired server, as the window shows it.</summary>
/// <param name="Detail">
/// A plain sentence for the moderator. Not a status code, not a stack trace: this window exists
/// for somebody deciding whether to keep trusting the program.
/// </param>
/// <param name="GroupName">The group's name, or its id until the server has said.</param>
/// <param name="GroupIconUrl">The group's icon, or null.</param>
/// <param name="Live">
/// The overlay's live link to this server, in one word: Off, Connecting, Live, Polling or Stopped.
/// </param>
public sealed record ServerRow(
    string ServerId,
    string Address,
    string ManagedGroupId,
    string GroupName,
    string? GroupIconUrl,
    ConnectionState State,
    bool IsPaused,
    int Pending,
    int AcceptedTotal,
    int DeduplicatedTotal,
    string Detail,
    string Live = "Off");

/// <summary>How loudly a warning should be shown.</summary>
public enum WarningSeverity
{
    /// <summary>Worth knowing. Nothing is broken.</summary>
    Info,

    /// <summary>Something needs attention before it costs history.</summary>
    Warning,

    /// <summary>
    /// Presence is not being recorded and will not start again on its own. This is the one worth
    /// interrupting somebody for: the gap it creates cannot be filled in later.
    /// </summary>
    Critical,
}

public sealed record CompanionWarning(WarningSeverity Severity, string Message);

/// <summary>Where the most recent pairing attempt got to.</summary>
public enum PairingNoticeKind
{
    /// <summary>A request is in flight. One, never more.</summary>
    Working,

    Succeeded,

    Failed,
}

/// <summary>
/// The last thing pairing had to say, whichever way the token arrived — pressed in a browser or
/// pasted into the window.
/// </summary>
/// <remarks>
/// Kept here rather than inside the window so a link that Windows hands to the running client
/// while the window is closed has somewhere to put its answer, and so the window can be rebuilt
/// on a timer without losing it.
/// </remarks>
public sealed record PairingNotice(PairingNoticeKind Kind, string Message);

/// <summary>The SteamVR overlay, as the window's Overlay page shows it.</summary>
/// <remarks>
/// Plain words and counts from the overlay host, with none of its types: this library does not
/// know OpenVR, and the page needs only what a moderator can check against the headset.
/// </remarks>
/// <param name="Attached">Whether the panel is up in SteamVR right now.</param>
/// <param name="State">One short phrase: attached, SteamVR not running, SteamVR not installed, refused, not set up, could not start, off.</param>
/// <param name="Detail">The sentence under it, from the overlay runtime.</param>
/// <param name="Showing">The group the panel speaks for, or the idle screen's wording.</param>
/// <param name="People">How many people the roster lists.</param>
/// <param name="RosterAge">How fresh the roster is, in the overlay's own words.</param>
/// <param name="Alert">Who the alert card names, or null.</param>
/// <param name="Problem">The problem banner's text, or null.</param>
/// <param name="FollowingServer">The server the overlay reads from, or null when not in a group instance.</param>
/// <param name="PinnedSample">The sample screen the debug page has pinned over the live one, or null.</param>
/// <param name="On">
/// Whether the overlay is switched on. Off is the moderator's own choice on the Overlay page:
/// nothing is drawn and no VR runtime is connected to, which is a different thing from being on
/// with no SteamVR running.
/// </param>
public sealed record OverlayStatus(
    bool Attached,
    string State,
    string Detail,
    DateTimeOffset? AttachedAt,
    int FramesDrawn,
    DateTimeOffset? LastDrawnAt,
    string Showing,
    int People,
    string RosterAge,
    string? Alert,
    string? Problem,
    string? FollowingServer,
    string? PinnedSample = null,
    OverlayPlacement? Placement = null,
    string? Holding = null,
    bool On = true)
{
    /// <summary>Where the main panel is, never null: its start shape until the host has said.</summary>
    public OverlayPlacement PlacementOrDefault => Placement ?? OverlayPlacement.MainPanelDefault;

    /// <summary>Before the overlay exists, or when it could not be set up on this PC.</summary>
    public static OverlayStatus None { get; } = new(
        false, "not set up", "The overlay could not be set up on this PC.", null, 0, null,
        "Not in a group instance", 0, "not loaded", null, null, null);

    /// <summary>
    /// Switched on, and its start threw: the graphics card would not make its device, say. The
    /// detail says why, in a few words.
    /// </summary>
    public static OverlayStatus CouldNotStart(string detail) => None with { State = CouldNotStartState, Detail = detail };

    /// <summary>The <see cref="State"/> of a panel whose start threw.</summary>
    public const string CouldNotStartState = "could not start";

    /// <summary>The overlay switched off on the Overlay page: nothing is running to report on.</summary>
    public static OverlayStatus Off { get; } = new(
        false, "off", "", null, 0, null,
        "Not in a group instance", 0, "not loaded", null, null, null, On: false);
}

/// <summary>The notification overlay, for the Overlay page.</summary>
/// <param name="Attached">Whether it is showing in a headset right now.</param>
/// <param name="State">The runtime's answer in one word.</param>
/// <param name="Detail">The runtime's answer in a sentence.</param>
/// <param name="FramesDrawn">How many pop-up frames have been drawn.</param>
/// <param name="PopUps">How many pop-ups are up right now.</param>
/// <param name="Settings">
/// The moderator's own choices, so the card can be filled in whether or not anything is running.
/// </param>
public sealed record NotifyOverlayStatus(
    bool Attached,
    string State,
    string Detail,
    DateTimeOffset? AttachedAt,
    int FramesDrawn,
    DateTimeOffset? LastDrawnAt,
    int PopUps,
    NotifyOverlaySettings? Settings = null)
{
    /// <summary>The moderator's choices, never null.</summary>
    public NotifyOverlaySettings SettingsOrDefault => Settings ?? NotifyOverlaySettings.Default;

    /// <summary>Whether the moderator wants it. The switch lives in the settings themselves.</summary>
    public bool On => SettingsOrDefault.On;

    /// <summary>Before the host exists, or when it could not be set up on this PC.</summary>
    public static NotifyOverlayStatus None { get; } = new(false, "not set up", "", null, 0, null, 0);

    /// <summary>Switched on, and its start threw. The detail says why, in a few words.</summary>
    public static NotifyOverlayStatus CouldNotStart(string detail)
        => None with { State = OverlayStatus.CouldNotStartState, Detail = detail };
}

/// <summary>What the client window is showing right now.</summary>
/// <param name="Events">
/// Every event this client processed, newest first — one row each, whatever became of it at each
/// destination.
/// </param>
/// <param name="PairingPage">Where "Pair with a server" sends the browser.</param>
/// <param name="LogFolder">The folder being watched for VRChat's log.</param>
/// <param name="LogFolderConfigured">
/// The folder named in settings, or null when the companion is looking in the well-known places.
/// </param>
/// <param name="Overlay">The SteamVR overlay, for the Overlay page.</param>
/// <param name="DebugMode">
/// Whether the companion was started with <c>MODBOT_DEBUG_MODE=1</c>, which keeps the Debug page on:
/// the Settings page's Debug page switch cannot turn it off. Whether the page shows is
/// <see cref="CompanionAppSnapshot.DebugPage"/>.
/// </param>
/// <param name="Voice">The voice, for the Alerts page.</param>
/// <param name="EventsFilters">The Events page's chips as settings remember them; the window takes them once, when it first draws the page.</param>
/// <param name="Credits">The people the project thanks, for the Credits page.</param>
/// <param name="Notifications">The bleep and the tray notice, for the Alerts page.</param>
/// <param name="NotificationFilters">Which kinds of event raise a notification, by each of the three ways.</param>
public sealed record CompanionAppSnapshot(
    IReadOnlyList<ServerRow> Servers,
    IReadOnlyList<JournalRow> Events,
    LogHealthStatus LogStatus,
    string LogDetail,
    long LinesRead,
    long BehaviourLines,
    long RecognisedEvents,
    IReadOnlyList<CompanionWarning> Warnings,
    PairingNotice? LastPairing,
    string PairingPage,
    StartupState? Startup = null,
    string LogFolder = "",
    string? LogFolderConfigured = null,
    OverlayStatus? Overlay = null,
    bool DebugMode = false,
    VoiceStatus? Voice = null,
    EventFilterSet? EventsFilters = null,
    CreditsList? Credits = null,
    NotificationSettings? Notifications = null,
    DesktopOverlayStatus? DesktopOverlay = null,
    NotifyOverlayStatus? NotifyOverlay = null,
    NotificationFilters? NotificationFilters = null,
    ClipsStatus? Clips = null,
    DesktopNotifySettings? DesktopNotifyOverlay = null,
    ListeningStatus? Listening = null)
{
    /// <summary>The notification overlay on a monitor, never null: off with the defaults until settings have been read.</summary>
    public DesktopNotifySettings DesktopNotifyOrDefault => DesktopNotifyOverlay ?? DesktopNotifySettings.Default;

    /// <summary>The Clips card, never null: off with the default settings until the host has said.</summary>
    public ClipsStatus ClipsOrNone => Clips ?? ClipsStatus.None;

    /// <summary>The Listening card, never null: off with the default settings until the host has said.</summary>
    public ListeningStatus ListeningOrNone => Listening ?? ListeningStatus.None;

    /// <summary>
    /// What went wrong with the moderator's own notification sound file, in one sentence, or null.
    /// Added after the positional list so nothing that builds this record has to change.
    /// </summary>
    public string? SoundProblem { get; init; }

    /// <summary>A newer version being downloaded, for the sidebar's foot, or null.</summary>
    public string? UpdateFound { get; init; }

    /// <summary>A newer version downloaded and waiting for a restart, for the sidebar's foot, or null.</summary>
    public string? UpdateReady { get; init; }

    /// <summary>Whether this copy looks for updates, so the sidebar can offer a check now.</summary>
    public bool CanCheckForUpdates { get; init; }

    /// <summary>An update that failed, for the sidebar's foot and the pop-up, or null.</summary>
    public UpdateTrouble? UpdateTrouble { get; init; }

    /// <summary>The version the sidebar offers to go back to, or null.</summary>
    public string? GoBackTo { get; init; }

    /// <summary>True when this start skipped the overlay, recorder and speech after two starts that did not last.</summary>
    public bool SafeStart { get; init; }

    /// <summary>Whether the window's X hides it to the tray, for the Settings page's Close to tray box and the Quit button.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>
    /// Whether the window has a Debug page: the General card's switch is on, or
    /// <see cref="DebugMode"/> is.
    /// </summary>
    public bool DebugPage { get; init; }

    /// <summary>Whether health goes to the paired servers, for the General card's Send health to the server switch.</summary>
    public bool SendHealth { get; init; } = true;
    /// <summary>Whether VRChat is started again by itself after it closes in a group instance, for the General card's Rejoin VRChat automatically box.</summary>
    public bool RejoinAutomatically { get; init; }

    /// <summary>True while VRChat has closed in a group instance and can be started back into it, for the Rejoin instance button.</summary>
    public bool CanRejoin { get; init; }

    /// <summary>Whether the lock and the hand show on the panels, for the Shared card's Edit mode switch.</summary>
    public bool OverlayEditMode { get; init; }

    /// <summary>Whether the overlay takes its colours from VRChat's palette, for the Shared card's Colours choice.</summary>
    public bool VRChatColours { get; init; }

    /// <summary>Where the show and hide button sits, for the Headset card's Button place choice.</summary>
    public ButtonPlace OverlayButtonPlace { get; init; }

    /// <summary>Whether Modbot's button is shown, for the Shared card's Show Modbot button switch.</summary>
    public bool OverlayButtonOn { get; init; } = true;

    /// <summary>What the headset and the desktop share, for the Shared and Pop-ups cards.</summary>
    public SharedOverlaySettings SharedOverlay { get; init; } = SharedOverlaySettings.Default;

    /// <summary>The button's stick shortcut, for the Headset card's Shortcut and Hold time choices.</summary>
    public ButtonShortcut OverlayButtonShortcut { get; init; } = ButtonShortcut.Default;

    /// <summary>The Push speed slider's value, 1 to 10.</summary>
    public int OverlayPushSpeed { get; init; } = CompanionSettings.DefaultPushSpeed;

    /// <summary>The Grip sensitivity slider's value, 1 to 14.</summary>
    public int OverlayGripSensitivity { get; init; } = CompanionSettings.DefaultGripSensitivity;

    /// <summary>Talk in Discord / Talk in VRChat: its switch and the two recorded keys, for the Settings page.</summary>
    public TalkSettings Talk { get; init; } = TalkSettings.Default;

    /// <summary>What went wrong with the Talk feature last, in one sentence, or null. Shown on the Settings card.</summary>
    public string? TalkProblem { get; init; }

    /// <summary>Why the last attempt to read VRChat's log failed, or null while reading works. For the Check my setup page.</summary>
    public string? ReadingFault { get; init; }

    /// <summary>What the look at the start of VRChat's log found. For the Check my setup page, which fails on the same condition as the log warning.</summary>
    public LogSetupResult LogSetup { get; init; } = LogSetupResult.NoLog;

    /// <summary>What the last press of Check my setup found, or null before the first press.</summary>
    public SetupResult? Setup { get; init; }

    /// <summary>Whether Check my setup is running its checks now.</summary>
    public bool SetupRunning { get; init; }

    /// <summary>The desktop overlay row, never null: <see cref="DesktopOverlayStatus.None"/> until the host has said.</summary>
    public DesktopOverlayStatus DesktopOverlayOrNone => DesktopOverlay ?? DesktopOverlayStatus.None;

    /// <summary>The overlay row, never null: <see cref="OverlayStatus.None"/> until the host has said.</summary>
    public OverlayStatus OverlayOrNone => Overlay ?? OverlayStatus.None;

    /// <summary>The notification overlay's row, never null.</summary>
    public NotifyOverlayStatus NotifyOverlayOrNone => NotifyOverlay ?? NotifyOverlayStatus.None;

    /// <summary>The voice, never null: <see cref="VoiceStatus.None"/> until the host has said.</summary>
    public VoiceStatus VoiceOrNone => Voice ?? VoiceStatus.None;

    /// <summary>The remembered chips, never null.</summary>
    public EventFilterSet EventsFiltersOrNone => EventsFilters ?? EventFilterSet.Empty;

    /// <summary>The three lists, never null: empty until Cloud has been read.</summary>
    public CreditsList CreditsOrNone => Credits ?? CreditsList.Empty;

    /// <summary>The bleep and the tray notice, never null: the defaults until settings have been read.</summary>
    public NotificationSettings NotificationsOrDefault => Notifications ?? NotificationSettings.Default;

    /// <summary>The filters, never null: the defaults until settings have been read.</summary>
    public NotificationFilters NotificationFiltersOrDefault => NotificationFilters ?? NotificationFilters.Default;

    /// <summary>
    /// Whether the Settings page shows the start-with-Windows switch.
    /// </summary>
    /// <remarks>
    /// Only an installed copy shows it. The Close to tray box beside it shows in every copy, so the
    /// card itself is always there.
    /// </remarks>
    public bool ShowStartupSwitch => Startup is { Visible: true };

    /// <summary>
    /// Whether this snapshot says exactly what another one says, so the window would draw what it
    /// is already showing.
    /// </summary>
    /// <remarks>
    /// <para><strong>Why the window asks.</strong> The window is built again from a snapshot once
    /// a second, and a control that is built again is a different control: a button under the
    /// pointer starts its hover from nothing, a list that was open belongs to something that no
    /// longer exists and closes. So the window asks this first and leaves the page alone when the
    /// answer is yes.</para>
    /// <para><strong>Why plain equality is not enough.</strong> <see cref="CompanionAppState.Snapshot"/>
    /// builds new lists every time it is called, and two lists holding the same things are never
    /// the same list, so the record's own equality is never true however still the client is.
    /// The lists are therefore compared item by item; then this snapshot is rebuilt with the
    /// other's lists in it and the two are compared whole, so every other field is compared
    /// without anybody having to remember it here. A list-bearing field added later is compared by
    /// reference, which says "not the same" and draws the page again — which is what the window
    /// did before this method existed, and is therefore safe.</para>
    /// </remarks>
    public bool LooksTheSameAs(CompanionAppSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (ReferenceEquals(this, other))
            return true;

        return Servers.SequenceEqual(other.Servers)
            && Events.SequenceEqual(other.Events)
            && Warnings.SequenceEqual(other.Warnings)
            && SameVoice(Voice, other.Voice)
            && SameCredits(Credits, other.Credits)
            && SameListening(Listening, other.Listening)
            && (this with
            {
                Servers = other.Servers,
                Events = other.Events,
                Warnings = other.Warnings,
                Voice = other.Voice,
                Credits = other.Credits,
                Listening = other.Listening,
            }) == other;
    }

    /// <summary>
    /// The listener: what can be said and the microphones, item by item, the rest left to the record.
    /// </summary>
    /// <remarks>
    /// The microphones are asked for again every five seconds while listening is on, and each
    /// answer is a new list. Compared by reference, the same three microphones read as a change
    /// every five seconds.
    /// </remarks>
    private static bool SameListening(ListeningStatus? a, ListeningStatus? b)
    {
        if (a is null || b is null)
            return ReferenceEquals(a, b);

        return a.Phrases.SequenceEqual(b.Phrases)
            && a.MicrophonesOrNone.SequenceEqual(b.MicrophonesOrNone)
            && (a with { Phrases = b.Phrases, Microphones = b.Microphones }) == b;
    }

    /// <summary>The voice: its two lists item by item, the rest left to the record.</summary>
    private static bool SameVoice(VoiceStatus? a, VoiceStatus? b)
    {
        if (a is null || b is null)
            return ReferenceEquals(a, b);

        return a.Devices.SequenceEqual(b.Devices)
            && a.Voices.SequenceEqual(b.Voices)
            && (a with { Devices = b.Devices, Voices = b.Voices }) == b;
    }

    /// <summary>The three thank-you lists, item by item.</summary>
    private static bool SameCredits(CreditsList? a, CreditsList? b)
    {
        if (a is null || b is null)
            return ReferenceEquals(a, b);

        return a.Sponsors.SequenceEqual(b.Sponsors)
            && a.EarlyAdopters.SequenceEqual(b.EarlyAdopters)
            && a.Contributors.SequenceEqual(b.Contributors)
            && (a with
            {
                Sponsors = b.Sponsors,
                EarlyAdopters = b.EarlyAdopters,
                Contributors = b.Contributors,
            }) == b;
    }

    public static CompanionAppSnapshot Empty { get; } =
        new([], [], LogHealthStatus.Idle, "Starting up.", 0, 0, 0, [], null, CompanionSettings.DefaultPairingPage);
}

/// <summary>
/// Everything the window renders, with no Avalonia in it.
/// </summary>
/// <remarks>
/// <para>Separate from the window, and in the library rather than the executable, on purpose.
/// What the moderator is told about what this program does is the substance of the trust argument,
/// so the wording and the rules behind it are worth testing directly rather than only through a
/// rendered control — and the window itself is Windows-only, while this is not.</para>
/// <para><strong>It reads nothing and sends nothing.</strong> It reports counters the engine
/// already keeps and lines the journal already holds. There is no path from this type to the
/// network or to the disk.</para>
/// </remarks>
public sealed class CompanionAppState
{
    private readonly IModbotClock _clock;
    private readonly SentJournal _journal;

    /// <summary>
    /// How long without a recognised line before the log reader is called unhealthy.
    /// </summary>
    /// <remarks>
    /// <para>A log parser that silently stops matching is the worst outcome available: presence
    /// history stops accruing, nobody notices for weeks, and the gap cannot be filled in later. Short
    /// enough to catch a format change within one session.</para>
    /// <para>It is not what keeps a quiet instance from raising the alarm, and no length would be:
    /// the measured gap between <c>[Behaviour]</c> lines with the moderator still sitting there
    /// reached forty-five minutes. That is <see cref="LogHealth.Evaluate"/>'s job, and it does it by
    /// watching the lines Modbot reads rather than the clock.</para>
    /// </remarks>
    public static readonly TimeSpan LogSilenceThreshold = TimeSpan.FromMinutes(10);

    public CompanionAppState(IModbotClock clock, SentJournal journal, CompanionSettings? settings = null)
    {
        _clock = clock;
        _journal = journal;
        Settings = settings ?? CompanionSettings.Default;
        Connections = [];
        UnusablePairings = [];
    }

    public CompanionSettings Settings { get; set; }

    /// <summary>The folder the log reader is watching right now.</summary>
    public string LogFolder { get; set; } = string.Empty;

    /// <summary>How the start-with-Windows switch should look; hidden unless this copy is installed.</summary>
    public StartupState Startup { get; set; } = StartupState.Hidden;

    /// <summary>The SteamVR overlay as of the last render; set by the host that owns it.</summary>
    public OverlayStatus Overlay { get; set; } = OverlayStatus.None;

    /// <summary>The notification overlay; set by the host that owns it.</summary>
    public NotifyOverlayStatus NotifyOverlay { get; set; } = NotifyOverlayStatus.None;

    /// <summary>Each server's live link in one word, by server id; set by the host that owns the overlay.</summary>
    public IReadOnlyDictionary<string, string> LiveWords { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The voice as of the last render; set by the host that owns it.</summary>
    public VoiceStatus Voice { get; set; } = VoiceStatus.None;

    /// <summary>The desktop overlay as of the last render; set by the host that owns its window.</summary>
    public DesktopOverlayStatus DesktopOverlay { get; set; } = DesktopOverlayStatus.None;

    /// <summary>
    /// The people the project thanks, as of the last read; set by the host that owns the reader.
    /// Empty until Modbot Cloud has answered, and empty for good when this PC has Cloud turned off.
    /// </summary>
    public CreditsList Credits { get; set; } = CreditsList.Empty;

    /// <summary>
    /// Keeping the last few minutes of the screen, as of the last render; set by the host that owns
    /// the recorder. Off until it says otherwise, which is also what a client that cannot record
    /// shows.
    /// </summary>
    public ClipsStatus Clips { get; set; } = ClipsStatus.None;

    /// <summary>
    /// Listening for a spoken phrase, as of the last render; set by the host that owns the
    /// listener. Off until it says otherwise, which is also what a client that cannot listen shows.
    /// </summary>
    public ListeningStatus Listening { get; set; } = ListeningStatus.None;

    /// <summary>
    /// What went wrong with the moderator's own notification sound file, or null. Set by the host
    /// that owns the sound; the built-in sound plays either way.
    /// </summary>
    public string? SoundProblem { get; set; }

    /// <summary>
    /// Started with <c>MODBOT_DEBUG_MODE=1</c>. The environment variable alone, never the saved
    /// setting: the test remote opens on this (<see cref="TestRemote.TestRemoteSwitch"/>).
    /// </summary>
    public bool DebugMode { get; set; }

    /// <summary>
    /// Whether the window has a Debug page, and with it the test events and the kept overlay picture:
    /// <see cref="DebugMode"/>, or the saved Debug page switch.
    /// </summary>
    public bool DebugPageOn => DebugMode || Settings.DebugPage;

    /// <summary>VRChat closed in a group instance and has not been started back into it yet.</summary>
    public bool CanRejoin { get; set; }

    public List<ServerConnection> Connections { get; }

    /// <summary>The last pairing attempt's outcome, or null when there has not been one this run.</summary>
    public PairingNotice? LastPairing { get; set; }

    /// <summary>
    /// Pairings that loaded but cannot be used — almost always a token encrypted for a different
    /// Windows account. Shown by name so the moderator knows which server to re-pair, rather than
    /// being told that something, somewhere, is wrong.
    /// </summary>
    public List<LoadedPairing> UnusablePairings { get; }

    public LogHealth LogHealth { get; set; } = LogHealth.Empty;

    /// <summary>
    /// What the look at VRChat's log folder found when the client started, and found again when VRChat
    /// started. It raises the same warning as <see cref="LogHealthStatus.NotUnderstood"/>, at once,
    /// instead of after the ten minutes that takes.
    /// </summary>
    public LogSetupResult LogSetup { get; set; } = LogSetupResult.NoLog;

    /// <summary>
    /// Why the last attempt to read VRChat's log failed, in one line, or null while reading works.
    /// The full story is in the client's own log file; this is the pointer to it.
    /// </summary>
    public string? ReadingFault { get; set; }

    /// <summary>
    /// The version of Modbot that has been downloaded and is waiting to be installed the next
    /// time the client starts, or null when there is none. Set by the updater; shown as a line
    /// in the window, never as a restart.
    /// </summary>
    public string? UpdateReady { get; set; }

    /// <summary>
    /// A newer version the updater has found and is downloading, or null. Cleared when the
    /// download finishes, and when it fails.
    /// </summary>
    public string? UpdateFound { get; set; }

    /// <summary>
    /// Whether this copy looks for updates at all: an installed copy with checking left on. The
    /// sidebar only offers Check for updates when it does.
    /// </summary>
    public bool CanCheckForUpdates { get; set; }

    /// <summary>
    /// An update that did not install, a version that did not start properly or a go-back that
    /// failed, or null. Set from the update record at start; cleared once the running version has
    /// run for a minute.
    /// </summary>
    public UpdateTrouble? UpdateTrouble { get; set; }

    /// <summary>The older version the sidebar offers to go back to, or null.</summary>
    public string? GoBackTo { get; set; }

    /// <summary>
    /// True when the last two starts of this version did not last, so this start opened only the
    /// window: no overlay, no recorder, no speech.
    /// </summary>
    public bool SafeStart { get; set; }

    public CompanionAppSnapshot Snapshot()
    {
        var logStatus = LogHealth.Evaluate(_clock.UtcNow, LogSilenceThreshold);

        return new CompanionAppSnapshot(
            [.. Connections.Select(Describe)],
            _journal.Events(200),
            logStatus,
            DescribeLog(logStatus),
            LogHealth.LinesRead,
            LogHealth.BehaviourLines,
            LogHealth.RecognisedEvents,
            [.. Warnings(logStatus)],
            LastPairing,
            Settings.PairingPage.ToString(),
            Startup,
            LogFolder,
            Settings.VRChatLogFolder,
            Overlay,
            DebugMode,
            Voice,
            Settings.EventsFilters,
            Credits,
            Settings.Notifications,
            DesktopOverlay,
            NotifyOverlay with { Settings = Settings.NotifyOverlay },
            Settings.NotificationFilters,
            Clips with { Settings = Settings.Clips },
            Settings.DesktopNotifyOverlay,
            Listening with { Settings = Settings.Listening })
        {
            SoundProblem = SoundProblem,
            UpdateFound = UpdateFound,
            UpdateReady = UpdateReady,
            CanCheckForUpdates = CanCheckForUpdates,
            UpdateTrouble = UpdateTrouble,
            GoBackTo = GoBackTo,
            SafeStart = SafeStart,
            CloseToTray = Settings.CloseToTray,
            DebugPage = DebugPageOn,
            SendHealth = Settings.SendHealth,
            RejoinAutomatically = Settings.RejoinAutomatically,
            CanRejoin = CanRejoin,
            OverlayEditMode = Settings.OverlayEditMode,
            OverlayPushSpeed = Settings.OverlayPushSpeed,
            OverlayGripSensitivity = Settings.OverlayGripSensitivity,
            VRChatColours = Settings.VRChatColours,
            OverlayButtonPlace = Settings.OverlayButtonPlace,
            OverlayButtonOn = Settings.SharedOverlay.ShowButton,
            SharedOverlay = Settings.SharedOverlay,
            OverlayButtonShortcut = Settings.OverlayButtonShortcut,
            Talk = Settings.Talk,
            TalkProblem = TalkProblem,
            ReadingFault = ReadingFault,
            LogSetup = LogSetup,
            Setup = Setup,
            SetupRunning = SetupRunning,
        };
    }

    /// <summary>What the last press of Check my setup found, or null before the first press. Set by the host.</summary>
    public SetupResult? Setup { get; set; }

    /// <summary>Whether Check my setup is running its checks now. Set by the host.</summary>
    public bool SetupRunning { get; set; }

    /// <summary>
    /// Whether Check my setup's try of the microphone has it open now. Nothing is listened to, but the
    /// microphone is open, so the window says so like any other time. Set by the host.
    /// </summary>
    public bool SetupMicrophoneOpen { get; set; }

    /// <summary>What went wrong with the Talk feature last, or null. Set by the host from the controller's readout.</summary>
    public string? TalkProblem { get; set; }

    private IEnumerable<CompanionWarning> Warnings(LogHealthStatus logStatus)
    {
        // A microphone that is open says so, on every page, for as long as it is open. Nothing
        // else in this client needs that, and this does: a program listening quietly is the thing
        // a moderator is right to be afraid of, so it is never quiet about it. It goes away by
        // itself the moment VRChat closes or the switch is turned off, and the moment Check my setup's
        // try of the microphone lets it go.
        //
        // The second wording is the few seconds after the name was heard, when an instruction
        // would actually be acted on. It is worked out from the clock every time a snapshot is
        // taken, so it appears when the client starts waiting and is gone when it stops -- the one
        // thing this banner must never do is say "waiting" about a client that is not.
        if (Listening.IsWaitingForCommand)
            yield return CompanionWords.Listening(heardName: true, Listening.Called);
        else if (Listening.IsListening || SetupMicrophoneOpen)
            yield return CompanionWords.Listening(heardName: false, Listening.Called);

        if (ReadingFault is { } fault)
            yield return CompanionWords.ReadingFailed(fault);

        // The first look is a guess from the start of the log, so a line understood since then
        // (Healthy) settles it the other way.
        if (logStatus is LogHealthStatus.NotUnderstood
            || (LogSetup.IsProblem() && logStatus is not LogHealthStatus.Healthy))
        {
            // Critical, because it is the silent-failure case: nothing errors, presence simply
            // stops accruing, and the history lost while nobody noticed cannot be recovered.
            yield return CompanionWords.LogNotUnderstood();
        }

        foreach (var unusable in UnusablePairings)
            yield return CompanionWords.UnusablePairing(unusable.Fault, unusable.ServerId);

        foreach (var stopped in Connections.Where(c => c.State is ConnectionState.Stopped))
            yield return CompanionWords.ServerStopped(stopped.ServerId);

        foreach (var stale in Connections.Where(c => c.State is ConnectionState.NeedsRenegotiation))
            yield return CompanionWords.ServerUpgradedPast(stale.ServerId);

        // Counted rather than silent. "We quietly lost some" is precisely the failure this
        // subsystem must not have, and the buffer forgets on purpose when it fills or ages out.
        foreach (var connection in Connections.Where(c => c.DroppedAsMalformed > 0))
            yield return CompanionWords.EventsRefused(connection.ServerId, connection.DroppedAsMalformed);

        // The clip is still recorded, silent, so this is a warning and not a fault. Worked out with
        // the saved Clips switch, which is what a snapshot shows, not the host's older copy of it.
        if ((Clips with { Settings = Settings.Clips }).WarnsNoSound)
            yield return CompanionWords.ClipsHaveNoSound();

        // Informational, and it stays informational: an update is never installed under a
        // running client, so the moderator chooses the moment by quitting and reopening.
        if (UpdateReady is { } update)
            yield return CompanionWords.UpdateReady(update);
    }

    private string DescribeLog(LogHealthStatus status) => status switch
    {
        LogHealthStatus.Idle => "VRChat is not running, so there is nothing to read.",
        LogHealthStatus.Healthy =>
            $"Reading VRChat's log: {LogHealth.LinesRead:N0} lines seen, "
            + $"{LogHealth.BehaviourLines:N0} of them the kind Modbot looks at, "
            + $"{LogHealth.RecognisedEvents:N0} understood.",
        LogHealthStatus.Quiet =>
            $"Reading VRChat's log. Nothing has happened in a while: {LogHealth.LinesRead:N0} lines seen, "
            + $"{LogHealth.BehaviourLines:N0} of them the kind Modbot looks at, "
            + $"{LogHealth.RecognisedEvents:N0} understood.",
        _ => "VRChat is writing the lines Modbot reads and it no longer understands any of them.",
    };

    private ServerRow Describe(ServerConnection connection) => new(
        connection.ServerId,
        connection.Pairing.BaseUri.ToString(),
        connection.ManagedGroupId,
        connection.Pairing.GroupLabel,
        connection.Pairing.ManagedGroupIconUrl,
        connection.State,
        connection.IsPaused,
        connection.Pending,
        connection.AcceptedTotal,
        connection.DeduplicatedTotal,
        Detail(connection),
        LiveWords.GetValueOrDefault(connection.ServerId, "Off"));

    /// <summary>
    /// The sentence under each server.
    /// </summary>
    /// <remarks>
    /// The distinction this exists to make legible is "buffering, will send later" against
    /// "stopped, will never send". On a screen that is not moving those look identical and they
    /// mean opposite things: one needs nothing doing, and the other means this moderator's
    /// coverage has quietly ended.
    /// </remarks>
    private static string Detail(ServerConnection connection) => CompanionWords.ServerDetail(connection.State, connection.Pending);
}
