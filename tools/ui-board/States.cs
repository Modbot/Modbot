using System.Text.RegularExpressions;

namespace Modbot.UiBoard;

/// <summary>
/// One choice of a switch. The first position of a switch is how the base picture is drawn.
/// <paramref name="Was"/> is the id of the old tile this position takes the place of. A position much
/// bigger than the rest says <paramref name="Reserve"/> false, so the others do not leave room for it.
/// </summary>
internal sealed record Position(string Id, string Name, string? Was = null, bool Reserve = true);

/// <summary>
/// One thing about a row that can be in several states. <paramref name="Group"/> is the part of the page it changes.
/// <paramref name="Card"/> is the heading of the card it changes in a whole-page picture, as the layout file names it: in the
/// enlarged view the switch hangs beside that card. With none, or none by that name in the picture, it stays in the header.
/// </summary>
internal sealed record Switch(string Id, string Name, string Group, IReadOnlyList<Position> Positions, string? Card = null);

/// <summary>One position of one switch for one tile. <paramref name="Order"/> is its place among the row's positions.</summary>
internal sealed record TileState(Tile Tile, Switch Switch, Position Position, int Order)
{
    /// <summary>What the change that makes it is registered under (<c>Surfaces*.cs</c>).</summary>
    public string Key => $"{Tile.Id}/{Switch.Id}/{Position.Id}";

    /// <summary>Its picture's file name, without .png.</summary>
    public string Id => $"{Tile.Id}~{Switch.Id}~{Position.Id}";

    /// <summary>The switch's first position: the base picture itself, with no change and no picture of its own.</summary>
    public bool IsBase => Position == Switch.Positions[0];
}

/// <summary>
/// The names and order of every row's switches. A row gets its list in <c>Names.cs</c>; what draws each
/// position other than the first is in <c>Surfaces*.cs</c>, under <see cref="TileState.Key"/>. One
/// switch is changed at a time: there are no pictures of two together.
/// </summary>
internal static class States
{
    public static Switch[] Servers { get; } =
    [
        new("state", "Server states", "Servers",
        [
            new("usual", "Reporting, retrying, paused"),
            new("queue", "A queue, retrying with none"),
            new("stopped", "Stopped, needs update"),
        ]),
        new("pictures", "Group pictures", "Servers", [new("none", "None"), new("pictures", "Pictures")]),
        new("servers", "Paired servers", "Servers",
        [
            new("three", "Three"),
            new("one", "One"),
            new("none", "None", Was: "companion-servers-empty"),
        ]),
        new("pairing", "Pairing line", "Pairing",
        [
            new("none", "None"),
            new("working", "Pairing"),
            new("browser", "Browser is open"),
            new("paired", "Paired"),
            new("expired", "Link expired"),
            new("nobrowser", "Browser did not open"),
        ]),
        new("listening", "Strip: listening", "Strips",
        [
            new("none", "None"),
            new("waiting", "Listening for its name"),
            new("heard", "Heard its name"),
        ]),
        new("log", "Strip: log problem", "Strips",
        [
            new("none", "None"),
            new("failed", "Reading failed"),
            new("notunderstood", "Not understood"),
        ]),
        new("serverproblem", "Strip: server problem", "Strips",
        [
            new("none", "None"),
            new("undecryptable", "Cannot be decrypted"),
            new("unreadable", "Settings unreadable"),
            new("rejected", "Rejected this device"),
        ]),
        new("serverwarning", "Strip: server warning", "Strips",
        [
            new("none", "None"),
            new("upgraded", "Upgraded past this client"),
            new("refused", "Refused events"),
        ]),
        new("clipsound", "Strip: clips have no sound", "Strips",
        [
            new("none", "None"),
            new("old", "Windows older than version 2004"),
        ]),
        new("update", "Strip: update", "Strips",
        [
            new("none", "None"),
            new("ready", "Update downloaded"),
        ]),
        new("window", "Window", "Windows",
        [
            new("none", "None"),
            new("quit", "Quit confirm"),
            new("draftnokind", "Feedback draft, no kind chosen"),
            new("draftbug", "Feedback draft, Bug"),
            new("draftidea", "Feedback draft, Idea"),
            new("draftchange", "Feedback draft, Change"),
            new("draftnodetails", "Feedback draft, nothing written"),
            new("draftproblem", "Feedback draft, could not send"),
            new("draftsending", "Feedback draft, sending"),
            new("palette", "Search (Ctrl K)"),
            new("typed", "Search, a word typed"),
            new("nothing", "Search, nothing matches"),
            new("thispage", "Search, this page's actions"),
            new("shortcuts", "Keyboard shortcuts"),
        ]),
    ];

