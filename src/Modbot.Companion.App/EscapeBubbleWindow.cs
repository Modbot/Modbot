using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Win32;
using Modbot.Companion.Presentation;
using Modbot.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// Modbot's bubble in VRChat's HUD row, the slot after Y: the eye that opens and closes the
/// overlay, and Dictate's microphone beside it while Dictate is offered, drawn like the bubbles
/// VRChat draws itself (desktop overlay Escape Menu design §3). It is the headset's button panel
/// on a monitor: one panel, with the same lock, hand and drag as the others in edit mode.
/// </summary>
/// <remarks>
/// <para><strong>It is a window of its own, because VRChat's HUD is not ours to draw in.</strong>
/// The window is the bubbles and their faint backing panel, drawn like the one VRChat puts behind
/// its own four bubbles, so it has no empty margin to block a click meant for the game. In edit
/// mode the lock and the hand sit under the panel. For a saved spot near a screen's edge the owner
/// may show the larger window moved inside the screen (<see cref="EscapeBubbleHost.ShownAt"/>); that
/// move is never saved.</para>
/// <para><strong>It never takes the keyboard from VRChat.</strong> It is shown without being
/// activated and, on Windows, marked as a window a click does not activate.</para>
/// <para><strong>It reads nothing and sends nothing.</strong> It is told what to say and whether
/// the overlay is open; it tells its owner when a bubble is clicked and what a hand changed.</para>
/// <para><strong>Where it goes is not decided here.</strong> The owner places it on the plan's
/// point (<see cref="EscapeBubbleMetrics.PanelOrigin"/> in VRChat's window, once that is known), or
/// on the spot a hand left it, fitted inside that screen; this only draws, and follows a hand's
/// drag.</para>
/// </remarks>
internal sealed class EscapeBubbleWindow : Window
{
    /// <summary>VRChat's own label pill: a near-black, practically opaque, with light text. Not ours, so not a token.</summary>
    private static readonly Color PillOff = Color.Parse("#0A040C");

    /// <summary>VRChat's faint backing panel: black at 22%, which darkens what is behind it by that much.</summary>
    private static readonly Color PanelGround = Color.FromArgb((byte)Math.Round(EscapeBubbleMetrics.PanelAlpha * 255), 0, 0, 0);

    private static readonly Color PillText = Color.Parse("#d8d8e4");

    /// <summary>The grey of VRChat's icons: the ring that turns while Dictate is busy.</summary>
    private static readonly Color IconOff = Color.Parse("#b4b2b4");

    /// <summary>
    /// The eye while the overlay is closed and the microphone while it waits for a tap: the pills'
    /// own light grey, because VRChat's icon grey looks faint on these two. Still short of the white of one that is on.
    /// </summary>
    private static readonly Color IconIdle = PillText;

    /// <summary>The eye's and the microphone's squares, as times the height of VRChat's icons: each drawing leaves some of its square empty.</summary>
    private const double EyeSize = 1.4;

    private const double MicSize = 1.2;

    /// <summary>
    /// The dark edge round the eye and the microphone, in the pills' dark: the faint panel alone loses
    /// them over a white world. One pixel wide at scale 1, and grows with the bubble.
    /// </summary>
    /// <param name="times">The size of the icon's square, as <see cref="EyeSize"/> or <see cref="MicSize"/>.</param>
    private static (IBrush Brush, double Width) IconEdge(double times)
        => (new SolidColorBrush(PillOff), 24 / (new EscapeBubbleMetrics(1.0).IconHeight * times));

    /// <summary>Between the two bubbles, at scale 1.</summary>
    private const double BetweenAtOne = 8;

    /// <summary>How far a press moves, in screen pixels, before it is a drag and no longer a click.</summary>
    private const int DragFrom = 4;

    /// <summary>Beside the edit bar, when the bar is wider than the panel.</summary>
    private const double BarRoom = 32;

    private const int GwlExStyle = -20;

    /// <summary>Clicking it never brings it to the front, so VRChat keeps the keyboard.</summary>
    private const long WsExNoActivate = 0x08000000;

