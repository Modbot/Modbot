using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Rendering;

namespace Modbot.Overlay.OpenVr;

/// <summary>Why the overlay is not showing.</summary>
public enum OverlayRuntimeState
{
    /// <summary>Attached to a runtime (SteamVR, WiVRn or Monado) with a live overlay.</summary>
    Running,

    /// <summary>
    /// No runtime is installed. Not a fault: plenty of moderators run the companion purely to
    /// report presence and never put a headset on.
    /// </summary>
    NoRuntime,

    /// <summary>
    /// A runtime is installed but not running, or it was running and has since closed. The
    /// companion keeps looking and attaches when it is.
    /// </summary>
    NotStarted,

    /// <summary>The runtime answered, and said no. The reason is carried alongside.</summary>
    Refused,
}

public sealed record OverlayRuntimeStatus(OverlayRuntimeState State, VrInitError Error = VrInitError.None, string? Detail = null);

/// <summary>The headset side of the overlay, behind an interface so the rest can be tested.</summary>
public interface IOverlayRuntime : IDisposable
{
    OverlayRuntimeStatus Status { get; }

    /// <summary>
    /// Attaches to SteamVR if it is running. Never starts SteamVR. Safe to call again while the
    /// answer is <see cref="OverlayRuntimeState.NotStarted"/>, which is how the companion picks
    /// SteamVR up whenever the moderator starts it.
    /// </summary>
    OverlayRuntimeStatus Start();

    /// <summary>
    /// Handles what SteamVR has said since the last call -- above all, that it is closing, which
    /// detaches the overlay and puts the runtime back to <see cref="OverlayRuntimeState.NotStarted"/>.
    /// </summary>
    void Poll();

    /// <summary>Hands the compositor the texture to draw. Cheap, and only called on a change.</summary>
    bool Submit(IOverlaySurface surface);

    void Show();

    void Hide();

    /// <summary>
    /// Where the head and the controllers are now and what is pressed, in the room. None when
    /// not attached, or when the runtime has no way to say.
    /// </summary>
    OverlayTracking ReadTracking();

    /// <summary>Puts the panel where the placement says. Remembered, and applied on attach.</summary>
    void Place(OverlayPlacement placement);
}

/// <summary>
/// A runtime that can put its own keyboard up for a panel, so a name can be typed in a headset.
/// </summary>
/// <remarks>
/// SteamVR has one. OpenXR has none an overlay can ask for, so the WiVRn and Monado runtime does
/// not implement this, and a panel there offers no typing.
/// </remarks>
public interface IOverlayKeyboard
{
    /// <summary>Whether a keyboard can be put up right now.</summary>
    bool CanType { get; }

    /// <summary>The most a name typed on the keyboard can hold, in characters.</summary>
    const int LongestName = 32;

    /// <summary>
    /// Puts the keyboard up with <paramref name="text"/> in it, holding at most
    /// <paramref name="longest"/> characters. False when it could not.
    /// </summary>
    bool ShowKeyboard(string text, int longest = LongestName);

    /// <summary>
    /// What was typed, once Done has been pressed; null when nothing has been since the last
    /// call. Heard by <see cref="IOverlayRuntime.Poll"/> and <see cref="HearKeyboard"/>, so it is
    /// asked after one of them.
    /// </summary>
    string? TakeTyped();

    /// <summary>
    /// Listens for Done without the rest of a poll, so the loop that reads taps can hear it
    /// without waiting for the next poll.
    /// </summary>
    void HearKeyboard();
}

