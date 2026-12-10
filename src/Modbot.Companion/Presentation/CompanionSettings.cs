using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Modbot.Companion.CloudBackup;
using Modbot.Companion.Clips;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pairing;
using Modbot.Companion.Sounds;
using Modbot.Companion.Talk;
using Modbot.Companion.Voice;

namespace Modbot.Companion.Presentation;

/// <summary>
/// What a moderator can change about the client itself: which page "Pair with a server" opens,
/// whether it checks for newer versions of itself, whether it starts with Windows, whether it
/// draws the headset panel, where its event backup to Modbot Cloud goes, and what its voice says.
/// </summary>
/// <remarks>
/// <para><strong>What this reads and writes.</strong> One file, <c>settings.json</c>, in Modbot's own
/// folder under your user profile — beside <c>pairings.json</c>. It is plain JSON with optional fields:
/// <c>pairingPage</c>, <c>checkForUpdates</c>, <c>startWithWindows</c>, <c>vrchatLogFolder</c>, <c>overlayOn</c>,
/// <c>vrchatColours</c>, <c>overlay</c>, <c>cloud</c>
/// (<c>{ "endpoint": "…", "disabled": true }</c>), <c>voice</c>
/// (<c>{ "on": true, "joins": true, "leaves": true, "flaggedJoins": true, "volume": 80, "outputDevice": "…", "name": "Bella" }</c>)
/// and <c>eventsFilters</c> (the Events page's filter chips, one line each, such as <c>"kind:is:joined,left"</c>).
/// The notification overlay is its own object, <c>notifyOverlay</c>, kept apart from the main overlay's so
/// either can be changed without touching the other.
/// If it is missing or unreadable the defaults are
/// used, except for the colours: a file that is there and does not say which, an unreadable one
/// included, gives VRChat's. The client writes it when a setting is changed, and then changes
/// only that setting's field — the whole <c>voice</c> object for the voice card — leaving anything
/// else in the file as it was. It also writes it at start when the file does not say which colours
/// (<see cref="LoadAtStart"/>). The <c>cloud</c> object is
/// never written by the client; the environment variables <c>MODBOT_CLOUD_ENDPOINT</c> and
/// <c>MODBOT_CLOUD_DISABLED</c> are also read, and win over it (<see cref="CloudSettings"/>).
/// There is also <c>notifications</c>
/// (<c>{ "bleep": true, "volume": 70, "trayNoticesShown": 0 }</c>), written whole the same way, and
/// <c>desktopOverlay</c> (<c>{ "on": true, "shortcut": "mod+alt+m" }</c>), the
/// window that sits over VRChat on a monitor, written whole the same way the voice is. There is
/// also <c>notificationFilters</c>
/// (<c>{ "popUp": ["flagged join"], "sound": ["flagged join"], "voice": ["joined", "left"] }</c>),
/// which kinds of event raise a notification by each of the three ways; and <c>clips</c>
/// (<c>{ "on": false, "minutes": 3, "folder": "…", "keepGigabytes": 5 }</c>), keeping the last few
/// minutes of the screen while VRChat runs — off unless somebody turns it on. Both are written
/// whole the same way too. There is also <c>desktopNotifyOverlay</c>
/// (<c>{ "on": true, "spot": "bottomright", "seconds": 6 }</c>), the notification overlay on a
/// monitor — on for a machine with no settings file yet, and off for one whose file was written
/// before this window existed; and <c>listenForPhrase</c> (<c>{ "on": false }</c>), whether the client listens for a
/// spoken phrase while VRChat runs — off unless somebody turns it on, with an optional
/// <c>"microphone"</c> naming which one to open. Both are written whole the same way.</para>
/// <para>What the headset and the desktop share is saved once, under its own four names
/// (<see cref="SharedOverlaySettings"/>), and not inside <c>overlay</c>, <c>notifyOverlay</c>,
/// <c>desktopOverlay</c> or <c>desktopNotifyOverlay</c>.</para>
/// <para><strong>Nothing here leaves the machine.</strong> The pairing page address is what the client
/// opens in your browser when you press the button; no server is told what it is. The switches decide
/// what the client does; they are not reported anywhere.</para>
/// <para><strong>Why it exists.</strong> The default page is the project's own, which forwards a
/// signed-in moderator to their group's server. A tester with only their own server points the
/// button at <c>https://their-server/pair</c> directly. The update switch is for a group whose policy
/// is to pin a version (M3 9.2). The event backup is on unless the person running the client turns it
/// off here or in the environment (cloud event backup spec 3.1).</para>
/// </remarks>
/// <param name="CheckForUpdates">
/// Whether an installed client asks the release feed for newer versions. On unless
/// <c>"checkForUpdates": false</c> is in the file.
/// </param>
/// <param name="StartWithWindows">
/// "Start Modbot Companion when my computer starts". On unless <c>"startWithWindows": false</c> is in the file,
/// and only acted on by an installed copy.
/// </param>
public sealed record CompanionSettings(Uri PairingPage, bool CheckForUpdates = true, bool StartWithWindows = true)
{
    /// <summary>
    /// VRChat's log folder, when the person running the companion has named one; null to look in
    /// the well-known places (<see cref="LogReading.VRChatLogFolders"/>). Saved from the settings
    /// screen as <c>vrchatLogFolder</c>.
    /// </summary>
    public string? VRChatLogFolder { get; init; }

    /// <summary>
    /// Whether the window's X hides it to the tray (on) or quits (off). On unless
    /// <c>"closeToTray": false</c> is in the file, so a file written before this setting existed
    /// keeps closing to the tray as it always did.
    /// </summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>
    /// Whether the window has a Debug page, from the General card's switch. Off unless
    /// <c>"debugPage": true</c> is in the file. <c>MODBOT_DEBUG_MODE=1</c> shows the page whatever this
    /// says. This setting never opens the test remote: that needs the environment variable
    /// (<see cref="TestRemote.TestRemoteSwitch"/>).
    /// </summary>
    public bool DebugPage { get; init; }

    /// <summary>
    /// Whether the companion tells each paired server how it is doing, from the Settings page's
    /// <strong>Send health to the server</strong> switch. On unless <c>"sendHealth": false</c> is in
    /// the file, so a file written before this setting existed reports as the owner decided
    /// (companion health on the site, 2026-12-05).
    /// </summary>
    public bool SendHealth { get; init; } = true;

    /// <summary>
    /// Whether VRChat is started straight back into its group instance as soon as it closes there,
    /// without the moderator pressing anything. Off unless <c>"rejoinAutomatically": true</c> is in
    /// the file. VRChat logs no clean exit, so a deliberate quit looks the same as a crash.
    /// </summary>
    public bool RejoinAutomatically { get; init; }

    /// <summary>
    /// Where the event backup goes, and whether it is sent: the environment, then the file's
    /// <c>cloud</c> object, then on to <c>https://cloud.modbot.co</c>.
    /// </summary>
    public CloudSettings Cloud { get; init; } = CloudSettings.Default;

    /// <summary>The voice: off until turned on, then which events it speaks, how loud, and through what.</summary>
    public VoiceSettings Voice { get; init; } = VoiceSettings.Default;

    /// <summary>
    /// Which kinds of event raise a notification, and by which of the three ways: the pop-up
    /// overlay, the sound, and the voice. Saved as the <c>notificationFilters</c> object.
    /// </summary>
    public NotificationFilters NotificationFilters { get; init; } = NotificationFilters.Default;

    /// <summary>
    /// The desktop overlay: off until turned on, then the shortcut that brings it up over VRChat
    /// and how solid its background is. Saved as the <c>desktopOverlay</c> object.
    /// </summary>
    public DesktopOverlaySettings DesktopOverlay { get; init; } = SharedOverlaySettings.Default.Feed(DesktopOverlaySettings.Default);

