using System.Net;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Modbot.Companion.App;
using Modbot.Companion.App.Feedback;
using Modbot.Companion.Clips;
using Modbot.Companion.Credits;
using Modbot.Companion.Dictation;
using Modbot.Companion.Feedback;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Journal;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pairing;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.Companion.Startup;
using Modbot.Companion.Talk;
using Modbot.Companion.Voice;

namespace Modbot.UiBoard;

internal static partial class Surfaces
{
    /// <summary>How tall the main window is made for the whole Alerts tile: the page, with little left under it.</summary>
    private const double AlertsPageHeight = 2000;

    /// <summary>How tall the main window is made for the whole Settings tile: the page, with little left under it.</summary>
    private const double SettingsPageHeight = 1480;

    /// <summary>How tall the main window is made for the Overlay page, which scrolls at the usual height: the page, with room for the
    /// Headset card's longest status and problem lines.</summary>
    private const double OverlayWindowHeight = 1620;

    /// <summary>How tall the main window is made for the whole Debug tile: the usual height, which the page fits.</summary>
    private const double DebugPageHeight = 660;

    /// <summary>Where each card was in the last draw of a whole-page picture, by tile id; the board writes it beside the picture.</summary>
    public static Dictionary<string, IReadOnlyList<CardSpot>> PageCards { get; } = [];

    /// <summary>
    /// A hash of each main-window picture of the last draw, by tile id, with the sidebar painted over. The sidebar is a change
    /// area of its own (the Sidebar row), so a page's Changed mark compares this and not the whole picture. The board stores it
    /// in the manifest beside the picture's own hash.
    /// </summary>
    public static Dictionary<string, string> PageWithoutSidebar { get; } = [];