    /// <summary>
    /// The sidebar's own changes, a tile of its own: the sidebar is a change area apart from the pages. Each is drawn on the Servers page,
    /// cropped to the sidebar, where its change shows (the update line and its buttons, the health line, the Feedback button, crash
    /// details, Restart and the Debug row are all in the sidebar's column).
    /// </summary>
    public static Switch[] Sidebar { get; } =
    [
        new("page", "Open page", "Sidebar",
        [
            new("servers", "Servers"),
            new("alerts", "Alerts, sections listed", Was: "companion-sidebar-sections"),
        ]),
        new("health", "Health line", "Sidebar",
        [
            new("reading", "Reading VRChat's log"),
            new("idle", "VRChat not running", Was: "companion-servers~health~idle"),
            new("notunderstood", "Log not understood", Was: "companion-servers~health~notunderstood"),
        ]),
        new("update", "Update", "Sidebar",
        [
            new("none", "Nothing new"),
            new("ready", "Ready to install"),
            new("check", "Check for updates", Was: "companion-servers~update~check"),
            new("checking", "Checking", Was: "companion-servers~update~checking"),
            new("uptodate", "Up to date", Was: "companion-servers~update~uptodate"),
            new("failed", "Could not check", Was: "companion-servers~update~failed"),
            new("downloading", "Downloading", Was: "companion-servers~update~downloading"),
            new("armed", "Asks to confirm", Was: "companion-servers~update~armed"),
            new("restarting", "Restarting to update", Was: "companion-servers~update~restarting"),
            new("restartfailed", "Could not restart to update", Was: "companion-servers~update~restartfailed"),
        ]),
        new("feedback", "Feedback button", "Sidebar",
        [
            new("idle", "Feedback"),
            new("hidden", "Hidden", Was: "companion-servers~feedback~hidden"),
            new("sent", "Sent", Was: "companion-servers~feedback~sent"),
            new("nothing", "Nothing heard", Was: "companion-servers~feedback~nothing"),
            new("starting", "Starting", Was: "companion-servers~feedback~starting"),
            new("listening", "Listening", Was: "companion-servers~feedback~listening"),
            new("writing", "Writing", Was: "companion-servers~feedback~writing"),
            new("tidying", "Tidying", Was: "companion-servers~feedback~tidying"),
            new("sending", "Sending", Was: "companion-servers~feedback~sending"),
            new("preparing", "Getting ready", Was: "companion-servers~feedback~preparing"),
        ]),
        new("crash", "Crash details", "Sidebar",
        [
            new("none", "None"),
            new("empty", "Nothing to copy yet", Was: "companion-servers~crash~empty"),
            new("clipboard", "Could not reach the clipboard", Was: "companion-servers~crash~clipboard"),
            new("copied", "Copied", Was: "companion-servers~crash~copied"),
        ]),
        new("restart", "Restart", "Sidebar",
        [
            new("idle", "Restart"),
            new("armed", "Asks to confirm", Was: "companion-servers~restart~armed"),
            new("restarting", "Restarting", Was: "companion-servers~restart~restarting"),
            new("failed", "Could not restart", Was: "companion-servers~restart~failed"),
        ]),
        new("debug", "Debug row", "Sidebar",
        [
            new("hidden", "Hidden"),
            new("shown", "Shown", Was: "companion-servers~debug~shown"),
        ]),
    ];