    /// <summary>
    /// What the headset and the desktop share: Modbot's button, how long a pop-up stays, the
    /// opacity and where pop-ups appear. Changed only with <see cref="WithSharedOverlay"/>, which
    /// also puts the values into the settings of each surface.
    /// </summary>
    public SharedOverlaySettings SharedOverlay { get; private init; } = SharedOverlaySettings.Default;

    /// <summary>These settings with the shared values replaced, in <see cref="SharedOverlay"/> and in each surface's copy.</summary>
    public CompanionSettings WithSharedOverlay(SharedOverlaySettings shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        var kept = shared.Clamped();

        return this with
        {
            SharedOverlay = kept,
            DesktopOverlay = kept.Feed(DesktopOverlay),
            NotifyOverlay = kept.Feed(NotifyOverlay),
            DesktopNotifyOverlay = kept.Feed(DesktopNotifyOverlay),
            Overlay = kept.Feed(Overlay),
            OverlayChatSpot = OverlayChatSpot is { } chat ? kept.Feed(chat) : null,
            OverlayChatSpots = OverlayChatSpots.Map(kept.Feed),
        };
    }

    /// <summary>
    /// These settings with pop-ups put on a spot, on both surfaces: a place a hand had put them
    /// is cleared, also when the spot is the one already chosen.
    /// </summary>
    public CompanionSettings WithPopUpSpot(ScreenSpot spot)
    {
        var moved = WithSharedOverlay(SharedOverlay with { PopUpSpot = spot });

        return moved with
        {
            NotifyOverlay = moved.NotifyOverlay with { Placed = null, ResizeAcross = 0f, ResizeDown = 0f },
            DesktopNotifyOverlay = moved.DesktopNotifyOverlay with { Placed = null },
        };
    }

    /// <summary>
    /// Whether the headset panel is drawn at all. On unless <c>"overlayOn": false</c> is in the
    /// file, which is what the Headset card's <strong>On</strong> switch writes.
    /// </summary>
    /// <remarks>
    /// Its own field rather than a member of the <c>overlay</c> object below, because that object
    /// is rewritten whole every time a controller moves the panel, and the switch must not be able
    /// to be lost in one of those writes.
    /// </remarks>
    public bool OverlayOn { get; init; } = true;

    /// <summary>
    /// Whether the headset panels, the desktop overlay window, the desktop pop-ups and the desktop
    /// bubble show the lock and the hand, which is what the Shared card's <strong>Edit
    /// mode</strong> switch writes as <c>"overlayEditMode"</c>. Off unless it says otherwise: once a panel is where its moderator
    /// wants it, the bar is only in the way.
    /// </summary>
    public bool OverlayEditMode { get; init; }

    /// <summary>
    /// Whether the overlay, in the headset and on the desktop, is drawn in the colours of the palette
    /// selected in VRChat rather than Modbot's own, which is what the Shared card's
    /// <strong>Colours</strong> choice writes as <c>"vrchatColours"</c>. When VRChat's palette cannot
    /// be read the overlay is in Modbot's colours whichever way this is set.
    /// <para>A new install has it off. An install that was there before the choice defaulted to
    /// VRChat's colours keeps them: see <see cref="LoadAtStart"/>.</para>
    /// </summary>
    public bool VRChatColours { get; init; }

    /// <summary>
    /// Where the button that shows and hides the headset panel sits, which is what the Headset card's
    /// <strong>Button place</strong> choice writes as <c>"overlayButtonPlace"</c>. The corner of the
    /// view unless the file says <c>"wrist"</c>.
    /// </summary>
    public ButtonPlace OverlayButtonPlace { get; init; } = ButtonPlace.Corner;

    /// <summary>
    /// Where the button was last left in each place, saved as the <c>overlayButtonSpots</c> object
    /// whenever a controller moves it or presses a switch on its bar. A place nobody has moved it
    /// in, and a file with no such object, start from that place's default spot.
    /// </summary>
    public ButtonSpots OverlayButtonSpots { get; init; } = ButtonSpots.None;

    /// <summary>
    /// Where the chat panel was last left, saved as the <c>overlayChatSpot</c> object whenever a
    /// controller moves or resizes it or presses a switch on its bar. Null when nobody has moved it:
    /// the panel then opens at its own default spot.
    /// </summary>
    public OverlayPlacement? OverlayChatSpot { get; init; }

    /// <summary>
    /// Where the chat window on a monitor was last left and how big it was made, saved as the
    /// <c>desktopChatSpot</c> object. Null when nobody has moved it: the window then opens beside
    /// the desktop overlay at its default size.
    /// </summary>
    public DesktopChatSpot? DesktopChatSpot { get; init; }

    /// <summary>
    /// Where each pop-up chat after the first was last left in the headset, by number, saved as the
    /// <c>overlayChatSpots</c> object. The first chat keeps <see cref="OverlayChatSpot"/>.
    /// </summary>
    public ChatSpots<OverlayPlacement> OverlayChatSpots { get; init; } = ChatSpots<OverlayPlacement>.None;

    /// <summary>
    /// Where each pop-up chat window after the first was last left on a monitor, by number, saved as
    /// the <c>desktopChatSpots</c> object. The first chat keeps <see cref="DesktopChatSpot"/>.
    /// </summary>
    public ChatSpots<DesktopChatSpot> DesktopChatSpots { get; init; } = ChatSpots<DesktopChatSpot>.None;

    /// <summary>Where pop-up chat <paramref name="number"/> was last left in the headset, or null when nobody has moved it.</summary>
    public OverlayPlacement? OverlayChatSpotFor(int number)
        => number == 1 ? OverlayChatSpot : OverlayChatSpots.For(number);

    /// <summary>Where pop-up chat <paramref name="number"/>'s window was last left on a monitor, or null when nobody has moved it.</summary>
    public DesktopChatSpot? DesktopChatSpotFor(int number)
        => number == 1 ? DesktopChatSpot : DesktopChatSpots.For(number);

    /// <summary>These settings with where pop-up chat <paramref name="number"/> was left in the headset replaced.</summary>
    public CompanionSettings WithOverlayChatSpot(int number, OverlayPlacement placement)
        => number == 1
            ? this with { OverlayChatSpot = placement }
            : this with { OverlayChatSpots = OverlayChatSpots.With(number, placement.Clamped()) };

    /// <summary>These settings with where pop-up chat <paramref name="number"/>'s window was left on a monitor replaced.</summary>
    public CompanionSettings WithDesktopChatSpot(int number, DesktopChatSpot spot)
        => number == 1
            ? this with { DesktopChatSpot = spot }
            : this with { DesktopChatSpots = DesktopChatSpots.With(number, spot.Clamped()) };

    /// <summary>These settings with pop-up chat <paramref name="number"/>'s window back to no saved spot.</summary>
    public CompanionSettings WithoutDesktopChatSpot(int number)
        => number == 1
            ? this with { DesktopChatSpot = null }
            : this with { DesktopChatSpots = DesktopChatSpots.Without(number) };

    /// <summary>
    /// Modbot's button and Dictate's on a monitor: where a hand left the pair, and its lock and
    /// hand. Saved as the <c>desktopBubble</c> object.
    /// </summary>
    public DesktopBubbleSettings DesktopBubble { get; init; } = DesktopBubbleSettings.Default;

    /// <summary>Each pop-up chat window's own lock and hand, by number, saved as the <c>desktopChatSwitches</c> object.</summary>
    public ChatSpots<ChatSwitches> DesktopChatSwitches { get; init; } = ChatSpots<ChatSwitches>.None;

    /// <summary>
    /// The lock and hand of pop-up chat <paramref name="number"/>'s window. A chat with none of its
    /// own starts from the ones saved with <see cref="DesktopOverlay"/>.
    /// </summary>
    public ChatSwitches DesktopChatSwitchesFor(int number)
        => DesktopChatSwitches.For(number) ?? new ChatSwitches(DesktopOverlay.Locked, DesktopOverlay.ClickThrough);

