using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Modbot.Companion.CloudBackup;
using Modbot.Companion.Clips;
using Modbot.Companion.Crash;
using Modbot.Companion.Credits;
using Modbot.Companion.Listening;
using Modbot.Companion.App.Listening;
using Modbot.Companion.Health;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.LogReading;
using Modbot.Companion.Pairing;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.Companion.Standing;
using Modbot.Companion.Startup;
using Modbot.Companion.Overlay;
using Modbot.Companion.TestRemote;
using Modbot.Companion.Time;
using Modbot.Companion.Updating;
using Modbot.Companion.Voice;
using Modbot.Companion.App.Voice;
using Modbot.Core;
using Modbot.Core.Time;
using Modbot.Overlay;
using Modbot.Shared.Clips;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Views;
using Serilog;

namespace Modbot.Companion.App;

/// <summary>
/// The tray application.
/// </summary>
/// <remarks>
/// <para><strong>What this program reads.</strong> One folder: VRChat's own log directory, and
/// within it only the files VRChat names <c>output_log_*.txt</c>. It opens them for reading,
/// shared, and never writes to them. Anybody suspicious can open the same file in Notepad and see
/// exactly what Modbot is looking at.</para>
/// <para><strong>What it writes to your disk.</strong> Its own folder under your user profile,
/// holding four things: which servers you paired with and their tokens (the tokens encrypted to
/// your Windows account), observations queued to send, the plain-English record of what has
/// been sent, and <c>update-record.json</c> — only version names and a date, written before an
/// update installs so a failed one can be told apart (see <c>Updates.cs</c>) — and, once you turn the voice on, the downloaded voice under <c>voices</c>; once
/// you turn Clips on, two rolling recordings — VRChat's window and VRChat's sound — under
/// <c>clips</c> that are deleted as they are replaced and when recording stops; and, once you turn
/// Listening on, the small phrase model under <c>phrases</c>. No sound from your microphone is ever
/// written anywhere. And, once SteamVR is running, the picture on Modbot's button in the SteamVR
/// dashboard, <c>dashboard-button.png</c>, written for SteamVR to read, and, on Windows,
/// <c>modbot.vrmanifest</c>, which SteamVR is given so that its own list of apps gets an entry for
/// Modbot (not one that starts with SteamVR). Plus
/// one registry key under your own account saying that <c>modbot-companion://</c>
/// links open this program, which is how pairing from the browser reaches it, and — in an installed
/// copy, unless you turn it off — one value under your own account's startup list so Modbot starts
/// in the tray when you sign in. Nothing else on the machine is touched.</para>
/// <para><strong>What leaves the machine.</strong> Presence observations, to the Modbot servers
/// you paired with — and only for instances belonging to the group each of those servers manages;
/// a server is never sent a raw log line or anything about your private, friends-only or public
/// VRChat use. Separately, and whether or not anything is paired, the same presence events — for
/// every instance, private ones included, but never a raw log line — are backed up to Modbot Cloud,
/// unless you turn that off in <c>settings.json</c> or with <c>MODBOT_CLOUD_DISABLED</c> (see
/// <c>CloudEventBackup</c> and <c>CloudSettings</c>). And once, if you turn the voice on: one
/// download of the voice from GitHub, with nothing attached (see <c>VoiceDownload</c>); what the
/// voice then says is made and played on this PC and goes nowhere. And once, if you turn Listening
/// on: one download of the phrase model from GitHub, with nothing attached (see
/// <c>PhraseDownload</c>). And, only if you tick <strong>Tell the group's Modbot when I save a
/// clip</strong>: when you save a clip in a group's instance, that group's server is told when,
/// where, and the file's fingerprint (its SHA-256 and size) — never the clip.
/// Never chat, never a recorded clip — neither its picture nor its sound — never any other picture
/// of your screen, never a recording of anything your microphone heard, never keystrokes, never
/// your friends list and never a list of your processes.</para>
/// <para><strong>It never reads the keyboard.</strong> Turning the desktop overlay on asks Windows
/// for one keyboard combination, by name, so that panel can be brought up while VRChat has
/// the keyboard (<c>DesktopOverlayShortcut</c>). Talk in Discord or VRChat asks for up to three more,
/// one for each of its buttons, and only for the ones you recorded while it is on. Windows then sends
/// one message when those keys are pressed and says nothing about any other key. There is no keyboard
/// hook here and there will not be one; <c>CompanionSourceGuardTests</c> fails the build if one appears.</para>
/// <para><strong>It can record VRChat's window and VRChat's sound, and only when you switch that
/// on.</strong> Until 2026-09-19 this paragraph said the program never captured a screen by any
/// route, and then that a clip had no sound in it. Neither is true any more, and the honest
/// replacement is this. The Settings page has a <strong>Clips</strong> switch. It is
/// <strong>off</strong> in a fresh install and off in an updated one, and while it is off nothing
/// is captured and no recorder is even built.
/// <list type="bullet">
/// <item><description><strong>What is recorded.</strong> <strong>VRChat's window</strong>, not your
/// monitor — this program asks Windows for VRChat's own window by name and records the part of the
/// screen it is drawn in, shrunk to at most 1280 pixels wide, at 15 frames a second. Whatever is
/// drawn on top of VRChat while you are in it — a chat program's in-game overlay, a notification,
/// Modbot's own panel — is inside that rectangle and is in the clip; nothing outside it ever is, and
/// while you are working in another program the last picture of VRChat is written again rather than
/// what you moved to. Not the keyboard, not the clipboard, not a list of the programs you are
/// running or of their windows, and nothing read out of VRChat's screenshot folder or any other
/// folder.</description></item>
/// <item><description><strong>And its sound, which means voices.</strong> A clip carries
/// <strong>VRChat's own sound</strong> — in an instance, that is what the people around you said.
/// Say so out loud rather than leaving it to be discovered: a clip is now a recording of a
/// conversation as well as a picture of a screen, and it sits on your disk until you delete it.
/// <strong>Discord's sound</strong> can go in beside it, and that is its own switch, off unless you
/// turn it on. <strong>Nothing else this PC is playing is ever recorded</strong> — not music, not a
/// browser, not another chat program, not Windows' own sounds — because Windows is asked for one
/// named program's sound rather than for what is coming out of the speakers, and there is no
/// setting anywhere that would ask for the speakers. <strong>No microphone is opened for this</strong>;
/// that is a separate switch described below.</description></item>
/// <item><description><strong>When.</strong> Only while VRChat is running, which this program knows
/// because lines are arriving in VRChat's own log — never by looking for a running program. VRChat
/// closing stops the recording and deletes what was kept.</description></item>
/// <item><description><strong>Where it goes.</strong> Two files under <c>%APPDATA%\Modbot\clips</c>,
/// each holding at most the two to ten minutes you chose, each replaced by a fresh one as it fills,
/// and both deleted when recording stops or this program quits. Pressing <strong>Save a clip</strong>
/// moves the older of the two into your Videos folder under <c>Modbot Clips</c>, or wherever you
/// pointed it.</description></item>
/// <item><description><strong>What leaves the machine: never the clip.</strong> No clip, no frame
/// and no second of its sound is sent to a paired server, to Modbot Cloud, or anywhere else. There
/// is no upload path in this program and it did not gain one. Until 2026-10-01 not even the fact
/// that a clip exists was sent; now a box on the Clips card, <strong>Tell the group's Modbot
/// when I save a clip</strong>, off until you tick it, sends the group's own server one line when
/// you save a clip in its instance: when, where, and the file's SHA-256 and size. Attaching the clip
/// to a moderation case is still a deliberate human action taken in Modbot's web interface, in a
/// browser, signed in as yourself, by choosing the file — the fingerprint is how the server
/// recognises it as the one this PC saved.</description></item>
/// </list>
/// One file — <c>ScreenRecording.cs</c> — is allowed to record a picture, one file —
/// <c>ClipSound.cs</c> — is allowed to record a program's sound, one file — <c>ClipsFolder.cs</c> —
/// is allowed to name your Videos folder, and <c>CompanionSourceGuardTests</c> fails the build if
/// any other file the client ships learns any of those tricks.</para>
/// <para><strong>It can listen for its own name, and only when you switch that on.</strong> Until
/// 2026-09-19 this program could not open a microphone at all, and the build failed if any code
/// that could appeared in it. That ban is now narrowed by exactly one file, because a moderator
/// wearing a headset cannot reach a keyboard and asked to be able to say <strong>"Modbot, clip
/// that"</strong> instead. The Settings page has a <strong>Listening</strong> switch. It is
/// <strong>off</strong> in a fresh install and off in an updated one, and while it is off no
/// microphone is opened and nothing is asked of Windows' audio system at all.
/// <list type="bullet">
/// <item><description><strong>Nothing is listened for but the name.</strong> Sound goes to a
/// matcher that has been given two spellings of "Modbot" and can answer nothing else. Only once
/// one of those has been heard is the matcher that knows what this program can be asked to do
/// handed any sound at all, and only for the next few seconds. Say the name and nothing else and
/// nothing happens; the waiting ends by itself.</description></item>
/// <item><description><strong>Nothing is recorded, kept or sent.</strong> Sound arrives in
/// fractions of a second, is checked against a handful of short phrases, and is thrown away. It is
/// never written to a file, never held for more than a moment, and never sent anywhere — there is
/// no upload path in this program and it did not gain one. This is not a transcriber: the thing
/// doing the checking is a three-megabyte phrase matcher that can only answer "was one of those
/// things just said".</description></item>
/// <item><description><strong>The microphone is shared, never taken.</strong> Windows is asked for
/// the microphone in shared mode — the same way VRChat and Discord ask for it — so VRChat keeps
/// working exactly as it did. Exclusive mode, the mode that would lock other programs out, is
/// never asked for.</description></item>
/// <item><description><strong>Which microphone is yours to pick.</strong> While the switch is on,
/// this program asks Windows which microphones your PC has so the Settings page can list them, and
/// opens the one you picked. Picking nothing means whichever Windows calls the default, followed
/// wherever Windows moves it, and one you picked that is not plugged in falls back to the default
/// rather than going quiet. The one file allowed to open a microphone is the only file allowed to
/// ask for that list, and the build fails if a second one learns to.</description></item>
/// <item><description><strong>When.</strong> Only while VRChat is running, the same rule the
/// recorder uses, so the microphone is not open whenever this program is. VRChat closing closes it.
/// While it is open this program says so at the top of every page of its own window.</description></item>
/// <item><description><strong>What it does.</strong> Saves a clip, the same as pressing
/// <strong>Save a clip</strong>, or puts the headset panel up or takes it away, the same as the
/// panel's own show and hide. Either way it says out loud whether that worked. If Clips is off, if
/// nothing is being recorded, or if there is no panel to show, it says that instead of appearing to
/// work.</description></item>
/// </list>
/// One file — <c>PhraseListening.cs</c> — is allowed to open a microphone, and
/// <c>CompanionSourceGuardTests</c> fails the build if any other file the client ships names a
/// recording API at all.</para>
/// <para><strong>It is always visible while it runs.</strong> Closing the window leaves a tray
/// icon; the program never becomes invisible, and pausing stops transmission immediately and shows
/// that it has.</para>
/// <para><strong>It runs once.</strong> Starting it again — which is what Windows does when a
/// browser opens a <c>modbot-companion://</c> link — hands the link to the copy already running and
/// exits. One tray icon, one log reader, one set of queues.</para>
/// </remarks>
internal sealed class ModbotCompanionApp : Application
{
    /// <summary>
    /// What this process was started with, if anything: a pairing link from the browser, or a
    /// request to show the window. Handled once the host is up.
    /// </summary>
    internal static string? StartupMessage { get; set; }

    /// <summary>Started by Windows at sign-in: stay in the tray and open no window.</summary>
    internal static bool StartHidden { get; set; }

    /// <summary>Where this copy keeps everything, and whether it is a test copy. Set by <c>Main</c>.</summary>
    internal static DataFolder Data { get; set; } = new(
        DataFolder.Real(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)), IsTestCopy: false);

    /// <summary>What the update record said at this start. Set by <c>Main</c>, read once the host is up.</summary>
    internal static UpdateVerdict StartVerdict { get; set; } = UpdateVerdict.Nothing;

    /// <summary>
    /// Avalonia draws a templated control -- a text box, a button, a check box -- only through a
    /// control theme, and an application with none draws nothing where those should be. The
    /// pairing token box was the first casualty anyone noticed: the card rendered its words and
    /// the box between them was simply absent. The colours and sizes on every control are still
    /// set by hand in Controls.cs; the theme supplies the templates those settings apply to.
    /// </summary>
    public override void Initialize()
    {
        Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;

        // The theme paints focus rings and selections in the machine's own accent colour, which
        // on a Windows set to red gave every focused box a red edge. Modbot's accent instead,
        // in the three shades the theme derives from it.
        var accent = Ui.T.Palette.Accent;
        Resources["SystemAccentColor"] = accent;
        Resources["SystemAccentColorDark1"] = accent;
        Resources["SystemAccentColorDark2"] = accent;
        Resources["SystemAccentColorDark3"] = accent;
        Resources["SystemAccentColorLight1"] = accent;
        Resources["SystemAccentColorLight2"] = accent;
        Resources["SystemAccentColorLight3"] = accent;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Closing the window leaves the client reporting from the tray, which is the point of
            // it. Quitting is a deliberate act from the tray menu -- and quitting really does stop
            // reporting, rather than minimising to somewhere less visible.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Built here and not in a static initializer: the host owns the main window, and a
            // window can only exist once Avalonia's windowing platform is up. A static
            // initializer runs on the first touch of any static member of this class -- Main
            // setting StartupMessage was enough -- which is before Avalonia has started, and the
            // whole client then died at launch with "Unable to locate IWindowingPlatform".
            CrashGuard.InstallForUi();

            try
            {
                Host = new CompanionHost();

                // The lifetime shows its main window at start. A start from the startup entry has none,
                // so the client sits in the tray until the icon is clicked.
                if (!StartHidden)
                    desktop.MainWindow = Host.Window;
                Host.Start(desktop, StartupMessage);
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "The companion could not start");
                throw;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static CompanionHost? Host { get; private set; }
}

/// <summary>
/// Holds the window, the state behind it, and the timer that refreshes it.
/// </summary>
/// <remarks>
/// The engine that reads the log and reports is constructed by whatever composes this application;
/// this type owns only what the moderator sees and the actions they can take. Keeping the two
/// apart is what lets the reading and reporting half stay a small library that can be audited
/// without reading any UI code.
/// </remarks>
internal sealed partial class CompanionHost : IOverlayListener
{
    /// <summary>
    /// What a second copy sends when it was started with no link: the person double-clicked the
    /// icon again, and wants the window.
    /// </summary>
    internal const string ShowCommand = "show";

    /// <summary>
    /// How often the voice is given a turn: to finish a download, to start the next line. A turn
    /// with nothing waiting costs a few comparisons.
    /// </summary>
    private readonly DispatcherTimer _voiceLoop = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>
    /// Writes the voice settings a moment after the last change, so a volume slider being dragged
    /// is one write rather than a hundred.
    /// </summary>
    private readonly DispatcherTimer _voiceSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>Which servers' token rejections the voice has already said, so each is said once.</summary>
    private readonly HashSet<string> _tokenRejectionsSpoken = new(StringComparer.Ordinal);

    private readonly IModbotClock _clock = new SystemModbotClock();

    /// <summary>The Clips settings the live connection tells the server, set at the end of every clips turn.</summary>
    private readonly ClipSettingsFeed _clipSettingsFeed = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// How often the overlay loop is given a turn.
    /// </summary>
    /// <remarks>
    /// Short, because it is cheap: a turn with nothing to do reads nothing and draws nothing, and
    /// the reads inside it have their own intervals. What this rate actually buys is how quickly a
    /// finished long poll becomes a card on screen.
    /// </remarks>
    private readonly DispatcherTimer _overlayLoop = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>
    /// The controllers, looked at thirty times a second while a VR runtime is attached, so the
    /// cursor and a held panel move smoothly; a look costs nothing when none is attached. While a
    /// list on the main panel is moving (a drag, a stick, a fling) it is looked at about ninety times
    /// a second, the rate of a headset, and goes back when the list stops.
    /// </summary>
    private readonly DispatcherTimer _inputLoop = new() { Interval = InputSlow };

    private static readonly TimeSpan InputSlow = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan InputFast = TimeSpan.FromMilliseconds(11);

    /// <summary>Counts the controller reads' time on a clock that ticks every millisecond, not every fifteen.</summary>
    private readonly long _inputClock = System.Diagnostics.Stopwatch.GetTimestamp();

    private readonly TimerResolution _timerResolution = new();

    /// <summary>Stops reading the controllers, and gives back the finer clock tick a moving list asked for.</summary>
    private void StopInputLoop()
    {
        _inputLoop.Stop();
        _inputLoop.Interval = InputSlow;
        _timerResolution.Set(false);
    }

    /// <summary>Writes the panel's placement half a second after it last changed.</summary>
    private readonly DispatcherTimer _placementSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>The same for the notification panel, which a controller can now move too.</summary>
    private readonly DispatcherTimer _notifyPlacementSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>The same for the show and hide button, which a controller can move too.</summary>
    private readonly DispatcherTimer _buttonSpotSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>The same for the chat panel, which a controller can move and resize too.</summary>
    private readonly DispatcherTimer _chatSpotSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>The same for the chat window on a monitor, which is moved and resized with the mouse.</summary>
    private readonly DispatcherTimer _desktopChatSpotSave = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>
    /// How often the reading half is given a turn.
    /// </summary>
    /// <remarks>
    /// A turn with nothing to do costs one <c>FileStream</c> open on a file whose length has not
    /// changed. What this rate buys is how soon the overlay learns the moderator has walked into a
    /// different instance — VRChat writes the transition and the overlay should follow it within a
    /// second or two, not within a batch interval.
    /// </remarks>
    private readonly DispatcherTimer _engineLoop = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>One queue file per paired server, kept so unpairing can delete the right one.</summary>
    private readonly Dictionary<string, FileEventBuffer> _buffers = new(StringComparer.Ordinal);

    /// <summary>Stops the inbox that second copies drop pairing links into, when this copy quits.</summary>
    private readonly CancellationTokenSource _inboxStop = new();

    private string _directory = string.Empty;

    /// <summary>Where this copy keeps everything, and whether it is a test copy (<see cref="DataFolder"/>).</summary>
    private DataFolder _data = ModbotCompanionApp.Data;
    private CompanionAppState? _state;
    private PairingCoordinator? _pairing;
    private Journal.SentJournal? _journal;
    private CompanionEngine? _engine;

    /// <summary>Tells each paired server how this companion is doing; null in a test copy.</summary>
    private CompanionHealthSender? _health;
    private readonly CancellationTokenSource _healthStop = new();
    private VRChatLogTail? _tail;
    private VRChatLogSetupCheck? _logSetup;
    private string? _lastLoggedFile;
    private long _lastLoggedLines;
    private int _consecutiveTickFailures;
    private TrayIcon? _tray;
    private HttpClient? _http;
    private IIngestTransport? _transport;
    private OverlayDriver? _overlay;

    /// <summary>
    /// The small live connection to each paired server that Send clips for my actions needs. Alive
    /// whenever that switch is on, whatever panels are up and whatever instance this is.
    /// </summary>
    private ClipLinks? _clipLinks;
    private ClipSender? _clipSender;
    private ClipTest? _clipTest;
    private StandingWatcher? _standing;

    /// <summary>Why the last test clip did not pass, or null.</summary>
    private string? TestClipFailure() => _clipTest is { State: ClipTestState.Failed } failed ? failed.Failure : null;
    private IReadOnlyList<ServerPairing> _livePairings = [];
    private readonly CancellationTokenSource _clipTestStop = new();
    private HttpClient? _uploadHttp;

    private readonly DispatcherTimer _clipLinkLoop = new() { Interval = TimeSpan.FromSeconds(1) };
    private OverlayHost? _overlayHost;
    private NotificationHost? _notifyHost;
    private ButtonHost? _buttonHost;
    private OverlayPreviewWindow? _preview;

    /// <summary>Modbot's tab in the SteamVR dashboard; null where it could not be set up.</summary>
    private DashboardHost? _dashboard;

    private DateTimeOffset _dashboardTriedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Hears SteamVR's laser on the dashboard tab, and looks for SteamVR every ten seconds while it
    /// is not running. A turn with nothing attached is one comparison of two times.
    /// </summary>
    private readonly DispatcherTimer _dashboardLoop = new() { Interval = TimeSpan.FromMilliseconds(50) };

    /// <summary>
    /// The two headset panels' failed starts, and the timer that tries them again: at most once a
    /// minute, and not after <see cref="PanelRetries.MostTries"/> tries (see <see cref="PanelRetries"/>).
    /// It runs only while a panel is waiting for another try.
    /// </summary>
    private readonly PanelRetries _overlayRetries = new();
    private readonly PanelRetries _notifyRetries = new();
    private readonly DispatcherTimer _panelRetry = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool _panelRetryWired;

    /// <summary>
    /// The headset panels' look: a look at VRChat's selected palette every two seconds, like the one
    /// the window over VRChat takes, kept going while a headset panel or the pop-ups on a monitor are
    /// up. <c>_headsetColours</c> is the last palette read and <c>_headsetShown</c> the colours the
    /// headset panels and the pop-ups on a monitor are drawn in now (none while the Colours choice is
    /// Modbot), so a repeat changes nothing.
    /// </summary>
    private readonly DispatcherTimer _headsetPaletteWatch = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _headsetPaletteWired;
    private bool _headsetLooking;
    private bool _headsetPaletteFailing;
    private OverlayColours? _headsetColours;
    private OverlayColours? _headsetShown;
    private OverlayLook _headsetLook = OverlayLook.Headset;

    /// <summary>The window that sits over VRChat on a monitor, and the key that brings it up.</summary>
    private DesktopOverlayWindow? _desktopOverlay;

    private EscapeBubbleWindow? _escapeBubble;

    /// <summary>Modbot's bubble in VRChat's HUD row, kept while the desktop overlay is on.</summary>
    private EscapeBubbleHost? _escapeBubbleHost;
    private DesktopOverlayShortcut? _desktopOverlayShortcut;

    /// <summary>The key that starts and stops Dictate, held only while the desktop overlay is on.</summary>
    private DesktopOverlayShortcut? _dictateShortcut;

    /// <summary>True while the Settings card is waiting for a new Dictate key, which gives the old one back.</summary>
    private bool _dictateRecording;

    /// <summary>
    /// The notification overlay on a monitor: its own window, in a corner, shown when there is
    /// something to say and hidden again when there is not. Nothing to do with the window above.
    /// </summary>
    private DesktopNotifyWindow? _desktopNotify;

    private OverlaySample? _pinnedSample;
    private DateTimeOffset? _overlayAttachedAt;
    private DateTimeOffset? _overlayLastDrewAt;
    private int _overlayFramesSeen;
    private DateTimeOffset? _notifyAttachedAt;

    // The headset panels' numbers go to the log this often while attached; no page shows them.
    private static readonly TimeSpan PanelNumbersEvery = TimeSpan.FromMinutes(5);
    private DateTimeOffset _overlayNumbersAt;
    private DateTimeOffset _notifyNumbersAt;
    private DateTimeOffset? _notifyLastDrewAt;
    private int _notifyFramesSeen;

    /// <summary>
    /// The pop-ups the notification overlay shows. Made once, at start, and kept whether or not
    /// either panel is up: the drive loop fills it, and the notification host draws it when there
    /// is one.
    /// </summary>
    private PopUps? _popUps;

    /// <summary>
    /// Asks, on the pop-up surfaces, whether to install an update that has finished downloading.
    /// </summary>
    private UpdatePrompt? _updatePrompt;

    /// <summary>
    /// What turns the log's observations into pop-ups and sounds, kept so the joins it holds for a
    /// trust rank and 18+ mark can be told from the timers.
    /// </summary>
    private EventNotifier? _notices;

    /// <summary>The Debug page's test events; null while the window has no Debug page.</summary>
    private TestEvents? _testEvents;

    /// <summary>
    /// Stops a Send a run that is still playing when this copy quits or the Debug page is switched
    /// off, after which a new one takes its place.
    /// </summary>
    private CancellationTokenSource _testRunStop = new();
    private Updates? _updates;

    /// <summary>
    /// Fires once a minute after start: the version has run that long, which is what makes an
    /// update count as working. Not started in a test copy or in a safe start.
    /// </summary>
    private readonly DispatcherTimer _healthMark = new() { Interval = TimeSpan.FromSeconds(60) };
    private CloudCredits? _credits;
    private CloudEventBackup? _cloudBackup;
    private VoiceHost? _voice;

    /// <summary>The recorder, built only while Clips is on and VRChat is running; null otherwise.</summary>
    private ScreenRecording? _recorder;

    /// <summary>The clips folder's contents, for the settings screen and for making room.</summary>
    private ClipLibrary? _clipLibrary;

    /// <summary>Set once the recorder has failed to start this run, so it is not retried every second.</summary>
    private bool _clipsFailed;

    /// <summary>What the recorder said before it went, so the settings screen keeps saying it.</summary>
    private string? _clipsProblem;

    /// <summary>The last clip saved this run, kept for the same reason.</summary>
    private string? _clipsLastSaved;

    /// <summary>
    /// How the last Save a clip turned out, and when. The overlay says it for a few seconds,
    /// because a moderator in a headset has no other way to find out (clips design spec §11).
    /// </summary>
    private ClipSave? _clipSave;

    /// <summary>When Save a clip was last pressed, while the answer is still coming.</summary>
    private DateTimeOffset? _clipAskedAt;

    /// <summary>
    /// Where and by whom the clip waiting for an answer was saved, when the moderator ticked
    /// <strong>Tell the group's Modbot when I save a clip</strong> and was in a group's instance.
    /// Null otherwise, and then nothing is told to anybody.
    /// </summary>
    private ClipToTell? _clipToTell;

    /// <summary>What the recorder had last saved, and last complained about, when it was pressed.</summary>
    private string? _clipSavedBefore;

    private string? _clipProblemBefore;

    /// <summary>
    /// How long a Save is given to produce a file before it is called a failure. The recorder acts
    /// on its next frame, which is a fifteenth of a second; this is generous on purpose, because
    /// saying "Clip not saved" about one that did land is the worse mistake.
    /// </summary>
    private static readonly TimeSpan ClipSaveAnswerWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The listener, built only while Listening is on and VRChat is running; null otherwise, which
    /// means no microphone is open.
    /// </summary>
    private PhraseListening? _listener;

    /// <summary>The one rule that stops one spoken sentence becoming three clips.</summary>
    private PhraseHeard? _phraseRule;

    /// <summary>Notices VRChat closing in a group instance, once a second from <see cref="Render"/>.</summary>
    private RejoinWatch? _rejoinWatch;

    /// <summary>True while Windows is being asked to start VRChat, so one closing is answered once.</summary>
    private bool _rejoining;

    /// <summary>
    /// The few seconds after the client's own name in which it will take an instruction. Nothing
    /// is acted on outside them, and the screen says so while they last.
    /// </summary>
    private NameHeard? _nameRule;

    /// <summary>How loud the open microphone is, and whether it has gone quiet. A number only; no sound is kept.</summary>
    private MicrophoneLevel? _microphoneLevel;

    /// <summary>
    /// Puts the level into the Listening card ten times a second while the microphone is open, so the
    /// bars follow the voice; the once-a-second redraw would be a meter that jumps.
    /// </summary>
    private readonly DispatcherTimer _listeningLevel = new() { Interval = TimeSpan.FromMilliseconds(100) };

    /// <summary>The one download of the phrase model, while it is running.</summary>
    private Task<PhraseDownloadResult>? _phraseDownload;

    private bool _phrasePresent;
    private bool _phraseFailed;
    private double _phraseProgress;
    private string? _listeningProblem;
    private string? _listeningLastHeard;

