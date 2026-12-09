namespace Modbot.UiBoard;

/// <summary>Where a picture is: the companion app's own windows, the headset (SteamVR), or VRChat's desktop window.</summary>
internal enum Side
{
    Companion,
    Vr,
    Desktop,
}

/// <summary>One picture on the board. <paramref name="Id"/> is its file name (without .png); <paramref name="Colours"/> is empty or the colour set it is drawn in.</summary>
internal sealed record Tile(string Id, string Name, Side Side, string Colours = "")
{
    /// <summary>
    /// What the id of a headset or desktop picture ends with: "-vr", "-desktop", and "-vrchat" after it in VRChat colours. A
    /// switch position of such a row names the old row's id without it in <see cref="Position.Was"/>, and each picture adds its own.
    /// </summary>
    public string Suffix => Side == Side.Companion ? "" : (Side == Side.Vr ? "-vr" : "-desktop") + (Colours == Names.VRChatColours ? "-vrchat" : "");

    /// <summary>The id of the old picture a position that names <paramref name="was"/> takes the place of, for this picture.</summary>
    public string WasId(string was) => was + Suffix;
}

/// <summary>
/// One surface on the board: its pictures left to right (VR first, then desktop; Modbot colours, then VRChat colours), and
/// the switches that put them in other states (<see cref="States"/>).
/// </summary>
internal sealed record Row(string Name, IReadOnlyList<Tile> Tiles, IReadOnlyList<Switch>? Switches = null);

/// <summary>What a VR picture is a picture of; <see cref="Sizes"/> turns it into the panel's size in the headset.</summary>
internal enum Panel
{
    /// <summary>The main panel: the Instance list and the Audit Log.</summary>
    Main,

    /// <summary>The small Hide / Show panel.</summary>
    Button,

    /// <summary>The pop-ups' panel.</summary>
    Notifications,

    /// <summary>The chat panel.</summary>
    Chat,

    /// <summary>Not a headset panel: a window, shown at its own pixel size.</summary>
    Window,
}

/// <summary>One tab of the board: a page of rows. <paramref name="DefaultPercent"/> is how big the size slider starts, picked so the tab fits one screen.</summary>
internal sealed record Tab(string Name, Panel Panel, int DefaultPercent, IReadOnlyList<Row> Rows);

/// <summary>
/// The one list of what the board shows and what each thing is called. A rename is an edit here and
/// nowhere else: the board page, the manifest and the file names all read it. What draws each tile is
/// in <c>Surfaces*.cs</c>, keyed by the tile's <see cref="Tile.Id"/>.
/// </summary>
internal static class Names
{
    // The plain names, as the user says them.

    /// <summary>"The overlay": the main panel with the Instance list and the Audit Log.</summary>
    public const string Overlay = "Overlay";

    /// <summary>The small Hide / Show panel (with the Dictate button).</summary>
    public const string ButtonPanel = "Button panel";

    /// <summary>The pop-ups.</summary>
    public const string Notifications = "Notifications";

    /// <summary>The chat pop-up.</summary>
    public const string ChatPopUp = "Chat pop-up";

    /// <summary>The tab with the chat pop-up's pictures.</summary>
    public const string Chat = "Chat";

    public const string ModbotColours = "Modbot colours";

    public const string VRChatColours = "VRChat colours";

    public const string CompanionApp = "Companion app";

    /// <summary>A surface drawn in the headset in the two colour sets, so the pair can be compared with the desktop's.</summary>
    private static Row Vr(string id, string name, IReadOnlyList<Switch>? switches = null)
        => new(name,
        [
            new Tile(id + "-vr", name, Side.Vr, ModbotColours),
            new Tile(id + "-vr-vrchat", name, Side.Vr, VRChatColours),
        ], switches);

    /// <summary>A surface that exists in VRChat's window only, drawn in the two colour sets.</summary>
    private static Row Desktop(string id, string name, IReadOnlyList<Switch>? switches = null)
        => new(name,
        [
            new Tile(id + "-desktop", name, Side.Desktop, ModbotColours),
            new Tile(id + "-desktop-vrchat", name, Side.Desktop, VRChatColours),
        ], switches);