    public static Switch[] AuditLog { get; } =
    [
        new("rows", "Rows", "Rows",
        [
            new("some", "Some rows"),
            new("empty", "None yet"),
            new("nothing", "Nothing matches"),
        ]),
        new("chips", "Filter chips", "Filters",
        [
            new("none", "None"),
            new("kind", "Kind"),
            new("state", "State"),
            new("group", "Group"),
            new("text", "Text"),
            new("two", "Two chips"),
        ]),
        new("picker", "Filter picker", "Filters",
        [
            new("closed", "Closed"),
            new("properties", "Properties"),
            new("values", "A property's values"),
            new("text", "A word to look for"),
            new("nothing", "Nothing matches"),
        ]),
        new("row", "A row", "Rows",
        [
            new("none", "None picked"),
            new("selected", "Picked"),
            new("opened", "Opened"),
        ]),
        new("window", "Search and shortcuts", "Windows",
        [
            new("none", "None"),
            new("thispage", "Search, this page's actions"),
            new("thispagefilters", "Search, this page's actions, filters set"),
            new("shortcuts", "Keyboard shortcuts"),
        ]),
    ];

    public static Switch[] Alerts { get; } =
    [
        new("voice", "Voice", "Voice",
        [
            new("ready", "Ready"),
            new("off", "Switched off"),
            new("nooutput", "No output device"),
            new("notdownloaded", "Not downloaded"),
            new("downloading", "Downloading"),
            new("replacing", "Getting the new voice"),
            new("failed", "Failed, with a reason"),
            new("failednotext", "Failed, no reason"),
            new("notconnected", "Chosen device not connected"),
        ],
        Card: "Voice"),
        new("sound", "Sound", "Sound",
        [
            new("on", "On"),
            new("off", "Switched off"),
            new("file", "A sound file set"),
            new("nofile", "No file there"),
            new("notwav", "Not a WAV file"),
            new("toobig", "Too big"),
        ],
        Card: "Sound"),
        new("buzz", "Buzz strength", "Buzz",
        [
            new("medium", "Medium"),
            new("none", "Nothing"),
            new("full", "Full"),
        ],
        Card: "Buzz"),
        new("popups", "Headset pop-ups", "Pop-ups",
        [
            new("attached", "Attached"),
            new("off", "Off"),
            new("notrunning", "SteamVR not running"),
            new("nosteamvr", "No SteamVR"),
            new("refused", "Refused"),
            new("couldnotstart", "Could not start"),
        ],
        Card: "Pop-ups"),
        new("spots", "Where pop-ups appear", "Pop-ups", [new("lit", "A spot is lit"), new("notlit", "No spot is lit")], Card: "Pop-ups"),
        new("window", "Search", "Windows", [new("none", "None"), new("thispage", "Search, this page's actions")]),
    ];

    public static Switch[] Overlay { get; } =
    [
        new("status", "Headset status", "Headset",
        [
            new("attached", "Attached"),
            new("off", "Off"),
            new("notrunning", "SteamVR not running"),
            new("notinstalled", "SteamVR not installed"),
            new("notsetup", "Not set up"),
            new("refused", "Refused"),
            new("couldnotstart", "Could not start"),
        ],
        Card: "Headset"),
        new("problem", "Headset problem line", "Headset",
        [
            new("none", "None"),
            new("rejected", "A server rejected this device"),
            new("unreachable", "A server cannot be reached"),
        ],
        Card: "Headset"),
        new("held", "Held in", "Headset",
        [
            new("none", "Not held"),
            new("left", "Left hand"),
            new("right", "Right hand"),
        ],
        Card: "Headset"),
        new("place", "Button place", "Headset", [new("corner", "Corner"), new("wrist", "Wrist")], Card: "Headset"),
        new("stick", "Button shortcut", "Headset", [new("right", "Right stick"), new("off", "Off"), new("left", "Left stick")], Card: "Headset"),
        new("way", "Shortcut direction", "Headset",
        [
            new("back", "Back"),
            new("forward", "Forward"),
            new("left", "Left"),
            new("right", "Right"),
        ],
        Card: "Headset"),
        new("fixed", "Panel fixed to", "Headset",
        [
            new("head", "Head"),
            new("leftwrist", "Left wrist"),
            new("rightwrist", "Right wrist"),
            new("room", "Room"),
        ],
        Card: "Headset"),
        new("shortcut", "Desktop shortcut", "Desktop",
        [
            new("usual", "The usual keys"),
            new("other", "Other keys"),
            new("capturing", "Press the keys"),
        ],
        Card: "Desktop"),
        new("dictate", "Dictate shortcut", "Desktop",
        [
            new("none", "No keys set"),
            new("set", "Keys set"),
            new("capturing", "Press the keys"),
        ],
        Card: "Desktop"),
        new("line", "Desktop problem line", "Desktop",
        [
            new("none", "None"),
            new("taken", "Shortcut taken"),
            new("notusable", "Shortcut cannot be used"),
            new("notwindows", "Only works on Windows"),
            new("dictatetaken", "Dictate shortcut taken"),
        ],
        Card: "Desktop"),
        new("showing", "Desktop overlay", "Desktop",
        [
            new("idle", "On, not showing"),
            new("showing", "Showing"),
            new("off", "Off"),
        ],
        Card: "Desktop"),
        new("window", "Search", "Windows",
        [
            new("none", "None"),
            new("thispage", "Search, this page's actions"),
            new("thispagenotattached", "Search, this page's actions, headset not attached"),
        ]),
    ];