    /// <summary>
    /// The microphones this PC has, as the Listening card's list shows them, and when they were
    /// last asked for.
    /// </summary>
    /// <remarks>
    /// Asked only while listening is switched on, so a switched-off client still asks Windows'
    /// audio system nothing at all, and asked every few seconds rather than on every render,
    /// because the answer only changes when somebody plugs something in.
    /// </remarks>
    private IReadOnlyList<Microphone> _microphones = [];
    private DateTimeOffset _microphonesAskedAt = DateTimeOffset.MinValue;

    /// <summary>How often the list of microphones is asked for again while listening is on.</summary>
    private static readonly TimeSpan AskAboutMicrophonesEvery = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True when the Save a clip that is waiting for an answer was asked for out loud. A moderator
    /// who spoke to their PC has no screen to read, so the answer is spoken or played back to them
    /// (listening design §6); one that was pressed on a screen already has the screen.
    /// </summary>
    private bool _clipAskedBySpeaking;

    private bool _voiceTicking;
    private NotificationSound? _bleep;
    private Buzzer? _buzzer;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private string _settingsPath = string.Empty;

    /// <summary>Stops the background tasks -- the event backup and the credits read -- when this copy quits.</summary>
    private readonly CancellationTokenSource _backupStop = new();
    private bool _overlayTicking;
    private bool _engineTicking;

    /// <summary>Whether the overlay's three timers already have their handlers; they are wired once.</summary>
    private bool _overlayLoopsWired;

    /// <summary>The main overlay's on/off switch; null until the client has read its settings.</summary>
    private OverlaySwitch? _overlaySwitch;

    /// <summary>The notification overlay's own switch. Independent of the one above.</summary>
    private OverlaySwitch? _notifySwitch;

    /// <summary>The switch for the window that sits over VRChat on a monitor. Independent of both.</summary>
    private OverlaySwitch? _desktopSwitch;

    /// <summary>The switch for the notification overlay on a monitor. Independent of the other three.</summary>
    private OverlaySwitch? _desktopNotifySwitch;

    public MainWindow Window { get; } = new();

    public void Start(IClassicDesktopStyleApplicationLifetime desktop, string? startupMessage)
    {
        _desktop = desktop;
        _data = ModbotCompanionApp.Data;
        _directory = _data.Path;

        // A test copy says so wherever this copy names itself, so it is never mistaken for the
        // real one.
        if (_data.IsTestCopy)
            Window.Title = "Modbot (Test copy)";

        _journal = new Journal.SentJournal(Path.Combine(_directory, "sent.jsonl"), _clock);
        _settingsPath = CompanionSettings.DefaultPath(_directory);

        // Before anything writes either file: which of the two are there is what tells an install
        // that was here already from a new one.
        _state = new CompanionAppState(
            _clock,
            _journal,
            CompanionSettings.LoadAtStart(
                _settingsPath,
                DpapiPairingStore.DefaultPath(_directory),
                log: note => Log.Information("{Note}", note)));

        // What the update record said before the window opened: a failed update to show, a version
        // to go back to, and whether two starts in a row did not last.
        var verdict = ModbotCompanionApp.StartVerdict;
        _state.UpdateTrouble = verdict.Trouble;
        _state.GoBackTo = verdict.GoBackTo;
        _state.SafeStart = verdict.SafeStart;

        // MODBOT_DEBUG_MODE=1 keeps the Debug page on (the overlay's picture in a window, sample
        // screens to pin into it), which the Settings page's Debug page switch otherwise turns on
        // and off. Read once, at start, like the other environment switches, and it alone opens
        // the test remote.
        _state.DebugMode = TestRemoteSwitch.DebugModeOn(Environment.GetEnvironmentVariable(TestRemoteSwitch.DebugModeVariable));
        if (_state.DebugMode)
            Log.Information("Debug mode is on (MODBOT_DEBUG_MODE); the window has a Debug page");

        // Only the token is encrypted; the rest of the file is left readable on purpose, so a
        // suspicious moderator can open it and see exactly which servers this client talks to.
        var store = new DpapiPairingStore(
            DpapiPairingStore.DefaultPath(_directory),
            PairingSecretProtectors.ForThisMachine(_directory));

        // One client, kept for the life of the process. A disposed-per-use HttpClient exhausts
        // sockets under any real traffic, and this one is also the single place pairing requests
        // leave from.
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // A clip can be up to 100 MB, which the 30 seconds above would cut off. This one has no
        // time limit of its own; the sender stops it when the request closes.
        _uploadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        // This one keeps the connection that receives clip requests, and the sender answers them.
        // It shares nothing with the overlay's driver, so it runs with no panel up.
        _clipLinks = new ClipLinks(
            new ClientLiveSocketFactory(_clipSettingsFeed),
            new HttpOverlayReadClient(_http, _clock, _clipSettingsFeed),
            _clock);
        _clipSender = new ClipSender(
            new RecorderClipSource(() => _recorder),
            new WindowsClipCutter(),
            new HttpClipUploader(_uploadHttp),
            _clock,
            serverOffset: pairing => _state?.Connections.FirstOrDefault(c => c.Pairing.ServerId == pairing.ServerId)?.ServerClock.Offset
                ?? TimeSpan.Zero,
            sendIsOn: () => _state?.Settings.Clips.SendForActions == true,
            clipsAreOn: () => _state?.Settings.Clips.On == true,
            note: text => _journal?.RecordNote("this PC", text),
            folder: Path.Combine(_directory, "clips", "sending"));
        _clipLinks.ClipRequested += (pairing, request) => _ = _clipSender.Ask(pairing, request);

        // The test clip behind "Clips ready": records a few seconds, cuts them and plays them back.
        // It runs from ApplyClips once the recorder keeps, and tells the server through the settings.
        _clipTest = new ClipTest(
            new RecorderClipSource(() => _recorder),
            new WindowsClipCutter(),
            new WindowsClipPlayback(),
            _clock,
            Path.Combine(_directory, "clips", "testing"),
            passedAt: CompanionSettings.LoadClipTestPassed(_settingsPath),
            remember: passedAt => CompanionSettings.SaveClipTestPassed(_settingsPath, passedAt),
            realClipBusy: () => _clipSender?.IsBusy == true);
        _clipLinkLoop.Tick += async (_, _) =>
            await CrashGuard.RunAsync("keeping the clip link", () => _clipLinks.PumpAsync());
        _clipLinkLoop.Tick += async (_, _) =>
        {
            if (_standing is { } standing)
                await CrashGuard.RunAsync("reading where the owner stands", () => standing.PumpAsync(_livePairings, _clipTestStop.Token));
        };
        _clipLinkLoop.Start();
        Window.Pictures = new GroupPictures(_http, () =>
        {
            Render();

            // A picture that arrives changes what the window over VRChat would draw without changing
            // the screen it was handed, so that window is told.
            _desktopOverlay?.PictureArrived();
            _overlayHost?.PictureArrived();
        })
        {
            // The pictures of the people in an instance come from the paired server, with its own
            // token and from nowhere else; a server's token is never offered to another address.
            DeviceTokenFor = address => _state?.Connections
                .Select(connection => connection.Pairing)
                .FirstOrDefault(pairing => pairing.IsPictureAddress(address))
                ?.DeviceToken,
        };

        // What the window over VRChat is showing, so the pictures it asks for are kept while it does.
        Window.OverlayPictures = () => (_desktopOverlay?.PictureAddresses ?? []).Concat(_overlayHost?.PictureAddresses ?? []).ToList();
        _pairing = new PairingCoordinator(new HttpPairingClient(_http), store);
        _transport = new HttpIngestTransport(_http);

        StartCloudBackup(_directory);
        StartCredits(_directory);
        if (!_state.SafeStart)
            StartVoice();
        StartEngine();

        // A pairing whose token will not decrypt is shown by name rather than retried or hidden.
        // A token encrypted for a different Windows account is DPAPI working, not failing, and the
        // honest answer is "pair this one again".
        foreach (var pairing in store.Load())
        {
            if (pairing is { IsUsable: true, Pairing: { } usable })
                Connect(usable);
            else
                _state.UnusablePairings.Add(pairing);
        }

        Window.FeedbackPressed += ToggleFeedback;
        StartChat();

        // Off in settings means a panel is never built in the first place, and its own switch
        // brings it up or takes it down without a restart. Four panels -- the main headset one,
        // the notification one, the window over VRChat on a monitor and the notification overlay
        // beside it -- so four switches, and none of them can take another down.
        _popUps = new PopUps(_clock)
        {
            // How long a card is kept at all: the one time the headset and the desktop share.
            Dwell = PopUpDwell(),

            // The Tell me about card's Pop-up column, read at the moment of showing so a tick
            // changed mid-session takes effect at once.
            Wanted = kind => _state!.Settings.NotificationFilters.PopUpShows(kind),
        };
        _updatePrompt = new UpdatePrompt(_popUps, _clock, RestartAsync);
        _standing = new StandingWatcher(
            new HttpStandingClient(_http), _popUps, _clock,
            CompanionSettings.LoadSeenTakes(_settingsPath),
            ids => CompanionSettings.SaveSeenTakes(_settingsPath, ids));

        if (_state.DebugPageOn)
            StartTestEvents();

        _overlaySwitch = new OverlaySwitch(StartOverlay, StopOverlay, _state.Settings.OverlayOn);
        _notifySwitch = new OverlaySwitch(StartNotifyOverlay, StopNotifyOverlay, _state.Settings.NotifyOverlay.On);
        _desktopSwitch = new OverlaySwitch(StartDesktopOverlay, StopDesktopOverlay, _state.Settings.DesktopOverlay.On);
        _desktopNotifySwitch = new OverlaySwitch(
            StartDesktopNotifyOverlay, StopDesktopNotifyOverlay, _state.Settings.DesktopNotifyOverlay.On);
        if (!_state.SafeStart)
        {
            _overlaySwitch.StartIfOn();
            _notifySwitch.StartIfOn();
            _desktopSwitch.StartIfOn();
            _desktopNotifySwitch.StartIfOn();
        }

        // The window only on a safe start: no tab in SteamVR either.
        if (!_state.SafeStart)
            StartDashboard();

        // Only in a test copy started in debug mode; anywhere else nothing listens.
        StartTestRemote();
        if (!_state.SafeStart)
            StartTalk();

        InstallTray();
        ListenForLinks();
        StartUpdateChecks();
        ApplyStartWithWindows();

        _refresh.Tick += (_, _) => CrashGuard.Run("refreshing the window", Render);
        _refresh.Start();
        _listeningLevel.Tick += (_, _) => CrashGuard.Run("showing the microphone level", ShowListeningLevel);
        Render();

        // A minute with the window open is what makes a new version count as working. Runs even
        // when update checks are off, because a version that was installed earlier needs it too.
        if (!_data.IsTestCopy && !_state.SafeStart)
        {
            _healthMark.Tick += (_, _) => CrashGuard.Run("marking this version as working", MarkRunning);
            _healthMark.Start();
        }

        // Started by a browser link: the whole reason this process exists is to pair, so do that
        // now, in front of the moderator, rather than sitting in the tray waiting to be found.
        if (startupMessage is not null)
            _ = CrashGuard.RunAsync("handling the pairing link", () => HandleMessageAsync(startupMessage));
    }

    /// <summary>
    /// Brings up the event backup to Modbot Cloud, on its own task.
    /// </summary>
    /// <remarks>
    /// <para><strong>What it sends, and where.</strong> The presence events the client reports, for
    /// every instance, to <c>https://cloud.modbot.co</c> or the Cloud named in <c>settings.json</c> or
    /// <c>MODBOT_CLOUD_ENDPOINT</c>, unless <c>settings.json</c> or <c>MODBOT_CLOUD_DISABLED</c> on
    /// this PC turns it off. Paired servers have no say in it. Read once, at start. The details are on
    /// <see cref="CloudEventBackup"/> and <see cref="CloudSettings"/>.</para>
    /// <para><strong>What it writes to your disk.</strong> Its queue under
    /// <c>%APPDATA%\Modbot\cloud</c>, capped at 20 MB, and <c>cloud-installs.json</c> with this
    /// client's install id and its secret, encrypted to your Windows account.</para>
    /// <para>Its own task, so nothing it does — disk, compression, a slow or missing Cloud — ever
    /// holds up the reading loop, which also feeds presence reporting and the overlay.</para>
    /// </remarks>
    private void StartCloudBackup(string dataFolder)
    {
        // A test copy sends nothing to Modbot Cloud, whatever settings.json or the environment say:
        // nothing is built, so there is no Cloud client, no Cloud install and no loop. The events of
        // whatever VRChat log it reads stay on this PC.
        if (!_data.MayUseCloud)
        {
            Log.Information("Test copy: event backup to Modbot Cloud is off");
            return;
        }

        var cloud = _data.CloudFor(_state!.Settings.Cloud);

        if (cloud.RejectedEndpoint is { } rejected)
            Log.Warning("Ignoring the Modbot Cloud address {Endpoint}: it must be an https address; using {Default}", rejected, cloud.Endpoint);

        _cloudBackup = new CloudEventBackup(new CloudBackupOptions(
            Path.Combine(_directory, "cloud"),
            _clock,
            new HttpCloudLogClient(_http!, _clock),
            new DpapiCloudInstallStore(
                DpapiCloudInstallStore.DefaultPath(dataFolder),
                PairingSecretProtectors.ForThisMachine(dataFolder, SecretPurposes.CloudSecret)),
            ModbotVersion.Release,
            Endpoint: cloud.Endpoint,
            Enabled: !cloud.Disabled,
            Journal: _journal));

        if (cloud.Disabled)
        {
            // The object is still built, because building it is what sweeps away anything left on
            // the disk from before it was turned off. What is not built is the loop: it woke every
            // second for the life of the process to find a backup that was never going to send
            // anything, and a switched-off feature should be doing nothing at all. Nothing can turn
            // it back on while the client runs — the address and the switch are read once, here.
            Log.Information("Event backup to Modbot Cloud is off");
            return;
        }

        var backup = _cloudBackup;
        _ = Task.Run(() => backup.RunAsync(
            _backupStop.Token,
            ex => Log.Warning(ex, "The event backup to Modbot Cloud hit a problem; it carries on")));

        Log.Information("Event backup to Modbot Cloud is on, to {Endpoint}", cloud.Endpoint);
    }

    /// <summary>
    /// Makes Windows' startup entry match "Start Modbot Companion when my computer starts".
    /// </summary>
    /// <remarks>
    /// <para><strong>Only an installed copy does anything.</strong> The installer (asked in Updates.cs) says whether this copy was
    /// installed; one run from source or a plain folder shows no switch and never reads or writes
    /// the registry. See <see cref="StartWithWindows"/> for the rules and
    /// <see cref="StartupRegistration"/> for the one key it writes.</para>
    /// <para>Run on every start, so the first run after install turns it on, and a stale entry left
    /// by an earlier copy is rewritten.</para>
    /// </remarks>
    private void ApplyStartWithWindows()
    {
        if (_state is null || !OperatingSystem.IsWindows())
            return;

        // A test copy neither adds nor removes the installed copy's entry, and shows no switch.
        if (_data.IsTestCopy)
        {
            _state.Startup = StartupState.Hidden;
            return;
        }

        var launcher = Updates.InstalledLauncherPath();
        _state.Startup = new StartWithWindows(new StartupRegistration())
            .Apply(launcher is not null, launcher, _state.Settings.StartWithWindows);
    }

    /// <summary>
    /// Points the log reader at a folder the person named, or back at the well-known places when
    /// they clear it. Takes effect on the next pass, with no restart: whatever log is already in
    /// the new folder is history and is not reported.
    /// </summary>
    private void SetLogFolder(string? folder)
    {
        if (_state is null || _tail is null)
            return;

        var configured = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        if (string.Equals(configured, _state.Settings.VRChatLogFolder, StringComparison.Ordinal))
            return;

        _state.Settings = _state.Settings with { VRChatLogFolder = configured };

        if (!CompanionSettings.SaveText(_settingsPath, CompanionSettings.VRChatLogFolderField, configured))
            Log.Warning("Could not save the VRChat log folder to {Path}", _settingsPath);

        var resolved = VRChatLogFolders.Resolve(configured);
        _tail.Redirect(resolved);
        _state.LogFolder = resolved;
        _lastLoggedFile = null;
        Log.Information("Watching VRChat's log folder {Directory}", resolved);
        Render();
    }