    /// <summary>A surface in the headset and in VRChat's window, each in the two colour sets: the four side by side in one row.</summary>
    private static Row Both(string id, string name, IReadOnlyList<Switch>? switches = null)
        => new(name,
        [
            new Tile(id + "-vr", name, Side.Vr, ModbotColours),
            new Tile(id + "-desktop", name, Side.Desktop, ModbotColours),
            new Tile(id + "-vr-vrchat", name, Side.Vr, VRChatColours),
            new Tile(id + "-desktop-vrchat", name, Side.Desktop, VRChatColours),
        ], switches);

    private static Row One(string id, string name, IReadOnlyList<Switch>? switches = null)
        => new(name, [new Tile(id, name, Side.Companion)], switches);

    /// <summary>The tabs across the top of the board, left to right.</summary>
    public static IReadOnlyList<Tab> Tabs { get; } =
    [
        new Tab(Overlay, Panel.Main, 60,
        [
            Both("overlay-instance", Overlay + ": Instance list", States.OverlayPanel),
            Both("overlay-rules", Overlay + ": Rules list"),
            Both("overlay-rule", Overlay + ": a rule open"),
            Both("overlay-rule-long", Overlay + ": a long rule open"),
            Both("overlay-choices", Overlay + ": Instance list, Rank choices open"),
            Both("overlay-find-empty", Overlay + ": Find box open, empty"),
            Both("overlay-find-typing", Overlay + ": Find box, typing"),
            Both("overlay-find-matches", Overlay + ": Find box, five matches"),
            Both("overlay-find-none", Overlay + ": Find box, no matches"),
            Both("overlay-two-instances", Overlay + ": two instances"),
            Both("overlay-four-instances", Overlay + ": four instances, two in one world"),
            Both("overlay-standing", Overlay + ": Standing tab"),

            // The lock and the hand bar below the list is on the desktop only; the headset's bar shows when a controller points at the panel.
            Desktop("overlay-instance-edit", Overlay + ": Instance list, Edit mode on"),
        ]),

        new Tab(ButtonPanel, Panel.Button, 70,
        [
            // The Hide / Show button panel is the headset's; the desktop's own button over VRChat is the row below it.
            Vr("button-hide", ButtonPanel + ": Hide", States.ButtonPanel("Hide")),
            Vr("button-show", ButtonPanel + ": Show", States.ButtonPanel("Show")),

            // Its colours are fixed, the same under both colour sets, so it has one picture for each state.
            new Row("Desktop button",
            [
                new Tile("bubble-off-desktop", "Desktop button: overlay hidden, AI ready", Side.Desktop),
                new Tile("bubble-on-desktop", "Desktop button: overlay shown, AI listening", Side.Desktop),
            ],
            States.DesktopButton),

            // The desktop's Dictate button sits on the overlay's title strip, so its tiles are that strip.
            Both("button-dictate-idle", "Dictate button", States.Dictate),
        ]),

        new Tab(Notifications, Panel.Notifications, 150,
        [
            Both("notifications", Notifications, States.Notifications),
        ]),

        new Tab(Chat, Panel.Chat, 60,
        [
            Both("chat-empty", ChatPopUp, States.Chat),
        ]),

        // The companion app's own window: its pages as it opens, with Alerts, Overlay, Settings and Debug as whole pages.
        new Tab(CompanionApp, Panel.Window, 40,
        [
            One("companion-servers", "Servers", States.Servers),
            One("companion-audit-log", "Audit Log", States.AuditLog),
            One("companion-sidebar", "Sidebar", States.Sidebar),
            One("companion-alerts", "Alerts: whole page", States.Alerts),
            One("companion-overlay", "Overlay: whole page", States.Overlay),
            One("companion-settings", "Settings: whole page", States.Settings),
            One("companion-standing", "Settings: Where you stand", States.Standing),
            One("companion-setup", "Check my setup", States.Setup),
            One("companion-log", "VRChat log", States.Log),
            One("companion-debug", "Debug: whole page", States.Debug),
            One("companion-credits", "Credits", States.Credits),

            // The small windows outside the main one. Windows draws the tray menu and the message boxes itself, so these two are stand-ins.
            One("companion-tray-notice", "Pop-ups and tray: tray notice (first few times, when on)"),
            One("companion-tray-menu", "Pop-ups and tray: tray menu (stand-in)", States.TrayMenu),
            One("companion-message-box", "Pop-ups and tray: Windows message box (stand-in)", States.MessageBox),
        ]),
    ];

    public static IEnumerable<Tile> Tiles => Tabs.SelectMany(t => t.Rows).SelectMany(r => r.Tiles);
}
