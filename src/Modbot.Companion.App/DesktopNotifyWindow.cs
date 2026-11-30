using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Win32;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// The notification overlay on a monitor: a small window in a corner of the screen that shows a
/// notification as it arrives and then lets it go.
/// </summary>
/// <remarks>
/// <para><strong>It is not the window the shortcut brings up.</strong> That one is read when a
/// moderator decides to look; this one is only ever there to tell them something they were not
/// looking for. Different window, its own switch, its own lifetime: it is not summoned by the
/// shortcut and it does not go away when the other window is dismissed (desktop overlay design
/// §7).</para>
/// <para><strong>It never takes the keyboard from VRChat.</strong> It is shown without being
/// activated, and on Windows it is marked as a window that cannot be activated. Outside edit mode a
/// click passes straight through it — so a moderator who clicks where it happens to be is clicking
/// the game. There is nothing on it to press then, except while the update prompt is up
/// (<c>UpdatePrompt</c>): then, with the plain hand, a click lands on the window, for its Update and
/// Later buttons. It is still never activated, so VRChat keeps the keyboard, and it is click-through
/// again the moment the prompt is answered (update checking design §10). With the slashed hand a
/// click passes through the buttons too (<see cref="DesktopNotifyClicks"/>).</para>
/// <para><strong>It sits where it was put.</strong> Where a hand last dragged it, or else one of the
/// six corners from settings, on the screen VRChat's window is on while there is one, so it is where
/// the moderator is looking, and otherwise on the screen Modbot's own window is on. From a corner it
/// follows VRChat's window from screen to screen while it is up; nothing it shows can move it. A
/// saved spot that is on no screen there is now falls back to the corner. All it asks of VRChat's
/// window is where it is.</para>
/// <para><strong>Edit mode.</strong> The bar with the lock and the hand shows under the box the
/// cards stack in, and the window can be dragged by the bar or the box unless it is locked. A corner
/// at the bottom right drags it up to twice its ordinary size. The text keeps its size; the extra
/// room is room for more pop-ups. In a corner of the screen the drag grows it away from the anchored
/// edges: pull toward the middle of the screen. Two quick clicks on the corner put it back in its
/// chosen corner at its ordinary size. With the hand slashed, only the bar answers the mouse.
/// Locked in edit mode with the plain hand, only the bar does, and the cards while there are any;
/// the empty parts of the window pass a click through.</para>
/// <para><strong>Nothing is drawn while nothing is happening.</strong> Outside edit mode an empty
/// stack hides the window outright rather than leaving an empty frame in the corner, which is the
/// thing that makes people turn overlays off.</para>
/// <para><strong>It reads nothing and sends nothing.</strong> The notifications are pushed into it
/// by the client, out of what the client already holds. This window has no client, no address and
/// no socket, and no server can tell it to appear or to show anything.</para>
/// </remarks>
internal sealed class DesktopNotifyWindow : Window
{
    /// <summary>Wide enough for a name and a line about it, narrow enough to stay out of the way.</summary>
    private const double PanelWidth = 340;

    /// <summary>
    /// The least height a dragged-taller window keeps, which is what "ordinary" means for height:
    /// the window is otherwise exactly as tall as the cards in it, so it has no size of its own to
    /// be a multiple of. About two cards' worth.
    /// </summary>
    private const double OrdinaryHeight = 120;

    private const int GwlExStyle = -20;

    /// <summary>A click goes through to whatever is underneath, which is the game. Only with <see cref="WsExLayered"/>.</summary>
    private const long WsExTransparent = 0x00000020;

    /// <summary>
    /// Without this, <see cref="WsExTransparent"/> does not let a click reach another program's
    /// window (measured 2026-11-29: .agent/research/2026-09-26-companion-map.md §8.5). It stays on;
    /// only the other bit is switched.
    /// </summary>
    private const long WsExLayered = 0x00080000;

    /// <summary>Tells Windows a layered window's solidity is one number for the whole window.</summary>
    private const uint LwaAlpha = 0x00000002;

    /// <summary>Clicking it never brings it to the front, so VRChat keeps the keyboard.</summary>
    private const long WsExNoActivate = 0x08000000;

    /// <summary>Keeps it out of Alt-Tab; it is not a window anybody switches to.</summary>
    private const long WsExToolWindow = 0x00000080;