    public static Switch[] Settings { get; } =
    [
        new("startup", "Start with Windows", "General",
        [
            new("off", "Off"),
            new("hidden", "Not shown"),
            new("on", "On"),
            new("turnedoff", "Turned off in Windows"),
        ],
        Card: "General"),
        new("debug", "Debug page", "General", [new("off", "Off"), new("on", "On"), new("kept", "On and kept there")], Card: "General"),
        new("clips", "Clips status", "Clips",
        [
            new("recording", "Recording"),
            new("off", "Off"),
            new("waiting", "Waiting for VRChat"),
            new("nowindow", "Waiting for VRChat's window"),
            new("nothingyet", "Nothing recorded yet"),
            new("notmachine", "Not available on this machine"),
            new("failed", "Stopped"),
        ],
        Card: "Clips"),
        new("testclip", "Test clip", "Clips", [new("none", "Not run"), new("failed", "Failed, with why")], Card: "Clips"),
        new("lastclip", "Last clip line", "Clips", [new("shown", "A clip saved"), new("none", "None saved yet")], Card: "Clips"),
        new("folder", "Clips folder", "Clips", [new("usual", "The usual folder"), new("set", "A folder set")], Card: "Clips"),
        new("folderproblem", "Clips folder problem", "Clips",
        [
            new("none", "None"),
            new("notfull", "Not a full path"),
            new("couldnotmake", "Could not be made"),
            new("cannotwrite", "Nothing can be written there"),
        ],
        Card: "Clips"),
        new("clipsproblem", "Clips problem line", "Clips",
        [
            new("none", "None"),
            new("nowindow", "Nothing from VRChat's window yet"),
            new("nothingyet", "Nothing recorded yet"),
            new("notstopped", "Last recording has not stopped"),
            new("notallowed", "Not allowed to write"),
            new("missingparts", "Missing Windows parts"),
        ],
        Card: "Clips"),
        new("listening", "Listening status", "Listening",
        [
            new("waiting", "Waiting for VRChat"),
            new("off", "Off"),
            new("notmachine", "Not available on this machine"),
            new("downloading", "Downloading"),
            new("notdownloaded", "Not downloaded"),
            new("nomic", "Waiting for the microphone"),
            new("listening", "Listening"),
            new("heard", "Listening, last heard shown"),
            new("level", "Listening, microphone level shown"),
            new("nosound", "Listening, no sound from the microphone"),
            new("command", "Listening for what to do"),
        ],
        Card: "Listening"),
        new("listeningproblem", "Listening problem line", "Listening",
        [
            new("none", "None"),
            new("notfound", "Model could not be downloaded"),
            new("wrongfile", "Download was not the expected file"),
            new("stopped", "Listening stopped"),
        ],
        Card: "Listening"),
        new("microphone", "Microphone", "Listening",
        [
            new("usual", "The Windows default"),
            new("list", "A list of microphones"),
            new("chosen", "One chosen"),
            new("notconnected", "Chosen one not connected"),
        ],
        Card: "Listening"),
        new("talk", "Talk in Discord or VRChat", "Talk", [new("off", "Off"), new("on", "On")], Card: "Talk in Discord or VRChat"),
        new("talkcapture", "Waiting for keys", "Talk",
        [
            new("none", "Not waiting"),
            new("discordmute", "Toggle mute (Discord)"),
            new("discorddeafen", "Toggle deafen (Discord)"),
            new("swap", "Switch between Discord and VRChat"),
            new("mute", "Mute Discord"),
            new("deafen", "Deafen Discord"),
        ],
        Card: "Talk in Discord or VRChat"),
        new("talkkeys", "Keys set", "Talk",
        [
            new("none", "No keys set"),
            new("all", "All five set"),
            new("discord", "Only the Discord keys"),
        ],
        Card: "Talk in Discord or VRChat"),
        new("talkrefusal", "Hotkey refused", "Talk", [new("none", "None"), new("refused", "A letter on its own")], Card: "Talk in Discord or VRChat"),
        new("talkproblem", "Talk problem line", "Talk",
        [
            new("none", "None"),
            new("notwindows", "Only works on Windows"),
            new("osc", "Could not listen for VRChat"),
            new("taken", "Another program has the hotkey"),
        ],
        Card: "Talk in Discord or VRChat"),
    ];

