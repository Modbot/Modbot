using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The desktop overlay's controls: whether the overlay runs, its shortcut and Dictate's shortcut,
/// on the Overlay page; and whether its pop-ups run, on the Settings page's Pop-ups card. What the
/// overlay shares with the headset is on the Shared card, but for the pop-ups' time and spot,
/// which are on the Pop-ups card.
/// </summary>
/// <remarks>
/// <para>The shortcut is recorded by pressing it. Storing it spelled the way the window's own keys
/// are spelled (<c>mod+alt+m</c>) is right; asking a moderator to type that is not.</para>
/// <para>Registering it can be refused — another program may already hold the combination — and
/// when it is, the line under the control says so. That is an error saying what failed, which is
/// all the text this card gets.</para>
/// </remarks>
public sealed partial class MainWindow
{
    // Built once, like the other settings controls: a switch or a button rebuilt by the
    // one-second render loses the click on it.
    private readonly CheckBox _desktopOverlayOn = new();
    private readonly Button _desktopOverlayShortcut = Ui.Button("");

    /// <summary>The button's own caption, so setting it keeps the button's styling.</summary>
    private readonly TextBlock _desktopOverlayShortcutText = Ui.Text(
        "", Ui.T.Density.TextSmall, Ui.T.TextBrush, FontWeight.Medium, wrap: false);
    private readonly TextBlock _desktopOverlayLine = Ui.Text("", Ui.T.Density.TextTiny, Ui.T.DangerBrush);

    /// <summary>The way in when the shortcut could not be registered.</summary>
    private readonly Button _desktopOverlayOpen = Ui.Button("Open");

    /// <summary>The card's controls answer back only once they have been wired, which is once.</summary>
    private bool _desktopOverlayWired;

    /// <summary>True while the next key press is the new shortcut rather than a shortcut.</summary>
    private bool _capturingShortcut;

    /// <summary>The Dictate shortcut's button, its Clear and its caption, built once like the rest.</summary>
    private readonly Button _dictateShortcut = Ui.Button("");
    private readonly Button _dictateShortcutClear = Ui.Button("Clear");
    private readonly TextBlock _dictateShortcutText = Ui.Text(
        "", Ui.T.Density.TextSmall, Ui.T.TextBrush, FontWeight.Medium, wrap: false);

    /// <summary>What went wrong with the Dictate shortcut.</summary>
    private readonly TextBlock _dictateLine = Ui.Text("", Ui.T.Density.TextTiny, Ui.T.DangerBrush);

    /// <summary>True while the next key press is the new Dictate shortcut.</summary>
    private bool _capturingDictateShortcut;

    private void WireDesktopOverlay()
    {
        if (_desktopOverlayWired)
            return;

        _desktopOverlayWired = true;

        Ui.CardSwitch(_desktopOverlayOn, "Desktop overlay");
        _desktopOverlayShortcut.Content = _desktopOverlayShortcutText;
        _desktopOverlayShortcut.MinWidth = 140;

        _desktopOverlayOn.IsCheckedChanged += (_, _) => DesktopOverlayChanged(
            s => s with { On = _desktopOverlayOn.IsChecked == true });

        _desktopOverlayOpen.Click += (_, _) => _actions.ShowDesktopOverlay();

        // Only one shortcut waits at a time: starting either one gives the other up, so the next
        // press cannot land in the shortcut the moderator has just moved away from.
        _desktopOverlayShortcut.Click += (_, _) =>
        {
            SetCapturingDictateShortcut(false);
            _capturingShortcut = !_capturingShortcut;
            RenderPage();
        };

        _dictateShortcut.Content = _dictateShortcutText;
        _dictateShortcut.MinWidth = 140;
        _dictateShortcut.Click += (_, _) =>
        {
            _capturingShortcut = false;
            SetCapturingDictateShortcut(!_capturingDictateShortcut);
            RenderPage();
        };

        _dictateShortcutClear.Click += (_, _) =>
        {
            DesktopOverlayChanged(s => s with { DictateShortcut = null });
            SetCapturingDictateShortcut(false);
            RenderPage();
        };

        Deactivated += (_, _) => CancelDictateShortcutCapture();
    }

    /// <summary>
    /// Starts or stops waiting for the Dictate shortcut, and tells the application when waiting
    /// begins or ends so it can give the combination back to Windows for that time: pressing the
    /// current one to record it must not also start Dictate.
    /// </summary>
    private void SetCapturingDictateShortcut(bool capturing)
    {
        if (_capturingDictateShortcut == capturing)
            return;

        _capturingDictateShortcut = capturing;
        _actions.SetDictateRecording(capturing);
    }

    /// <summary>Gives up a Dictate shortcut that is still waiting, the way Escape does.</summary>
    private void CancelDictateShortcutCapture()
    {
        if (!_capturingDictateShortcut)
            return;

        SetCapturingDictateShortcut(false);
        RenderPage();
    }

    /// <summary>What the card's controls say right now, handed to the application as one record.</summary>
    private void DesktopOverlayChanged(Func<DesktopOverlaySettings, DesktopOverlaySettings> change)
    {
        if (Quiet)
            return;

        _actions.SetDesktopOverlay(change(_snapshot.DesktopOverlayOrNone.Settings));
    }