    /// <summary>These settings with pop-up chat <paramref name="number"/>'s lock and hand replaced.</summary>
    public CompanionSettings WithDesktopChatSwitches(int number, ChatSwitches switches)
        => this with { DesktopChatSwitches = DesktopChatSwitches.With(number, switches) };

    /// <summary>
    /// The stick shortcut for the show and hide button, from the Headset card's <strong>Shortcut</strong>
    /// and <strong>Hold time</strong> choices, written as <c>"overlayButtonStick"</c> (<c>"right"</c>,
    /// <c>"left"</c> or <c>"off"</c>), <c>"overlayButtonDirection"</c> (<c>"back"</c>, <c>"forward"</c>,
    /// <c>"left"</c> or <c>"right"</c>) and <c>"overlayButtonHold"</c> (seconds). The right stick,
    /// pulled back, for five seconds unless the file says otherwise.
    /// </summary>
    public ButtonShortcut OverlayButtonShortcut { get; init; } = ButtonShortcut.Default;

    /// <summary>
    /// How fast a carried panel's thumbstick pushes and pulls it, 1 to 10, from the Headset card's
    /// <strong>Push speed</strong> slider as <c>"overlayPushSpeed"</c>. Each step is 1.15 centimetres
    /// per poll at full push (see <see cref="PushStep"/>).
    /// </summary>
    public int OverlayPushSpeed { get; init; } = DefaultPushSpeed;

    public const int DefaultPushSpeed = 3;

    public const int MinPushSpeed = 1;

    public const int MaxPushSpeed = 10;

    /// <summary>The push speed inside its bounds.</summary>
    public static int ClampPushSpeed(int speed) => Math.Clamp(speed, MinPushSpeed, MaxPushSpeed);

    /// <summary>
    /// The Push speed slider's 1 to 10 as metres per poll at full push: 1.15 centimetres a step,
    /// 15% more than the centimetre it was, which the owner found slightly slow while carrying.
    /// </summary>
    public static float PushStep(int speed) => ClampPushSpeed(speed) * 0.0115f;

    /// <summary>
    /// How lightly a squeeze takes hold of a panel, 1 to 14, from the Headset card's
    /// <strong>Grip sensitivity</strong> slider as <c>"overlayGripSensitivity"</c>. A higher number
    /// is a lighter squeeze; each step is a twentieth of the grip's travel, from 0.75 at 1 down to
    /// 0.1 at 14 (<see cref="GripTake"/>). The default of 10 is 0.3, the same as XSOverlay.
    /// </summary>
    public int OverlayGripSensitivity { get; init; } = DefaultGripSensitivity;

    public const int DefaultGripSensitivity = 10;

    public const int MinGripSensitivity = 1;

    public const int MaxGripSensitivity = 14;

    /// <summary>The grip sensitivity inside its bounds.</summary>
    public static int ClampGripSensitivity(int level) => Math.Clamp(level, MinGripSensitivity, MaxGripSensitivity);

    /// <summary>
    /// How far the grip has to be squeezed, of its full travel, to take hold of a panel at a
    /// sensitivity: 0.75 at the lowest, 0.1 at the highest, a twentieth for each step.
    /// </summary>
    public static float GripTake(int level)
        => (float)Math.Round(0.8 - (ClampGripSensitivity(level) * 0.05), 2);

    /// <summary>
    /// Where the headset panel is and how big. Saved as the <c>overlay</c> object whenever a
    /// controller moves it or the settings page changes it, so it is where it was left.
    /// </summary>
    public OverlayPlacement Overlay { get; init; } = SharedOverlaySettings.Default.Feed(OverlayPlacement.MainPanelDefault);

    /// <summary>
    /// The notification overlay: whether it is drawn, where on the screen it sits, how big, and
    /// how long one pop-up stays. Saved as the <c>notifyOverlay</c> object.
    /// </summary>
    /// <remarks>
    /// Its switch lives inside the object, unlike the main overlay's, because nothing but the
    /// Alerts page ever writes this one — a controller cannot move it, so there is no write it
    /// could be lost in (two overlay modes design §5).
    /// </remarks>
    public NotifyOverlaySettings NotifyOverlay { get; init; } = SharedOverlaySettings.Default.Feed(NotifyOverlaySettings.Default);

    /// <summary>
    /// The Events page's filter chips, saved as <c>eventsFilters</c> whenever the bar changes,
    /// so the page opens the way it was left.
    /// </summary>
    public EventFilterSet EventsFilters { get; init; } = EventFilterSet.Empty;

    /// <summary>
    /// Being told things on this PC: the short sound, its own volume, and how many times the tray
    /// notice has been shown. Saved as the <c>notifications</c> object.
    /// </summary>
    public NotificationSettings Notifications { get; init; } = NotificationSettings.Default;

    /// <summary>
    /// Keeping the last few minutes of VRChat's window and its sound while VRChat runs: off until
    /// turned on, then how many minutes, whether Discord's sound goes in too, where saved clips go
    /// and how much room they may take. Saved as the <c>clips</c> object.
    /// </summary>
    /// <remarks>
    /// Off is the default and a missing object means off, so a client that is updated into a
    /// version that can record does not start recording. See the clips design spec, §2. Discord's
    /// sound is its own field and is off in the same way, and there is no field anywhere for the
    /// machine's own sound (§14).
    /// </remarks>
    public ClipSettings Clips { get; init; } = ClipSettings.Default;

    /// <summary>
    /// The notification overlay on a monitor: whether it is drawn, which corner of the screen it
    /// sits in and how long one notification stays. Saved as the <c>desktopNotifyOverlay</c>
    /// object, and on unless the file says otherwise or predates it
    /// (<see cref="DesktopNotifySettings.NotAskedFor"/>).
    /// </summary>
    public DesktopNotifySettings DesktopNotifyOverlay { get; init; } = SharedOverlaySettings.Default.Feed(DesktopNotifySettings.Default);

    /// <summary>
    /// Listening for a spoken phrase while VRChat runs, so a clip can be saved from inside a
    /// headset. Saved as the <c>listenForPhrase</c> object.
    /// </summary>
    /// <remarks>
    /// Off is the default and a missing object means off, so a client that is updated into a
    /// version that can listen does not open a microphone. See the listening design spec, §4.
    /// </remarks>
    public ListeningSettings Listening { get; init; } = ListeningSettings.Default;

    /// <summary>
    /// Talk in Discord / Talk in VRChat: on or off, the two keys pressed for Discord and the three hotkeys. Saved as
    /// the <c>talk</c> object. Off and no keys unless the file says otherwise.
    /// </summary>
    public TalkSettings Talk { get; init; } = TalkSettings.Default;

    /// <summary>
    /// my.modbot.co's redirect route, pointed at <c>/pair</c>: it picks one of the moderator's saved
    /// servers and opens that server's own pairing page.
    /// </summary>
    public const string DefaultPairingPage = "https://my.modbot.co/go?redir=/pair";

    public const string StartWithWindowsField = "startWithWindows";

    public const string CloseToTrayField = "closeToTray";

    public const string DebugPageField = "debugPage";

    public const string SendHealthField = "sendHealth";

    public const string RejoinAutomaticallyField = "rejoinAutomatically";

    public const string VRChatLogFolderField = "vrchatLogFolder";

    public const string OverlayOnField = "overlayOn";

    public const string OverlayEditModeField = "overlayEditMode";

    public const string OverlayPushSpeedField = "overlayPushSpeed";

    public const string OverlayGripSensitivityField = "overlayGripSensitivity";

    public const string VRChatColoursField = "vrchatColours";

    /// <summary>What <see cref="VRChatColoursField"/> was called before. Read, and rewritten under the new name.</summary>
    private const string OldVRChatColoursField = "overlayVRChatLook";

