using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Win32;
using Modbot.Companion.Presentation;
using Modbot.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// The AI Chat conversation on a monitor: what was dictated and what came back, in a window beside
/// the desktop overlay.
/// </summary>
/// <remarks>
/// <para><strong>It is the headset chat panel's log, in a window.</strong> The words are drawn by
/// <see cref="ChatView"/>, the same code the headset panel uses, so the two cannot disagree about
/// what a conversation looks like.</para>
/// <para><strong>It never takes the keyboard from VRChat.</strong> It is shown without being
/// activated and a click on it is answered "do not activate", as the notification window is. The one
/// exception is the text box: a click in it takes the keyboard (the window is activated, the way a
/// window you type into is), and the window gives it back, and is never activated again, once it
/// loses the front.</para>
/// <para><strong>Its own text box and microphone</strong> at the foot, for this chat only: Enter or Send
/// raises <see cref="TextSent"/>, a tap on the microphone raises <see cref="MicTapped"/>, and the host
/// sends both to this window's own conversation.</para>
/// <para><strong>Its own strip,</strong> headed "Chat". Grab it to move the window unless it is locked; the X at the
/// top right ends this chat and takes its window and its headset panel down; the other chats stay.</para>
/// <para><strong>In edit mode,</strong> as on the main window: a bar under the chat with the lock and the
/// hand, which are this window's own (<see cref="ChatSwitches"/>), and the shared resize corner
/// (<see cref="ResizeCorner"/>), there while the window is neither locked nor click-through. The corner makes
/// the window bigger, up to twice its first size; two quick clicks on it put back the first size and spot.
/// The bar takes its room inside the window, so the saved spot and size are the same with it and without.</para>
/// <para><strong>With the hand slashed,</strong> a click goes through to the game everywhere but the bar under
/// the chat, the strip, the X, the foot and the microphone included.</para>
/// </remarks>
internal sealed class DesktopChatWindow : Window
{
    /// <summary>How far one click of the wheel scrolls the log, in layout pixels.</summary>
    private const double WheelStep = 48;

    /// <summary>The gap kept between this window and the one it is placed beside, in screen pixels.</summary>
    private const int EdgeMargin = 12;

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExNoActivate = 0x08000000;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const uint WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private readonly Border _frame = new();
    private readonly Border _strip = new();
    private readonly ContentControl _log = new();
    private readonly Border _foot = new();
    private readonly TextBox _input = Ui.Input("Message");
    private readonly Button _send = Ui.Button("Send", primary: true);
    private readonly ContentControl _mic = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _grip = ResizeCorner.Create();

    // The same heading as the headset chat panel's, in the strip.
    private readonly TextBlock _heading = Ui.Text("Chat", Ui.T.Density.TextBase, Ui.T.TextBrush, FontWeight.SemiBold, wrap: false);
    private readonly Button _closeButton = DesktopOverlayWindow.SwitchButton();