    /// <summary>
    /// Brings up the voice: the sound output for this platform and the announcer the engine will
    /// feed. It says nothing until the settings say it may, and fetches the voice only then.
    /// </summary>
    /// <remarks>
    /// <para><strong>What leaves the machine.</strong> One download of the voice from GitHub, the
    /// first time the voice is turned on or tested, described on <see cref="VoiceDownload"/>.
    /// Nothing else: what is said is made and played on this PC.</para>
    /// <para>Built before the engine so the engine can be handed the announcer; the moderator's
    /// own id is read back from the engine, which exists by the time anything is observed.</para>
    /// </remarks>
    /// <summary>
    /// Reads the people the project thanks from Modbot Cloud, for the Credits page.
    /// </summary>
    /// <remarks>
    /// <para><strong>The client asks Cloud itself, never a paired server.</strong> Which Cloud, and
    /// whether to ask at all, comes from <c>settings.json</c> and the two Cloud environment
    /// variables on this PC — the same two values the event backup uses, and a paired Modbot has no
    /// say in either. A client with nothing paired still has a Credits page.</para>
    /// <para>What is sent, and the copy kept in <c>%APPDATA%\Modbot\credits.json</c> so the page
    /// works offline, are on <see cref="CloudCredits"/>. Its own task, and it asks Cloud at most
    /// once every six hours however often this runs.</para>
    /// </remarks>
    private void StartCredits(string dataFolder)
    {
        // A test copy asks Modbot Cloud nothing, the Credits page's read included.
        if (!_data.MayUseCloud)
        {
            Log.Information("Test copy: the Credits page does not ask Modbot Cloud");
            return;
        }

        var credits = new CloudCredits(
            _http!, _data.CloudFor(_state!.Settings.Cloud), CloudCredits.DefaultPath(dataFolder), _clock);

        _credits = credits;

        _ = Task.Run(async () =>
        {
            // Tried again while the client runs, because a PC that was offline when Modbot started
            // is the ordinary case and an empty Credits page for the rest of the session is a poor
            // answer to it. A read that is still fresh makes no request at all.
            while (!_backupStop.IsCancellationRequested)
            {
                await CrashGuard.RunAsync(
                    "reading the credits from Modbot Cloud",
                    () => credits.RefreshAsync(_backupStop.Token));

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(30), _backupStop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });
    }

    private void StartVoice()
    {
        _voice = new VoiceHost(
            _directory,
            _http!,
            _clock,
            () => _state!.Settings.Voice,
            () => _engine?.ModeratorId,
            filters: () => _state!.Settings.NotificationFilters,
            mayDownload: _data.MayDownload,
            ownIds: () => _engine?.OwnIds ?? []);

        _voiceLoop.Tick += async (_, _) => await CrashGuard.RunAsync("speaking", VoiceTickAsync);
        _voiceLoop.Start();

        _voiceSave.Tick += (_, _) =>
        {
            _voiceSave.Stop();
            if (_state is not null && !CompanionSettings.SaveVoice(_settingsPath, _state.Settings.Voice))
                Log.Warning("Could not save the voice settings to {Path}", _settingsPath);
        };

        StartBleep();

        _buzzer = new Buzzer(
            OpenVrSession.Shared.Buzz,
            () => _state!.Settings.Notifications,
            () => _state!.Settings.NotificationFilters,
            _clock);
    }

    /// <summary>
    /// Brings up the short sound the client makes when it has something to tell the moderator.
    /// </summary>
    /// <remarks>
    /// <para>Through the voice's own output object, so there is one audio device list in the
    /// process and the sound comes out of whatever the moderator chose for the voice. Its switch
    /// and its volume are its own (<see cref="NotificationSettings"/>).</para>
    /// <para>The sound is made from a formula in code — there is no audio file in the client — and
    /// played on this PC. No server is told it happened.</para>
    /// </remarks>
    private void StartBleep()
    {
        if (_voice is null)
            return;

        _bleep = new NotificationSound(
            _voice.Player,
            _voice.Devices,
            () => _state!.Settings.Notifications,
            () => _state!.Settings.Voice.OutputDeviceId,
            new BleepRule(_clock),
            line => Log.Information("Notification sound: {Line}", line),
            () => _state!.Settings.NotificationFilters);
    }

    /// <summary>The Sound card changed. Takes effect at once; the file is written now.</summary>
    private void SetNotifications(NotificationSettings notifications)
    {
        if (_state is null || _state.Settings.Notifications == notifications)
            return;

        _state.Settings = _state.Settings with { Notifications = notifications };

        if (!CompanionSettings.SaveNotifications(_settingsPath, notifications))
            Log.Warning("Could not save the notification settings to {Path}", _settingsPath);

        Render();
    }

    /// <summary>
    /// The Sound card's Test buttons: the one sound that was pressed, whether or not the
    /// sound is switched on.
    /// </summary>
    private void TestBleep(Tune tune) => _bleep?.Play(tune);

    /// <summary>The Buzz card's Try button: one buzz at the chosen strength.</summary>
    private void TryBuzz() => _buzzer?.Try();

    /// <summary>
    /// The Tell me about card's filter list changed: which kinds of event raise a notification, by
    /// each of the three ways. Takes effect at once; the file is written now.
    /// </summary>
    /// <remarks>
    /// The <c>voice</c> object is written too, because its three switches are three of the ticks
    /// in the Voice column and the file must not say two different things (notification filters
    /// design 2026-09-19 §4.2).
    /// </remarks>
    private void SetNotificationFilters(NotificationFilters filters)
    {
        if (_state is null || _state.Settings.NotificationFilters.Equals(filters))
            return;

        var voice = filters.InStepWith(_state.Settings.Voice);
        _state.Settings = _state.Settings with { NotificationFilters = filters, Voice = voice };
        ShowOnDashboard();

        if (!CompanionSettings.SaveNotificationFilters(_settingsPath, filters))
            Log.Warning("Could not save the notification filters to {Path}", _settingsPath);
        else if (!CompanionSettings.SaveVoice(_settingsPath, voice))
            Log.Warning("Could not save the voice settings to {Path}", _settingsPath);
        Render();
    }

    /// Makes the recorder match what the Clips card and VRChat are doing right now.
    /// </summary>
    /// <remarks>
    /// <para><strong>Off means nothing is built.</strong> With the switch off there is no recorder
    /// object, no Direct3D device, no encoder and no thread — the same shape as the overlay
    /// switches, and for the same reason: off is a moderator saying they do not want it, so the
    /// honest answer is to do none of the work.</para>
    /// <para><strong>"While VRChat is running" is the log, not the process list.</strong> The
    /// reading half already knows, because lines are either arriving or they are not
    /// (<see cref="ClipRecordingRule"/>). Run on every render, so VRChat starting or stopping is
    /// followed within a second and nothing has to be restarted by hand.</para>
    /// <para>Every failure here — no Direct3D, no encoder, a folder that cannot be written to —
    /// becomes a line on the settings screen. None of them stops the client reading VRChat's log or
    /// reporting presence, which is the job that cannot be filled in later.</para>
    /// </remarks>
    private void ApplyClips()
    {
        if (_state is null || _state.SafeStart)
            return;

        // A recorder whose thread died — no encoder, a monitor unplugged mid-session — has said so
        // in one sentence. Noticed here so it is not started again every second for the rest of the
        // evening; switching the card off and on again is a fresh go.
        if (_recorder is { IsRecording: false, LastProblem: { } died })
        {
            _clipsFailed = true;
            _clipsProblem = died;
        }

        var settings = _state.Settings.Clips;
        var folder = settings.On
            ? ClipsFolder.Check(ClipsFolder.Resolve(settings.Folder, fallback: _directory))
            : new ClipsFolderCheck(ClipsFolder.Resolve(settings.Folder, fallback: _directory), null);

        // A recording that was asked to stop and has not stopped still holds a graphics device, an
        // encoder and its two rolling files. Building a second one beside it would be two
        // recorders, two encoders and two sets of files at once, so this turn is not the turn —
        // the card says so, and the next render tries again the moment the thread ends.
        var stillStopping = _recorder is null && ScreenRecording.StillStopping;

        var wanted = ClipRecordingRule.Decide(
            settings,
            _state.LogHealth.Evaluate(_clock.UtcNow, CompanionAppState.LogSilenceThreshold),
            folder,
            ScreenRecording.Supported,
            _clipsFailed || stillStopping,
            _recorder?.WindowFound,
            _recorder?.AnyPictureTaken,
            _recorder?.WindowMinimised,
            _recorder?.PictureSource);

        if (ClipRecordingRule.ShouldRecord(wanted))
        {
            if (_recorder is null)
            {
                _recorder = new ScreenRecording(
                    _clock,
                    Path.Combine(_directory, "clips"),
                    (line, ex) =>
                    {
                        if (ex is null)
                            Log.Information("Clips: {Line}", line);
                        else
                            Log.Warning(ex, "Clips: {Line}", line);
                    });

                if (_recorder.Start(settings.Length, settings.DiscordSound, settings.VRChatVolume, settings.DiscordVolume))
                {
                    // Recording again, so whatever the last one had to say on its way out — that
                    // VRChat had closed, or that it would not stop — is no longer the state of
                    // things, and a card that goes on saying it would be a card telling a
                    // moderator something untrue about a recording that is running.
                    _clipsProblem = null;
                }
                else
                {
                    _clipsFailed = true;
                    _clipsProblem = _recorder.LastProblem;
                    wanted = ClipRecordingState.NotOnThisMachine;
                }
            }
        }
        else if (_recorder is not null)
        {
            // Kept, because the recorder is about to go and what it had to say about itself is the
            // only thing on the settings screen explaining why nothing is being recorded.
            _clipsProblem ??= _recorder.LastProblem;
            _clipsLastSaved ??= _recorder.LastSaved;

            _recorder.Stop();
            _recorder.Dispose();

            // A recorder that would not stop says so as it is let go of, and that is the reason
            // now rather than whatever the reason was before: nothing will be recorded until its
            // thread ends.
            if (ScreenRecording.StillStopping)
                _clipsProblem = _recorder.LastProblem;

            _recorder = null;
        }

        // Before the listing rather than after it, because a save that has just landed forgets the
        // last listing and the card should show the new clip on this render rather than the next.
        AnswerTheSave();

        // Listed again every few seconds rather than on every render. The card shows the count and
        // the size whether or not anything is being recorded, so the listing cannot simply be
        // skipped — but a folder full of clips listed once a second for an evening is a file asked
        // about for every clip, every second, for a number that changes when a clip is saved.
        var clips = _clipLibrary ??= new ClipLibrary(_clock);
        var saved = folder.IsUsable ? clips.Saved(folder.Path) : [];

        _state.Clips = new ClipsStatus(
            settings,
            wanted,
            folder,
            saved.Count,
            saved.Sum(c => c.Bytes),
            _recorder?.LastSaved ?? _clipsLastSaved,
            _recorder?.LastProblem ?? _clipsProblem,
            ScreenRecording.Supported,
            _clipTest is { State: ClipTestState.Failed } failed ? failed.Failure : null,
            ClipSound.Supported);

        var keeping = ClipRecordingRule.IsKeeping(wanted);
        if (_clipTest is not null)
            _ = CrashGuard.RunAsync("testing a clip", () => _clipTest.RunIfDueAsync(keeping, _clipTestStop.Token));

        WriteOutClipSpeech(wanted);

        _clipSettingsFeed.Set(new ClipSettingsReport(
            settings.On, keeping, settings.Minutes, settings.SendForActions, settings.DiscordSound,
            _clipTest?.Passed == true));

        // Each live paired server gets its own link the whole time the companion runs, panel or no
        // panel, so the server sees it as open. A clip request on it is acted on only while the
        // switch is on (see ClipSender).
        _livePairings = _state.Connections
            .Where(c => !c.IsPaused && c.State is not (ConnectionState.Stopped or ConnectionState.NeedsRenegotiation))
            .Select(c => c.Pairing)
            .ToList();
        _clipLinks?.Want(_livePairings);

        // What the overlay's Save a clip control shows. Worked out here rather than in the overlay
        // because this is the half that owns the recorder; the panel is only told the answer.
        if (_overlay is not null)
            _overlay.Clips = ClipButtonRule.For(_state.Clips, _clock.UtcNow, _clipSave);
    }

    /// <summary>
    /// Turns a Save a clip that was asked for into a yes or a no, once the recorder has answered.
    /// </summary>
    /// <remarks>
    /// The recorder writes the file on its own thread, on its next frame, so the answer arrives a
    /// moment after the press. It is a yes when a new file name appears, a no when the recorder
    /// complains about something it did not complain about before, and a no after
    /// <see cref="ClipSaveAnswerWait"/> if neither happens — a recorder that has gone quiet must
    /// not leave a moderator in a headset believing a clip is on their disk.
    /// </remarks>
    private void AnswerTheSave()
    {
        if (_clipAskedAt is not { } asked)
            return;

        if (_recorder is { } recorder)
        {
            if (recorder.LastSaved is { } now && now != _clipSavedBefore)
            {
                // A clip has just been written into the folder the card counts, so the listing the
                // card was drawn from is a clip out of date.
                _clipLibrary?.Forget();

                _clipSave = new ClipSave(_clock.UtcNow, true);
                _clipAskedAt = null;
                AnswerOutLoud(true);

                // Its speech is written out later, when the recorder is not keeping the last few minutes.
                if (_clipFolderAsked is { } savedInto)
                    _clipTranscripts.Add(Path.Combine(savedInto, now));

                if (_clipToTell is { } tell)
                {
                    _clipToTell = null;
                    _ = CrashGuard.RunAsync("telling the server a clip was saved", () => TellServerAboutClipAsync(tell, now));
                }

                return;
            }

            if (recorder.LastProblem is { } problem && problem != _clipProblemBefore)
            {
                _clipSave = new ClipSave(_clock.UtcNow, false);
                _clipAskedAt = null;
                _clipToTell = null;
                AnswerOutLoud(false);
                return;
            }
        }

        if (_clock.UtcNow - asked < ClipSaveAnswerWait)
            return;

        _clipSave = new ClipSave(_clock.UtcNow, false);
        _clipAskedAt = null;
        _clipToTell = null;
        AnswerOutLoud(false);
    }

    /// <summary>
    /// The Clips card changed. Saved as the whole <c>clips</c> object, then acted on at once: a
    /// length, a folder or Discord's sound that changed rebuilds the recorder rather than waiting
    /// for a restart.
    /// </summary>
    private void SetClips(ClipSettings clips)
    {
        ArgumentNullException.ThrowIfNull(clips);

        if (_state is null)
            return;

        var clamped = clips.Clamped();
        if (_state.Settings.Clips == clamped)
            return;

        var before = _state.Settings.Clips;
        _state.Settings = _state.Settings with { Clips = clamped };

        if (!CompanionSettings.SaveClips(_settingsPath, clamped))
            Log.Warning("Could not save the Clips settings to {Path}", _settingsPath);

        // A recorder already running was built around the old length; the switch going off, or any
        // of the numbers changing, means the one that is running is the wrong one.
        if (_recorder is not null
            && (before.On != clamped.On
                || before.Minutes != clamped.Minutes
                || before.Folder != clamped.Folder
                || before.DiscordSound != clamped.DiscordSound))
        {
            _recorder.Stop();
            _recorder.Dispose();
            _recorder = null;
        }

        // The two volumes are the exception: a running recorder takes them from the next picture on,
        // so moving a slider never throws away the minutes already kept.
        _recorder?.SetVolumes(clamped.VRChatVolume, clamped.DiscordVolume);

        // A new switch-on gets a fresh go at a machine that failed last time, and a clean card.
        if (!before.On && clamped.On)
        {
            _clipsFailed = false;
            _clipsProblem = null;
        }

        Log.Information(
            clamped.On
                ? "Keeping the last few minutes is on: {Minutes} minutes into {Folder}"
                : "Keeping the last few minutes is off",
            clamped.Minutes,
            ClipsFolder.Resolve(clamped.Folder, fallback: _directory));

        ApplyClips();
        Render();
    }

    /// <summary>
    /// <strong>Save a clip</strong>: the last few minutes are written into the clips folder, and
    /// the oldest clips there are deleted if that would put the folder over its limit.
    /// </summary>
    /// <remarks>
    /// <para>The clip is never sent anywhere. It is a file on this PC, and attaching it to a case is
    /// a separate, deliberate act in Modbot's web interface — the client has no way to upload one
    /// (clips design spec §6). With <strong>Tell the group's Modbot when I save a clip</strong>
    /// ticked, the group's server is told that it was saved, with its fingerprint, once the file is
    /// on the disk (<see cref="TellServerAboutClipAsync"/>, spec §16).</para>
    /// <para>Reached from two places: the button on the Settings page, and the Save a clip control
    /// on the overlay panel, which is the one a moderator wearing a headset can actually press
    /// (clips design spec §11). Both end here, so there is one rule about room, one naming scheme
    /// and one line in the journal however it was asked for.</para>
    /// </remarks>
    private void SaveClip()
    {
        if (_state is null || _recorder is null || _clipLibrary is null)
        {
            AnswerOutLoud(false);
            return;
        }

        var settings = _state.Settings.Clips;
        var folder = ClipsFolder.Check(ClipsFolder.Resolve(settings.Folder, fallback: _directory));

        if (!folder.IsUsable)
        {
            Log.Warning("A clip could not be saved: {Problem}", folder.Problem);

            // Said on the panel as well as on the settings screen: inside a headset there is no
            // settings screen to read it on.
            _clipSave = new ClipSave(_clock.UtcNow, false);
            _clipAskedAt = null;
            _clipToTell = null;
            AnswerOutLoud(false);
            Render();
            return;
        }

        // Room is made before the clip is written rather than after, so the disk never has to hold
        // the folder's limit plus one more clip at the same moment.
        if (_clipLibrary.MakeRoom(folder.Path, settings.KeepBytes, aboutToAdd: 0) > 0)
            _clipLibrary.Forget();

        // The world and the instance go into the file name so a moderator can find the right clip
        // afterwards — "The Black Cat_98874_2026-09-19 18-02-29.mp4". The world's readable name
        // when VRChat's log has said it, its id when it has not, and neither when there is no
        // instance. None of it is trusted to be a file name: a world name is whatever somebody
        // typed and VRChat's ids follow no structure (foundation 3.1.1), so the assembled name is
        // made safe once, whole, by ClipLibrary.
        var name = _clipLibrary.NameFor(
            worldName: CurrentWorldName,
            worldId: CurrentInstance?.WorldId,
            instanceId: CurrentInstance?.InstanceId,
            folder: folder.Path);

        // What the recorder had to say before being asked, so its next word can be read as the
        // answer to this press rather than as something it said earlier.
        _clipSavedBefore = _recorder.LastSaved;
        _clipProblemBefore = _recorder.LastProblem;
        _clipAskedAt = _clock.UtcNow;
        _clipFolderAsked = folder.Path;
        _clipSave = null;

        _recorder.AskToSave(Path.Combine(folder.Path, name));

        // Who and where are taken now, at the press, rather than when the file lands: the clip is
        // of the minutes before this moment, and the moderator may have walked into another
        // instance by the time the recorder answers.
        _clipToTell = settings.TellServer
            && CurrentInstance is { GroupId: { Length: > 0 } groupId } instance
            && _engine?.ModeratorId is { Length: > 0 } moderatorId
                ? new ClipToTell(folder.Path, moderatorId, _engine.ModeratorName, instance.WorldId, instance.InstanceId, groupId, _clock.UtcNow)
                : null;

        _journal?.RecordNote("this PC", $"Saved a clip of the last few minutes as {name}. It is on this PC only.");
        Render();
    }

    /// <summary>
    /// The possible-crash card came up, or the moderator's own Ask for help was placed: the same cut
    /// as a press, when that reason's switch on the Clips card is on.
    /// </summary>
    /// <remarks>
    /// When the switch is on but nothing is being kept — the moderator's own VRChat going down is
    /// the usual cause — there is no clip to cut, and the journal says why. A save still waiting for
    /// its answer already holds the minutes this one would, so it is not asked twice.
    /// </remarks>
    private void SaveClipByItself(ClipAutomaticReason reason)
    {
        if (_state is null)
            return;

        switch (ClipAutomaticRule.Decide(_state.Clips, reason))
        {
            case ClipAutomaticAnswer.Save when _clipAskedAt is null:
                SaveClip();
                break;
            case ClipAutomaticAnswer.CannotSave:
                var why = ClipAutomaticRule.WhyNot(reason, _state.Clips.State);
                _journal?.RecordNote("this PC", why);
                Log.Information("{Why}", why);
                break;
            default:
                break;
        }
    }

    /// <summary>What <see cref="TellServerAboutClipAsync"/> needs to know about a press of Save a clip.</summary>
    private sealed record ClipToTell(
        string Folder,
        string ModeratorId,
        string? ModeratorName,
        string WorldId,
        string InstanceId,
        string GroupId,
        DateTimeOffset SavedAt);

    /// <summary>
    /// Tells the group's paired server that a clip was saved in its instance, with the file's
    /// fingerprint, once the file is on the disk.
    /// </summary>
    /// <remarks>
    /// <para><strong>Only with the box ticked</strong> — <strong>Tell the group's Modbot when I save
    /// a clip</strong> on the Clips card, off until somebody ticks it — and only for a clip saved in
    /// an instance a paired server's group owns. Anywhere else nothing is sent, the same rule every
    /// other observation follows.</para>
    /// <para><strong>What is sent:</strong> one event naming the moderator, the world, the instance,
    /// the moment Save was pressed, and the file's SHA-256 and size. <strong>What is not:</strong>
    /// the clip, any frame or sound of it, its file name and where it is on the disk. The
    /// fingerprint is what lets the server recognise the same file if the moderator attaches it to
    /// a case later, in a browser, signed in as themselves (clips design spec §16).</para>
    /// <para>The file is read once, on a worker thread, to work out the fingerprint; the event is
    /// queued on the UI thread, explicitly, where the reading loop that sends it runs. A file that cannot be
    /// read is still a saved clip, and the server is simply not told.</para>
    /// </remarks>
    private async Task TellServerAboutClipAsync(ClipToTell tell, string fileName)
    {
        var path = Path.Combine(tell.Folder, fileName);
        var fingerprint = await Task.Run(() => ClipFingerprint.OfAsync(path));

        if (fingerprint is not { } found)
        {
            Log.Warning("A saved clip could not be read to tell the server about it: {File}", fileName);
            return;
        }

        var clip = new ClipReport(
            tell.ModeratorId, tell.ModeratorName, tell.WorldId, tell.InstanceId, tell.GroupId,
            tell.SavedAt, found.Hash, found.Bytes);

        // Kept so the text written out for this clip later can be sent with the same fingerprint.
        _clipReports[path] = clip;

        // Put on the UI thread by name rather than trusted to come back there: the connections
        // and their buffers belong to the reading loop, which the window's timer runs on that
        // thread, and the line above may have finished on a worker.
        var told = await Dispatcher.UIThread.InvokeAsync(
            () => _engine?.Connections.Count(c => c.AcceptClipSaved(clip)) ?? 0);
        Log.Information(
            told > 0 ? "Told the group's server a clip was saved" : "No paired server took the saved clip");
    }

    /// <summary>
    /// Makes the listener match what the Listening card and VRChat are doing right now.
    /// </summary>
    /// <remarks>
    /// <para><strong>Off means no microphone is open.</strong> With the switch off there is no
    /// listener object, no phrase model loaded and no thread — and, most of the point, nothing
    /// asked of Windows' audio system at all. The same shape as the recorder and the overlay
    /// switches, and here it is the whole of the promise: a microphone that is not open cannot hear
    /// anything.</para>
    /// <para><strong>Which microphone, and when the list is asked for.</strong> Only while the
    /// switch is on, and then every few seconds rather than on every render, because the answer
    /// only changes when somebody plugs something in. A microphone picked while it was already
    /// listening closes the open one and opens the picked one, so a moderator who swaps from their
    /// desk microphone to their headset does not have to switch listening off and on again.</para>
    /// <para><strong>"While VRChat is running" is the log, not the process list.</strong> The
    /// reading half already knows (<see cref="ListeningRule"/>). Run on every render, so VRChat
    /// closing closes the microphone within a second.</para>
    /// <para>Every failure here — no model, no microphone, one another program has taken for
    /// itself — becomes a line on the settings screen. None of them stops the client reading
    /// VRChat's log or reporting presence.</para>
    /// </remarks>
    private void ApplyListening()
    {
        if (_state is null || _state.SafeStart)
            return;

        var settings = _state.Settings.Listening;
        var folder = PhraseModel.PhrasesFolder(_directory);

        // Asked once rather than every second: the answer only changes when the download finishes,
        // and that path sets it itself.
        if (settings.On && !_phrasePresent && _phraseDownload is null && !_phraseFailed)
        {
            _phrasePresent = PhraseModel.Default.IsPresent(folder);
            if (!_phrasePresent)
                StartPhraseDownload(folder);
        }

        if (_phraseDownload is { IsCompleted: true } finished)
        {
            _phraseDownload = null;
            FinishPhraseDownload(finished);
        }

        // Which microphones this PC has, and therefore which one the moderator's choice lands on.
        // Asked only while the switch is on: off means nothing at all is asked of Windows' audio
        // system, and that is the promise the picker was not allowed to cost.
        if (!settings.On)
        {
            _microphones = [];
            _microphonesAskedAt = DateTimeOffset.MinValue;
        }
        else if (_clock.UtcNow - _microphonesAskedAt >= AskAboutMicrophonesEvery)
        {
            _microphonesAskedAt = _clock.UtcNow;
            _microphones = PhraseListening.Microphones();
        }

        var choice = MicrophoneChoice.Resolve(settings.MicrophoneId, _microphones);

        var wanted = ListeningRule.Decide(
            settings,
            _state.LogHealth.Evaluate(_clock.UtcNow, CompanionAppState.LogSilenceThreshold),
            PhraseListening.Supported,
            _phrasePresent,
            _phraseDownload is not null,
            _listener?.IsListening);

        FollowSession(settings.On, wanted);

        // A microphone picked while it was already listening, or one that came back after being
        // unplugged, means the open one is the wrong one. Closed here; opened again below.
        if (_listener is not null && !string.Equals(_listener.Using?.Id, choice.Microphone?.Id, StringComparison.Ordinal))
        {
            Log.Information("The microphone to listen on changed; opening the new one");
            _listener.Stop();
            _listener.Dispose();
            _listener = null;
        }

        if (ListeningRule.ShouldListen(wanted))
        {
            if (_listener is null)
            {
                _phraseRule ??= new PhraseHeard(_clock);
                _nameRule ??= new NameHeard(_clock);
                _microphoneLevel ??= new MicrophoneLevel(_clock);
                _listener = new PhraseListening(
                    _nameRule, _microphoneLevel, HeardItsNameFromAnotherThread, HeardFromAnotherThread, LogListening);

                if (!_listener.Start(PhraseModel.Default, folder, choice.Microphone))
                {
                    _listeningProblem = _listener.LastProblem;
                    wanted = ListeningState.NotOnThisMachine;
                }
            }
        }
        else if (_listener is not null)
        {
            // Kept, because the listener is about to go and what it had to say about itself is the
            // only thing on the settings screen explaining why nothing is being listened for.
            _listeningProblem ??= _listener.LastProblem;
            _listeningLastHeard ??= _listener.LastHeard;

            _listener.Stop();
            _listener.Dispose();
            _listener = null;
            _phraseRule?.Forget();
            _nameRule?.Forget();
        }

        _state.Listening = new ListeningStatus(
            settings,
            wanted,
            PhraseModel.Default.Spoken,
            _phraseProgress,
            PhraseModel.Default.Size,
            _listener?.LastHeard ?? _listeningLastHeard,
            _listener?.LastProblem ?? _listeningProblem,
            PhraseListening.Supported,
            _microphones,
            choice.FellBack,
            PhraseModel.Default.Called,

            // Asked of the clock here rather than remembered from when the name was heard, so the
            // screen cannot go on saying "waiting" after the client has stopped waiting.
            _listener is not null && _nameRule?.Waiting is true,
            _microphoneLevel?.Step ?? 0,
            _microphoneLevel?.NoSound is true);

        // Ticks only while a microphone is open; the redraw above puts the card right when it closes.
        if (_listener is not null)
            _listeningLevel.Start();
        else
            _listeningLevel.Stop();
    }

    /// <summary>One tick of <see cref="_listeningLevel"/>: the level as it is now, into the Listening card.</summary>
    private void ShowListeningLevel()
        => Window.ShowListeningLevel(_microphoneLevel?.Step ?? 0, _microphoneLevel?.NoSound is true);

    /// <summary>
    /// The one download of the phrase model, started only because somebody turned listening on.
    /// </summary>
    private void StartPhraseDownload(string folder)
    {
        var model = PhraseModel.Default;
        _phraseProgress = 0;
        _listeningProblem = null;

        // A model already on the disk only has its lists written again, after the things it can be
        // asked to do changed. Nothing is fetched for that.
        if (!model.IsDownloaded(folder))
        {
            // A test copy downloads nothing; it lists the model as missing and says why.
            if (!_data.MayDownload)
            {
                _phraseFailed = true;
                _listeningProblem = DataFolder.NoDownloadInATestCopy;
                Log.Information("Test copy: the phrase model is not downloaded");
                return;
            }

            Log.Information(
                "Downloading the phrase model {Name} from {Url} ({Size:N0} bytes)", model.Name, model.Url, model.Size);
        }

        var progress = new Progress<double>(p => _phraseProgress = p);
        _phraseDownload = Task.Run(() => new PhraseDownload(_http!).RunAsync(model, folder, progress));
    }

    private void FinishPhraseDownload(Task<PhraseDownloadResult> finished)
    {
        PhraseDownloadResult result;
        try
        {
            result = finished.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _phraseFailed = true;
            _listeningProblem = $"The phrase model could not be downloaded: {ex.Message}";
            Log.Warning(ex, "The phrase model download failed");
            return;
        }

        if (result.Ready)
        {
            _phrasePresent = true;
            _phraseProgress = 1;
            Log.Information("The phrase model is ready ({Outcome})", result.Outcome);
            return;
        }

        _phraseFailed = true;
        _listeningProblem = result.Outcome switch
        {
            PhraseDownloadOutcome.WrongFile => $"The download was not the expected file and was thrown away. {result.Detail}",
            PhraseDownloadOutcome.Unreachable => $"The phrase model could not be downloaded. {result.Detail}",
            _ => $"Listening could not be set up. {result.Detail}",
        };

        Log.Warning("The phrase model download failed: {Outcome} {Detail}", result.Outcome, result.Detail);
    }

    /// <summary>
    /// The listener heard a phrase, on its own thread. Brought onto the window's thread, because
    /// everything below saves a clip and redraws.
    /// </summary>
    private void HeardFromAnotherThread(Command command)
        => Dispatcher.UIThread.Post(() => CrashGuard.Run("acting on a phrase", () => HeardAPhrase(command)));

    /// <summary>
    /// The listener heard the client's own name, on its own thread. Brought onto the window's
    /// thread so the screen can say it is waiting now rather than at the next redraw, and asked to
    /// say it again when the waiting is over — a screen that said "waiting" for a second after the
    /// client had stopped would be a screen that lies.
    /// </summary>
    private void HeardItsNameFromAnotherThread()
        => Dispatcher.UIThread.Post(() => CrashGuard.Run("hearing its name", () =>
        {
            Render();
            DispatcherTimer.RunOnce(
                () => CrashGuard.Run("refreshing the window", Render),
                NameHeard.Window + TimeSpan.FromMilliseconds(100));
        }));

    private static void LogListening(string line, Exception? ex)
    {
        if (ex is null)
            Log.Information("Listening: {Line}", line);
        else
            Log.Warning(ex, "Listening: {Line}", line);
    }

    /// <summary>
    /// Somebody said the client's name and then told it to do something: do it, and answer them.
    /// </summary>
    /// <remarks>
    /// <para><strong>It never looks like it worked when it did not.</strong> Inside a headset there
    /// is no settings screen and no file explorer, so a phrase that quietly did nothing would leave
    /// a moderator believing they had kept a moment or hidden a panel. Every reason something could
    /// not be done is answered out loud instead (listening design §6), and a clip is answered once
    /// the recorder has actually written the file, through the same wait the button uses.</para>
    /// <para><strong>One sentence, one action.</strong> Two guards, and neither replaces the other:
    /// <see cref="NameHeard"/> stops waiting the moment it answers, so an instruction that arrives
    /// without a fresh name reaches nothing; <see cref="PhraseHeard"/> refuses a second match
    /// within a few seconds, whichever it was, which covers the matcher offering the same words
    /// twice and a moderator repeating themselves.</para>
    /// <para>It is written into the client's own journal every time, so the Events page shows every
    /// occasion the microphone acted on something — including the ones where nothing
    /// happened.</para>
    /// </remarks>
    private void HeardAPhrase(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (_state is null || _phraseRule?.Ask() is not true)
            return;

        var said = $"{PhraseModel.Default.Called}, {command.Said}";

        if (command.Does is WhatToDo.Rejoin)
        {
            _ = CrashGuard.RunAsync("rejoining VRChat", () => RejoinInstanceAsync($"Heard “{said}”", byVoice: true, automatic: false));
            return;
        }

        if (command.Does is WhatToDo.StartListening or WhatToDo.StopListening or WhatToDo.SendDraft)
        {
            _ = CrashGuard.RunAsync("a listening session", () => HeardForTheSessionAsync(command.Does, said));
            return;
        }

        if (command.Does is not WhatToDo.SaveClip)
        {
            ShowOrHideTheOverlay(command.Does, said);
            return;
        }

        var clips = _state.Clips;

        if (clips.CanSave)
        {
            _journal?.RecordNote(
                "this PC",
                $"Heard “{said}” and saved a clip.{NothingKept()}");

            _clipAskedBySpeaking = true;
            SaveClip();
            return;
        }

        var why = clips.State switch
        {
            ClipRecordingState.Off => "Clips are switched off, so there was nothing to save.",
            ClipRecordingState.Waiting => "VRChat is not running, so there was nothing to save.",
            ClipRecordingState.NoWindow => "Modbot has not found VRChat's window yet, so there was nothing to save.",
            ClipRecordingState.NothingRecordedYet => "Nothing has been recorded from VRChat's window yet, so there was nothing to save.",
            ClipRecordingState.MinimisedNothingRecordedYet => "VRChat is minimised and nothing has been recorded yet, so there was nothing to save.",
            ClipRecordingState.FolderUnusable => "The clips folder cannot be used, so nothing was saved.",
            ClipRecordingState.NotOnThisMachine => "This PC cannot record, so nothing was saved.",
            _ => "Recording has stopped, so nothing was saved.",
        };

        _journal?.RecordNote("this PC", $"Heard “{said}”, but no clip could be saved. {why}");
        Log.Information("Heard a phrase but no clip could be saved: {Why}", why);
        AnswerOutLoud(false, why);
        Render();
    }

    /// <summary>What a journal line says about a spoken command's words; nothing while a session records them.</summary>
    private string NothingKept()
        => _session?.State is ListeningSessionState.Listening ? "" : " Nothing of what was said was recorded or sent.";

    /// <summary>
    /// Somebody asked for the panel in front of them to be put up or taken away.
    /// </summary>
    /// <remarks>
    /// <para><strong>The panel in the headset, and only that one.</strong> A moderator wearing a
    /// headset who says "hide overlay" means the thing in front of their face. The notification
    /// panel is not touched, because it comes and goes by itself and is how they are told a flagged
    /// person walked in — hiding that is losing the thing they most need. The window over VRChat is
    /// not touched either: it takes the keyboard when it comes up, which is what somebody who
    /// pressed a key for it wanted and is not what somebody inside a headset wants, and it has the
    /// shortcut of its own for exactly that reason (listening design §12.3).</para>
    /// <para><strong>The same show and hide the panel already uses.</strong> It is the one the
    /// panel is put up with when it is first built, rather than the settings switch beside it: the
    /// switch is what builds the panel and connects to SteamVR, and turning that off and on again
    /// by voice would tear down a texture and a drawing loop to do the work of a curtain. Saying
    /// "hide overlay" does not change what is in <c>settings.json</c>; a moderator who wants it
    /// gone for good still has the switch.</para>
    /// </remarks>
    private void ShowOrHideTheOverlay(WhatToDo what, string said)
    {
        var show = what is WhatToDo.ShowOverlay;

        if (_overlayHost is null)
        {
            var off = show
                ? "The overlay is switched off, so there was nothing to show."
                : "The overlay is switched off, so there was nothing to hide.";

            _journal?.RecordNote("this PC", $"Heard “{said}”, but nothing happened. {off}");
            SayBack(off, worked: false);
            Render();
            return;
        }

        if (_overlayHost.Status.State is not OverlayRuntimeState.Running)
        {
            var away = show
                ? "The headset is not running, so there was nothing to show."
                : "The headset is not running, so there was nothing to hide.";

            _journal?.RecordNote("this PC", $"Heard “{said}”, but nothing happened. {away}");
            SayBack(away, worked: false);
            Render();
            return;
        }

        if (show)
            _overlayHost.Show();
        else
            _overlayHost.Hide();

        ShowButton();

        _journal?.RecordNote(
            "this PC",
            $"Heard “{said}” and {(show ? "showed" : "hid")} the overlay.{NothingKept()}");

        SayBack(show ? "Overlay shown." : "Overlay hidden.", worked: true);
        Render();
    }

    /// <summary>
    /// Answers a moderator who asked for a clip out loud, and nobody else.
    /// </summary>
    /// <remarks>
    /// <para>The voice says the sentence when the voice is on and reporting is not paused. When it
    /// is not, a saved clip gets the notification sound — as long as the sound itself is switched
    /// on — and a clip that was <em>not</em> saved gets nothing, because one short sound cannot say
    /// which of six reasons it was, and a sound that meant both "kept" and "not kept" would be
    /// worse than silence. The reason is on the Clips card, on the overlay's own Save a clip
    /// control for eight seconds, and in the Events page either way.</para>
    /// <para>A Save a clip that was <em>pressed</em> is never answered here: whoever pressed it is
    /// looking at the thing they pressed.</para>
    /// </remarks>
    private void AnswerOutLoud(bool saved, string? instead = null)
    {
        if (!_clipAskedBySpeaking)
            return;

        _clipAskedBySpeaking = false;

        SayBack(instead ?? (saved ? "Clip saved." : "The clip could not be saved."), saved);
    }

    /// <summary>
    /// The one way the client answers somebody who spoke to it, whatever they asked for.
    /// </summary>
    /// <remarks>
    /// The voice says the sentence when the voice is on and reporting is not paused. When it is
    /// not, something that worked gets the notification sound — as long as the sound itself is
    /// switched on — and something that did not gets nothing, because one short sound cannot say
    /// which reason it was, and a sound that meant both "done" and "not done" would be worse than
    /// silence.
    /// </remarks>
    private void SayBack(string sentence, bool worked)
    {
        if (_voice?.Announcer.Answer(sentence) is true)
            return;

        // The soft single chime rather than the alert: something that worked is news about
        // something the moderator themselves asked for, not a reason to look up.
        if (worked && _state?.Settings.Notifications.Bleep is true)
            _bleep?.Play(Tune.Chime);
    }

    /// <summary>
    /// The Listening card changed. Saved as the whole <c>listenForPhrase</c> object, then acted on
    /// at once: turning it off closes the microphone now rather than at the next restart.
    /// </summary>
    private void SetListening(ListeningSettings listening)
    {
        ArgumentNullException.ThrowIfNull(listening);

        if (_state is null || _state.Settings.Listening == listening)
            return;

        var before = _state.Settings.Listening;
        _state.Settings = _state.Settings with { Listening = listening };

        if (!CompanionSettings.SaveListening(_settingsPath, listening))
            Log.Warning("Could not save the listening settings to {Path}", _settingsPath);

        // A new switch-on gets a fresh go at a download that failed last time, and a clean card.
        if (!before.On && listening.On)
        {
            _phraseFailed = false;
            _listeningProblem = null;
        }

        if (!listening.On && _listener is not null)
        {
            _listener.Stop();
            _listener.Dispose();
            _listener = null;
        }

        Log.Information(
            listening.On
                ? "Listening for a phrase is on: the microphone opens while VRChat runs"
                : "Listening for a phrase is off: no microphone is opened");

        ApplyListening();
        Render();
    }

    /// <summary>
    /// The window was closed with the X: the client is still here, still reporting, and the tray
    /// icon is where it now lives. Said the first few times only, and counted in settings.json so
    /// somebody who closes the window twenty times a day is told three times.
    /// </summary>
    private void ClosedToTray()
    {
        if (_state is null)
            return;

        var notifications = _state.Settings.Notifications;
        if (!notifications.ShowTrayNotice)
            return;

        var counted = notifications.WithTrayNoticeShown();
        _state.Settings = _state.Settings with { Notifications = counted };

        if (!CompanionSettings.SaveNotifications(_settingsPath, counted))
            Log.Warning("Could not save the notification settings to {Path}", _settingsPath);

        TrayNoticeWindow.Show(TrayNoticeWindow.MinimisedLine);
    }

    /// <summary>One turn of the voice, never overlapping itself: a line takes seconds to say.</summary>
    private async Task VoiceTickAsync()
    {
        if (_voice is null || _state is null || _voiceTicking)
            return;

        _voiceTicking = true;
        try
        {
            // Silent while any paired server is paused: pausing means "stop watching what I do",
            // and a voice narrating the instance would be watching.
            await _voice.TickAsync(_state.Connections.Any(c => c.IsPaused));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            _voiceTicking = false;
        }
    }

    /// <summary>The Voice card changed. Takes effect at once; the file is written a moment later.</summary>
    private void SetVoice(VoiceSettings voice)
    {
        if (_state is null || _voice is null || _state.Settings.Voice == voice)
            return;

        var before = _state.Settings.Voice;
        _state.Settings = _state.Settings with { Voice = voice };
        _voice.Apply(before, voice);

        _voiceSave.Stop();
        _voiceSave.Start();
        Render();
    }

    /// <summary>
    /// Check my setup: every part tried live, the answer kept for the page and put up in the headset.
    /// </summary>
    private void CheckSetup()
    {
        if (_state is not { } state)
            return;

        // Drawn first so what is checked is what is current.
        Render();

        _ = CrashGuard.RunAsync(
            "checking the setup",
            () => CheckSetupAsync(state, _popUps, new LiveSetupDevices(this), Render, SetupTimeouts.Default));
    }

    /// <summary>The whole of one press, apart from the client it is pressed in, so it can be tested.</summary>
    /// <remarks>
    /// A press while the checks are running does nothing. The last answer's cards are taken away
    /// before the new ones go up, so a part that now passes does not keep a failed card. Shown to the
    /// pop-ups without a kind, so the Tell me about card never hides it: somebody pressed the button
    /// to see it. Called on the UI thread and comes back to it.
    /// </remarks>
    internal static async Task CheckSetupAsync(
        CompanionAppState state,
        PopUps? popUps,
        ISetupDevices devices,
        Action render,
        SetupTimeouts timeouts)
    {
        if (state.SetupRunning)
            return;

        state.SetupRunning = true;
        render();

        try
        {
            var result = await SetupCheck.RunAsync(
                state.Snapshot(),
                devices,
                timeouts,
                open =>
                {
                    state.SetupMicrophoneOpen = open;
                    render();
                });
            state.Setup = result;

            if (popUps is null)
                return;

            foreach (var id in SetupCheck.CardIds())
                popUps.Clear(id);

            foreach (var card in result.Cards())
                popUps.Show(card);
        }
        finally
        {
            state.SetupRunning = false;
            render();
        }
    }

    private void TestVoice()
    {
        _voice?.Test();
        Render();
    }

    /// <summary>
    /// A server rejected this device's token: reporting to it has stopped and will not restart on
    /// its own, which is the one problem worth hearing in the headset. Said once per server,
    /// whichever half of the companion noticed first.
    /// </summary>
    private void AnnounceTokenRejected(string serverId)
    {
        if (!_tokenRejectionsSpoken.Add(serverId))
            return;

        _bleep?.Ask(NotificationKind.Problem, serverId);
        _buzzer?.Ask(NotificationKind.Problem);
        _voice?.Announcer.Problem($"{serverId} rejected this device. Modbot has stopped reporting to it.");
    }

    private void NoticeTokenRejections()
    {
        foreach (var stopped in _state?.Connections.Where(c => c.State is ConnectionState.Stopped) ?? [])
            AnnounceTokenRejected(stopped.ServerId);
    }

    void IOverlayListener.AlertShown(FlaggedJoinAlert alert)
    {
        // The same moment the overlay draws its card: a sound that points at something already on
        // screen, and one sound however many times the alert is noticed.
        // Asked about by id, the way a plain join is, so the sound can tell they are one person.
        _bleep?.Ask(NotificationKind.FlaggedJoin, alert.SubjectId);
        _buzzer?.Ask(NotificationKind.FlaggedJoin);

        if (alert.IsCrash)
        {
            _voice?.Announcer.Problem("Possible crash");
            Dispatcher.UIThread.Post(() => CrashGuard.Run(
                "saving a clip for a possible crash", () => SaveClipByItself(ClipAutomaticReason.PossibleCrash)));
        }
        else
        {
            _voice?.Announcer.FlaggedJoin(alert.DisplayName, alert.SubjectId);
        }
    }

    void IOverlayListener.TokenRejected(string label) => AnnounceTokenRejected(label);

    void IOverlayListener.HelpCalled(string placedBy)
    {
        _bleep?.Ask(NotificationKind.HelpCall, placedBy);
        _buzzer?.Ask(NotificationKind.HelpCall);
        _voice?.Announcer.HelpCall(placedBy);
    }

    // The placing finishes on whatever thread the server answered on; the recorder and the window
    // belong to the window's own.
    void IOverlayListener.HelpAsked()
        => Dispatcher.UIThread.Post(() => CrashGuard.Run(
            "saving a clip for a help call", () => SaveClipByItself(ClipAutomaticReason.AskedForHelp)));

    /// <summary>The Events page's filter bar changed. Remembered in settings.json so the page opens the way it was left.</summary>
    private void SetEventsFilters(EventFilterSet filters)
    {
        if (_state is null || _state.Settings.EventsFilters.Equals(filters))
            return;

        _state.Settings = _state.Settings with { EventsFilters = filters };

        if (!CompanionSettings.SaveEventsFilters(_settingsPath, filters))
            Log.Warning("Could not save the Events filters to {Path}", _settingsPath);
    }

    private void SetCloseToTray(bool on)
    {
        if (_state is null || _state.Settings.CloseToTray == on)
            return;

        _state.Settings = _state.Settings with { CloseToTray = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.CloseToTrayField, on))
            Log.Warning("Could not save the close-to-tray switch to {Path}", _settingsPath);

        Render();
    }