/// <summary>
/// One overlay in SteamVR, through OpenVR's overlay interface.
/// </summary>
/// <remarks>
/// <para><strong>What this does.</strong> Registers one overlay with SteamVR, puts it where its
/// placement says so it travels with the headset or a hand, and hands the compositor a picture
/// whenever the content changes: a Direct3D texture on Windows, the raw pixels everywhere else.
/// That is the entire interaction: no other application's overlay is inspected, and nothing is
/// sent anywhere.</para>
/// <para><strong>One attachment, as many overlays as there are panels.</strong> The attachment to
/// SteamVR itself — the init, the function table and the tracking — is
/// <see cref="OpenVrSession"/>, shared, because OpenVR's entry points are process-wide. What this
/// type owns is one overlay: its key, its handle, its placement and its picture. Modbot has two,
/// the main panel and the notification panel, and either can be switched off without disturbing
/// the other (two overlay modes design §4.1).</para>
/// <para><strong>It never starts SteamVR.</strong> The session asks as a background application
/// first, which is only ever answered by a SteamVR that is already up. While SteamVR is down the
/// answer is a state, the companion asks again every few seconds, and the overlay appears when
/// the moderator starts SteamVR themselves. When SteamVR closes it says so, and the overlays let
/// go.</para>
/// <para><strong>Absence is not failure.</strong> SteamVR missing, not running, or without a
/// headset are all ordinary conditions for a moderator reporting presence from the desktop. They
/// are reported as states, never as errors, and the companion goes on working without an
/// overlay.</para>
/// <para><strong>The companion still cannot be commanded.</strong> An overlay is a surface, not a
/// channel: nothing SteamVR or a Modbot server says reaches this program as an instruction. A
/// moderator acting on what they see here goes through the normal authenticated API as themselves
/// — the device token is ingest-scoped and cannot ban anybody.</para>
/// </remarks>
public sealed class OpenVrOverlayRuntime : IOverlayRuntime, IOverlayKeyboard, IKeyboardPanel
{
    /// <summary>
    /// Stable for the life of the product. SteamVR keys overlay settings — position, curvature,
    /// the moderator's own adjustments — on this string, and changing it discards them.
    /// </summary>
    public const string OverlayKey = "moe.bin.modbot.overlay";

    /// <summary>The notification panel's own key, for the same reason and with the same promise.</summary>
    public const string NotificationOverlayKey = "moe.bin.modbot.notifications";

    /// <summary>The show and hide button's own key, for the same reason and with the same promise.</summary>
    public const string ButtonOverlayKey = "moe.bin.modbot.button";

    /// <summary>The chat panel's own key, for the same reason and with the same promise.</summary>
    public const string ChatOverlayKey = "moe.bin.modbot.chat";

    /// <summary>The key of the test panel the self-test puts up.</summary>
    public const string SelfTestOverlayKey = "moe.bin.modbot.selftest";

    /// <summary>
    /// Where the panel sits relative to the headset, in metres: right of centre, below the eye
    /// line, and an arm's length forward. Out of the middle of the view, where the instance is,
    /// and inside it, where a glance finds it.
    /// </summary>
    public static readonly (float X, float Y, float Z) Placement = (0.35f, -0.28f, -1.0f);

    /// <summary>How wide the panel is in the headset. Sharpness is the texture's resolution, set separately.</summary>
    public const float DefaultWidthInMetres = 0.45f;

    /// <summary>
    /// Drawn over the main panel where the two happen to overlap: a pop-up hidden behind the
    /// roster would be a pop-up nobody sees.
    /// </summary>
    private const uint NotificationSortOrder = 100;

    /// <summary>Above the main panel too, so the button is never hidden behind it; below the pop-ups.</summary>
    private const uint ButtonSortOrder = 50;

    /// <summary>Above the main panel and the button: an answer on its way in is not hidden behind the roster. Below the pop-ups.</summary>
    private const uint ChatSortOrder = 75;

    private readonly OverlayKind _kind;
    private readonly OpenVrSession _session;
    private readonly string _overlayName;
    private readonly float _widthInMetres;
    private readonly int _chatNumber;
    private readonly string? _overlayKey;

    private ulong _handle;
    private int _generation;
    private bool _holdsSession;
    private byte[]? _rgba;
    private OverlayPlacement _placement;

    /// <summary>The device the panel was last hung on, or null while it is fixed in the room.</summary>
    private uint? _hungOn;

    /// <summary>What was typed on SteamVR's keyboard and not yet asked for.</summary>
    private string? _typed;

    /// <summary>SteamVR has said it is closing, and the next <see cref="Poll"/> is to let go.</summary>
    private bool _quitHeard;