    /// <summary>Windows asks a window, before a click activates it, whether it may.</summary>
    private const uint WmMouseActivate = 0x0021;

    /// <summary>The answer to <see cref="WmMouseActivate"/>: take the click, but do not activate.</summary>
    private const int MaNoActivate = 3;

    private readonly ContentControl _cards = new();

    // The box the cards stack in, with its dashed outline and resize corner, and the bar with the
    // lock and the hand under it. The bar and the outline show in edit mode only.
    private readonly Grid _box = new() { Background = Brushes.Transparent };

    private readonly Rectangle _outline = new()
    {
        Stroke = new SolidColorBrush(DesignTokens.Vr.Palette.TextDim, 0.7),
        StrokeThickness = 2,
        StrokeDashArray = [4, 3],
        RadiusX = 6,
        RadiusY = 6,
        IsHitTestVisible = false,
        IsVisible = false,
    };

    private readonly Border _barHost = new()
    {
        IsVisible = false,
        // As wide as the window, so the strips beside the bar drag it too; the bar itself stays centred.
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        Background = Brushes.Transparent,
    };

    private readonly Lit _barLit = new();
    private OverlayTarget? _barLitTarget;

    // Whether the settings have been given yet: until then the empty box is not put up.
    private bool _applied;

    private NotificationScreen _drawn = NotificationScreen.Empty;
    private DesktopNotifySettings _settings = DesktopNotifySettings.Default;
    private OverlayLook _look = OverlayLook.Headset;
    private int _groundOpacity = SharedOverlaySettings.MaximumOpacity;

    // What the mouse is on and lights up, by the same rule the headset's laser lights things by.
    private readonly Lit _lit = new();
    private OverlayTarget? _litTarget;
    private Point? _mouse;

    // Whether the window has been opened. From then on every pass asks Windows for its style again,
    // so an ask that failed is made again.
    private bool _opened;