    public const string OverlayButtonPlaceField = "overlayButtonPlace";

    public const string ShowModbotButtonField = "showModbotButton";

    public const string PopUpSecondsField = "popUpSeconds";

    public const string OverlayOpacityField = "overlayOpacity";

    public const string PopUpSpotField = "popUpSpot";

    /// <summary>Where the headset's button switch was saved before it became <see cref="ShowModbotButtonField"/>.</summary>
    private const string OldOverlayButtonOnField = "overlayButtonOn";

    public const string OverlayButtonSpotsField = "overlayButtonSpots";

    public const string OverlayChatSpotField = "overlayChatSpot";

    public const string DesktopChatSpotField = "desktopChatSpot";

    public const string OverlayChatSpotsField = "overlayChatSpots";

    public const string DesktopChatSpotsField = "desktopChatSpots";

    public const string DesktopBubbleField = "desktopBubble";

    public const string DesktopChatSwitchesField = "desktopChatSwitches";

    public const string OverlayButtonStickField = "overlayButtonStick";

    public const string OverlayButtonDirectionField = "overlayButtonDirection";

    public const string OverlayButtonHoldField = "overlayButtonHold";

    public const string OverlayField = "overlay";

    public const string NotifyOverlayField = "notifyOverlay";

    public const string VoiceField = "voice";

    public const string NotificationFiltersField = "notificationFilters";

    public const string DesktopOverlayField = "desktopOverlay";

    public const string EventsFiltersField = "eventsFilters";

    public const string NotificationsField = "notifications";

    public const string ClipsField = "clips";

    public const string DesktopNotifyOverlayField = "desktopNotifyOverlay";

    public const string ListeningField = "listenForPhrase";

    public const string TalkField = "talk";

    public static CompanionSettings Default { get; } = new(new Uri(DefaultPairingPage));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// How the file is written: indented, and without the escaping the default encoder applies to
    /// characters that only matter inside a web page. A shortcut would otherwise be saved as
    /// <c>mod+alt+m</c>, and this file is meant to be one a moderator can open and edit.
    /// </summary>
    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The default location: <c>settings.json</c> in Modbot's folder, normally <c>%APPDATA%\Modbot</c>.</summary>
    /// <param name="dataFolder">Modbot's own folder (<see cref="Startup.DataFolder"/>).</param>
    public static string DefaultPath(string dataFolder)
        => Path.Combine(dataFolder, "settings.json");

    /// <summary>
    /// Reads the file and the two Cloud environment variables. A missing or unreadable file counts as
    /// empty, except that an unreadable one gives VRChat's colours, as any file that is there and
    /// does not say which does. Never throws for a bad file: a typo in a settings file must not stop
    /// the client reporting.
    /// </summary>
    /// <param name="environment">Reads one environment variable. Null reads this process's own.</param>
    public static CompanionSettings Load(string path, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;

        var shape = ReadFile(path);
        var voice = FromShape(shape?.Voice);

        var settings = FromPairingPage(shape?.PairingPage) with
        {
            CheckForUpdates = shape?.CheckForUpdates ?? true,
            StartWithWindows = shape?.StartWithWindows ?? true,
            CloseToTray = shape?.CloseToTray ?? true,
            DebugPage = shape?.DebugPage ?? false,
            SendHealth = shape?.SendHealth ?? true,
            RejoinAutomatically = shape?.RejoinAutomatically ?? false,
            VRChatLogFolder = string.IsNullOrWhiteSpace(shape?.VRChatLogFolder) ? null : shape.VRChatLogFolder.Trim(),
            Cloud = CloudSettings.Resolve(shape?.Cloud?.Endpoint, shape?.Cloud?.Disabled, environment),
            OverlayOn = shape?.OverlayOn ?? true,
            OverlayEditMode = shape?.OverlayEditMode ?? false,
            OverlayPushSpeed = ClampPushSpeed(shape?.OverlayPushSpeed ?? DefaultPushSpeed),
            OverlayGripSensitivity = ClampGripSensitivity(shape?.OverlayGripSensitivity ?? DefaultGripSensitivity),
            // A settings file that does not say is from before Modbot's colours were the default.
            VRChatColours = shape?.VRChatColours ?? shape?.OverlayVRChatLook ?? File.Exists(path),
            OverlayButtonPlace = OverlayButton.Parse(shape?.OverlayButtonPlace),
            OverlayButtonSpots = ButtonSpots.FromJson(shape?.OverlayButtonSpots),
            OverlayChatSpot = shape?.OverlayChatSpot is { } chatSpot ? OverlayPlacement.FromJson(chatSpot) : null,
            DesktopChatSpot = DesktopChatSpot.FromJson(shape?.DesktopChatSpot),
            OverlayChatSpots = ChatSpots<OverlayPlacement>.FromJson(
                shape?.OverlayChatSpots, spot => spot is JsonObject ? OverlayPlacement.FromJson(spot) : null),
            DesktopChatSpots = ChatSpots<DesktopChatSpot>.FromJson(shape?.DesktopChatSpots, DesktopChatSpot.FromJson),
            DesktopBubble = DesktopBubbleSettings.FromJson(shape?.DesktopBubble),
            DesktopChatSwitches = ChatSpots<ChatSwitches>.FromJson(shape?.DesktopChatSwitches, ChatSwitches.FromJson, first: 1),
            OverlayButtonShortcut = new ButtonShortcut(
                ButtonShortcut.ParseStick(shape?.OverlayButtonStick),
                ButtonShortcut.ParseDirection(shape?.OverlayButtonDirection),
                ButtonShortcut.ClampSeconds(shape?.OverlayButtonHold)),
            Overlay = shape?.Overlay is null ? OverlayPlacement.MainPanelDefault : OverlayPlacement.FromJson(shape.Overlay),
            NotifyOverlay = NotifyOverlaySettings.FromJson(shape?.NotifyOverlay),
            Voice = voice,
            NotificationFilters = NotificationFilters.FromJson(shape?.NotificationFilters, voice),
            DesktopOverlay = FromShape(shape?.DesktopOverlay),
            EventsFilters = EventFilterSet.FromJson(shape?.EventsFilters),
            Notifications = FromShape(shape?.Notifications),
            Clips = FromShape(shape?.Clips),
            // The notification overlay on a monitor is on by default, and a default is only a
            // default on a first run. A machine that already has a settings file has been set up
            // by somebody, and a window appearing over whatever is on their screen at the next
            // update would be a change rather than a default, so a file that exists and says
            // nothing about this window means off.
            DesktopNotifyOverlay = DesktopNotifySettings.FromJson(
                shape?.DesktopNotifyOverlay,
                shape is null ? DesktopNotifySettings.Default : DesktopNotifySettings.NotAskedFor),
            Listening = FromShape(shape?.Listening),
            Talk = FromShape(shape?.Talk),
        };

        return settings.WithSharedOverlay(ReadSharedOverlay(shape));
    }

    private static SharedOverlaySettings ReadSharedOverlay(FileShape? shape, ICollection<string>? notes = null)
        => SharedOverlaySettings.Read(
            new SharedOverlaySettings.SavedValues(
                shape?.ShowModbotButton, shape?.PopUpSeconds, shape?.OverlayOpacity, shape?.PopUpSpot),
            new SharedOverlaySettings.OldValues(
                shape?.OverlayButtonOn,
                shape?.DesktopOverlay?.ShowButton,
                shape?.Overlay,
                shape?.NotifyOverlay,
                shape?.DesktopNotifyOverlay,
                shape?.DesktopOverlay?.Opacity),
            notes);