    public static Switch[] Log { get; } =
    [
        new("status", "Status sentence", "Status",
        [
            new("reading", "Reading, quiet"),
            new("idle", "VRChat not running"),
            new("notunderstood", "Log not understood"),
        ]),
        new("folder", "Log folder", "Folder", [new("usual", "Blank"), new("set", "A folder set")]),
    ];

    public static Switch[] Setup { get; } =
    [
        new("result", "What the check found", "Result",
        [
            new("passed", "All passed"),
            new("failed", "Some failed"),
            new("off", "Some off"),
            new("not-tested", "Some not tested"),
        ]),
    ];

    public static Switch[] Debug { get; } =
    [
        new("pin", "Sample screen", "Sample screens",
        [
            new("live", "Live"),
            new("pinned", "A sample is pinned"),
        ],
        Card: "Sample screens"),
        new("window", "Search and shortcuts", "Windows",
        [
            new("none", "None"),
            new("thispage", "Search, this page's actions"),
            new("shortcuts", "Keyboard shortcuts"),
        ]),
    ];

    public static Switch[] Credits { get; } =
    [
        new("people", "Names listed", "Cards", [new("some", "Some"), new("none", "None")]),
        new("pictures", "Pictures", "Cards",
        [
            new("none", "None"),
            new("pictures", "Pictures"),
            new("banners", "Group banners"),
        ]),
    ];

    public static Switch[] Notifications { get; } =
    [
        new("popups", "Pop-ups", "Cards",
        [
            new("usual", "Flagged join, problem, action"),
            new("update", "Update ready"),
            new("armed", "Update asks to confirm"),
            new("failed", "Update could not restart"),
            new("crash", "Possible crash"),
            new("headsup", "Heads-up placed"),
            new("roletaken", "Role taken"),
        ]),
    ];

    /// <summary>The Where you stand row: the Settings page with the section showing, each way the test clip cross can read.</summary>
    public static Switch[] Standing { get; } =
    [
        new("test", "Test clip cross", "Where you stand",
        [
            new("notpassed", "Test clip not passed"),
            new("failed", "Test clip failed, with why"),
            new("ready", "Every box ticked"),
        ],
        Card: "Where you stand"),
    ];

    public static Switch[] Dictate { get; } =
    [
        new("dictate", "Dictate button", "Button",
        [
            new("idle", "Ready"),
            new("starting", "Starting", Was: "button-dictate-starting"),
            new("listening", "Listening", Was: "button-dictate-listening"),
            new("writing", "Writing", Was: "button-dictate-writing"),
            new("sending", "Sending", Was: "button-dictate-sending"),
            new("preparing", "Getting ready", Was: "button-dictate-getting-ready"),
            new("notice", "Short notice", Was: "button-dictate-notice"),
        ]),
    ];

