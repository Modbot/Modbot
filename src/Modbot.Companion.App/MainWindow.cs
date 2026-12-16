using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Journal;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.Companion.Talk;
using Modbot.Companion.Voice;
using Modbot.Overlay;
using Modbot.Overlay.OpenVr;

namespace Modbot.Companion.App;

/// <summary>Which page the window is showing.</summary>
internal enum Page
{
    Servers,
    Events,

    /// <summary>Which kinds of event to be told about, and every way of being told.</summary>
    Alerts,

    /// <summary>Every setting of the headset and the desktop overlay.</summary>
    Overlay,
    Log,
    Settings,
    Credits,

    /// <summary>One button that checks each part and says how to fix what fails.</summary>
    Setup,

    /// <summary>Only with the Debug page switch on, or <c>MODBOT_DEBUG_MODE=1</c>.</summary>
    Debug,
}

/// <summary>
/// The client window: what Modbot is reading, where it reports, and every event it has handled.
/// </summary>
/// <remarks>
/// <para><strong>This window is the trust argument made visible.</strong> A volunteer moderator is
/// being asked to run background software on a personal machine that watches what they do in
/// VRChat. Suspicion is the correct response. "Read the source" answers it for people who read C#
/// and for nobody else, so the answer for everybody else is a screen: exactly what left the
/// machine, in plain English, on demand; a pause that stops transmission immediately and shows it;
/// and a program that is never invisible while it runs.</para>
/// <para><strong>What this window can record, and what it cannot.</strong> The Settings page has a
/// Clips card. Switched on — and it is off until somebody switches it on — the client keeps the last
/// two to ten minutes of <strong>VRChat's window and VRChat's sound</strong>, in two files of its
/// own, while VRChat is running, and writes them out when <strong>Save a clip</strong> is pressed,
/// here or on the overlay panel. Whatever is drawn over VRChat while somebody is in it is inside
/// that window and is in the clip; the rest of their screen never is. The sound is VRChat's own,
/// which in an instance means the voices of the people around them, and the switch on the card says
/// so in those words rather than leaving it to be found out. Discord's sound is a second box, off
/// until somebody ticks it. Nothing else the machine is playing is ever recorded, and there is no
/// setting that could ask for it. That is the whole of it: no microphone, no keyboard, nothing read
/// from the clipboard, no list of other programs or of their windows, and nothing read
/// from VRChat's screenshot folder or any other folder on the machine. No clip is ever uploaded —
/// this program has no path to a server that could take one, and did not gain one. Attaching a clip
/// to a case is still what it always was: a moderator, in the web UI, in a browser, choosing a file.
/// A third box on the card, off until ticked, tells the group's own server that a clip was saved in
/// its instance, with the file's fingerprint, so the browser upload can be recognised as this PC's
/// clip.</para>
/// <para><strong>The clipboard is written once, and only when asked.</strong> The sidebar's
/// <strong>Copy crash details</strong> puts one block of text on it — the instance, who was in it
/// and what they wore, and VRChat's own <c>[Behaviour]</c> lines from the last ten minutes — for a
/// report to VRChat the moderator writes themselves. Nothing is read from the clipboard, ever, and
/// the text is sent nowhere (<c>MainWindow.Crash.cs</c>).
/// <c>CompanionSourceGuardTests</c> holds every part of that, and fails the build if a second file
/// learns to capture anything.</para>
/// <para>Built in code rather than markup because a reader auditing this program should be able to
/// see what it displays without also learning a XAML dialect.</para>
/// </remarks>
public sealed partial class MainWindow : Window
{
    // Not readonly: the palette's list of settings draws a page that is not open into a spare one.
    private StackPanel _body = new() { Spacing = 14 };
    private readonly StackPanel _nav = new() { Spacing = 2 };

    // The warnings sit above the page and change on their own, so they have their own panel: the
    // page below them can then be left alone on a tick that changed nothing.
    private readonly StackPanel _warnings = new() { Spacing = 14, IsVisible = false };

    // What the page was last built from. The window is drawn once a second, and everything built
    // again is a new control: a button under the pointer starts its hover from nothing and a list
    // that was open closes, because the control it belonged to no longer exists. So the page is
    // built again only when it would come out different, and refreshed where it stands otherwise.
    private CompanionAppSnapshot? _drawnFrom;
    private Page? _drawnPage;
    private int _drawnPictures;

    // A slider being dragged was not moved to a value changed elsewhere. The next draw runs even on
    // a snapshot that looks the same, or the thumb would stay behind after it is let go.
    private bool _thumbHeldBack;

    // True while the window is being drawn. A draw never starts inside another: one asked for in
    // the middle waits here and runs once the first has finished. Two builds of one page at once
    // each take the kept controls from the other, and the first then finds a control it has just
    // detached already in the second's card and stops half way down the page.
    private bool _drawing;
    private (CompanionAppSnapshot Snapshot, MainWindowActions Actions)? _renderWaiting;
    private bool _pageWaiting;

    // How many draws and refreshes are under way. While any is, the kept controls do not answer
    // back: a value put into a control, or one Avalonia settles on the first time the control is
    // shown, is not somebody changing a setting.
    private int _quietDepth;

    /// <summary>One sidebar row, kept so the sidebar is refreshed rather than built again.</summary>
    private readonly Dictionary<Page, NavRow> _navRows = [];