    /// <summary>The most the keyboard last put up can hold, in characters; it sizes the room its text is read into.</summary>
    private int _longestTyped = IOverlayKeyboard.LongestName;

    /// <param name="kind">Which panel this is; it decides the key, the name and the sort order.</param>
    /// <param name="overlayName">What SteamVR calls it in its own lists. Null takes the kind's name.</param>
    /// <param name="widthInMetres">The starting width, until a placement says otherwise.</param>
    /// <param name="session">The attachment to share. Null takes the client's one.</param>
    /// <param name="chatNumber">Which pop-up chat a <see cref="OverlayKind.Chat"/> overlay is, from 1. Number 1 keeps the key and name the one chat panel always had; each other number gets its own, so the pop-ups are separate overlays in SteamVR.</param>
    /// <param name="overlayKey">A key of its own, for the test panel. Null takes the kind's key.</param>
    public OpenVrOverlayRuntime(
        OverlayKind kind = OverlayKind.Main,
        string? overlayName = null,
        float widthInMetres = DefaultWidthInMetres,
        OpenVrSession? session = null,
        int chatNumber = 1,
        string? overlayKey = null)
    {
        _kind = kind;
        _overlayKey = overlayKey;
        _session = session ?? OpenVrSession.Shared;
        _chatNumber = kind is OverlayKind.Chat ? Math.Max(chatNumber, 1) : 1;
        _overlayName = overlayName ?? kind switch
        {
            OverlayKind.Notification => "Modbot notifications",
            OverlayKind.Button => "Modbot button",
            OverlayKind.Chat => ChatOverlayName(_chatNumber),
            _ => "Modbot",
        };
        _widthInMetres = widthInMetres;
        _placement = OverlayPlacement.Default with { Width = widthInMetres };
    }

    /// <summary>The overlay the self-test draws, so the real panels are never touched.</summary>
    public static OpenVrOverlayRuntime ForSelfTest(OpenVrSession? session = null)
        => new(OverlayKind.Main, "Modbot test panel", session: session, overlayKey: SelfTestOverlayKey);

    /// <summary>Which panel this overlay draws.</summary>
    public OverlayKind Kind => _kind;

    /// <summary>The key SteamVR knows this overlay by.</summary>
    public string Key => _overlayKey ?? _kind switch
    {
        OverlayKind.Notification => NotificationOverlayKey,
        OverlayKind.Button => ButtonOverlayKey,
        OverlayKind.Chat => ChatOverlayKeyFor(_chatNumber),
        _ => OverlayKey,
    };

    /// <summary>The key of pop-up chat <paramref name="number"/>: number 1 keeps <see cref="ChatOverlayKey"/>, the rest add the number.</summary>
    public static string ChatOverlayKeyFor(int number)
        => number <= 1 ? ChatOverlayKey : ChatOverlayKey + "." + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What SteamVR calls pop-up chat <paramref name="number"/> in its own lists.</summary>
    public static string ChatOverlayName(int number)
        => number <= 1 ? "Modbot chat" : "Modbot chat " + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The width this overlay was built with, before any placement moved it.</summary>
    public float StartingWidth => _widthInMetres;

    /// <summary>The placement last asked for, applied as soon as there is an overlay to apply it to.</summary>
    public OverlayPlacement CurrentPlacement => _placement;

    public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR has not been looked for yet.");

    public OverlayRuntimeStatus Start()
    {
        if (Status.State is OverlayRuntimeState.Running && _handle != 0 && _generation == _session.Generation)
            return Status;

        var opened = _session.Open();
        if (opened.State is not OverlayRuntimeState.Running)
            return Status = opened;

        // Anything left from an attachment that was closed under this overlay.
        ForgetKeyboard();

        _holdsSession = true;
        _generation = _session.Generation;

        if (CreateOverlay() is { } failure)
        {
            _holdsSession = false;
            _session.Release();
            return Status = failure;
        }

        // Named, because the same page and log line serve the OpenXR runtime too.
        return Status = new(OverlayRuntimeState.Running, Detail: "Attached to SteamVR.");
    }