    /// <summary>Keeps it out of Alt-Tab; it is not a window anybody switches to.</summary>
    private const long WsExToolWindow = 0x00000080;

    /// <summary>A click goes through to what is behind.</summary>
    private const long WsExTransparent = 0x00000020;

    /// <summary>The window is layered, which <see cref="WsExTransparent"/> needs to reach another program.</summary>
    private const long WsExLayered = 0x00080000;

    private const uint LwaAlpha = 0x00000002;

    private const uint WmMouseActivate = 0x0021;

    private const int MaNoActivate = 3;

    private readonly Border _panel = new() { Background = new SolidColorBrush(PanelGround) };
    private readonly Bubble _eye = new();
    private readonly Bubble _mic = new();

    // The shortcut, small, under the eye's pill: inside the backing panel, so the panel is no taller for it.
    private readonly TextBlock _line = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Border _lineHost = new() { IsHitTestVisible = false };

    private readonly Border _barHost = new()
    {
        IsVisible = false,
        // As wide as the window, so the strips beside the bar drag it too; the bar itself stays centred.
        Background = Brushes.Transparent,
    };

    private readonly Lit _barLit = new();
    private OverlayTarget? _barLitTarget;

    private EscapeBubbleMetrics _metrics = new(1.0);
    private DesktopBubbleSettings _settings = DesktopBubbleSettings.Default;
    private bool _editMode;
    private bool _lit;
    private string _shortcut = string.Empty;

    // What Dictate's bubble shows, or null while Dictate is not offered; and the step its moving picture is at.
    private ButtonScreen? _dictate;
    private int _frame;
    private readonly DispatcherTimer _frames = new() { Interval = TimeSpan.FromMilliseconds(150) };

    // Where the two bubbles meet, from the window's left edge: left of it is the eye.
    private double _micFrom = double.PositiveInfinity;

    // A press on a bubble in edit mode that is not yet a click or a drag; and the drag under way:
    // where the mouse and the window were on the screen when it began.
    private (PixelPoint Pointer, bool Mic)? _pressed;
    private (PixelPoint Pointer, PixelPoint From)? _drag;