    // The top of the sidebar is the group this companion reports to, like the web app's; Modbot's
    // own mark moves to the foot. Both are rebuilt from the snapshot, because the group's name and
    // picture arrive with pairing and the picture arrives a moment after that.
    private readonly StackPanel _identity = new() { Spacing = 8, Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 20) };
    private readonly StackPanel _brandFoot = new() { Spacing = 8, Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _healthLine;
    private readonly Ellipse _healthDot;

    // Built once and re-attached on every render rather than rebuilt, because the window redraws
    // on a timer and a paste box that was recreated every second would lose whatever was pasted
    // into it before the button could be pressed.
    private readonly Border _pairingCard;
    private readonly TextBox _pasteBox;
    private readonly TextBlock _pairingMessage;

    // Built once for the same reason: a switch rebuilt every second can lose the click on it.
    private readonly CheckBox _startupBox;

    // The Close to tray box sits in the same card and shows in every copy, so the card never
    // stands empty when the start-with-Windows switch is hidden.
    private readonly CheckBox _closeToTrayBox;

    // The General card's Debug page switch.
    private readonly CheckBox _debugPageBox;

    // The General card's Send health to the server switch.
    private readonly CheckBox _sendHealthBox;
    // The General card's Rejoin VRChat automatically switch.
    private readonly CheckBox _rejoinBox;

    private readonly CheckBox _overlayOnBox;

    /// <summary>How fast the thumbstick pushes and pulls a carried panel, 1 to 10. Kept, like the sliders under it.</summary>
    private readonly SliderRow _pushSpeed = new(
        CompanionSettings.MinPushSpeed, CompanionSettings.MaxPushSpeed, 1, v => $"{(int)v}", buttonStep: 1);

    /// <summary>How lightly a squeeze takes hold of a panel, 1 to 14; the right end is the lightest.</summary>
    private readonly SliderRow _gripSensitivity = new(
        CompanionSettings.MinGripSensitivity, CompanionSettings.MaxGripSensitivity, 1, v => $"{(int)v}", buttonStep: 1);

    private readonly FolderField _logFolder;

    // The panel's size and curve: sliders, built once so a drag is not cut short by the
    // timer. They follow a change made elsewhere, except while being dragged.
    private readonly SliderRow _widthSlider;
    private readonly SliderRow _curveSlider;
    // The Voice card, built once too: a slider being dragged and a list being opened both die
    // under a rebuild.
    private readonly CheckBox _voiceOn;
    private readonly SliderRow _voiceVolume = new(0, VoiceSettings.MaxVolume, 1, v => $"{(int)v}", buttonStep: 5);
    private readonly ComboBox _voiceDevice;
    private readonly ComboBox _voiceName;
    private readonly TextBlock _voiceLine;
    private readonly Button _voiceTest = Ui.Button("Test");
    private readonly List<string?> _voiceDeviceIds = [];
    private readonly List<string> _voiceNames = [];

    /// <summary>Set by the host once it has an HTTP client; null until then and pictures simply wait.</summary>
    internal GroupPictures? Pictures { get; set; }

    /// <summary>
    /// The picture addresses the window over VRChat is showing, asked for when the picture store is told
    /// what it may let go of. Null until the host sets it, and then nothing is kept for that window.
    /// </summary>
    internal Func<IReadOnlyCollection<string>>? OverlayPictures { get; set; }

    private Page _page = Page.Servers;
    private CompanionAppSnapshot _snapshot = CompanionAppSnapshot.Empty;
    private MainWindowActions _actions = MainWindowActions.None;

    public MainWindow()
    {
        Title = "Modbot";
        Icon = Brand.Icon();
        Width = 900;
        Height = 660;
        MinWidth = 720;
        MinHeight = 480;
        Background = Ui.T.BackgroundBrush;

        _healthDot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        _healthLine = Ui.Faint("");

        _pasteBox = Ui.Input("Paste the pairing token here");
        _pasteBox.FontFamily = Ui.Mono;
        _pairingMessage = Ui.Dim("");
        _pairingMessage.IsVisible = false;
        _pairingCard = PairingCard();

        _startupBox = new CheckBox { Content = Ui.Text("Start Modbot Companion when my computer starts", Ui.T.Density.TextSmall, Ui.T.TextBrush) };
        _startupBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetStartWithWindows(_startupBox.IsChecked == true);
        };

        _closeToTrayBox = new CheckBox { Content = Ui.Text("Close to tray", Ui.T.Density.TextSmall, Ui.T.TextBrush) };
        _closeToTrayBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetCloseToTray(_closeToTrayBox.IsChecked == true);
        };

        _rejoinBox = new CheckBox { Content = Ui.Text("Rejoin VRChat automatically", Ui.T.Density.TextSmall, Ui.T.TextBrush) };
        _rejoinBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetRejoinAutomatically(_rejoinBox.IsChecked == true);
        };

        _debugPageBox = new CheckBox { Content = Ui.Text("Debug page", Ui.T.Density.TextSmall, Ui.T.TextBrush) };
        _debugPageBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetDebugPage(_debugPageBox.IsChecked == true);
        };

        _sendHealthBox = new CheckBox { Content = Ui.Text("Send health to the server", Ui.T.Density.TextSmall, Ui.T.TextBrush) };
        _sendHealthBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetSendHealth(_sendHealthBox.IsChecked == true);
        };

        _overlayOnBox = Ui.CardSwitch(new CheckBox(), "Headset overlay");
        _overlayOnBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetOverlayOn(_overlayOnBox.IsChecked == true);
        };

        _pushSpeed.Slider.ValueChanged += (_, e) =>
        {
            if (!Quiet)
                _actions.SetOverlayPushSpeed((int)e.NewValue);
        };

        _gripSensitivity.Slider.ValueChanged += (_, e) =>
        {
            if (!Quiet)
                _actions.SetOverlayGripSensitivity((int)e.NewValue);
        };

        // Blank means the well-known places.
        _logFolder = new FolderField(
            () => Quiet,
            typed => _actions.SetLogFolder(string.IsNullOrWhiteSpace(typed) ? null : typed.Trim()),
            () => _actions.SetLogFolder(null));

        _widthSlider = PlacementSlider(OverlayPlacement.MinWidth, OverlayPlacement.MaxWidth, 0.05, v => $"{v:0.00} m", (p, v) => p with { Width = (float)v });
        _curveSlider = PlacementSlider(0, 1, 0.05, v => $"{v:0%}", (p, v) => p with { Curve = (float)v });
        _voiceOn = Ui.CardSwitch(new CheckBox(), "Voice");
        _voiceOn.IsCheckedChanged += (_, _) => VoiceChanged();
        _voiceVolume.Slider.ValueChanged += (_, _) => VoiceChanged();
        _voiceDevice = VoiceDropDown();
        _voiceName = VoiceDropDown();
        _voiceLine = Ui.Faint("");
        _voiceTest.Click += (_, _) => _actions.TestVoice();

        // The warnings and the page are two panels rather than one list, so a warning appearing or
        // going does not disturb the page under it.
        // The spacing is on the content, not on the ScrollViewer. A ScrollViewer's padding is
        // outside the area it scrolls, so the bottom of a long page could not be reached.
        var main = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 14,
                Margin = new Thickness(20),
                Children = { _warnings, _body },
            },
        };
        Grid.SetColumn(main, 1);

        SetUpKeyboard();
        SetUpEvents();
        SetUpNotifications();
        SetUpNotificationFilters();
        SetUpClips();
        SetUpListening();
        SetUpTestEvents();
        SetUpVersion();

        // The palette and the shortcut sheet open over the page, inside this window, so the
        // window's own keys still reach them and nothing else appears in the taskbar.
        Content = new Panel
        {
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("216,*"),
                    Children = { Sidebar(), main },
                },
                _panelLayer,
            },
        };
    }

    /// <summary>A list on the Voice card. Every change goes through <see cref="VoiceChanged"/>.</summary>
    private ComboBox VoiceDropDown()
    {
        var list = new ComboBox
        {
            Height = Ui.T.Density.ControlHeight,
            MinWidth = 260,
            FontSize = Ui.T.Density.TextSmall,
            FontFamily = Ui.Sans,
            Background = Ui.T.BackgroundBrush,
            Foreground = Ui.T.TextBrush,
            BorderBrush = Ui.T.Border2Brush,
            BorderThickness = new Thickness(Ui.T.Density.Hairline),
            CornerRadius = new CornerRadius(Ui.T.Density.Radius),
        };
        list.SelectionChanged += (_, _) => VoiceChanged();
        return list;
    }

    /// <summary>What the Voice card's controls say right now, handed to the application as one settings record.</summary>
    private void VoiceChanged()
    {
        if (Quiet)
            return;

        var index = _voiceDevice.SelectedIndex;
        var device = index >= 0 && index < _voiceDeviceIds.Count ? _voiceDeviceIds[index] : null;

        var chosen = _voiceName.SelectedIndex;
        var name = chosen >= 0 && chosen < _voiceNames.Count ? _voiceNames[chosen] : VoiceModel.DefaultName;

        // Which kinds the voice says is the Tell me about card's Voice column now; the three
        // fields it still keeps are carried through untouched so this card cannot undo them.
        _actions.SetVoice(_snapshot.VoiceOrNone.Settings with
        {
            On = _voiceOn.IsChecked == true,
            Volume = (int)_voiceVolume.Slider.Value,
            OutputDeviceId = device,
            VoiceName = name,
        });
    }

    /// <summary>
    /// Closing the window hides it, or quits when Close to tray is off. Avalonia cannot show a
    /// window again once it has really closed, and the tray's "Open Modbot" must bring this one
    /// back, so the close button hides it and only the application shutting down closes it for
    /// good.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        // Not on the application's own shutdown: the client has stopped by then, and its quit has
        // already saved.
        if (e.CloseReason is not WindowCloseReason.ApplicationShutdown)
            LeaveFolderButtons();

        if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            return;

        e.Cancel = true;

        if (!CloseChoices.XHidesToTray(_snapshot.CloseToTray))
        {
            // The same quit as the tray's, run after this close has finished so the shutdown does
            // not close a window that is already closing.
            Dispatcher.UIThread.Post(_actions.Quit);
            return;
        }

        CancelTalkCapture();
        CancelDictateShortcutCapture();
        Hide();

        // The client is still running and still reporting, which is the point of the tray icon and
        // is not obvious from a window that has just vanished. Said the first few times only.
        _actions.ClosedToTray();
    }

    /// <summary>
    /// Draws the window from a snapshot. Called on a timer, once a second.
    /// </summary>
    /// <remarks>
    /// A snapshot saying exactly what the last one said is drawn by doing nothing at all, because
    /// building the page again would only take the hover out from under the pointer and close
    /// whatever was open. The counts, the states and the log line all reach the screen through the
    /// snapshot, so a tick that changes any of them is not one of these.
    /// </remarks>
    public void Render(CompanionAppSnapshot snapshot, MainWindowActions actions)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(actions);

        // Asked for in the middle of a draw — by a setting written while the page was being built,
        // say. The snapshot the draw under way is reading from is left alone, and this one is drawn
        // when that has finished.
        if (_drawing)
        {
            _renderWaiting = (snapshot, actions);
            return;
        }

        Draw(() =>
        {
            _snapshot = snapshot;
            _actions = actions;

            if (!_thumbHeldBack
                && _drawnPage == _page
                && _drawnPictures == PicturesArrived
                && _drawnFrom is { } drawn
                && drawn.LooksTheSameAs(snapshot))
            {
                return;
            }

            // Set again by the refresh below if the drag is still going.
            _thumbHeldBack = false;

            RenderIdentity();
            RenderHealth();
            RenderVersion();
            RenderNav();
            DrawPage();
        });
    }

    /// <summary>
    /// Runs one draw of the window with the kept controls quiet, then whatever was asked for while
    /// it ran.
    /// </summary>
    /// <remarks>
    /// Quiet because building a page moves controls in and out of the window, and a control can
    /// change its own value on the way: the first time a slider is shown, Avalonia pulls its value
    /// up to its minimum. Heard as a person moving it, that wrote the minimum into the settings
    /// file and drew the page again from inside the build.
    /// </remarks>
    private void Draw(Action draw)
    {
        _drawing = true;
        _quietDepth++;
        try
        {
            draw();
        }
        catch
        {
            // What waited was asked for by a draw that did not finish; the next tick asks again.
            _renderWaiting = null;
            _pageWaiting = false;
            throw;
        }
        finally
        {
            _quietDepth--;
            _drawing = false;
        }

        if (_renderWaiting is { } waiting)
        {
            _renderWaiting = null;
            Render(waiting.Snapshot, waiting.Actions);
        }

        if (_pageWaiting)
        {
            _pageWaiting = false;
            RenderPage();
        }
    }

    /// <summary>Whether a draw or a refresh is putting values into the kept controls right now.</summary>
    private bool Quiet => _quietDepth > 0;

    /// <summary>Puts values into kept controls without any of them answering back as a change.</summary>
    private void Quietly(Action fill)
    {
        _quietDepth++;
        try
        {
            fill();
        }
        finally
        {
            _quietDepth--;
        }
    }

    /// <summary>How many group pictures have landed, so a page drawn before one arrived is drawn again.</summary>
    private int PicturesArrived => Pictures?.Arrived ?? 0;

    private Control Sidebar()
    {
        var health = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 14, 0, 0),
            Children = { _healthDot, _healthLine },
        };

        var panel = new DockPanel();
        panel.Children.Add(Dock(_identity, Avalonia.Controls.Dock.Top));
        panel.Children.Add(Dock(FeedbackButton(), Avalonia.Controls.Dock.Top));
        panel.Children.Add(Dock(SearchButton(), Avalonia.Controls.Dock.Top));
        panel.Children.Add(Dock(_nav, Avalonia.Controls.Dock.Top));
        panel.Children.Add(Dock(health, Avalonia.Controls.Dock.Bottom));
        panel.Children.Add(Dock(VersionFoot(), Avalonia.Controls.Dock.Bottom));
        panel.Children.Add(Dock(_brandFoot, Avalonia.Controls.Dock.Bottom));
        panel.Children.Add(new Panel());

        // A window too short for every row scrolls the sidebar rather than cutting off its foot.
        // With room to spare the panel is given the whole height and the foot sits at the bottom.
        // The spacing is on the panel, not around the ScrollViewer, as on the page.
        panel.Margin = new Thickness(12, 16);

        return new Border
        {
            Background = Ui.T.SurfaceBrush,
            BorderBrush = Ui.T.BorderBrush,
            BorderThickness = new Thickness(0, 0, Ui.T.Density.Hairline, 0),
            Child = new ScrollViewer { Content = panel },
        };
    }

    /// <summary>The way into the command palette for a hand on the mouse, with its key beside it.</summary>
    private Control SearchButton()
    {
        var caption = Ui.Dim("Search");
        caption.VerticalAlignment = VerticalAlignment.Center;

        var row = new DockPanel { LastChildFill = false };
        row.Children.Add(Dock(caption, Avalonia.Controls.Dock.Left));
        row.Children.Add(Dock(Ui.Kbd("mod+k"), Avalonia.Controls.Dock.Right));

        var button = new Button
        {
            Content = row,
            Height = Ui.T.Density.ControlHeight,
            Padding = new Thickness(8, 0),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Ui.T.BackgroundBrush,
            BorderBrush = Ui.T.BorderBrush,
            BorderThickness = new Thickness(Ui.T.Density.Hairline),
            CornerRadius = new CornerRadius(Ui.T.Density.Radius),
        };

        button.Click += (_, _) => OpenPalette();
        return button;
    }

    /// <summary>
    /// The group at the top and Modbot at the foot, the way the web app's sidebar is laid out.
    /// With nothing paired there is no group to name, so Modbot takes the top and the foot is empty.
    /// </summary>
    private void RenderIdentity()
    {
        _identity.Children.Clear();
        _brandFoot.Children.Clear();

        var server = _snapshot.Servers.FirstOrDefault();
        if (server is null)
        {
            _identity.Children.Add(Brand.Mark(22));
            _identity.Children.Add(Names(Brand.Wordmark(Ui.Text("Modbot", Ui.T.Density.TextBase + 1, Ui.T.TextBrush, FontWeight.Normal, wrap: false)), "companion"));
            return;
        }

        var picture = Pictures?.For(server.GroupIconUrl);
        _identity.Children.Add(picture is null ? Brand.Mark(22) : Ui.Picture(picture, 28));
        _identity.Children.Add(Names(
            Ui.Text(server.GroupName, Ui.T.Density.TextBase + 1, Ui.T.TextBrush, FontWeight.Medium, wrap: false),
            _snapshot.Servers.Count > 1 ? $"and {_snapshot.Servers.Count - 1} more" : "companion"));

        _brandFoot.Children.Add(Brand.Mark(16));
        _brandFoot.Children.Add(Brand.Wordmark(Ui.Text("Modbot", Ui.T.Density.TextSmall, Ui.T.TextDimBrush, FontWeight.Normal, wrap: false)));
    }

    private static Control Names(TextBlock name, string under)
    {
        name.MaxWidth = 150;
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { name, Ui.Faint(under) },
        };
    }

    private void RenderHealth()
    {
        var (colour, line) = _snapshot.LogStatus switch
        {
            // Quiet reads the same as healthy on purpose: VRChat is running, the log is being read,
            // and nobody has joined or left. That is most evenings, and it is not a state to report.
            LogHealthStatus.Healthy or LogHealthStatus.Quiet => (Ui.T.Palette.Ok, "reading VRChat's log"),
            LogHealthStatus.NotUnderstood => (Ui.T.Palette.Danger, "log not understood"),
            _ => (Ui.T.Palette.TextFaint, "VRChat not running"),
        };

        _healthDot.Fill = DesignTokens.Brush(colour);
        _healthLine.Text = line;
    }

    private void RenderNav()
    {
        // The Debug page can stop being there while it is the open one.
        if (_page is Page.Debug && !_snapshot.DebugPage)
            _page = Page.Servers;

        NavItem(Page.Servers, "Servers", _snapshot.Servers.Count == 0 ? null : $"{_snapshot.Servers.Count}");
        NavItem(Page.Events, "Audit Log", _snapshot.Events.Count == 0 ? null : $"{_snapshot.Events.Count}");

        NavItem(Page.Alerts, "Alerts", null);
        NavItem(Page.Overlay, "Overlay", null);
        NavItem(Page.Settings, "Settings", null);
        NavItem(Page.Setup, SetupCheck.Title, null);

        NavItem(Page.Log, "VRChat log", null);

        // Always built, in its place, and shown or hidden: a row first added when the switch is
        // turned on would be added to the end rather than to its place.
        NavItem(Page.Debug, "Debug", null);
        _navRows[Page.Debug].Button.IsVisible = _snapshot.DebugPage;

        RegisterWindowKeys();
    }

    /// <summary>
    /// One sidebar row, drawn the way the web app's are after its Linear-style pass: labels dimmed
    /// so the page takes precedence, and the open page lit in the accent's tint rather than
    /// a heavier surface.
    /// </summary>
    /// <remarks>
    /// Built the first time its page is named and only refreshed after that. The sidebar is drawn
    /// on every tick, and a row built again is a new button: the one under the pointer would start
    /// its hover from nothing every second.
    /// </remarks>
    private void NavItem(Page page, string caption, string? badge)
    {
        if (!_navRows.TryGetValue(page, out var row))
        {
            row = BuildNavItem(page, caption);
            _navRows[page] = row;
            _nav.Children.Add(row.Button);
        }

        var selected = _page == page;
        row.Label.Foreground = selected ? Ui.T.TextBrush : Ui.T.TextDimBrush;
        row.Button.Background = selected ? Ui.T.AccentDimBrush : Brushes.Transparent;
        row.Badge.Text = badge ?? "";
        row.Badge.IsVisible = badge is not null;
    }

    private NavRow BuildNavItem(Page page, string caption)
    {
        var label = Ui.Text(caption, Ui.T.Density.TextSmall, Ui.T.TextDimBrush, FontWeight.Medium, wrap: false);
        label.VerticalAlignment = VerticalAlignment.Center;

        var badge = Ui.Faint("");
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.IsVisible = false;

        var row = new DockPanel { LastChildFill = false };
        row.Children.Add(Dock(label, Avalonia.Controls.Dock.Left));
        row.Children.Add(Dock(badge, Avalonia.Controls.Dock.Right));

        var button = new Button
        {
            Content = row,
            Height = Ui.T.Density.ControlHeight,
            Padding = new Thickness(8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(Ui.T.Density.Radius),
        };

        button.Click += (_, _) => GoTo(page);

        return new NavRow(button, label, badge);
    }

    /// <summary>The three parts of a sidebar row that a refresh touches.</summary>
    private sealed record NavRow(Button Button, TextBlock Label, TextBlock Badge);

    /// <summary>Shows a page: from the sidebar, the palette, or <c>g</c> then its letter.</summary>
    private void GoTo(Page page)
    {
        if (page is Page.Debug && !_snapshot.DebugPage)
            return;

        CancelTalkCapture();
        CancelDictateShortcutCapture();

        if (page != _page)
            LeaveFolderButtons();

        _page = page;
        RenderPage();
    }

    /// <summary>
    /// Saves a folder typed and then left by way of its field's own buttons, before the page goes
    /// or the window does (<see cref="FolderField.LeaveFromButton"/>).
    /// </summary>
    internal void LeaveFolderButtons()
    {
        _logFolder.LeaveFromButton();
        _clipsFolder.LeaveFromButton();
    }

    /// <summary>
    /// Draws the page for a new snapshot: built again when it would come out different, and
    /// refreshed where it stands when it would not.
    /// </summary>
    private void DrawPage()
    {
        if (!PageAlreadyDrawn())
        {
            BuildPage();
            return;
        }

        RefreshPage();
        RenderSectionNav();
        _drawnFrom = _snapshot;
    }

    /// <summary>
    /// Whether the open page is already showing exactly what this snapshot would draw.
    /// </summary>
    /// <remarks>
    /// <para>Each page names the parts of the snapshot it can ignore: the ones it never shows, and
    /// the ones it puts into controls it keeps rather than building again. Those are taken from
    /// the snapshot the page was drawn from so they cannot ask for a page nobody would see a
    /// difference in. Everything else is compared.</para>
    /// <para>The naming runs that way round on purpose. A part added to the snapshot later is
    /// named by nobody, so it is compared, so the page is built again — which is what every page
    /// did before this existed. Getting it wrong costs a rebuild; it cannot leave a page saying
    /// something that is no longer true.</para>
    /// </remarks>
    private bool PageAlreadyDrawn()
    {
        if (_drawnPage != _page || _drawnPictures != PicturesArrived || _drawnFrom is not { } drawn)
            return false;

        var ignored = _page switch
        {
            Page.Events => Parts.Log | Parts.Overlays | Parts.Settings | Parts.Shared,
            Page.Alerts => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Servers | Parts.Shared,
            Page.Overlay => Parts.Log | Parts.Events | Parts.Settings | Parts.Servers | Parts.Shared | Parts.PanelStatus
                | Parts.DesktopOverlay,
            Page.Log => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Servers | Parts.Shared,
            Page.Settings => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Servers | Parts.Shared,
            Page.Credits => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Servers | Parts.Shared,
            Page.Setup => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Servers | Parts.Shared,
            Page.Debug => Parts.Log | Parts.Events | Parts.Settings | Parts.Servers | Parts.Shared,
            _ => Parts.Log | Parts.Events | Parts.Overlays | Parts.Settings | Parts.Shared,
        };

        return drawn.LooksTheSameAs(Ignoring(_snapshot, drawn, ignored));
    }

    /// <summary>The parts of a snapshot a page can ignore.</summary>
    [Flags]
    private enum Parts
    {
        None = 0,

        /// <summary>The log counters and the sentence made out of them. The Log page puts them into its kept controls.</summary>
        Log = 1,

        /// <summary>The events. The Events page shows them; every other page shows only how many, in the sidebar.</summary>
        Events = 2,

        /// <summary>The three panels. The Overlay page shows the headset panel's status.</summary>
        Overlays = 4,

        /// <summary>
        /// Everything the Settings and Alerts pages keep controls for, and put into them on every
        /// tick, and the log folder, which the Log page does the same with.
        /// </summary>
        Settings = 8,

        /// <summary>The paired servers and the last pairing attempt. The Servers page shows them.</summary>
        Servers = 16,

        /// <summary>
        /// What the headset and the desktop share, wherever the snapshot carries it. The Overlay
        /// page puts the Shared card's values into its kept controls; the Alerts page puts the
        /// pop-ups' time and spot into the Pop-ups card's. No other page shows any of it.
        /// </summary>
        Shared = 32,

        /// <summary>
        /// The headset panels' status and what the headset sliders are at. The Overlay page puts
        /// them in where they stand (<see cref="RefreshOverlayPage"/>).
        /// </summary>
        PanelStatus = 64,

        /// <summary>The desktop overlay. The Overlay page refreshes its kept controls with it.</summary>
        DesktopOverlay = 128,
    }

    /// <summary>
    /// <paramref name="next"/> with the named parts taken from the snapshot the page was drawn
    /// from, so a page that does not show them is not built again on their account.
    /// </summary>
    private static CompanionAppSnapshot Ignoring(CompanionAppSnapshot next, CompanionAppSnapshot drawn, Parts parts)
    {
        if (parts.HasFlag(Parts.Log))
        {
            next = next with
            {
                LogStatus = drawn.LogStatus,
                LogDetail = drawn.LogDetail,
                LinesRead = drawn.LinesRead,
                BehaviourLines = drawn.BehaviourLines,
                RecognisedEvents = drawn.RecognisedEvents,
            };
        }

        if (parts.HasFlag(Parts.Events))
            next = next with { Events = drawn.Events };

        if (parts.HasFlag(Parts.Overlays))
        {
            next = next with
            {
                Overlay = drawn.Overlay,
                NotifyOverlay = drawn.NotifyOverlay,
                DesktopOverlay = drawn.DesktopOverlay,
            };
        }

        if (parts.HasFlag(Parts.Settings))
        {
            next = next with
            {
                Startup = drawn.Startup,
                Voice = drawn.Voice,
                Notifications = drawn.Notifications,
                NotificationFilters = drawn.NotificationFilters,
                LogFolder = drawn.LogFolder,
                LogFolderConfigured = drawn.LogFolderConfigured,
                DesktopNotifyOverlay = drawn.DesktopNotifyOverlay,
                Clips = drawn.Clips,
                Listening = drawn.Listening,
                SoundProblem = drawn.SoundProblem,
                DebugPage = drawn.DebugPage,
            };
        }

        if (parts.HasFlag(Parts.Servers))
        {
            next = next with
            {
                Servers = drawn.Servers,
                LastPairing = drawn.LastPairing,
                PairingPage = drawn.PairingPage,
            };
        }

        if (parts.HasFlag(Parts.DesktopOverlay))
            next = next with { DesktopOverlay = drawn.DesktopOverlay };

        // After the overlays, which may already have been taken from the drawn page whole.
        if (parts.HasFlag(Parts.Shared))
        {
            next = next with
            {
                SharedOverlay = drawn.SharedOverlay,
                OverlayEditMode = drawn.OverlayEditMode,
                VRChatColours = drawn.VRChatColours,
                OverlayButtonOn = drawn.OverlayButtonOn,
                Overlay = WithDrawnOpacity(next.Overlay, drawn.Overlay),
                NotifyOverlay = WithDrawnShared(next.NotifyOverlay, drawn.NotifyOverlay),
            };
        }

        // After the shared values, which are kept in the same two rows.
        if (parts.HasFlag(Parts.PanelStatus))
            next = IgnoringPanelStatus(next, drawn);

        return next;
    }

    /// <summary>The main panel's row with the opacity the page was drawn with.</summary>
    private static OverlayStatus? WithDrawnOpacity(OverlayStatus? next, OverlayStatus? drawn)
        => next is { Placement: { } now } && drawn is { Placement: { } was }
            ? next with { Placement = now with { Opacity = was.Opacity } }
            : next;

    /// <summary>
    /// The notification overlay's row with the shared values (the Shared card's opacity, the
    /// Pop-ups card's time and spot), and where a hand left the panel (which only decides whether
    /// a spot is lit), as the page was drawn with.
    /// </summary>
    private static NotifyOverlayStatus? WithDrawnShared(NotifyOverlayStatus? next, NotifyOverlayStatus? drawn)
        => next is { Settings: { } now } && drawn is { Settings: { } was }
            ? next with
            {
                Settings = now with { Spot = was.Spot, Seconds = was.Seconds, Opacity = was.Opacity, Placed = was.Placed },
            }
            : next;

    /// <summary>
    /// The parts of the open page that are put into controls it keeps rather than built again.
    /// Run after a rebuild as well, so a card is filled in one way however it came to be there.
    /// </summary>
    private void RefreshPage()
    {
        switch (_page)
        {
            case Page.Settings:
                RefreshSettings();
                break;
            case Page.Alerts:
                RefreshAlerts();
                break;
            case Page.Overlay:
                RefreshOverlayPage();
                break;
            case Page.Log:
                RefreshLog();
                break;
            case Page.Events or Page.Credits or Page.Setup or Page.Debug:
                break;
            default:
                RenderPairingNotice();
                break;
        }
    }

    private void RenderWarnings()
    {
        _warnings.Children.Clear();

        foreach (var warning in _snapshot.Warnings)
            _warnings.Children.Add(Ui.Note(warning.Message, Severity(warning.Severity)));

        _warnings.IsVisible = _warnings.Children.Count > 0;
    }

    /// <summary>
    /// Builds the page again from the ground up, with the sidebar lit for it. Every way into the
    /// page but the timer's. Asked for during a draw, it waits for that draw to finish.
    /// </summary>
    private void RenderPage()
    {
        if (_drawing)
        {
            _pageWaiting = true;
            return;
        }

        Draw(() =>
        {
            RenderNav();
            BuildPage();
        });
    }

    /// <summary>Builds the page again from the ground up. Only ever called inside a draw.</summary>
    private void BuildPage()
    {
        var moveHighlight = KeepJump();

        // Asked before the build, which takes a folder box out of the window and focus with it.
        var inLogFolder = _logFolder.Focused;
        var inClipsFolder = _clipsFolder.Focused;
        // A button reached with the keyboard has a ring round it, which a plain Focus() would drop.
        var ringed = (inLogFolder ?? inClipsFolder) is Button button && button.Classes.Contains(":focus-visible");
        var focusAs = ringed ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        RenderWarnings();
        _body.Children.Clear();

        switch (_page)
        {
            case Page.Events:
                RenderEvents();
                break;
            case Page.Alerts:
                RenderAlerts();
                break;
            case Page.Overlay:
                RenderOverlayPage();
                break;
            case Page.Log:
                RenderLog();
                break;
            case Page.Settings:
                RenderSettings();
                break;
            case Page.Credits:
                RenderCredits();
                break;
            case Page.Setup:
                RenderSetup();
                break;
            case Page.Debug when _snapshot.DebugPage:
                RenderDebug();
                break;
            default:
                RenderServers();
                break;
        }

        _drawnPage = _page;
        _drawnFrom = _snapshot;
        _drawnPictures = PicturesArrived;

        // Back before the refresh, which fills a box nobody is in.
        if (_page is Page.Log)
            inLogFolder?.Focus(focusAs);
        if (_page is Page.Settings)
            inClipsFolder?.Focus(focusAs);

        RefreshPage();
        RenderSectionNav();
        LetGoOfPicturesNothingShows();
        moveHighlight?.Invoke();
    }

    /// <summary>
    /// Tells the picture store which addresses the window can still ask for, so the rest are let
    /// go of.
    /// </summary>
    /// <remarks>
    /// <para>The paired servers' icons are always among them: the sidebar keeps one across page
    /// changes, the Servers page draws one each, and both overlay panels ask for them by the same
    /// address. The Credits page's pictures — a banner and a picture per sponsor, early adopter
    /// and contributor — are among them only while that is the page being shown, which is the
    /// whole of what this saves: looking at the Credits page once used to cost their memory for
    /// the rest of the session.</para>
    /// <para>Run after the page is built rather than before, so what it is asked to keep is what
    /// the page it has just drawn actually asked for.</para>
    /// <para>The pictures of the people the window over VRChat is showing are among them for as long
    /// as it shows them (<see cref="OverlayPictures"/>), and let go of after that.</para>
    /// </remarks>
    private void LetGoOfPicturesNothingShows()
    {
        if (Pictures is null)
            return;

        var wanted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var server in _snapshot.Servers)
            Want(server.GroupIconUrl);

        // The people in the instance, while the window over VRChat is showing them.
        foreach (var address in OverlayPictures?.Invoke() ?? [])
            Want(address);

        if (_page == Page.Credits)
        {
            var credits = _snapshot.CreditsOrNone;

            foreach (var person in credits.Sponsors.Concat(credits.EarlyAdopters))
            {
                Want(person.GroupBannerUrl);
                Want(person.GroupIconUrl);
                Want(person.PictureUrl);
            }

            foreach (var person in credits.Contributors)
                Want(person.PictureUrl);
        }

        Pictures.KeepOnly(wanted);

        void Want(string? address)
        {
            if (!string.IsNullOrWhiteSpace(address))
                wanted.Add(address);
        }
    }

    private static Color Severity(WarningSeverity severity) => severity switch
    {
        WarningSeverity.Critical => Ui.T.Palette.Danger,
        WarningSeverity.Warning => Ui.T.Palette.Warn,
        _ => Ui.T.Palette.Info,
    };