    private void SetRejoinAutomatically(bool on)
    {
        if (_state is null || _state.Settings.RejoinAutomatically == on)
            return;

        _state.Settings = _state.Settings with { RejoinAutomatically = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.RejoinAutomaticallyField, on))
            Log.Warning("Could not save the rejoin switch to {Path}", _settingsPath);

        Render();
    }

    /// <summary>
    /// The General card's Debug page switch, which takes effect at once. It does nothing while
    /// <c>MODBOT_DEBUG_MODE</c> keeps the page on, and it never opens or closes the test remote.
    /// </summary>
    private void SetDebugPage(bool on)
    {
        if (_state is null || _state.DebugMode || _state.Settings.DebugPage == on)
            return;

        _state.Settings = _state.Settings with { DebugPage = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.DebugPageField, on))
            Log.Warning("Could not save the Debug page switch to {Path}", _settingsPath);

        if (on)
            StartDebugPage();
        else
            StopDebugPage();

        Render();
    }

    /// <summary>
    /// The General card's Send health to the server switch. It applies at once to every paired
    /// server; the health sender sees the change on its next turn and sends the one last "turned
    /// off" note.
    /// </summary>
    private void SetSendHealth(bool on)
    {
        if (_state is null || _state.Settings.SendHealth == on)
            return;

        _state.Settings = _state.Settings with { SendHealth = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.SendHealthField, on))
            Log.Warning("Could not save the send-health switch to {Path}", _settingsPath);

        Render();
    }

    private void SetStartWithWindows(bool on)
    {
        if (_state is null || _state.Settings.StartWithWindows == on && _state.Startup.On == on)
            return;

        _state.Settings = _state.Settings with { StartWithWindows = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.StartWithWindowsField, on))
            Log.Warning("Could not save the start-with-Windows switch to {Path}", _settingsPath);

        ApplyStartWithWindows();
        Render();
    }

    /// <summary>
    /// Brings up the half that reads VRChat's log and reports what it sees.
    /// </summary>
    /// <remarks>
    /// <para><strong>Every log, read once.</strong> Every running VRChat client's log is followed,
    /// and each is read once, not once per group: a moderator staffing several groups runs one
    /// Modbot client, not one per group. Everything after the read is per-server and separate — its
    /// own token, its own queue, its own pause switch.</para>
    /// <para><strong>It runs whether or not anything is paired.</strong> Nothing is transmitted
    /// until a server is, but the reading has to be happening for the client to know where the
    /// moderator is standing the moment they do pair.</para>
    /// </remarks>
    private void StartEngine()
    {
        var folder = VRChatLogFolders.Resolve(_state!.Settings.VRChatLogFolder);
        _tail = new VRChatLogTail(folder);
        _logSetup = new VRChatLogSetupCheck(_clock, PresenceObserver.InstanceStaleAfter);
        _state.LogFolder = folder;
        Log.Information("Watching VRChat's log folder {Directory}", folder);

        var observer = new PresenceObserver(_tail, _clock);
        if (!_state.SafeStart)
            ReadAway(observer);

        _engine = new CompanionEngine(
            observer,
            _clock,
            timeProbe: new HttpServerTimeProbe(_http!, _clock),
            backup: _cloudBackup,
            journal: _journal,
            voice: _voice?.Announcer,

            // The same observations, offered to the pop-up overlay and to the bleep. Both ask the
            // moderator's filters, and everything this adds is off until it is ticked on.
            // A join waits a few seconds for the person's trust rank and 18+ mark when a paired
            // server covers the instance, since the server only learns of them from this client's
            // own report. Both are asked about the instance the join happened in, which with
            // several VRChat clients running need not be the one shown.
            notices: _notices = new EventNotifier(
                () => observer.ModeratorId,
                (popUp, kind) => _popUps?.Show(popUp, kind),
                (kind, about) =>
                {
                    _bleep?.Ask(kind, about);
                    _buzzer?.Ask(kind);
                },
                clock: _clock,
                ownIds: () => observer.OwnIds,
                // A made-up person from the Debug page's test events carries the rank and 18+
                // mark it was given; everybody real, what the paired server said.
                infoFor: seen => _testEvents?.InfoOf(seen.SubjectId)
                    ?? _overlay?.InfoOf(seen.SubjectId, seen.Instance),
                infoComingFor: seen => _overlay?.InfoComing(seen.Instance) == true));

        // What the log completes also fills the overlay's Audit Log in an instance no paired server manages,
        // where no server has anything to say. Read only; nothing here is sent.
        _engine.Observed += observed => _overlay?.NoteObserved(observed);

        // A test copy never tells a server anything about itself (DataFolder.MayReportHealth).
        if (_data.MayReportHealth)
        {
            _health = new CompanionHealthSender(
                new HttpCompanionHealthClient(_http!),
                _clock,
                () => _state!.Snapshot(),
                () => _engine!.Connections,
                () => _state!.Settings.SendHealth,
                CompanionLog.ErrorLines);
        }

        _engineLoop.Tick += async (_, _) => await CrashGuard.RunAsync("reading VRChat's log", EngineTickAsync);
        _engineLoop.Start();
    }

    /// <summary>
    /// Offers the health sender its turn. It runs on its own, so a slow server never holds up the
    /// reading loop, and it never overlaps itself.
    /// </summary>
    private void TickHealth()
    {
        if (_health is { } health)
            _ = RunHealthTickAsync(health);
    }

    private async Task RunHealthTickAsync(CompanionHealthSender health)
    {
        try
        {
            await health.TickAsync(_healthStop.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Debug, not Warning: a warning would be offered to the very report that failed.
            Log.Debug(ex, "A health report could not be sent");
        }
    }

    /// <summary>
    /// Sends the closing note to each server, waiting only a few seconds for the answers.
    /// </summary>
    private void CloseHealth()
    {
        var health = _health;
        _health = null;
        _healthStop.Cancel();
        if (health is null)
            return;

        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            health.CloseAsync(limit.Token).Wait(TimeSpan.FromSeconds(4));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "The closing health note could not be sent");
        }
    }

    /// <summary>
    /// One turn of the reading loop, never overlapping itself.
    /// </summary>
    /// <remarks>
    /// A turn can hold an outbound batch open for as long as the network takes, and stacking those
    /// on a timer would put several copies of the same batch in flight on a machine that is also
    /// running a game.
    /// </remarks>
    private async Task EngineTickAsync()
    {
        if (_engine is null || _engineTicking)
            return;

        _engineTicking = true;
        try
        {
            var tick = await _engine.TickAsync();
            _consecutiveTickFailures = 0;

            // Joins that were waiting for a trust rank and 18+ mark, once a second even with every
            // overlay off: the sound waits with the card, and a sound has no overlay to tick it.
            _notices?.TellWaiting();
            if (_state is not null)
            {
                _state.ReadingFault = null;

                if (_logSetup is not null && _tail is not null)
                    _state.LogSetup = _logSetup.Look(_tail.Folder);
            }

            DescribeTick(tick);
            NoticeTokenRejections();
            TickHealth();
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // This used to escape the timer's handler, and an exception that escapes an async
            // event handler ends the process -- silently, for a windowed program. Now it is
            // written down with everything known about where the reader was, shown in the window,
            // and the loop carries on; a fault that repeats stops the reader rather than the client.
            _consecutiveTickFailures++;
            var health = _engine.LogHealth;

            Log.Error(
                ex,
                "Reading VRChat's log failed (failure {Count} in a row). File {File}; lines read {Lines}; "
                + "behaviour lines {Behaviour}; recognised events {Recognised}; last line at {LastLine}",
                _consecutiveTickFailures, _tail?.CurrentFile, health.LinesRead, health.BehaviourLines,
                health.RecognisedEvents, health.LastLineAt);

            if (_state is not null)
                _state.ReadingFault = $"{ex.GetType().Name}: {ex.Message}";

            if (_consecutiveTickFailures >= 5)
            {
                _engineLoop.Stop();
                CrashGuard.Report(
                    new InvalidOperationException(
                        "Reading VRChat's log failed five times in a row, so the reader has been stopped. "
                        + "Restart the companion once the cause is fixed. Last error: " + ex.Message, ex),
                    "reading VRChat's log",
                    fatal: false);
            }
        }
        finally
        {
            _engineTicking = false;
        }
    }

    private void DescribeTick(EngineTick tick)
    {
        // Every running client's log, in an order that does not depend on which wrote last: with two
        // clients the tail's latest file changes from one tick to the next.
        var running = string.Join(
            ", ",
            _engine!.Clients.Select(c => c.LogFile).Order(StringComparer.OrdinalIgnoreCase));
        var file = running.Length > 0 ? running : _tail?.CurrentFile;
        if (!string.Equals(file, _lastLoggedFile, StringComparison.OrdinalIgnoreCase))
        {
            Log.Information("Reading VRChat log {File}", file ?? "(none yet)");
            _lastLoggedFile = file;
        }

        var health = _engine!.LogHealth;

        // The first pass over an existing log is history: it produces no observations, and it is
        // also the pass that reads the most and is likeliest to hit something unexpected. So
        // lines read is reported on its own whenever it moves, observations or not.
        if (health.LinesRead != _lastLoggedLines)
        {
            Log.Verbose(
                "Read {Lines} lines from VRChat's log this tick ({Total} so far: {Behaviour} behaviour lines, {Recognised} recognised events)",
                health.LinesRead - _lastLoggedLines, health.LinesRead, health.BehaviourLines, health.RecognisedEvents);
            _lastLoggedLines = health.LinesRead;
        }

        // Quiet ticks are the normal state and are not worth a line each; a tick that did
        // anything says exactly what.
        if (tick.Observed == 0 && tick.BatchesSent == 0)
            return;

        Log.Verbose(
            "Tick: {Observed} observations, {Routed} routed, {Dropped} dropped, {Sent} sent to servers; "
            + "totals: {Lines} lines read, {Behaviour} behaviour lines, {Recognised} recognised events",
            tick.Observed, tick.Routed, tick.Dropped, tick.BatchesSent,
            health.LinesRead, health.BehaviourLines, health.RecognisedEvents);
    }

    /// <summary>
    /// Gives one paired server everything it needs to be reported to, separately from every other.
    /// </summary>
    /// <remarks>
    /// <para><strong>What this puts on your disk.</strong> One queue file per server, under your
    /// own profile folder, holding observations that have not been sent yet. It is bounded by both
    /// size and age, and unpairing deletes it.</para>
    /// <para><strong>What it sends, and where.</strong> Those observations, to that one server's
    /// address and nowhere else, and only ever for instances belonging to the group that server
    /// declared it manages.</para>
    /// <para><strong>The machine's own timezone is supplied here</strong>, because VRChat's
    /// timestamps carry no offset at all and something has to say which instant <c>20:27:14</c>
    /// names. It is read from Windows, not asked of any server, and it is applied per server
    /// alongside that server's separately measured clock offset.</para>
    /// </remarks>
    private void Connect(ServerPairing pairing)
    {
        if (_engine is null || _state is null)
            return;

        var serverClock = new ServerClock(_clock);
        var buffer = new FileEventBuffer(QueuePath(pairing.ServerId), _clock);
        _buffers[pairing.ServerId] = buffer;

        var connection = new ServerConnection(
            pairing,
            buffer,
            new PresenceEventMapper(new LogTimestampConverter(), serverClock),
            serverClock,
            _transport!,
            _clock,
            ModbotVersion.Release,
            journal: _journal);

        _engine.Add(connection);
        _state.Connections.Add(connection);
    }

    /// <summary>
    /// Where one server's unsent observations wait.
    /// </summary>
    /// <remarks>
    /// The server id is the host name from the pairing token, so it is filtered down to characters
    /// a path can hold rather than trusted — a name is not a file name, and treating one as the
    /// other is how a stray character becomes a write somewhere unintended.
    /// </remarks>
    private string QueuePath(string serverId)
    {
        var safe = new string([.. serverId.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_')]);

        return Path.Combine(_directory, "queue", $"{safe}.jsonl");
    }

    /// <summary>
    /// Brings up the overlay: the drive loop, and whichever of its two panels are switched on --
    /// the headset panel, and the window that sits over VRChat on a monitor.
    /// </summary>
    /// <remarks>
    /// <para>No SteamVR is the ordinary case, not a fault: presence coverage comes from moderators
    /// reporting, and only some of them wear a headset. The loop runs either way -- it keeps the
    /// local cache warm and costs nothing when there is nothing to draw -- and the runtime simply
    /// reports that there is no headset to show it on.</para>
    /// <para>A failure to create the Direct3D surface is not allowed to take the client down with
    /// it. Reporting presence is the job that cannot be filled in later; the overlay is the one that
    /// can wait for a restart.</para>
    /// <para>With both panels switched off, none of this happens: no texture, no drawing loop, no
    /// controllers read, no window and no VR runtime connected to -- and, because the driver is
    /// what owns them, no live connection to a paired server either. Off is a moderator saying they
    /// do not want the overlay, so the honest answer is to do none of the work.</para>
    /// <para>With only the desktop overlay on, the drive loop runs and the headset half is not
    /// built: no texture, no controllers, no SteamVR. That is the moderator asking for the window
    /// and nothing else, which is a thing a great many of them will want, because most of them
    /// play on a monitor.</para>
    /// <para>And with the headset panel on but no headset running -- which is most of the time on
    /// most of these machines -- the panel is built and its texture is not. That waits for
    /// <see cref="AttachOverlay"/> to find a runtime, because a graphics device and a
    /// four-megabyte texture for a picture nobody can see measured about forty megabytes and forty
    /// threads. The switch still means what it says: the moment a moderator starts SteamVR the
    /// ten-second look picks it up and the panel appears.</para>
    /// </remarks>
    private void StartOverlay()
    {
        _overlayRetries.Clear();
        MakeOverlayHost();

        StartDriver();

        WireOverlayLoops();
        _inputLoop.Start();
    }

    /// <summary>
    /// Builds the headset panel and wires it up. Whatever that throws (a graphics card out of
    /// memory included) puts the panel away for a later try instead of reaching the crash box
    /// (<see cref="OverlayFailed"/>).
    /// </summary>
    private void MakeOverlayHost()
    {
        try
        {
            _overlayHost = OverlayHost.Create(placement: _state?.Settings.Overlay);
            _overlayHost.KeepLastFrame = _state?.DebugPageOn is true;
            _overlayHost.EditMode = _state?.Settings.OverlayEditMode is true;
            _overlayHost.PushStep = PushStep(_state?.Settings.OverlayPushSpeed);
            OpenVrSession.Shared.GripTake = CompanionSettings.GripTake(_state?.Settings.OverlayGripSensitivity ?? CompanionSettings.DefaultGripSensitivity);

            MakeButtonHost();

            StartHeadsetPaletteWatch();
            AttachOverlay();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            OverlayFailed(ex);
        }

        if (_overlayHost is not null)
        {
            // Drawing already (the Debug page keeps a frame) is as good as attached: it worked.
            if (_overlayHost.IsDrawing)
                _overlayRetries.Clear();

            // The group's picture out of the companion's own cache, so the panel in the headset
            // names the community the same way the window over VRChat does. The panel fetches
            // nothing.
            _overlayHost.GroupIcon = url => Window.Pictures?.For(url);

            // A controller's doing goes to the drive loop (taps) and to settings (where
            // the panel was left), so it is where it was left next time.
            _overlayHost.Tapped += target => _overlay?.Tap(target);
            _overlayHost.NameTyped += (list, name) => _overlay?.SetName(list, name);
            _overlayHost.HeadsUpTyped += words => _overlay?.SetHeadsUpText(words);
            _overlayHost.FindTyped += words => _overlay?.SetFind(words);
            _overlayHost.FindSpeakPressed += ToggleFindSpeech;
            _overlayHost.DictatePressed += ToggleDictateFromDesktop;
            _overlayHost.CloseRequested += () =>
            {
                if (_overlayHost is { Hidden: false })
                    TogglePanel();
            };
            ShowHeadsetDictate();
            // Saved once a change has settled rather than on every tick of a drag or a held grip: a
            // panel being moved changes thirty times a second, and the file needs the last one.
            _overlayHost.PlacementChanged += placement =>
            {
                if (_state is null)
                    return;

                _state.Settings = _state.Settings with { Overlay = _state.Settings.SharedOverlay.Feed(placement) };

                // The tab shows only what the panel is fixed to, so this draws only when that
                // changed: a press on Fixed to, or a panel carried from the head into the room.
                ShowOnDashboard();

                _placementSave.Stop();
                _placementSave.Start();
            };
        }
    }

    /// <summary>
    /// The show and hide button comes up with the panel and goes with it. It is always built, even
    /// with the <strong>Show Modbot button</strong> switch off, which only keeps it out of the headset:
    /// the stick shortcut is read through it. It draws nothing and touches no graphics card until a
    /// headset is running, and not at all while it is switched off.
    /// </summary>
    private void MakeButtonHost()
    {
        if (_buttonHost is not null)
            return;

        var buttonPlace = _state?.Settings.OverlayButtonPlace ?? ButtonPlace.Corner;
        _buttonHost = ButtonHost.Create(buttonPlace, placement: (_state?.Settings.OverlayButtonSpots ?? ButtonSpots.None).For(buttonPlace));
        _buttonHost.EditMode = _state?.Settings.OverlayEditMode is true;
        _buttonHost.PushStep = PushStep(_state?.Settings.OverlayPushSpeed);
        _buttonHost.PlacementChanged += ButtonPlacementChanged;
        _buttonHost.Shortcut = ButtonShortcutNow();
        _buttonHost.Pressed += TogglePanel;
        _buttonHost.DictatePressed += ToggleDictateFromDesktop;
        _buttonHost.ShortcutHeld += TogglePanel;
        _buttonHost.Shown = _state?.Settings.SharedOverlay.ShowButton is not false;
    }

    /// <summary>
    /// The headset panel threw on its way up: logged, put away, shown on the Overlay page as
    /// <c>Could not start</c>, and tried again in a minute while tries are left. The companion
    /// carries on either way.
    /// </summary>
    private void OverlayFailed(Exception ex)
    {
        var again = _overlayRetries.Failed(ex, _clock.UtcNow);
        Log.Warning(ex, "The headset panel could not start ({Reason}); the companion carries on without it", _overlayRetries.Reason);
        if (again)
            Log.Information("The headset panel is tried again in a minute (try {Tries} of {Most})", _overlayRetries.Tries, PanelRetries.MostTries);
        else
            Log.Warning("The headset panel is not tried again until it is switched off and on, or Modbot restarts");

        _preview?.Close();
        LogHeadsetNumbers("detached");
        _overlayHost?.Dispose();
        _overlayHost = null;
        // Gone with the panel it was pinned into: the next one starts on the live screen.
        _pinnedSample = null;
        DisposeButton();
        DisposeChat();
        _overlayAttachedAt = null;
        StopHeadsetPaletteWatchIfUnused();

        if (again)
            StartPanelRetry();
    }

    /// <summary>Starts the timer that tries a failed panel again, wiring it the first time.</summary>
    private void StartPanelRetry()
    {
        if (!_panelRetryWired)
        {
            _panelRetryWired = true;
            _panelRetry.Tick += (_, _) => CrashGuard.Run("trying a headset panel again", RetryPanels);
        }

        _panelRetry.Start();
    }

    /// <summary>
    /// Tries again each headset panel that is switched on, failed, and has waited its minute. The
    /// timer stops once nothing is waiting.
    /// </summary>
    private void RetryPanels()
    {
        var now = _clock.UtcNow;

        if (_overlayHost is null && _overlaySwitch is { Running: true } && _overlayRetries.Due(now))
        {
            MakeOverlayHost();
            if (_overlayHost is not null)
                Log.Information("The headset panel started on another try");
        }

        if (_notifyHost is null && _notifySwitch is { Running: true } && _notifyRetries.Due(now))
        {
            if (MakeNotifyHost())
            {
                NotifyHostUp();
                Log.Information("The notification overlay started on another try");
            }
        }

        var waiting = (_overlayHost is null && _overlaySwitch is { Running: true } && _overlayRetries is { Failing: true, GaveUp: false })
            || (_notifyHost is null && _notifySwitch is { Running: true } && _notifyRetries is { Failing: true, GaveUp: false });

        if (!waiting)
            _panelRetry.Stop();
    }

    /// <summary>
    /// Takes the main headset panel down, for the Headset card's <strong>On</strong> switch.
    /// </summary>
    /// <remarks>
    /// The controller loop stops and disposing the host detaches the panel from the VR runtime and
    /// frees the texture. The drive loop keeps running while the notification overlay or the
    /// window over VRChat is on, because both are fed by the same reads and the same live link;
    /// with all three off it stops too, which closes the live connection to each paired server and
    /// drops the roster held in memory. What is left running either way is the half that reads
    /// VRChat's log and reports, which the overlay was never part of.
    /// </remarks>
    private void StopOverlay()
    {
        // The notification panel is held with the same controllers, so the loop stays while it is up.
        if (_notifyHost is null)
            StopInputLoop();

        _placementSave.Stop();

        _preview?.Close();
        _pinnedSample = null;


        LogHeadsetNumbers("detached");
        _overlayHost?.Dispose();
        _overlayHost = null;
        DisposeButton();
        DisposeChat();
        StopHeadsetPaletteWatchIfUnused();

        _overlayAttachedAt = null;
        _overlayLastDrewAt = null;
        _overlayFramesSeen = 0;
        _overlayAttachTriedAt = DateTimeOffset.MinValue;

        // Switched off is a fresh start: switching it on again gets every try back.
        _overlayRetries.Clear();

        StopDriverIfNobodyWantsIt();

        Log.Information("The main overlay was switched off");
    }

    /// <summary>
    /// Brings up the notification overlay: the pop-ups, fixed to a corner of the view.
    /// </summary>
    /// <remarks>
    /// <para>Its own host, its own texture and its own placement, worked out from the screen spot
    /// the moderator chose or from where they last put it by hand. The controllers are read for it
    /// as for the main panel, so it can be picked up, placed and locked, and where it is let go is
    /// saved.</para>
    /// <para>It shares the drive loop with the main panel, because it is fed by the same reads and
    /// the same live link, and it goes on working when the main panel is switched off — which is
    /// the point of having two (two overlay modes design §1).</para>
    /// </remarks>
    private void StartNotifyOverlay()
    {
        _notifyRetries.Clear();

        if (MakeNotifyHost())
            NotifyHostUp();
    }

    /// <summary>
    /// Builds the notification panel. True when it is up; false when it threw, in which case it is
    /// put away for a later try (<see cref="NotifyFailed"/>).
    /// </summary>
    private bool MakeNotifyHost()
    {
        var settings = _state?.Settings.NotifyOverlay ?? NotifyOverlaySettings.Default;

        try
        {
            _notifyHost = NotificationHost.Create(placement: settings.ToPlacement());
            _notifyHost.Home = settings.SpotPlacement();
            _notifyHost.StacksAtBottom = settings.KeepsToBottom;
            _notifyHost.EditMode = _state?.Settings.OverlayEditMode is true;
            _notifyHost.PushStep = PushStep(_state?.Settings.OverlayPushSpeed);
            _notifyHost.PlacementChanged += NotifyPlacementChanged;
            _notifyHost.PopUpAnswered += UpdatePromptAnswered;
            StartHeadsetPaletteWatch();
            AttachNotifyOverlay();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            NotifyFailed(ex);
        }

        return _notifyHost is not null;
    }

    /// <summary>
    /// The notification panel threw on its way up: logged, put away, shown on the Pop-ups card as
    /// <c>Could not start</c>, and tried again in a minute while tries are left.
    /// </summary>
    private void NotifyFailed(Exception ex)
    {
        var again = _notifyRetries.Failed(ex, _clock.UtcNow);
        Log.Warning(ex, "The notification overlay could not start ({Reason}); the companion carries on without it", _notifyRetries.Reason);
        if (again)
            Log.Information("The notification overlay is tried again in a minute (try {Tries} of {Most})", _notifyRetries.Tries, PanelRetries.MostTries);
        else
            Log.Warning("The notification overlay is not tried again until it is switched off and on, or Modbot restarts");

        LogPopUpNumbers("detached");
        _notifyHost?.Dispose();
        _notifyHost = null;
        _notifyAttachedAt = null;
        StopHeadsetPaletteWatchIfUnused();

        if (again)
            StartPanelRetry();
    }

    /// <summary>What a notification panel that is up needs running behind it.</summary>
    private void NotifyHostUp()
    {
        if (_popUps is not null)
            _popUps.Dwell = PopUpDwell();

        StartDriver();
        WireOverlayLoops();
        _inputLoop.Start();
    }

    /// <summary>
    /// A controller moved the notification panel or pressed a switch on its bar: kept in the
    /// settings, and saved once it settles.
    /// </summary>
    /// <remarks>
    /// While it is being carried only the switches are taken, since a panel in a hand is on its way
    /// somewhere; where it is let go, back on the head, is what is kept. The host already has the
    /// placement, so it is not placed again from here, which would drop the panel out of the hand.
    /// </remarks>
    private void NotifyPlacementChanged(OverlayPlacement placement)
    {
        if (_state is null)
            return;

        var next = _state.Settings.NotifyOverlay.WithPlacement(placement);
        if (next == _state.Settings.NotifyOverlay)
            return;

        _state.Settings = _state.Settings with { NotifyOverlay = next };

        // A panel let go somewhere by hand stops keeping to the bottom; one sent back to a bottom spot starts again.
        if (_notifyHost is not null)
            _notifyHost.StacksAtBottom = next.KeepsToBottom;

        _notifyPlacementSave.Stop();
        _notifyPlacementSave.Start();
    }

    /// <summary>Takes the notification overlay down, leaving the main panel as it was.</summary>
    private void StopNotifyOverlay()
    {
        if (_overlayHost is null)
            StopInputLoop();

        // A move not yet written is written now, so switching the panel off does not lose it.
        if (_notifyPlacementSave.IsEnabled)
        {
            _notifyPlacementSave.Stop();
            if (_state is not null && !CompanionSettings.SaveNotifyOverlay(_settingsPath, _state.Settings.NotifyOverlay))
                Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);
        }

        LogPopUpNumbers("detached");
        _notifyHost?.Dispose();
        _notifyHost = null;
        StopHeadsetPaletteWatchIfUnused();

        _notifyAttachedAt = null;
        _notifyLastDrewAt = null;
        _notifyFramesSeen = 0;
        _notifyAttachTriedAt = DateTimeOffset.MinValue;
        _notifyRetries.Clear();

        // Only when nothing else is showing them. The notification overlay on a monitor reads the
        // same stack, and taking the headset's panel down must not wipe its cards.
        if (_desktopNotify is null)
            _popUps?.ClearAll();

        StopDriverIfNobodyWantsIt();

        Log.Information("The notification overlay was switched off");
    }

    /// <summary>
    /// Brings up the loop that reads from the paired servers, if it is not already up.
    /// </summary>
    /// <remarks>
    /// One loop serves both panels: it is the thing that polls a roster, waits on a server's live
    /// events and turns a flagged arrival into both a card on the main panel and a pop-up on the
    /// notification one. Either panel being on is reason enough for it to run.
    /// </remarks>
    private void StartDriver()
    {
        if (_overlay is not null)
            return;

        // One screen, every panel that shows it. Any of them may be absent, and the loop neither
        // knows nor cares.
        _overlay = new OverlayDriver(
            new OverlayScreens(() => _overlayHost, () => _desktopOverlay),
            new HttpOverlayReadClient(_http!, _clock, _clipSettingsFeed),
            _clock,
            listener: this,
            sockets: new ClientLiveSocketFactory(_clipSettingsFeed),
            popUps: _popUps,

            // Heads-ups go out only when Place or Clear is pressed on a panel.
            headsUps: new HttpHeadsUpClient(_http!),

            // Mark avatar goes out only when it is pressed on a person's card.
            avatars: new HttpProblemAvatarClient(_http!),

            // What the Standing tab shows: the last read for that server, or nothing yet.
            standing: id => StandingTestClip.WithFailure(_standing?.Latest(id), TestClipFailure()));

        // Save a clip on either panel. The loop only says that somebody asked; this half owns the
        // recorder, the folder and the limit on it, so this is where a clip is actually written.
        _overlay.SaveClipAsked += SaveClip;

        // The Talk buttons on either panel. The loop presses nothing; the controller is this half's.
        _overlay.TalkAsked += PressTalk;

        // Open in Modbot and Copy name on a person's card, on either panel. The browser and the
        // clipboard are this half's.
        _overlay.OpenPageAsked += OpenPersonPage;
        _overlay.CopyTextAsked += CopyText;
        _overlay.ChatTextAsked += PutInChat;

        foreach (var connection in _state?.Connections ?? [])
            _overlay.Add(connection.Pairing, connection.Pairing.OverlayLabel);

        _overlayLoop.Start();
    }

    /// <summary>Stops the loop once neither panel is up, and lets go of what it held.</summary>
    private void StopDriverIfNobodyWantsIt()
    {
        if (_overlayHost is not null
            || _notifyHost is not null
            || _desktopOverlay is not null
            || _desktopNotify is not null)
        {
            return;
        }

        _overlayLoop.Stop();
        _overlay?.Dispose();
        _overlay = null;

        // The Servers page's live column reads this; with no driver there is no live connection,
        // and an empty list reads as "Off" rather than leaving the last word on screen.
        if (_state is not null)
            _state.LiveWords = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// The timers outlive any one host -- a switch can put a new one in their place -- so they are
    /// wired once and each turn reads whatever host is there now.
    /// </summary>
    private void WireOverlayLoops()
    {
        if (_overlayLoopsWired)
            return;

        _overlayLoopsWired = true;

        _overlayLoop.Tick += async (_, _) => await CrashGuard.RunAsync("drawing the overlay", OverlayTickAsync);
        _placementSave.Tick += (_, _) =>
        {
            _placementSave.Stop();
            if (_state is null)
                return;

            if (!CompanionSettings.SaveOverlay(_settingsPath, _state.Settings.Overlay))
                Log.Warning("The panel's placement could not be saved to {Path}", _settingsPath);
        };
        _buttonSpotSave.Tick += (_, _) =>
        {
            _buttonSpotSave.Stop();
            if (_state is null)
                return;

            if (!CompanionSettings.SaveOverlayButtonSpots(_settingsPath, _state.Settings.OverlayButtonSpots))
                Log.Warning("The show and hide button's spot could not be saved to {Path}", _settingsPath);
        };
        _chatSpotSave.Tick += (_, _) =>
        {
            _chatSpotSave.Stop();
            SaveOverlayChatSpots();
        };
        _desktopChatSpotSave.Tick += (_, _) =>
        {
            _desktopChatSpotSave.Stop();
            SaveDesktopChatSpot();
        };
        _notifyPlacementSave.Tick += (_, _) =>
        {
            _notifyPlacementSave.Stop();
            if (_state is null)
                return;

            // The tab's sliders follow a panel carried by hand once it is let go, not thirty times
            // a second while it moves: each redraw is the whole page, beside a game.
            ShowOnDashboard();

            if (!CompanionSettings.SaveNotifyOverlay(_settingsPath, _state.Settings.NotifyOverlay))
                Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);
        };

        // The notification panel first, then the button: both are drawn over the main one, so a
        // hand either is using is left out of the main panel's turn and one press does not land on
        // both. The pop-ups are over the button too, and the chat panel is between the two.
        _inputLoop.Tick += (_, _) => CrashGuard.Run(
            "reading the controllers",
            () =>
            {
                var now = System.Diagnostics.Stopwatch.GetElapsedTime(_inputClock);
                _notifyHost?.PollInput(now);
                var chatBusy = PollChatInput(now);
                _buttonHost?.PollInput(now, chatBusy ?? _notifyHost?.Busy, StickInUse);

                // Typing is heard here too: the overlay's own loop can be waiting on the server.
                _overlayHost?.HearTyping();
                _overlayHost?.PollInput(now, _buttonHost?.Busy ?? chatBusy ?? _notifyHost?.Busy);

                // Faster while a list is moving, slow again once it stops.
                var scrolling = _overlayHost?.Scrolling is true;
                _timerResolution.Set(scrolling);
                var every = scrolling ? InputFast : InputSlow;
                if (_inputLoop.Interval != every)
                    _inputLoop.Interval = every;
            });
    }

    /// <summary>
    /// The Headset card's <strong>Push speed</strong> slider: how fast the thumbstick pushes and
    /// pulls a carried panel. Saved, then acted on at once.
    /// </summary>
    private void SetOverlayPushSpeed(int speed)
    {
        speed = CompanionSettings.ClampPushSpeed(speed);
        if (_state is null || _state.Settings.OverlayPushSpeed == speed)
            return;

        _state.Settings = _state.Settings with { OverlayPushSpeed = speed };

        if (!CompanionSettings.SaveNumber(_settingsPath, CompanionSettings.OverlayPushSpeedField, speed))
            Log.Warning("Could not save the push speed to {Path}", _settingsPath);

        if (_overlayHost is not null)
            _overlayHost.PushStep = PushStep(speed);

        if (_notifyHost is not null)
            _notifyHost.PushStep = PushStep(speed);

        if (_buttonHost is not null)
            _buttonHost.PushStep = PushStep(speed);

        SetChatPushStep(PushStep(speed));

        Render();
    }

    /// <summary>
    /// The <strong>Grip sensitivity</strong> slider, on the Headset card and on the dashboard tab:
    /// how lightly a squeeze takes hold of a panel. Saved, then acted on at once.
    /// </summary>
    private void SetOverlayGripSensitivity(int level)
    {
        level = CompanionSettings.ClampGripSensitivity(level);
        if (_state is null || _state.Settings.OverlayGripSensitivity == level)
            return;

        _state.Settings = _state.Settings with { OverlayGripSensitivity = level };

        if (!CompanionSettings.SaveNumber(_settingsPath, CompanionSettings.OverlayGripSensitivityField, level))
            Log.Warning("Could not save the grip sensitivity to {Path}", _settingsPath);

        OpenVrSession.Shared.GripTake = CompanionSettings.GripTake(level);

        Render();
    }

    /// <summary>The Push speed slider's 1 to 10 as metres per poll; see <see cref="CompanionSettings.PushStep"/>.</summary>
    private static float PushStep(int? speed)
        => CompanionSettings.PushStep(speed ?? CompanionSettings.DefaultPushSpeed);

    /// <summary>
    /// The Shared card's <strong>Colours</strong> choice: VRChat's colours or Modbot's own on the
    /// overlay, in the headset and on the desktop. Saved, then acted on at once.
    /// </summary>
    private void SetVRChatColours(bool on)
    {
        if (_state is null || _state.Settings.VRChatColours == on)
            return;

        _state.Settings = _state.Settings with { VRChatColours = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.VRChatColoursField, on))
            Log.Warning("Could not save the colours choice to {Path}", _settingsPath);

        UseHeadsetLook();

        // The window over VRChat looks at the palette for itself; its chat windows follow it.
        if (_desktopOverlay is not null)
            _desktopOverlay.VRChatColours = on;

        Render();
    }

    /// <summary>
    /// The Headset card's <strong>Button place</strong> choice: the corner of the view or the left
    /// wrist. Saved, then acted on at once.
    /// </summary>
    private void SetOverlayButtonPlace(ButtonPlace place)
    {
        if (_state is null || _state.Settings.OverlayButtonPlace == place)
            return;

        _state.Settings = _state.Settings with { OverlayButtonPlace = place };

        if (!CompanionSettings.SaveText(_settingsPath, CompanionSettings.OverlayButtonPlaceField, OverlayButton.Written(place)))
            Log.Warning("Could not save the button place to {Path}", _settingsPath);

        _buttonHost?.Place(place, _state.Settings.OverlayButtonSpots.For(place));
        Render();
    }

    /// <summary>
    /// The <strong>Show Modbot button</strong> switch, on the Shared card and on the dashboard tab.
    /// Saved, then acted on at once: off takes the button down, on brings it back at its saved spot.
    /// The button is kept running either way, only shown or not, because the stick shortcut is read
    /// through it and has to go on showing and hiding the panel.
    /// </summary>
    private void SetOverlayButtonOn(bool on)
    {
        if (_state is not null)
            SetSharedOverlay(_state.Settings.SharedOverlay with { ShowButton = on });
    }

    /// <summary>
    /// A value the headset and the desktop share changed: Modbot's button, how long a pop-up stays,
    /// the opacity or where pop-ups appear.
    /// </summary>
    private void SetSharedOverlay(SharedOverlaySettings shared)
    {
        ArgumentNullException.ThrowIfNull(shared);

        if (_state is null || _state.Settings.SharedOverlay == shared.Clamped())
            return;

        UseSharedOverlay(_state.Settings.WithSharedOverlay(shared));
    }

    /// <summary>
    /// <strong>Where pop-ups appear</strong>, from the Pop-ups card or the SteamVR dashboard
    /// tab: both surfaces' pop-ups go to the spot, also from a place a hand had put them.
    /// </summary>
    private void ChoosePopUpSpot(ScreenSpot spot)
    {
        if (_state is null)
            return;

        var current = _state.Settings;
        var next = current.WithPopUpSpot(spot);
        if (next.SharedOverlay == current.SharedOverlay
            && next.NotifyOverlay == current.NotifyOverlay
            && next.DesktopNotifyOverlay == current.DesktopNotifyOverlay)
        {
            return;
        }

        UseSharedOverlay(next);
    }

    /// <summary>
    /// Takes settings whose shared values changed, or whose pop-ups were taken off a hand-placed
    /// spot: saves what changed and has everything on both surfaces follow at once.
    /// </summary>
    private void UseSharedOverlay(CompanionSettings changed)
    {
        if (_state is null)
            return;

        var old = _state.Settings;
        _state.Settings = changed;
        var shared = changed.SharedOverlay;

        if (shared != old.SharedOverlay && !CompanionSettings.SaveSharedOverlay(_settingsPath, shared))
            Log.Warning("Could not save what the headset and the desktop share to {Path}", _settingsPath);

        if ((changed.NotifyOverlay.Placed != old.NotifyOverlay.Placed
                || changed.NotifyOverlay.ResizeAcross != old.NotifyOverlay.ResizeAcross
                || changed.NotifyOverlay.ResizeDown != old.NotifyOverlay.ResizeDown)
            && !CompanionSettings.SaveNotifyOverlay(_settingsPath, changed.NotifyOverlay))
        {
            Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);
        }

        if (changed.DesktopNotifyOverlay.Placed != old.DesktopNotifyOverlay.Placed
            && !CompanionSettings.SaveDesktopNotifyOverlay(_settingsPath, changed.DesktopNotifyOverlay))
        {
            Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);
        }

        if (_popUps is not null)
            _popUps.Dwell = shared.Dwell;

        if (_notifyHost is not null)
        {
            _notifyHost.Home = changed.NotifyOverlay.SpotPlacement();
            _notifyHost.StacksAtBottom = changed.NotifyOverlay.KeepsToBottom;

            // Placing the panel also lets go of it, so only when the spot, the opacity or the place
            // a hand left it changed: switching Modbot's button off must not drop a held panel.
            var next = changed.NotifyOverlay.ToPlacement();
            if (next != old.NotifyOverlay.ToPlacement() || changed.NotifyOverlay.Placed != old.NotifyOverlay.Placed)
                _notifyHost.Place(next);
        }

        if (shared.Opacity != old.SharedOverlay.Opacity)
        {
            // The main panel raises PlacementChanged, which is what keeps it; a chat's does not,
            // and the settings already hold its new opacity.
            _overlayHost?.Place(shared.Feed(_overlayHost.Placement));

            foreach (var panels in _chatPanelList)
            {
                if (panels.Host is { } chat)
                    chat.Place(shared.Feed(chat.Placement));
            }
        }

        _desktopOverlay?.Apply(changed.DesktopOverlay);
        ApplyToChatWindows(changed.DesktopOverlay);
        if (_desktopNotify is not null)
        {
            _desktopNotify.GroundOpacity = shared.Opacity;
            _desktopNotify.Apply(changed.DesktopNotifyOverlay);
        }

        _escapeBubbleHost?.SetButtonShown(shared.ShowButton);

        if (shared.ShowButton != old.SharedOverlay.ShowButton)
        {
            if (_buttonHost is not null)
            {
                _buttonHost.Shown = shared.ShowButton;
            }
            else if (shared.ShowButton && _overlayHost is not null)
            {
                // The button had been put away after a failure to start: tried again from here.
                MakeButtonHost();
                UseHeadsetLook();
            }

            ShowButton();
        }

        ShowOnDashboard();
        Render();
    }

    /// <summary>
    /// A controller moved the show and hide button or pressed a switch on its bar: kept as the spot
    /// of the place it is in, and saved once it settles. The host already has the placement, so it
    /// is not placed again from here, which would drop the button out of the hand.
    /// </summary>
    private void ButtonPlacementChanged(OverlayPlacement placement)
    {
        if (_state is null)
            return;

        var next = _state.Settings.OverlayButtonSpots.With(_state.Settings.OverlayButtonPlace, placement);
        if (next == _state.Settings.OverlayButtonSpots)
            return;

        _state.Settings = _state.Settings with { OverlayButtonSpots = next };
        _buttonSpotSave.Stop();
        _buttonSpotSave.Start();
    }

    /// <summary>
    /// A controller moved or resized pop-up chat <paramref name="number"/> or pressed a switch on its bar:
    /// kept under that number, and saved once it settles. The host already has the placement, so it is
    /// not placed again from here.
    /// </summary>
    private void ChatPlacementChanged(int number, OverlayPlacement placement)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings.WithOverlayChatSpot(number, placement);
        _chatSpotSave.Stop();
        _chatSpotSave.Start();
    }

    /// <summary>Pop-up chat <paramref name="number"/>'s window on a monitor was moved or resized: kept under that number, and saved once it settles.</summary>
    private void DesktopChatSpotChanged(int number, DesktopChatSpot spot)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings.WithDesktopChatSpot(number, spot);
        _desktopChatSpotSave.Stop();
        _desktopChatSpotSave.Start();
    }

    /// <summary>Pop-up chat <paramref name="number"/>'s window has this lock and hand: kept under that number, and saved at once.</summary>
    private void DesktopChatSwitchesChanged(int number, ChatSwitches switches)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings.WithDesktopChatSwitches(number, switches);

        if (!CompanionSettings.SaveDesktopChatSwitches(_settingsPath, _state.Settings.DesktopChatSwitches))
            Log.Warning("The chat window's lock and hand could not be saved to {Path}", _settingsPath);
    }

    /// <summary>Pop-up chat <paramref name="number"/>'s window was put back to its first spot and size: the saved spot goes, at once.</summary>
    private void DesktopChatSpotCleared(int number)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings.WithoutDesktopChatSpot(number);

        // A save still waiting goes now, with the other chats' spots in it.
        _desktopChatSpotSave.Stop();
        SaveDesktopChatSpot();

        // That one writes only the spots there are, so taking this one out is written here.
        var forgotten = number == 1
            ? CompanionSettings.ForgetDesktopChatSpot(_settingsPath)
            : CompanionSettings.SaveDesktopChatSpots(_settingsPath, _state.Settings.DesktopChatSpots);

        if (!forgotten)
            Log.Warning("The chat window's old spot could not be taken out of {Path}", _settingsPath);
    }

    /// <summary>Writes every pop-up chat's headset spot: the first one's own field, and the later ones' object when there is one.</summary>
    private void SaveOverlayChatSpots()
    {
        if (_state is null)
            return;

        var settings = _state.Settings;

        if (settings.OverlayChatSpot is { } spot && !CompanionSettings.SaveOverlayChatSpot(_settingsPath, spot))
            Log.Warning("The chat panel's spot could not be saved to {Path}", _settingsPath);

        if (settings.OverlayChatSpots.Count > 0 && !CompanionSettings.SaveOverlayChatSpots(_settingsPath, settings.OverlayChatSpots))
            Log.Warning("The later chat panels' spots could not be saved to {Path}", _settingsPath);
    }

    /// <summary>Writes every pop-up chat window's spot: the first one's own field, and the later ones' object when there is one.</summary>
    private void SaveDesktopChatSpot()
    {
        if (_state is null)
            return;

        var settings = _state.Settings;

        if (settings.DesktopChatSpot is { } spot && !CompanionSettings.SaveDesktopChatSpot(_settingsPath, spot))
            Log.Warning("The chat window's spot could not be saved to {Path}", _settingsPath);

        if (settings.DesktopChatSpots.Count > 0 && !CompanionSettings.SaveDesktopChatSpots(_settingsPath, settings.DesktopChatSpots))
            Log.Warning("The later chat windows' spots could not be saved to {Path}", _settingsPath);
    }

    /// <summary>
    /// What the show and hide button does when it is clicked: hides the headset panel while it is
    /// up and shows it while it is hidden. Only the panel; the button and the connection to the VR
    /// runtime stay.
    /// </summary>
    private void TogglePanel()
    {
        if (_overlayHost is null)
            return;

        if (_overlayHost.Hidden)
            _overlayHost.Show();
        else
            _overlayHost.Hide();

        ShowButton();
        Render();
    }

    /// <summary>Hands the button what it should say: Hide while the panel is up, Show while it is down.</summary>
    private void ShowButton()
    {
        ShowDesktopDictate();
        ShowHeadsetDictate();
        ShowFindMic();
        ShowMainFeedback();

        if (_buttonHost is null || _overlayHost is null)
            return;

        var screen = new ButtonScreen(!_overlayHost.Hidden, ButtonShortcutNow().Text);

        // The Dictate row is there only while AI Chat is on and allowed; without it the card is as it was.
        _buttonHost.Update(WithSessionShown(WithDictateIfOffered(screen, DictateAvailable, () => Dictation)));
    }

    /// <summary>
    /// What the Dictate button on the desktop overlay's strip and Dictate's desktop bubble say: the
    /// same card as the headset's button, and off while AI Chat is off or the overlay is not running. Asked before the headset
    /// button is looked for, since a moderator on a monitor may have no headset button at all.
    /// </summary>
    private void ShowDesktopDictate()
    {
        if (_desktopOverlay is not { } overlay)
            return;

        var card = WithSessionShown(WithDictateIfOffered(ButtonScreen.Shown, DictateAvailable, () => Dictation));
        overlay.SetDictate(card);
        _escapeBubbleHost?.SetDictate(card.Dictate is DictateState.Off ? null : card);
    }

    /// <summary>
    /// What the Dictate button at the top of the headset's main panel says: the same card as the button
    /// panel's Dictate row and the desktop strip's button, so the three always agree.
    /// </summary>
    private void ShowHeadsetDictate()
    {
        if (_overlayHost is not { } panel)
            return;

        panel.SetDictate(WithSessionShown(WithDictateIfOffered(ButtonScreen.Shown, DictateAvailable, () => Dictation)));
    }

    /// <summary>The button's stick shortcut as the settings have it.</summary>
    private ButtonShortcut ButtonShortcutNow() => _state?.Settings.OverlayButtonShortcut ?? ButtonShortcut.Default;

    /// <summary>
    /// Whether a hand's thumbstick is steering one of the other panels, which keeps it out of the
    /// button's shortcut: any hand while a panel is being carried (either stick pushes and pulls it),
    /// a hand pointing at a panel, and the right hand while a ray is on the main panel's list (the
    /// right stick scrolls it; the left stick never does), except when the panel is worn on the right
    /// hand, which scrolling leaves out. The pop-up scrolls nothing, so pointing at it takes only
    /// the pointing hand's stick.
    /// </summary>
    private bool StickInUse(Hand hand)
        => _overlayHost?.Holding is not null
            || _notifyHost?.Holding is not null
            || ChatHolding()
            || _overlayHost?.Busy == hand
            || _notifyHost?.Busy == hand
            || ChatBusyWith(hand)
            || (hand == Hand.Right
                && _overlayHost is { OnList: true, Placement: var placement }
                && placement.Anchor != OverlayAnchor.RightHand);

    /// <summary>
    /// The Headset card's <strong>Shortcut</strong> and <strong>Hold time</strong> choices: which
    /// stick, which way, and how many seconds. Saved, then acted on at once. Only what changed is
    /// written to the settings file.
    /// </summary>
    private void SetOverlayButtonShortcut(ButtonShortcut shortcut)
    {
        shortcut = shortcut with { Seconds = ButtonShortcut.ClampSeconds(shortcut.Seconds) };
        var was = ButtonShortcutNow();

        if (_state is null || was == shortcut)
            return;

        _state.Settings = _state.Settings with { OverlayButtonShortcut = shortcut };

        var saved = true;

        if (was.Stick != shortcut.Stick)
            saved &= CompanionSettings.SaveText(_settingsPath, CompanionSettings.OverlayButtonStickField, ButtonShortcut.Written(shortcut.Stick));

        if (was.Direction != shortcut.Direction)
            saved &= CompanionSettings.SaveText(_settingsPath, CompanionSettings.OverlayButtonDirectionField, ButtonShortcut.Written(shortcut.Direction));

        if (was.Seconds != shortcut.Seconds)
            saved &= CompanionSettings.SaveNumber(_settingsPath, CompanionSettings.OverlayButtonHoldField, shortcut.Seconds);

        if (!saved)
            Log.Warning("Could not save the button's shortcut to {Path}", _settingsPath);

        if (_buttonHost is not null)
            _buttonHost.Shortcut = shortcut;

        ShowButton();
        Render();
    }

    /// <summary>Takes the show and hide button down; it goes with the panel it belongs to.</summary>
    private void DisposeButton()
    {
        // A move not yet written is written now, so switching the panel off does not lose it.
        if (_buttonSpotSave.IsEnabled)
        {
            _buttonSpotSave.Stop();
            if (_state is not null && !CompanionSettings.SaveOverlayButtonSpots(_settingsPath, _state.Settings.OverlayButtonSpots))
                Log.Warning("The show and hide button's spot could not be saved to {Path}", _settingsPath);
        }

        _buttonHost?.Dispose();
        _buttonHost = null;
        _buttonAttachTriedAt = DateTimeOffset.MinValue;
    }

    /// <summary>
    /// Attaches the show and hide button once the headset panel is up, and again after a VR runtime
    /// that closed is back. Its own attach, because it is an overlay of its own; a failure puts only
    /// the button away.
    /// </summary>
    private void AttachButton()
    {
        if (_buttonHost is null)
            return;

        _buttonAttachTriedAt = _clock.UtcNow;

        try
        {
            _buttonHost.Start();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            Log.Warning(ex, "The show and hide button could not start ({Reason}); the panel carries on without it", PanelRetries.ShortReason(ex));
            DisposeButton();
        }
    }

    /// <summary>Takes the pop-up chats' headset panels down; a chat with a window on a monitor goes on.</summary>
    private void DisposeChat()
    {
        // A move not yet written is written now, so switching the panel off does not lose it.
        if (_chatSpotSave.IsEnabled)
        {
            _chatSpotSave.Stop();
            SaveOverlayChatSpots();
        }

        CloseChatHeadsetPanels();
    }

    /// <summary>
    /// Starts the two-second look at VRChat's palette for the headset panel, with one look on the
    /// spot so the panel never first draws in the wrong colours.
    /// </summary>
    private void StartHeadsetPaletteWatch()
    {
        if (!_headsetPaletteWired)
        {
            _headsetPaletteWired = true;
            _headsetPaletteWatch.Tick += (_, _) => CrashGuard.Run("looking at VRChat's palette for the headset panel", () => _ = WatchHeadsetPaletteAsync());
        }

        // Another panel coming up while the watch is going is given the look it has found, on the spot.
        if (_headsetPaletteWatch.IsEnabled)
        {
            UseHeadsetLook();
            return;
        }

        // The first one up starts from Modbot's colours, whatever the last was drawn in.
        _headsetShown = null;
        _headsetLook = OverlayLook.Headset;

        try
        {
            UseHeadsetPalette(ReadHeadsetPalette(_engine?.ModeratorId));
        }
        catch (Exception ex)
        {
            NoteFailedHeadsetLook(ex.GetType().Name);
        }

        _headsetPaletteWatch.Start();
    }

    /// <summary>Stops the look at the palette once no headset panel and no pop-up on a monitor is left to draw.</summary>
    private void StopHeadsetPaletteWatchIfUnused()
    {
        if (_overlayHost is null && _notifyHost is null && _desktopNotify is null)
            _headsetPaletteWatch.Stop();
    }

    private async Task WatchHeadsetPaletteAsync()
    {
        if (_headsetLooking || (_overlayHost is null && _notifyHost is null && _desktopNotify is null))
            return;

        _headsetLooking = true;

        try
        {
            var user = _engine?.ModeratorId;
            var read = await Task.Run(() => ReadHeadsetPalette(user));
            UseHeadsetPalette(read);
        }
        catch (Exception ex)
        {
            NoteFailedHeadsetLook(ex.GetType().Name);
        }
        finally
        {
            _headsetLooking = false;
        }
    }

    private static PaletteRead ReadHeadsetPalette(string? user)
        => OperatingSystem.IsWindows() ? VRChatPaletteRegistry.Read(user) : new PaletteRead(null);

    /// <summary>A failed read leaves the look as it is.</summary>
    private void UseHeadsetPalette(PaletteRead read)
    {
        if (read.Problem is { } problem)
        {
            NoteFailedHeadsetLook(problem);
            return;
        }

        _headsetPaletteFailing = false;
        _headsetColours = OverlayColours.From(read.Palette);
        UseHeadsetLook();
    }

    private void NoteFailedHeadsetLook(string reason)
    {
        if (!_headsetPaletteFailing)
            Log.Warning("The headset panel could not read VRChat's selected colour palette ({Reason}); it keeps the look it has", reason);

        _headsetPaletteFailing = true;
    }

    /// <summary>
    /// Gives every headset panel and the pop-ups on a monitor VRChat's colours when the Colours choice
    /// is VRChat and the palette could be read, and Modbot's colours otherwise. Draws only what
    /// changed.
    /// </summary>
    private void UseHeadsetLook()
    {
        var colours = _state?.Settings.VRChatColours is true ? _headsetColours : null;
        if (colours != _headsetShown)
        {
            _headsetShown = colours;
            _headsetLook = colours is null ? OverlayLook.Headset : OverlayLook.FromColours(colours);
        }

        if (_overlayHost is not null)
            _overlayHost.Look = _headsetLook;

        if (_notifyHost is not null)
            _notifyHost.Look = _headsetLook;

        if (_buttonHost is not null)
            _buttonHost.Look = _headsetLook;

        SetChatLook(_headsetLook);

        if (_desktopNotify is not null)
            _desktopNotify.Look = _headsetLook;
    }

    /// <summary>
    /// The Shared card's <strong>Edit mode</strong> switch: whether the lock and the hand show
    /// under the headset panels, on the desktop overlay window, on the desktop pop-ups and on the
    /// desktop bubble. Saved, then acted on at once.
    /// </summary>
    private void SetOverlayEditMode(bool on)
    {
        if (_state is null || _state.Settings.OverlayEditMode == on)
            return;

        _state.Settings = _state.Settings with { OverlayEditMode = on };

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.OverlayEditModeField, on))
            Log.Warning("Could not save the edit mode switch to {Path}", _settingsPath);

        if (_overlayHost is not null)
            _overlayHost.EditMode = on;

        if (_notifyHost is not null)
            _notifyHost.EditMode = on;

        if (_buttonHost is not null)
            _buttonHost.EditMode = on;

        SetChatEditMode(on);

        if (_desktopOverlay is not null)
            _desktopOverlay.EditMode = on;

        _escapeBubbleHost?.SetEditMode(on);

        if (_desktopNotify is not null)
            _desktopNotify.EditMode = on;

        ShowOnDashboard();
        Render();
    }

    /// <summary>
    /// The Headset card's <strong>On</strong> switch: saved, then acted on at once rather
    /// than at the next restart.
    /// </summary>
    private void SetOverlayOn(bool on)
    {
        if (_state is null || _state.Settings.OverlayOn == on)
            return;

        _state.Settings = _state.Settings with { OverlayOn = on };
        ShowOnDashboard();

        if (!CompanionSettings.SaveSwitch(_settingsPath, CompanionSettings.OverlayOnField, on))
            Log.Warning("Could not save the overlay switch to {Path}", _settingsPath);

        _overlaySwitch?.Set(on);
        Render();
    }

    /// <summary>
    /// The Overlay page's Desktop card: saved, then acted on at once.
    /// </summary>
    /// <remarks>
    /// Turning it on or off is its own switch, which builds or takes down the window and the
    /// keyboard shortcut and leaves the two headset panels alone. A change to the shortcut or the
    /// opacity alone does neither: the shortcut is asked for again, and the window is told its new
    /// opacity.
    /// </remarks>
    private void SetDesktopOverlay(DesktopOverlaySettings desktopOverlay)
    {
        if (_state is null)
            return;

        // The button and the opacity are the headset's too, so they are changed for both first.
        SetSharedOverlay(_state.Settings.SharedOverlay.ChangedBy(_state.Settings.DesktopOverlay, desktopOverlay));
        desktopOverlay = _state.Settings.SharedOverlay.Feed(desktopOverlay);

        if (_state.Settings.DesktopOverlay == desktopOverlay)
            return;

        var before = _state.Settings.DesktopOverlay;
        _state.Settings = _state.Settings with { DesktopOverlay = desktopOverlay };

        if (!CompanionSettings.SaveDesktopOverlay(_settingsPath, desktopOverlay))
            Log.Warning("Could not save the desktop overlay settings to {Path}", _settingsPath);

        if (before.On != desktopOverlay.On)
        {
            _desktopSwitch?.Set(desktopOverlay.On);
        }
        else if (_desktopOverlay is not null)
        {
            _desktopOverlay.Apply(desktopOverlay);
            ApplyToChatWindows(desktopOverlay);
            ApplyDictateShortcut();

            if (before.ShortcutOrDefault != desktopOverlay.ShortcutOrDefault)
            {
                _desktopOverlayShortcut?.Ask(desktopOverlay.ShortcutOrDefault);
                _escapeBubbleHost?.SetShortcut(desktopOverlay.ShortcutOrDefault);
            }

            _escapeBubbleHost?.SetButtonShown(desktopOverlay.ShowButton);
        }

        Render();
    }

    /// <summary>
    /// Makes the Dictate key match the settings: claimed while the desktop overlay is on and no key
    /// is being recorded, given back otherwise.
    /// </summary>
    private void ApplyDictateShortcut()
    {
        var wanted = _desktopOverlay is not null && !_dictateRecording
            ? _state?.Settings.DesktopOverlay.DictateShortcutOrNone
            : null;

        if (wanted is null)
        {
            _dictateShortcut?.Dispose();
            _dictateShortcut = null;
            return;
        }

        _dictateShortcut ??= new DesktopOverlayShortcut(ToggleDictateFromDesktop, what: "starting Dictate");

        if (_dictateShortcut.Registered != wanted)
            _dictateShortcut.Ask(wanted);
    }

    /// <summary>A Dictate key started or stopped being recorded on the Settings card.</summary>
    private void SetDictateRecording(bool recording)
    {
        if (_dictateRecording == recording)
            return;

        _dictateRecording = recording;
        ApplyDictateShortcut();

        // The claim again may find the key taken in the meantime.
        if (!recording)
            Render();
    }

    /// <summary>
    /// Builds the window that sits over VRChat, and asks Windows for the shortcut that brings it
    /// up. Neither failing stops anything else: a shortcut another program already holds is shown
    /// on the settings screen and the window can still be opened from there.
    /// </summary>
    private void StartDesktopOverlay()
    {
        var settings = _state!.Settings.DesktopOverlay;

        try
        {
            _desktopOverlay = new DesktopOverlayWindow
            {
                PlaceNear = Window,

                // The group's picture out of the companion's own cache — the same one the window's
                // server cards draw from. The overlay fetches nothing.
                GroupIcon = url => Window.Pictures?.For(url),
                EditMode = _state.Settings.OverlayEditMode,

                // Whose colour palette to look for in VRChat's settings: the moderator's own id,
                // as VRChat's log gave it. Without one the window is in Modbot's colours.
                LocalUserId = () => _engine?.ModeratorId,

                // After the id, which turning this on looks for the palette under.
                VRChatColours = _state.Settings.VRChatColours,
            };

            _desktopOverlay.Apply(settings);
            _desktopOverlay.PanelTapped += target => _overlay?.Tap(target);

            // The bar's lock and hand under the panel: saved and applied like any other change to the window.
            _desktopOverlay.SwitchPressed += SetDesktopOverlay;
            _desktopOverlay.NameTyped += (list, name) => _overlay?.SetName(list, name);
            _desktopOverlay.HeadsUpTyped += words => _overlay?.SetHeadsUpText(words);
            _desktopOverlay.FindTyped += words => _overlay?.SetFind(words);
            _desktopOverlay.FindSpeakPressed += ToggleFindSpeech;

            _desktopOverlayShortcut = new DesktopOverlayShortcut(ToggleDesktopOverlay);
            _desktopOverlayShortcut.Ask(settings.ShortcutOrDefault);
            _desktopOverlay.DictatePressed += ToggleDictateFromDesktop;
            ApplyDictateShortcut();

            // Modbot's bubble in VRChat's HUD row, for as long as the overlay is on. A click on it
            // is the shortcut's own action, not a second copy of it.
            _escapeBubbleHost = new EscapeBubbleHost(() => _desktopOverlay?.IsVisible is true, ToggleDesktopOverlay);
            _escapeBubbleHost.Appeared += () => _escapeBubble?.Close();
            _escapeBubbleHost.DictateClicked += ToggleDictateFromDesktop;
            _escapeBubbleHost.SettingsChanged += SaveDesktopBubble;
            _escapeBubbleHost.SetSettings(_state.Settings.DesktopBubble);
            _escapeBubbleHost.SetEditMode(_state.Settings.OverlayEditMode);
            _escapeBubbleHost.Start(settings.ShortcutOrDefault, settings.ShowButton);
            ShowDesktopDictate();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            // The window over VRChat is a panel like the headset ones: it can wait, and the
            // companion does not stop for it.
            Log.Warning(ex, "The desktop overlay could not start ({Reason}); the companion carries on without it", PanelRetries.ShortReason(ex));
            _desktopOverlayShortcut?.Dispose();
            _desktopOverlayShortcut = null;
            _dictateShortcut?.Dispose();
            _dictateShortcut = null;
            _escapeBubbleHost?.Stop();
            _escapeBubbleHost = null;
            _desktopOverlay?.Close();
            _desktopOverlay = null;
            return;
        }

        // The loop that fills the panel and answers its taps. It used to be started only by the
        // two headset panels, so a moderator who plays on a monitor and has both of those off got
        // a window with nothing in it whose every tap — the Events tab included — landed on a
        // loop that was not there.
        StartDriver();
        WireOverlayLoops();
    }

    /// <summary>Closes the window and gives the shortcut back to whoever wants it next.</summary>
    private void StopDesktopOverlay()
    {
        _desktopOverlayShortcut?.Dispose();
        _desktopOverlayShortcut = null;
        _dictateShortcut?.Dispose();
        _dictateShortcut = null;

        _escapeBubbleHost?.Stop();
        _escapeBubbleHost = null;

        // A move not yet written is written now, so switching the overlay off does not lose it.
        if (_desktopChatSpotSave.IsEnabled)
        {
            _desktopChatSpotSave.Stop();
            SaveDesktopChatSpot();
        }

        // The chats' windows go with it. A chat with no other panel ends: one that had only a window,
        // or one whose only other panel is a headset panel with no headset attached.
        CloseChatWindows();

        if (_desktopOverlay is not null)
        {
            _desktopOverlay.Dismiss();
            _desktopOverlay.Close();
            _desktopOverlay = null;
        }

        StopDriverIfNobodyWantsIt();
    }

    /// <summary>
    /// Brings up the notification overlay on a monitor: its own window, in the corner the
    /// moderator chose, shown when there is something to say.
    /// </summary>
    /// <remarks>
    /// It shares the drive loop with the other panels, because a flagged person arriving is the
    /// thing it exists to say and the live link is where that is heard. It goes on working when
    /// every other panel is off, which is the point of it having its own switch.
    /// </remarks>
    private void StartDesktopNotifyOverlay()
    {
        var settings = _state!.Settings.DesktopNotifyOverlay;

        try
        {
            _desktopNotify = new DesktopNotifyWindow
            {
                PlaceNear = Window,
                EditMode = _state.Settings.OverlayEditMode,
                GroundOpacity = _state.Settings.SharedOverlay.Opacity,
            };
            _desktopNotify.PopUpAnswered += UpdatePromptAnswered;
            _desktopNotify.SettingsChanged += SetDesktopNotifyOverlay;
            _desktopNotify.Apply(settings);
            StartHeadsetPaletteWatch();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            Log.Warning(ex, "The notification overlay on the monitor could not start ({Reason}); the companion carries on without it", PanelRetries.ShortReason(ex));
            _desktopNotify?.Close();
            _desktopNotify = null;
            StopHeadsetPaletteWatchIfUnused();
            return;
        }

        if (_popUps is not null)
            _popUps.Dwell = PopUpDwell();

        StartDriver();
        WireOverlayLoops();
    }

    /// <summary>Takes it down, leaving every other panel as it was.</summary>
    private void StopDesktopNotifyOverlay()
    {
        if (_desktopNotify is not null)
        {
            _desktopNotify.Clear();
            _desktopNotify.Close();
            _desktopNotify = null;
            StopHeadsetPaletteWatchIfUnused();
        }

        // The same rule as the headset's notification overlay, which is the twin of this one: the
        // cards go only when nothing is left to show them. Turning both off in one order used to
        // leave the stack full with no surface drawing it, because only one of the two ever
        // emptied it.
        if (_notifyHost is null)
            _popUps?.ClearAll();

        StopDriverIfNobodyWantsIt();
    }

    /// <summary>
    /// The Pop-ups card's Desktop switch: saved, then acted on at once.
    /// </summary>
    /// <remarks>
    /// The corner follows even while it is switched off — the settings are the truth, and the
    /// window is put where they say when it next has something to show.
    /// </remarks>
    private void SetDesktopNotifyOverlay(DesktopNotifySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (_state is null)
            return;

        var clamped = settings.Clamped();

        // How long a pop-up stays and where it appears are the headset's too, so they are changed for both first.
        SetSharedOverlay(_state.Settings.SharedOverlay.ChangedBy(_state.Settings.DesktopNotifyOverlay, clamped));
        clamped = _state.Settings.SharedOverlay.Feed(clamped);

        if (_state.Settings.DesktopNotifyOverlay == clamped)
            return;

        var wasOn = _state.Settings.DesktopNotifyOverlay.On;
        _state.Settings = _state.Settings with { DesktopNotifyOverlay = clamped };

        if (!CompanionSettings.SaveDesktopNotifyOverlay(_settingsPath, clamped))
            Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);

        if (_popUps is not null)
            _popUps.Dwell = PopUpDwell();

        _desktopNotify?.Apply(clamped);

        if (wasOn != clamped.On)
            _desktopNotifySwitch?.Set(clamped.On);

        Render();
    }

    /// <summary>How long a pop-up stays, in the headset and on a monitor alike.</summary>
    private TimeSpan PopUpDwell()
        => (_state?.Settings.SharedOverlay ?? SharedOverlaySettings.Default).Dwell;

    /// <summary>
    /// The shortcut, pressed: the overlay comes up over the game, or goes away again.
    /// </summary>
    /// <remarks>
    /// When VRChat's window is there it is placed beside VRChat's own menu, from where that window
    /// is and how big it is (<c>VRChatWindow.cs</c>, the one question the client asks about
    /// another program's window). Otherwise it is shown beside the client's own window so it lands
    /// on the screen that window is on, which is the closest thing to "the monitor the moderator
    /// is using" that can be known without it.
    /// </remarks>
    private void ToggleDesktopOverlay()
    {
        if (_desktopOverlay is null)
            return;

        _desktopOverlay.Press();
        Render();
    }

    /// <summary>
    /// The settings card's <strong>Open</strong> button. It is how the overlay is reached when the
    /// shortcut belongs to another program, which is why it is there.
    /// </summary>
    private void ShowDesktopOverlay()
    {
        if (_desktopOverlay is null)
            return;

        _desktopOverlay.Summon();
        Render();
    }

    /// <summary>
    /// The Pop-ups card's headset settings changed: saved as the whole <c>notifyOverlay</c> object, then
    /// acted on at once rather than at the next restart.
    /// </summary>
    /// <remarks>
    /// The placement follows even while the overlay is switched off — the settings are the truth,
    /// and the panel is put where they say when it next comes up. That is what lets a moderator
    /// arrange the pop-ups before turning them on.
    /// </remarks>
    private void SetNotifyOverlay(NotifyOverlaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (_state is null)
            return;

        var clamped = settings.Clamped();

        // The opacity, the time a pop-up stays and its spot are the desktop's too, so they are changed for both first.
        SetSharedOverlay(_state.Settings.SharedOverlay.ChangedBy(_state.Settings.NotifyOverlay, clamped));
        clamped = _state.Settings.SharedOverlay.Feed(clamped);

        if (_state.Settings.NotifyOverlay == clamped)
            return;

        var wasOn = _state.Settings.NotifyOverlay.On;
        _state.Settings = _state.Settings with { NotifyOverlay = clamped };
        ShowOnDashboard();

        if (!CompanionSettings.SaveNotifyOverlay(_settingsPath, clamped))
            Log.Warning("The notification overlay's settings could not be saved to {Path}", _settingsPath);

        if (_popUps is not null)
            _popUps.Dwell = PopUpDwell();

        if (_notifyHost is not null)
        {
            _notifyHost.Home = clamped.SpotPlacement();
            _notifyHost.StacksAtBottom = clamped.KeepsToBottom;
            _notifyHost.Place(clamped.ToPlacement());
        }

        if (wasOn != clamped.On)
            _notifySwitch?.Set(clamped.On);

        Render();
    }

    /// <summary>
    /// One turn of the overlay loop, never overlapping itself.
    /// </summary>
    /// <remarks>
    /// A turn holds a long poll open across many timer ticks, so without this guard the timer
    /// would stack requests on a machine that is also running a game.
    /// </remarks>
    /// <summary>How often the companion looks for a SteamVR that was not running last time.</summary>
    private static readonly TimeSpan OverlayAttachInterval = TimeSpan.FromSeconds(10);

    private DateTimeOffset _overlayAttachTriedAt = DateTimeOffset.MinValue;

    private DateTimeOffset _notifyAttachTriedAt = DateTimeOffset.MinValue;

    private DateTimeOffset _buttonAttachTriedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Attaches to SteamVR if it is running, and says so once. Never launches it: a program that
    /// starts with the computer must not start SteamVR too.
    /// </summary>
    /// <remarks>
    /// This is also where the panel's texture is made, because this is where it is first known
    /// that a headset is running to show it. A machine that never starts one never makes it.
    /// </remarks>
    private void AttachOverlay()
    {
        if (_overlayHost is null)
            return;

        _overlayAttachTriedAt = _clock.UtcNow;
        var before = _overlayHost.Status;

        OverlayRuntimeStatus status;
        try
        {
            status = _overlayHost.Start();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            // A headset is running but its texture could not be made. Reporting presence is the
            // job that cannot be filled in later; the panel is the one that can wait, so it is put
            // away and tried again at most once a minute, a few times, rather than every ten
            // seconds for the session.
            OverlayFailed(ex);
            return;
        }

        if (status.State is OverlayRuntimeState.Running && _overlayHost.IsDrawing)
            _overlayRetries.Clear();

        if (status.State == before.State && status.Detail == before.Detail)
            return;

        switch (status.State)
        {
            case OverlayRuntimeState.Running:
                _overlayAttachedAt = _clock.UtcNow;
                Log.Information("The overlay is attached: {Detail}", status.Detail);
                _overlayNumbersAt = _clock.UtcNow;
                LogHeadsetNumbers("attached");
                break;
            case OverlayRuntimeState.NoRuntime:
                Log.Information("No VR runtime on this machine, so no overlay: {Detail}", status.Detail);
                break;
            case OverlayRuntimeState.Refused:
                Log.Warning("The VR runtime refused the overlay: {Detail}", status.Detail);
                break;
            default:
                Log.Information("No VR runtime is running; the overlay will attach when one is: {Detail}", status.Detail);
                break;
        }
    }

    /// <summary>
    /// Attaches the notification overlay if a VR runtime is running, and says so once. Never
    /// launches one, for the same reason the main panel does not.
    /// </summary>
    private void AttachNotifyOverlay()
    {
        if (_notifyHost is null)
            return;

        _notifyAttachTriedAt = _clock.UtcNow;
        var before = _notifyHost.Status;

        OverlayRuntimeStatus status;
        try
        {
            status = _notifyHost.Start();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            // Same rule as the main panel: a texture that cannot be made puts the pop-up panel
            // away and tries it again at most once a minute, a few times, rather than every ten
            // seconds for the rest of the session.
            NotifyFailed(ex);
            return;
        }

        if (status.State is OverlayRuntimeState.Running)
            _notifyRetries.Clear();

        if (status.State == before.State && status.Detail == before.Detail)
            return;

        if (status.State is OverlayRuntimeState.Running)
        {
            _notifyAttachedAt = _clock.UtcNow;
            Log.Information("The notification overlay is attached: {Detail}", status.Detail);
            _notifyNumbersAt = _clock.UtcNow;
            LogPopUpNumbers("attached");
        }
        else
        {
            Log.Information("The notification overlay is not showing: {Detail}", status.Detail);
        }
    }

    /// <summary>
    /// Sets up Modbot's tab in the SteamVR dashboard: the overlay switches, where the panels go and
    /// which events pop up, changed from inside the headset.
    /// </summary>
    /// <remarks>
    /// <para>Independent of the panels' switches, because the tab is where the main panel is
    /// switched back on: a tab that went away with the panel could not bring it back. It still
    /// never starts SteamVR, and on a PC without SteamVR — or with WiVRn or Monado, which have no
    /// dashboard — it finds that out once and stops looking.</para>
    /// <para>Every change goes through the same calls the window's own controls make, so the file,
    /// the window and the tab say the same thing.</para>
    /// </remarks>
    private void StartDashboard()
    {
        try
        {
            _dashboard = DashboardHost.Create(_data.Path, addToSteamVr: !_data.IsTestCopy);
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            Log.Warning(ex, "The SteamVR dashboard tab could not start ({Reason}); the companion carries on without it", PanelRetries.ShortReason(ex));
            _dashboard = null;
            return;
        }

        _dashboard.Mark = Brand.MarkBitmap;
        _dashboard.OverlayOnChanged += SetOverlayOn;
        _dashboard.ButtonOnChanged += SetOverlayButtonOn;
        _dashboard.EditModeChanged += SetOverlayEditMode;
        _dashboard.AnchorChosen += AnchorOverlay;
        _dashboard.PutBackPressed += PutOverlayBack;
        _dashboard.NotifyOverlayChanged += SetNotifyOverlay;
        _dashboard.PopUpSpotChosen += ChoosePopUpSpot;
        _dashboard.FiltersChanged += SetNotificationFilters;
        _dashboard.GripSensitivityChanged += SetOverlayGripSensitivity;

        // How long SteamVR held a press before it was read: with the draw times beside it, a tab
        // that is slow to answer can be put down to the press arriving late or the page drawing late.
        _dashboard.PressHeard += pointer => Log.Debug(
            "A press on the SteamVR dashboard tab, held by SteamVR for {AgeMs:0} ms before it was read",
            pointer.Age.TotalMilliseconds);

        if (DashboardScreenNow() is { } screen)
            _dashboard.Update(screen);

        _dashboardLoop.Tick += (_, _) => CrashGuard.Run("keeping the SteamVR dashboard tab", DashboardTick);
        _dashboardLoop.Start();
    }

    /// <summary>The settings the dashboard tab shows, as the companion holds them now.</summary>
    private DashboardScreen? DashboardScreenNow()
        => _state is null
            ? null
            : new DashboardScreen(
                _state.Settings.OverlayOn,
                _state.Settings.Overlay.Anchor,
                _state.Settings.NotifyOverlay,
                _state.Settings.NotificationFilters,
                _state.Settings.SharedOverlay.ShowButton,
                _state.Settings.OverlayGripSensitivity,
                _state.Settings.OverlayEditMode,
                _state.Settings.DesktopNotifyOverlay.Placed is not null);

    private void DashboardTick()
    {
        if (_dashboard is null)
            return;

        if (_dashboard.Status.State is OverlayRuntimeState.Running)
        {
            _dashboard.Poll();
            if (_dashboard.Status.State is not OverlayRuntimeState.Running)
                Log.Information("SteamVR closed; the dashboard tab will be made again when it is back: {Detail}", _dashboard.Status.Detail);

            return;
        }

        if (_dashboard.Status.State is OverlayRuntimeState.NotStarted
            && _clock.UtcNow - _dashboardTriedAt >= OverlayAttachInterval)
        {
            AttachDashboard();
        }
    }

    /// <summary>
    /// Makes the tab if SteamVR is running, and says so once. No SteamVR, or a runtime that refuses
    /// overlays, is final for the session, as it is for the panels, so the loop stops.
    /// </summary>
    private void AttachDashboard()
    {
        if (_dashboard is null)
            return;

        _dashboardTriedAt = _clock.UtcNow;
        var before = _dashboard.Status;

        OverlayRuntimeStatus status;
        try
        {
            status = _dashboard.Start();
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            // Not tried again: the tab is made once per SteamVR session and its loop is wired once,
            // so it stays away until Modbot restarts, as it always has.
            Log.Warning(ex, "The SteamVR dashboard tab could not start ({Reason}); the companion carries on without it", PanelRetries.ShortReason(ex));
            LogDashboardReport();
            _dashboardLoop.Stop();
            _dashboard.Dispose();
            _dashboard = null;
            return;
        }

        LogDashboardReport();

        if (status.State is OverlayRuntimeState.NoRuntime or OverlayRuntimeState.Refused)
            _dashboardLoop.Stop();

        if (status.State == before.State && status.Detail == before.Detail)
            return;

        if (status.State is OverlayRuntimeState.Running)
            Log.Information("The SteamVR dashboard tab is up: {Detail}", status.Detail);
        else
            Log.Information("No SteamVR dashboard tab: {Detail}", status.Detail);
    }

    /// <summary>What SteamVR answered at each step of making the dashboard tab, into the log.</summary>
    private void LogDashboardReport()
    {
        foreach (var step in _dashboard?.TakeReport() ?? [])
            Log.Information("SteamVR dashboard tab: {Step}", step);
    }

    /// <summary>
    /// The headset panel's numbers, into the log. Nothing while it is not attached. A panel that
    /// has just let go has lost its numbers, so what was read before is handed in.
    /// </summary>
    private void LogHeadsetNumbers(string moment, int? framesBefore = null, OverlayScreen? screenBefore = null)
    {
        if (_overlayHost is null || _overlayAttachedAt is not { } since)
            return;

        var screen = screenBefore ?? _overlayHost.Showing;

        // A count of the people, never who they are.
        Log.Information(
            "Headset panel numbers ({Moment}): attached since {AttachedAt:u}, frames drawn {FramesDrawn}, screen {Screen}, people {People}",
            moment,
            since,
            framesBefore ?? _overlayHost.FramesDrawn,
            screen.GroupLabel ?? screen.NoGroupWords,
            screen.HereCount);
    }

    /// <summary>The pop-ups' headset numbers, into the log. Nothing while their panel is not attached.</summary>
    private void LogPopUpNumbers(string moment, int? framesBefore = null)
    {
        if (_notifyHost is null || _notifyAttachedAt is not { } since)
            return;

        Log.Information(
            "Pop-up panel numbers ({Moment}): attached since {AttachedAt:u}, frames drawn {FramesDrawn}, pop-ups up {PopUps}",
            moment,
            since,
            framesBefore ?? _notifyHost.FramesDrawn,
            _popUps?.Current().Count ?? 0);
    }

    private async Task OverlayTickAsync()
    {
        if (_overlay is null)
            return;

        // The row of Talk buttons says where the microphone is, which VRChat can change by itself.
        _overlay.Talk = CurrentTalkRow();

        // A turn can wait on a roster read for as long as the server takes (up to the HTTP
        // timeout), and a leave makes that read due at once. The pop-ups are not held up by it:
        // a card whose time is up is taken down on every turn, waiting or not.
        if (_overlayTicking)
        {
            ShowPopUps();
            return;
        }

        _overlayTicking = true;
        try
        {
            // The headset panels only, and only when they were built: a moderator running the
            // window over VRChat alone has no runtime to poll and no panel to attach.
            //
            // A VR runtime closing detaches the overlay; one started since the last look is picked
            // up here, a few seconds after the moderator starts it.
            if (_overlayHost is not null)
            {
                var wasRunning = _overlayHost.Status.State is OverlayRuntimeState.Running;
                var framesBefore = _overlayHost.FramesDrawn;
                var screenBefore = _overlayHost.Showing;
                _overlayHost.Poll();
                if (wasRunning && _overlayHost.Status.State is not OverlayRuntimeState.Running)
                {
                    LogHeadsetNumbers("detached", framesBefore, screenBefore);
                    _overlayAttachedAt = null;
                    Log.Information("The VR runtime closed; the overlay has let go and will attach again when it is back: {Detail}", _overlayHost.Status.Detail);
                }

                if (_overlayHost.Status.State is OverlayRuntimeState.NotStarted
                    && _clock.UtcNow - _overlayAttachTriedAt >= OverlayAttachInterval)
                {
                    AttachOverlay();
                }
            }

            // The button follows the panel it belongs to: attached once that one is, and again
            // after a runtime that closed is back. What it says follows whether the panel is up.
            if (_buttonHost is not null)
            {
                _buttonHost.Poll();

                if (_overlayHost?.Status.State is OverlayRuntimeState.Running
                    && _buttonHost.Status.State is not OverlayRuntimeState.Running
                    && _clock.UtcNow - _buttonAttachTriedAt >= OverlayAttachInterval)
                {
                    AttachButton();
                }

                ShowButton();
            }

            // Each chat panel follows the panel the same way.
            PollChatHosts();

            if (_notifyHost is not null)
            {
                var wasRunning = _notifyHost.Status.State is OverlayRuntimeState.Running;
                var framesBefore = _notifyHost.FramesDrawn;
                _notifyHost.Poll();
                if (wasRunning && _notifyHost.Status.State is not OverlayRuntimeState.Running)
                {
                    LogPopUpNumbers("detached", framesBefore);
                    _notifyAttachedAt = null;
                }

                if (_notifyHost.Status.State is OverlayRuntimeState.NotStarted
                    && _clock.UtcNow - _notifyAttachTriedAt >= OverlayAttachInterval)
                {
                    AttachNotifyOverlay();
                }
            }

            // Each panel has its own time, so one attaching does not put off the other's line.
            if (_clock.UtcNow - _overlayNumbersAt >= PanelNumbersEvery)
            {
                _overlayNumbersAt = _clock.UtcNow;
                LogHeadsetNumbers("still attached");
            }

            if (_clock.UtcNow - _notifyNumbersAt >= PanelNumbersEvery)
            {
                _notifyNumbersAt = _clock.UtcNow;
                LogPopUpNumbers("still attached");
            }

            // The instance the log reader last understood. The overlay follows the moderator: the
            // server that manages the instance it shows is the only one it reads from or speaks
            // for. With VRChat running, it is told about every running client and shows one of
            // them; each brings its own arrivals, account and people. None of that is sent.
            if (_engine?.Clients is { Count: > 0 } clients)
            {
                _overlay.FollowClients(clients);
            }
            else
            {
                _overlay.EnteredInstance(CurrentInstance);

                // When each person got here, from the same read of the same log. The panel shows
                // it on the Instance list and filters by it; it is never sent.
                _overlay.ArrivedAt = _engine?.ArrivedAt;

                // And who the moderator is in it, so their own arrival can be told from
                // everybody's: a person already here has been here at least that long. Never sent.
                _overlay.ModeratorId = _engine?.ModeratorId;

                // And who they are, by the name the log gave them: the Instance list in an
                // instance no paired server manages, where no server has a roster to give. Never
                // sent.
                _overlay.PeopleHere = _engine?.PeopleHere;
            }

            // Whether a banner holds that row at the top, so scrolling counts the rows under it.
            _overlay.PinsModeratorRow = _desktopOverlay?.PinsModeratorRow is true;

            await _overlay.TickAsync();

            // The pop-ups, after the tick that may have made one: what is still within its time,
            // newest first. Empty draws nothing at all. Each surface asks for its own number of
            // seconds, because a moderator can want one to linger and the other to be brief.
            if (_popUps is not null)
            {
                // Joins waiting for a trust rank and 18+ mark go up the moment they are in, four
                // times a second while an overlay runs. A card that went up without them, because
                // the wait ran out, still has them written onto it if they come while it is up.
                _notices?.TellWaiting();
                _updatePrompt?.Tick(_state?.UpdateReady);
                _updatePrompt?.TellFailed(_state?.UpdateTrouble?.Line);
                var overlay = _overlay;
                EventNotifier.AddInfo(_popUps, (subjectId, instance) => overlay.InfoOf(subjectId, instance));
                ShowPopUps();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            _overlayTicking = false;
        }
    }

    /// <summary>A button on the update prompt was pressed, in the headset or on the monitor.</summary>
    private void UpdatePromptAnswered(string id, bool yes)
        => _ = CrashGuard.RunAsync("answering the update prompt", () => _updatePrompt?.AnsweredAsync(id, yes) ?? Task.CompletedTask);

    /// <summary>
    /// Hands each pop-up surface what is still within its time. A surface draws again only when
    /// that looks different, so calling this often costs nothing.
    /// </summary>
    private void ShowPopUps()
    {
        if (_popUps is null)
            return;

        // A taller panel has room for more cards, up to twice as many at its tallest, on the
        // headset and on the screen alike. The list keeps as many as the one with more room.
        var headset = NotifyOverlaySettings.MostPopUpsFor(_state?.Settings.NotifyOverlay.Tall ?? 1f);
        var desktop = NotifyOverlaySettings.MostPopUpsFor(_state?.Settings.DesktopNotifyOverlay.Tall ?? 1);
        _popUps.MostAtOnce = Math.Max(headset, desktop);

        if (_notifyHost is not null)
        {
            _notifyHost.Update(new NotificationScreen(
                _popUps.Current(_state?.Settings.NotifyOverlay.Dwell ?? NotifyOverlaySettings.Default.Dwell, headset)));
        }

        if (_desktopNotify is not null)
        {
            _desktopNotify.Update(new NotificationScreen(
                _popUps.Current(
                    _state?.Settings.DesktopNotifyOverlay.Dwell ?? DesktopNotifySettings.Default.Dwell,
                    desktop)));
        }
    }

    /// <summary>
    /// Where the moderator is, as far as the log has said.
    /// </summary>
    /// <remarks>
    /// <para>Read from the engine rather than pushed into it, so there is exactly one answer and
    /// one place that decides it. Null means "not known", which covers VRChat not running and VRChat
    /// having stopped writing and being presumed gone — both of which correctly produce the idle
    /// screen and no contact with any server. A public, friends-only or private instance is known
    /// (it has no group); the overlay lists its people from the log and asks no server for the
    /// instance.</para>
    /// <para>Nothing is asked of a server to obtain it. It is the same parse of the same log lines
    /// the reporting half already made.</para>
    /// </remarks>
    public InstanceLocation? CurrentInstance => _engine?.CurrentInstance;

    /// <summary>
    /// The readable name of the world the moderator is standing in, or null while it is not known.
    /// </summary>
    /// <remarks>
    /// Read from the same log lines the reporting half already reads, and used for one thing: a
    /// saved clip is named after the world so the right one can be picked out of a folder
    /// afterwards. Nothing is asked of a server to obtain it and nothing is decided by it.
    /// </remarks>
    public string? CurrentWorldName => _engine?.CurrentWorldName;

    /// <summary>
    /// The tray icon, which is present for the whole life of the process.
    /// </summary>
    /// <remarks>
    /// Not decoration. Silent, windowless, tray-less background software is scored as hostile by
    /// antivirus heuristics — correctly — and is also precisely the thing a moderator is being
    /// asked to trust this program not to be. The same decision satisfies both, which is a good
    /// sign that neither is theatre.
    /// </remarks>
    private void InstallTray()
    {
        var open = new NativeMenuItem("Open Modbot");
        open.Click += (_, _) => ShowWindow();

        var issues = new NativeMenuItem(Issues.Label);
        issues.Click += async (_, _) => await CrashGuard.RunAsync(
            "opening bugs and feedback", async () => await Window.Launcher.LaunchUriAsync(Issues.Page));

        var quit = new NativeMenuItem("Quit — stops reporting");
        quit.Click += (_, _) => QuitNow();

        _tray = new TrayIcon
        {
            Icon = Brand.Icon(),
            ToolTipText = _data.IsTestCopy
                ? "Modbot (Test copy): reporting presence for your groups"
                : "Modbot: reporting presence for your groups",
            IsVisible = true,
            Menu = [open, issues, quit],
        };

        _tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(Application.Current!, [_tray]);
    }

    /// <summary>
    /// Quits: stops everything, then exits. The tray's Quit, the window's Quit button and the X
    /// with Close to tray off all come here, so they leave the machine in the same state.
    /// </summary>
    private void QuitNow()
    {
        // First, while a save still reaches a running client.
        Window.LeaveFolderButtons();
        StopEverything();
        _desktop?.Shutdown();
    }

    /// <summary>
    /// Stops every loop this client runs and lets go of everything it holds.
    /// </summary>
    /// <remarks>
    /// Quitting really does stop reporting: the log stops being read at these lines, not when the
    /// process eventually exits. Restart uses the same stop, in the same order,
    /// so a restart and a quit leave the machine in the same state — the difference is only that a
    /// fresh copy is already waiting to take over.
    /// </remarks>
    private void StopEverything()
    {
        _engineLoop.Stop();
        CloseHealth();
        _overlayLoop.Stop();
        _clipLinkLoop.Stop();
        _clipLinks?.Dispose();
        _clipTestStop.Cancel();
        _clipSender?.Dispose();
        _uploadHttp?.Dispose();
        StopInputLoop();
        _voiceLoop.Stop();
        _updates?.Stop();
        _healthMark.Stop();
        _inboxStop.Cancel();
        _backupStop.Cancel();
        _testRunStop.Cancel();
        _testRemoteStop.Cancel();
        _overlay?.Dispose();
        LogHeadsetNumbers("closing");
        LogPopUpNumbers("closing");
        _overlayHost?.Dispose();
        _buttonHost?.Dispose();
        DisposeChatHosts();
        _notifyHost?.Dispose();
        _dashboardLoop.Stop();
        _dashboard?.Dispose();
        _dashboard = null;

        // Gives the keyboard shortcut back to Windows rather than leaving it claimed by a process
        // that is going away.
        _desktopOverlayShortcut?.Dispose();
        _dictateShortcut?.Dispose();
        _desktopNotify?.Clear();

        // The bubble's window and its watch go with the client, not with the process's last gasp.
        var bubble = _escapeBubbleHost;
        _escapeBubbleHost = null;
        if (bubble is not null)
        {
            if (Dispatcher.UIThread.CheckAccess())
                bubble.Stop();
            else
                Dispatcher.UIThread.Post(bubble.Stop);
        }

        _voice?.Dispose();

        // Stops the recording and deletes the two rolling files: a client that is going away must
        // not leave minutes of somebody's screen behind on the disk.
        _recorder?.Dispose();
        _recorder = null;

        // Closes the microphone. A client that is going away must not leave one open, and a client
        // that has quit must never be the reason a moderator's microphone is busy.
        _listener?.Dispose();
        _listener = null;
        _listeningLevel.Stop();
        StopTalk();
        StopOsc();
        AbandonSession();
        StopFeedback();
        StopDictation();
        StopChat();
    }

    /// <summary>
    /// The sidebar foot's <strong>Restart</strong>.
    /// </summary>
    /// <remarks>
    /// <para>The fresh copy is started first, because once this one has stopped there is nothing
    /// left to start it. It is started the way pairing links start this program: by asking Windows
    /// to open Modbot's own <c>modbot-companion://</c> address, which Windows answers from the
    /// registration this client wrote for itself. The client launches nothing and inspects nothing
    /// (<see cref="CompanionRestart"/>).</para>
    /// <para>A machine where that address has no handler — the registry refused the registration —
    /// gets no restart and keeps the client it has: nothing is stopped, and the card says so.</para>
    /// </remarks>
    /// <returns>True once a fresh copy has been asked for and this one is shutting down.</returns>
    private async Task<bool> RestartAsync()
    {
        // The restart address is answered by the installed copy's registration, which would start
        // the real companion in place of this test copy. A test copy is restarted by hand.
        if (_data.IsTestCopy)
        {
            Log.Information("Test copy: Restart does nothing; quit from the tray and start it again");
            return false;
        }

        var started = await Window.Launcher.LaunchUriAsync(new Uri(CompanionRestart.Link));
        if (!started)
        {
            Log.Warning("Could not start another copy of Modbot; this one carries on reporting");
            return false;
        }

        Log.Information("Restarting: a fresh copy has been asked for and is waiting for this one to go");
        StopEverything();
        _desktop?.Shutdown();
        return true;
    }

    /// <summary>
    /// Starts asking the release feed for newer versions, unless the moderator has turned that
    /// off. What arrives is downloaded and announced in the window; it is installed at the next
    /// start and never underneath a running session.
    /// </summary>
    private void StartUpdateChecks()
    {
        if (_data.IsTestCopy)
        {
            Log.Information("Test copy: this companion will not look for newer versions");
            return;
        }

        if (_state?.Settings.CheckForUpdates is not true)
        {
            Log.Information("Update checks are turned off in settings.json; this companion will not look for newer versions");
            return;
        }

        _updates = new Updates(_state, UpdateRecordFile.In(_directory));
        _state.CanCheckForUpdates = _updates.Start();
    }

    /// <summary>
    /// The version has run for a minute with its window open: the update record says it works, the
    /// failed-update line goes, and Go back is offered for 14 days.
    /// </summary>
    private void MarkRunning()
    {
        _healthMark.Stop();
        if (_state is null)
            return;

        var record = Updates.ConfirmRunning(UpdateRecordFile.In(_directory), _clock);
        if (record is null)
            return;

        if (_state.UpdateTrouble is not { IsTest: true })
            _state.UpdateTrouble = null;

        _state.GoBackTo = UpdateDecision.GoBackOffer(record, _clock.UtcNow);
    }

    /// <summary>
    /// The sidebar's Try again: downloads the update that did not install once more, or after a
    /// go-back that failed goes back again, and restarts to install it.
    /// </summary>
    /// <returns>True once the restart is on its way.</returns>
    private async Task<bool> TryUpdateAgainAsync()
    {
        if (_data.IsTestCopy || _state?.UpdateTrouble is not { IsTest: false } trouble)
            return false;

        _updates ??= new Updates(_state, UpdateRecordFile.In(_directory));

        var downloaded = trouble.Kind == UpdateTroubleKind.GoBackFailed
            ? await _updates.GoBackAsync(trouble.Version)
            : await _updates.TryAgainAsync();

        return downloaded && await RestartAsync();
    }

    /// <summary>The sidebar's Go back: downloads the earlier version and restarts to install it.</summary>
    /// <returns>True once the restart is on its way.</returns>
    private async Task<bool> GoBackAsync()
    {
        if (_data.IsTestCopy || _state?.UpdateTrouble is { IsTest: true } || _state?.GoBackTo is not { } version)
            return false;

        _updates ??= new Updates(_state, UpdateRecordFile.In(_directory));
        return await _updates.GoBackAsync(version) && await RestartAsync();
    }

    /// <summary>
    /// Makes this the copy that browser links reach.
    /// </summary>
    /// <remarks>
    /// Two steps. The registry key tells Windows that <c>modbot-companion://</c> opens this
    /// executable; the inbox is where the copy Windows then starts drops the link before exiting.
    /// Either can fail on a locked-down machine, and neither failing stops the client doing its
    /// job — the moderator pairs by pasting the token instead.
    /// </remarks>
    private void ListenForLinks()
    {
        // A test copy leaves the link registration to the installed copy, and listens on a pipe of
        // its own, so a pairing link from the browser always reaches the real one.
        if (!_data.IsTestCopy && OperatingSystem.IsWindows() && Environment.ProcessPath is { Length: > 0 } executable)
            UrlSchemeRegistration.Register(executable);

        _ = new PairingLinkInbox(_data.PipeName).ListenAsync(
            message => Dispatcher.UIThread.InvokeAsync(() => CrashGuard.RunAsync("handling a pairing link", () => HandleMessageAsync(message))),
            _inboxStop.Token);
    }

    /// <summary>
    /// What arrives from a second copy of this program, or from this one's own command line: a
    /// pairing link, or a request to show the window.
    /// </summary>
    /// <remarks>
    /// Anything that is not the show command is treated as a pairing link and checked as strictly
    /// as a pasted token — it came from a browser, through Windows, and none of that is trusted.
    /// </remarks>
    private async Task HandleMessageAsync(string message)
    {
        ShowWindow();

        if (string.Equals(message, ShowCommand, StringComparison.Ordinal))
            return;

        await PairAsync(message);
    }

    /// <summary>
    /// Brings the window back and puts it in front.
    /// </summary>
    /// <remarks>
    /// Two things, because Windows can refuse the second. A program that does not hold the
    /// foreground is not allowed to raise itself, so the copy that was just started gives its own
    /// claim away before it sends this (<see cref="Foreground"/>) — that covers somebody starting
    /// the client again from the Start menu, which is the case this exists for.
    /// <para>
    /// When that claim is not there to give, the lift below still works: putting the window over
    /// the others is a change to the order they are stacked in, which needs no permission, unlike
    /// taking the keyboard. It is always put back, in a finally, because a window left over
    /// everything else for the rest of the session is a worse bug than the one being fixed.
    /// </para>
    /// </remarks>
    private void ShowWindow()
    {
        Window.Show();
        Window.WindowState = WindowState.Normal;

        var wasOverEverything = Window.Topmost;
        Window.Topmost = true;
        try
        {
            Window.Activate();
        }
        finally
        {
            Window.Topmost = wasOverEverything;
        }
    }

    /// <summary>
    /// Looks at the log once, offers the Rejoin instance button while VRChat has closed in a group
    /// instance, and starts VRChat back into it at once when the moderator has switched that on.
    /// </summary>
    private void ApplyRejoin()
    {
        if (_state is null || _engine is null)
            return;

        _rejoinWatch ??= new RejoinWatch(_clock);
        _rejoinWatch.Look(_engine.LogIsLive, _engine.CurrentInstance);
        _state.CanRejoin = _rejoinWatch.Lost is not null;

        if (_state.CanRejoin && _state.Settings.RejoinAutomatically && !_rejoining)
        {
            _ = CrashGuard.RunAsync(
                "rejoining VRChat",
                () => RejoinInstanceAsync("VRChat closed in a group instance", byVoice: false, automatic: true));
        }
    }

    /// <summary>
    /// Starts VRChat straight back into the group instance it closed in, for the button, the spoken
    /// command and the automatic setting alike.
    /// </summary>
    /// <remarks>
    /// <para><strong>Windows starts VRChat, not this client.</strong> The address is handed to
    /// Windows, which opens it from the <c>vrchat://</c> registration VRChat made for itself, the
    /// way <see cref="RestartAsync"/> asks for Modbot's own address. The client starts nothing and
    /// inspects nothing.</para>
    /// <para>A press that fails stays on offer so it can be pressed again; an automatic one that
    /// fails is let go, so it is not tried again every second. The instance's id is never written to
    /// the journal or the log.</para>
    /// </remarks>
    /// <param name="what">How the moderator asked, for the first half of the journal line.</param>
    /// <param name="byVoice">Whether to speak the answer: only somebody who spoke is answered aloud.</param>
    /// <param name="automatic">Whether the setting started this, not a person.</param>
    /// <returns>True once Windows has been asked to start VRChat.</returns>
    private async Task<bool> RejoinInstanceAsync(string what, bool byVoice, bool automatic)
    {
        if (_rejoining)
            return false;

        var lost = _rejoinWatch?.Lost;
        if (lost is null)
        {
            const string nothing = "VRChat has not closed in a group instance.";
            _journal?.RecordNote("this PC", $"{what}, but nothing happened. {nothing}");
            if (byVoice)
                SayBack(nothing, worked: false);
            Render();
            return false;
        }

        _rejoining = true;
        var started = false;
        try
        {
            started = await Window.Launcher.LaunchUriAsync(RejoinLink.For(lost));
        }
        finally
        {
            _rejoining = false;
        }

        if (started)
        {
            _rejoinWatch?.Done();
            _journal?.RecordNote("this PC", $"{what}, so Modbot started VRChat straight back into the instance.");
            Log.Information("Asked Windows to start VRChat back into the group instance it closed in");
        }
        else
        {
            if (automatic)
                _rejoinWatch?.Done();

            _journal?.RecordNote("this PC", $"{what}, but VRChat could not be started.");
            Log.Warning("Could not start VRChat back into the group instance it closed in");
        }

        if (byVoice)
            SayBack(started ? "Rejoining." : "VRChat could not be started.", started);

        Render();
        return started;
    }

    private void Render()
    {
        if (_state is null)
            return;

        // Every step timed, and the lot written down when they add up to something a moderator
        // would notice, so the next slow one can be named from the log rather than guessed at.
        var times = new StepTimes();

        if (_engine is not null)
            _state.LogHealth = _engine.LogHealth;

        _state.Overlay = DescribeOverlay();
        _state.NotifyOverlay = DescribeNotifyOverlay();
        _state.LiveWords = _overlay?.LiveWords() ?? _state.LiveWords;
        times.Done("panel status");

        // Started and stopped here rather than on its own timer: the rule is "while VRChat is
        // running", and this is the place that already knows, once a second.
        CrashGuard.Run("keeping the last few minutes", ApplyClips);
        times.Done("clips");

        // Same place and same rule: the microphone is open only while VRChat is running, and this
        // is the loop that already knows whether it is.
        CrashGuard.Run("listening for a phrase", ApplyListening);
        times.Done("listening");

        // Same loop again: whether VRChat has just closed in a group instance is read from the log
        // it was writing a second ago.
        CrashGuard.Run("watching for VRChat closing", ApplyRejoin);
        times.Done("rejoin");

        _state.SoundProblem = _bleep?.LastProblem;

        if (_voice is not null)
            _state.Voice = _voice.Status();

        if (_credits is not null)
            _state.Credits = _credits.Current;

        times.Done("voice and credits");

        if (_overlayHost is not null)
            _preview?.Refresh(_overlayHost);

        times.Done("preview");

        // The dashboard tab follows whatever changed it, the window, the tab itself or a
        // controller moving the panel; it redraws only when what it shows is different. The
        // handlers that change what it shows have already redrawn it before getting here.
        ShowOnDashboard();
        times.Done("dashboard tab");

        _state.DesktopOverlay = new DesktopOverlayStatus(
            _state.Settings.DesktopOverlay,
            _desktopOverlayShortcut?.State ?? ShortcutState.Off,
            _desktopOverlay?.IsVisible is true,
            _dictateShortcut?.State ?? ShortcutState.Off);

        var snapshot = _state.Snapshot();

        Window.Render(
            snapshot,
            new MainWindowActions(
                TogglePause, Unpair, PairAsync, OpenPairingPageAsync, SetStartWithWindows, SetLogFolder,
                AttachSteamVr, ShowOverlayWindow, PinOverlaySample, PlaceOverlay, AnchorOverlay, SetVoice, TestVoice)
            {
                CheckSetup = CheckSetup,
                ShowEscapeBubble = ShowEscapeBubble,
                SetEventsFilters = SetEventsFilters,
                SendTestEvent = SendTestEvent,
                SendTestRun = SendTestRun,
                SetOverlayOn = SetOverlayOn,
                SetOverlayEditMode = SetOverlayEditMode,
                SetVRChatColours = SetVRChatColours,
                SetOverlayButtonPlace = SetOverlayButtonPlace,
                SetOverlayButtonOn = SetOverlayButtonOn,
                SetSharedOverlay = SetSharedOverlay,
                SetOverlayButtonShortcut = SetOverlayButtonShortcut,
                PutOverlayBack = PutOverlayBack,
                RunSelfTest = RunSelfTestAsync,
                SetOverlayPushSpeed = SetOverlayPushSpeed,
                SetOverlayGripSensitivity = SetOverlayGripSensitivity,
                SetNotifications = SetNotifications,
                SetNotificationFilters = SetNotificationFilters,
                TestBleep = TestBleep,
                TryBuzz = TryBuzz,
                ClosedToTray = ClosedToTray,
                SetCloseToTray = SetCloseToTray,
                SetDebugPage = SetDebugPage,
                SetSendHealth = SetSendHealth,
                SetRejoinAutomatically = SetRejoinAutomatically,
                RejoinAsync = () => RejoinInstanceAsync("Pressed Rejoin instance", byVoice: false, automatic: false),
                Quit = QuitNow,
                RestartAsync = RestartAsync,
                CheckForUpdatesAsync = () => _updates?.CheckNowAsync() ?? Task.FromResult(UpdateCheckOutcome.CannotCheck),
                TryUpdateAgainAsync = TryUpdateAgainAsync,
                GoBackAsync = GoBackAsync,
                SetDesktopOverlay = SetDesktopOverlay,
                ShowDesktopOverlay = ShowDesktopOverlay,
                SetNotifyOverlay = SetNotifyOverlay,
                SetDesktopNotifyOverlay = SetDesktopNotifyOverlay,
                ChoosePopUpSpot = ChoosePopUpSpot,
                SetClips = SetClips,
                SaveClip = SaveClip,
                StandingFor = id => StandingTestClip.WithFailure(_standing?.Latest(id), TestClipFailure()),
                TestClip = () => { if (_clipTest is not null) _ = CrashGuard.RunAsync("testing a clip", () => _clipTest.RunAsync(_clipTestStop.Token)); },
                SetListening = SetListening,
                SetTalk = SetTalk,
                SetTalkRecording = SetTalkRecording,
                SetDictateRecording = SetDictateRecording,

                // Made on this PC at the press, from VRChat's log and the companion's own memory of
                // the instance, in this PC's own timezone offset. Copied, never sent.
                CrashDetails = () => _engine?.CrashDetailsText(TimeZoneInfo.Local.GetUtcOffset(_clock.UtcNow)),
            });

        times.Done("window");

        if (times.Total >= SlowRender)
        {
            Log.Debug(
                "Bringing the window and the panels up to date took {TotalMs:0} ms: {Steps}",
                times.Total.TotalMilliseconds,
                times.Describe());
        }
    }

    /// <summary>How long bringing everything up to date may take before the log says which step took it.</summary>
    private static readonly TimeSpan SlowRender = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Redraws the SteamVR dashboard tab from the settings as they are now, at once, if it looks
    /// different.
    /// </summary>
    /// <remarks>
    /// <para>Called by every handler that changes what the tab shows, straight after the setting
    /// changes and before saving it or anything else in <see cref="Render"/>. Everything here runs
    /// on the one UI thread, so a press on the tab used to show on the tab only once the clip
    /// recorder, the microphone, the preview and the rest had had their turn, and the
    /// notification panel had long since moved.</para>
    /// <para><see cref="Render"/> still calls it, for changes that come any other way. A second
    /// call with nothing new draws nothing.</para>
    /// </remarks>
    private void ShowOnDashboard()
    {
        if (_dashboard is null || DashboardScreenNow() is not { } screen)
            return;

        if (_dashboard.Update(screen) && _dashboard.LastDraw is { } took)
        {
            Log.Debug(
                "The SteamVR dashboard tab was drawn in {DrawMs:0} ms, handed to SteamVR in {HandMs:0} ms and flushed in {FlushMs:0} ms",
                took.Drawing.TotalMilliseconds,
                took.Handing.TotalMilliseconds,
                took.Flushing.TotalMilliseconds);
        }
    }

    /// <summary>The notification overlay in the window's words.</summary>
    private NotifyOverlayStatus DescribeNotifyOverlay()
    {
        var popUps = _popUps?.Current().Count ?? 0;

        if (_notifyHost is null)
        {
            return _notifyRetries.Failing
                ? NotifyOverlayStatus.CouldNotStart(_notifyRetries.Status) with { PopUps = popUps }
                : NotifyOverlayStatus.None with { PopUps = popUps };
        }

        if (_notifyHost.FramesDrawn != _notifyFramesSeen)
        {
            _notifyFramesSeen = _notifyHost.FramesDrawn;
            _notifyLastDrewAt = _clock.UtcNow;
        }

        var status = _notifyHost.Status;

        return new NotifyOverlayStatus(
            status.State is OverlayRuntimeState.Running,
            status.State switch
            {
                OverlayRuntimeState.Running => "attached",
                OverlayRuntimeState.NoRuntime => "SteamVR not installed",
                OverlayRuntimeState.Refused => "refused",
                _ => "SteamVR not running",
            },
            status.Detail ?? "",
            _notifyAttachedAt,
            _notifyHost.FramesDrawn,
            _notifyLastDrewAt,
            popUps);
    }

    /// <summary>The overlay in the window's words: whether it is up, what it shows, how often it has drawn.</summary>
    private OverlayStatus DescribeOverlay()
    {
        // Off and "could not be set up" are different answers to "why is there no panel", and the
        // page says which. Both carry the saved placement, because the Headset card's placement
        // settings stay either way: a moderator arranges where the panel will sit, then turns it on.
        var saved = _state?.Settings.Overlay;

        if (_state?.Settings.OverlayOn is false)
            return OverlayStatus.Off with { Placement = saved };

        if (_overlayHost is null)
        {
            return _overlayRetries.Failing
                ? OverlayStatus.CouldNotStart(_overlayRetries.Status) with { Placement = saved }
                : OverlayStatus.None with { Placement = saved };
        }

        if (_overlayHost.FramesDrawn != _overlayFramesSeen)
        {
            _overlayFramesSeen = _overlayHost.FramesDrawn;
            _overlayLastDrewAt = _clock.UtcNow;
        }

        var status = _overlayHost.Status;
        var screen = _overlayHost.Showing;
        var roster = screen.Roster;

        return new OverlayStatus(
            status.State is OverlayRuntimeState.Running,
            status.State switch
            {
                OverlayRuntimeState.Running => "attached",
                OverlayRuntimeState.NoRuntime => "SteamVR not installed",
                OverlayRuntimeState.Refused => "refused",
                _ => "SteamVR not running",
            },
            status.Detail ?? "",
            _overlayAttachedAt,
            _overlayHost.FramesDrawn,
            _overlayLastDrewAt,
            screen.GroupLabel ?? screen.NoGroupWords,
            screen.HereCount,
            roster.Describe(),
            screen.Alert is { } alert ? alert.IsCrash ? "Possible crash" : alert.DisplayName ?? alert.SubjectId : null,
            screen.Health,
            _overlay?.CurrentServer?.GroupLabel,
            _pinnedSample is { } sample ? OverlaySamples.Name(sample) : null,
            _overlayHost.Placement,
            _overlayHost.Holding switch
            {
                Modbot.Overlay.Interaction.Hand.Left => "left hand",
                Modbot.Overlay.Interaction.Hand.Right => "right hand",
                _ => null,
            });
    }

    /// <summary>
    /// The Overlay page moving the panel: a size, an opacity, a curve, or back in front of the
    /// head.
    /// </summary>
    /// <remarks>
    /// It works with the overlay switched off, and that is deliberate: a moderator setting up for
    /// the first time arranges where the panel will sit and then turns it on, rather than the
    /// other way round. With nothing running there is no host to tell, so the change goes straight
    /// to settings and the panel is put there when it next comes up.
    /// </remarks>
    private void PlaceOverlay(OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        if (_state is not null)
        {
            // The opacity slider comes through here, and the opacity is shared by every panel.
            var now = _overlayHost?.Placement ?? _state.Settings.Overlay;
            var percent = (int)Math.Round(placement.Opacity * 100f);
            if (placement.Opacity != now.Opacity && percent != _state.Settings.SharedOverlay.Opacity)
                SetSharedOverlay(_state.Settings.SharedOverlay with { Opacity = percent });

            placement = _state.Settings.SharedOverlay.Feed(placement);
        }

        if (_overlayHost is not null)
        {
            // The host raises PlacementChanged, which is what saves it.
            _overlayHost.Place(placement);
        }
        else
        {
            RememberPlacement(placement);
        }

        Render();
    }

    /// <summary>
    /// <strong>Bring to me</strong>, from the Overlay page, the command palette or
    /// the SteamVR dashboard tab: the "I cannot find my panel" button.
    /// </summary>
    /// <remarks>
    /// The panel is switched on if it was off, shown if "hide overlay" hid it, and put straight
    /// ahead on the head with nothing that could hide or strand it (<see cref="OverlayPlacement.StraightAhead"/>).
    /// It draws its card for a few seconds even outside a group instance, where it would otherwise
    /// draw nothing at all.
    /// </remarks>
    private void PutOverlayBack()
    {
        var shared = _state?.Settings.SharedOverlay ?? SharedOverlaySettings.Default;
        var placement = shared.Feed(OverlayPlacement.StraightAhead with { Tall = OverlayPlacement.MainPanelTall });

        if (_state is { Settings.OverlayOn: false })
            SetOverlayOn(true);

        if (_overlayHost is null)
        {
            RememberPlacement(placement);
            Log.Debug("Put the panel back in front: {Placement}, with no panel running to show it", placement);
            Render();
            return;
        }

        _overlayHost.PutBack(placement);
        ShowButton();
        Log.Debug(
            "Put the panel back in front: {Placement}; runtime {State}, head tracked {HeadTracked}, frames drawn {Frames} since it attached at {AttachedAt}",
            _overlayHost.Placement,
            _overlayHost.Status.State,
            _overlayHost.HeadTracked,
            _overlayHost.FramesDrawn,
            _overlayAttachedAt);

        Render();
    }

    /// <summary>The Overlay page fixing the panel to the head, a hand or the room.</summary>
    private void AnchorOverlay(OverlayAnchor anchor)
    {
        if (_overlayHost is not null)
        {
            _overlayHost.Anchor(anchor);
        }
        else if (_state is not null)
        {
            // With nothing running there is no head and no hand to put it in front of, so the
            // offset is the one that anchor starts at.
            var current = _state.Settings.Overlay;
            RememberPlacement(current with
            {
                Anchor = anchor,
                Offset = anchor switch
                {
                    OverlayAnchor.LeftHand or OverlayAnchor.RightHand => OverlayPlacement.WristOffset,
                    OverlayAnchor.World => current.Offset,
                    _ => OverlayPlacement.Default.Offset,
                },
                Width = OverlayPlacement.WidthFor(anchor, current.Width),
                Wide = anchor is OverlayAnchor.LeftHand or OverlayAnchor.RightHand ? 1f : current.Wide,
                Tall = anchor is OverlayAnchor.LeftHand or OverlayAnchor.RightHand ? 1f : current.Tall,
            });
        }

        // With a panel up, the placement it raised has already redrawn the tab, and this draws
        // nothing; with none, this is where the tab shows the choice.
        ShowOnDashboard();
        Render();
    }

    /// <summary>Keeps a placement made with no panel running, and saves it a moment later.</summary>
    private void RememberPlacement(OverlayPlacement placement)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings with { Overlay = _state.Settings.SharedOverlay.Feed(placement.Clamped()) };
        WireOverlayLoops();
        _placementSave.Stop();
        _placementSave.Start();
    }

    /// <summary>The Overlay page's "Look for SteamVR now".</summary>
    private void AttachSteamVr()
    {
        AttachOverlay();
        Render();
    }

    /// <summary>True while the self-test runs; there is one test panel, so one run at a time.</summary>
    private bool _selfTesting;

    /// <summary>
    /// <strong>Test the panel</strong>, from the Overlay page and the Debug page, and the test remote's
    /// <c>self-test</c>: one run of the self-test on the real SteamVR, UI thread only.
    /// </summary>
    private async Task<SelfTestReport> RunSelfTestAsync(Action<SelfTestProgress>? progress)
    {
        if (_selfTesting)
            throw new RemoteRefusal("The test is already running.");

        _selfTesting = true;
        try
        {
            var test = OverlaySelfTest.ForThisPc(_clock);
            if (progress is not null)
                test.Progress += progress;

            return await test.RunAsync();
        }
        finally
        {
            _selfTesting = false;
        }
    }

    /// <summary>Opens, or brings back, the window that shows the overlay's last frame.</summary>
    private void ShowOverlayWindow()
    {
        if (_overlayHost is null)
            return;

        if (_preview is null)
        {
            _preview = new OverlayPreviewWindow();
            _preview.Closed += (_, _) => _preview = null;
            _preview.Refresh(_overlayHost);
            _preview.Show();
        }

        _preview.Activate();
    }

    /// <summary>A hand moved the desktop bubble, or pressed its lock or hand: kept and saved.</summary>
    private void SaveDesktopBubble(DesktopBubbleSettings bubble)
    {
        if (_state is null)
            return;

        _state.Settings = _state.Settings with { DesktopBubble = bubble };

        if (!CompanionSettings.SaveDesktopBubble(_settingsPath, bubble))
            Log.Warning("Could not save the desktop bubble to {Path}", _settingsPath);
    }

    /// <summary>
    /// The Debug page's Show escape bubble: Modbot's bubble on its own, to look at. A click lights
    /// and unlights it here; placing it under VRChat's Esc bubble waits for the window lookup
    /// (Escape Menu design §2.2).
    /// </summary>
    private void ShowEscapeBubble()
    {
        // The real bubble is in VRChat's row: a preview beside it would be a second one.
        if (_escapeBubbleHost?.Showing is true)
        {
            _escapeBubble?.Close();
            return;
        }

        if (_escapeBubble is null)
        {
            _escapeBubble = new EscapeBubbleWindow();
            _escapeBubble.Apply(EscapeBubbleLayout.For(1918, 1030)!);
            _escapeBubble.SetLabel(EscapeBubbleLayout.Label(DesktopOverlaySettings.DefaultShortcut) ?? "");
            _escapeBubble.PlaceAt(new PixelPoint(40, 124));
            var lit = false;
            _escapeBubble.Clicked += () => _escapeBubble?.SetLit(lit = !lit);
            _escapeBubble.Closed += (_, _) => _escapeBubble = null;
            _escapeBubble.Show();
        }
        else
        {
            _escapeBubble.Close();
        }
    }

    /// <summary>Pins a sample screen into the overlay, or, with null, lets the live screen back.</summary>
    private void PinOverlaySample(OverlaySample? sample)
    {
        if (_overlayHost is null)
            return;

        _pinnedSample = sample;
        _overlayHost.Pinned = sample is { } chosen ? OverlaySamples.Build(chosen) : null;
        Render();
    }

    /// <summary>
    /// Builds the Debug page's test events: made-up people through the same notifier, pop-ups and
    /// overlay loop real ones go through, and nowhere near the queues, the journal or the event
    /// backup (<see cref="TestEvents"/>). Only while the window has a Debug page.
    /// </summary>
    private void StartTestEvents()
    {
        if (_testEvents is not null || _notices is null)
            return;

        _testEvents = new TestEvents(
            debugMode: true,
            _clock,
            _notices,
            _popUps,
            // The instance the panel shows, where the overlay's loop puts a test event. With
            // several VRChat clients running that is not always the main one's.
            () => _overlay?.ShownInstance ?? CurrentInstance,
            live => _overlay?.TakeTestEvent(live) == true,
            alert => ((IOverlayListener)this).AlertShown(alert),
            version => _updatePrompt?.ShowTest(version),
            ShowTestUpdateTrouble);
    }

    /// <summary>
    /// The Debug page's made-up failed update: the red line and buttons in the sidebar and the
    /// pop-up, or null to take them away. A real failure that is up is never replaced or cleared.
    /// </summary>
    private void ShowTestUpdateTrouble(UpdateTrouble? trouble)
    {
        if (_state is not { } state || state.UpdateTrouble is { IsTest: false })
            return;

        state.UpdateTrouble = trouble;
        if (trouble is not null)
            _updatePrompt?.ShowFailed(trouble.Line);
    }

    /// <summary>What the Debug page needs besides its row in the window, when it is switched on mid-run.</summary>
    private void StartDebugPage()
    {
        StartTestEvents();

        if (_overlayHost is null)
            return;

        // Keeping a frame draws at once, headset or no headset, so a graphics card can throw here
        // as it can while the panel is built.
        try
        {
            _overlayHost.KeepLastFrame = true;
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            OverlayFailed(ex);
        }
    }

    /// <summary>
    /// Undoes what only the Debug page could have set going: a test run, its windows, the test
    /// update card, made-up rows and a test alert on the main panel, a pinned sample and the kept
    /// picture. With no headset the panel's next look gives the graphics device back.
    /// </summary>
    private void StopDebugPage()
    {
        _testRunStop.Cancel();
        _testRunStop = new CancellationTokenSource();
        _testEvents = null;
        ShowTestUpdateTrouble(null);

        _preview?.Close();
        _escapeBubble?.Close();

        // Later on the test update card closes it and puts back a real one it had replaced. Only
        // while the card showing is the test one: a real question is never answered from here.
        if (_updatePrompt is { } prompt && _popUps?.Current().Any(TestEvents.IsTestUpdateCard) is true)
        {
            _ = prompt.AnsweredAsync(UpdatePrompt.CardId, false);
        }

        _overlay?.ForgetTestEvents();

        // The live screen first, while the picture is still kept. That draws, so a graphics card
        // can throw here as well; a panel that failed is put away, and there is no picture to drop.
        try
        {
            PinOverlaySample(null);
        }
        catch (Exception ex) when (PanelRetries.IsPanelFailure(ex))
        {
            OverlayFailed(ex);
        }

        if (_overlayHost is not null)
            _overlayHost.KeepLastFrame = false;
    }

    /// <summary>The Debug page's Send: one test event. Does nothing while the window has no Debug page.</summary>
    private void SendTestEvent(TestEvent test)
    {
        if (_testEvents?.Send(test) == true)
            Log.Information("Debug page: sent a test event, {Kind}", test.Kind);
    }

    /// <summary>The Debug page's Send a run: a join, a flagged join, an avatar change and a leave, a few seconds apart.</summary>
    private void SendTestRun(TestEvent from)
    {
        if (_testEvents is not { IsOn: true })
            return;

        // This run's own: switching the Debug page off cancels it, even if it is back on before
        // the next step.
        var stop = _testRunStop.Token;

        _ = CrashGuard.RunAsync("sending test events", async () =>
        {
            var steps = TestEvents.Run(from);
            for (var i = 0; i < steps.Count; i++)
            {
                if (i > 0)
                    await Task.Delay(TestEvents.RunGap, stop);

                SendTestEvent(steps[i]);
            }
        });
    }

    private void TogglePause(string serverId)
    {
        if (_state?.Connections.FirstOrDefault(c => c.ServerId == serverId) is not { } connection)
            return;

        // Immediate. Pausing stops Modbot observing what you do from now on; it does not save it
        // up to report when you resume.
        connection.IsPaused = !connection.IsPaused;
        Render();
    }

    private void Unpair(string serverId)
    {
        if (_state is null || _pairing is null)
            return;

        // Removed from this machine before this returns; the server is asked once, in the
        // background, to revoke the device too. Its answer changes nothing here, so it only goes
        // to the log.
        var removed = _pairing.UnpairAsync(serverId);
        Disconnect(serverId);
        _state.UnusablePairings.RemoveAll(p => p.ServerId == serverId);

        // "Paired with ..." must not outlive the pairing: with the last server gone it would sit on
        // the pairing card. A pairing still under way, or one that failed, keeps its line.
        if (_state.LastPairing is { Kind: PairingNoticeKind.Succeeded })
            _state.LastPairing = null;

        ChatPairingChanged();
        Render();

        _ = removed.ContinueWith(
            unpaired =>
            {
                if (unpaired.IsFaulted)
                    Log.Warning(unpaired.Exception, "Unpairing {Server} hit a problem", serverId);
                else if (unpaired.IsCompletedSuccessfully && unpaired.Result)
                    Log.Information("Unpaired {Server}; it revoked this device", serverId);
                else
                    Log.Information("Unpaired {Server} on this machine; it did not confirm revoking this device", serverId);
            },
            TaskScheduler.Default);
    }

    /// <summary>
    /// Takes one server out of the reporting loop: its connection, its queue file and its place in
    /// the overlay all go together, so nothing of that group's data is left behind.
    /// </summary>
    private void Disconnect(string serverId)
    {
        if (_state is null)
            return;

        _overlay?.Remove(serverId);

        if (_state.Connections.FirstOrDefault(c => c.ServerId == serverId) is { } connection)
        {
            _state.Connections.Remove(connection);

            if (_engine is not null && _buffers.TryGetValue(serverId, out var buffer))
                _engine.Remove(connection, buffer);

            _buffers.Remove(serverId);
        }
    }

    /// <summary>
    /// Pairs from a pairing link or a pasted token, and says how it went in the pairing card.
    /// </summary>
    /// <remarks>
    /// The same path whichever way the token arrived, and one request per token — a link is
    /// single-use, so nothing here retries. Pairing a server this client already has replaces the
    /// old pairing rather than adding a second one: the new token is the one the operator just
    /// issued, and two connections to one server would report everything twice.
    /// </remarks>
    private async Task<PairingAttemptResult> PairAsync(string linkOrToken)
    {
        if (_pairing is null || _state is null)
            return new PairingAttemptResult(false, "Not ready yet.");

        _state.LastPairing = new PairingNotice(PairingNoticeKind.Working, "Pairing…");
        Render();

        var result = await _pairing.PairAsync(linkOrToken);

        // A server paired mid-session starts being reported to and becomes visible to the overlay
        // immediately, so a moderator who pairs while already standing in that group's instance
        // does not have to restart to be covered or to see its roster.
        if (result is { Succeeded: true, Pairing: { } pairing })
        {
            Disconnect(pairing.ServerId);
            _state.UnusablePairings.RemoveAll(p => p.ServerId == pairing.ServerId);
            Connect(pairing);
            _overlay?.Add(pairing, pairing.OverlayLabel);
            ChatPairingChanged();
        }

        _state.LastPairing = new PairingNotice(
            result.Succeeded ? PairingNoticeKind.Succeeded : PairingNoticeKind.Failed,
            result.Message);
        Render();

        return result;
    }

    /// <summary>
    /// Opens the pairing page in the moderator's browser.
    /// </summary>
    /// <remarks>
    /// Through the UI toolkit's own "open this link" facility, which hands the address to Windows
    /// the same way clicking a link in any program does. The client does not start, inspect or
    /// attach to any process itself. If Windows cannot open a browser, the address is shown so the
    /// moderator can type it.
    /// </remarks>
    private async Task OpenPairingPageAsync()
    {
        if (_state is null)
            return;

        var page = _state.Settings.PairingPage;
        var opened = await Window.Launcher.LaunchUriAsync(page);

        _state.LastPairing = opened
            ? new PairingNotice(
                PairingNoticeKind.Working,
                "Your browser is open. Sign in there, press \"Open in Modbot\", and come back here.")
            : new PairingNotice(
                PairingNoticeKind.Failed,
                $"Could not open your browser. Open {page} yourself, sign in, and press \"Open in Modbot\" "
                + "— or copy the pairing token from that page and paste it below.");
        Render();
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First, before the log or the single-instance check: the installer starts this exe with
        // a flag while installing, updating or uninstalling, and this does what the flag asks and
        // exits. An ordinary start comes straight back.
        Updates.RunInstallerHooks(args);

        // Windows starts a fresh copy of this program to deliver a modbot-companion:// link. The
        // link is the first argument that looks like one; anything else on the command line is
        // Avalonia's business.
        var link = args.FirstOrDefault(PairingToken.LooksLikeLink);

        // One of those links is not a pairing link: it is this program asking Windows to start a
        // fresh copy of itself for the Restart button. That copy waits for the one
        // that is quitting instead of handing it anything (CompanionRestart).
        var restarting = CompanionRestart.IsRestartLink(link);
        if (restarting)
            link = null;

        var startHidden = StartWithWindows.StartsHidden(args);

        // Where everything this copy keeps goes: %APPDATA%\Modbot, or the folder MODBOT_DATA_FOLDER
        // names for a test copy. Before the log, because the log goes there too. A test copy
        // pointed at the real folder is refused before it has touched anything.
        var choice = DataFolder.Choose(
            Environment.GetEnvironmentVariable,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        if (choice.Folder is not { } data)
        {
            RefusedStart.Tell(choice.Refusal ?? "Modbot cannot start with this data folder.");
            return 2;
        }

        ModbotCompanionApp.Data = data;

        CompanionLog.Start(data.Path);
        CrashGuard.Install();

        if (data.IsTestCopy)
            Log.Information("Test copy: everything is kept in {Folder} ({Variable})", data.Path, DataFolder.Variable);

        // One running copy per Windows account, under Local\ so two people signed in to the same PC
        // each get their own. A test copy's lock and pipe are named after its folder, so it never
        // hands anything to the installed copy or takes anything from it.
        using var single = new Mutex(initiallyOwned: true, data.SingleInstanceName, out var firstCopy);

        // Started to replace a copy that is on its way out: wait for it to go rather than handing
        // it a message and leaving. Its exit frees both the single-copy lock and the pairing link
        // inbox's pipe, and this copy needs both.
        if (!firstCopy && restarting)
        {
            Log.Information("Started to replace the copy that is quitting; waiting for it to go");
            firstCopy = CompanionRestart.WaitForTheOldCopyToGo(single);

            if (!firstCopy)
                Log.Warning("The copy that was quitting is still running; leaving it alone");
        }

        if (!firstCopy)
        {
            // Windows starting a second copy at sign-in wants nothing from the first one.
            if (startHidden && link is null)
                return 0;

            Log.Information("Another copy of the companion is running; handing it {What} and leaving",
                link is null ? "a request to show its window" : "the pairing link");
            // Another copy owns the tray icon and the log. Hand it the link -- or, with no link,
            // ask it to show its window, which is what somebody double-clicking the icon again
            // wanted -- and leave. A few tries, because the other copy may still be starting.
            // Before the message, not after: Windows only lets whoever holds the foreground give
            // it away, and for this moment that is this copy, because the moderator just started
            // it. Without this the running copy calls Activate(), Windows declines, and the window
            // comes back behind whatever was in front of it (Foreground).
            Foreground.LetTheRunningCopyComeForward();

            var message = link ?? CompanionHost.ShowCommand;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (PairingLinkInbox.TrySendAsync(message, data.PipeName, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult())
                    break;
            }

            return 0;
        }

        // Only the copy that will own the tray icon installs a waiting update, and only here,
        // before the window exists: nothing is being recorded yet, so the restart costs nothing,
        // and a second copy started by a browser link never swaps the files under the first. A test
        // copy installs nothing.
        if (!data.IsTestCopy)
            ModbotCompanionApp.StartVerdict = Updates.InstallDownloadedUpdate(args, UpdateRecordFile.In(data.Path), new SystemModbotClock());

        ModbotCompanionApp.StartupMessage = link;
        ModbotCompanionApp.StartHidden = startHidden && link is null;

        try
        {
            OverlayHost.ConfigureAvalonia<ModbotCompanionApp>()
                .UsePlatformDetect()
                .ConfigureFonts(Brand.RegisterFonts)
                .StartWithClassicDesktopLifetime(args);

            // Quit on purpose: a version opened and closed again within the minute did not fail to start.
            if (!data.IsTestCopy)
                Updates.AfterCleanExit(UpdateRecordFile.In(data.Path));
        }
        catch (Exception ex)
        {
            // Reported here, once, rather than rethrown into the runtime's own crash dialog: the
            // moderator gets one box that names the log file, not two that name nothing.
            CrashGuard.Report(ex, "while starting", fatal: true);
            return 1;
        }
        finally
        {
            Log.Information("Modbot Companion exiting");
            CompanionLog.Stop();
        }

        return 0;
    }
}
