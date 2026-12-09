using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.OpenXr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay;

/// <summary>
/// The overlay, assembled: an Avalonia renderer, a surface to draw into, and the headset runtime.
/// </summary>
/// <remarks>
/// <para><strong>Three pieces, one rule.</strong> The view is built from a snapshot of the
/// client's local cache, rendered only when that snapshot would look different, and handed to
/// the runtime as a picture. Nothing here makes a network request, and nothing here can be told
/// what to do by a server.</para>
/// <para><strong>It works without a headset.</strong> With no SteamVR, and no WiVRn or Monado
/// either, the runtime reports a state and nothing fails — which matters because most machines
/// running the Modbot Companion are reporting presence from the desktop.</para>
/// <para><strong>And on those machines it costs nothing.</strong> The renderer and the Direct3D
/// texture are made when a runtime actually attaches, not when the panel is switched on, because
/// a graphics device and a four-megabyte texture on a PC with no headset plugged in are about
/// forty megabytes and forty threads spent on a picture nobody can see. A headset started in the
/// middle of a session is picked up by the same ten-second look that has always attached the
/// panel, and one that goes away hands the texture and the device straight back.</para>
/// </remarks>
public sealed class OverlayHost : IOverlayPresenter, IDisposable
{
    /// <summary>
    /// Square, and a power of two. Resolution controls sharpness; apparent size in the headset is
    /// the overlay's width in metres, set separately.
    /// </summary>
    public const int DefaultResolution = 1024;

    /// <summary>
    /// The notification panel's texture. Under a third of the main panel's across, because a
    /// pop-up is three lines and a megabyte of texture to say one name would be a poor trade on a
    /// machine that is also running VRChat: the 256-pixel box the pop-ups stack in, and the bar
    /// under it.
    /// </summary>
    public const int DefaultNotificationResolution = NotifyOverlaySettings.PanelPixels;

    /// <summary>
    /// The notification panel's texture, in pixels: <see cref="DefaultNotificationResolution"/>
    /// times the most the panel can be made taller or wider. The pop-ups are drawn at the design size
    /// and scaled to fit it, so a panel made twice the size is no blurrier than one left alone.
    /// </summary>
    public const int NotificationTexture = DefaultNotificationResolution * (int)OverlayPlacement.MaxShape;

    private readonly IOverlayRuntime _runtime;

    // The renderer and the texture. Null on a machine with no headset attached, and made by
    // Open() the moment one is — which is the whole of the saving described above. Null also
    // means Draw does nothing, so the drive loop can go on pushing screens at a panel that has
    // nowhere to put them.
    private readonly Func<OverlayCompositor>? _makeCompositor;
    private OverlayCompositor? _compositor;

    // What the drive loop last asked for, what the debug page has pinned over it, and what was
    // actually drawn. Nothing counts as drawn until the first Update: an attached overlay that
    // has never been handed a texture shows nothing at all, so even the idle screen is drawn
    // once rather than assumed to be there.
    private OverlayScreen? _live;
    private OverlayScreen? _pinned;
    private OverlayScreen? _drawn;
    private PanelBar _drawnBar;
    private byte _drawnAlpha;
    private byte[]? _lastFrame;

    // The controllers' side: the rules for holding the panel, the tree that drew the current
    // frame (for finding what a tap landed on) and the cursor.
    private readonly OverlayInteraction _interaction;
    private Control? _root;
    private PanelCursor? _cursor;

    // Where each list is scrolled to and how fast it is still going, in pixels of the panel's layout,
    // and which list of each kind that is (the driver counts it up when a list goes back to its top).
    private readonly ListScroll _rosterScroll = new();
    private readonly ListScroll _eventScroll = new();
    private readonly ListScroll _rulesScroll = new();
    private bool _scrolledRules;
    private int _rosterListId;
    private int _eventListId;

    // The open person card, which scrolls as the lists do, and whose card that is: another person's starts at its top.
    private readonly ListScroll _personScroll = new();
    private string? _scrolledPerson;

    // What the trigger that is held back as a tap or a drag went down on.
    private HeldPress? _held;

    // When the controllers were last read, for how long a scroll step took, and whether a stick was
    // scrolling at the last read.
    private TimeSpan _lastPoll;
    private bool _stickScrolling;

    // A picture arrived since the panel was last drawn from the screen: the screen is the same, what it draws is not.
    private bool _stale;

    /// <summary>A drag is under way, and whether it began on a list.</summary>
    private bool _dragging;
    private bool _dragOnList;

    // A press stopped a moving list, so the tap its release would make is not made.
    private bool _swallowTap;

    private OverlayTracking _lastTracking = OverlayTracking.None;

    // Whether a ray is on the panel, which is what puts the bar up under it.
    private bool _rayOnPanel;

    // What is lit under the ray, and what the frame on the panel was drawn with lit. A ray that
    // stays on one control changes neither, so it costs no frame of its own.
    private OverlayTarget? _lit;
    private OverlayTarget? _drawnLit;

    // The controller hints beside the bar: up while a hand points at the panel or holds it, and
    // not on a locked, click-through or wrist panel.
    private ControlHints? _hints;

    // What _hints was made from, so it is made again only when one of these changes.
    private (ControllerProfile? Controller, bool Holding, HintLights Lit)? _hintsFrom;

    private bool _editMode;

    /// <summary>
    /// Whether the bar under the panel — the lock and the hand — comes up at all. Off by
    /// default, and set from the window's Edit mode switch.
    /// </summary>
    /// <remarks>
    /// Off, the bar is never drawn and its buttons cannot be pressed, so a panel set up the way
    /// its moderator wants it stays that way: nothing appears when a ray passes over it, a hidden
    /// switch cannot be hit by accident, and a click-through panel lets every ray through.
    /// What the switches were left at still holds.
    /// </remarks>
    /// <summary>
    /// How fast the thumbstick pushes and pulls the panel while it is carried, in metres per poll
    /// at full push. Set from the window's Push speed slider.
    /// </summary>
    public float PushStep
    {
        get => _interaction.PushStep;
        set => _interaction.PushStep = value;
    }

    public bool EditMode
    {
        get => _editMode;
        set
        {
            if (_editMode == value)
                return;

            _editMode = value;

            // The bar's controls are gone with edit mode; one lit a moment ago must not stay lit.
            if (!Lit.Lights(_lit, _editMode))
                _lit = null;

            Draw();
        }
    }

    /// <summary>The cursor is placed to this fraction, so a trembling hand does not redraw every poll.</summary>
    private const float CursorStep = 1f / 256f;

