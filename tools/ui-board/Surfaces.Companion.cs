using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Modbot.Companion.App;
using Modbot.Companion.App.Feedback;
using Modbot.Companion.Clips;
using Modbot.Companion.Credits;
using Modbot.Companion.Feedback;
using Modbot.Companion.Ingest;
using Modbot.Companion.Journal;
using Modbot.Companion.Listening;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Companion.Startup;

namespace Modbot.UiBoard;

internal static partial class Surfaces
{
    /// <summary>How tall the main window is made for the whole Alerts tile: the page, with little left under it.</summary>
    private const double AlertsPageHeight = 1830;

    /// <summary>How tall the main window is made for the whole Settings tile: the page, with little left under it.</summary>
    private const double SettingsPageHeight = 1420;

    /// <summary>How tall the main window is made for the Overlay page, which scrolls at the usual height.</summary>
    private const double OverlayWindowHeight = 1490;

    /// <summary>How tall the main window is made for the whole Debug tile: the usual height, which the page fits.</summary>
    private const double DebugPageHeight = 660;

    /// <summary>Where each card was in the last draw of a whole-page picture, by tile id; the board writes it beside the picture.</summary>
    public static Dictionary<string, IReadOnlyList<CardSpot>> PageCards { get; } = [];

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
        };

        Func<CompanionAppSnapshot, MainWindow> PageOf(string key) => pages[key[..key.IndexOf('/')]];

        // A position that is its tile's page with the made-up snapshot changed.
        void State(string key, Func<CompanionAppSnapshot, CompanionAppSnapshot> change)
        {
            var page = PageOf(key);
            states.Add(key, () => Drawing.OfWindow(page(change(MadeUpSnapshot()))));
        }

        // A position that is a window the page opens, which holds the page up until it is closed.
        void Opened(string key, Func<Window> open)
        {
            var page = PageOf(key);
            states.Add(key, () => Drawing.Over(page(MadeUpSnapshot()), open(), modal: true));
        }

        draws["companion-servers"] = () => Drawing.OfWindow(pages["companion-servers"](MadeUpSnapshot()));
        State("companion-servers/update/none", s => s with { UpdateReady = null, Warnings = [] });
        State("companion-servers/servers/one", s => s with { Servers = [s.Servers[0]] });
        State("companion-servers/servers/none", s => s with { Servers = [] });
        // The app's own words (Program.cs, PairAsync and OpenPairingPageAsync).
        State("companion-servers/pairing/working", s => s with { LastPairing = new PairingNotice(PairingNoticeKind.Working, "Pairing…") });
        State("companion-servers/pairing/browser", s => s with
        {
            LastPairing = new PairingNotice(
                PairingNoticeKind.Working,
                "Your browser is open. Sign in there, press \"Open in Modbot\", and come back here."),
        });
        Opened("companion-servers/window/quit", () => new QuitWindow());

        draws["companion-servers-empty"] = () => Drawing.OfWindow(MainWindowOn(null, snapshot: MadeUpSnapshot() with { Servers = [] }));
        draws["companion-audit-log"] = () => Drawing.OfWindow(MainWindowOn("Audit Log"));
        // The window as it opens, on a page that lists its sections in the sidebar.
        draws["companion-sidebar-sections"] = () => Drawing.OfWindow(MainWindowOn("Alerts"));
        // The whole Alerts page in one piece.
        draws["companion-alerts"] = () => WholePage("companion-alerts", "Alerts", AlertsPageHeight);
        // The Overlay page scrolls, so its window is made tall enough to show the whole page.
        draws["companion-overlay"] = () => WholePage("companion-overlay", "Overlay", OverlayWindowHeight);
        draws["companion-log"] = () => Drawing.OfWindow(MainWindowOn("VRChat log"));
        // The whole Settings page in one piece, so its section headings show.
        draws["companion-settings"] = () => WholePage("companion-settings", "Settings", SettingsPageHeight);
        // The Debug page is in the sidebar only while its switch is on.
        draws["companion-debug"] = () => WholePage("companion-debug", "Debug", DebugPageHeight, MadeUpSnapshot() with { DebugPage = true });
        draws["companion-credits"] = () => Drawing.OfWindow(MainWindowOn("Credits"));
    }

    /// <summary>A whole page in one picture, and where its cards are in it (<see cref="PageCards"/>).</summary>
    private static RenderTargetBitmap WholePage(string id, string page, double height, CompanionAppSnapshot? snapshot = null)
    {
        List<(string Name, Rect Area)> areas = [];

        var picture = Drawing.OfWindowPart(MainWindowOn(page, height, snapshot), window =>
        {
            areas = CardAreas((MainWindow)window);
            return null;
        });

        PageCards[id] = [.. areas.Select(card => Drawing.Spot(picture, card.Name, card.Area))];
        return picture;
    }

    /// <summary>The main window, up on the Servers page, then taken to a page by pressing its sidebar row, as a person would.</summary>
    private static MainWindow MainWindowOn(string? sidebarRow, double? height = null, CompanionAppSnapshot? snapshot = null)
    {
        var window = new MainWindow();

        if (height is { } tall)
            window.Height = tall;

        window.Show();
        var shown = snapshot ?? MadeUpSnapshot();
        window.Render(shown, MainWindowActions.None);
        // As on a client whose paired server lets this device's owner send feedback. After Render, which builds the button hidden.
        // With nothing paired, the app never offers it.
        if (shown.Servers.Count > 0)
            window.SetFeedback(new FeedbackCard(FeedbackState.Idle));
        Dispatcher.UIThread.RunJobs();

        if (sidebarRow is not null)
            Press(window, sidebarRow);

        return window;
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
        Servers =
        [
            new ServerRow("srv_sample_1", "modbot.example.invalid", "grp_sample_catlounge", Samples.Group, null, ConnectionState.Healthy, false, 0, 1284, 37, "Reporting normally.", "Live"),
            new ServerRow("srv_sample_2", "modbot.example.invalid", "grp_sample_bookclub", "Book Club", null, ConnectionState.Waiting, false, 12, 410, 3, "The server did not answer. Trying again in a minute."),
            new ServerRow("srv_sample_3", "modbot.example.invalid", "grp_sample_games", "Game Night", null, ConnectionState.Paused, true, 0, 96, 0, "Paused. Nothing is captured or sent."),
        ],
        Events =
        [
            Event(2, "Aldric Sample joined the instance", Samples.Group, JournalEntryKind.Sent),
            Event(5, "Elowen Sample was warned by Moderator Sample", Samples.Group, JournalEntryKind.Sent),
            Event(9, "Brindle Sample left the instance", "Book Club", JournalEntryKind.Waiting),
            Event(14, "Cosima Sample was kicked by Moderator Sample", Samples.Group, JournalEntryKind.Sent),
            Event(20, "Garrick Sample joined the instance", "Game Night", JournalEntryKind.Withheld),
        ],
        LogStatus = LogHealthStatus.Healthy,
        LogDetail = "Reading VRChat's log. Lines are arriving and Modbot understands them.",
        LinesRead = 48213,
        BehaviourLines = 9120,
        RecognisedEvents = 1731,
        UpdateReady = "2026.12.0",
        // The app's own words for a downloaded update (CompanionAppState.Warnings), a warning every client gets.
        Warnings =
        [
            new CompanionWarning(
                WarningSeverity.Info,
                "Modbot 2026.12.0 has been downloaded and will be installed the next time Modbot "
                + "starts. Quit from the tray icon and open Modbot again whenever suits you; "
                + "nothing changes while it is running, and your pairings are kept."),
        ],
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
            Settings = new ClipSettings(On: true, Minutes: 4),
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
    };

    private static JournalRow Event(int minutesAgo, string summary, string server, JournalEntryKind state)
        => new(Samples.Now.AddMinutes(-minutesAgo), summary, server, state, null);
}