    /// <summary>The Hide / Show button panel's switches: what the stick hold says under the label, and the shortcut line. <paramref name="verb"/> is "Hide" or "Show".</summary>
    public static Switch[] ButtonPanel(string verb) =>
    [
        new("hold", "Stick held", "Button",
        [
            new("none", "Not held"),
            new("five", $"{verb} in 5"),
            new("three", $"{verb} in 3"),
            new("one", $"{verb} in 1"),
        ]),
        new("shortcut", "Shortcut line", "Button",
        [
            new("shown", "Shown"),
            new("empty", "Off"),
        ]),
    ];

    /// <summary>The desktop's show and hide button: with the Dictate microphone beside it, or without (AI Chat off).</summary>
    public static Switch[] DesktopButton { get; } =
    [
        new("dictate", "Dictate button", "Button",
        [
            new("on", "With Dictate"),
            new("off", "No Dictate"),
        ]),
    ];

    public static Switch[] Chat { get; } =
    [
        new("chat", "Chat", "Chat",
        [
            new("empty", "No messages"),
            new("conversation", "Conversation", Was: "chat-conversation"),
            new("error", "Answer failed", Was: "chat-error"),
        ]),
    ];

    public static Switch[] OverlayPanel { get; } =
    [
        new("banner", "Banner", "Top",
        [
            new("none", "None"),
            new("alert", "Flagged join"),
            new("crash", "Possible crash"),
            new("rejected", "Device rejected"),
            new("unreachable", "Cannot reach, old list"),
        ]),
        new("freshness", "List", "List",
        [
            new("fresh", "Fresh"),
            new("stale", "Old"),
            new("never", "No list loaded"),
            new("nobody", "Nobody here"),
            new("nomatch", "Nobody matches the filter"),
        ]),
        new("firstvisit", "First visit", "List",
        [
            new("none", "Nobody on a first visit"),
            new("marked", "Two people on a first visit"),
        ]),
        new("sync", "Group", "List",
        [
            new("synced", "In a group instance"),
            new("other", "Another group's instance"),
            new("none", "Not in a group instance"),
        ]),
        new("page", "Page", "Page",
        [
            new("roster", "Instance list"),
            new("events", "Audit Log", Was: "overlay-auditlog"),
            new("events-empty", "Audit Log, nothing yet"),
            new("events-filtered", "Audit Log, nothing matches"),
            new("person", "Person"),
            new("wrist", "Wrist"),
        ]),
        new("clip", "Save a clip", "Clips and Talk",
        [
            new("hidden", "Clips is off"),
            new("ready", "Ready"),
            new("saved", "Clip saved"),
            new("notsaved", "Clip not saved"),
            new("waiting", "Waiting for VRChat"),
            new("nowindow", "Waiting for VRChat's window"),
            new("nothing", "Nothing recorded yet"),
            new("unsupported", "Not available on this machine"),
            new("folder", "The folder cannot be used"),
            new("stopped", "Recording stopped"),
        ]),
        new("talk", "Talk in Discord or VRChat", "Clips and Talk",
        [
            new("off", "Off"),
            new("discord", "Talking in Discord"),
            new("vrchat", "Talking in VRChat"),
            new("muted", "Discord Muted"),
            new("deafened", "Discord Deafened"),
            new("vrchatmuted", "VRChat Muted"),
            new("problem", "Problem line"),
        ]),
        new("idle", "Nothing to list", "Page",
        [
            new("none", "Not idle"),
            new("plain", "Idle"),
            new("card", "Idle card (Debug page)"),
            new("clips-talk", "Idle, Clip and Talk"),
            new("instances", "Between worlds, others in instances", Was: "overlay-between-worlds"),
        ]),
        new("person", "Person card", "Page",
        [
            new("closed", "Not open"),
            new("plain", "Plain"),
            new("avatar-problem", "Avatar problem"),
            new("mark", "Mark avatar button"),
            new("problem-avatar", "Problem avatar"),
            new("notes", "Notes and watched"),
            new("last-action", "Last action"),
            new("account", "Account made, Discord, 18+"),
            new("older-names", "Older names"),
            new("open-report", "Open report"),
            new("came-in-with", "Came in with"),
            new("often-here-with", "Often here with"),
            new("all-lines", "Every line"),
            new("invited", "Invited"),
            new("asked", "Asked to join"),
        ]),
        new("together", "Came in together", "List",
        [
            new("none", "None"),
            new("groups", "Two groups"),
        ]),
        new("headsup", "Heads-up", "Heads-up",
        [
            new("none", "None"),
            new("list", "Standing heads-ups"),
            new("draft", "Writing one"),
            new("draft-place", "Asking for help, places"),
            new("draft-problem", "Writing one, cannot reach"),
            new("draft-empty", "Writing one, nothing written"),
            new("draft-link", "Writing one, link"),
            new("draft-no-place", "Asking for help, no place"),
            new("draft-sending", "Placing"),
        ]),
    ];