    /// <summary>A panel drawing into a surface that already exists, and starts drawing at once.</summary>
    public OverlayHost(IOverlayRuntime runtime, IOverlaySurface surface, IFrameRenderer renderer, OverlayPlacement? placement = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(renderer);

        _runtime = runtime;
        Width = surface.Width;
        Height = surface.Height;
        _compositor = new OverlayCompositor(new FrameKeeper(renderer, this), surface, straightAlpha: true);
        _interaction = new OverlayInteraction(placement ?? OverlayPlacement.Default) { IsOnBar = IsOnBar, IsOnCorner = IsOnCorner, IsDrawnAt = IsDrawnAt, IsScrollableAt = IsListAt, AcrossShare = PanelAcrossShare };
        _runtime.Place(_interaction.Placement);
    }

    /// <summary>
    /// A panel whose renderer and texture wait for a headset: neither is made until a runtime has
    /// attached, and both are let go when it goes away.
    /// </summary>
    /// <param name="runtime">The headset side.</param>
    /// <param name="resolution">The texture's size, square, known before there is a texture.</param>
    /// <param name="renderer">Makes the renderer, on the UI thread, when a runtime attaches.</param>
    /// <param name="surface">Makes the texture, at the same moment and on the same thread.</param>
    /// <param name="placement">Where the panel was left, from settings.</param>
    public OverlayHost(
        IOverlayRuntime runtime,
        int resolution,
        Func<IFrameRenderer> renderer,
        Func<IOverlaySurface> surface,
        OverlayPlacement? placement = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolution);

        _runtime = runtime;
        Width = resolution;
        Height = resolution;
        _makeCompositor = () =>
        {
            var made = renderer();
            try
            {
                return new OverlayCompositor(new FrameKeeper(made, this), surface(), straightAlpha: true);
            }
            catch
            {
                // The texture is the half that can fail on a machine with no Direct3D. Letting the
                // renderer go here keeps a failed attach from leaking one every ten seconds.
                made.Dispose();
                throw;
            }
        };