/// <summary>
    /// The pairing card, then one card per paired server, each as wide as the page.
    /// </summary>
    /// <remarks>
    /// The card is the group: its icon, its name, and whether reporting is working. The counts
    /// that used to sit here -- recorded, already known, queued -- answered a question nobody was
    /// asking on this page; what a moderator opens it for is whether their groups are covered, and
    /// four numbers per card buried that. The Events page still has every one of them.
    /// </remarks>
    private void RenderServers()
    {
        DetachFromParent(_pairingCard);
        _body.Children.Add(_pairingCard);

        foreach (var server in _snapshot.Servers)
            _body.Children.Add(ServerCard(server));
    }

    /// <summary>
    /// The pairing card's changing part: what the last attempt said.
    /// </summary>
    /// <remarks>
    /// Read from the snapshot rather than kept in the window, so a link that Windows handed to
    /// the running client while this window was closed still has its answer waiting when the
    /// window is opened.
    /// </remarks>
    private void RenderPairingNotice()
    {
        if (_snapshot.LastPairing is not { } notice)
        {
            _pairingMessage.IsVisible = false;
            return;
        }

        _pairingMessage.IsVisible = true;
        _pairingMessage.Text = notice.Message;
        _pairingMessage.Foreground = notice.Kind switch
        {
            PairingNoticeKind.Succeeded => Ui.T.OkBrush,
            PairingNoticeKind.Failed => Ui.T.DangerBrush,
            _ => Ui.T.TextDimBrush,
        };
    }

    /// <summary>
    /// One group on two lines: the icon, the name, whether reporting is working and the two things
    /// a moderator does to it, then where it reports. A sentence goes under them when there is one.
    /// </summary>
    private Control ServerCard(ServerRow server)
    {
        var pause = Ui.Button(server.IsPaused ? "Resume reporting" : "Pause reporting");
        pause.Click += (_, _) => _actions.TogglePause(server.ServerId);

        var unpair = Ui.Button("Unpair", danger: true);
        unpair.Click += (_, _) => _actions.Unpair(server.ServerId);

        var name = Ui.Text(server.GroupName, Ui.T.Density.TextBase, Ui.T.TextBrush, FontWeight.SemiBold);
        var picture = Pictures?.For(server.GroupIconUrl);
        var named = picture is null
            ? Ui.WithStatus(name, StatePill(server))
            : Ui.WithStatus(Ui.Picture(picture, 28), name, StatePill(server));
        named.VerticalAlignment = VerticalAlignment.Center;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pause, unpair },
        };

        // The buttons take their width; the name and the pill wrap in what is left.
        var first = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            Children = { named, buttons },
        };
        Grid.SetColumn(buttons, 1);

        var body = new StackPanel
        {
            Spacing = 8,
            Children = { first, Ui.Faint($"{server.Address}  ·  {server.ManagedGroupId}") },
        };

        // The pill says Reporting. A sentence is only for what it cannot say, a queue included.
        if (server is not { State: ConnectionState.Healthy, Pending: 0 })
            body.Children.Add(Ui.Text(server.Detail, Ui.T.Density.TextSmall, DetailBrush(server.State)));

        // The name is on the first line already, so the card has no header of its own.
        return Ui.Card(body, server.GroupName, showTitle: false);
    }

    /// <summary>
    /// The one distinction that must be legible at a glance.
    /// </summary>
    /// <remarks>
    /// "Retrying, will send later" and "stopped, will never send" feel identical to somebody
    /// looking at a screen that is not moving, and they mean opposite things: one needs nothing
    /// doing, and the other means this moderator's coverage has silently ended.
    /// </remarks>
    private static Control StatePill(ServerRow server) => server.State switch
    {
        ConnectionState.Paused => Ui.Pill("Paused", Ui.T.Palette.Warn, Ui.T.Palette.WarnDim),
        ConnectionState.Stopped => Ui.Pill("Stopped", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
        ConnectionState.NeedsRenegotiation =>
            Ui.Pill("Needs update", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
        ConnectionState.Waiting => Ui.Pill("Retrying", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        _ => Ui.Pill("Reporting", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
    };

    private static IBrush DetailBrush(ConnectionState state) => state switch
    {
        ConnectionState.Stopped or ConnectionState.NeedsRenegotiation => Ui.T.DangerBrush,
        ConnectionState.Paused => Ui.T.WarnBrush,
        _ => Ui.T.TextDimBrush,
    };

    /// <summary>
    /// Pairing: one button that opens the browser, and a paste box for when the browser could not
    /// hand the link back.
    /// </summary>
    /// <remarks>
    /// There is no server address to type, no code to type and no device name to invent. The
    /// pairing page in the browser knows the address and mints the code; the client's job is to
    /// receive them. The paste box takes the same token, for a browser that would not open the
    /// link -- pasting is the moderator's action in their own window, and nothing here reads what
    /// they have copied until they press the button.
    /// </remarks>
    private Border PairingCard()
    {
        var open = Ui.Button("Pair with a server", primary: true);
        open.Click += async (_, _) =>
        {
            open.IsEnabled = false;
            try
            {
                await CrashGuard.RunAsync("opening the pairing page", _actions.OpenPairingPageAsync);
            }
            finally
            {
                open.IsEnabled = true;
            }
        };

        var pair = Ui.Button("Pair");
        pair.Click += async (_, _) =>
        {
            pair.IsEnabled = false;
            try
            {
                await CrashGuard.RunAsync("pairing with a token", async () =>
                {
                    var result = await _actions.PairAsync(_pasteBox.Text ?? "");
                    if (result.Succeeded)
                        _pasteBox.Text = "";
                });
            }
            finally
            {
                pair.IsEnabled = true;
            }
        };

        // The box takes what the buttons leave, so all three stay on one row at any width.
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Children = { open, _pasteBox, pair },
        };
        Grid.SetColumn(_pasteBox, 1);
        Grid.SetColumn(pair, 2);

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                row,
                _pairingMessage,
            },
        };

        return Ui.Card(body, "Pair with a server");
    }

    /// <summary>
    /// When, what, and how it went: the time in its own column, the sentence, and one pill, named
    /// by the group the server manages. An event no paired server was given has the time and the
    /// sentence and nothing else, which is the truth of it.
    /// </summary>
    private static Border EventRow(JournalRow row, bool first, IReadOnlyDictionary<string, string> groups)
    {
        var sent = row.State is JournalEntryKind.Sent;

        var when = Ui.Text(row.At.ToLocalTime().ToString("HH:mm:ss"), Ui.T.Density.TextSmall, Ui.T.TextFaintBrush, wrap: false, mono: true);
        when.VerticalAlignment = VerticalAlignment.Center;

        var line = Ui.Text(
            row.Summary,
            Ui.T.Density.TextSmall,
            sent || row.Seen ? Ui.T.TextBrush : Ui.T.TextDimBrush);

        line.VerticalAlignment = VerticalAlignment.Center;

        // One word per event. The row names the moderator's own group and says how that group's
        // record stands; it does not itemise the places a copy went.
        var places = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };

        if (row.IsNote)
            places.Children.Add(Place(GroupOf(row.ServerId, groups), JournalEntryKind.Note));
        else if (row.State is { } state)
            places.Children.Add(Place(GroupOf(row.ServerId, groups), state));

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
        };

        Grid.SetColumn(when, 0);
        Grid.SetColumn(line, 1);
        Grid.SetColumn(places, 2);
        grid.Children.Add(when);
        grid.Children.Add(line);
        grid.Children.Add(places);

        return new Border
        {
            Padding = new Thickness(14, 8),
            BorderBrush = Ui.T.BorderBrush,
            BorderThickness = new Thickness(0, first ? 0 : Ui.T.Density.Hairline, 0, 0),
            Child = grid,
        };
    }

    /// <summary>The group a server manages, for the pill; the server's id until its group is known.</summary>
    private static string? GroupOf(string? serverId, IReadOnlyDictionary<string, string> groups)
        => serverId is { Length: > 0 } && groups.TryGetValue(serverId, out var group) ? group : serverId;

    /// <summary>Where one event went, and how far it got there.</summary>
    private static Control Place(string? name, JournalEntryKind state)
    {
        var (colour, background, word) = state switch
        {
            JournalEntryKind.Withheld => (Ui.T.Palette.TextFaint, Ui.T.Palette.Surface2, "not sent"),
            JournalEntryKind.Waiting => (Ui.T.Palette.Info, Ui.T.Palette.InfoDim, "waiting"),
            JournalEntryKind.Failed => (Ui.T.Palette.Danger, Ui.T.Palette.DangerDim, "failed"),
            JournalEntryKind.Note => (Ui.T.Palette.Warn, Ui.T.Palette.WarnDim, "note"),
            _ => (Ui.T.Palette.Ok, Ui.T.Palette.OkDim, "sent"),
        };

        var place = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        if (name is { Length: > 0 })
        {
            var label = Ui.Faint(name);
            label.VerticalAlignment = VerticalAlignment.Center;
            place.Children.Add(label);
        }

        place.Children.Add(Ui.Pill(word, colour, background));
        return place;
    }

    // The Log page's two live parts. Kept between renders and filled by RefreshLog, so the page can
    // stand while the log is read: a path being typed keeps its focus and a button its click.
    private readonly TextBlock _logDetail = Ui.Text("", Ui.T.Density.TextSmall, Ui.T.TextBrush);

    private readonly Grid _logStats = new()
    {
        ColumnDefinitions = new ColumnDefinitions("*,*,*"),
        ColumnSpacing = 10,
    };

    /// <summary>The VRChat log page: what the reader is doing, where it looks, and its counts.</summary>
    private void RenderLog()
    {
        DetachFromParent(_logDetail);
        DetachFromParent(_logStats);

        _body.Children.Add(Ui.Card(
            new StackPanel
            {
                Spacing = 12,
                Children = { _logDetail, LogFolderSettings(), _logStats },
            },
            "VRChat's log"));
    }

    /// <summary>What the VRChat log page says right now, put into the controls it keeps.</summary>
    private void RefreshLog()
    {
        _logDetail.Text = _snapshot.LogDetail;

        // The sidebar already says the log is being read; the sentence is for when it is not.
        _logDetail.IsVisible = _snapshot.LogStatus is not (LogHealthStatus.Healthy or LogHealthStatus.Quiet);

        Control[] tiles =
        [
            Ui.Stat("lines seen", $"{_snapshot.LinesRead:N0}"),
            Ui.Stat("lines Modbot looks at", $"{_snapshot.BehaviourLines:N0}", wrapLabel: true),
            Ui.Stat("understood", $"{_snapshot.RecognisedEvents:N0}"),
        ];

        // Figures only, with nothing to press, so they are put up fresh.
        _logStats.Children.Clear();

        for (var index = 0; index < tiles.Length; index++)
        {
            Grid.SetColumn(tiles[index], index);
            _logStats.Children.Add(tiles[index]);
        }

        RefreshLogFolderControls();
    }

    /// <summary>The name over a group of cards on the Settings page.</summary>
    private static TextBlock SectionHeading(string name)
    {
        var heading = Ui.Label(name);
        heading.Margin = new Thickness(2, 8, 0, 0);
        return heading;
    }

    /// <summary>
    /// The Settings page: a card for each group of controls, all of them kept between renders,
    /// under a heading for each section.
    /// </summary>
    /// <remarks>
    /// Everything on this page that changes reaches the screen through <see cref="RefreshSettings"/>
    /// instead of a rebuild, which is why the page can stand while the client works: a list left
    /// open stays open, a slider being dragged is not cut short, and the pointer keeps the button
    /// it is on. Anything added to this page follows the same rule — kept control, value put into
    /// it by the refresh.
    /// </remarks>
    private void RenderSettings()
    {
        DetachFromParent(_startupBox);
        DetachFromParent(_closeToTrayBox);
        DetachFromParent(_rejoinBox);
        DetachFromParent(_debugPageBox);
        DetachFromParent(_sendHealthBox);

        _body.Children.Add(SectionHeading("General"));
        _body.Children.Add(Ui.Card(
            new StackPanel { Spacing = 6, Children = { _startupBox, _closeToTrayBox, _rejoinBox, _sendHealthBox, _debugPageBox } },
            "General",
            showTitle: false));

        AddStandingSection();

        _body.Children.Add(SectionHeading("Clips"));
        _body.Children.Add(Ui.Card(ClipsCard(), "Clips", PillAndSwitch(_clipsPill, _clipsOn)));

        _body.Children.Add(SectionHeading("Microphone"));
        _body.Children.Add(Ui.Card(ListeningCard(), "Listening", PillAndSwitch(_listeningPill, _listeningOn)));
        _body.Children.Add(Ui.Card(TalkCard(), TalkCardTitle, HeaderSwitch(_talkOn)));
    }

    /// <summary>
    /// What the Settings page says right now, put into the controls it keeps, with none of them
    /// answering back. Run on every tick, whether or not the page was built again.
    /// </summary>
    private void RefreshSettings() => Quietly(() =>
    {
        // Shown only in an installed copy. Turned off in Windows' own Startup apps list shows off,
        // and cannot be turned back on from here. Decided here rather than where the card is
        // built, because the page is built once and refreshed after that, and the first build can
        // happen before the host has said.
        var startup = _snapshot.Startup;
        _startupBox.IsVisible = _snapshot.ShowStartupSwitch;
        _startupBox.IsChecked = startup is { On: true };
        _startupBox.IsEnabled = startup is { TurnedOffInWindows: false };

        _closeToTrayBox.IsChecked = _snapshot.CloseToTray;
        _sendHealthBox.IsChecked = _snapshot.SendHealth;
        _rejoinBox.IsChecked = _snapshot.RejoinAutomatically;

        // On and greyed while MODBOT_DEBUG_MODE keeps the page there.
        _debugPageBox.IsChecked = _snapshot.DebugPage;
        _debugPageBox.IsEnabled = !_snapshot.DebugMode;

        RefreshStanding();
        RefreshClipControls(_snapshot.ClipsOrNone);
        RefreshListeningControls(_snapshot.ListeningOrNone);
        RefreshTalkControls();
    });

    /// <summary>
    /// The Alerts page: which kinds of event, then each way of being told, in that card's column
    /// order. The cards are kept between renders, like the Settings page's.
    /// </summary>
    private void RenderAlerts()
    {
        _body.Children.Add(Ui.Card(NotificationFiltersCard(), "Tell me about"));
        // The card is built first, which makes the pill its header takes.
        _body.Children.Add(Ui.Card(PopUpsCard(), PopUpsCardTitle, _notifyPill));
        _body.Children.Add(Ui.Card(NotificationsCard(), SoundCardTitle, HeaderSwitch(_bleepOn)));
        _body.Children.Add(Ui.Card(BuzzCard(), BuzzCardTitle));
        _body.Children.Add(Ui.Card(VoiceSettingsCard(), "Voice", HeaderSwitch(_voiceOn)));
    }

    /// <summary>
    /// What the Alerts page says right now, put into the controls it keeps, with none of them
    /// answering back. Run on every tick, whether or not the page was built again.
    /// </summary>
    private void RefreshAlerts() => Quietly(() =>
    {
        RefreshVoiceControls(_snapshot.VoiceOrNone);
        RefreshNotificationControls(_snapshot.NotificationsOrDefault);
        RefreshNotificationFilterControls(_snapshot.NotificationFiltersOrDefault);
        RefreshPopUpControls();
    });

    /// <summary>
    /// Puts the snapshot into the Voice card's controls without any of them answering back.
    /// The device list is only rebuilt when the devices changed, and never while it is open.
    /// </summary>
    private void RefreshVoiceControls(VoiceStatus voice)
    {
        var settings = voice.Settings;
        _voiceOn.IsChecked = settings.On;

        _voiceVolume.Follow(VoiceSettings.ClampVolume(settings.Volume));

        var ids = new List<string?> { null };
        var names = new List<string> { OperatingSystem.IsWindows() ? "Windows default" : "System default" };
        foreach (var device in voice.Devices)
        {
            ids.Add(device.Id);
            names.Add(device.Name);
        }

        // A chosen device that is not plugged in right now still has to be selectable, or the
        // list would silently show the default while the file says otherwise.
        if (settings.OutputDeviceId is { } wanted && !ids.Contains(wanted))
        {
            ids.Add(wanted);
            names.Add("Not connected");
        }

        if (!_voiceDevice.IsDropDownOpen && !ids.SequenceEqual(_voiceDeviceIds))
        {
            _voiceDeviceIds.Clear();
            _voiceDeviceIds.AddRange(ids);
            _voiceDevice.ItemsSource = names;
        }

        if (!_voiceDevice.IsDropDownOpen)
            _voiceDevice.SelectedIndex = Math.Max(0, _voiceDeviceIds.IndexOf(settings.OutputDeviceId));

        // The voices come out of the one download and never change while the client runs, so the
        // list is filled once and only the selection follows the settings after that.
        var voiceNames = voice.Voices.Select(v => v.Name).ToList();
        if (!_voiceName.IsDropDownOpen && !voiceNames.SequenceEqual(_voiceNames, StringComparer.Ordinal))
        {
            _voiceNames.Clear();
            _voiceNames.AddRange(voiceNames);
            _voiceName.ItemsSource = voiceNames;
        }

        if (!_voiceName.IsDropDownOpen)
        {
            var chosen = _voiceNames.FindIndex(n => string.Equals(n, settings.VoiceName, StringComparison.OrdinalIgnoreCase));
            _voiceName.SelectedIndex = chosen >= 0
                ? chosen
                : Math.Max(0, _voiceNames.FindIndex(n => string.Equals(n, VoiceModel.DefaultName, StringComparison.OrdinalIgnoreCase)));
        }

        var enabled = voice.HasOutput;
        _voiceOn.IsEnabled = enabled;
        _voiceVolume.Slider.IsEnabled = enabled;
        _voiceDevice.IsEnabled = enabled;
        _voiceName.IsEnabled = enabled;
        _voiceTest.IsEnabled = enabled && !voice.IsDownloading;

        // The size is named beside the progress: a percentage on its own tells somebody on a slow
        // connection nothing about whether to wait.
        var megabytes = $"{voice.DownloadSize / (1024.0 * 1024):N0} MB";
        _voiceLine.Text = voice switch
        {
            { HasOutput: false } => "No output device on this PC",
            { State: VoiceState.Downloading } => $"Downloading voice… {voice.DownloadProgress:P0} of {megabytes}",
            { State: VoiceState.Replacing } => $"Getting the new voice… {voice.DownloadProgress:P0} of {megabytes}",
            { State: VoiceState.Failed, Problem: { } problem } => problem,
            { State: VoiceState.Failed } => "Voice failed",
            { State: VoiceState.Ready } => "Voice ready",
            _ => "Voice not downloaded",
        };
        _voiceLine.Foreground = voice.State is VoiceState.Failed ? Ui.T.DangerBrush : Ui.T.TextFaintBrush;
    }

    /// <summary>The Voice card: on or off, how loud, through what, and a Test button.</summary>
    private Control VoiceSettingsCard()
    {
        foreach (var control in new Control[]
                 { _voiceDevice, _voiceName, _voiceLine, _voiceTest })
        {
            DetachFromParent(control);
        }

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _voiceVolume.Build("Volume"),
                Ui.Field("Voice", _voiceName),
                Ui.Field("Output device", _voiceDevice),
                Ui.WithStatus(_voiceTest, _voiceLine),
            },
        };
    }

    /// <summary>
    /// Where the companion looks for VRChat's log. The box holds the folder somebody named; left
    /// blank it shows the well-known one in use as grey text, so a person on Linux can see that the
    /// Proton prefix was recognised without typing anything.
    /// </summary>
    private Control LogFolderSettings()
    {
        return new StackPanel
        {
            Spacing = 12,
            Children = { _logFolder.Build(), _logFolder.Usual },
        };
    }

    internal FolderField LogFolderField => _logFolder;

    internal FolderField ClipsFolderField => _clipsFolder;

    /// <summary>The folder the log reader is watching, in the box that can point it somewhere else.</summary>
    private void RefreshLogFolderControls() => _logFolder.Show(_snapshot.LogFolderConfigured, _snapshot.LogFolder);

    /// <summary>Where the show and hide button sits: the corner of the view, or the left wrist.</summary>
    private Control ButtonPlaceChoices(ButtonPlace place)
    {
        var row = Ui.ChoiceRow();

        foreach (var choice in new[] { ButtonPlace.Corner, ButtonPlace.Wrist })
        {
            var button = Ui.Button(OverlayButton.Name(choice), primary: place == choice);
            var chosen = choice;
            button.Click += (_, _) => _actions.SetOverlayButtonPlace(chosen);
            row.Children.Add(button);
        }

        return row;
    }

    /// <summary>The button's stick shortcut: which stick, or off.</summary>
    private Control ShortcutChoices(ButtonShortcut shortcut)
    {
        var sticks = Ui.ChoiceRow();

        foreach (var choice in new[] { ShortcutStick.Off, ShortcutStick.Right, ShortcutStick.Left })
        {
            var button = Ui.Button(ButtonShortcut.Name(choice), primary: shortcut.Stick == choice);
            var chosen = choice;
            button.Click += (_, _) => _actions.SetOverlayButtonShortcut(shortcut with { Stick = chosen });
            sticks.Children.Add(button);
        }

        return sticks;
    }

    /// <summary>
    /// Which way the shortcut's stick is held. The way is kept when the stick is turned off, so
    /// turning it back on finds it as it was.
    /// </summary>
    private Control DirectionChoices(ButtonShortcut shortcut)
    {
        var ways = Ui.ChoiceRow();

        foreach (var choice in new[] { StickDirection.Back, StickDirection.Forward, StickDirection.Left, StickDirection.Right })
        {
            var button = Ui.Button(ButtonShortcut.Name(choice), primary: shortcut.Direction == choice);
            var chosen = choice;
            button.Click += (_, _) => _actions.SetOverlayButtonShortcut(shortcut with { Direction = chosen });
            ways.Children.Add(button);
        }

        return ways;
    }

    /// <summary>How long the shortcut stick is held, in seconds.</summary>
    private Control HoldChoices(ButtonShortcut shortcut)
    {
        var row = Ui.ChoiceRow();

        foreach (var choice in ButtonShortcut.SecondsChoices)
        {
            var button = Ui.Button($"{choice} s", primary: shortcut.Seconds == choice);
            var chosen = choice;
            button.Click += (_, _) => _actions.SetOverlayButtonShortcut(shortcut with { Seconds = chosen });
            row.Children.Add(button);
        }

        return row;
    }

    /// <summary>
    /// Where the panel is and how it looks: the anchor as a row of choices, the size and curve as
    /// sliders, and one button that brings it back in front of the head.
    /// </summary>
    private Control PlacementControls(OverlayPlacement placement, string? holding)
    {
        Quietly(() =>
        {
            _widthSlider.Follow(placement.Width);
            _curveSlider.Follow(placement.Curve);
        });

        var anchors = Ui.ChoiceRow();
        foreach (var (anchor, caption) in new[]
        {
            (OverlayAnchor.Head, "Head"),
            (OverlayAnchor.LeftHand, "Left wrist"),
            (OverlayAnchor.RightHand, "Right wrist"),
            (OverlayAnchor.World, "Room"),
        })
        {
            var button = Ui.Button(caption, primary: placement.Anchor == anchor);
            var chosen = anchor;
            button.Click += (_, _) => _actions.AnchorOverlay(chosen);
            anchors.Children.Add(button);
        }

        var reset = Ui.Button("Bring to me");
        reset.Click += (_, _) => _actions.PutOverlayBack();

        var lines = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Field("Fixed to", anchors),
                _widthSlider.Build("Width"),
                _curveSlider.Build("Curve"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { reset, SelfTestButton() } },
                SelfTestLines(),
            },
        };

        // Read only, and put in where it stands: a carried panel moves it many times a second.
        _offsetText = Ui.Text(OffsetText(placement), Ui.T.Density.TextSmall, Ui.T.TextBrush);
        lines.Children.Insert(1, Line("Offset", _offsetText));

        if (holding is not null)
            lines.Children.Insert(1, Line("Held in", holding));

        return lines;
    }

    // The Offset line the last build of the Overlay page made.
    private TextBlock? _offsetText;

    private static string OffsetText(OverlayPlacement placement)
    {
        var offset = placement.Offset;

        return placement.Anchor switch
        {
            OverlayAnchor.World => $"{offset.X:0.00} m, {offset.Y:0.00} m up, {-offset.Z:0.00} m into the room",
            _ => $"{offset.X:0.00} m right, {-offset.Y:0.00} m down, {-offset.Z:0.00} m ahead",
        };
    }

    private SliderRow PlacementSlider(
        double minimum, double maximum, double step, Func<double, string> text, Func<OverlayPlacement, double, OverlayPlacement> change)
    {
        var row = new SliderRow(minimum, maximum, step, text, buttonStep: step);

        row.Slider.ValueChanged += (_, e) =>
        {
            if (!Quiet)
                _actions.PlaceOverlay(change(_snapshot.OverlayOrNone.PlacementOrDefault, e.NewValue));
        };

        return row;
    }

    /// <summary>The Debug page: the overlay's picture on the desktop, and sample screens to pin into it.</summary>
    private void RenderDebug()
    {
        var overlay = _snapshot.OverlayOrNone;

        var show = Ui.Button("Show overlay window", primary: true);
        show.Click += (_, _) => _actions.ShowOverlayWindow();

        var bubble = Ui.Button("Show desktop button");
        bubble.Click += (_, _) => _actions.ShowEscapeBubble();

        _body.Children.Add(Ui.Card(
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { show, bubble } },
            "Overlay"));

        var samples = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var sample in Enum.GetValues<OverlaySample>())
        {
            var button = Ui.Button(OverlaySamples.Name(sample));
            button.Click += (_, _) => _actions.PinOverlaySample(sample);
            samples.Children.Add(button);
        }

        var live = Ui.Button("Live", primary: overlay.PinnedSample is not null);
        live.Click += (_, _) => _actions.PinOverlaySample(null);
        samples.Children.Add(live);

        _body.Children.Add(Ui.Card(samples, "Sample screens"));

        _body.Children.Add(Ui.Card(
            new StackPanel
            {
                Spacing = 12,
                Children = { SelfTestButton(), SelfTestLines() },
            },
            "Test panel"));

        _body.Children.Add(Ui.Card(TestEventsCard(), "Test events"));
    }

    private static Control Line(string label, string value)
        => Line(label, Ui.Text(value, Ui.T.Density.TextSmall, Ui.T.TextBrush));

    private static Control Line(string label, Control value)
    {
        var caption = Ui.Label(label);
        caption.Width = 120;
        caption.VerticalAlignment = VerticalAlignment.Center;

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { caption, value },
        };
    }

    /// <summary>A kept switch, taken out of the last build of its card's header for the next one.</summary>
    private static CheckBox HeaderSwitch(CheckBox box)
    {
        DetachFromParent(box);
        return box;
    }

    /// <summary>A card header's state pill and then its switch, both kept from the last build.</summary>
    private static Control PillAndSwitch(Border pill, CheckBox box)
    {
        DetachFromParent(pill);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { pill, HeaderSwitch(box) },
        };
    }

    internal static void DetachFromParent(Control control)
    {
        if (control.Parent is Panel panel)
            panel.Children.Remove(control);
        else if (control.Parent is Decorator { Child: { } child } decorator && ReferenceEquals(child, control))
            decorator.Child = null;
    }

    private static Control Dock(Control control, Dock side)
    {
        DockPanel.SetDock(control, side);
        return control;
    }
}