    /// <summary>
    /// Adds what draws the companion app's tiles of <see cref="Names"/> and their switch positions: the real main window, shown
    /// offscreen on a made-up snapshot with every action doing nothing, and photographed. A page is
    /// the window as it opens (900 by 660); Alerts, Overlay, Settings and Debug show the whole page, with its card marks.
    /// </summary>
    private static void AddCompanion(Dictionary<string, Func<RenderTargetBitmap>> draws, Dictionary<string, Func<RenderTargetBitmap>> states)
    {
        // The tiles with switches: each one's window on a given snapshot, so a position draws the same window on a changed one.
        var pages = new Dictionary<string, Func<CompanionAppSnapshot, MainWindow>>
        {
            ["companion-servers"] = snapshot => MainWindowOn(null, snapshot: snapshot),

            // The Sidebar tile's window is the Servers page too; only the sidebar's column of it is kept (Picture).
            [SidebarTile] = snapshot => MainWindowOn(null, snapshot: snapshot),
        };

        Func<CompanionAppSnapshot, MainWindow> PageOf(string key) => pages[TileOf(key)];

        // What a position's window is photographed as: the whole window, or for the Sidebar tile only its sidebar's column.
        RenderTargetBitmap Picture(string key, MainWindow window)
            => TileOf(key) == SidebarTile ? SidebarOf(window) : Photo(TileOf(key), window);

        // A position that is its tile's page with the made-up snapshot changed.
        void State(string key, Func<CompanionAppSnapshot, CompanionAppSnapshot> change)
        {
            var page = PageOf(key);
            states.Add(key, () => Picture(key, page(change(MadeUpSnapshot()))));
        }

        // A position that is a window the page opens, which holds the page up until it is closed.
        void Opened(string key, Func<Window> open, bool modal = true)
        {
            var page = PageOf(key);
            states.Add(key, () => PhotoOver(TileOf(key), page(MadeUpSnapshot()), open, modal));
        }

        // A position that is the Servers page after something is done in its window: a button pressed, a line said.
        void Done(
            string key,
            Func<CompanionAppSnapshot, CompanionAppSnapshot> change,
            Action<MainWindow> act,
            MainWindowActions? actions = null,
            FeedbackCard? feedback = null)
            => states.Add(key, () =>
            {
                var window = MainWindowOn(null, snapshot: change(MadeUpSnapshot()), actions: actions, feedback: feedback);
                act(window);
                // Let the line that was said or the button that changed be laid out before the window is photographed.
                Settle(window);
                return Picture(key, window);
            });

        // A position that is the sidebar with its Feedback button in another state.
        void Feedback(string key, FeedbackCard card)
            => states.Add(key, () => Picture(key, MainWindowOn(null, feedback: card)));

        draws["companion-servers"] = () => Photo("companion-servers", pages["companion-servers"](MadeUpSnapshot()));

        // Server states: the three cards, each in a state the app can put it in (its sentences are CompanionWords.ServerDetail).
        State("companion-servers/state/queue", s => s with
        {
            Servers =
            [
                ServerIn(s.Servers[0], ConnectionState.Healthy, 37),
                ServerIn(s.Servers[1], ConnectionState.Waiting, 0),
                ServerIn(s.Servers[2], ConnectionState.Healthy, 0),
            ],
        });
        State("companion-servers/state/stopped", s => s with
        {
            Servers =
            [
                ServerIn(s.Servers[0], ConnectionState.Stopped, 0),
                ServerIn(s.Servers[1], ConnectionState.NeedsRenegotiation, 0),
                ServerIn(s.Servers[2], ConnectionState.Healthy, 0),
            ],
        });

        // Group pictures: made-up pictures handed over a made-up connection, so the cards and the sidebar show them.
        states.Add("companion-servers/pictures/pictures", () => Photo("companion-servers", MainWindowOn(null, pictures: true)));

        State("companion-servers/servers/one", s => s with { Servers = [s.Servers[0]] });
        State("companion-servers/servers/none", s => s with { Servers = [] });

        // The pairing line: the app's own words (Program.cs PairAsync and OpenPairingPageAsync, PairingCoordinator.cs).
        State("companion-servers/pairing/working", s => s with { LastPairing = new PairingNotice(PairingNoticeKind.Working, "Pairing…") });
        State("companion-servers/pairing/browser", s => s with
        {
            LastPairing = new PairingNotice(
                PairingNoticeKind.Working,
                "Your browser is open. Sign in there, press \"Open in Modbot\", and come back here."),
        });
        State("companion-servers/pairing/paired", s => s with
        {
            LastPairing = new PairingNotice(
                PairingNoticeKind.Succeeded,
                $"Paired with {StripServer}. Modbot will report presence for that group's instances and nothing else."),
        });
        State("companion-servers/pairing/expired", s => s with
        {
            LastPairing = new PairingNotice(
                PairingNoticeKind.Failed,
                "This pairing link has expired or was already used. Pairing links work once, for a "
                + "few minutes — open the pairing page again and use the new one."),
        });
        State("companion-servers/pairing/nobrowser", s => s with
        {
            LastPairing = new PairingNotice(
                PairingNoticeKind.Failed,
                $"Could not open your browser. Open {CompanionSettings.DefaultPairingPage} yourself, sign in, and press \"Open in Modbot\" "
                + "— or copy the pairing token from that page and paste it below."),
        });

        // The warning strips: one strip at a time, above the page (the words are CompanionWords). The base shows none.
        State("companion-servers/listening/waiting", s => s with { Warnings = [CompanionWords.Listening(heardName: false, "Modbot")] });
        State("companion-servers/listening/heard", s => s with { Warnings = [CompanionWords.Listening(heardName: true, "Modbot")] });
        // The fault is what the app writes: the exception's type and message (Program.cs, where ReadingFault is set).
        State("companion-servers/log/failed", s => s with
        {
            Warnings = [CompanionWords.ReadingFailed("IOException: The process cannot access the file 'output_log_2026-12-05_20-14-03.txt' because it is being used by another process.")],
        });
        State("companion-servers/log/notunderstood", s => s with { Warnings = [CompanionWords.LogNotUnderstood()] });
        State("companion-servers/serverproblem/undecryptable", s => s with
        {
            Warnings = [CompanionWords.UnusablePairing(PairingFault.TokenUndecryptable, StripServer)],
        });
        State("companion-servers/serverproblem/unreadable", s => s with
        {
            Warnings = [CompanionWords.UnusablePairing(PairingFault.Unreadable, StripServer)],
        });
        State("companion-servers/serverproblem/rejected", s => s with { Warnings = [CompanionWords.ServerStopped(StripServer)] });
        State("companion-servers/serverwarning/upgraded", s => s with { Warnings = [CompanionWords.ServerUpgradedPast(StripServer)] });
        State("companion-servers/serverwarning/refused", s => s with { Warnings = [CompanionWords.EventsRefused(StripServer, 3)] });
        // Clips on, on a Windows too old to record a program's sound: the strip the host adds to the warnings.
        State("companion-servers/clipsound/old", s => s with
        {
            Clips = s.ClipsOrNone with { SoundSupported = false },
            Warnings = [CompanionWords.ClipsHaveNoSound()],
        });

        // The sidebar's health line.
        State("companion-sidebar/health/idle", s => s with { LogStatus = LogHealthStatus.Idle });
        State("companion-sidebar/health/notunderstood", s => s with { LogStatus = LogHealthStatus.NotUnderstood });

        // The update line and its buttons (MainWindow.Version.cs): what the snapshot says, or what a press of a button comes to.
        // The base has no update. A downloaded one is the line and the Restart to update button in the sidebar, and also the strip above
        // the page, which the app's host adds to the warnings (CompanionAppState.Warnings). The sidebar's crop shows the first; the
        // Servers page's strip switch shows the second. The strip's words are the same while the button is armed, restarting or
        // failed (MainWindow.RenderWarnings builds it from the warnings alone), so it has no position for them.
        static CompanionAppSnapshot Ready(CompanionAppSnapshot s)
            => s with { UpdateReady = UpdateVersion, Warnings = [CompanionWords.UpdateReady(UpdateVersion)] };

        State("companion-sidebar/update/ready", Ready);
        State("companion-servers/update/ready", Ready);
        State("companion-sidebar/update/check", s => s with { CanCheckForUpdates = true });
        Done("companion-sidebar/update/checking", s => s with { CanCheckForUpdates = true },
            window => Press(window, "Check for updates"),
            MainWindowActions.None with { CheckForUpdatesAsync = () => new TaskCompletionSource<UpdateCheckOutcome>().Task });
        Done("companion-sidebar/update/uptodate", s => s with { CanCheckForUpdates = true },
            window => Press(window, "Check for updates"),
            MainWindowActions.None with { CheckForUpdatesAsync = () => Task.FromResult(UpdateCheckOutcome.UpToDate) });
        Done("companion-sidebar/update/failed", s => s with { CanCheckForUpdates = true },
            window => Press(window, "Check for updates"),
            MainWindowActions.None with { CheckForUpdatesAsync = () => Task.FromResult(UpdateCheckOutcome.Failed) });
        State("companion-sidebar/update/downloading", s => s with { CanCheckForUpdates = true, UpdateFound = UpdateVersion });
        Done("companion-sidebar/update/armed", Ready, window => Press(window, "Restart to update"));
        Done("companion-sidebar/update/restarting", Ready,
            window =>
            {
                Press(window, "Restart to update");
                Press(window, "Restart now");
            },
            MainWindowActions.None with { RestartAsync = () => new TaskCompletionSource<bool>().Task });
        Done("companion-sidebar/update/restartfailed", Ready,
            window =>
            {
                Press(window, "Restart to update");
                Press(window, "Restart now");
            });

        // The Feedback button.
        Feedback("companion-sidebar/feedback/hidden", FeedbackCard.Off);
        Feedback("companion-sidebar/feedback/sent", new FeedbackCard(FeedbackState.Idle, Notice: FeedbackController.Sent));
        Feedback("companion-sidebar/feedback/nothing", new FeedbackCard(FeedbackState.Idle, Notice: DictationController.NothingHeard));
        Feedback("companion-sidebar/feedback/starting", new FeedbackCard(FeedbackState.Starting));
        Feedback("companion-sidebar/feedback/listening", new FeedbackCard(FeedbackState.Listening, Level: 5));
        Feedback("companion-sidebar/feedback/writing", new FeedbackCard(FeedbackState.Writing));
        Feedback("companion-sidebar/feedback/tidying", new FeedbackCard(FeedbackState.Tidying));
        Feedback("companion-sidebar/feedback/sending", new FeedbackCard(FeedbackState.Sending));
        Feedback("companion-sidebar/feedback/preparing", new FeedbackCard(FeedbackState.Preparing, Percent: 40));

        // Crash details: the first is a press of the button with nothing to copy. The other two lines need a clipboard, which a
        // window with no screen has none of, so the window is told to say them (the same words as MainWindow.Crash.cs).
        Done("companion-sidebar/crash/empty", s => s, window => Press(window, "Copy crash details"));
        Done("companion-sidebar/crash/clipboard", s => s, window => window.SayAboutCrashDetails("Could not reach the clipboard"));
        Done("companion-sidebar/crash/copied", s => s, window => window.SayAboutCrashDetails("Copied"));

        // The foot's own Restart: pressed once it asks again, then it goes, or fails (MainWindow.Notifications.cs).
        Done("companion-sidebar/restart/armed", s => s, window => Press(window, "Restart"));
        Done("companion-sidebar/restart/restarting", s => s,
            window =>
            {
                Press(window, "Restart");
                Press(window, "Restart now");
            },
            MainWindowActions.None with { RestartAsync = () => new TaskCompletionSource<bool>().Task });
        Done("companion-sidebar/restart/failed", s => s,
            window =>
            {
                Press(window, "Restart");
                Press(window, "Restart now");
            });

        State("companion-sidebar/debug/shown", s => s with { DebugPage = true });
        Opened("companion-servers/window/quit", () => new QuitWindow());

        // The feedback draft: a window of its own that does not hold the page up. Its words are made up; the problem line is the one
        // the app says when a send fails (HttpFeedbackClient.CouldNotSend).
        FeedbackDraftWindow Draft(string? kind, string details, string? problem = null, bool sending = false)
        {
            var window = new FeedbackDraftWindow(new FeedbackDraft(kind, kind is null ? null : "Sample title", details, Tidied: false), () => { }, (_, _, _) => { });
            window.ShowProblem(problem);
            window.SetSending(sending);

            // The app centres it on the screen. Headless, the screen is bigger than the page picture, so it is put in the middle of the
            // page instead (460 wide, 900 across).
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(220, 110);
            return window;
        }

        const string SampleDetails = "Sample details of what was said out loud.";
        Opened("companion-servers/window/draftnokind", () => Draft(null, ""), modal: false);
        Opened("companion-servers/window/draftbug", () => Draft(FeedbackKinds.Bug, SampleDetails), modal: false);
        Opened("companion-servers/window/draftidea", () => Draft(FeedbackKinds.Idea, SampleDetails), modal: false);
        Opened("companion-servers/window/draftchange", () => Draft(FeedbackKinds.Change, SampleDetails), modal: false);
        Opened("companion-servers/window/draftnodetails", () => Draft(FeedbackKinds.Bug, ""), modal: false);
        Opened("companion-servers/window/draftproblem", () => Draft(FeedbackKinds.Bug, SampleDetails, HttpFeedbackClient.CouldNotSend), modal: false);
        Opened("companion-servers/window/draftsending", () => Draft(FeedbackKinds.Bug, SampleDetails, sending: true), modal: false);

        // The palette and the sheet of keys are not windows but a layer of the main window (MainWindow.Keyboard.cs), so they are
        // drawn after the keys that open them. "this page" lists only the palette's own group for the page (PageActions) and the keys
        // listed for it. The words "zebra" and "audit" are whatever a person might type.
        Done("companion-servers/window/palette", s => s, window => OpenPalette(window));
        Done("companion-servers/window/typed", s => s, window => OpenPalette(window, "audit"));
        Done("companion-servers/window/nothing", s => s, window => OpenPalette(window, "zebra"));
        Done("companion-servers/window/thispage", s => s, window => OpenPalette(window, "this page"));
        Done("companion-servers/window/shortcuts", s => s, OpenSheet);

        draws["companion-audit-log"] = () => Photo("companion-audit-log", MainWindowOn("Audit Log"));
        // The sidebar's column alone, with the Servers page open. Every change of the sidebar is a position of this tile, and its picture
        // keeps no hash of the page (the pages' Changed mark leaves the sidebar out, so this is where it shows).
        draws[SidebarTile] = () => SidebarOf(pages[SidebarTile](MadeUpSnapshot()));
        // The sidebar on a page that lists its sections in it.
        states.Add($"{SidebarTile}/page/alerts", () => SidebarOf(MainWindowOn("Alerts")));
        // The whole Alerts page in one piece.
        draws["companion-alerts"] = () => WholePage("companion-alerts", "Alerts", AlertsPageHeight);
        // The Overlay page scrolls, so its window is made tall enough to show the whole page.
        draws["companion-overlay"] = () => WholePage("companion-overlay", "Overlay", OverlayWindowHeight);
        draws["companion-log"] = () => Photo("companion-log", MainWindowOn("VRChat log"));
        // The whole Settings page in one piece, so its section headings show.
        draws["companion-settings"] = () => WholePage("companion-settings", "Settings", SettingsPageHeight);

        // The Where you stand section (MainWindow.Standing.cs) shows only when a paired server has said where the owner stands, so its
        // tile is the Settings page with the first server's standing given (StandingFor). Its positions are the ways the test clip cross reads.
        MainWindowActions Standing(Modbot.Shared.Standing.Standing standing)
            => MainWindowActions.None with { StandingFor = id => id == "srv_sample_1" ? standing : null };

        draws["companion-standing"] = () => WholePage(
            "companion-standing", "Settings", SettingsPageHeight, actions: Standing(Samples.SampleStanding(false)));
        states.Add("companion-standing/test/failed", () => WholePage(
            "companion-standing", "Settings", SettingsPageHeight, actions: Standing(Samples.SampleStanding(true))));
        states.Add("companion-standing/test/ready", () => WholePage(
            "companion-standing", "Settings", SettingsPageHeight, actions: Standing(Samples.ReadyStanding())));
        // The Check my setup page with an answer on it (MainWindow.Setup.cs). The base is every part passed.
        draws["companion-setup"] = () => Photo(
            "companion-setup",
            MainWindowOn(SetupCheck.Title, snapshot: MadeUpSnapshot() with { Setup = SetupFound() }));
        // The Debug page is in the sidebar only while its switch is on.
        draws["companion-debug"] = () => WholePage("companion-debug", "Debug", DebugPageHeight, MadeUpSnapshot() with { DebugPage = true });
        draws["companion-credits"] = () => Photo("companion-credits", MainWindowOn("Credits"));

        // A position that is another page of the window: its sidebar row pressed, then something done on it, then photographed.
        void OnPage(
            string key,
            string row,
            Func<CompanionAppSnapshot, CompanionAppSnapshot> change,
            Action<MainWindow>? act = null,
            double? height = null,
            bool pictures = false)
            => states.Add(key, () =>
            {
                var window = MainWindowOn(row, height, change(MadeUpSnapshot()), pictures: pictures);
                act?.Invoke(window);
                Settle(window);
                return Photo(TileOf(key), window);
            });

        // A position that is a whole page with the made-up snapshot changed, drawn at the base picture's height with its card marks.
        // With act, something is done in its window first, as OnPage does: a button pressed.
        void OnWholePage(string key, string page, double height, Func<CompanionAppSnapshot, CompanionAppSnapshot> change, Action<MainWindow>? act = null)
            => states.Add(key, () => WholePage(TileOf(key), page, height, change(MadeUpSnapshot()), act));

        // The Voice card (MainWindow.cs RefreshVoiceControls). The line under Test is the app's own: ready, no output, not downloaded,
        // how far a download is, or why it failed. Every state is the voice the host reports (VoiceHost.Status).
        void VoiceIs(string position, Func<VoiceStatus, VoiceStatus> change)
            => OnWholePage($"companion-alerts/voice/{position}", "Alerts", AlertsPageHeight, s => s with { Voice = change(ReadyVoice) });

        VoiceIs("off", v => v with { Settings = v.Settings with { On = false } });
        // A PC with no way to play sound, and the voice not asked for: how the page looks before the host has said anything.
        VoiceIs("nooutput", _ => VoiceStatus.None);
        VoiceIs("notdownloaded", v => v with { Settings = v.Settings with { On = false }, State = VoiceState.NotDownloaded });
        VoiceIs("downloading", v => v with { State = VoiceState.Downloading, DownloadProgress = 0.42 });
        VoiceIs("replacing", v => v with { State = VoiceState.Replacing, DownloadProgress = 0.15 });
        // The words VoiceHost.cs gives a download that answered with an error (its Unreachable outcome and the address's reply).
        VoiceIs("failed", v => v with { State = VoiceState.Failed, Problem = "The voice could not be downloaded. The address answered 404." });
        VoiceIs("failednotext", v => v with { State = VoiceState.Failed });
        // A device that was chosen and is not plugged in: the list adds it as "Not connected" and shows it chosen.
        VoiceIs("notconnected", v => v with { Settings = v.Settings with { OutputDeviceId = "sample-unplugged" } });

        // The Sound card (MainWindow.Notifications.cs). A file somebody typed in the box, and the red line under it when the app could
        // not use it: the sentences are SoundFile.cs's own, which the host puts in SoundProblem.
        void SoundIs(string position, string? file, string? problem, bool on = true)
            => OnWholePage($"companion-alerts/sound/{position}", "Alerts", AlertsPageHeight, s => s with
            {
                Notifications = NotificationSettings.Default with { Bleep = on, Sound = file },
                SoundProblem = problem,
            });

        SoundIs("off", null, null, on: false);
        SoundIs("file", SoundPath("bell.wav"), null);
        SoundIs("nofile", SoundPath("bell.wav"), $"There is no file at {SoundPath("bell.wav")}.");
        SoundIs("notwav", SoundPath("bell.mp3"), "bell.mp3 is not a WAV file.");
        SoundIs("toobig", SoundPath("long-song.wav"), "long-song.wav is too big to use as a sound.");

        // The Buzz card (MainWindow.Notifications.cs): the strength slider at each end. Medium is the made-up snapshot's own.
        void BuzzIs(string position, int strength)
            => OnWholePage($"companion-alerts/buzz/{position}", "Alerts", AlertsPageHeight, s => s with
            {
                Notifications = NotificationSettings.Default with { BuzzStrength = strength },
            });

        BuzzIs("none", 0);
        BuzzIs("full", NotificationSettings.MaxBuzzStrength);

        // The Pop-ups card's pill, which says how the headset's pop-ups stand (MainWindow.SteamVrStatus.cs StatePill). The states are the
        // words Program.cs DescribeNotifyOverlay gives; the sentence under the switch shows only for Could not start, and is the
        // retry counter's own (PanelRetries.Status, with one of the short reasons PanelRetries.ShortReason gives).
        void PopUpsAre(string position, bool on, string state, string detail = "")
            => OnWholePage($"companion-alerts/popups/{position}", "Alerts", AlertsPageHeight, s => s with
            {
                NotifyOverlay = NotifyOverlayStatus.None with
                {
                    State = state,
                    Detail = detail,
                    Settings = NotifyOverlaySettings.Default with { On = on },
                },
            });

        PopUpsAre("off", false, "attached");
        PopUpsAre("notrunning", true, "SteamVR not running");
        PopUpsAre("nosteamvr", true, "SteamVR not installed");
        PopUpsAre("refused", true, "refused");
        PopUpsAre("couldnotstart", true, OverlayStatus.CouldNotStartState, "Could not start: the graphics card ran out of memory.");

        // A pop-up panel somebody moved by hand is on no spot, so none of the six is lit.
        OnWholePage("companion-alerts/spots/notlit", "Alerts", AlertsPageHeight, s => s with
        {
            NotifyOverlay = s.NotifyOverlayOrNone with { Settings = NotifyOverlaySettings.Default with { Placed = new OverlayPose(0.2f, -0.1f, -1f) } },
        });

        // The Overlay page, which draws at OverlayWindowHeight like its base picture. Something is done in its window first, where
        // a person would press a button.
        void OverlayIs(string key, Func<CompanionAppSnapshot, CompanionAppSnapshot> change, Action<MainWindow>? act = null)
            => OnWholePage($"companion-overlay/{key}", "Overlay", OverlayWindowHeight, change, act);

        void HeadsetIs(string key, Func<OverlayStatus, OverlayStatus> change)
            => OverlayIs(key, s => s with { Overlay = change(s.OverlayOrNone) });

        // The Headset card's pill and the sentence under it (MainWindow.OverlayPage.cs FillHeadsetStatus). The states and sentences
        // are the host's own (Program.cs DescribeOverlay; OpenVrSession.cs for the sentences).
        HeadsetIs("status/off", _ => OverlayStatus.Off);
        HeadsetIs("status/notrunning", o => o with { Attached = false, State = "SteamVR not running", Detail = "SteamVR is not running." });
        HeadsetIs("status/notinstalled", o => o with { Attached = false, State = "SteamVR not installed", Detail = "SteamVR is not installed on this PC." });
        HeadsetIs("status/notsetup", _ => OverlayStatus.None);
        HeadsetIs("status/refused", o => o with { Attached = false, State = "refused", Detail = "SteamVR answered Init_InstallationNotFound." });
        HeadsetIs("status/couldnotstart", _ => OverlayStatus.CouldNotStart("Could not start: the graphics card ran out of memory."));

        // The Problem line while the panel is up: OverlayDriver.cs Health, with the group's name where it says the server.
        HeadsetIs("problem/rejected", o => o with
        {
            Problem = $"{Samples.Group} rejected this device. Reporting and lookups have stopped; if you were removed from that group's staff, this is expected.",
        });
        HeadsetIs("problem/unreachable", o => o with { Problem = $"Cannot reach {Samples.Group}. Showing what was last known." });

        // The Held in line (Program.cs DescribeOverlay: the hand the panel is carried in).
        HeadsetIs("held/left", o => o with { Holding = "left hand" });
        HeadsetIs("held/right", o => o with { Holding = "right hand" });

        // The Headset card's button and where the panel is fixed (MainWindow.cs ButtonPlaceChoices, ShortcutChoices, DirectionChoices,
        // PlacementControls). The choices are the settings the host reads, put in the snapshot as it reports them.
        OverlayIs("place/wrist", s => s with { OverlayButtonPlace = ButtonPlace.Wrist });
        OverlayIs("stick/off", s => s with { OverlayButtonShortcut = ButtonShortcut.Default with { Stick = ShortcutStick.Off } });
        OverlayIs("stick/left", s => s with { OverlayButtonShortcut = ButtonShortcut.Default with { Stick = ShortcutStick.Left } });
        OverlayIs("way/forward", s => s with { OverlayButtonShortcut = ButtonShortcut.Default with { Direction = StickDirection.Forward } });
        OverlayIs("way/left", s => s with { OverlayButtonShortcut = ButtonShortcut.Default with { Direction = StickDirection.Left } });
        OverlayIs("way/right", s => s with { OverlayButtonShortcut = ButtonShortcut.Default with { Direction = StickDirection.Right } });

        // Fixed to a wrist, the panel is the size and spot a wrist starts at (Program.cs AnchorOverlay); fixed to the room it is
        // left at a spot in the room, which its line gives in metres.
        OverlayPlacement OnWrist(OverlayAnchor hand)
            => OverlayPlacement.MainPanelDefault with { Anchor = hand, Offset = OverlayPlacement.WristOffset, Width = OverlayPlacement.WristWidth, Tall = 1f };

        HeadsetIs("fixed/leftwrist", o => o with { Placement = OnWrist(OverlayAnchor.LeftHand) });
        HeadsetIs("fixed/rightwrist", o => o with { Placement = OnWrist(OverlayAnchor.RightHand) });
        HeadsetIs("fixed/room", o => o with
        {
            Placement = OverlayPlacement.MainPanelDefault with { Anchor = OverlayAnchor.World, Offset = new OverlayPose(0.40f, 1.30f, -1.50f) },
        });

        // The Desktop card (MainWindow.DesktopOverlay.cs). A shortcut is set by pressing its button and then the keys, so waiting
        // is the button pressed. Escape gives up and a press with no Ctrl or Alt leaves the button waiting (CaptureShortcut), so
        // neither of those is a picture of its own.
        void DesktopIs(string key, Func<DesktopOverlayStatus, DesktopOverlayStatus> change, Action<MainWindow>? act = null)
            => OverlayIs(key, s => s with { DesktopOverlay = change(s.DesktopOverlay!) }, act);

        DesktopIs("shortcut/other", d => d with { Settings = d.Settings with { Shortcut = "mod+shift+f8" } });
        DesktopIs("shortcut/capturing", d => d, window => Press(window, KeyTokens.Describe(DesktopOverlaySettings.DefaultShortcut)));
        DesktopIs("dictate/set", d => d with { Settings = d.Settings with { DictateShortcut = "mod+alt+d" } });
        DesktopIs("dictate/capturing", d => d, window => Press(window, "Set keys"));

        // The red lines under a shortcut (DesktopOverlayStatus.Problem): the combination named is the one that was asked for.
        DesktopIs("line/taken", d => d with { Shortcut = ShortcutState.Taken });
        DesktopIs("line/notusable", d => d with { Shortcut = ShortcutState.NotUnderstood });
        DesktopIs("line/notwindows", d => d with { Shortcut = ShortcutState.NotOnThisSystem });
        DesktopIs("line/dictatetaken", d => d with
        {
            Settings = d.Settings with { DictateShortcut = "mod+alt+d" },
            DictateShortcut = ShortcutState.Taken,
        });

        // On with its window up, Open has nothing to do; off, nothing on the card can be pressed.
        DesktopIs("showing/showing", d => d with { Showing = true });
        DesktopIs("showing/off", d => d with { Settings = d.Settings with { On = false } });

        // The Settings page, drawn at SettingsPageHeight like its base picture. Something is done in its window first, where a
        // person would press a button.
        void SettingsAre(string key, Func<CompanionAppSnapshot, CompanionAppSnapshot> change, Action<MainWindow>? act = null)
            => OnWholePage($"companion-settings/{key}", "Settings", SettingsPageHeight, change, act);

        // The Start with Windows box shows only in an installed copy, and reads off when Windows' own Startup apps list has it
        // turned off, greyed (MainWindow.cs RefreshSettings; StartupState is Visible, On, TurnedOffInWindows).
        SettingsAre("startup/hidden", s => s with { Startup = StartupState.Hidden });
        SettingsAre("startup/on", s => s with { Startup = new StartupState(true, true, false) });
        SettingsAre("startup/turnedoff", s => s with { Startup = new StartupState(true, false, true) });

        // The Debug page box: on when somebody ticked it, and on and greyed while MODBOT_DEBUG_MODE keeps the page there.
        SettingsAre("debug/on", s => s with { DebugPage = true });
        SettingsAre("debug/kept", s => s with { DebugPage = true, DebugMode = true });

        // The Clips card (MainWindow.Clips.cs): the header's pill is the recorder's state (ClipRecordingRule.Decide); a machine that
        // cannot record also says why and greys the controls. Only Recording can press Clip.
        void ClipsAre(string key, Func<ClipsStatus, ClipsStatus> change)
            => SettingsAre(key, s => s with { Clips = change(s.ClipsOrNone) });

        ClipsAre("clips/off", c => c with { Settings = c.Settings with { On = false }, State = ClipRecordingState.Off });
        ClipsAre("clips/waiting", c => c with { State = ClipRecordingState.Waiting });
        ClipsAre("clips/nowindow", c => c with { State = ClipRecordingState.NoWindow });
        ClipsAre("clips/nothingyet", c => c with { State = ClipRecordingState.NothingRecordedYet });
        ClipsAre("clips/notmachine", c => c with { State = ClipRecordingState.NotOnThisMachine, Supported = false });
        // The recorder stopped on a failure, and says it in one sentence (ScreenRecording.cs Plainly: a write that failed, with the system's own words).
        ClipsAre("clips/failed", c => c with
        {
            State = ClipRecordingState.Failed,
            LastProblem = "Writing the recording failed: There is not enough space on the disk.",
        });

        // The line beside Clip is the last clip, and only while Recording.
        // The test clip's failure, in a few plain words, under the Test clip button.
        ClipsAre("testclip/failed", c => c with { TestFailure = "Nothing was recorded" });

        SettingsAre("lastclip/none", s => s with { Clips = s.ClipsOrNone with { LastSaved = null } });

        // A folder typed in or picked is in the box; with none the box is empty and the usual folder is where clips go.
        ClipsAre("folder/set", c => c with { Settings = c.Settings with { Folder = c.Folder.Path } });

        // The red line under the folder (ClipsFolder.cs Check): the recorder is then FolderUnusable. A path that is not full, and the
        // two ways a folder fails when it is tried; the last words are the system's own for the failure.
        void FolderIs(string key, string path, string problem)
            => ClipsAre($"folderproblem/{key}", c => c with
            {
                Settings = c.Settings with { Folder = path },
                State = ClipRecordingState.FolderUnusable,
                Folder = new ClipsFolderCheck(path, problem),
            });

        FolderIs("notfull", "Videos\\Clips", "That is not a full folder path.");
        FolderIs("couldnotmake", "Z:\\Clips", "That folder could not be made: Could not find a part of the path 'Z:\\Clips'.");
        FolderIs("cannotwrite", "C:\\Program Files\\Clips", "Nothing can be written to that folder: Access to the path 'C:\\Program Files\\Clips' is denied.");

        // The last thing that went wrong (ScreenRecording.cs), as the recorder words it.
        void ClipsSay(string key, string problem, ClipRecordingState? state = null)
            => ClipsAre($"clipsproblem/{key}", c => c with { LastProblem = problem, State = state ?? c.State });

        // Said while the recorder has a window and no picture of it yet (ScreenRecording.cs, where it sets this line).
        ClipsSay("nowindow", "Nothing has been recorded from VRChat's window yet.", ClipRecordingState.NothingRecordedYet);
        ClipsSay("nothingyet", "Nothing has been recorded yet.");
        // A recording that was let go of while VRChat was closing and would not stop: the card is Waiting, with that line under it.
        ClipsSay("notstopped", "The last recording has not stopped yet.", ClipRecordingState.Waiting);
        // A recorder that could not be started is the card's Not available on this machine (Program.cs ApplyClips), with its reason.
        ClipsSay("notallowed", "Modbot is not allowed to write where clips are kept.", ClipRecordingState.NotOnThisMachine);
        ClipsSay("missingparts", "This machine is missing the Windows parts Modbot records with.", ClipRecordingState.NotOnThisMachine);

        // The Listening card (MainWindow.Listening.cs): the header's pill is the listener's state, and the line under the words is
        // the download's progress or the last thing heard. A machine that cannot listen says why and greys the controls.
        void ListeningIs(string key, Func<ListeningStatus, ListeningStatus> change)
            => SettingsAre(key, s => s with { Listening = change(s.ListeningOrNone) });

        ListeningIs("listening/off", l => l with { Settings = l.Settings with { On = false }, State = ListeningState.Off });
        ListeningIs("listening/notmachine", l => l with { State = ListeningState.NotOnThisMachine, Supported = false });
        ListeningIs("listening/downloading", l => l with { State = ListeningState.Getting, Progress = 0.42 });
        ListeningIs("listening/notdownloaded", l => l with { State = ListeningState.NoModel });
        ListeningIs("listening/nomic", l => l with { State = ListeningState.NoMicrophone });
        ListeningIs("listening/listening", l => l with { State = ListeningState.Listening });
        ListeningIs("listening/heard", l => l with { State = ListeningState.Listening, LastHeard = ListeningStatus.None.Phrases[0] });
        ListeningIs("listening/level", l => l with { State = ListeningState.Listening, Level = 5 });
        ListeningIs("listening/nosound", l => l with { State = ListeningState.Listening, NoSound = true });
        ListeningIs("listening/command", l => l with { State = ListeningState.Listening, HeardItsName = true });

        // The red line at the bottom (Program.cs and PhraseListening.cs word these): the download that failed two ways, and the
        // microphone that stopped the listener.
        void ListeningSays(string key, ListeningState state, string problem)
            => ListeningIs($"listeningproblem/{key}", l => l with { State = state, LastProblem = problem });

        ListeningSays("notfound", ListeningState.NoModel, "The phrase model could not be downloaded. The address answered 404.");
        ListeningSays("wrongfile", ListeningState.NoModel, "The download was not the expected file and was thrown away. The archive did not hold the model's files.");
        ListeningSays("stopped", ListeningState.NoMicrophone, "Listening stopped: The device is being used by another application.");

        // The microphone list: the PC's own, one chosen, and a chosen one that is not plugged in (the line is the card's own).
        SettingsAre("microphone/list", s => s with { Listening = s.ListeningOrNone with { Microphones = Microphones } }, window =>
            window.GetLogicalDescendants().OfType<ComboBox>().First(box => box.ItemsSource is IEnumerable<string> names && names.Contains(Microphones[0].Name)).IsDropDownOpen = true);
        ListeningIs("microphone/chosen", l => l with { Microphones = Microphones, Settings = l.Settings with { MicrophoneId = Microphones[1].Id } });
        ListeningIs("microphone/notconnected", l => l with
        {
            Microphones = Microphones,
            Settings = l.Settings with { MicrophoneId = "sample-unplugged" },
            MicrophoneMissing = true,
        });

        // The Talk in Discord or VRChat card (MainWindow.Talk.cs): off, its buttons are greyed; on, they can be pressed.
        void TalkIs(string key, Func<TalkSettings, TalkSettings> change, Action<MainWindow>? act = null, string? problem = null)
            => SettingsAre(key, s => s with { Talk = change(s.Talk), TalkProblem = problem }, act);

        TalkIs("talk/on", t => t with { On = true });

        // A button that is pressed waits for the keys; each of the five is its own picture.
        string[] talkSlots = ["discordmute", "discorddeafen", "swap", "mute", "deafen"];
        for (var slot = 0; slot < talkSlots.Length; slot++)
        {
            var nth = slot + 1;
            TalkIs($"talkcapture/{talkSlots[slot]}", t => t with { On = true }, window => PressNth(window, "Set keys", nth));
        }

        // Keys recorded: all five, and only the two Discord keys. Each then has Clear beside it.
        TalkIs("talkkeys/all", t => t with
        {
            On = true,
            DiscordMuteKey = "f13",
            DiscordDeafenKey = "f14",
            SwapHotkey = "mod+alt+t",
            MuteHotkey = "mod+alt+m",
            DeafenHotkey = "mod+alt+d",
        });
        TalkIs("talkkeys/discord", t => t with { On = true, DiscordMuteKey = "f13", DiscordDeafenKey = "f14" });

        // A letter on its own is refused for a hotkey (the third button is one) and the button keeps waiting.
        TalkIs("talkrefusal/refused", t => t with { On = true }, window =>
        {
            PressNth(window, "Set keys", 3);
            PressKey(window, Key.A);
        });

        // The line at the bottom (CompanionHost.Talk.cs and VRChatOsc.cs word these).
        TalkIs("talkproblem/notwindows", t => t with { On = true }, problem: "Only works on Windows.");
        TalkIs("talkproblem/osc", t => t with { On = true }, problem: VRChatOsc.StartProblem);
        TalkIs("talkproblem/taken", t => t with { On = true, SwapHotkey = "mod+alt+t" }, problem: $"Another program has {TalkKeys.Describe("mod+alt+t")}.");

        // The Audit Log's rows: with none, and with a filter that lets none through (the page's own two lines).
        OnPage("companion-audit-log/rows/empty", "Audit Log", s => s with { Events = [] });
        OnPage("companion-audit-log/rows/nothing", "Audit Log", s => s with { EventsFilters = Filters(EventFilters.Text, EventFilterOperator.Contains, "zebra") });

        // The filter chips, set the way the window reads them when the page first opens.
        OnPage("companion-audit-log/chips/kind", "Audit Log", s => s with { EventsFilters = Filters(EventFilters.Kind, EventFilterOperator.Is, "joined") });
        OnPage("companion-audit-log/chips/state", "Audit Log", s => s with { EventsFilters = Filters(EventFilters.State, EventFilterOperator.Is, "waiting") });
        OnPage("companion-audit-log/chips/group", "Audit Log", s => s with { EventsFilters = Filters(EventFilters.Group, EventFilterOperator.Is, "Book Club") });
        OnPage("companion-audit-log/chips/text", "Audit Log", s => s with { EventsFilters = Filters(EventFilters.Text, EventFilterOperator.Contains, "avatar") });
        OnPage("companion-audit-log/chips/two", "Audit Log", s => s with
        {
            EventsFilters = new EventFilterSet(
            [
                new EventFilterChip(EventFilters.Kind, EventFilterOperator.Is, ["joined", "left"]),
                new EventFilterChip(EventFilters.State, EventFilterOperator.Is, ["sent"]),
            ]),
        });

        // The picker: Filter pressed, then a property pressed, as a person would.
        OnPage("companion-audit-log/picker/properties", "Audit Log", s => s, window => Press(window, "Filter"));
        OnPage("companion-audit-log/picker/values", "Audit Log", s => s, window =>
        {
            Press(window, "Filter");
            Press(window, "Kind");
        });
        OnPage("companion-audit-log/picker/text", "Audit Log", s => s, window =>
        {
            Press(window, "Filter");
            Press(window, "Text");
        });
        OnPage("companion-audit-log/picker/nothing", "Audit Log", s => s, window =>
        {
            Press(window, "Filter");
            window.KeyTextInput("zebra");
            Dispatcher.UIThread.RunJobs();
        });

        // A row picked and opened with the keys the page lists (j, then Enter).
        OnPage("companion-audit-log/row/selected", "Audit Log", s => s, window => PressKey(window, Key.J));
        OnPage("companion-audit-log/row/opened", "Audit Log", s => s, window =>
        {
            for (var step = 0; step < 5; step++)
                PressKey(window, Key.J);

            PressKey(window, Key.Enter);
        });

        // The VRChat log page: the sentence over the folder box (CompanionAppState.DescribeLog). While the log is being read, or is quiet,
        // the page hides it, because the sidebar already says so; so those two look like the base.
        OnPage("companion-log/status/idle", "VRChat log", s => s with
        {
            LogStatus = LogHealthStatus.Idle,
            LogDetail = "VRChat is not running, so there is nothing to read.",
        });
        OnPage("companion-log/status/notunderstood", "VRChat log", s => s with
        {
            LogStatus = LogHealthStatus.NotUnderstood,
            LogDetail = "VRChat is writing the lines Modbot reads and it no longer understands any of them.",
        });

        // The folder box: blank with the usual folder as grey text, or a folder somebody typed.
        OnPage("companion-log/folder/set", "VRChat log", s => s with
        {
            LogFolder = "D:\\Sample\\VRChat",
            LogFolderConfigured = "D:\\Sample\\VRChat",
        });

        // The Check my setup page: parts that failed carry a How to fix line, parts switched off say Off and parts
        // that could not be tried say Not tested.
        OnPage("companion-setup/result/failed", SetupCheck.Title, s => s with
        {
            Setup = SetupFound(
                new SetupRow(SetupPart.Microphone, SetupOutcome.Failed, "Sample Headset Microphone sent no sound.",
                    "Close programs using it, or pick another on the Listening card."),
                new SetupRow(SetupPart.Site, SetupOutcome.Failed, $"No answer from {StripServer}.",
                    "Check the internet and that the site is up.")),
        });
        OnPage("companion-setup/result/off", SetupCheck.Title, s => s with
        {
            Setup = SetupFound(
                new SetupRow(SetupPart.Microphone, SetupOutcome.Off, "Listening is switched off.", null),
                new SetupRow(SetupPart.Overlay, SetupOutcome.Off, "The headset overlay is switched off.", null)),
        });
        OnPage("companion-setup/result/not-tested", SetupCheck.Title, s => s with
        {
            Setup = SetupFound(new SetupRow(SetupPart.Clips, SetupOutcome.NotTested, "A clip is recording now.", null)),
        });

        // The Credits page: a list that is empty draws no card, so none at all is a blank page. The pictures are made-up ones handed over
        // a made-up connection. A group's banner comes with a group, so the banner position makes the two groups of them. Whether a tile
        // is a link (an https address) makes no difference to how it looks, so that is not a position.
        OnPage("companion-credits/people/none", "Credits", s => s with { Credits = CreditsList.Empty });
        OnPage("companion-credits/pictures/pictures", "Credits", s => s with
        {
            Credits = new CreditsList(
                [new CreditPerson("Sample Sponsor", "", CreditPictureAddress("person", 0), null, null, null)],
                [new CreditPerson("Sample Early Group", "", "", "grp_sample_early", SamplePictureAddress(1), null)],
                [new CreditContributor("sample-contributor", "https://example.invalid/sample-contributor", CreditPictureAddress("person", 1))]),
        }, pictures: true);
        OnPage("companion-credits/pictures/banners", "Credits", s => s with
        {
            Credits = new CreditsList(
                [new CreditPerson("Sample Sponsor", "", "", "grp_sample_sponsor", SamplePictureAddress(0), CreditPictureAddress("banner", 0))],
                [new CreditPerson("Sample Early Group", "", "", "grp_sample_early", SamplePictureAddress(1), CreditPictureAddress("banner", 1))],
                [new CreditContributor("sample-contributor", "https://example.invalid/sample-contributor", CreditPictureAddress("person", 1))]),
        }, pictures: true);

        // The Debug page, at the size of its whole-page picture. Pinning any of the four sample screens only turns the Live button
        // primary, so they would draw the same: one position stands for all four.
        OnWholePage("companion-debug/pin/pinned", "Debug", DebugPageHeight,
            s => s with { DebugPage = true, Overlay = s.OverlayOrNone with { PinnedSample = OverlaySamples.Name(OverlaySample.Idle) } });

        // The palette's "On this page" group on each page that has more than Restart there, and the sheet where it lists more than
        // the base's keys (the Audit Log's own keys; the Debug page's go-to key). Settings, Log and Credits have only Restart, so
        // they have no picture of their own.
        OnPage("companion-audit-log/window/thispage", "Audit Log", s => s, window => OpenPalette(window, "this page"));
        OnPage("companion-audit-log/window/thispagefilters", "Audit Log",
            s => s with { EventsFilters = Filters(EventFilters.Text, EventFilterOperator.Contains, "avatar") },
            window => OpenPalette(window, "this page"));
        OnPage("companion-audit-log/window/shortcuts", "Audit Log", s => s, OpenSheet);

        OnWholePage("companion-alerts/window/thispage", "Alerts", AlertsPageHeight, s => s, window => OpenPalette(window, "this page"));

        OnWholePage("companion-overlay/window/thispage", "Overlay", OverlayWindowHeight, s => s, window => OpenPalette(window, "this page"));
        OnWholePage("companion-overlay/window/thispagenotattached", "Overlay", OverlayWindowHeight,
            s => s with { Overlay = s.OverlayOrNone with { Attached = false, State = "SteamVR not running", Detail = "SteamVR is not running." } },
            window => OpenPalette(window, "this page"));

        OnWholePage("companion-debug/window/thispage", "Debug", DebugPageHeight, s => s with { DebugPage = true }, window => OpenPalette(window, "this page"));
        OnWholePage("companion-debug/window/shortcuts", "Debug", DebugPageHeight, s => s with { DebugPage = true }, OpenSheet);
    }