    public void Poll()
    {
        // Another overlay heard SteamVR close and let the whole attachment go. This handle now
        // belongs to an attachment that no longer exists, so it is dropped rather than destroyed:
        // DestroyOverlay would go through a function table that has already been shut down.
        if (_handle != 0 && _generation != _session.Generation)
        {
            _handle = 0;
            _holdsSession = false;
            ForgetKeyboard();
            Status = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR closed.");
            return;
        }

        if (_handle == 0)
            return;

        HearKeyboard();

        if (_quitHeard)
        {
            // SteamVR is closing and expects every overlay to let go. The picture, the
            // cache and the loops all stay; the next Start() attaches again when it is back.
            DestroyHandle();
            _holdsSession = false;
            _session.Close();
            Status = new(OverlayRuntimeState.NotStarted, Detail: "SteamVR closed.");
            return;
        }

        FollowTheHand();
    }

    /// <summary>
    /// Takes the events waiting for this overlay. A Done is read at once, and only when it is from
    /// the keyboard put up last; a SteamVR that says it is closing is left for <see cref="Poll"/>.
    /// </summary>
    public void HearKeyboard()
    {
        // Not through a table that has been shut down, and no further once SteamVR has said it is closing.
        if (_handle == 0 || _generation != _session.Generation || _quitHeard)
            return;

        unsafe
        {
            var poll = (delegate* unmanaged[Stdcall]<ulong, VrEvent*, uint, byte>)Slot(OverlaySlot.PollNextOverlayEvent);
            VrEvent vrEvent;

            // A few at a time, never "until empty": a runtime that never stops answering must not
            // hold the companion's UI thread.
            for (var i = 0; i < 16 && poll(_handle, &vrEvent, VrEvent.PlatformSize) != 0; i++)
            {
                if (vrEvent.EventType is OpenVrInterop.EventQuit or OpenVrInterop.EventProcessQuit)
                {
                    _quitHeard = true;
                    return;
                }

                if (vrEvent.EventType is OpenVrInterop.EventKeyboardDone && _session.Keyboard.TakeDone(this))
                    _typed = KeyboardText();
            }
        }
    }

    void IKeyboardPanel.ForgetTyped() => _typed = null;

    /// <summary>Takes no further part in typing: nothing held, and no Done of its own to wait for.</summary>
    private void ForgetKeyboard()
    {
        _session.Keyboard.Leave(this);
        _typed = null;
        _quitHeard = false;
    }

    /// <summary>
    /// The main panel and the chats can type; the notification panel and the button have nothing to
    /// type into. They share SteamVR's keyboard, so <see cref="KeyboardTurns"/> says whose Done is
    /// listened to.
    /// </summary>
    public bool CanType => _handle != 0 && !_quitHeard && _kind is OverlayKind.Main or OverlayKind.Chat;