        _interaction = new OverlayInteraction(placement ?? OverlayPlacement.Default) { IsOnBar = IsOnBar, IsOnCorner = IsOnCorner, IsDrawnAt = IsDrawnAt, IsScrollableAt = IsListAt, AcrossShare = PanelAcrossShare };
        _runtime.Place(_interaction.Placement);
    }

    /// <summary>
    /// The ordinary construction: Avalonia into a shared Direct3D texture on Windows, or into a
    /// frame in memory that the runtime is handed as bytes everywhere else; shown through SteamVR
    /// when there is one, and otherwise through WiVRn or Monado (<see cref="FallbackOverlayRuntime"/>).
    /// The placement is where the panel was left, from settings.
    /// </summary>
    /// <remarks>
    /// Nothing here touches a graphics card. What is built is the runtime, which answers "is a
    /// headset running" without a texture; the texture and the renderer follow the first answer
    /// that is yes.
    /// </remarks>
    public static OverlayHost Create(int resolution = DefaultResolution, IOverlayRuntime? runtime = null, OverlayPlacement? placement = null)
        => new(
            runtime ?? FallbackOverlayRuntime.CreateFor(OverlayKind.Main, resolution),
            resolution,
            () => new AvaloniaFrameRenderer(resolution, resolution),
            () => OperatingSystem.IsWindows()
                ? D3D11OverlaySurface.Create(resolution, resolution)
                : new MemoryOverlaySurface(resolution, resolution),
            placement);

    /// <summary>Where the panel is, as last decided by a controller or the settings page.</summary>
    public OverlayPlacement Placement => _interaction.Placement;

    /// <summary>The hand holding the panel, or null.</summary>
    public Hand? Holding { get; private set; }

    /// <summary>
    /// The hand this panel is using right now — pointing at it, clicking its bar, or carrying it —
    /// or null. A ray this panel lets through is not using it.
    /// </summary>
    public Hand? Busy { get; private set; }

    /// <summary>
    /// Whether a ray is on a list that scrolls, which is when the right stick scrolls it: that
    /// stick is then not free for anything else.
    /// </summary>
    public bool OnList { get; private set; }

    /// <summary>Raised whenever the placement changes, by a controller or by <see cref="Place"/>, so it can be saved.</summary>
    public event Action<OverlayPlacement>? PlacementChanged;

    /// <summary>A trigger press on the panel, with what it landed on (null for the empty ground).</summary>
    public event Action<OverlayTarget?>? Tapped;

    /// <summary>Raised when a controller's trigger clicks the Dictate button at the top of the panel. UI thread.</summary>
    public event Action? DictatePressed;

    /// <summary>Raised when a controller's trigger clicks the Close button at the top of the panel. UI thread.</summary>
    public event Action? CloseRequested;

    /// <summary>How long each step of the moving Dictate picture lasts.</summary>
    private const double DictateFrameMilliseconds = 150;

    // The Dictate card the companion last gave, or null while it is off, and which of 8 steps its
    // picture is at, read from the clock in PollInput.
    private ButtonScreen? _dictate;
    private int _dictateFrame;

    /// <summary>
    /// What the Dictate button at the top of the panel shows, from the card the controller last gave: off
    /// takes the button away. Drawn again at once if it looks different. UI thread only, like <see cref="Update"/>.
    /// </summary>
    public void SetDictate(ButtonScreen card)
    {
        ArgumentNullException.ThrowIfNull(card);

        var before = _dictate;
        _dictate = card.Dictate is DictateState.Off ? null : card;

        // The voice level and the percent change often: the same button swapped in place, as a step of its picture is.
        if (before is not null && _dictate is not null && before != _dictate)
            DrawDictateStep();
        else
            Draw();
    }

    /// <summary>
    /// How far the list the page is showing is scrolled, in pixels of the panel's layout (the texture's pixels
    /// where the panel is not scaled).
    /// </summary>
    public double ListOffset => ShownScroll.Offset;

    /// <summary>
    /// Whether a list is moving now, by a drag, a stick, a fling that goes on after a drag was let go or a glide
    /// back to its top. While it is, the caller reads the controllers and draws at the headset's rate instead of
    /// the slow one.
    /// </summary>
    public bool Scrolling => (_dragging && _dragOnList) || _stickScrolling || ShownScroll.Flinging || ShownScroll.Gliding;

    private ListScroll ShownScroll => ScrollFor(_drawn ?? _live);

    /// <summary>What a screen scrolls: the events, the open person's card, or else the roster.</summary>
    private ListScroll ScrollFor(OverlayScreen? screen) => screen switch
    {
        { Page: OverlayPage.Events } => _eventScroll,
        { Page: OverlayPage.Rules } => _rulesScroll,
        { Page: OverlayPage.Rule, OpenRule: not null } => _personScroll,
        { Page: OverlayPage.Person, Person: not null } => _personScroll,
        _ => _rosterScroll,
    };

    /// <summary>A name typed on the runtime's keyboard, with the list it searches.</summary>
    public event Action<OverlayPage, string>? NameTyped;

    /// <summary>A heads-up's words, typed on the runtime's keyboard.</summary>
    public event Action<string>? HeadsUpTyped;

    /// <summary>A name for the Find box, typed on the runtime's keyboard.</summary>
    public event Action<string>? FindTyped;

    /// <summary>Raised when a controller's trigger clicks the speech button of the Find box. UI thread.</summary>
    public event Action? FindSpeakPressed;

    private ChatMicScreen? _findMic;

    /// <summary>
    /// What the Find box's speech button shows, from the controller that fills the box by voice. Null takes
    /// the button away. Drawn again at once if it looks different. UI thread only, like <see cref="Update"/>.
    /// </summary>
    public void SetFindMic(ChatMicScreen? mic)
    {
        if (_findMic == mic)
            return;

        _findMic = mic;
        Draw();
    }

    /// <summary>Whether the keyboard that is up is typing a name for the Find box.</summary>
    private bool _typingFind;

    /// <summary>Whether the attached runtime can put a keyboard up. SteamVR can; OpenXR cannot.</summary>
    public bool CanType => _runtime is IOverlayKeyboard { CanType: true };

    /// <summary>The list the keyboard that is up is typing a name for, or null.</summary>
    private OverlayPage? _typingFor;

    /// <summary>Whether the keyboard that is up is typing a heads-up's words.</summary>
    private bool _typingHeadsUp;

    /// <summary>
    /// The group's picture for an address, from the companion's own cache, or null while there is
    /// none. Nothing here fetches anything: the panel asks for what the client is already holding,
    /// and a picture that has not arrived leaves the group's name standing on its own.
    /// </summary>
    public Func<string?, IImage?>? GroupIcon { get; set; }

    /// <summary>Puts the panel somewhere, as the settings page does. UI thread only.</summary>
    public void Place(OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _interaction.Place(placement);
        Holding = null;
        _runtime.Place(_interaction.Placement);
        PlacementChanged?.Invoke(_interaction.Placement);

        // A panel that has just moved on or off a wrist shows a different screen, and the screen
        // itself has not changed, so nothing else would redraw it.
        Draw();
    }

    /// <summary>
    /// How long the panel keeps its card up after <see cref="PutBack"/>, even with nothing to say.
    /// </summary>
    public static readonly TimeSpan PutBackShowsFor = TimeSpan.FromSeconds(5);

    // Set by PutBack, until the input loop has seen PutBackShowsFor go by. While it is set an idle
    // panel draws its card instead of nothing, so a moderator looking for it can see it.
    private bool _puttingBack;
    private TimeSpan? _puttingBackSince;

    /// <summary>Whether the panel is showing its card because it was just put back.</summary>
    public bool PuttingBack => _puttingBack;

    /// <summary>
    /// Whether the headset's own pose was known at the last read of the controllers. An unknown
    /// pose reads as no turn at the room's origin.
    /// </summary>
    public bool HeadTracked => _lastTracking.Head != Pose.Identity;

    /// <summary>
    /// <strong>Bring to me</strong>: the panel goes to <paramref name="placement"/>,
    /// is shown again if it was hidden, and draws its card for <see cref="PutBackShowsFor"/> even
    /// when there is nothing to say, so it can be found. UI thread only.
    /// </summary>
    /// <remarks>
    /// With nothing to say (no instance, or no paired server to speak for) the panel draws nothing
    /// at all (<see cref="OverlayView"/>), so a panel put right in front of the moderator there is
    /// still an empty, see-through square.
    /// The card is what makes it findable; after a few seconds the panel goes back to drawing
    /// what it always draws.
    /// </remarks>
    public void PutBack(OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _puttingBack = true;
        _puttingBackSince = null;

        // "Hide overlay", said out loud, hides it until "show overlay" is; this is the other way back.
        Show();

        // Place draws, and the drawing sees the flag above.
        Place(placement);
    }

    /// <summary>Ends the card <see cref="PutBack"/> put up, once its time has gone by.</summary>
    private void EndPutBack(TimeSpan now)
    {
        if (!_puttingBack)
            return;

        _puttingBackSince ??= now;
        if (now - _puttingBackSince.Value < PutBackShowsFor)
            return;

        _puttingBack = false;
        _puttingBackSince = null;
        Draw();
    }

    /// <summary>
    /// Fixes the panel to something else, from the settings page, and puts it where that
    /// anchor makes sense: in front of the head; on the wrist, at the wrist size; or, for the
    /// room, exactly where the panel is right now, so choosing Room pins it rather than sending
    /// it to the room's origin. Opacity and curve stay.
    /// </summary>
    public void Anchor(OverlayAnchor anchor)
    {
        var current = _interaction.Placement;
        var offset = anchor switch
        {
            OverlayAnchor.Head => OverlayPlacement.Default.Offset,
            OverlayAnchor.LeftHand or OverlayAnchor.RightHand => OverlayPlacement.WristOffset,
            _ => (PanelGeometry.PanelPose(current, _lastTracking) ?? _lastTracking.Head.Then(Pose.From(OverlayPlacement.Default.Offset))).ToOverlayPose(),
        };

        Place(current with
        {
            Anchor = anchor,
            Offset = offset,
            Width = OverlayPlacement.WidthFor(anchor, current.Width),
            Wide = anchor is OverlayAnchor.LeftHand or OverlayAnchor.RightHand ? 1f : current.Wide,
            Tall = anchor is OverlayAnchor.LeftHand or OverlayAnchor.RightHand ? 1f : current.Tall,
        });
    }

    /// <summary>
    /// Whether the panel is worn on a hand. A wrist is read at a glance, so the panel shows the
    /// wrist screen there instead of the roster (two overlay modes design §3.2).
    /// </summary>
    /// <remarks>
    /// Not while it is being carried. A panel in mid-air on its way to somewhere is anchored to
    /// the hand that is carrying it, and swapping its screen for the wrist one halfway would make
    /// picking the panel up look like breaking it.
    /// </remarks>
    public bool OnWrist =>
        Holding is null && _interaction.Placement.Anchor is OverlayAnchor.LeftHand or OverlayAnchor.RightHand;

    /// <summary>
    /// A controller made up in code, read in place of one real hand while it has something to do
    /// (<see cref="MadeUpHand"/>). Only the test remote sets it. UI thread only.
    /// </summary>
    public MadeUpHand? MadeUp { get; set; }

    /// <summary>
    /// One look at the controllers: moves the cursor, holds or lets go of the panel, and raises
    /// taps and scrolls. Cheap when nothing is attached. UI thread only, because a moved cursor
    /// redraws the frame.
    /// </summary>
    /// <param name="elsewhere">A hand another panel over this one is using, left out here.</param>
    public void PollInput(TimeSpan now, Hand? elsewhere = null)
    {
        EndPutBack(now);

        // A hidden panel is not there to be pointed at, so it is read like one with no headset.
        if (Hidden || _runtime.Status.State is not OverlayRuntimeState.Running)
        {
            Busy = null;
            OnList = false;
            _dragging = false;
            _stickScrolling = false;

            // A list that was going stops: nothing is there to see it, and nothing would stop it.
            _rosterScroll.Touch();
            _eventScroll.Touch();
            _rulesScroll.Touch();
            _personScroll.Touch();
            var barWasShowing = _rayOnPanel || _hints is not null || _lit is not null;
            _rayOnPanel = false;
            _hints = null;
            _lit = null;
            if (_cursor is not null || barWasShowing)
            {
                _cursor = null;
                Draw();
            }

            return;
        }

        // The Dictate picture turns while the card says something is moving; drawn again when its step changes.
        var dictateStep = _dictate?.DictateMoves is true ? (int)(now.TotalMilliseconds / DictateFrameMilliseconds) % 8 : 0;
        if (dictateStep != _dictateFrame)
        {
            _dictateFrame = dictateStep;
            DrawDictateStep();
        }

        _lastTracking = _runtime.ReadTracking();

        // The test remote's made-up controller, standing in for one hand while it has something to
        // do. Never set outside a test copy started in debug mode.
        if (MadeUp is { } madeUp)
            _lastTracking = madeUp.Apply(_lastTracking, _interaction.Placement);

        var result = _interaction.Update(_lastTracking, now, elsewhere);

        // Read off the frame the person was looking at, before this poll moves or draws anything. A press
        // that came up in this same poll is the one from before.
        var letGo = _held;
        if (result.Pressed is { } pressed)
            _held = new HeldPress(SeenAt(pressed), _personScroll.Offset);

        var wasHolding = Holding;
        Holding = result.Holding;
        Busy = result.Holding ?? result.Pointer?.Hand;
        var barWasUp = _rayOnPanel;
        _rayOnPanel = result.RayOnPanel;
        OnList = result.Pointer is { } listPointer && IsListAt(listPointer.Across, listPointer.Down);

        var hintsWere = _hints;
        _hints = HintsFor(result);

        if (result.PlacementChanged)
        {
            _runtime.Place(result.Placement);
            PlacementChanged?.Invoke(result.Placement);
        }

        // Before the frame is drawn, so a frame drawn for the cursor or the bar has the list where it now is.
        var scrolled = ScrollLists(result, now);

        // Looked at on every poll, so a card moved away and back again still counts as moved.
        if (_held is { } held && _personScroll.Offset != held.CardOffset)
            held.CardMoved = true;

        var cursor = result.Pointer is { } p
            ? new PanelCursor(MathF.Round(p.Across / CursorStep) * CursorStep, MathF.Round(p.Down / CursorStep) * CursorStep)
            : (PanelCursor?)null;

        var litWas = _lit;
        _lit = LitUnder(result.Pointer);

        // Picking the panel up and putting it down change which screen is drawn without changing
        // the screen itself, and so does the bar coming up or going, so nothing else would redraw
        // it. One frame for all of it, however many changed at once.
        if (_stale || result.PlacementChanged || wasHolding != Holding || barWasUp != _rayOnPanel || hintsWere != _hints || litWas != _lit)
        {
            _cursor = cursor;
            Draw();
        }
        else if (cursor != _cursor)
        {
            _cursor = cursor;

            // A drag moves the ray every poll, and a whole new panel for each would not keep up with the
            // headset: while a list is moving, the ring is moved on the panel that is already drawn.
            if (scrolled || (_dragging && _dragOnList))
                DrawScrolled();
            else
                Draw();
        }
        else if (scrolled)
        {
            DrawScrolled();
        }

        foreach (var click in result.Clicks)
        {
            if (_swallowTap && IsListAt(click.Across, click.Down))
            {
                _swallowTap = false;
                continue;
            }

            if (click == result.Released && !StillAsPressed(letGo, click))
                continue;

            var target = TargetAt(click.Across, click.Down);
            switch (target)
            {
                // The bar is this panel's own business, never the drive loop's.
                case OverlayTarget.Lock when EditMode:
                    Switch(Placement with { Locked = !Placement.Locked });
                    break;
                case OverlayTarget.ClickThrough when EditMode:
                    Switch(Placement with { ClickThrough = !Placement.ClickThrough });
                    break;

                // The list's own arrow: this panel's business too, the list glides back to its top, moved by the
                // polls that follow.
                case OverlayTarget.BackToTop:
                    // A press that stopped a moving list is spent on the arrow, not kept for the next tap on the list.
                    _swallowTap = false;
                    ShownScroll.GlideToTop();
                    break;

                // Dictate is the companion's business, not the drive loop's: it starts the microphone.
                case OverlayTarget.DictateButton:
                    DictatePressed?.Invoke();
                    break;

                // Speaking a name is the companion's business too: it starts the microphone.
                case OverlayTarget.FindSpeak:
                    FindSpeakPressed?.Invoke();
                    break;

                // Close puts the panel away, like the window's Close button; the companion hides it.
                case OverlayTarget.ClosePanel:
                    CloseRequested?.Invoke();
                    break;

                // Out of edit mode the bar is not there to press, laid out or not.
                case OverlayTarget.Bar or OverlayTarget.Lock or OverlayTarget.ClickThrough or OverlayTarget.ResizeCorner:
                    break;
                default:
                    Tapped?.Invoke(target);
                    AskForName(target);
                    break;
            }
        }

    }

    /// <summary>
    /// Moves the list the page shows by what the hands did to it this poll: a new touch stops it, a drag on it moves
    /// it with the ray (the ray down is the list down, so towards the rows above), a stick moves it by how far it is
    /// pushed, the right stick only, and a drag let go leaves it going. Returns whether the list moved, which is
    /// when it is to be drawn again.
    /// </summary>
    private bool ScrollLists(InteractionResult result, TimeSpan now)
    {
        var seconds = Math.Clamp((now - _lastPoll).TotalSeconds, 0, MostScrollStep);
        _lastPoll = now;

        var scroll = ShownScroll;
        var before = scroll.Offset;

        // Another list, if it was going when the page changed, stays where it is.
        if (scroll != _rosterScroll)
            _rosterScroll.Touch();

        if (scroll != _eventScroll)
            _eventScroll.Touch();

        if (scroll != _rulesScroll)
            _rulesScroll.Touch();

        if (scroll != _personScroll)
            _personScroll.Touch();

        // A page with nothing that scrolls drawn (the wrist) leaves the lists as they are, so each is
        // where it was when it is drawn again. Only what is drawn is held to its ends.
        if (_root is null || ScrollingList.In(_root) is not { } shown)
        {
            scroll.Touch();
            _dragging = false;
            _dragOnList = false;
            _stickScrolling = false;
            _swallowTap = false;
            return false;
        }

        var max = shown.MaxOffset;
        var scale = OverlayView.HeadsetScale(Width);

        // The content may have got shorter since the list was last moved.
        scroll.Clamp(max);

        if (result.Touched)
        {
            // A press that stops a moving list only stops it, as on a phone: its release taps nothing.
            _swallowTap = scroll.Flinging || scroll.Gliding;
            scroll.Touch();
        }

        _stickScrolling = false;

        if (result.Drag is { } drag)
        {
            // Settled once, when the drag starts: the list moves under the ray and the press point may
            // no longer be inside it, and the drag goes on until the trigger is up.
            if (!_dragging)
            {
                _swallowTap = false;
                _dragging = true;
                _dragOnList = IsListAt(drag.From.Across, drag.From.Down);
            }

            if (_dragOnList)
                scroll.Drag(-drag.Down * Height * Placement.Longest / scale, max, now);
        }
        else
        {
            if (_dragging && _dragOnList)
                scroll.Release(now);

            _dragging = false;

            if (result.Pointer is { } pointer && result.Scroll.Y != 0f && IsListOrArrowAt(pointer.Across, pointer.Down))
            {
                _stickScrolling = true;
                scroll.Push(-result.Scroll.Y, seconds, max);
            }
            else if (!scroll.Glide(seconds))
            {
                scroll.Step(seconds, max);
            }
        }

        return scroll.Offset != before;
    }

    /// <summary>The longest a step of scrolling may take, in seconds, so a pause in the polling does not throw a list.</summary>
    private const double MostScrollStep = 0.1;

    /// <summary>
    /// Draws the list where it has been scrolled to, and the ring where the ray now is. The tree that drew the
    /// last frame is already laid out in full, so only the list's offset and the ring are changed and the same
    /// tree drawn again; a panel with no such list, or a ring that is there now and was not (or the other way
    /// round), is drawn again from the screen.
    /// </summary>
    private void DrawScrolled()
    {
        // Not with a picture newly arrived: the tree that was laid out does not have it.
        if (!_stale
            && _compositor is not null
            && _root is { } root
            && _drawn is { ScrollOffset: not null } drawn
            && ScrollingList.In(root) is { } list
            && (drawn.Cursor is null) == (_cursor is null)
            && _drawnLit == _lit)
        {
            var offset = ShownScroll.Offset;

            list.Offset = offset;

            if (_cursor is { } cursor && drawn.Cursor != cursor)
            {
                if (OverlayView.CursorLayer.In(root) is not { } ring)
                {
                    Draw();
                    return;
                }

                ring.At = cursor;
            }

            _drawn = drawn with { ScrollOffset = offset, Cursor = _cursor };
            _compositor.Invalidate();

            if (_compositor.DrawIfChanged(root))
                _runtime.Submit(_compositor.Surface);

            return;
        }

        Draw();
    }

    /// <summary>
    /// Draws the Dictate button again: a step of its picture, or a new voice level, percent or notice. The tree
    /// that drew the last frame is kept laid out, so only the button is swapped and the same tree drawn again;
    /// when the button was drawn in another state, or the tree has no such button, the panel is drawn again
    /// from the screen.
    /// </summary>
    private void DrawDictateStep()
    {
        if (_compositor is not null
            && _root is { } root
            && _drawn is { Dictate: { } shown } drawn
            && _dictate is { } card
            && shown.Dictate == card.Dictate
            && OverlayView.RedrawDictate(root, card with { Frame = _dictateFrame }, _look))
        {
            _drawn = drawn with { Dictate = card with { Frame = _dictateFrame } };
            _compositor.Invalidate();

            if (_compositor.DrawIfChanged(root))
                _runtime.Submit(_compositor.Surface);

            return;
        }

        Draw();
    }

    /// <summary>
    /// What lights under the ray: the control it is on, if a press could land there. Nothing while a
    /// list is moving, so the rows going by under a still ray do not each cost a frame.
    /// </summary>
    private OverlayTarget? LitUnder(Pointer? pointer)
    {
        if (pointer is not { } at || Scrolling)
            return null;

        var target = TargetAt(at.Across, at.Down);
        return Lit.Lights(target, EditMode) ? target : null;
    }

    /// <summary>
    /// Whether a point on the panel is on something that scrolls: the roster, a row of it, the events, or a
    /// person card taller than its room. Such a card's own buttons are part of it: a drag from one moves the
    /// card, a tap presses it. On a card with nothing to scroll they are pressed as the trigger goes down, so a
    /// ray that wobbles does not lose the tap.
    /// </summary>
    private bool IsListAt(float across, float down)
        => TargetAt(across, down) switch
        {
            OverlayTarget.Roster or OverlayTarget.Person or OverlayTarget.Events or OverlayTarget.Rules or OverlayTarget.Rule => true,
            var target => IsOnCard(target) && _root is { } root && ScrollingList.In(root) is { MaxOffset: > 0 },
        };

    /// <summary>Whether a target is the open person card or one of its buttons.</summary>
    private static bool IsOnCard(OverlayTarget? target)
        => target is OverlayTarget.PersonCard or OverlayTarget.BackFromPerson or OverlayTarget.RefreshPerson
            or OverlayTarget.OpenPersonPage or OverlayTarget.CopyName or OverlayTarget.MarkAvatar
            or OverlayTarget.RuleCard or OverlayTarget.BackFromRule or OverlayTarget.PutRuleInChat;

    /// <summary>
    /// What is drawn under a point and where on the panel it is, with whose card is open and the avatar it
    /// names: the same button in the same place for another of either would press something else.
    /// </summary>
    private Seen SeenAt(Pointer at)
    {
        var point = new Point(at.Across * Width, at.Down * Height);
        var under = _root is null
            ? null
            : OverlayTargets.Find(_root).Where(placed => placed.Bounds.Contains(point)).Select(placed => (PlacedTarget?)placed).LastOrDefault();

        return new Seen(under, _drawn?.Person?.SubjectId, _drawn?.Person?.AvatarName, _drawn?.OpenRule?.Id);
    }

    /// <summary>
    /// Whether a held press that has come up as a tap may press what is there now. One that went down on the
    /// person card, or would land on it, presses only what was under the ray when the trigger went down: the
    /// card has not been scrolled since, and the same thing is in the same place. The lists are not held to this.
    /// </summary>
    private bool StillAsPressed(HeldPress? press, Pointer at)
    {
        var now = SeenAt(at);

        if (!IsOnCard(press?.Saw.Under?.Target) && !IsOnCard(now.Under?.Target))
            return true;

        return press is not null && !press.CardMoved && press.CardOffset == _personScroll.Offset && press.Saw == now;
    }

    private readonly record struct Seen(PlacedTarget? Under, string? Person, string? Avatar, Guid? Rule = null);

    /// <summary>A trigger held back as a tap or a drag: what it went down on, and how far down the card was scrolled.</summary>
    private sealed class HeldPress(Seen saw, double cardOffset)
    {
        public Seen Saw { get; } = saw;

        public double CardOffset { get; } = cardOffset;

        public bool CardMoved { get; set; }
    }

    /// <summary>
    /// Whether the stick scrolls the list under a point: on the list, or on its back-to-top arrow, which floats over
    /// the list. Not for a drag, which the arrow does not start.
    /// </summary>
    private bool IsListOrArrowAt(float across, float down)
        => IsListAt(across, down) || TargetAt(across, down) is OverlayTarget.BackToTop;

    /// <summary>
    /// The hints for what a hand is doing to the panel, or none: a hand pointing at it shows how to
    /// take it, a hand holding it shows how to size and push it, and a pill is lit while the
    /// control it names is down. Not on a wrist, where the panel is too small to read them and the
    /// worn hand is left out of all of it.
    /// </summary>
    /// <remarks>
    /// Polled thirty times a second, so the hints are made again only when what they are made from
    /// changes, not on every poll.
    /// </remarks>
    private ControlHints? HintsFor(InteractionResult result)
    {
        if (OnWrist || (result.Holding ?? result.Pointer?.Hand) is not { } hand)
        {
            _hintsFrom = null;
            return null;
        }

        var controller = (_runtime as IControllerKind)?.ControllerOf(hand);
        var holding = result.Holding is not null;
        var mine = _lastTracking[hand];
        var other = _lastTracking[hand == Hand.Left ? Hand.Right : Hand.Left];
        var lit = new HintLights(
            mine.Grab,
            other.Tracked && other.Grab,
            OverlayInteraction.Stick(mine.Scroll) != Vector2.Zero
                || (other.Tracked && OverlayInteraction.Stick(other.Scroll) != Vector2.Zero));

        // Whether the panel is locked or lets rays through is decided when it is drawn, in PanelBar.For.
        var from = (controller, holding, lit);
        if (_hintsFrom != from || _hints is null)
        {
            _hintsFrom = from;
            return ControlHints.For(controller, holding, lit);
        }

        return _hints;
    }

    /// <summary>
    /// Puts the runtime's keyboard up for a tap that means typing a name: the Name filter being
    /// opened, or its box tapped. One tap, rather than opening the filter and then aiming at the
    /// box as well.
    /// </summary>
    private void AskForName(OverlayTarget? target)
    {
        if (_runtime is not IOverlayKeyboard { CanType: true } keyboard)
            return;

        if (target is OverlayTarget.TypeHeadsUp words)
        {
            if (keyboard.ShowKeyboard(words.Text, Modbot.Shared.HeadsUps.HeadsUpRules.MaxTextLength))
            {
                _typingHeadsUp = true;
                _typingFor = null;
                _typingFind = false;
            }
        }
        else if (target is OverlayTarget.TypeName box)
        {
            if (keyboard.ShowKeyboard(box.Text))
            {
                _typingFor = box.List;
                _typingHeadsUp = false;
                _typingFind = false;
            }
        }
        else if (target is OverlayTarget.TypeFind find)
        {
            if (keyboard.ShowKeyboard(find.Text))
            {
                _typingFind = true;
                _typingFor = null;
                _typingHeadsUp = false;
            }
        }
        else if (target is OverlayTarget.FindToggle
            && _drawn is { Find: not { Open: true } } shut
            && keyboard.ShowKeyboard(shut.Find?.Text ?? string.Empty))
        {
            // Opening the box brings the keyboard up with it, as opening the Name filter does.
            _typingFind = true;
            _typingFor = null;
            _typingHeadsUp = false;
        }
        else if (target is OverlayTarget.Filter { Part: FilterPart.Name } chip
            && FiltersOf(chip.List) is { } filters
            && filters.Open != FilterPart.Name
            && keyboard.ShowKeyboard(filters.Name ?? string.Empty))
        {
            _typingFor = chip.List;
            _typingHeadsUp = false;
            _typingFind = false;
        }
    }

    private ListFilters? FiltersOf(OverlayPage list) => _drawn is not { } drawn ? null : list switch
    {
        OverlayPage.Events => drawn.EventFiltersOrNone,
        _ => drawn.RosterFiltersOrNone,
    };

    /// <summary>What is drawn under a point on the panel, from the tree that drew the current frame.</summary>
    public OverlayTarget? TargetAt(float across, float down)
        => _root is null ? null : OverlayTargets.At(_root, new Point(across * Width, down * Height));

    /// <summary>
    /// Whether a ray at this point is on the panel: on something drawn, or on the bar or the resize
    /// corner while they can be used (the corner is clear, so it is not drawn into the count).
    /// </summary>
    private bool IsDrawnAt(float across, float down)
        => IsOnBar(across, down)
            || IsOnCorner(across, down)
            || (_root is { } root && OverlayTargets.Drawn(root, new Point(across * Width, down * Height)));

    private bool IsOnBar(float across, float down)
        => EditMode && TargetAt(across, down) is OverlayTarget.Bar or OverlayTarget.Lock or OverlayTarget.ClickThrough;

    private bool IsOnCorner(float across, float down)
        => EditMode && TargetAt(across, down) is OverlayTarget.ResizeCorner;

    /// <summary>
    /// How much of its width the panel draws across: the framed screen is narrower than the square (its
    /// words are sized against a wider one), so the resize corner is that much nearer the left.
    /// </summary>
    private float PanelAcrossShare()
        => (float)(OverlayView.HeadsetPanelWidth(Showing, Width) / Width);

    /// <summary>One of the bar's switches, pressed: applied, saved and drawn at once.</summary>
    private void Switch(OverlayPlacement placement)
    {
        _interaction.Place(placement);
        Holding = null;
        _runtime.Place(_interaction.Placement);
        PlacementChanged?.Invoke(_interaction.Placement);
        Draw();
    }

    /// <summary>
    /// Configures Avalonia the way both the overlay and the client window need it.
    /// </summary>
    /// <remarks>
    /// The embedded font is not a style choice. An overlay that renders in whatever the machine
    /// happens to have installed — or fails because it has nothing — is unacceptable in the one
    /// moment it matters, and a renderer that fetches a font from a CDN is a network call this
    /// program has no business making. <see cref="DesignTokens.FontFamily"/> still names IBM Plex
    /// Sans first, so a machine that has it matches the web UI exactly; the embedded face is what
    /// every other machine gets.
    /// </remarks>
    public static AppBuilder ConfigureAvalonia<TApp>() where TApp : Application, new()
        => AppBuilder.Configure<TApp>()
            .UseSkia()
            .WithInterFont();

    /// <summary>Brings Avalonia up offscreen, with no window and no message loop.</summary>
    public static AppBuilder ConfigureOffscreen<TApp>() where TApp : Application, new()
        => ConfigureAvalonia<TApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public OverlayRuntimeStatus Status => _runtime.Status;

    public int FramesDrawn => _compositor?.FramesDrawn ?? 0;

    /// <summary>Whether the renderer and the texture exist right now.</summary>
    public bool IsDrawing => _compositor is not null;

    public OverlayRuntimeStatus Start()
    {
        var status = _runtime.Start();

        // Freshly attached: the panel goes where it was left, and whatever was drawn last is
        // handed over again, so it comes back as it was rather than blank until something changes.
        // A texture that was only just made holds nothing, so there the screen is drawn again
        // instead, which is what Open arranges by forgetting what was drawn.
        if (status.State is OverlayRuntimeState.Running)
        {
            _runtime.Place(_interaction.Placement);
            Open();

            if (!Draw() && _compositor is { FramesDrawn: > 0 } compositor)
                _runtime.Submit(compositor.Surface);

            // A fresh attachment shows its overlay; a panel that was hidden stays hidden.
            if (Hidden)
                _runtime.Hide();
        }

        return status;
    }

    /// <summary>
    /// Makes the renderer and the texture, if this panel owns their making and they are not made
    /// yet. Throws what the graphics card throws; the caller decides what that means.
    /// </summary>
    private void Open()
    {
        if (_compositor is not null || _makeCompositor is null)
            return;

        _compositor = _makeCompositor();

        // A texture just made is empty, so nothing that was on the panel before is still there.
        _drawn = null;
    }

    /// <summary>
    /// Gives the renderer and the texture back, with the graphics device behind them. Only for a
    /// panel that can make them again: one handed a surface keeps the surface it was handed.
    /// </summary>
    private void LetGo()
    {
        if (_makeCompositor is null || _compositor is null)
            return;

        _compositor.Dispose();
        _compositor = null;

        // Nothing is drawn any more, so nothing is laid out to match a tap against, and the frame
        // the debug window was shown is gone with the texture it came from.
        _drawn = null;
        _root = null;
        _lastFrame = null;
    }

    /// <summary>
    /// Lets the runtime be heard: a closing SteamVR or WiVRn detaches the overlay, and the texture
    /// and the graphics device go back with it rather than being held until the moderator quits.
    /// </summary>
    public void Poll()
    {
        _runtime.Poll();

        DeliverTyped();

        if (_runtime.Status.State is not OverlayRuntimeState.Running && !KeepLastFrame)
            LetGo();
    }

    /// <summary>
    /// Hears Done on the keyboard without the rest of <see cref="Poll"/>, for the loop that reads
    /// the controllers: unlike the loop that polls, it never waits on the server. UI thread only.
    /// </summary>
    public void HearTyping()
    {
        (_runtime as IOverlayKeyboard)?.HearKeyboard();
        DeliverTyped();
    }

    /// <summary>Done pressed on the keyboard: the words go to what it was put up for.</summary>
    private void DeliverTyped()
    {
        if (_runtime is not IOverlayKeyboard keyboard || keyboard.TakeTyped() is not { } typed)
            return;

        if (_typingHeadsUp)
        {
            _typingHeadsUp = false;
            HeadsUpTyped?.Invoke(typed);
        }
        else if (_typingFind)
        {
            _typingFind = false;
            FindTyped?.Invoke(typed);
        }
        else if (_typingFor is { } list)
        {
            _typingFor = null;
            NameTyped?.Invoke(list, typed);
        }
    }

    /// <summary>
    /// Replaces what the overlay shows. Redraws only if the new state would look different, so a
    /// caller may hand over the same screen as often as it likes. <strong>UI thread only:</strong>
    /// a changed screen is built out of Avalonia controls, which refuse any other thread.
    /// </summary>
    public bool Update(OverlayScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        _live = screen;
        return Draw();
    }

    /// <summary>
    /// A screen shown in place of the live one, for the companion's debug page. Null shows the
    /// live screen again. UI thread only, like <see cref="Update"/>.
    /// </summary>
    public OverlayScreen? Pinned
    {
        get => _pinned;
        set
        {
            _pinned = value;
            Draw();
        }
    }

    /// <summary>
    /// The colours the panel is drawn in: Modbot's own, or VRChat's. Drawn
    /// again at once when it changes. UI thread only, like <see cref="Update"/>.
    /// </summary>
    public OverlayLook Look
    {
        get => _look;
        set
        {
            value ??= OverlayLook.Headset;
            if (ReferenceEquals(_look, value))
                return;

            _look = value;

            // The screen is the same one, so it would be taken for already drawn.
            _drawn = null;
            Draw();
        }
    }

    private OverlayLook _look = OverlayLook.Headset;

    /// <summary>
    /// The picture addresses the screen showing may ask the picture store for, so the store keeps
    /// those pictures while they are on the panel.
    /// </summary>
    public IReadOnlyCollection<string> PictureAddresses
        => _drawn is { } drawn ? drawn.PictureAddresses() : [];

    /// <summary>
    /// A picture the screen asked for has arrived. Only marked here, and drawn by the next poll or screen, so
    /// many arriving together make one frame, and a hidden panel draws it when it is next read. UI thread only,
    /// like <see cref="Update"/>.
    /// </summary>
    public void PictureArrived() => _stale = true;

    /// <summary>What the overlay shows right now: the pinned screen, else the live one, else idle.</summary>
    public OverlayScreen Showing => _drawn ?? OverlayScreen.Idle;

    /// <summary>The control the last frame drew lit, because the ray was on it, or null.</summary>
    public OverlayTarget? LitUp => _drawnLit;

    /// <summary>The controller hints in the frame drawn right now; null when there are none.</summary>
    public ControlHints? Hints => _drawnBar.Hints;

    /// <summary>
    /// Whether a copy of each drawn frame is kept for <see cref="LastFrame"/>. Off unless a
    /// window is showing the frame, because the copy is four megabytes a draw.
    /// </summary>
    /// <remarks>
    /// Switching it on also starts the drawing, headset or no headset: the Debug page's overlay
    /// window shows the very bytes the panel would hand a compositor, and there are no such bytes
    /// while there is no renderer. That is the one thing that draws without a runtime attached,
    /// and it is only ever on while the companion has a Debug page.
    /// </remarks>
    public bool KeepLastFrame
    {
        get => _keepLastFrame;
        set
        {
            _keepLastFrame = value;

            if (!value)
            {
                // Dropped, so switching it on again never shows a picture from before.
                _lastFrame = null;
                return;
            }

            Open();

            // Drawn even if the screen has not changed: the copy is made by a draw.
            _stale = true;
            Draw();
        }
    }

    private bool _keepLastFrame;

    /// <summary>
    /// The last frame drawn, premultiplied BGRA and tightly packed, while
    /// <see cref="KeepLastFrame"/> is on. Empty otherwise, and before the first draw.
    /// </summary>
    public ReadOnlyMemory<byte> LastFrame => _lastFrame ?? ReadOnlyMemory<byte>.Empty;

    public int Width { get; }

    public int Height { get; }

    private bool Draw()
    {
        // No renderer and no texture: no headset has attached yet, so there is nowhere to put a
        // frame. The screen is kept, and drawn the moment one does.
        if (_compositor is null)
            return false;

        // Just put back: a panel with nothing to say draws its card for a few seconds, and one the
        // drive loop has not handed a screen yet draws the idle one, so it is there to be seen.
        var next = (_pinned ?? _live ?? (_puttingBack ? OverlayScreen.Idle : null))?.WithCursor(_cursor);
        if (next is { IsIdle: true } && _puttingBack)
            next = next with { ShowIdleCard = true };

        // A runtime with no keyboard: the Name filter has nothing to type with here.
        if (next is not null && !CanType)
            next = next with { NoKeyboard = true };

        // Dictate is at the top of this panel only; the desktop window draws its own.
        if (next is not null && _dictate is { } dictate)
            next = next with { Dictate = dictate with { Frame = _dictateFrame } };

        // The speech button of the Find box is the host's, as Dictate is.
        if (next is { Find: { } find } && _findMic is { } findMic)
            next = next with { Find = find with { Mic = findMic } };

        // The lists move by pixels here, from the top again when the driver says it is another list.
        if (next is not null)
        {
            if (next.RosterListId != _rosterListId)
            {
                _rosterListId = next.RosterListId;
                _rosterScroll.Reset();
            }

            if (next.EventListId != _eventListId)
            {
                _eventListId = next.EventListId;
                _eventScroll.Reset();
            }

            // Kept before the wrist takes the page over, so the card is where it was when the panel comes off it.
            var person = next.Page is OverlayPage.Person
                ? next.Person?.SubjectId
                : next.Page is OverlayPage.Rule ? "rule " + next.OpenRule?.Id : null;
            if (person != _scrolledPerson)
            {
                _scrolledPerson = person;
                _personScroll.Reset();
            }

            // The Rules list starts from its top each time it is opened from another page; an open rule's Back leaves it where it was.
            var inRules = next.Page is OverlayPage.Rules or OverlayPage.Rule;
            if (inRules && !_scrolledRules)
                _rulesScroll.Reset();
            _scrolledRules = inRules;

            // The moderator's own row stays at the top while the others scroll under it, as in the desktop window.
            next = next with
            {
                ScrollOffset = ScrollFor(next).Offset,
                PinOwnRow = true,
            };
        }

        // Worn on a wrist, the panel is a sixth of the width it is in front of the head, and the
        // roster at that size is a grey smear. The wrist screen is what it shows there instead.
        if (next is not null && OnWrist)
            next = next with { Page = OverlayPage.Wrist };

        // Up while a ray is on the panel, used or let through; drawn as nothing otherwise.
        var placement = _interaction.Placement;
        var bar = PanelBar.For(placement, _rayOnPanel && EditMode, _hints, corner: EditMode && !OnWrist && Holding is null);

        // The opacity is part of the picture: the ground is drawn see-through, so a new one is a new frame.
        var alpha = placement.GroundAlpha;

        if (next is null || (!_stale && _drawn is not null && _drawn.LooksTheSameAs(next) && _drawnBar == bar && _drawnLit == _lit && _drawnAlpha == alpha))
            return false;

        _stale = false;
        _drawn = next;
        _drawnBar = bar;
        _drawnLit = _lit;
        _drawnAlpha = alpha;
        _compositor.Invalidate();

        // The cursor is drawn over the bar as well as the cards, so the frame draws it rather
        // than the view.

        // Laid out in the texture's own pixels, as wide and as tall as the panel has been made, so
        // the words keep their size and there is more of the list; then drawn smaller by the longer
        // side to fit the texture's square. The bar and the corner shrink with it, so they keep
        // their size in the room as well.
        Control root = PanelFrame.Main(
            OverlayView.BuildForHeadset(next with { Cursor = null }, GroupIcon, _look, Width, placement.Wide, alpha),
            bar,
            next.Cursor,
            Height * placement.Tall,
            OverlayView.HeadsetPanelWidth(next, Width, placement.Wide),
            Math.Max(Width * placement.Wide, Height * placement.Tall));
        if (placement.Longest > 1f)
            root = new Zoom(1.0 / placement.Longest, root);

        if (_lit is not null)
            new Lit().Show(root, _lit, _look.Tokens);

        if (!_compositor.DrawIfChanged(root))
            return false;

        // Kept laid out, so a tap can be matched against what is actually on the panel.
        _root = root;
        _runtime.Submit(_compositor.Surface);
        return true;
    }

    /// <summary>Passes frames through, keeping a copy of the last one when the host asks.</summary>
    private sealed class FrameKeeper(IFrameRenderer inner, OverlayHost host) : IFrameRenderer
    {
        public int Width => inner.Width;

        public int Height => inner.Height;

        public ReadOnlySpan<byte> Render(Control root)
        {
            var frame = inner.Render(root);

            if (host.KeepLastFrame)
            {
                if (host._lastFrame is null || host._lastFrame.Length != frame.Length)
                    host._lastFrame = new byte[frame.Length];

                frame.CopyTo(host._lastFrame);
            }

            return frame;
        }

        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    /// Whether the panel has been hidden and not shown since: by the show and hide button, or by
    /// "hide overlay" said out loud. Kept here, not just in the runtime, so a reattach (which shows
    /// the overlay again) puts the curtain back, and so the panel takes no pointing while it is down.
    /// Hidden takes down only the panel: the connection to the VR runtime stays.
    /// </summary>
    public bool Hidden { get; private set; }

    public void Show()
    {
        Hidden = false;
        _runtime.Show();
    }

    public void Hide()
    {
        Hidden = true;
        _runtime.Hide();
    }

    public void Dispose()
    {
        _runtime.Dispose();
        _compositor?.Dispose();
        _compositor = null;
    }
}