/// <summary>What the window can ask the application to do.</summary>
/// <remarks>
/// A small surface on purpose: pause, unpair, pair from a token, open the pairing page. There is
/// nothing here that acts on VRChat or on a group — the client observes and reports, and a
/// moderator acting on what they have seen does it through the normal authenticated web interface
/// as themselves.
/// </remarks>
/// <param name="PairAsync">Pairs from a pasted pairing token or link.</param>
/// <param name="OpenPairingPageAsync">Opens the pairing page in the moderator's browser.</param>
/// <param name="SetLogFolder">Points the log reader at a folder; null or blank means the well-known places.</param>
/// <param name="AttachSteamVr">Looks for SteamVR now rather than at the next ten-second look.</param>
/// <param name="ShowOverlayWindow">Opens the window that shows the overlay's last frame. Debug page only.</param>
/// <param name="PinOverlaySample">Pins a sample screen into the overlay, or null for the live screen. Debug page only.</param>
/// <param name="PlaceOverlay">Moves the panel: a size, an opacity, a curve, or back in front of the head.</param>
/// <param name="AnchorOverlay">Fixes the panel to the head, a hand or the room, putting it where that anchor makes sense.</param>
/// <param name="SetVoice">The Voice card changed: the whole voice settings record as the controls now read.</param>
/// <param name="TestVoice">Speaks one test line.</param>
/// <param name="SetEventsFilters">The Events page's filter bar changed; the chips are remembered in settings.</param>
public sealed record MainWindowActions(
    Action<string> TogglePause,
    Action<string> Unpair,
    Func<string, Task<PairingAttemptResult>> PairAsync,
    Func<Task> OpenPairingPageAsync,
    Action<bool> SetStartWithWindows,
    Action<string?> SetLogFolder,
    Action AttachSteamVr,
    Action ShowOverlayWindow,
    Action<OverlaySample?> PinOverlaySample,
    Action<OverlayPlacement> PlaceOverlay,
    Action<OverlayAnchor> AnchorOverlay,
    Action<VoiceSettings> SetVoice,
    Action TestVoice)
{
    /// <summary>The Check my setup page's button: checks every part and puts the answer on the page and in the headset.</summary>
    public Action CheckSetup { get; init; } = () => { };

    /// <summary>Added after the positional list so nothing that builds the record has to change.</summary>
    public Action<EventFilterSet> SetEventsFilters { get; init; } = _ => { };

    /// <summary>The Debug page's Send: one test event, shown on this PC only. Debug page only.</summary>
    public Action<TestEvent> SendTestEvent { get; init; } = _ => { };

    /// <summary>The Debug page's Send a run: a join, a flagged join, an avatar change and a leave, a few seconds apart. Debug page only.</summary>
    public Action<TestEvent> SendTestRun { get; init; } = _ => { };

    /// <summary>The Debug page's Show escape bubble: Modbot's bubble on screen to look at. Debug page only.</summary>
    public Action ShowEscapeBubble { get; init; } = () => { };

    /// <summary>The Headset card's <strong>On</strong> switch. Added the same way.</summary>
    public Action<bool> SetOverlayOn { get; init; } = _ => { };

    /// <summary>
    /// The Headset card's <strong>Bring to me</strong>: the panel switched on, shown,
    /// and put straight ahead with nothing that could hide it.
    /// </summary>
    public Action PutOverlayBack { get; init; } = () => { };

    /// <summary>
    /// The <strong>Test the panel</strong> button, on the Headset card and the Debug page: runs the
    /// self-test, telling the window each line as it is done. Added the same way.
    /// </summary>
    public Func<Action<SelfTestProgress>, Task<SelfTestReport>> RunSelfTest { get; init; } =
        _ => Task.FromResult(new SelfTestReport(SelfTestOutcome.CouldNotRun, []));

    /// <summary>The Shared card's Edit mode switch: whether the lock and the hand show on the panels.</summary>
    public Action<bool> SetOverlayEditMode { get; init; } = _ => { };

    /// <summary>The Headset card's Push speed slider, 1 to 10.</summary>
    public Action<int> SetOverlayPushSpeed { get; init; } = _ => { };

    /// <summary>The Headset card's Grip sensitivity slider, 1 to 14.</summary>
    public Action<int> SetOverlayGripSensitivity { get; init; } = _ => { };

    /// <summary>The Shared card's Colours choice: true for VRChat's colours, false for Modbot's own.</summary>
    public Action<bool> SetVRChatColours { get; init; } = _ => { };

    public Action<ButtonPlace> SetOverlayButtonPlace { get; init; } = _ => { };

    /// <summary>The Shared card's Show Modbot button switch: Modbot's button, in the headset and on the desktop.</summary>
    public Action<bool> SetOverlayButtonOn { get; init; } = _ => { };

    /// <summary>
    /// The Shared card's Opacity slider and the Pop-ups card's Pop-up stays: everything the headset
    /// and the desktop share, with the one value that changed.
    /// </summary>
    public Action<SharedOverlaySettings> SetSharedOverlay { get; init; } = _ => { };

    /// <summary>
    /// The Pop-ups card's <strong>Where pop-ups appear</strong>: both surfaces' pop-ups go to the
    /// spot, also from a place a hand had put them.
    /// </summary>
    public Action<ScreenSpot> ChoosePopUpSpot { get; init; } = _ => { };

    /// <summary>The Headset card's Shortcut, Direction and Hold time choices: the whole shortcut with the one thing that changed.</summary>
    public Action<ButtonShortcut> SetOverlayButtonShortcut { get; init; } = _ => { };

    /// <summary>The Sound card changed: the sound's own switch and its own volume.</summary>
    public Action<NotificationSettings> SetNotifications { get; init; } = _ => { };

    /// <summary>Plays one of the five sounds, whether or not the sound is switched on.</summary>
    public Action<Tune> TestBleep { get; init; } = _ => { };

    /// <summary>The Buzz card's Try button: one buzz at the chosen strength.</summary>
    public Action TryBuzz { get; init; } = () => { };

    /// <summary>
    /// The Tell me about card's filter list changed: which kinds of event raise a notification, by
    /// each of the four ways.
    /// </summary>
    public Action<NotificationFilters> SetNotificationFilters { get; init; } = _ => { };

    /// <summary>
    /// The window was closed with the X and the client is still in the tray. Shows the notice, the
    /// first few times only.
    /// </summary>
    public Action ClosedToTray { get; init; } = () => { };

    /// <summary>The Settings page's Close to tray box.</summary>
    public Action<bool> SetCloseToTray { get; init; } = _ => { };

    /// <summary>The General card's Debug page switch.</summary>
    public Action<bool> SetDebugPage { get; init; } = _ => { };

    /// <summary>The General card's Send health to the server switch.</summary>
    public Action<bool> SetSendHealth { get; init; } = _ => { };
    /// <summary>The General card's Rejoin VRChat automatically switch.</summary>
    public Action<bool> SetRejoinAutomatically { get; init; } = _ => { };

    /// <summary>
    /// The Rejoin instance button: starts VRChat straight back into the group instance it closed
    /// in. True once Windows has been asked to start it.
    /// </summary>
    public Func<Task<bool>> RejoinAsync { get; init; } = () => Task.FromResult(false);

    /// <summary>Quits: stops everything, then exits. The same as the tray menu's Quit.</summary>
    public Action Quit { get; init; } = () => { };

    /// <summary>
    /// The sidebar foot's Restart button. True once a fresh copy has been started and this one is
    /// going; false when no copy could be started, in which case nothing has been stopped.
    /// </summary>
    public Func<Task<bool>> RestartAsync { get; init; } = () => Task.FromResult(false);

    /// <summary>The sidebar's Check for updates button: one check now, and what came of it.</summary>
    public Func<Task<UpdateCheckOutcome>> CheckForUpdatesAsync { get; init; } =
        () => Task.FromResult(UpdateCheckOutcome.CannotCheck);

    /// <summary>
    /// The sidebar's Try again: downloads the update that did not install once more and restarts to
    /// install it, or, after a go-back that failed, goes back again. True once the restart is on its
    /// way; false when nothing could be started, in which case nothing has been stopped.
    /// </summary>
    public Func<Task<bool>> TryUpdateAgainAsync { get; init; } = () => Task.FromResult(false);

    /// <summary>
    /// The sidebar's Go back: downloads the older version the snapshot offers and restarts to
    /// install it. True once the restart is on its way; false when nothing could be started.
    /// </summary>
    public Func<Task<bool>> GoBackAsync { get; init; } = () => Task.FromResult(false);

    /// <summary>
    /// The Overlay page's Desktop card changed: the whole record as the controls now
    /// read. Added the same way.
    /// </summary>
    public Action<DesktopOverlaySettings> SetDesktopOverlay { get; init; } = _ => { };

    /// <summary>
    /// Opens the desktop overlay from the settings card, which is the way in when the shortcut
    /// could not be registered. Added the same way.
    /// </summary>
    public Action ShowDesktopOverlay { get; init; } = () => { };

    /// <summary>The Pop-ups card's headset settings changed: the whole settings record as it now reads.</summary>
    public Action<NotifyOverlaySettings> SetNotifyOverlay { get; init; } = _ => { };

    /// <summary>
    /// The Pop-ups card's Desktop switch changed: the switch, the corner and the
    /// seconds as the controls now read. Added the same way.
    /// </summary>
    public Action<DesktopNotifySettings> SetDesktopNotifyOverlay { get; init; } = _ => { };

    /// <summary>
    /// The Clips card changed: the switch, Discord's sound, the minutes and the folder as the
    /// controls now read.
    /// Added after the positional list the same way the others were.
    /// </summary>
    public Action<ClipSettings> SetClips { get; init; } = _ => { };

    /// <summary>
    /// <strong>Save a clip</strong>: write out the last few minutes that are being kept. Does
    /// nothing at all when nothing is being kept.
    /// </summary>
    public Action SaveClip { get; init; } = () => { };

    /// <summary>
    /// What was last read of where a paired server's owner stands on its automatic roles, by server
    /// id. Null when nothing has been read.
    /// </summary>
    public Func<string, Modbot.Shared.Standing.Standing?> StandingFor { get; init; } = _ => null;

    /// <summary><strong>Test clip</strong>: record and play back a short test clip now.</summary>
    public Action TestClip { get; init; } = () => { };

    /// <summary>
    /// The Listening card's switch changed. Added after the positional list the same way the
    /// others were.
    /// </summary>
    public Action<ListeningSettings> SetListening { get; init; } = _ => { };

    /// <summary>The Talk in Discord or VRChat card changed: its switch or one of its keys.</summary>
    public Action<TalkSettings> SetTalk { get; init; } = _ => { };

    /// <summary>
    /// A key started (true) or stopped (false) being recorded on the Talk card; the application
    /// gives the Talk hotkeys back to Windows for that time.
    /// </summary>
    public Action<bool> SetTalkRecording { get; init; } = _ => { };

    /// <summary>
    /// The Dictate shortcut started (true) or stopped (false) being recorded on the Desktop overlay
    /// card; the application gives that shortcut back to Windows for that time.
    /// </summary>
    public Action<bool> SetDictateRecording { get; init; } = _ => { };

    /// <summary>
    /// The text <strong>Copy crash details</strong> puts on the clipboard, made at the moment of
    /// the press, or null when VRChat's log has not named an instance or written a line. Added
    /// after the positional list the same way the others were.
    /// </summary>
    public Func<string?> CrashDetails { get; init; } = () => null;

    public static MainWindowActions None { get; } = new(
        _ => { },
        _ => { },
        _ => Task.FromResult(new PairingAttemptResult(false, "Not ready yet.")),
        () => Task.CompletedTask,
        _ => { },
        _ => { },
        () => { },
        () => { },
        _ => { },
        _ => { },
        _ => { },
        _ => { },
        () => { });
}