    /// <summary>
    /// SteamVR's own keyboard, for this overlay, with <paramref name="text"/> already in it.
    /// </summary>
    /// <remarks>
    /// Buffered rather than key by key: SteamVR keeps the text while it is typed and says Done
    /// once, and <see cref="HearKeyboard"/> reads the whole of it then. The description is empty,
    /// because the box on the panel already names what is being typed.
    /// </remarks>
    public bool ShowKeyboard(string text, int longest = IOverlayKeyboard.LongestName)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!CanType || !_session.Keyboard.Open(this, () => AskForKeyboard(text, longest)))
            return false;

        // Only now: a refused keyboard (one is up already) leaves the room for the one that is up,
        // and what was waiting from the last one has been read with its own room.
        _longestTyped = longest;
        return true;
    }

    private unsafe bool AskForKeyboard(string text, int longest)
    {
        var existing = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        var description = new byte[] { 0 };

        fixed (byte* existingText = existing)
        fixed (byte* describe = description)
        {
            var show = (delegate* unmanaged[Stdcall]<ulong, int, int, uint, byte*, uint, byte*, ulong, int>)Slot(OverlaySlot.ShowKeyboardForOverlay);
            return show(
                _handle,
                OpenVrInterop.KeyboardNormalSingleLine,
                OpenVrInterop.KeyboardNormalSingleLine,
                OpenVrInterop.KeyboardModal,
                describe,
                (uint)longest,
                existingText,
                0) == 0;
        }
    }

    public string? TakeTyped()
    {
        var typed = _typed;
        _typed = null;
        return typed;
    }

    /// <summary>The keyboard's text, as SteamVR holds it after Done.</summary>
    private unsafe string KeyboardText()
    {
        // Four bytes a character is the most UTF-8 needs, and one more for the end.
        var buffer = new byte[(_longestTyped * 4) + 1];
        fixed (byte* text = buffer)
        {
            var get = (delegate* unmanaged[Stdcall]<byte*, uint, uint>)Slot(OverlaySlot.GetKeyboardText);
            get(text, (uint)buffer.Length);
        }

        var end = Array.IndexOf(buffer, (byte)0);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    public bool Submit(IOverlaySurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);

        return _handle != 0 && OpenVrPicture.Hand(_session, _handle, surface, ref _rgba);
    }

    public void Show()
    {
        if (_handle == 0)
            return;

        unsafe
        {
            ((delegate* unmanaged[Stdcall]<ulong, int>)Slot(OverlaySlot.ShowOverlay))(_handle);
        }
    }

    public void Hide()
    {
        if (_handle == 0)
            return;

        unsafe
        {
            ((delegate* unmanaged[Stdcall]<ulong, int>)Slot(OverlaySlot.HideOverlay))(_handle);
        }
    }

    public OverlayTracking ReadTracking()
        => _handle != 0 ? _session.ReadTracking() : OverlayTracking.None;

    public void Place(OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _placement = placement.Clamped();
        if (_handle != 0)
            Apply(_placement);
    }

    /// <summary>
    /// Width, curve and where: on the headset, on a controller, or fixed in the room
    /// (SteamVR's standing space, the one the room's poses are read in).
    /// </summary>
    private unsafe void Apply(OverlayPlacement placement)
    {
        ((delegate* unmanaged[Stdcall]<ulong, float, int>)Slot(OverlaySlot.SetOverlayWidthInMeters))(_handle, placement.Side);
        ((delegate* unmanaged[Stdcall]<ulong, float, int>)Slot(OverlaySlot.SetOverlayCurvature))(_handle, placement.Curve);

        if (placement.Anchor is OverlayAnchor.World)
        {
            _hungOn = null;
            var fixedInRoom = HmdPoses.ToMatrix(Pose.From(placement.Offset));
            ((delegate* unmanaged[Stdcall]<ulong, int, HmdMatrix34*, int>)Slot(OverlaySlot.SetOverlayTransformAbsolute))(
                _handle, OpenVrInterop.TrackingUniverseStanding, &fixedInRoom);
            return;
        }

        // A hand whose controller is not tracked right now: the panel waits in front of the head,
        // where it can be read, and Poll puts it back on the hand once a controller is tracked
        // there again.
        var hand = HandDevice(placement.Anchor);
        var drawn = placement.Anchor is OverlayAnchor.Head || hand is not null
            ? placement
            : placement.WhileTheHandIsGone();

        _hungOn = hand ?? OpenVrInterop.TrackedDeviceIndexHmd;

        // The width can differ from the placement's while the panel waits on the head.
        ((delegate* unmanaged[Stdcall]<ulong, float, int>)Slot(OverlaySlot.SetOverlayWidthInMeters))(_handle, drawn.Side);

        var transform = HmdPoses.ToMatrix(Pose.From(drawn.Offset));
        ((delegate* unmanaged[Stdcall]<ulong, uint, HmdMatrix34*, int>)Slot(OverlaySlot.SetOverlayTransformTrackedDeviceRelative))(
            _handle, _hungOn.Value, &transform);
    }

    /// <summary>
    /// The tracked controller a hand anchor hangs on right now, or null for the head, the room,
    /// or a hand with no tracked controller.
    /// </summary>
    private uint? HandDevice(OverlayAnchor anchor) => anchor switch
    {
        OverlayAnchor.LeftHand => _session.TrackedDeviceIndex(Interaction.Hand.Left),
        OverlayAnchor.RightHand => _session.TrackedDeviceIndex(Interaction.Hand.Right),
        _ => null,
    };

    /// <summary>
    /// Puts a hand-anchored panel back where it belongs when the hand's controller has changed
    /// since it was placed: gone, back, or a different device.
    /// </summary>
    /// <remarks>
    /// <para>SteamVR hangs an overlay on a device index, not on "the left hand". A Quest's
    /// controllers drop out when they are put down — during a world load, say — and over Steam
    /// Link the left hand can pass to the hand-tracking device and back. Placed once and left, a
    /// wrist panel stayed wherever the first answer put it: in the moderator's face while the
    /// controller was gone, and, placed again while SteamVR had a left hand it could not see, on
    /// the floor. So the hand is asked again on every poll, and a changed answer places the panel
    /// again.</para>
    /// <para>Asking is one index and one read of the poses, four times a second, and nothing is
    /// set unless the answer changed.</para>
    /// </remarks>
    private void FollowTheHand()
    {
        if (_placement.Anchor is not (OverlayAnchor.LeftHand or OverlayAnchor.RightHand))
            return;

        var now = HandDevice(_placement.Anchor) ?? OpenVrInterop.TrackedDeviceIndexHmd;
        if (now != _hungOn)
            Apply(_placement);
    }

    public void Dispose()
    {
        // A handle from an attachment that has already gone is dropped, never destroyed.
        if (_generation == _session.Generation)
            DestroyHandle();
        else
        {
            _handle = 0;
            ForgetKeyboard();
        }

        if (_holdsSession)
        {
            _holdsSession = false;
            _session.Release();
        }

        Status = new(OverlayRuntimeState.NotStarted, Detail: "The overlay has been let go.");
    }

    private void DestroyHandle()
    {
        if (_handle == 0)
            return;

        unsafe
        {
            ((delegate* unmanaged[Stdcall]<ulong, int>)Slot(OverlaySlot.DestroyOverlay))(_handle);
        }

        _handle = 0;
        ForgetKeyboard();
    }

    private unsafe OverlayRuntimeStatus? CreateOverlay()
    {
        ulong handle = 0;
        var keyBytes = System.Text.Encoding.UTF8.GetBytes(Key + "\0");
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(_overlayName + "\0");

        int created;
        fixed (byte* key = keyBytes)
        fixed (byte* name = nameBytes)
        {
            var create = (delegate* unmanaged[Stdcall]<byte*, byte*, ulong*, int>)Slot(OverlaySlot.CreateOverlay);
            created = create(key, name, &handle);
        }

        if (created != 0 || handle == 0)
            return new(OverlayRuntimeState.Refused, Detail: $"SteamVR refused to create the overlay (error {created}).");

        _handle = handle;

        if (_kind is OverlayKind.Main or OverlayKind.Chat)
            _session.Keyboard.Join(this);

        // Width in metres, not pixels: the texture's resolution controls sharpness and the
        // placement's width controls apparent size. The default is a panel about the width of a
        // sheet of paper at arm's length, on the headset itself so it needs no controller to be
        // found; a moderator who has moved it gets it back where they left it.
        Apply(_placement);

        if (_kind is OverlayKind.Notification)
            ((delegate* unmanaged[Stdcall]<ulong, uint, int>)Slot(OverlaySlot.SetOverlaySortOrder))(handle, NotificationSortOrder);
        else if (_kind is OverlayKind.Button)
            ((delegate* unmanaged[Stdcall]<ulong, uint, int>)Slot(OverlaySlot.SetOverlaySortOrder))(handle, ButtonSortOrder);
        else if (_kind is OverlayKind.Chat)
            ((delegate* unmanaged[Stdcall]<ulong, uint, int>)Slot(OverlaySlot.SetOverlaySortOrder))(handle, ChatSortOrder);

        // Shown from the start. The idle screen is drawn when there is nothing to say, so the
        // panel is a fixture of the headset rather than something that appears and vanishes.
        ((delegate* unmanaged[Stdcall]<ulong, int>)Slot(OverlaySlot.ShowOverlay))(handle);

        return null;
    }

    private nint Slot(int index) => _session.Slot(index);
}

