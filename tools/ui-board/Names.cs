namespace Modbot.UiBoard;

/// <summary>Where a picture is: the companion app's own windows, the headset (SteamVR), or VRChat's desktop window.</summary>
internal enum Side
{
    Companion,
    Vr,
    Desktop,
}

/// <summary>One picture on the board. <paramref name="Id"/> is its file name (without .png); <paramref name="Colours"/> is empty or the colour set it is drawn in.</summary>
internal sealed record Tile(string Id, string Name, Side Side, string Colours = "");

/// <summary>One surface on the board: its pictures left to right (VR first, then desktop; Modbot colours, then VRChat colours).</summary>
internal sealed record Row(string Name, IReadOnlyList<Tile> Tiles);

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
    private static Row Vr(string id, string name)
        => new(name,
        [
            new Tile(id + "-vr", name, Side.Vr, ModbotColours),
            new Tile(id + "-vr-vrchat", name, Side.Vr, VRChatColours),
        ]);

    /// <summary>A surface that exists in VRChat's window only, drawn in the two colour sets.</summary>
    private static Row Desktop(string id, string name)
        => new(name,
        [
            new Tile(id + "-desktop", name, Side.Desktop, ModbotColours),
            new Tile(id + "-desktop-vrchat", name, Side.Desktop, VRChatColours),
        ]);

    /// <summary>A surface in the headset and in VRChat's window, each in the two colour sets: the four side by side in one row.</summary>
    private static Row Both(string id, string name)
        => new(name,
        [
            new Tile(id + "-vr", name, Side.Vr, ModbotColours),
            new Tile(id + "-desktop", name, Side.Desktop, ModbotColours),
            new Tile(id + "-vr-vrchat", name, Side.Vr, VRChatColours),
            new Tile(id + "-desktop-vrchat", name, Side.Desktop, VRChatColours),
        ]);

    /// <summary>One card of a companion page: the heading it carries in the window (how the tool finds it) and its tile.</summary>
    internal sealed record PageCard(string Title, string Id, string Name);

    /// <summary>The Overlay page's cards, top to bottom.</summary>
    public static IReadOnlyList<PageCard> OverlayCards { get; } =
    [
        OverlayCard("Shared", "shared"),
        OverlayCard("Headset", "headset"),
        OverlayCard("Desktop", "desktop"),
    ];

    /// <summary>The Alerts page's cards, top to bottom.</summary>
    public static IReadOnlyList<PageCard> AlertCards { get; } =
    [
        AlertCard("Tell me about", "tell-me-about"),
        AlertCard("Pop-ups", "pop-ups"),
        AlertCard("Sound", "sound"),
        AlertCard("Voice", "voice"),
    ];

    /// <summary>The Settings page's cards, top to bottom.</summary>
    public static IReadOnlyList<PageCard> SettingsCards { get; } =
    [
        Card("General", "general"),
        Card("Clips", "clips"),
        Card("Listening", "listening"),
        Card("Talk in Discord or VRChat", "talk"),
    ];

    private static PageCard OverlayCard(string title, string id)
        => new(title, "companion-overlay-" + id, "Overlay: " + title);

    private static PageCard AlertCard(string title, string id)
        => new(title, "companion-alerts-" + id, "Alerts: " + title);

    private static PageCard Card(string title, string id, string? name = null)
        => new(title, "companion-settings-" + id, "Settings: " + (name ?? title));

    private static Row One(string id, string name)
        => new(name, [new Tile(id, name, Side.Companion)]);

    /// <summary>The tabs across the top of the board, left to right.</summary>
    public static IReadOnlyList<Tab> Tabs { get; } =
    [
        new Tab(Overlay, Panel.Main, 60,
        [
            Both("overlay-instance", Overlay + ": Instance list"),
            Both("overlay-auditlog", Overlay + ": Audit Log"),
            Both("overlay-choices", Overlay + ": Instance list, Rank choices open"),
            Both("overlay-two-instances", Overlay + ": two instances"),
            Both("overlay-four-instances", Overlay + ": four instances, two in one world"),
            Both("overlay-between-worlds", Overlay + ": between worlds, others in instances"),

            // The lock and the hand bar below the list is on the desktop only; the headset's bar shows when a controller points at the panel.
            Desktop("overlay-instance-edit", Overlay + ": Instance list, Edit mode on"),
        ]),

        new Tab(ButtonPanel, Panel.Button, 70,
        [
            // The Hide / Show button panel is the headset's; the desktop's own button over VRChat is the row below it.
            Vr("button-hide", ButtonPanel + ": Hide"),
            Vr("button-show", ButtonPanel + ": Show"),

            // Its colours are fixed, the same under both colour sets, so it has one picture for each state.
            new Row("Desktop button",
            [
                new Tile("bubble-off-desktop", "Desktop button: overlay hidden, AI ready", Side.Desktop),
                new Tile("bubble-on-desktop", "Desktop button: overlay shown, AI listening", Side.Desktop),
            ]),

            // The desktop's Dictate button sits on the overlay's title strip, so its tiles are that strip.
            Both("button-dictate-idle", "Dictate button: ready"),
            Both("button-dictate-starting", "Dictate button: starting"),
            Both("button-dictate-listening", "Dictate button: listening"),
            Both("button-dictate-writing", "Dictate button: writing"),
            Both("button-dictate-sending", "Dictate button: sending"),
            Both("button-dictate-getting-ready", "Dictate button: getting ready"),
            Both("button-dictate-notice", "Dictate button: short notice"),
        ]),

        new Tab(Notifications, Panel.Notifications, 150,
        [
            Both("notifications", Notifications),
        ]),

        new Tab(Chat, Panel.Chat, 60,
        [
            Both("chat-empty", ChatPopUp + ": no messages"),
            Both("chat-conversation", ChatPopUp + ": conversation"),
            Both("chat-error", ChatPopUp + ": answer failed"),
        ]),

        // The companion app's own window: its pages as it opens, then each Alerts, Overlay and Settings card on its own.
        new Tab(CompanionApp, Panel.Window, 40,
        [
            One("companion-servers", "Servers"),
            One("companion-servers-empty", "Servers: none paired"),
            One("companion-audit-log", "Audit Log"),
            One("companion-sidebar-sections", "Sidebar: the open page's sections"),
            One("companion-alerts", "Alerts: whole page"),
            .. AlertCards.Select(card => One(card.Id, card.Name)),
            One("companion-overlay", "Overlay: whole page"),
            .. OverlayCards.Select(card => One(card.Id, card.Name)),
            One("companion-settings", "Settings: whole page"),
            .. SettingsCards.Select(card => One(card.Id, card.Name)),
            One("companion-steamvr", "SteamVR"),
            One("companion-steamvr-off", "SteamVR: headset overlay off"),
            One("companion-log", "VRChat log"),
            One("companion-debug", "Debug"),
            One("companion-credits", "Credits"),
        ]),
    ];

    public static IEnumerable<Tile> Tiles => Tabs.SelectMany(t => t.Rows).SelectMany(r => r.Tiles);
}