    /// <summary>The filters a person would have saved: one chip.</summary>
    private static EventFilterSet Filters(string property, EventFilterOperator @operator, string value)
        => new([new EventFilterChip(property, @operator, [value])]);

    /// <summary>
    /// One press of a key on the window, which goes through the window's own key handler. A key that is not a letter or a digit
    /// is read from what it types (<paramref name="symbol"/>), as the handler does.
    /// </summary>
    private static void PressKey(MainWindow window, Key key, KeyModifiers modifiers = KeyModifiers.None, string? symbol = null)
    {
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, KeySymbol = symbol });
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Ctrl and K on the window, which opens the palette, then (with <paramref name="typed"/>) the letters typed into its search box.
    /// The palette focuses its box a moment later, so a box that never got focus is an error: typing would go nowhere, and a picture
    /// of "nothing matches" would be of nothing typed.
    /// </summary>
    private static void OpenPalette(MainWindow window, string? typed = null)
    {
        PressKey(window, Key.K, KeyModifiers.Control);
        Settle(window);

        // The palette is the layer over the page: the last child of the window's content, after the sidebar and page grid.
        if (TopLevel.GetTopLevel(window)?.FocusManager?.GetFocusedElement() is not TextBox box
            || window.Content is not Avalonia.Controls.Panel { Children: [_, { } layer] }
            || !box.GetLogicalAncestors().Contains(layer))
            throw new InvalidOperationException("Ctrl K did not put the cursor in the palette's search box.");

        if (typed is not null)
        {
            window.KeyTextInput(typed);
            Settle(window);
        }
    }

    /// <summary>The question mark, which opens the sheet of keys.</summary>
    private static void OpenSheet(MainWindow window)
    {
        PressKey(window, Key.OemQuestion, KeyModifiers.Shift, "?");
        Settle(window);
    }

    /// <summary>The tile a position's key (<c>tile/switch/position</c>) belongs to.</summary>
    private static string TileOf(string key) => key[..key.IndexOf('/')];

    /// <summary>
    /// A whole page in one picture, and where its cards are in it (<see cref="PageCards"/>). The page's hash without the sidebar is
    /// kept too (<see cref="PageWithoutSidebar"/>).
    /// </summary>
    private static RenderTargetBitmap WholePage(
        string id, string page, double height, CompanionAppSnapshot? snapshot = null, Action<MainWindow>? act = null, MainWindowActions? actions = null)
    {
        List<(string Name, Rect Area)> areas = [];
        Rect sidebar = default;

        var shown = MainWindowOn(page, height, snapshot, actions);

        if (act is not null)
        {
            act(shown);
            Settle(shown);
        }

        var picture = Drawing.OfWindowPart(shown, window =>
        {
            areas = CardAreas((MainWindow)window);
            sidebar = SidebarArea((MainWindow)window);
            return null;
        });

        PageCards[id] = [.. areas.Select(card => Drawing.Spot(picture, card.Name, card.Area))];
        PageWithoutSidebar[id] = Drawing.HashWithout(picture, sidebar);
        return picture;
    }

    /// <summary>
    /// The main window as a whole picture, for the tile <paramref name="id"/>. It has no cards to mark, but its page's hash
    /// without the sidebar is kept (<see cref="PageWithoutSidebar"/>).
    /// </summary>
    private static RenderTargetBitmap Photo(string id, MainWindow window)
    {
        var sidebar = SidebarAreaOrClose(window);
        var picture = Drawing.OfWindow(window);

        PageWithoutSidebar[id] = Drawing.HashWithout(picture, sidebar);
        return picture;
    }

    /// <summary>
    /// A page of the main window with another window opened over it (<see cref="Drawing.Over"/>), for the tile <paramref name="id"/>:
    /// the page's hash without the sidebar is kept as <see cref="Photo"/> does.
    /// </summary>
    private static RenderTargetBitmap PhotoOver(string id, MainWindow page, Func<Window> open, bool modal)
    {
        var sidebar = SidebarAreaOrClose(page);
        var picture = Drawing.Over(page, open, modal);

        PageWithoutSidebar[id] = Drawing.HashWithout(picture, sidebar);
        return picture;
    }

    /// <summary>The Sidebar tile: only the main window's sidebar column is drawn, on the Servers page or whichever page is up.</summary>
    private const string SidebarTile = "companion-sidebar";

    /// <summary>The sidebar's column of the main window as a picture of its own. It has no page hash: it is the sidebar's own change area.</summary>
    private static RenderTargetBitmap SidebarOf(MainWindow window)
        => Drawing.OfWindowPart(window, w => SidebarArea((MainWindow)w));

    /// <summary>
    /// The sidebar's column of the main window: the left one, as high as the window. It is not found if the window's layout changed,
    /// and a column with no size (the window was not laid out) is as wrong as none: both are said loudly, not drawn as an empty crop.
    /// </summary>
    private static Rect SidebarArea(MainWindow window)
        => window.Content is Avalonia.Controls.Panel { Children: [Grid { Children: [Control sidebar, ..] }, ..] }
            && sidebar.TranslatePoint(new Point(0, 0), window) is { } origin
            ? (sidebar.Bounds.Width > 0 && sidebar.Bounds.Height > 0
                ? new Rect(origin, sidebar.Bounds.Size)
                : throw new InvalidOperationException("The sidebar has no size: the main window was not laid out before it was photographed."))
            : throw new InvalidOperationException("The sidebar is not where the board looks for it: the main window's layout changed.");

    /// <summary><see cref="SidebarArea"/>, closing the window first if it throws: a window left open would stay up for every draw after.</summary>
    private static Rect SidebarAreaOrClose(MainWindow window)
    {
        try
        {
            return SidebarArea(window);
        }
        catch
        {
            window.Close();
            throw;
        }
    }

    /// <summary>
    /// The main window, up on the Servers page, then taken to a page by pressing its sidebar row, as a person would. The
    /// actions are what its buttons do (none, unless given). The Feedback button is idle unless <paramref name="feedback"/>
    /// says otherwise. With <paramref name="pictures"/> the groups have pictures, and the window is drawn once they have arrived.
    /// </summary>
    private static MainWindow MainWindowOn(
        string? sidebarRow,
        double? height = null,
        CompanionAppSnapshot? snapshot = null,
        MainWindowActions? actions = null,
        FeedbackCard? feedback = null,
        bool pictures = false)
    {
        var window = new MainWindow();
        var shown = snapshot ?? MadeUpSnapshot();
        var does = actions ?? MainWindowActions.None;

        if (pictures)
        {
            shown = shown with { Servers = [.. shown.Servers.Select((server, number) => server with { GroupIconUrl = SamplePictureAddress(number) })] };

            // Fetched before the window is up, and handed over once they are all here. A window that asks for them itself notes
            // how many it has when it has drawn, not when it asked, so a picture arriving in between is never drawn.
            var arriving = SamplePictures(() => { });

            // The group pictures and every picture the Credits page carries.
            string?[] addresses =
            [
                .. shown.Servers.Select(server => server.GroupIconUrl),
                .. shown.CreditsOrNone.Sponsors.Concat(shown.CreditsOrNone.EarlyAdopters).SelectMany(person => new[] { person.PictureUrl, person.GroupIconUrl, person.GroupBannerUrl }),
                .. shown.CreditsOrNone.Contributors.Select(person => person.PictureUrl),
            ];

            foreach (var address in addresses)
                arriving.For(address);

            WaitForPictures(arriving, addresses.Where(address => !string.IsNullOrEmpty(address)).Distinct().Count());
            window.Pictures = arriving;
        }

        if (height is { } tall)
            window.Height = tall;

        window.Show();
        window.Render(shown, does);
        // As on a client whose paired server lets this device's owner send feedback. After Render, which builds the button hidden.
        // With nothing paired, the app never offers it.
        if (shown.Servers.Count > 0)
            window.SetFeedback(feedback ?? new FeedbackCard(FeedbackState.Idle));
        Dispatcher.UIThread.RunJobs();

        if (sidebarRow is not null)
        {
            var before = window.Pictures?.Arrived ?? 0;
            Press(window, sidebarRow);

            // The window lets go of every picture its page does not ask for, so the Credits ones, fetched before the window was up,
            // are fetched again once that page is the one shown. Wait for those, as a person waits for them to appear.
            if (pictures && sidebarRow == "Credits" && window.Pictures is { } shownPictures)
            {
                var credits = shown.CreditsOrNone;
                var onCredits = AddressesOf(credits).Count(address => !shown.Servers.Any(server => server.GroupIconUrl == address));

                WaitForPictures(shownPictures, before + onCredits);

                // The page was drawn before they came, and a picture that lands while a page is being built is counted as drawn
                // although it was not, so the window would not draw the page again. A person would see it fill in as they wait;
                // here the page is emptied, the pictures are asked for again and arrive, and the page is given its list again.
                window.Render(shown with { Credits = CreditsList.Empty }, does);

                var arrived = shownPictures.Arrived;

                foreach (var address in AddressesOf(credits))
                    shownPictures.For(address);

                WaitForPictures(shownPictures, arrived + onCredits);
                window.Render(shown, does);
            }
        }

        Settle(window);
        return window;
    }

    /// <summary>A made-up answer of Check my setup: every part passed, with the given rows in place of theirs.</summary>
    private static SetupResult SetupFound(params SetupRow[] changed)
    {
        SetupRow[] passed =
        [
            new(SetupPart.Log, SetupOutcome.Passed, "Reading VRChat's log: 214 events understood.", null),
            new(SetupPart.Microphone, SetupOutcome.Passed, "Sample Headset Microphone is sending sound.", null),
            new(SetupPart.Clips, SetupOutcome.Passed, "A test clip was recorded and played back.", null),
            new(SetupPart.Overlay, SetupOutcome.Passed, "The panel is up in SteamVR.", null),
            new(SetupPart.Site, SetupOutcome.Passed, "All 3 servers answered.", null),
        ];

        return new SetupResult(passed.Select(row => changed.FirstOrDefault(c => c.Part == row.Part) ?? row).ToList());
    }

    /// <summary>Every picture address the Credits page asks for, each once.</summary>
    private static IEnumerable<string> AddressesOf(CreditsList credits)
        => credits.Sponsors.Concat(credits.EarlyAdopters)
            .SelectMany(person => new[] { person.PictureUrl, person.GroupIconUrl, person.GroupBannerUrl })
            .Concat(credits.Contributors.Select(person => person.PictureUrl))
            .Where(address => !string.IsNullOrEmpty(address))
            .Select(address => address!)
            .Distinct();

    /// <summary>
    /// Lays the window out and lets the screen draw what changed, so the photograph has it. Without the ticks the photograph can
    /// be a frame behind: a line said in the sidebar, or a group picture that arrived last, was missing from it.
    /// </summary>
    private static void Settle(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Presses the button that says <paramref name="label"/>, the way a click does.</summary>
    private static void Press(MainWindow window, string label)
    {
        var button = window.GetLogicalDescendants()
            .OfType<Button>()
            .First(b => b.Content as string == label || b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == label));

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Presses the <paramref name="n"/>th button (counting from 1, top to bottom) that says <paramref name="label"/>.</summary>
    private static void PressNth(MainWindow window, string label, int n)
    {
        var button = window.GetLogicalDescendants()
            .OfType<Button>()
            .Where(b => b.Content as string == label || b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == label))
            .ElementAt(n - 1);

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The titled cards showing in the window, top to bottom, each with its heading and where it is.</summary>
    private static List<(string Name, Rect Area)> CardAreas(MainWindow window)
        => [.. window.GetLogicalDescendants()
            .OfType<Border>()
            .Where(border => border.Tag is CardMark && border.IsEffectivelyVisible)
            .Select(card =>
            {
                var title = ((CardMark)card.Tag!).Title;
                var origin = card.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException($"The card '{title}' is not on the page.");
                return (Name: title, Area: new Rect(origin, card.Bounds.Size));
            })
            .OrderBy(card => card.Area.Y)];

    /// <summary>What the window shows: three paired servers in three states, a few events, the overlay up, the switches on.</summary>
    private static CompanionAppSnapshot MadeUpSnapshot() => CompanionAppSnapshot.Empty with
    {
        // Three groups on one server's address, each in a state the app puts a connection in (CompanionWords.ServerDetail has the sentences).
        Servers =
        [
            ServerIn(new ServerRow("srv_sample_1", "modbot.example.invalid", "grp_sample_catlounge", Samples.Group, null, ConnectionState.Healthy, false, 0, 1284, 37, "", "Live"), ConnectionState.Healthy, 0),
            ServerIn(new ServerRow("srv_sample_2", "modbot.example.invalid", "grp_sample_bookclub", "Book Club", null, ConnectionState.Waiting, false, 12, 410, 3, ""), ConnectionState.Waiting, 12),
            ServerIn(new ServerRow("srv_sample_3", "modbot.example.invalid", "grp_sample_games", "Game Night", null, ConnectionState.Paused, true, 0, 96, 0, ""), ConnectionState.Paused, 0),
        ],
        Events =
        [
            // The sentences are the journal's own (SentJournal.Sentence, the notes ServerConnection.cs writes); the pill is the one the page draws.
            Event(1, SentJournal.Sentence(PresenceKind.Joined, "Aldric Sample"), "srv_sample_1", JournalEntryKind.Sent),
            Event(3, SentJournal.Sentence(PresenceKind.AvatarChanged, "Elowen Sample", "Sample Fox"), "srv_sample_1", JournalEntryKind.Sent),
            Event(6, SentJournal.Sentence(PresenceKind.Left, "Brindle Sample"), "srv_sample_2", JournalEntryKind.Waiting),
            Event(9, SentJournal.Sentence(PresenceKind.PresenceObserved, "Hollis Sample"), null, null, seen: true),
            Event(12, SentJournal.Sentence(PresenceKind.AvatarChanged, "Cosima Sample"), "srv_sample_1", JournalEntryKind.Failed),
            Event(14, SentJournal.Sentence(PresenceKind.Joined, "Garrick Sample"), "srv_sample_3", JournalEntryKind.Withheld),
            Event(20, "Paused. Nothing is being captured or sent for this server.", "srv_sample_3", null),
            Event(24, SentJournal.Sentence(PresenceKind.ClientHere, "Kestrel Sample"), "srv_sample_1", JournalEntryKind.Sent),
            Event(30, SentJournal.Sentence(PresenceKind.LogStopped, ""), "srv_sample_1", JournalEntryKind.Sent),
        ],
        LogStatus = LogHealthStatus.Healthy,
        LogDetail = "Reading VRChat's log: 48,213 lines seen, 9,120 of them the kind Modbot looks at, 1,731 understood.",
        LinesRead = 48213,
        BehaviourLines = 9120,
        RecognisedEvents = 1731,
        Startup = new StartupState(true, false, false),
        LogFolder = "C:\\Users\\Sample\\AppData\\LocalLow\\VRChat\\VRChat",
        Overlay = new OverlayStatus(
            true, "attached", "The panel is up in SteamVR.", Samples.Now.AddMinutes(-20), 4312, Samples.Now.AddSeconds(-1),
            Samples.Group, 8, "2 s ago", null, null, Samples.Group),
        NotifyOverlay = new NotifyOverlayStatus(
            true, "attached", "", Samples.Now.AddMinutes(-20), 120, Samples.Now.AddSeconds(-1), 1),
        Credits = new CreditsList(
            [new CreditPerson("Sample Sponsor", "", "", null, null, null)],
            [new CreditPerson("Sample Early Group", "", "", "grp_sample_early", null, null)],
            [new CreditContributor("sample-contributor", "https://example.invalid/sample-contributor", "")]),
        Clips = ClipsStatus.None with
        {
            Settings = new ClipSettings(On: true, Minutes: 4, SaveOnCrash: true),
            State = ClipRecordingState.Recording,
            LastSaved = "Clip 2.mp4",
            Folder = new ClipsFolderCheck("C:\\Users\\Sample\\Videos\\Modbot clips", null),
        },
        DesktopOverlay = DesktopOverlayStatus.None with { Settings = DesktopOverlaySettings.Default with { On = true } },
        SharedOverlay = SharedOverlaySettings.Default with { PopUpSeconds = 9, Opacity = 80 },
        Listening = ListeningStatus.None with
        {
            Settings = new ListeningSettings(On: true),
            State = ListeningState.Waiting,
        },
        Voice = ReadyVoice,
    };

    /// <summary>The output devices a PC can have: the names Windows gives them.</summary>
    private static readonly OutputDevice[] OutputDevices =
    [
        new("sample-speakers", "Speakers (Sample Sound Card)"),
        new("sample-headphones", "Headphones (Sample USB Headset)"),
        new("sample-monitor", "Monitor (Sample HDMI Audio)"),
    ];

    /// <summary>The microphones a PC can have: the names Windows gives them.</summary>
    private static readonly Microphone[] Microphones =
    [
        new("sample-headset", "Microphone (Sample USB Headset)"),
        new("sample-webcam", "Microphone (Sample Webcam)"),
        new("sample-line", "Line In (Sample Sound Card)"),
    ];

    /// <summary>Where a person might keep a sound of their own.</summary>
    private static string SoundPath(string name) => $"C:\\Users\\Sample\\Sounds\\{name}";

    /// <summary>The voice with its files on this PC, switched on, and a way to play sound.</summary>
    private static VoiceStatus ReadyVoice { get; } = VoiceStatus.None with
    {
        Settings = VoiceSettings.Default with { On = true },
        Devices = OutputDevices,
        DefaultDevice = OutputDevices[0],
        HasOutput = true,
        State = VoiceState.Ready,
    };

    /// <summary>The update the made-up client has downloaded.</summary>
    private const string UpdateVersion = "2026.12.0";

    /// <summary>What the warning strips call the server: the address a pairing is named after (PairingCoordinator.cs).</summary>
    private const string StripServer = "modbot.example.invalid";

    /// <summary>A server card in <paramref name="state"/> with <paramref name="pending"/> observations queued, and the sentence the app gives that.</summary>
    private static ServerRow ServerIn(ServerRow server, ConnectionState state, int pending)
        => server with
        {
            State = state,
            IsPaused = state is ConnectionState.Paused,
            Pending = pending,
            Detail = CompanionWords.ServerDetail(state, pending),
        };

    /// <summary>Where the made-up picture of the <paramref name="number"/>th group is.</summary>
    private static string SamplePictureAddress(int number) => $"https://pictures.example.invalid/group-{number + 1}.png";

    /// <summary>Where the made-up picture of the <paramref name="number"/>th credited person, or the banner of their group, is.</summary>
    private static string CreditPictureAddress(string kind, int number) => $"https://pictures.example.invalid/{kind}-{number + 1}.png";

    /// <summary>
    /// The window's group pictures, fetched from a made-up connection that answers each address with a square of colour,
    /// so the real fetch, decode and redraw run.
    /// </summary>
    private static GroupPictures SamplePictures(Action changed)
    {
        Color[] colours = [Color.FromRgb(0xC5, 0x3B, 0x48), Color.FromRgb(0x3B, 0x8E, 0xC5), Color.FromRgb(0x4C, 0xA8, 0x5F)];
        var answers = new Dictionary<string, byte[]>();

        void Answer(string address, Color colour, int width, int height)
        {
            using var picture = Drawing.Draw(new Border { Background = new SolidColorBrush(colour), CornerRadius = new CornerRadius(12) }, width, height);
            using var png = new MemoryStream();
            picture.Save(png);
            answers[address] = png.ToArray();
        }

        for (var number = 0; number < colours.Length; number++)
        {
            Answer(SamplePictureAddress(number), colours[number], 64, 64);
            Answer(CreditPictureAddress("person", number), colours[(number + 1) % colours.Length], 64, 64);
            // A banner is wide, and the tile crops it to a strip.
            Answer(CreditPictureAddress("banner", number), colours[(number + 2) % colours.Length], 400, 100);
        }

        return new GroupPictures(new HttpClient(new SamplePictureHandler(answers)), changed);
    }

    /// <summary>Lets the window's own events run until <paramref name="count"/> pictures have arrived, or says they did not.</summary>
    private static void WaitForPictures(GroupPictures pictures, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(15);

        while (pictures.Arrived < count)
        {
            if (DateTime.UtcNow > until)
                throw new InvalidOperationException($"Only {pictures.Arrived} of {count} group pictures arrived.");

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Answers every request for a picture with the made-up one for its address.</summary>
    private sealed class SamplePictureHandler(IReadOnlyDictionary<string, byte[]> answers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(request.RequestUri is { } address && answers.TryGetValue(address.AbsoluteUri, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>
    /// One row of the Audit Log. With a state it is an event of that server; with none and not seen it is a note about the
    /// server; a seen row went to no server, so it has neither.
    /// </summary>
    private static JournalRow Event(int minutesAgo, string summary, string? serverId, JournalEntryKind? state, bool seen = false)
        => new(Samples.Now.AddMinutes(-minutesAgo), summary, serverId, state, null, seen);
}