/// <summary>Handing SteamVR one overlay's picture: the shared texture, or the bytes.</summary>
/// <remarks>
/// One way for every Modbot overlay, the floating panels and the dashboard tab alike, so the
/// texture handover is written once.
/// </remarks>
internal static class OpenVrPicture
{
    /// <param name="rgba">The overlay's own buffer for the byte path, made on first use and kept.</param>
    internal static bool Hand(OpenVrSession session, ulong handle, IOverlaySurface surface, ref byte[]? rgba)
        => Send(session, handle, surface, ref rgba) == 0;

    /// <summary>As <see cref="Hand"/>, answering SteamVR's error number, or null where nothing was sent.</summary>
    internal static unsafe int? Send(OpenVrSession session, ulong handle, IOverlaySurface surface, ref byte[]? rgba)
    {
        if (surface.TextureHandle != 0)
        {
            var texture = new VrTexture
            {
                Handle = surface.TextureHandle,
                Type = VrTextureType.DirectX,
                ColorSpace = VrColorSpace.Auto,
            };

            var setTexture = (delegate* unmanaged[Stdcall]<ulong, VrTexture*, int>)session.Slot(OverlaySlot.SetOverlayTexture);
            return setTexture(handle, &texture);
        }

        // No graphics device to share: the picture goes over as bytes. SteamVR reads them as
        // RGBA, and Avalonia hands them out as BGRA, so the two colour channels swap on the way.
        var pixels = surface.Pixels.Span;
        if (pixels.Length != surface.Width * surface.Height * 4)
            return null;

        if (rgba is null || rgba.Length != pixels.Length)
            rgba = new byte[pixels.Length];

        RawPixels.BgraToRgba(pixels, rgba);

        fixed (byte* raw = rgba)
        {
            var setRaw = (delegate* unmanaged[Stdcall]<ulong, void*, uint, uint, uint, int>)session.Slot(OverlaySlot.SetOverlayRaw);
            return setRaw(handle, raw, (uint)surface.Width, (uint)surface.Height, 4);
        }
    }
}