    public static Switch[] TrayMenu { get; } =
    [
        new("tooltip", "Tooltip", "Tray menu", [new("usual", "Usual"), new("test", "Test copy")]),
    ];

    public static Switch[] MessageBox { get; } =
    [
        new("box", "Message box", "Message box",
        [
            new("problem", "A problem, still running"),
            new("fatal", "A problem, has to close"),
            new("refused", "Will not start"),
        ]),
    ];

    /// <summary>Every position of every tile of <paramref name="tab"/>, the first ones too, row by row.</summary>
    public static IEnumerable<TileState> Of(Tab tab)
        => from row in tab.Rows
           from at in (row.Switches ?? []).SelectMany(s => s.Positions.Select(p => (Switch: s, Position: p))).Select((p, order) => (p.Switch, p.Position, order))
           from tile in row.Tiles
           select new TileState(tile, at.Switch, at.Position, at.order);

    /// <summary>
    /// Throws, naming what is wrong, unless the switches in <paramref name="tabs"/> and the registered
    /// changes (<paramref name="changes"/>, by key) match: every position but a switch's first has a change,
    /// the first has none, every change has a position, and the ids are unique and safe in a file name.
    /// </summary>
    public static void Check(IReadOnlyList<Tab> tabs, IReadOnlyCollection<string> changes)
    {
        var rows = tabs.SelectMany(t => t.Rows).ToList();

        Unique(rows.SelectMany(r => r.Tiles).Select(t => t.Id), "The tile id");

        foreach (var row in rows)
        {
            var switches = row.Switches ?? [];
            Unique(switches.Select(s => s.Id), $"In the row '{row.Name}', the switch id");

            foreach (var s in switches)
                Unique(s.Positions.Select(p => p.Id), $"In the switch '{s.Id}' of the row '{row.Name}', the position id");
        }

        var declared = new HashSet<string>();

        foreach (var state in tabs.SelectMany(Of))
        {
            if (state.IsBase)
            {
                if (state.Position.Was is not null)
                    throw new InvalidOperationException($"'{state.Key}' is its switch's first position, which is the tile's own picture: it takes no Was.");

                if (changes.Contains(state.Key))
                    throw new InvalidOperationException($"'{state.Key}' is its switch's first position, which is the base picture: it takes no change.");

                continue;
            }

            declared.Add(state.Key);

            if (!changes.Contains(state.Key))
                throw new InvalidOperationException($"The position '{state.Key}' is in States.cs but nothing draws it.");
        }

        if (changes.FirstOrDefault(key => !declared.Contains(key)) is { } stray)
            throw new InvalidOperationException($"A change is registered for '{stray}', which no row declares.");
    }

    private static void Unique(IEnumerable<string> ids, string what)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in ids)
        {
            if (!Regex.IsMatch(id, "^[a-z0-9-]+$"))
                throw new InvalidOperationException($"{what} '{id}' may hold only a to z, 0 to 9 and '-'.");

            if (!seen.Add(id))
                throw new InvalidOperationException($"{what} '{id}' is there twice.");
        }
    }
}