    // While only parts of the window take clicks, whether the mouse is over one of them. A window
    // that passes clicks through cannot hear the mouse, so it is watched.
    private bool _overPart;
    private readonly DispatcherTimer _throughWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };

    // Runs only after Windows has refused the layered bit, until a pass gets it on.
    private readonly DispatcherTimer _layeredRetry = new() { Interval = TimeSpan.FromMilliseconds(50) };

    // The resize corner at the bottom right, shown in edit mode, and the resize that is under way:
    // where the mouse was on the screen, and the size then.
    private readonly Border _corner = ResizeCorner.Create();
    private (PixelPoint Pointer, double Wide, double Tall)? _resizing;
    private bool _editMode;

    // The drag that is under way: where the mouse and the window were on the screen when it began.
    private (PixelPoint Pointer, PixelPoint From)? _drag;

    // The screen it was last placed on, and the VRChat window it asks about to choose one.
    private readonly DispatcherTimer _followWatch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private nint _vrchat;
    private PixelRect _placedOn;
    private bool _followFailing;
    private double _wide = 1;
    private double _tall = 1;

    public DesktopNotifyWindow()
    {
        Title = "Modbot";
        Icon = Brand.Icon();
        Width = PanelWidth;
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;

        // The whole point: it appears without taking the front from the game.
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;

        // Each card paints its own surface; the rest of the window lets the game through, so a
        // corner with one short card in it is not a slab over the game.
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;

        // Words on a see-through ground are smoothed in grey. Smoothing by a screen's red, green and
        // blue stripes leaves solid black and coloured blocks around them there.
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);

        _corner.Margin = new Thickness(0, 0, 4, 4);
        _corner.PointerPressed += CornerPressed;
        _corner.PointerMoved += CornerMoved;
        _corner.PointerReleased += CornerReleased;
        _corner.PointerCaptureLost += (_, _) => EndResize();
        _throughWatch.Tick += (_, _) => WatchTheMouse();
        _layeredRetry.Tick += (_, _) =>
        {
            _layeredRetry.Stop();

            if (IsVisible)
                PassOrTakeClicks();
        };
        _followWatch.Tick += (_, _) => FollowVRChat();
        PaintCorner();
        PaintBar();

        _box.Children.AddRange([_outline, _cards, _corner]);
        _barHost.PointerPressed += OnBarPressed;
        _barHost.PointerMoved += OnBarMoved;
        _barHost.PointerExited += (_, _) => LightBar(null);
        _box.PointerPressed += OnBoxPressed;

        // A window can be dragged by its bar or by its box; whichever took the press holds the mouse.
        foreach (Control held in new Control[] { _barHost, _box })
        {
            held.PointerMoved += DragMoved;
            held.PointerReleased += DragReleased;
            held.PointerCaptureLost += (_, _) => EndDrag();
        }

        // The bar is docked first so the box fills what is above it.
        DockPanel.SetDock(_barHost, Dock.Bottom);
        Content = new DockPanel { Children = { _barHost, _box } };

        _cards.PointerMoved += OnCardsMoved;
        _cards.PointerExited += (_, _) =>
        {
            _mouse = null;
            Light(null);
        };

        // While clicks land on it, the style bit alone is not the only guard: a click is also
        // answered "do not activate" when Windows asks, so it can never take VRChat's focus.
        if (OperatingSystem.IsWindows())
            Win32Properties.AddWndProcHookCallback(this, KeepFocusOnTheGame);

        // The window is as tall as what is in it, so where it goes is worked out again every time
        // that changes — otherwise a bottom corner would drift as cards come and go.
        SizeChanged += (_, _) => Place();
        Opened += (_, _) =>
        {
            KeepItOutOfTheWay();
            Place();
        };
    }

    /// <summary>
    /// A button of a card that asks was clicked: the card's id, and whether it was the first button.
    /// </summary>
    public event Action<string, bool>? PopUpAnswered;

    /// <summary>
    /// A hand changed something on the window (where it is, its size, the lock or the hand): the
    /// settings with it, to be saved.
    /// </summary>
    public event Action<DesktopNotifySettings>? SettingsChanged;

    /// <summary>
    /// The Edit mode switch: the bar with the lock and the hand, the dashed outline and the resize
    /// corner. With it on the window is up even with no pop-ups, so there is a box to drag.
    /// </summary>
    public bool EditMode
    {
        get => _editMode;
        set
        {
            if (_editMode == value)
                return;

            _editMode = value;
            Refresh();
        }
    }

    /// <summary>
    /// Which visual the window is placed beside, so it lands on the monitor Modbot's own window is
    /// on when there is no VRChat window to follow (<see cref="ScreenToUse"/>). Null puts it on the
    /// main screen.
    /// </summary>
    public Visual? PlaceNear { get; set; }

    /// <summary>
    /// The colours the pop-ups are drawn in: Modbot's own until others are given. Drawn again at
    /// once while something is up.
    /// </summary>
    public OverlayLook Look
    {
        get => _look;
        set
        {
            if (ReferenceEquals(_look, value))
                return;

            _look = value;
            PaintCorner();
            DrawAgain();
        }
    }

    /// <summary>
    /// How solid the ground under each card is, from 10 to 100: the one opacity every panel shares.
    /// Only the ground thins out; what is written on a card stays solid.
    /// </summary>
    public int GroundOpacity
    {
        get => _groundOpacity;
        set
        {
            var opacity = SharedOverlaySettings.ClampOpacity(value);
            if (_groundOpacity == opacity)
                return;

            _groundOpacity = opacity;
            DrawAgain();
        }
    }

    /// <summary>The cards that are up, drawn again after something about how they are drawn changed.</summary>
    private void DrawAgain()
    {
        if (_drawn.IsEmpty)
            return;

        _cards.Content = Cards(_drawn);
        Relight();
        Place();
    }

    /// <summary>The cards in the colours in use. Drawn smaller than the headset's, which are sized for a panel a metre away: a card that size on a monitor would cover a corner of the game.</summary>
    private Control Cards(NotificationScreen screen)
        => NotificationView.Build(screen, _look, NotificationView.DesktopScale, (byte)(_groundOpacity * 255 / 100));

    /// <summary>The spot, the size, the lock and the hand, and whether it may be up at all.</summary>
    public void Apply(DesktopNotifySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        _wide = DesktopPanelSize.Clamp(settings.Wide);
        _tall = DesktopPanelSize.Clamp(settings.Tall);
        _applied = true;
        PaintBar();

        if (!settings.On)
        {
            Clear();
            return;
        }

        Refresh();
    }

    /// <summary>
    /// What is up right now, newest first. Outside edit mode an empty stack hides the window; nothing
    /// is drawn for nothing.
    /// </summary>
    public bool Update(NotificationScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        if (!_settings.On)
        {
            Clear();
            return false;
        }

        if (_drawn.LooksTheSameAs(screen) && IsVisible == (!screen.IsEmpty || _editMode))
            return false;

        _drawn = screen;
        _cards.Content = screen.IsEmpty ? null : Cards(screen);

        if (screen.IsEmpty)
            ForgetTheMouse();
        else
            Relight();

        Refresh();
        return true;
    }

    /// <summary>Takes it away, edit mode or not: the switch turned off, or the window being closed.</summary>
    public void Clear()
    {
        _drawn = NotificationScreen.Empty;
        _cards.Content = null;
        PutAway();
    }

    /// <summary>
    /// Shows or hides the window for what it holds now: up while it is on and has cards, or is in
    /// edit mode, and put where it goes.
    /// </summary>
    private void Refresh()
    {
        _barHost.IsVisible = _editMode;
        _outline.IsVisible = _editMode && !_settings.Locked;
        PaintCorner();

        if (!_settings.On || (_drawn.IsEmpty && !(_editMode && _applied)))
        {
            PutAway();
            return;
        }

        if (!IsVisible)
            Show();

        ApplySize();
        WatchTheMouseWhileNeeded();
        FollowVRChatWhileUp();
    }

    private void ForgetTheMouse()
    {
        // Hiding under the mouse may raise no PointerExited, so the next card would light a stale spot.
        _mouse = null;
        _litTarget = null;
        LightBar(null);
    }

    private void PutAway()
    {
        ForgetTheMouse();

        // A drag or a resize the window is hidden in the middle of ends where it got to. Both are
        // ended first, so that whatever saving them brings back up is hidden again here.
        EndDrag();
        EndResize();

        _throughWatch.Stop();
        _layeredRetry.Stop();
        _followWatch.Stop();
        _overPart = false;

        if (IsVisible)
            Hide();
    }

    /// <summary>
    /// The screen the pop-ups go on: the one VRChat's window is on while there is a VRChat window
    /// to look at, so they are where the moderator is looking, and otherwise the one Modbot's own
    /// window is on, then the main screen.
    /// </summary>
    /// <remarks>
    /// All that is asked of VRChat is where its window is (<see cref="VRChatWindow.Look"/>, the
    /// same question the desktop overlay asks). Nothing of it is moved, resized, read or sent keys.
    /// A minimised window has no picture and does not count: it is not a screen anybody is looking at.
    /// </remarks>
    private Avalonia.Platform.Screen? ScreenToUse()
    {
        try
        {
            var look = VRChatWindow.Look(_vrchat);
            _vrchat = look.Handle;

            if (look.Window.HasPicture && Screens.ScreenFromPoint(new PixelPoint(look.CentreX, look.CentreY)) is { } onVRChat)
                return onVRChat;
        }
        catch (Exception ex)
        {
            if (!_followFailing)
                Serilog.Log.Warning(ex, "The pop-ups could not ask where VRChat's window is ({Reason}); they go on Modbot's screen", ex.Message);

            _followFailing = true;
        }

        return (PlaceNear is not null ? Screens.ScreenFromVisual(PlaceNear) : null)
            ?? Screens.Primary
            ?? Screens.All.FirstOrDefault();
    }

    /// <summary>
    /// One tick of the follow watch: when VRChat's window has gone to another screen (or come back,
    /// or gone), the pop-ups go with it.
    /// </summary>
    private void FollowVRChat()
    {
        // A window a hand has put somewhere stays on that screen, wherever VRChat goes.
        var screen = SavedSpot() is { } saved ? saved.On : ScreenToUse();

        if (screen is not null && screen.Bounds != _placedOn)
            Place();
    }

    /// <summary>
    /// The spot a hand left the window at and the screen it is on, while there is one. Null with no
    /// saved spot, and with one that is on no screen there is now (a monitor unplugged or moved): the
    /// window then goes to its chosen corner, and the spot stays saved for when its screen is back.
    /// </summary>
    private (PixelPoint At, Avalonia.Platform.Screen On)? SavedSpot()
    {
        if (_settings.Placed is not { } placed)
            return null;

        var at = new PixelPoint(placed.Left, placed.Top);
        return Screens.ScreenFromPoint(at) is { } screen ? (at, screen) : null;
    }

    /// <summary>Watches for VRChat changing screen, only while the window is up.</summary>
    private void FollowVRChatWhileUp()
    {
        if (IsVisible && OperatingSystem.IsWindows())
            _followWatch.Start();
        else
            _followWatch.Stop();
    }

    /// <summary>
    /// Puts the window where a hand left it, or in its corner of the work area of
    /// <see cref="ScreenToUse"/>'s screen.
    /// </summary>
    /// <remarks>
    /// <para>The work area rather than the whole screen, so it does not sit on the taskbar. Which
    /// corner lands where is <see cref="DesktopNotifySettings.Corner"/>, which is plain numbers and
    /// is tested without a screen.</para>
    /// <para>The saved spot is the window's top left, and nothing here saves it: a stack too tall to
    /// hang below it pushes the window up only as far as it needs, and it is back on the spot when the
    /// stack is shorter.</para>
    /// </remarks>
    private void Place()
    {
        // Nothing to place while it is not up, and the screens cannot be asked for before then; and
        // while a hand is dragging it, it is where the hand has it.
        if (!IsVisible || _drag is not null)
            return;

        var saved = SavedSpot();

        // On a bottom spot the cards keep to the foot of the box, so a taller window does not leave a
        // gap between them and the screen's edge. A window put somewhere by hand hangs them from the
        // top, so they stay put as cards come and go.
        var atBottom = saved is null && NotifyOverlaySettings.DownOf(_settings.Spot) < 0f;
        _cards.VerticalAlignment = atBottom
            ? Avalonia.Layout.VerticalAlignment.Bottom
            : Avalonia.Layout.VerticalAlignment.Top;
        _cards.Margin = new Thickness(0, 0, 0, atBottom && _corner.IsVisible ? ResizeCorner.Side + 4 : 0);

        var screen = saved is { } kept ? kept.On : ScreenToUse();

        if (screen is null)
            return;

        _placedOn = screen.Bounds;

        var area = screen.WorkingArea;
        var scaling = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var width = (int)(Width * scaling);
        var height = (int)(Math.Max(Height, Bounds.Height) * scaling);
        var margin = (int)(DesktopNotifySettings.EdgeMargin * scaling);

        var (x, y) = saved is { At: var at }
            ? KeepOnScreen.Inside(new ScreenBox(at.X, at.Y, width, height), WindowSnap.Box(area))
            : DesktopNotifySettings.Corner(
                _settings.Spot, area.X, area.Y, area.Width, area.Height, width, height, margin);

        Position = new PixelPoint(x, y);
    }

    /// <summary>
    /// Tells Windows this is a window that is never activated and that a click passes through
    /// (see <see cref="TakesClicks"/> for when it does not).
    /// </summary>
    /// <remarks>
    /// Without it, clicking where the notification happens to be would take the front away from
    /// VRChat — which is the one thing an overlay over a game must never do. Windows only, because
    /// this is Windows' own idea; everywhere else the window is still shown without being
    /// activated, which is most of it.
    /// </remarks>
    private void KeepItOutOfTheWay()
    {
        _opened = true;
        ApplyStyle();
    }

    /// <summary>Whether a card with buttons is up.</summary>
    private bool AskUp => _drawn.PopUps.Any(p => p.Ask is not null);

    /// <summary>What the hand, edit mode, the lock and the cards say about the mouse now.</summary>
    private DesktopNotifyClicks Clicks => new(_settings.ClickThrough, _editMode, _settings.Locked, AskUp);

    /// <summary>
    /// Whether a click lands on the window now; otherwise it goes through to the game. In edit mode
    /// or while a card with buttons is up. With the hand slashed, only over the bar; locked in edit
    /// mode, only over the bar and the cards. And for the whole of a drag or a resize. It is never
    /// activated either way.
    /// </summary>
    private bool TakesClicks
        => _drag is not null || _resizing is not null || Clicks.TakesClicks(_overPart);

    /// <summary>Asks Windows for what <see cref="TakesClicks"/> now says, and lets go of any light once the mouse can no longer be heard.</summary>
    private void PassOrTakeClicks()
    {
        if (_opened)
            ApplyStyle();

        if (!TakesClicks)
        {
            _mouse = null;
            Light(null);
            LightBar(null);
        }
    }

    /// <summary>
    /// Starts or stops watching the mouse, which is only needed while only parts of the window take
    /// clicks and something is up that still answers.
    /// </summary>
    private void WatchTheMouseWhileNeeded()
    {
        if (IsVisible && Clicks.NeedsWatch && OperatingSystem.IsWindows())
        {
            // A bar just drawn again has no size until it is laid out, and would read as not under the
            // mouse until a later look, letting a quick second press through to the game.
            UpdateLayout();
            _throughWatch.Start();
            WatchTheMouse();
        }
        else
        {
            _throughWatch.Stop();
            _overPart = false;
        }

        PassOrTakeClicks();
    }

    private void WatchTheMouse()
    {
        if (!GetCursorPos(out var mouse))
            return;

        var over = Clicks.IsPart(
            overBar: _barHost.IsVisible && _barHost.Child is { } bar && Over(bar, mouse),
            overCards: _cards.Content is not null && Over(_cards, mouse));
        if (_overPart == over)
            return;

        _overPart = over;
        PassOrTakeClicks();
    }

    private static bool Over(Control part, MousePoint at)
    {
        if (!part.IsVisible || part.GetVisualRoot() is null)
            return false;

        var topLeft = part.PointToScreen(new Point(0, 0));
        var bottomRight = part.PointToScreen(new Point(part.Bounds.Width, part.Bounds.Height));
        return at.X >= topLeft.X && at.X < bottomRight.X && at.Y >= topLeft.Y && at.Y < bottomRight.Y;
    }

    private void ApplyStyle()
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
            return;

        try
        {
            var style = (long)GetWindowLongPtrW(handle, GwlExStyle);
            var wanted = (style | WsExNoActivate | WsExToolWindow | WsExLayered) & ~WsExTransparent;
            if (!TakesClicks)
                wanted |= WsExTransparent;

            SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)wanted);

            // Windows wants to be told once how solid a newly layered window is before it counts on
            // drawing it. All of it: the see-through ground is still what Avalonia draws.
            // A layered window never told may not draw at all, so if telling it fails the bit comes off
            // again, and the next pass adds it and tells Windows afresh. Nothing else may ask for that
            // pass, and without the bit no click goes through, so one is set up here.
            if ((style & WsExLayered) == 0 && !SetLayeredWindowAttributes(handle, 0, byte.MaxValue, LwaAlpha))
            {
                SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)(wanted & ~WsExLayered));
                _layeredRetry.Start();
            }
        }
        catch (EntryPointNotFoundException)
        {
            // A Windows without the 64-bit entry points. The window is still never activated by
            // being shown; it just is not click-through.
        }
    }

    private IntPtr KeepFocusOnTheGame(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmMouseActivate || !TakesClicks)
            return IntPtr.Zero;

        handled = true;
        return (IntPtr)MaNoActivate;
    }

    /// <summary>The window's width and height from the dragged size, and put back in its corner.</summary>
    private void ApplySize()
    {
        Width = PanelWidth * _wide;

        // In edit mode the box has its size even with nothing in it, so there is something to drag.
        _box.MinHeight = _editMode || _tall > DesktopPanelSize.Least ? OrdinaryHeight * _tall : 0;
        Place();
    }

    /// <summary>The resize corner: there in edit mode, unless the window is locked or the hand is slashed.</summary>
    private void PaintCorner()
    {
        _corner.IsVisible = _editMode && !_settings.Locked && !_settings.ClickThrough;
        ResizeCorner.Ink(_corner, _look.VRChat.Icon);
    }

    private void PaintBar()
    {
        _barHost.Child = PanelFrame.EditBar(_settings.Locked, _settings.ClickThrough);
        _barLitTarget = null;
    }

    private void OnBarMoved(object? sender, PointerEventArgs e)
    {
        if (_barHost.Child is not Visual root)
            return;

        var under = OverlayTargets.At(root, e.GetPosition(_barHost));
        LightBar(Lit.Lights(under, editMode: true) ? under : null);
    }

    private void LightBar(OverlayTarget? target)
    {
        if (target == _barLitTarget || _barHost.Child is not Visual root)
            return;

        _barLitTarget = target;
        _barLit.Show(root, target, DesignTokens.Vr);
    }

    /// <summary>A press on the bar: the lock and the hand change the settings; anywhere else on it moves the window, unless it is locked.</summary>
    private void OnBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_barHost.Child is not Visual root || !e.GetCurrentPoint(_barHost).Properties.IsLeftButtonPressed)
            return;

        switch (OverlayTargets.At(root, e.GetPosition(_barHost)))
        {
            case OverlayTarget.Lock:
                SettingsChanged?.Invoke(_settings with { Locked = !_settings.Locked });
                break;
            case OverlayTarget.ClickThrough:
                SettingsChanged?.Invoke(_settings with { ClickThrough = !_settings.ClickThrough });
                break;
            default:
                if (!_settings.Locked)
                    StartDrag(e, _barHost);

                break;
        }

        e.Handled = true;
    }

    /// <summary>
    /// A press on the box: a card's button answers, unless the hand is slashed. Anywhere else, in
    /// edit mode, moves the window, unless it is locked or the hand is slashed.
    /// </summary>
    private void OnBoxPressed(object? sender, PointerPressedEventArgs e)
    {
        // The left button only: a right or middle click on the card does nothing.
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // At wants a point measured from the root's parent. One measured from the root is the same
        // only because the cards sit at 0,0 in what holds them.
        if (Clicks.ButtonsAnswer
            && _cards.Content is Visual root
            && OverlayTargets.At(root, e.GetPosition(root)) is OverlayTarget.AnswerPopUp answer)
        {
            PopUpAnswered?.Invoke(answer.Id, answer.Yes);
            e.Handled = true;
        }
        else if (_editMode && !_settings.Locked && !_settings.ClickThrough)
        {
            StartDrag(e, _box);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Where the mouse is on the screen. Windows is asked where it can be, because a position measured
    /// from the window is out of date as soon as the window it is measured from has moved.
    /// </summary>
    private PixelPoint PointerOnScreen(PointerEventArgs e)
        => OperatingSystem.IsWindows() && GetCursorPos(out var mouse)
            ? new PixelPoint(mouse.X, mouse.Y)
            : this.PointToScreen(e.GetPosition(this));

    // Moved by following the mouse rather than by Windows' own window drag, as the resize corner is.
    private void StartDrag(PointerPressedEventArgs e, Control held)
    {
        _drag = (PointerOnScreen(e), Position);
        e.Pointer.Capture(held);
    }

    private void DragMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } drag)
            return;

        var now = PointerOnScreen(e);
        Position = new PixelPoint(drag.From.X + now.X - drag.Pointer.X, drag.From.Y + now.Y - drag.Pointer.Y);
        e.Handled = true;
    }

    private void DragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is null)
            return;

        EndDrag();
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// One drag by a hand, and the only thing that saves a spot: every other move of the window is the
    /// code's.
    /// </summary>
    /// <param name="drag">What the hand does to the window; it returns when the hand lets go.</param>
    internal void DragByHand(Action drag)
    {
        _drag = (default, Position);
        drag();
        EndDrag();
    }

    /// <summary>
    /// The hand lets go. The window is put back inside the screen if the drag left any of it outside,
    /// and where it then is becomes its saved spot. A press that moved nothing saves nothing.
    /// </summary>
    private void EndDrag()
    {
        if (_drag is not { } drag)
            return;

        _drag = null;

        if (Position != drag.From)
        {
            this.BackOnScreen();
            SettingsChanged?.Invoke(_settings with { Placed = new DesktopPoint(Position.X, Position.Y) });
        }

        // Cards may have come or gone while it was held.
        Place();
        WatchTheMouseWhileNeeded();
    }

    private void CornerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_corner).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;

        // Two quick clicks put the window back in its chosen corner at its ordinary size.
        if (e.ClickCount >= 2)
        {
            _resizing = null;
            e.Pointer.Capture(null);
            BackToTheCorner();
            return;
        }

        _resizing = (PointerOnScreen(e), _wide, _tall);
        e.Pointer.Capture(_corner);
    }

    /// <summary>Back to the chosen corner and the ordinary size, wherever a hand had left it.</summary>
    internal void BackToTheCorner()
    {
        _wide = _tall = DesktopPanelSize.Least;

        var next = _settings with { Placed = null, Wide = _wide, Tall = _tall };

        if (next != _settings)
            SettingsChanged?.Invoke(next);

        ApplySize();
        WatchTheMouseWhileNeeded();
    }

    private void CornerMoved(object? sender, PointerEventArgs e)
    {
        if (_resizing is not { } start)
            return;

        var now = PointerOnScreen(e);
        var scaling = RenderScaling <= 0 ? 1 : RenderScaling;

        ResizeFrom(start.Wide, start.Tall, (now.X - start.Pointer.X) / scaling, (now.Y - start.Pointer.Y) / scaling);
        e.Handled = true;
    }

    /// <summary>One resize by a hand, as <see cref="DragByHand"/> is one drag: the size it leaves is saved when the hand lets go.</summary>
    /// <param name="resize">What the hand does to the size; it returns when the hand lets go.</param>
    internal void ResizeByHand(Action resize)
    {
        _resizing = (default, _wide, _tall);
        resize();
        EndResize();
    }

    /// <summary>
    /// The size after the corner has been pulled this far from where it was taken hold of. Counted
    /// from the size then, not from the window's height now, which is as tall as the cards in it: so a
    /// click that moves nothing changes nothing.
    /// </summary>
    internal void ResizeFrom(double wide, double tall, double across, double down)
    {
        var wider = across;
        var taller = down;

        // A window held in its corner of the screen grows away from the edges it is held by: toward
        // the middle for a side corner, twice as fast for a window that is centred (it grows to both
        // sides), and up for a bottom corner. One put somewhere by hand is held by its top left.
        if (SavedSpot() is null)
        {
            var spot = _settings.Spot;
            wider = NotifyOverlaySettings.AcrossOf(spot) switch
            {
                < 0f => across,
                > 0f => -across,
                _ => across * 2,
            };
            taller = NotifyOverlaySettings.DownOf(spot) > 0f ? down : -down;
        }

        _wide = DesktopPanelSize.Clamp(wide + (wider / PanelWidth));
        _tall = DesktopPanelSize.Clamp(tall + (taller / OrdinaryHeight));
        ApplySize();
    }

    private void CornerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizing is null)
            return;

        EndResize();
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// The size the window now has, handed on to be saved with the rest of its settings. A resize is
    /// not a move by hand: the saved spot stays as it was.
    /// </summary>
    private void EndResize()
    {
        if (_resizing is null)
            return;

        _resizing = null;

        var next = _settings with { Wide = _wide, Tall = _tall };

        if (next != _settings)
            SettingsChanged?.Invoke(next);

        WatchTheMouseWhileNeeded();
    }

    private void OnCardsMoved(object? sender, PointerEventArgs e)
    {
        if (_cards.Content is not Visual root)
            return;

        _mouse = e.GetPosition(_cards);

        // From the root is right here only because the cards sit at 0,0 in what holds them.
        var under = OverlayTargets.At(root, e.GetPosition(root));
        Light(Lit.Lights(under, editMode: true) ? under : null);
    }

    /// <summary>
    /// After the cards are drawn again: lights what is under the mouse's last spot on the new tree,
    /// after it is laid out, or nothing when the mouse is off the cards.
    /// </summary>
    private void Relight()
    {
        OverlayTarget? under = null;

        if (_mouse is { } at && _cards.Content is Visual root)
        {
            _cards.UpdateLayout();

            if (_cards.TranslatePoint(at, root) is { } inRoot)
                under = OverlayTargets.At(root, inRoot);
        }

        _litTarget = Lit.Lights(under, editMode: true) ? under : null;
        ShowLit();
    }

    /// <summary>Lights the button the mouse is on, or none, and puts the one before it back.</summary>
    private void Light(OverlayTarget? target)
    {
        if (target == _litTarget)
            return;

        _litTarget = target;
        ShowLit();
    }

    private void ShowLit()
    {
        if (_cards.Content is Visual root)
            _lit.Show(root, _litTarget, _look.Tokens);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out MousePoint point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colourKey, byte alpha, uint flags);
}