/// <summary>Turning Avalonia's pixels into what SteamVR reads.</summary>
public static class RawPixels
{
    /// <summary>BGRA to RGBA, one pixel at a time. Both buffers must be the same length, a multiple of four.</summary>
    public static void BgraToRgba(ReadOnlySpan<byte> bgra, Span<byte> rgba)
    {
        if (rgba.Length != bgra.Length || bgra.Length % 4 != 0)
            throw new ArgumentException("The two buffers must be the same length and hold whole pixels.", nameof(rgba));

        for (var i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = bgra[i + 3];
        }
    }
}

/// <summary>
/// The overlay runtime on a machine with no SteamVR: every call succeeds and nothing is drawn.
/// </summary>
/// <remarks>
/// Used when the moderator has no headset, and by the tests. It exists so the rest of the overlay
/// — the cache, the compositor, the views — has somewhere to run that is not "SteamVR is
/// installed", which most machines running this companion will not be.
/// </remarks>
public sealed class HeadlessOverlayRuntime : IOverlayRuntime
{
    public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted);

    public int Submissions { get; private set; }

    public bool IsShowing { get; private set; }

    public OverlayRuntimeStatus Start() => Status = new(OverlayRuntimeState.NoRuntime, Detail: "No headset.");

    /// <summary>What <see cref="ReadTracking"/> answers; tests set it.</summary>
    public OverlayTracking Tracking { get; set; } = OverlayTracking.None;

    /// <summary>The placement last applied, for tests.</summary>
    public OverlayPlacement Placement { get; private set; } = OverlayPlacement.Default;

    public OverlayTracking ReadTracking() => Tracking;

    public void Place(OverlayPlacement placement) => Placement = placement;

    public void Poll()
    {
    }

    public bool Submit(IOverlaySurface surface)
    {
        Submissions++;
        return true;
    }

    public void Show() => IsShowing = true;

    public void Hide() => IsShowing = false;

    public void Dispose() => IsShowing = false;
}
