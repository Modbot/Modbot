using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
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
/// activated, and on Windows it is marked as a window that cannot be activated and that a click
/// passes straight through — so a moderator who clicks where it happens to be is clicking the game.
/// There is nothing on it to press, except while the update prompt is up (<c>UpdatePrompt</c>):
/// then, and only then, a click lands on its Update and Later buttons. It is still never
/// activated, so VRChat keeps the keyboard, and it is click-through again the moment the prompt is
/// answered (update checking design §10).</para>
/// <para><strong>It sits where it was put.</strong> One of the six corners from settings, on the
/// screen VRChat's window is on while there is one, so it is where the moderator is looking, and
/// otherwise on the screen Modbot's own window is on. It follows VRChat's window from screen to
/// screen while it is up. It is not dragged, and nothing it shows can move it. All it asks of
/// VRChat's window is where it is.</para>
/// <para><strong>It can be made bigger.</strong> In edit mode, while pop-ups are up, a corner at the
/// bottom right takes the mouse (the rest of the window still lets it through) and drags the window
/// up to twice its ordinary size. The text keeps its size; the extra room is room for more
/// pop-ups. A corner of the screen is where the window is anchored, so the drag grows it away from
/// the anchored edges: pull toward the middle of the screen. The window is hidden with no pop-ups,
/// so there is no corner to grab then.</para>
/// <para><strong>Nothing is drawn while nothing is happening.</strong> An empty stack hides the
/// window outright rather than leaving an empty frame in the corner, which is the thing that makes
/// people turn overlays off.</para>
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

    /// <summary>A click goes through to whatever is underneath, which is the game.</summary>
    private const long WsExTransparent = 0x00000020;

    /// <summary>Clicking it never brings it to the front, so VRChat keeps the keyboard.</summary>
    private const long WsExNoActivate = 0x08000000;

    /// <summary>Keeps it out of Alt-Tab; it is not a window anybody switches to.</summary>
    private const long WsExToolWindow = 0x00000080;

    /// <summary>Windows asks a window, before a click activates it, whether it may.</summary>
    private const uint WmMouseActivate = 0x0021;

    /// <summary>The answer to <see cref="WmMouseActivate"/>: take the click, but do not activate.</summary>
    private const int MaNoActivate = 3;

    private readonly ContentControl _cards = new();

    private NotificationScreen _drawn = NotificationScreen.Empty;
    private DesktopNotifySettings _settings = DesktopNotifySettings.Default;
    private OverlayLook _look = OverlayLook.Headset;
    private int _groundOpacity = SharedOverlaySettings.MaximumOpacity;

    // What the mouse is on and lights up, by the same rule the headset's laser lights things by.
    private readonly Lit _lit = new();
    private OverlayTarget? _litTarget;
    private Point? _mouse;
    private bool _styled;

    // Whether a click lands on this window at all: while a card with buttons is up, and over the
    // resize corner, which is the one other thing on it that takes a press.
    private bool _clickable;
    private bool _overCorner;

    // The resize corner at the bottom right, shown in edit mode, and the drag that is under way:
    // where the mouse was on the screen, and the window's size then.
    private readonly Border _corner = ResizeCorner.Create();
    private readonly DispatcherTimer _cornerWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private (PixelPoint Pointer, double Width, double Height)? _resizing;
    private bool _editMode;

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
        _cornerWatch.Tick += (_, _) => WatchTheCorner();
        _followWatch.Tick += (_, _) => FollowVRChat();
        PaintCorner();

        Content = new Grid { Children = { _cards, _corner } };
        _cards.PointerPressed += OnCardsPressed;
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

    /// <summary>The window was dragged to a new size: the settings with it, to be saved.</summary>
    public event Action<DesktopNotifySettings>? SizeDragged;

    /// <summary>
    /// The SteamVR page's Edit mode switch: whether the resize corner shows. It is only ever drawn
    /// while pop-ups are up, because the window is hidden otherwise.
    /// </summary>
    public bool EditMode
    {
        get => _editMode;
        set
        {
            if (_editMode == value)
                return;

            _editMode = value;
            PaintCorner();
            WatchTheCornerWhileNeeded();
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

    /// <summary>The corner, the seconds, and whether it may be up at all.</summary>
    public void Apply(DesktopNotifySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        _wide = DesktopPanelSize.Clamp(settings.Wide);
        _tall = DesktopPanelSize.Clamp(settings.Tall);

        // The cards keep to the edge the window is anchored to, so a taller window does not leave a
        // gap between them and the screen's edge.
        _cards.VerticalAlignment = NotifyOverlaySettings.DownOf(settings.Spot) > 0f
            ? Avalonia.Layout.VerticalAlignment.Top
            : Avalonia.Layout.VerticalAlignment.Bottom;

        if (!settings.On)
        {
            Clear();
            return;
        }

        ApplySize();
    }

    /// <summary>
    /// What is up right now, newest first. An empty stack hides the window; nothing is drawn for
    /// nothing.
    /// </summary>
    public bool Update(NotificationScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        if (!_settings.On)
        {
            Clear();
            return false;
        }

        if (_drawn.LooksTheSameAs(screen) && IsVisible == !screen.IsEmpty)
            return false;

        _drawn = screen;

        if (screen.IsEmpty)
        {
            Clear();
            return true;
        }

        _cards.Content = Cards(screen);
        Relight();
        SetClickable(screen.PopUps.Any(p => p.Ask is not null));

        if (!IsVisible)
            Show();

        ApplySize();
        WatchTheCornerWhileNeeded();
        FollowVRChatWhileUp();
        return true;
    }

    /// <summary>Takes it away: nothing to say, or the switch turned off.</summary>
    public void Clear()
    {
        _drawn = NotificationScreen.Empty;
        _cards.Content = null;
        SetClickable(false);

        // Hiding under the mouse may raise no PointerExited, so the next card would light a stale spot.
        _mouse = null;
        _litTarget = null;

        // A drag the window is hidden in the middle of ends where it got to.
        if (_resizing is not null)
        {
            _resizing = null;
            SaveTheSize();
        }

        _cornerWatch.Stop();
        _followWatch.Stop();
        SetOverCorner(false);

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
        if (ScreenToUse() is { } screen && screen.Bounds != _placedOn)
            Place();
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
    /// Puts the window in its corner of the work area of <see cref="ScreenToUse"/>'s screen.
    /// </summary>
    /// <remarks>
    /// The work area rather than the whole screen, so it does not sit on the taskbar. Which corner
    /// lands where is <see cref="DesktopNotifySettings.Corner"/>, which is plain numbers and is
    /// tested without a screen.
    /// </remarks>
    private void Place()
    {
        // Nothing to place while it is not up, and the screens cannot be asked for before then.
        if (!IsVisible)
            return;

        var screen = ScreenToUse();

        if (screen is null)
            return;

        _placedOn = screen.Bounds;

        var area = screen.WorkingArea;
        var scaling = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var width = (int)(Width * scaling);
        var height = (int)(Math.Max(Height, Bounds.Height) * scaling);
        var margin = (int)(DesktopNotifySettings.EdgeMargin * scaling);

        var (x, y) = DesktopNotifySettings.Corner(
            _settings.Spot, area.X, area.Y, area.Width, area.Height, width, height, margin);

        Position = new PixelPoint(x, y);
    }

    /// <summary>
    /// Tells Windows this is a window that is never activated and that a click passes through
    /// (see <see cref="SetClickable"/> for the one time it does not).
    /// </summary>
    /// <remarks>
    /// Without it, clicking where the notification happens to be would take the front away from
    /// VRChat — which is the one thing an overlay over a game must never do. Windows only, because
    /// this is Windows' own idea; everywhere else the window is still shown without being
    /// activated, which is most of it.
    /// </remarks>
    private void KeepItOutOfTheWay()
    {
        if (_styled)
            return;

        _styled = ApplyStyle();
    }

    /// <summary>
    /// Lets clicks land on the window while a card with buttons is up, and sends them through to the
    /// game again otherwise. It is never activated either way.
    /// </summary>
    private void SetClickable(bool clickable)
    {
        if (_clickable == clickable)
            return;

        _clickable = clickable;

        if (_styled)
            ApplyStyle();
    }

    private bool TakesClicks => _clickable || _overCorner;

    private bool ApplyStyle()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
            return false;

        try
        {
            var style = (long)GetWindowLongPtrW(handle, GwlExStyle);
            var wanted = (style | WsExNoActivate | WsExToolWindow) & ~WsExTransparent;
            if (!TakesClicks)
                wanted |= WsExTransparent;

            SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)wanted);
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            // A Windows without the 64-bit entry points. The window is still never activated by
            // being shown; it just is not click-through.
            return false;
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
        MinHeight = _tall > DesktopPanelSize.Least ? OrdinaryHeight * _tall : 0;
        Place();
    }

    /// <summary>The resize corner: there in edit mode, which is only ever seen while pop-ups are up.</summary>
    private void PaintCorner()
    {
        _corner.IsVisible = _editMode;
        ResizeCorner.Ink(_corner, _look.VRChat.Icon);
    }

    /// <summary>Starts or stops watching the mouse for the corner, which a click-through window cannot hear.</summary>
    private void WatchTheCornerWhileNeeded()
    {
        if (_editMode && IsVisible && OperatingSystem.IsWindows())
        {
            _cornerWatch.Start();
            WatchTheCorner();
            return;
        }

        _cornerWatch.Stop();
        SetOverCorner(false);
    }

    /// <summary>The window takes clicks over the corner, and for the whole of a drag, and lets them through everywhere else.</summary>
    private void WatchTheCorner()
    {
        if (!GetCursorPos(out var mouse))
            return;

        var topLeft = _corner.PointToScreen(new Point(0, 0));
        var bottomRight = _corner.PointToScreen(new Point(_corner.Bounds.Width, _corner.Bounds.Height));
        var over = mouse.X >= topLeft.X && mouse.X < bottomRight.X && mouse.Y >= topLeft.Y && mouse.Y < bottomRight.Y;

        SetOverCorner(over || _resizing is not null);
    }

    private void SetOverCorner(bool over)
    {
        if (_overCorner == over)
            return;

        _overCorner = over;

        if (_styled)
            ApplyStyle();
    }

    private void CornerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_corner).Properties.IsLeftButtonPressed)
            return;

        _resizing = (this.PointToScreen(e.GetPosition(this)), Width, Height);
        e.Pointer.Capture(_corner);
        e.Handled = true;
    }

    private void CornerMoved(object? sender, PointerEventArgs e)
    {
        if (_resizing is not { } start)
            return;

        var now = this.PointToScreen(e.GetPosition(this));
        var scaling = RenderScaling <= 0 ? 1 : RenderScaling;
        var across = (now.X - start.Pointer.X) / scaling;
        var down = (now.Y - start.Pointer.Y) / scaling;

        // The window is held in its corner of the screen, so it grows away from the edges it is
        // held by: toward the middle for a side corner, twice as fast for a window that is centred
        // (it grows to both sides), and up for a bottom corner.
        var spot = _settings.Spot;
        var wider = NotifyOverlaySettings.AcrossOf(spot) switch
        {
            < 0f => across,
            > 0f => -across,
            _ => across * 2,
        };
        var taller = NotifyOverlaySettings.DownOf(spot) > 0f ? down : -down;

        _wide = DesktopPanelSize.TimesOrdinary(start.Width + wider, PanelWidth);
        _tall = DesktopPanelSize.TimesOrdinary(start.Height + taller, OrdinaryHeight);

        ApplySize();
        e.Handled = true;
    }

    private void CornerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizing is null)
            return;

        _resizing = null;
        e.Pointer.Capture(null);
        SaveTheSize();
    }

    /// <summary>The size the window now has, handed on to be saved with the rest of its settings.</summary>
    private void SaveTheSize()
    {
        var next = _settings with { Wide = _wide, Tall = _tall };

        if (next != _settings)
            SizeDragged?.Invoke(next);
    }

    private void OnCardsMoved(object? sender, PointerEventArgs e)
    {
        if (_cards.Content is not Visual root)
            return;

        _mouse = e.GetPosition(_cards);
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

    private void OnCardsPressed(object? sender, PointerPressedEventArgs e)
    {
        // The left button only: a right or middle click on the card does nothing.
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (_cards.Content is not Visual root)
            return;

        if (OverlayTargets.At(root, e.GetPosition(root)) is OverlayTarget.AnswerPopUp answer)
        {
            PopUpAnswered?.Invoke(answer.Id, answer.Yes);
            e.Handled = true;
        }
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
}