    /// <summary>Whether the file still has a value in an old place while one of the shared values has not been written.</summary>
    private static bool HasOldOverlayValues(FileShape shape)
        => (shape.ShowModbotButton is null || shape.PopUpSeconds is null
                || shape.OverlayOpacity is null || shape.PopUpSpot is null)
            && (shape.OverlayButtonOn is not null
                || shape.DesktopOverlay?.ShowButton is not null
                || shape.DesktopOverlay?.Opacity is not null
                || HasAny(shape.Overlay, "opacity")
                || HasAny(shape.NotifyOverlay, "spot", "seconds", "opacity")
                || HasAny(shape.DesktopNotifyOverlay, "spot", "seconds"));

    private static bool HasAny(JsonObject? json, params string[] names)
        => json is not null && names.Any(json.ContainsKey);

    private static void WriteSharedOverlay(JsonObject root, SharedOverlaySettings shared)
    {
        var kept = shared.Clamped();
        root[ShowModbotButtonField] = kept.ShowButton;
        root[PopUpSecondsField] = kept.PopUpSeconds;
        root[OverlayOpacityField] = kept.Opacity;
        root[PopUpSpotField] = kept.PopUpSpot.ToString().ToLowerInvariant();
    }

    private static void RemoveOldOverlayValues(JsonObject root)
    {
        root.Remove(OldOverlayButtonOnField);

        if (root[DesktopOverlayField] is JsonObject desktop)
            _ = Without(desktop, "showButton", "opacity");

        if (root[OverlayField] is JsonObject panel)
            _ = Without(panel, "opacity");

        if (root[NotifyOverlayField] is JsonObject popUps)
            _ = Without(popUps, "spot", "seconds", "opacity");

        if (root[DesktopNotifyOverlayField] is JsonObject desktopPopUps)
            _ = Without(desktopPopUps, "spot", "seconds");
    }

    /// <summary>The same object with these names taken out: the values that are saved once for both surfaces.</summary>
    private static JsonObject Without(JsonObject json, params string[] names)
    {
        foreach (var name in names)
            json.Remove(name);

        return json;
    }

    /// <summary>
    /// <see cref="Load"/> for the start of the client, before anything else writes the file: when
    /// the file does not say which colours the overlay is in, that is decided once and written down.
    /// A choice saved under the old name is kept. Otherwise an install that has a settings file or a
    /// pairings file was there already, with VRChat's colours as its default, and keeps them; with
    /// neither it is new and gets Modbot's. A file that still saves a shared value in an old place,
    /// once for the headset and once for the desktop, is rewritten with one value each
    /// (<see cref="SharedOverlaySettings"/>).
    /// </summary>
    /// <remarks>
    /// Neither file alone will do: <c>settings.json</c> is only written once somebody changes a
    /// setting, so a client can be paired for months without one. A file that cannot be read is
    /// left alone.
    /// </remarks>
    /// <param name="path">The settings file.</param>
    /// <param name="pairingsPath">The pairings file. Only whether it is there is looked at.</param>
    /// <param name="environment">As in <see cref="Load"/>.</param>
    /// <param name="log">Gets one line for each shared value that was saved twice and differed, saying which won.</param>
    public static CompanionSettings LoadAtStart(
        string path,
        string pairingsPath,
        Func<string, string?>? environment = null,
        Action<string>? log = null)
    {
        var settings = Load(path, environment);
        var shape = ReadFile(path);
        var fileThere = File.Exists(path);

        if (fileThere && shape is null)
            return settings;

        var decideColours = shape?.VRChatColours is null;
        var merge = shape is not null && HasOldOverlayValues(shape);

        if (!decideColours && !merge)
            return settings;

        if (merge)
        {
            var notes = new List<string>();
            _ = ReadSharedOverlay(shape, notes);

            foreach (var note in notes)
                log?.Invoke(note);
        }

        var vrchat = shape?.VRChatColours
            ?? shape?.OverlayVRChatLook
            ?? (fileThere || File.Exists(pairingsPath));

        // A write that fails changes nothing, and the same is decided at the next start.
        _ = Rewrite(path, root =>
        {
            if (decideColours)
            {
                root.Remove(OldVRChatColoursField);
                root[VRChatColoursField] = vrchat;
            }

            if (merge)
            {
                WriteSharedOverlay(root, settings.SharedOverlay);
                RemoveOldOverlayValues(root);
            }

            // With no file the notification overlay on a monitor is on, and a file that says
            // nothing about it means off, so a file made here has to say.
            if (!fileThere)
                root[DesktopNotifyOverlayField] = Without(settings.DesktopNotifyOverlay.ToJson(), "spot", "seconds");
        });

        return settings with { VRChatColours = vrchat };
    }