    /// <summary>
    /// One key press while the shortcut button is waiting for it. Escape gives up; anything the
    /// client could actually register is saved and the button stops waiting.
    /// </summary>
    /// <remarks>
    /// The press is spelled by <see cref="KeyTokens.Token"/>, the same way the window's own keys
    /// are, so a key combination has one spelling in this client rather than two.
    /// </remarks>
    private void CaptureShortcut(KeyEventArgs e)
    {
        e.Handled = true;

        if (e.Key is Key.Escape)
        {
            _capturingShortcut = false;
            RenderPage();
            return;
        }

        // A press that is only modifiers, or that nothing could be registered for, leaves the
        // button waiting: the moderator is still holding keys down.
        if (TokenFor(e) is not { } token || !DesktopOverlayKeys.CanBeUsed(token))
            return;

        _capturingShortcut = false;
        DesktopOverlayChanged(s => s with { Shortcut = token });
        RenderPage();
    }

    /// <summary>One key press while the Dictate shortcut is waiting for it; the same rules as <see cref="CaptureShortcut"/>.</summary>
    private void CaptureDictateShortcut(KeyEventArgs e)
    {
        e.Handled = true;

        if (e.Key is Key.Escape)
        {
            SetCapturingDictateShortcut(false);
            RenderPage();
            return;
        }

        if (TokenFor(e) is not { } token || !DesktopOverlayKeys.CanBeUsed(token))
            return;

        SetCapturingDictateShortcut(false);
        DesktopOverlayChanged(s => s with { DictateShortcut = token });
        RenderPage();
    }

    /// <summary>
    /// What the Desktop card says right now, put into its controls. Called from the Overlay
    /// page's refresh, which has already stopped the controls answering back, so this one does
    /// not.
    /// </summary>
    private void RefreshDesktopOverlayControls()
    {
        WireDesktopOverlay();

        var desktop = _snapshot.DesktopOverlayOrNone;

        _desktopOverlayOn.IsChecked = desktop.Settings.On;

        _desktopOverlayShortcutText.Text = _capturingShortcut
            ? "Press the keys"
            : KeyTokens.Describe(desktop.Settings.ShortcutOrDefault);

        _dictateShortcutText.Text = _capturingDictateShortcut
            ? "Press the keys"
            : desktop.Settings.DictateShortcutOrNone is { } dictateKeys ? KeyTokens.Describe(dictateKeys) : "Set keys";
        _dictateShortcutClear.IsVisible = desktop.Settings.DictateShortcutOrNone is not null;
        _dictateShortcut.IsEnabled = desktop.Settings.On;
        _dictateShortcutClear.IsEnabled = desktop.Settings.On;

        // Each shortcut has its own line for what is wrong with it.
        var overlayProblem = (desktop with { DictateShortcut = ShortcutState.Off }).Problem;
        _desktopOverlayLine.Text = overlayProblem ?? "";
        _desktopOverlayLine.IsVisible = overlayProblem is not null;

        var dictateProblem = (desktop with { Shortcut = ShortcutState.Off }).Problem;
        _dictateLine.Text = dictateProblem ?? "";
        _dictateLine.IsVisible = dictateProblem is not null;

        _desktopOverlayShortcut.IsEnabled = desktop.Settings.On;
        _desktopOverlayOpen.IsEnabled = desktop.Settings is { On: true } && !desktop.Showing;
    }

    /// <summary>
    /// The card under its header switch: the two shortcuts side by side, Open, and what failed if
    /// anything did. Dictate's shortcut works only while the desktop overlay is on.
    /// </summary>
    private Control DesktopOverlayCard()
    {
        WireDesktopOverlay();

        foreach (var control in new Control[]
                 {
                     _desktopOverlayShortcut,
                     _desktopOverlayLine,
                     _desktopOverlayOpen,
                     _dictateShortcut,
                     _dictateShortcutClear,
                     _dictateLine,
                 })
        {
            DetachFromParent(control);
        }

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    ItemSpacing = 12,
                    LineSpacing = 8,
                    Children =
                    {
                        Ui.Field("Shortcut", _desktopOverlayShortcut),
                        Ui.Field("Dictate shortcut", new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            Children = { _dictateShortcut, _dictateShortcutClear },
                        }),
                    },
                },
                _dictateLine,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { _desktopOverlayOpen, _desktopOverlayLine },
                },
            },
        };
    }

    // The pop-ups on a monitor: their own switch. Built once and kept, like everything else on this
    // page.
    private readonly CheckBox _desktopNotifyOn = new();

    private bool _desktopNotifyWired;

    private DesktopNotifySettings DesktopNotifySettingsNow => _snapshot.DesktopNotifyOrDefault;

    private void WireDesktopNotify()
    {
        if (_desktopNotifyWired)
            return;

        _desktopNotifyWired = true;

        _desktopNotifyOn.Content = Ui.Text("Desktop", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _desktopNotifyOn.Tag = new SwitchMark("Desktop pop-ups");

        _desktopNotifyOn.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetDesktopNotifyOverlay(DesktopNotifySettingsNow with { On = _desktopNotifyOn.IsChecked == true });
        };
    }

    /// <summary>What the card says right now, put into the control it keeps.</summary>
    private void RefreshDesktopNotifyControls()
    {
        WireDesktopNotify();

        _desktopNotifyOn.IsChecked = DesktopNotifySettingsNow.On;
    }
}