    // The bar under the chat, there in edit mode: the lock and the hand, as under the main window.
    private readonly Border _barHost = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent };
    private readonly Lit _barLit = new();
    private OverlayTarget? _barLitTarget;
    private readonly List<Style> _hoverStyles = [];

    // While the hand is slashed: where the mouse is, looked at often enough that reaching for the bar
    // finds it answering.
    private readonly DispatcherTimer _throughWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };

    // The three dots move a step every frame while an answer is waiting to start.
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(ChatView.FrameMilliseconds) };

    // A listening draft's buttons, above the text box.
    private readonly Border _draftBar = new() { IsVisible = false, Padding = new Thickness(8, 0) };

    private ChatScreen _screen = ChatScreen.Empty;
    private byte _alpha = DesktopOverlaySettings.Default.Alpha;

    // This window's own lock and hand: not the main window's, and not another chat's.
    private ChatSwitches _chat = new();
    private OverlayLook _look = OverlayLook.Headset;
    private bool _editMode;
    private bool _everDrawn;
    private bool _styled;
    private bool _passingClicks;

    // While the person is typing in the text box: the window may then be activated and takes the keyboard.
    private bool _keyboard;
    private int _drawnFrame;

    // Following the newest words: on until the log is scrolled up, on again at its end.
    private bool _follow = true;
    private double _offset;

    private DesktopChatSpot? _spot;
    private PixelPoint? _placedAt;

    // VRChat's window as last found, and whether asking where it is has already failed (logged once).
    private nint _vrchat;
    private bool _followFailing;
    private (PixelPoint Pointer, double Width, double Height)? _resizing;

    public DesktopChatWindow(DesktopChatSpot? spot)
    {
        Title = "Modbot";
        Icon = Brand.Icon();
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;

        // Shown without taking the front from the game.
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;

        // Grey smoothing, as on the main window: the heading sits straight on the see-through strip.
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);

        Width = DesktopChatSpot.ClampWidth(spot?.Width ?? DesktopChatSpot.DefaultWidth);
        Height = DesktopChatSpot.ClampHeight(spot?.Height ?? DesktopChatSpot.DefaultHeight);
        _spot = spot;

        _closeButton.Click += (_, _) => CloseTapped?.Invoke();

        var handle = new Border { Background = Brushes.Transparent };
        handle.PointerPressed += (_, e) =>
        {
            if (!_chat.Locked && e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
                MoveByDrag(e);
        };

        // A press on the heading goes through to the handle under it, so the window still drags there.
        _heading.IsHitTestVisible = false;
        _heading.VerticalAlignment = VerticalAlignment.Center;
        _heading.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(_closeButton, Dock.Right);
        DockPanel.SetDock(_heading, Dock.Left);
        _strip.Child = new Grid
        {
            Children =
            {
                handle,
                new DockPanel { LastChildFill = false, Children = { _closeButton, _heading } },
            },
        };

        _input.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                SendTyped();
                e.Handled = true;
            }
        };
        _input.PointerPressed += (_, _) => TakeKeyboard();
        _send.Click += (_, _) => SendTyped();
        Deactivated += (_, _) => GiveKeyboardBack();

        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(8, 6, 8, 8) };
        _input.Margin = new Thickness(0, 0, 6, 0);
        _send.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(_send, 1);
        Grid.SetColumn(_mic, 2);
        foot.Children.Add(_input);
        foot.Children.Add(_send);
        foot.Children.Add(_mic);
        _foot.Child = foot;

        DockPanel.SetDock(_strip, Dock.Top);
        DockPanel.SetDock(_foot, Dock.Bottom);
        DockPanel.SetDock(_draftBar, Dock.Bottom);
        _draftBar.PointerPressed += OnDraftPressed;
        _frame.Child = new DockPanel { Children = { _strip, _foot, _draftBar, _log } };

        _grip.PointerPressed += GripPressed;
        _grip.PointerMoved += GripMoved;
        _grip.PointerReleased += GripReleased;
        _grip.PointerCaptureLost += (_, _) => _resizing = null;

        DockPanel.SetDock(_barHost, Dock.Bottom);
        _barHost.PointerPressed += OnBarPressed;
        _barHost.PointerMoved += OnBarMoved;
        _barHost.PointerExited += (_, _) => LightBar(null);
        Content = new DockPanel { Children = { _barHost, new Grid { Children = { _frame, _grip } } } };

        _log.PointerWheelChanged += (_, e) =>
        {
            if (_log.Content is not Control tree)
                return;

            _offset = ChatView.SetOffset(tree, _offset - (e.Delta.Y * WheelStep));
            _follow = _offset >= ChatView.MaxOffset(tree) - 1;
            e.Handled = true;
        };

        _throughWatch.Tick += (_, _) => WatchTheMouse();
        _typing.Tick += (_, _) =>
        {
            if (!_screen.Moves || TypingFrame() == _drawnFrame)
                return;

            Draw();
        };

        // Windows asks a window, before a click activates it, whether it may. Never.
        if (OperatingSystem.IsWindows())
            Win32Properties.AddWndProcHookCallback(this, KeepFocusOnTheGame);

        Opened += (_, _) =>
        {
            _styled = ApplyStyle();
            PaintGround();
        };
        PositionChanged += OnMoved;
        Paint();
    }

    /// <summary>Which window it is placed beside when it comes up with no saved spot, and the screen it falls back to when VRChat's cannot be found.</summary>
    public Window? Beside { get; set; }

    /// <summary>
    /// How far, in screen pixels, a window that has no saved spot opens from where the first one would:
    /// left and down, so each pop-up chat sits a step off the last (<see cref="Modbot.Companion.Chat.ChatCascade"/>).
    /// </summary>
    public (int Left, int Down) Shift { get; set; }

    /// <summary>The X, pressed.</summary>
    public event Action? CloseTapped;

    /// <summary>Words typed into the text box and sent, with Enter or Send. Never blank.</summary>
    public event Action<string>? TextSent;

    /// <summary>The microphone button, tapped.</summary>
    public event Action? MicTapped;

    /// <summary>Send, Change and Drop under a listening session's draft.</summary>
    public event Action? DraftSendTapped;

    public event Action? DraftChangeTapped;

    public event Action? DraftDropTapped;

    /// <summary>This window's lock or hand, pressed: its two switches as they should now be.</summary>
    public event Action<ChatSwitches>? SwitchPressed;

    /// <summary>The window was moved or resized, and where it is now.</summary>
    public event Action<DesktopChatSpot>? SpotChanged;

    /// <summary>The resize corner, clicked twice: the window is back at its first size and spot, and has no saved one.</summary>
    public event Action? SpotCleared;

    /// <summary>Whether the window is put away.</summary>
    public bool Hidden => !IsVisible;

    /// <summary>
    /// Whether the bar with the lock and the hand is under the chat, and the resize corner is there. Set from the
    /// Edit mode switch, as for the other panels.
    /// </summary>
    public bool EditMode
    {
        get => _editMode;
        set
        {
            _editMode = value;
            PaintEdit();

            // The bar takes room from the log, or gives it back: drawn again, so the newest words stay in sight.
            if (_everDrawn)
                Draw();
        }
    }

    /// <summary>The opacity, which is the desktop overlay's. Its lock and hand are the main window's own and are not read here.</summary>
    public void Apply(DesktopOverlaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _alpha = settings.Alpha;
        Paint();
    }

    /// <summary>This window's own lock and hand.</summary>
    public void UseSwitches(ChatSwitches switches)
    {
        ArgumentNullException.ThrowIfNull(switches);

        _chat = switches;

        // With the slashed hand nothing on the chat answers: not its title strip, X, log, text box, Send
        // or microphone. The bar under it is outside the frame and always answers.
        _frame.IsHitTestVisible = !switches.ClickThrough;

        PaintBar();
        PaintEdit();
        WatchTheMouseWhileNeeded();
    }

    /// <summary>Draws the window in the colours the desktop overlay is in.</summary>
    public void UseLook(OverlayLook look)
    {
        ArgumentNullException.ThrowIfNull(look);

        if (_look == look)
            return;

        _look = look;
        Paint();
        Draw();
    }

    /// <summary>
    /// Brings the window up, at the end of the conversation, without taking the keyboard. Every time
    /// it comes up from being put away it is placed again, on a screen that exists now.
    /// </summary>
    public void Show(ChatScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        _follow = true;
        ReadDraftFromTheTop(screen);
        _screen = screen;

        if (!IsVisible)
        {
            Place();
            WindowState = WindowState.Normal;
            Show();
            _typing.Start();
            Serilog.Log.Information("Dictate: the chat window opened at {X},{Y}, visible: {Visible}", Position.X, Position.Y, IsVisible);
        }

        Draw();
        WatchTheMouseWhileNeeded();
    }

    /// <summary>Draws the conversation, when it would look different from what is drawn.</summary>
    public void Update(ChatScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        if (_everDrawn && _screen.LooksTheSameAs(screen))
            return;

        ReadDraftFromTheTop(screen);
        _screen = screen;
        Draw();
    }

    /// <summary>A draft in a chat of its own is read from its top; what is asked afterwards is followed again.</summary>
    private void ReadDraftFromTheTop(ChatScreen screen)
    {
        if (screen.Draft is not { } draft)
            return;

        if (screen.Lines.Count == 0)
        {
            // Shown again with the same words, it stays where it was scrolled to.
            _follow = false;
            if (draft.Text != _screen.Draft?.Text)
                _offset = 0;
        }
        else if (_screen.Lines.Count == 0)
        {
            _follow = true;
        }
    }

    private void OnDraftPressed(object? sender, PointerPressedEventArgs e)
    {
        for (var at = e.Source as Visual; at is not null; at = at.GetVisualParent())
        {
            var pressed = (at as Control)?.Tag switch
            {
                OverlayTarget.DraftSend => DraftSendTapped,
                OverlayTarget.DraftChange => DraftChangeTapped,
                OverlayTarget.DraftDrop => DraftDropTapped,
                _ => null,
            };

            if (pressed is null)
                continue;

            pressed();
            e.Handled = true;
            return;
        }
    }

    /// <summary>Puts the window away.</summary>
    public void Dismiss()
    {
        _typing.Stop();
        _throughWatch.Stop();
        PassClicks(false);

        if (IsVisible)
            Hide();
    }

    private int TypingFrame() => _screen.Moves ? (int)(Environment.TickCount64 / ChatView.FrameMilliseconds) % ChatView.Frames : 0;

    private void Draw()
    {
        _drawnFrame = TypingFrame();
        _everDrawn = true;

        var tree = ChatView.Build(_screen, _offset, _drawnFrame, _look);
        _log.Content = tree;

        _foot.IsVisible = _screen.Mic is not null;
        _draftBar.Child = ChatView.DraftBar(_screen, _look);
        _draftBar.IsVisible = _draftBar.Child is not null;

        if (_screen.Mic is { } mic)
        {
            var button = ChatView.MicButton(mic, _drawnFrame, _look);
            button.Height = Ui.T.Density.ControlHeight;
            button.PointerPressed += (_, e) =>
            {
                MicTapped?.Invoke();
                e.Handled = true;
            };
            _mic.Content = button;
        }

        if (!IsVisible)
            return;

        // Laid out now, so the end of the log is known and the newest words can be followed.
        _log.UpdateLayout();
        _offset = ChatView.SetOffset(tree, _follow ? ChatView.MaxOffset(tree) : _offset);
    }

    private bool CanRoundTheCorners => ActualTransparencyLevel == WindowTransparencyLevel.Transparent;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ActualTransparencyLevelProperty)
            PaintGround();
    }

    private void Paint()
    {
        PaintGround();
        PaintHoverStyle();
        PaintClose();
        PaintBar();
        PaintEdit();
        PaintFoot();
    }

    /// <summary>The foot's text box and Send in the colours in use: the same as the strip's buttons.</summary>
    private void PaintFoot()
    {
        var v = _look.VRChat;

        _foot.Background = v.Bar(_alpha);
        _input.Background = v.Button;
        _input.Foreground = v.Text;
        _input.BorderBrush = v.RaisedEdge;
        _send.Background = v.Selected;
        _send.BorderBrush = v.RaisedBrightEdge;

        if (_send.Content is TextBlock caption)
            caption.Foreground = v.SelectedText;
    }

    /// <summary>Sends what was typed, if there is anything, and empties the box.</summary>
    private void SendTyped()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrEmpty(text))
            return;

        _input.Text = string.Empty;
        TextSent?.Invoke(text);
    }

    /// <summary>A click in the text box: the window may be activated now, and is, so the keys come here and not to the game.</summary>
    private void TakeKeyboard()
    {
        if (_keyboard)
            return;

        _keyboard = true;
        ApplyStyle();
        Activate();
        _input.Focus();
    }

    /// <summary>The window lost the front: it goes back to never being activated.</summary>
    private void GiveKeyboardBack()
    {
        if (!_keyboard)
            return;

        _keyboard = false;
        ApplyStyle();
    }

    /// <summary>The ground and the strip: the panel and the title bar, in the colours in use.</summary>
    private void PaintGround()
    {
        var v = _look.VRChat;
        var round = CanRoundTheCorners;
        _frame.Background = v.Panel(_alpha);
        _frame.BorderBrush = v.Edge;
        _frame.BorderThickness = new Thickness(VRChatLook.EdgeWidth);
        _frame.CornerRadius = round ? new CornerRadius(VRChatLook.FrameRadius) : default;

        var inner = round ? VRChatLook.FrameRadius - VRChatLook.EdgeWidth : 0;
        _strip.Background = v.Bar(_alpha);
        _strip.BorderThickness = default;
        _strip.CornerRadius = new CornerRadius(inner, inner, 0, 0);
        _strip.Padding = new Thickness(14, 8);
        _foot.CornerRadius = new CornerRadius(0, 0, inner, inner);
        _heading.Foreground = v.Text;
    }

    /// <summary>The strip's button: the X.</summary>
    private void PaintClose()
    {
        var v = _look.VRChat;

        _closeButton.Classes.Set("vrchat", true);
        _closeButton.Background = v.Button;
        _closeButton.BorderBrush = v.RaisedEdge;
        _closeButton.Width = _closeButton.Height = VRChatLook.RoundButton;
        _closeButton.CornerRadius = new CornerRadius(VRChatLook.RoundButton / 2);
        _closeButton.BorderThickness = new Thickness(VRChatLook.EdgeWidth);
        _closeButton.Padding = new Thickness(9);
        _closeButton.Content = new Viewbox { Child = DesktopOverlayWindow.CloseIcon(v.Icon) };
    }

    /// <summary>The bar under the chat, drawn as this window's lock and hand stand (the headset's bar, in the same look in every palette).</summary>
    private void PaintBar()
    {
        _barHost.Child = PanelFrame.EditBar(_chat.Locked, _chat.ClickThrough);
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

    /// <summary>A press on the bar: on the lock or the hand it presses that; anywhere else on it moves the window, unless it is locked.</summary>
    private void OnBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_barHost.Child is not Visual root || !e.GetCurrentPoint(_barHost).Properties.IsLeftButtonPressed)
            return;

        switch (OverlayTargets.At(root, e.GetPosition(_barHost)))
        {
            case OverlayTarget.Lock:
                SwitchPressed?.Invoke(_chat with { Locked = !_chat.Locked });
                break;
            case OverlayTarget.ClickThrough:
                SwitchPressed?.Invoke(_chat with { ClickThrough = !_chat.ClickThrough });
                break;
            default:
                if (!_chat.Locked)
                    MoveByDrag(e);

                break;
        }

        e.Handled = true;
    }

    /// <summary>
    /// Windows' own window drag, which returns when the button is let go; the window is then put back
    /// inside the screen if the drag left any of it outside.
    /// </summary>
    private void MoveByDrag(PointerPressedEventArgs e)
    {
        BeginMoveDrag(e);
        this.BackOnScreen();
    }

    /// <summary>The buttons light up under the mouse in the palette's own colours rather than in the theme's grey.</summary>
    private void PaintHoverStyle()
    {
        foreach (var old in _hoverStyles)
            Styles.Remove(old);

        _hoverStyles.Clear();

        var v = _look.VRChat;

        foreach (var state in new[] { ":pointerover", ":pressed" })
        {
            var style = new Style(x => x.OfType<Button>().Class("vrchat").Class(state).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Name("PART_ContentPresenter"));
            style.Setters.Add(new Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, v.Hover));
            style.Setters.Add(new Setter(Avalonia.Controls.Presenters.ContentPresenter.BorderBrushProperty, v.RaisedEdge));
            Styles.Add(style);
            _hoverStyles.Add(style);
        }
    }

    /// <summary>The bar and the corner, only in edit mode; the corner only while the window is neither locked nor click-through.</summary>
    private void PaintEdit()
    {
        _barHost.IsVisible = _editMode;
        _grip.IsVisible = _editMode && !_chat.Locked && !_chat.ClickThrough;
        ResizeCorner.Ink(_grip, _look.VRChat.Icon);

        // The corner sits over the end of the foot, so the foot stops short of it and the microphone
        // under it stays pressable. The foot's own right margin is 8.
        _foot.Padding = new Thickness(0, 0, _grip.IsVisible ? ResizeCorner.Side - 8 : 0, 0);
    }

    private void GripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_chat.Locked || !e.GetCurrentPoint(_grip).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;

        // Two quick clicks: the ordinary size, where a window nobody has moved opens.
        if (e.ClickCount >= 2)
        {
            _resizing = null;
            e.Pointer.Capture(null);
            UseTheFirstSpot();
            return;
        }

        _resizing = (this.PointToScreen(e.GetPosition(this)), Width, Height);
        e.Pointer.Capture(_grip);
    }

    private void UseTheFirstSpot()
    {
        Width = DesktopChatSpot.DefaultWidth;
        Height = DesktopChatSpot.DefaultHeight;
        _spot = null;
        Place();
        SpotCleared?.Invoke();
    }

    private void GripMoved(object? sender, PointerEventArgs e)
    {
        if (_resizing is not { } start)
            return;

        var now = this.PointToScreen(e.GetPosition(this));
        var scaling = RenderScaling <= 0 ? 1 : RenderScaling;

        Width = DesktopChatSpot.ClampWidth(start.Width + ((now.X - start.Pointer.X) / scaling));
        Height = DesktopChatSpot.ClampHeight(start.Height + ((now.Y - start.Pointer.Y) / scaling));
        e.Handled = true;
    }

    private void GripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizing is null)
            return;

        _resizing = null;
        e.Pointer.Capture(null);
        Saved();
    }

    private void OnMoved(object? sender, PixelPointEventArgs e)
    {
        if (!IsVisible || e.Point == _placedAt)
            return;

        _placedAt = null;
        Saved();
    }

    /// <summary>Tells whoever keeps the spot where the window is and how big it is.</summary>
    private void Saved()
    {
        _spot = new DesktopChatSpot(Position.X, Position.Y, Width, Height);
        SpotChanged?.Invoke(_spot);
    }

    /// <summary>
    /// Where it was left, if that is on a screen that still exists; otherwise on the screen VRChat's
    /// window is on (see <see cref="ScreenToUse"/>): to the left of the window it is placed beside when
    /// that is on the same screen, and otherwise down the right-hand side. Always inside the screen.
    /// </summary>
    private void Place()
    {
        if (_spot is { } spot && Screens.ScreenFromPoint(new PixelPoint(spot.Left, spot.Top)) is { } kept)
        {
            Put(kept.WorkingArea, spot.Left, spot.Top, (int)(Width * kept.Scaling), (int)(Height * kept.Scaling));
            return;
        }

        var screen = ScreenToUse();

        if (screen is null)
            return;

        var area = screen.WorkingArea;
        var width = (int)(Width * screen.Scaling);
        var height = (int)(Height * screen.Scaling);

        if (Beside is { IsVisible: true } beside && Screens.ScreenFromVisual(beside)?.Bounds == screen.Bounds)
            Put(area, beside.Position.X - width - EdgeMargin + Shift.Left, beside.Position.Y + Shift.Down, width, height);
        else
            Put(area, area.Right - width - EdgeMargin + Shift.Left, area.Y + ((area.Height - height) / 2) + Shift.Down, width, height);
    }

    /// <summary>
    /// The screen the window comes up on when it has no saved place: the one VRChat's window is on
    /// while there is a VRChat window to look at, as the pop-ups do (<see cref="DesktopNotifyWindow"/>),
    /// and otherwise the one Modbot's own window is on, then the main screen.
    /// </summary>
    /// <remarks>
    /// All that is asked of VRChat is where its window is (<see cref="VRChatWindow.Look"/>). Nothing of
    /// it is moved, resized, read or sent keys. A minimised window has no picture and does not count.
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
                Serilog.Log.Warning(ex, "The chat window could not ask where VRChat's window is ({Reason}); it goes on Modbot's screen", ex.Message);

            _followFailing = true;
        }

        return (Beside is not null ? Screens.ScreenFromVisual(Beside) : null)
            ?? Screens.Primary
            ?? Screens.All.FirstOrDefault();
    }

    private void Put(PixelRect area, int left, int top, int width, int height)
    {
        var (x, y) = KeepOnScreen.Inside(new ScreenBox(left, top, width, height), WindowSnap.Box(area));
        var at = new PixelPoint(x, y);

        _placedAt = at;
        Position = at;
    }

    /// <summary>Starts or stops watching the mouse, and lets clicks through again only when it should.</summary>
    private void WatchTheMouseWhileNeeded()
    {
        if (_chat.ClickThrough && IsVisible && OperatingSystem.IsWindows())
        {
            // A bar just drawn again has no size until it is laid out, and would read as not under the
            // mouse until a later look, letting a quick second press through to the game.
            UpdateLayout();
            _throughWatch.Start();
            WatchTheMouse();
            return;
        }

        _throughWatch.Stop();
        PassClicks(false);
    }

    /// <summary>
    /// With the slashed hand a click goes through everywhere, the chat's X and microphone included, to
    /// whatever is underneath. Only over the bar under the chat (while it shows) does the window take it,
    /// so the hand can be pressed again.
    /// </summary>
    private void WatchTheMouse()
    {
        if (!GetCursorPos(out var mouse))
            return;

        PassClicks(!Over(_barHost, mouse));
    }

    private static bool Over(Control control, MousePoint mouse)
    {
        if (!control.IsEffectivelyVisible || control.GetVisualRoot() is null)
            return false;

        var topLeft = control.PointToScreen(new Point(0, 0));
        var bottomRight = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));

        return mouse.X >= topLeft.X && mouse.X < bottomRight.X && mouse.Y >= topLeft.Y && mouse.Y < bottomRight.Y;
    }

    private void PassClicks(bool pass)
    {
        _passingClicks = pass;

        // Once clicks go through, the bar can no longer hear the mouse leave it.
        if (pass)
            LightBar(null);

        if (_styled)
            ApplyStyle();
    }

    /// <summary>Tells Windows this window is never activated, is out of Alt-Tab, and lets clicks through while it should.</summary>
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
            var wanted = (style | WsExToolWindow | WsExLayered) & ~(WsExTransparent | WsExNoActivate);
            if (!_keyboard)
                wanted |= WsExNoActivate;

            if (_passingClicks)
                wanted |= WsExTransparent;

            if (wanted == style)
                return true;

            SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)wanted);

            // Windows wants to be told once how solid a newly layered window is before it counts on
            // drawing it: all of it, as the see-through ground is still what Avalonia draws. A layered
            // window never told may not draw at all, so if telling it fails the bit comes off again, and
            // the next pass adds it and tells Windows afresh.
            if ((style & WsExLayered) == 0 && !SetLayeredWindowAttributes(handle, 0, byte.MaxValue, LwaAlpha))
                SetWindowLongPtrW(handle, GwlExStyle, (IntPtr)(wanted & ~WsExLayered));

            return true;
        }
        catch (EntryPointNotFoundException)
        {
            // A Windows without the 64-bit entry points: the window is still shown without being activated.
            return false;
        }
    }

    private IntPtr KeepFocusOnTheGame(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmMouseActivate || _keyboard)
            return IntPtr.Zero;

        handled = true;
        return (IntPtr)MaNoActivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colourKey, byte alpha, uint flags);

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