    // While only parts of the window take clicks, whether the mouse is over one of them. A window
    // that passes clicks through cannot hear the mouse, so it is watched.
    private bool _overPart;
    private readonly DispatcherTimer _throughWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };

    // Runs only after Windows has refused the layered bit, until a pass gets it on.
    private readonly DispatcherTimer _layeredRetry = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _styled;
    private bool _closed;

    public EscapeBubbleWindow()
    {
        Title = "Modbot";
        Icon = Brand.Icon();
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.Hand);
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);

        _line.Foreground = new SolidColorBrush(PillText);

        // On the pill's own ground: pale words straight on the faint panel are lost over a bright world.
        _lineHost.Child = new Border
        {
            Background = new SolidColorBrush(PillOff),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _line,
        };

        Content = new Canvas
        {
            Children = { _panel, _eye.Icon, _eye.Pill, _lineHost, _mic.Icon, _mic.Pill, _barHost },
        };

        _barHost.PointerPressed += OnBarPressed;
        _barHost.PointerMoved += OnBarMoved;
        _barHost.PointerExited += (_, _) => LightBar(null);
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) =>
        {
            _pressed = null;
            EndDrag();
        };

        _frames.Tick += (_, _) =>
        {
            _frame = (_frame + 1) % 8;
            PaintMic();
        };
        _throughWatch.Tick += (_, _) => WatchTheMouse();
        _layeredRetry.Tick += (_, _) =>
        {
            _layeredRetry.Stop();

            if (IsVisible)
                PassOrTakeClicks();
        };

        // While clicks land on it, the style bit alone is not the only guard: a click is also
        // answered "do not activate" when Windows asks, so it can never take VRChat's focus.
        if (OperatingSystem.IsWindows())
            Win32Properties.AddWndProcHookCallback(this, KeepFocusOnTheGame);

        Opened += (_, _) =>
        {
            _styled = ApplyStyle();
            WatchTheMouseWhileNeeded();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _frames.Stop();
            _throughWatch.Stop();
            _layeredRetry.Stop();
        };

        PaintBar();
        Apply(new EscapeBubbleMetrics(1.0));
        Paint();
    }

    /// <summary>The eye was clicked: the owner opens or closes the overlay.</summary>
    public event Action? Clicked;

    /// <summary>Dictate's bubble was clicked: the owner does what a tap on Dictate does.</summary>
    public event Action? DictateClicked;

    /// <summary>
    /// A hand changed something on the panel (where it is, the lock or the hand): the settings with
    /// it, to be saved and given back through <see cref="Apply(DesktopBubbleSettings, bool)"/>.
    /// </summary>
    public event Action<DesktopBubbleSettings>? SwitchesChanged;

    /// <summary>Whether a hand is moving the panel now, when nothing else may place it.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>
    /// How big VRChat's HUD is, so the bubble is the size of the bubbles beside it. Draws again
    /// at the new size.
    /// </summary>
    public void Apply(EscapeBubbleMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        _metrics = metrics;
        _panel.CornerRadius = new CornerRadius(metrics.PanelRadius);
        _panel.Height = metrics.PanelHeight;

        var iconMiddle = metrics.PillOffsetY + (metrics.IconHeight / 2.0);

        foreach (var (bubble, times) in new[] { (_eye, EyeSize), (_mic, MicSize) })
        {
            bubble.Icon.Width = bubble.Icon.Height = metrics.IconHeight * times;
            bubble.Label.FontSize = metrics.FontSize;
            bubble.Pill.Height = metrics.PillHeight;
            Canvas.SetTop(bubble.Icon, iconMiddle - (bubble.Icon.Height / 2));
            Canvas.SetTop(bubble.Pill, metrics.PillOffsetY + metrics.PillTop);
        }

        var lineTop = metrics.PillOffsetY + metrics.PillTop + metrics.PillHeight;
        _line.FontSize = metrics.LineFontSize;
        _lineHost.Height = Math.Max(0, metrics.PanelHeight - lineTop);
        Canvas.SetTop(_lineHost, lineTop);
        Canvas.SetTop(_barHost, metrics.PanelHeight);

        PaintEye();
        PaintMic();
        Fit();
    }

    /// <summary>The saved lock, hand and spot, and whether edit mode is on. The spot is the owner's to act on.</summary>
    public void Apply(DesktopBubbleSettings settings, bool editMode)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (_settings == settings && _editMode == editMode)
            return;

        _settings = settings;
        _editMode = editMode;
        _barHost.IsVisible = editMode;
        PaintBar();
        Fit();
        WatchTheMouseWhileNeeded();
    }

    /// <summary>
    /// What Dictate's bubble shows, from the same card as the headset's button panel; null takes the
    /// bubble away, which is while Dictate is not offered.
    /// </summary>
    public void SetDictate(ButtonScreen? card)
    {
        if (_dictate == card)
            return;

        _dictate = card;

        if (card is { DictateMoves: true } && !_closed)
            _frames.Start();
        else
            _frames.Stop();

        Paint();
        Fit();
        WatchTheMouseWhileNeeded();
    }

    /// <summary>The shortcut the small line says, as <see cref="EscapeBubbleLayout.Label"/> wrote it. Empty means no line.</summary>
    public void SetLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);

        if (_shortcut == label)
            return;

        _shortcut = label;
        Fit();
    }

    /// <summary>The window's width: the backing panel's, or the edit bar's when that is wider.</summary>
    public int BubbleWidth => (int)Width;

    /// <summary>
    /// Makes the panel, and so the window, as wide as the words need, and puts each icon over the
    /// middle of its pill. The eye stays where it is on the row: whatever grows, grows to the right.
    /// </summary>
    private void Fit()
    {
        _line.Text = _shortcut;
        _lineHost.IsVisible = _shortcut.Length > 0;
        _line.Measure(Size.Infinity);
        _eye.Label.Text = ButtonScreen.Shown.Label;
        _eye.Label.Measure(Size.Infinity);

        var eyeText = Math.Max(
            _eye.Label.DesiredSize.Width,
            _lineHost.IsVisible ? _line.DesiredSize.Width : 0);
        var eyeWidth = _metrics.Width(eyeText);
        var width = (double)_metrics.PanelWidth(eyeText);
        double left = _metrics.PillOffsetX;

        _eye.Place(left, eyeWidth);
        _lineHost.Width = eyeWidth;
        Canvas.SetLeft(_lineHost, left);

        _mic.Icon.IsVisible = _mic.Pill.IsVisible = _dictate is not null;
        _micFrom = double.PositiveInfinity;

        if (_dictate is { } card)
        {
            _mic.Label.Text = card.DictatePercent.Length > 0 ? $"{card.DictateLabel} {card.DictatePercent}" : card.DictateLabel;
            _mic.Label.Measure(Size.Infinity);

            var micWidth = _metrics.Width(_mic.Label.DesiredSize.Width);
            var between = Math.Round(BetweenAtOne * _metrics.Scale);

            _mic.Place(left + eyeWidth + between, micWidth);
            _micFrom = left + eyeWidth + (between / 2);
            width += between + micWidth;
        }

        _panel.Width = width;

        var window = width;
        var height = (double)_metrics.PanelHeight;

        if (_editMode && _barHost.Child is { } bar)
        {
            bar.Measure(Size.Infinity);
            window = Math.Max(width, bar.DesiredSize.Width + BarRoom);
            height += bar.DesiredSize.Height;
        }

        _barHost.Width = window;
        Width = window;
        Height = height;
    }

    /// <summary>Lit while the desktop overlay is open.</summary>
    public void SetLit(bool lit)
    {
        if (_lit == lit)
            return;

        _lit = lit;
        Paint();
    }

    /// <summary>Puts the top-left of the bubble at a screen position, in pixels.</summary>
    public void PlaceAt(PixelPoint point) => Position = point;

    /// <summary>
    /// One whole drag, from taking hold to letting go, for a caller that has no mouse. A mouse's own
    /// drag does not come through here. Both end in <see cref="EndDrag"/>, the only place that saves a
    /// spot: every other move of the window is the code's.
    /// </summary>
    /// <param name="drag">What the hand does to the window; it returns when the hand lets go.</param>
    internal void DragByHand(Action drag)
    {
        _drag = (default, Position);
        drag();
        EndDrag();
    }

    /// <summary>
    /// Whatever the hand holds is let go: a drag ends where it got to and is saved, and a press that
    /// was not yet a click does nothing. Called before the window is closed.
    /// </summary>
    public void LetGo()
    {
        _pressed = null;
        EndDrag();
    }

    private void Paint()
    {
        var palette = DesignTokens.Desktop.Palette;
        var white = new SolidColorBrush(palette.AccentForeground);

        _eye.Pill.Background = new SolidColorBrush(_lit ? palette.Accent : PillOff);
        _eye.Label.Foreground = _lit ? white : new SolidColorBrush(PillText);
        PaintEye();

        var listening = _dictate?.Dictate is DictateState.Listening;
        _mic.Pill.Background = new SolidColorBrush(listening ? palette.Accent : PillOff);
        _mic.Label.Foreground = listening ? white : new SolidColorBrush(PillText);
        PaintMic();
    }

    /// <summary>The eye, struck through while the overlay is open, when a click hides it.</summary>
    private void PaintEye()
    {
        var brush = new SolidColorBrush(_lit ? DesignTokens.Desktop.Palette.AccentForeground : IconIdle);
        _eye.Icon.Child = ButtonView.Eye(_lit, brush, new SolidColorBrush(PillOff), _eye.Icon.Width, IconEdge(EyeSize));
    }

    private void PaintMic()
    {
        if (_dictate is not { } card)
        {
            _mic.Icon.Child = null;
            return;
        }

        var picture = ButtonView.Dictation(
            card.Dictate,
            _frame,
            new SolidColorBrush(card.Dictate is DictateState.Idle ? IconIdle : IconOff),
            new SolidColorBrush(DesignTokens.Desktop.Palette.AccentForeground),
            card.Level,
            IconEdge(MicSize));
        picture.Width = picture.Height = _mic.Icon.Width;
        _mic.Icon.Child = picture;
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

    /// <summary>
    /// A press on the bar: the lock and the hand change the settings. Anywhere else on it moves the
    /// panel, unless it is locked, and two quick presses there put it back in its usual spot.
    /// </summary>
    private void OnBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_barHost.Child is not Visual root || !e.GetCurrentPoint(_barHost).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;

        switch (OverlayTargets.At(root, e.GetPosition(_barHost)))
        {
            case OverlayTarget.Lock:
                SwitchesChanged?.Invoke(_settings with { Locked = !_settings.Locked });
                break;
            case OverlayTarget.ClickThrough:
                SwitchesChanged?.Invoke(_settings with { ClickThrough = !_settings.ClickThrough });
                break;
            default:
                if (_settings.Locked)
                    break;

                if (e.ClickCount >= 2)
                    BackToTheUsualSpot(e);
                else
                    StartDrag(e);

                break;
        }
    }

    private void BackToTheUsualSpot(PointerPressedEventArgs e)
    {
        _drag = null;
        e.Pointer.Capture(null);

        if (_settings.Placed is not null)
            SwitchesChanged?.Invoke(_settings with { Placed = null });

        WatchTheMouseWhileNeeded();
    }

    /// <summary>
    /// A press on a bubble. Outside edit mode, or locked, it answers at once. In edit mode it waits:
    /// a mouse that moves is dragging the panel, and one let go where it was is a click. With the
    /// hand slashed neither bubble answers.
    /// </summary>
    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var at = e.GetPosition(this);
        var movable = _editMode && !_settings.Locked && !_settings.ClickThrough;

        // Beside the panel, which is only there while the edit bar is the wider of the two.
        if (at.X >= _panel.Width)
        {
            if (movable)
                StartDrag(e);

            return;
        }

        if (_settings.ClickThrough)
            return;

        var mic = at.X >= _micFrom;
        e.Handled = true;

        if (movable)
        {
            _pressed = (PointerOnScreen(e), mic);
            e.Pointer.Capture(this);
        }
        else
        {
            Fire(mic);
        }
    }

    private void Fire(bool mic)
    {
        if (mic)
            DictateClicked?.Invoke();
        else
            Clicked?.Invoke();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is { } pressed)
        {
            var moved = PointerOnScreen(e) - pressed.Pointer;
            if (Math.Abs(moved.X) <= DragFrom && Math.Abs(moved.Y) <= DragFrom)
                return;

            _pressed = null;
            _drag = (pressed.Pointer, Position);
        }

        if (_drag is not { } drag)
            return;

        var now = PointerOnScreen(e);
        Position = new PixelPoint(drag.From.X + now.X - drag.Pointer.X, drag.From.Y + now.Y - drag.Pointer.Y);
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressed is { } pressed)
        {
            // Cleared first: letting go of the mouse says the capture is lost.
            _pressed = null;
            e.Pointer.Capture(null);
            Fire(pressed.Mic);
        }
        else if (_drag is not null)
        {
            EndDrag();
            e.Pointer.Capture(null);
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

    // Moved by following the mouse rather than by Windows' own window drag, which would take the front from the game.
    private void StartDrag(PointerPressedEventArgs e)
    {
        _drag = (PointerOnScreen(e), Position);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <summary>
    /// The hand lets go. The panel is put back inside the screen if the drag left any of it outside,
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
            SwitchesChanged?.Invoke(_settings with { Placed = new DesktopPoint(Position.X, Position.Y) });
        }

        WatchTheMouseWhileNeeded();
    }

    /// <summary>
    /// Whether only parts of the window take clicks: with the hand slashed, or locked in edit mode,
    /// when the strips beside the bar have nothing to answer with.
    /// </summary>
    private bool PartsOnly => _settings.ClickThrough || (_editMode && _settings.Locked);

    /// <summary>
    /// Whether a click lands on the window now; otherwise it goes through to the game. With the hand
    /// slashed, only over the edit bar; locked in edit mode, only over the bar and the panel. And for
    /// the whole of a press or a drag. It is never activated either way.
    /// </summary>
    private bool TakesClicks => _drag is not null || _pressed is not null || !PartsOnly || _overPart;

    /// <summary>Asks Windows for what <see cref="TakesClicks"/> now says, and lets go of the bar's light once the mouse can no longer be heard.</summary>
    private void PassOrTakeClicks()
    {
        if (_styled)
            ApplyStyle();

        if (!TakesClicks)
            LightBar(null);
    }

    /// <summary>
    /// Starts or stops watching the mouse, which is only needed while the window is up, only parts of
    /// it take clicks, and the edit bar is there. Outside edit mode, with the hand slashed, there is
    /// no part left to find.
    /// </summary>
    private void WatchTheMouseWhileNeeded()
    {
        if (!_closed && IsVisible && PartsOnly && _editMode && OperatingSystem.IsWindows())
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

        var over = OverBar(mouse) || OverBubbles(mouse);
        if (_overPart == over)
            return;

        _overPart = over;
        PassOrTakeClicks();
    }

    private bool OverBar(MousePoint mouse)
        => _barHost.IsVisible
            && _barHost.Child is { } bar
            && bar.GetVisualRoot() is not null
            && Over(bar, new Rect(bar.Bounds.Size), mouse);

    /// <summary>The whole panel with the plain hand; with the slashed hand neither bubble takes a click.</summary>
    private bool OverBubbles(MousePoint mouse)
        => !_settings.ClickThrough && Over(this, new Rect(0, 0, _panel.Width, _metrics.PanelHeight), mouse);

    private static bool Over(Visual part, Rect inside, MousePoint at)
    {
        var topLeft = part.PointToScreen(inside.TopLeft);
        var bottomRight = part.PointToScreen(inside.BottomRight);
        return at.X >= topLeft.X && at.X < bottomRight.X && at.Y >= topLeft.Y && at.Y < bottomRight.Y;
    }

    /// <summary>
    /// Tells Windows this is a window that is never activated, so VRChat keeps the keyboard, and
    /// whether a click lands on it now. Windows only; elsewhere the window is still shown without
    /// being activated.
    /// </summary>
    /// <remarks>
    /// Windows only lets a click through a window to another program when the window is layered as well
    /// as transparent, so the layered bit goes on with the first pass and stays on.
    /// </remarks>
    private bool ApplyStyle()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
            return false;

        try
        {
            var style = (long)GetWindowLongPtrW(handle, GwlExStyle);
            var wanted = (style | WsExNoActivate | WsExToolWindow | WsExLayered) & ~WsExTransparent;
            if (!TakesClicks)
                wanted |= WsExTransparent;

            SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)wanted);

            // Windows wants to be told once how solid a newly layered window is before it counts on
            // drawing it: all of it, as the see-through ground is still what Avalonia draws. A layered
            // window never told may not draw at all, so if telling it fails the bit comes off again, and
            // the next pass adds it and tells Windows afresh. Nothing else may ask for that pass, and
            // without the bit no click goes through, so one is set up here.
            if ((style & WsExLayered) == 0 && !SetLayeredWindowAttributes(handle, 0, byte.MaxValue, LwaAlpha))
            {
                SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)(wanted & ~WsExLayered));
                _layeredRetry.Start();
            }

            return true;
        }
        catch (EntryPointNotFoundException)
        {
            // A Windows without the 64-bit entry points: still never activated by being shown.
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

    /// <summary>One bubble: an icon, and a pill under it with its words.</summary>
    private sealed class Bubble
    {
        public Bubble()
        {
            Label = new TextBlock
            {
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            // The text keeps the size of VRChat's own labels; a long one makes the pill wider instead.
            Pill = new Border { CornerRadius = new CornerRadius(4), Child = Label };
        }

        public Border Icon { get; } = new() { IsHitTestVisible = false };

        public Border Pill { get; }

        public TextBlock Label { get; }

        public void Place(double left, double width)
        {
            Pill.Width = width;
            Canvas.SetLeft(Pill, left);
            Canvas.SetLeft(Icon, left + ((width - Icon.Width) / 2));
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
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colourKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out MousePoint point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
}