    /// <summary>
    /// Writes what the headset and the desktop share, each value under its own name, keeping every
    /// other field in the file. A file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveSharedOverlay(string path, SharedOverlaySettings shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        return Rewrite(path, root => WriteSharedOverlay(root, shared));
    }

    private static TalkSettings FromShape(TalkShape? talk) => talk is null
        ? TalkSettings.Default
        : new TalkSettings(
            talk.On ?? false,
            talk.DiscordMuteKey,
            talk.DiscordDeafenKey,
            talk.SwapHotkey,
            talk.MuteHotkey,
            talk.DeafenHotkey).Cleaned();

    /// <summary>
    /// Writes the whole <c>talk</c> object, keeping every other field in the file. The same rules as
    /// <see cref="SaveListening"/>: a file that cannot be read as JSON is left alone, and a key that
    /// is not recorded is left out of the file rather than written as empty.
    /// </summary>
    public static bool SaveTalk(string path, TalkSettings talk)
    {
        ArgumentNullException.ThrowIfNull(talk);

        var cleaned = talk.Cleaned();
        var shape = new JsonObject { ["on"] = cleaned.On };

        if (cleaned.DiscordMuteKey is not null)
            shape["discordMuteKey"] = cleaned.DiscordMuteKey;

        if (cleaned.DiscordDeafenKey is not null)
            shape["discordDeafenKey"] = cleaned.DiscordDeafenKey;

        if (cleaned.SwapHotkey is not null)
            shape["swapHotkey"] = cleaned.SwapHotkey;

        if (cleaned.MuteHotkey is not null)
            shape["muteHotkey"] = cleaned.MuteHotkey;

        if (cleaned.DeafenHotkey is not null)
            shape["deafenHotkey"] = cleaned.DeafenHotkey;

        return SaveField(path, TalkField, shape);
    }

    private static ListeningSettings FromShape(ListeningShape? listening) => listening is null
        ? ListeningSettings.Default
        : new ListeningSettings(
            listening.On ?? false,
            string.IsNullOrWhiteSpace(listening.Microphone) ? null : listening.Microphone.Trim());

    /// <summary>
    /// Writes the whole <c>listenForPhrase</c> object, keeping every other field in the file. The
    /// same rules as <see cref="SaveClips"/>: a file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveListening(string path, ListeningSettings listening)
    {
        ArgumentNullException.ThrowIfNull(listening);

        var shape = new JsonObject { ["on"] = listening.On };

        // Left out when it is the Windows default, the same rule the clips folder follows: the
        // file says nothing rather than pinning a device id that would then stop following the
        // machine.
        if (!string.IsNullOrWhiteSpace(listening.MicrophoneId))
            shape["microphone"] = listening.MicrophoneId;

        return SaveField(path, ListeningField, shape);
    }

    /// <summary>
    /// Writes the whole <c>desktopNotifyOverlay</c> object, keeping every other field in the file.
    /// The same rules as <see cref="SaveNotifyOverlay"/>: a file that cannot be read as JSON is
    /// left alone.
    /// </summary>
    public static bool SaveDesktopNotifyOverlay(string path, DesktopNotifySettings desktopNotifyOverlay)
    {
        ArgumentNullException.ThrowIfNull(desktopNotifyOverlay);
        return SaveField(path, DesktopNotifyOverlayField, Without(desktopNotifyOverlay.ToJson(), "spot", "seconds"));
    }

    /// <summary>The settings file's field for the time the last test clip passed.</summary>
    public const string ClipTestPassedField = "clipTestPassed";

    /// <summary>The settings file's field for the role takes a pop-up was already shown for.</summary>
    public const string SeenTakesField = "seenTakes";

    /// <summary>How many seen takes are kept; older ones are dropped.</summary>
    public const int KeepSeenTakes = 200;

    /// <summary>
    /// The time the last test clip passed, or null when none did or the file cannot be read. Kept so
    /// a restart with VRChat closed still reports the pass (issue #44, 2026-12-06).
    /// </summary>
    public static DateTimeOffset? LoadClipTestPassed(string path) =>
        ReadField(path, ClipTestPassedField) is JsonValue value && value.TryGetValue<string>(out var text)
            && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var when)
            ? when
            : null;

    /// <summary>Saves when the last test clip passed, or forgets it with null. Other fields are kept.</summary>
    public static bool SaveClipTestPassed(string path, DateTimeOffset? passedAt) =>
        SaveField(path, ClipTestPassedField, passedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The ids of the role takes a pop-up was already shown for. Empty when none or unreadable.</summary>
    public static IReadOnlyList<string> LoadSeenTakes(string path) =>
        ReadField(path, SeenTakesField) is JsonArray array
            ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var id) ? id : null).OfType<string>().ToList()
            : [];

    /// <summary>Saves the role takes already shown, newest last, keeping the last <see cref="KeepSeenTakes"/>.</summary>
    public static bool SaveSeenTakes(string path, IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var array = new JsonArray();
        foreach (var id in ids.Skip(Math.Max(0, ids.Count - KeepSeenTakes)))
            array.Add(id);

        return SaveField(path, SeenTakesField, array);
    }

    private static JsonNode? ReadField(string path, string field)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root ? root[field] : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ClipSettings FromShape(ClipsShape? clips) => clips is null
        ? ClipSettings.Default
        : new ClipSettings(
            clips.On ?? false,
            ClipSettings.ClampMinutes(clips.Minutes ?? ClipSettings.DefaultMinutes),
            string.IsNullOrWhiteSpace(clips.Folder) ? null : clips.Folder.Trim(),
            ClipSettings.ClampKeepGigabytes(clips.KeepGigabytes ?? ClipSettings.DefaultKeepGigabytes),
            clips.DiscordSound ?? false,
            clips.TellServer ?? false,
            clips.SendForActions ?? false,
            clips.SaveOnCrash ?? false,
            clips.SaveOnHelp ?? false,
            ClipSettings.ClampVolume(clips.VRChatVolume ?? ClipSettings.DefaultVolume),
            ClipSettings.ClampVolume(clips.DiscordVolume ?? ClipSettings.DefaultVolume));

    /// <summary>
    /// Writes the whole <c>clips</c> object, keeping every other field in the file. The same rules
    /// as <see cref="SaveVoice"/>: a file that cannot be read as JSON is left alone. The folder is
    /// left out when it is the usual one, so the file says nothing rather than pinning a path that
    /// would then stop following the machine.
    /// </summary>
    public static bool SaveClips(string path, ClipSettings clips)
    {
        ArgumentNullException.ThrowIfNull(clips);

        var shape = new JsonObject
        {
            ["on"] = clips.On,
            ["minutes"] = ClipSettings.ClampMinutes(clips.Minutes),
            ["keepGigabytes"] = ClipSettings.ClampKeepGigabytes(clips.KeepGigabytes),

            // Always written, false included, so a file somebody opens says plainly whether
            // Discord's sound is being recorded rather than leaving them to know the default.
            ["discordSound"] = clips.DiscordSound,

            // The same reasoning: whether a paired server hears that a clip was saved is
            // something a person opening the file should be able to read, not work out.
            ["tellServer"] = clips.TellServer,

            // The same again for the one switch that lets a clip leave the PC.
            ["sendForActions"] = clips.SendForActions,

            // And again for the two that save a clip without a press.
            ["saveOnCrash"] = clips.SaveOnCrash,
            ["saveOnHelp"] = clips.SaveOnHelp,

            // Always written, 100 included, for the same reason as the boxes above.
            ["vrchatVolume"] = ClipSettings.ClampVolume(clips.VRChatVolume),
            ["discordVolume"] = ClipSettings.ClampVolume(clips.DiscordVolume),
        };

        if (!string.IsNullOrWhiteSpace(clips.Folder))
            shape["folder"] = clips.Folder.Trim();

        return SaveField(path, ClipsField, shape);
    }

    /// <summary>
    /// Writes the Events page's chips as the <c>eventsFilters</c> array, keeping every other
    /// field. No chips removes the field, so the file says nothing rather than saying <c>[]</c>.
    /// </summary>
    public static bool SaveEventsFilters(string path, EventFilterSet filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return SaveField(path, EventsFiltersField, filters.ToJson());
    }

    /// <summary>
    /// Writes the panel's placement as the <c>overlay</c> object, keeping every other field. The
    /// opacity is not part of it (<see cref="SaveSharedOverlay"/>).
    /// </summary>
    public static bool SaveOverlay(string path, OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return SaveField(path, OverlayField, Without(placement.Clamped().ToJson(), "opacity"));
    }

    /// <summary>Writes where the button was left in each place as the <c>overlayButtonSpots</c> object, keeping every other field.</summary>
    public static bool SaveOverlayButtonSpots(string path, ButtonSpots spots)
    {
        ArgumentNullException.ThrowIfNull(spots);
        return SaveField(path, OverlayButtonSpotsField, spots.ToJson());
    }

    /// <summary>Writes where the chat panel was left as the <c>overlayChatSpot</c> object, keeping every other field.</summary>
    public static bool SaveOverlayChatSpot(string path, OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return SaveField(path, OverlayChatSpotField, placement.Clamped().ToJson());
    }

    /// <summary>Writes where the chat window on a monitor was left and its size as the <c>desktopChatSpot</c> object, keeping every other field.</summary>
    public static bool SaveDesktopChatSpot(string path, DesktopChatSpot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        return SaveField(path, DesktopChatSpotField, spot.ToJson());
    }

    /// <summary>Takes the <c>desktopChatSpot</c> object out of the file, keeping every other field: the first chat window is back to its first spot and size.</summary>
    public static bool ForgetDesktopChatSpot(string path) => SaveField(path, DesktopChatSpotField, null);

    /// <summary>Writes where the later pop-up chats were left in the headset as the <c>overlayChatSpots</c> object, keeping every other field.</summary>
    public static bool SaveOverlayChatSpots(string path, ChatSpots<OverlayPlacement> spots)
    {
        ArgumentNullException.ThrowIfNull(spots);
        return SaveField(path, OverlayChatSpotsField, spots.ToJson(placement => placement.Clamped().ToJson()));
    }

    /// <summary>Writes where the later pop-up chat windows were left on a monitor as the <c>desktopChatSpots</c> object, keeping every other field.</summary>
    public static bool SaveDesktopChatSpots(string path, ChatSpots<DesktopChatSpot> spots)
    {
        ArgumentNullException.ThrowIfNull(spots);
        return SaveField(path, DesktopChatSpotsField, spots.ToJson(spot => spot.ToJson()));
    }

    /// <summary>
    /// Writes the whole <c>desktopOverlay</c> object, keeping every other field in the file. A
    /// shortcut nobody could register is not written: the file would then hold a combination the
    /// client silently ignores.
    /// </summary>
    public static bool SaveDesktopOverlay(string path, DesktopOverlaySettings desktopOverlay)
    {
        ArgumentNullException.ThrowIfNull(desktopOverlay);

        var shape = new JsonObject
        {
            ["on"] = desktopOverlay.On,
            ["shortcut"] = desktopOverlay.ShortcutOrDefault,
            ["locked"] = desktopOverlay.Locked,
            ["clickThrough"] = desktopOverlay.ClickThrough,
            ["dictateShortcut"] = desktopOverlay.DictateShortcutOrNone,
            ["wide"] = DesktopPanelSize.Clamp(desktopOverlay.Wide),
            ["tall"] = DesktopPanelSize.Clamp(desktopOverlay.Tall),
        };

        if (desktopOverlay.Placed is not null)
            shape["placed"] = desktopOverlay.Placed.ToJson();

        return SaveField(path, DesktopOverlayField, shape);
    }

    /// <summary>Writes where the button pair on a monitor was left and its two switches as the <c>desktopBubble</c> object, keeping every other field.</summary>
    public static bool SaveDesktopBubble(string path, DesktopBubbleSettings bubble)
    {
        ArgumentNullException.ThrowIfNull(bubble);
        return SaveField(path, DesktopBubbleField, bubble.ToJson());
    }

    /// <summary>Writes each pop-up chat window's lock and hand as the <c>desktopChatSwitches</c> object, keeping every other field.</summary>
    public static bool SaveDesktopChatSwitches(string path, ChatSpots<ChatSwitches> switches)
    {
        ArgumentNullException.ThrowIfNull(switches);
        return SaveField(path, DesktopChatSwitchesField, switches.ToJson(one => one.ToJson()));
    }

    private static DesktopOverlaySettings FromShape(DesktopOverlayShape? desktopOverlay) => desktopOverlay is null
        ? DesktopOverlaySettings.Default
        : new DesktopOverlaySettings(
            desktopOverlay.On ?? false,
            string.IsNullOrWhiteSpace(desktopOverlay.Shortcut)
                ? DesktopOverlaySettings.DefaultShortcut
                : desktopOverlay.Shortcut.Trim(),
            DesktopOverlaySettings.ClampOpacity(desktopOverlay.Opacity ?? DesktopOverlaySettings.DefaultOpacity),
            desktopOverlay.Locked ?? false,
            desktopOverlay.ClickThrough ?? false,
            desktopOverlay.ShowButton ?? true,
            string.IsNullOrWhiteSpace(desktopOverlay.DictateShortcut) ? null : desktopOverlay.DictateShortcut.Trim(),
            DesktopPanelSize.Clamp(desktopOverlay.Wide ?? 1),
            DesktopPanelSize.Clamp(desktopOverlay.Tall ?? 1),
            DesktopPoint.FromJson(desktopOverlay.Placed));

    /// <summary>
    /// Writes the whole <c>notifyOverlay</c> object, keeping every other field in the file. The
    /// same rules as <see cref="SaveSwitch"/>: a file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveNotifyOverlay(string path, NotifyOverlaySettings notifyOverlay)
    {
        ArgumentNullException.ThrowIfNull(notifyOverlay);
        return SaveField(path, NotifyOverlayField, Without(notifyOverlay.ToJson(), "spot", "seconds", "opacity"));
    }

    private static VoiceSettings FromShape(VoiceShape? voice) => voice is null
        ? VoiceSettings.Default
        : new VoiceSettings(
            voice.On ?? false,
            voice.Joins ?? true,
            voice.Leaves ?? true,
            voice.FlaggedJoins ?? true,
            VoiceSettings.ClampVolume(voice.Volume ?? VoiceSettings.DefaultVolume),
            string.IsNullOrWhiteSpace(voice.OutputDevice) ? null : voice.OutputDevice.Trim(),
            string.IsNullOrWhiteSpace(voice.Name) ? VoiceModel.DefaultName : voice.Name.Trim());

    /// <summary>
    /// Writes the whole <c>voice</c> object, keeping every other field in the file. The same rules
    /// as <see cref="SaveSwitch"/>: a file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveVoice(string path, VoiceSettings voice)
    {
        ArgumentNullException.ThrowIfNull(voice);

        var shape = new JsonObject
        {
            ["on"] = voice.On,
            ["joins"] = voice.Joins,
            ["leaves"] = voice.Leaves,
            ["flaggedJoins"] = voice.FlaggedJoins,
            ["volume"] = VoiceSettings.ClampVolume(voice.Volume),
            ["name"] = string.IsNullOrWhiteSpace(voice.VoiceName) ? VoiceModel.DefaultName : voice.VoiceName.Trim(),
        };

        if (!string.IsNullOrWhiteSpace(voice.OutputDeviceId))
            shape["outputDevice"] = voice.OutputDeviceId.Trim();

        return SaveField(path, VoiceField, shape);
    }

    /// <summary>
    /// Writes the whole <c>notificationFilters</c> object, keeping every other field in the file.
    /// The same rules as <see cref="SaveVoice"/>: a file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveNotificationFilters(string path, NotificationFilters filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return SaveField(path, NotificationFiltersField, filters.ToJson());
    }

    private static NotificationSettings FromShape(NotificationsShape? notifications) => notifications is null
        ? NotificationSettings.Default
        : new NotificationSettings(
            notifications.Bleep ?? true,
            NotificationSettings.ClampVolume(notifications.Volume ?? NotificationSettings.DefaultVolume),
            Math.Clamp(notifications.TrayNoticesShown ?? 0, 0, NotificationSettings.TrayNoticesToShow),
            string.IsNullOrWhiteSpace(notifications.Sound) ? null : notifications.Sound.Trim(),
            NotificationSettings.ClampBuzzStrength(notifications.BuzzStrength ?? NotificationSettings.DefaultBuzzStrength));

    /// <summary>
    /// Writes the whole <c>notifications</c> object, keeping every other field in the file. The
    /// same rules as <see cref="SaveVoice"/>: a file that cannot be read as JSON is left alone.
    /// </summary>
    public static bool SaveNotifications(string path, NotificationSettings notifications)
    {
        ArgumentNullException.ThrowIfNull(notifications);

        var shape = new JsonObject
        {
            ["bleep"] = notifications.Bleep,
            ["volume"] = NotificationSettings.ClampVolume(notifications.Volume),
            ["trayNoticesShown"] = Math.Clamp(notifications.TrayNoticesShown, 0, NotificationSettings.TrayNoticesToShow),
            ["buzzStrength"] = NotificationSettings.ClampBuzzStrength(notifications.BuzzStrength),
        };

        // Left out when there is none, so the file says nothing rather than saying "" — the same
        // rule the clips folder follows.
        if (notifications.SoundOrNone is { } sound)
            shape["sound"] = sound;

        return SaveField(path, NotificationsField, shape);
    }

    private static FileShape? ReadFile(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<FileShape>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes one switch to the file, keeping every other field in it. Returns false, and changes
    /// nothing, when the file cannot be read as JSON or cannot be written: a hand-edited file with a
    /// typo is not overwritten.
    /// </summary>
    /// <summary>Rewrites one whole-number field and leaves the rest of the file as it was.</summary>
    public static bool SaveNumber(string path, string field, int value)
        => SaveField(path, field, JsonValue.Create(value));

    public static bool SaveSwitch(string path, string field, bool value)
        => SaveField(path, field, JsonValue.Create(value));

    /// <summary>
    /// Writes one text field the same way. Blank removes the field, so the file says nothing
    /// rather than saying "".
    /// </summary>
    public static bool SaveText(string path, string field, string? value)
        => SaveField(path, field, string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value.Trim()));

    private static bool SaveField(string path, string field, JsonNode? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);

        return Rewrite(path, root =>
        {
            if (value is null)
                root.Remove(field);
            else
                root[field] = value;
        });
    }

    private static bool Rewrite(string path, Action<JsonObject> change)
    {
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject existing)
                    return false;

                root = existing;
            }
            else
            {
                root = [];
            }

            change(root);

            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, root.ToJsonString(Written), new UTF8Encoding(false));
            return true;
        }
        // ArgumentException is a key written twice: reading the file into settings takes one of
        // them, and changing it as a JSON object throws.
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies the same address rule as pairing itself: HTTPS, or plain HTTP only to this machine.
    /// A button that opened an insecure page would be handing the moderator's sign-in to whoever
    /// is on the network.
    /// </summary>
    public static CompanionSettings FromPairingPage(string? pairingPage)
    {
        if (string.IsNullOrWhiteSpace(pairingPage))
            return Default;

        return Uri.TryCreate(pairingPage.Trim(), UriKind.Absolute, out var page) && ServerAddresses.IsAllowed(page)
            ? new CompanionSettings(page)
            : Default;
    }

    private sealed record FileShape(
        [property: JsonPropertyName("pairingPage")] string? PairingPage,
        [property: JsonPropertyName("checkForUpdates")] bool? CheckForUpdates,
        [property: JsonPropertyName("startWithWindows")] bool? StartWithWindows,
        [property: JsonPropertyName("vrchatLogFolder")] string? VRChatLogFolder,
        [property: JsonPropertyName("cloud")] CloudShape? Cloud,
        [property: JsonPropertyName("overlayOn")] bool? OverlayOn,
        [property: JsonPropertyName("overlay")] JsonObject? Overlay,
        [property: JsonPropertyName("notifyOverlay")] JsonObject? NotifyOverlay,
        [property: JsonPropertyName("voice")] VoiceShape? Voice,
        [property: JsonPropertyName("notificationFilters")] JsonObject? NotificationFilters,
        [property: JsonPropertyName("desktopOverlay")] DesktopOverlayShape? DesktopOverlay,
        [property: JsonPropertyName("eventsFilters")] JsonArray? EventsFilters,
        [property: JsonPropertyName("notifications")] NotificationsShape? Notifications,
        [property: JsonPropertyName("clips")] ClipsShape? Clips,
        [property: JsonPropertyName("desktopNotifyOverlay")] JsonObject? DesktopNotifyOverlay,
        [property: JsonPropertyName("listenForPhrase")] ListeningShape? Listening,
        [property: JsonPropertyName("overlayEditMode")] bool? OverlayEditMode = null,
        [property: JsonPropertyName("overlayPushSpeed")] int? OverlayPushSpeed = null,
        [property: JsonPropertyName("overlayGripSensitivity")] int? OverlayGripSensitivity = null,
        [property: JsonPropertyName("overlayVRChatLook")] bool? OverlayVRChatLook = null,
        [property: JsonPropertyName("vrchatColours")] bool? VRChatColours = null,
        [property: JsonPropertyName("overlayButtonPlace")] string? OverlayButtonPlace = null,
        [property: JsonPropertyName("overlayButtonOn")] bool? OverlayButtonOn = null,
        [property: JsonPropertyName("overlayButtonSpots")] JsonObject? OverlayButtonSpots = null,
        [property: JsonPropertyName("overlayChatSpot")] JsonObject? OverlayChatSpot = null,
        [property: JsonPropertyName("desktopChatSpot")] JsonObject? DesktopChatSpot = null,
        [property: JsonPropertyName("overlayChatSpots")] JsonObject? OverlayChatSpots = null,
        [property: JsonPropertyName("desktopChatSpots")] JsonObject? DesktopChatSpots = null,
        [property: JsonPropertyName("overlayButtonStick")] string? OverlayButtonStick = null,
        [property: JsonPropertyName("overlayButtonDirection")] string? OverlayButtonDirection = null,
        [property: JsonPropertyName("overlayButtonHold")] int? OverlayButtonHold = null,
        [property: JsonPropertyName("closeToTray")] bool? CloseToTray = null,
        [property: JsonPropertyName("talk")] TalkShape? Talk = null,
        [property: JsonPropertyName("showModbotButton")] bool? ShowModbotButton = null,
        [property: JsonPropertyName("popUpSeconds")] float? PopUpSeconds = null,
        [property: JsonPropertyName("overlayOpacity")] int? OverlayOpacity = null,
        [property: JsonPropertyName("popUpSpot")] string? PopUpSpot = null,
        [property: JsonPropertyName("desktopBubble")] JsonObject? DesktopBubble = null,
        [property: JsonPropertyName("desktopChatSwitches")] JsonObject? DesktopChatSwitches = null,
        [property: JsonPropertyName("debugPage")] bool? DebugPage = null,
        [property: JsonPropertyName("sendHealth")] bool? SendHealth = null,
        [property: JsonPropertyName("rejoinAutomatically")] bool? RejoinAutomatically = null);

    private sealed record TalkShape(
        [property: JsonPropertyName("on")] bool? On,
        [property: JsonPropertyName("discordMuteKey")] string? DiscordMuteKey,
        [property: JsonPropertyName("discordDeafenKey")] string? DiscordDeafenKey,
        [property: JsonPropertyName("swapHotkey")] string? SwapHotkey = null,
        [property: JsonPropertyName("muteHotkey")] string? MuteHotkey = null,
        [property: JsonPropertyName("deafenHotkey")] string? DeafenHotkey = null);

    private sealed record CloudShape(
        [property: JsonPropertyName("endpoint")] string? Endpoint,
        [property: JsonPropertyName("disabled")] bool? Disabled);

    private sealed record VoiceShape(
        [property: JsonPropertyName("on")] bool? On,
        [property: JsonPropertyName("joins")] bool? Joins,
        [property: JsonPropertyName("leaves")] bool? Leaves,
        [property: JsonPropertyName("flaggedJoins")] bool? FlaggedJoins,
        [property: JsonPropertyName("volume")] int? Volume,
        [property: JsonPropertyName("outputDevice")] string? OutputDevice,
        [property: JsonPropertyName("name")] string? Name);

    private sealed record DesktopOverlayShape(
        [property: JsonPropertyName("on")] bool? On,
        [property: JsonPropertyName("shortcut")] string? Shortcut,
        [property: JsonPropertyName("opacity")] int? Opacity,
        [property: JsonPropertyName("locked")] bool? Locked,
        [property: JsonPropertyName("clickThrough")] bool? ClickThrough,
        [property: JsonPropertyName("showButton")] bool? ShowButton,
        [property: JsonPropertyName("dictateShortcut")] string? DictateShortcut,
        [property: JsonPropertyName("wide")] double? Wide,
        [property: JsonPropertyName("tall")] double? Tall,
        [property: JsonPropertyName("placed")] JsonObject? Placed = null);

    private sealed record NotificationsShape(
        [property: JsonPropertyName("bleep")] bool? Bleep,
        [property: JsonPropertyName("volume")] int? Volume,
        [property: JsonPropertyName("trayNoticesShown")] int? TrayNoticesShown,
        [property: JsonPropertyName("sound")] string? Sound,
        [property: JsonPropertyName("buzzStrength")] int? BuzzStrength = null);

    private sealed record ClipsShape(
        [property: JsonPropertyName("on")] bool? On,
        [property: JsonPropertyName("minutes")] int? Minutes,
        [property: JsonPropertyName("folder")] string? Folder,
        [property: JsonPropertyName("keepGigabytes")] int? KeepGigabytes,
        [property: JsonPropertyName("discordSound")] bool? DiscordSound,
        [property: JsonPropertyName("tellServer")] bool? TellServer = null,
        [property: JsonPropertyName("sendForActions")] bool? SendForActions = null,
        [property: JsonPropertyName("saveOnCrash")] bool? SaveOnCrash = null,
        [property: JsonPropertyName("saveOnHelp")] bool? SaveOnHelp = null,
        [property: JsonPropertyName("vrchatVolume")] int? VRChatVolume = null,
        [property: JsonPropertyName("discordVolume")] int? DiscordVolume = null);

    private sealed record ListeningShape(
        [property: JsonPropertyName("on")] bool? On,
        [property: JsonPropertyName("microphone")] string? Microphone);
}
