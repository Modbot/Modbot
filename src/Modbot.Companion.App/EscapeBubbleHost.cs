using Avalonia;
using Avalonia.Threading;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// Keeps Modbot's bubble in VRChat's HUD row, or on the spot a hand left it, while the desktop
/// overlay is switched on: shown when VRChat's window is there (or edit mode is on), gone when it
/// is not, never a window left behind.
/// </summary>
/// <remarks>
/// <para><strong>What decides is <see cref="EscapeBubblePlan"/></strong>, which is plain code with
/// tests. This only asks <c>VRChatWindow.cs</c> where VRChat is, about eight times a second (every 120 ms, so a resize catches up quickly), and carries
/// the answer out on an <see cref="EscapeBubbleWindow"/>.</para>
/// <para><strong>It never takes the keyboard.</strong> The window is shown without being
/// activated, and a click on the eye is the same action as the shortcut (the owner's
/// <c>toggle</c>), so the overlay opens and closes by the one piece of code that already does.</para>
/// <para><strong>Following VRChat saves nothing.</strong> Only a hand's drag saves a spot, and a
/// spot that is on no screen now is left alone: the bubble takes its place in the row instead. A
/// window that would reach off the saved spot's screen is shown inside it (<see cref="ShownAt"/>).</para>
/// <para><strong>Sizes.</strong> VRChat's rectangle and the bubble's position are in desktop pixels;
/// the bubble window's own sizes are in a screen's pixels over its scale. So the sizes are asked of
/// the metrics at the scale divided by the scale of the screen the bubble lands on, which makes the
/// bubble the size of the bubbles beside it on a screen that is not at 100%.</para>
/// </remarks>
internal sealed class EscapeBubbleHost
{
    private readonly Func<bool> _overlayVisible;
    private readonly Action _toggle;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private EscapeBubbleWindow? _window;
    private (EscapeBubblePlan Plan, PixelPoint At, double Scaling, PixelRect? FitIn, Size Size)? _drawn;
    private DesktopBubbleSettings _settings = DesktopBubbleSettings.Default;
    private ButtonScreen? _dictate;
    private bool _editMode;
    private bool _closing;
    private nint _vrchat;
    private string _shortcut = DesktopOverlaySettings.DefaultShortcut;
    private bool _on;
    private bool _buttonShown = true;

    /// <param name="overlayVisible">Whether the desktop overlay's window is up now.</param>
    /// <param name="toggle">What the shortcut does: opens the overlay, or closes it.</param>
    public EscapeBubbleHost(Func<bool> overlayVisible, Action toggle)
    {
        _overlayVisible = overlayVisible ?? throw new ArgumentNullException(nameof(overlayVisible));
        _toggle = toggle ?? throw new ArgumentNullException(nameof(toggle));
        _watch.Tick += (_, _) => RefreshSafely();
    }

    /// <summary>Whether the last tick failed, so a failure that repeats is logged once, not eight times a second.</summary>
    private bool _failing;

    /// <summary>
    /// One tick of the watch. A failure from a Windows call or from showing the window is logged
    /// once and the watch carries on: a bubble is never worth taking the client down for.
    /// </summary>
    private void RefreshSafely()
    {
        try
        {
            Refresh();
            _failing = false;
        }
        catch (Exception ex)
        {
            if (!_failing)
                Serilog.Log.Warning(ex, "The escape bubble could not be updated ({Reason}); the client carries on", ex.Message);

            _failing = true;
        }
    }

    /// <summary>Whether a bubble is on screen now.</summary>
    public bool Showing => _window is not null;

    /// <summary>The bubble has just come on screen, so a preview of one can go.</summary>
    public event Action? Appeared;

    /// <summary>The desktop overlay is on: look for VRChat from now on.</summary>
    public void Start(string shortcut, bool buttonShown)
    {
        _on = true;
        _shortcut = shortcut;
        _buttonShown = buttonShown;
        _watch.Start();
        Refresh();
    }

    /// <summary>A hand changed the bubble's spot, lock or hand: the settings with it, to be saved.</summary>
    public event Action<DesktopBubbleSettings>? SettingsChanged;

    /// <summary>Dictate's bubble was clicked.</summary>
    public event Action? DictateClicked;

    /// <summary>The bubble's saved spot, lock and hand.</summary>
    public void SetSettings(DesktopBubbleSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        Refresh();
    }

    /// <summary>Edit mode was switched: the lock and the hand come or go, and the bubble with them where there is no VRChat.</summary>
    public void SetEditMode(bool on)
    {
        if (_editMode == on)
            return;

        _editMode = on;
        Refresh();
    }

    /// <summary>What Dictate's bubble shows; null while Dictate is not offered, which takes it away.</summary>
    public void SetDictate(ButtonScreen? card)
    {
        _dictate = card;
        _window?.SetDictate(card);
    }

    /// <summary>The "Show Modbot button" switch was changed: the bubble goes or comes back at once.</summary>
    public void SetButtonShown(bool buttonShown)
    {
        if (_buttonShown == buttonShown)
            return;

        _buttonShown = buttonShown;
        Refresh();
    }

    /// <summary>The overlay's shortcut was changed: the bubble says the new one.</summary>
    public void SetShortcut(string shortcut)
    {
        if (_shortcut == shortcut)
            return;

        _shortcut = shortcut;
        Refresh();
    }

    /// <summary>The desktop overlay is off: no more looking, and no bubble.</summary>
    public void Stop()
    {
        _on = false;
        _watch.Stop();
        Refresh();
    }

    /// <summary>Looks at VRChat's window and puts the bubble as it should be, or takes it away.</summary>
    public void Refresh()
    {
        var look = _on ? VRChatWindow.Look(_vrchat) : default;
        _vrchat = look.Handle;

        var plan = EscapeBubblePlan.For(
            _on, _overlayVisible(), look.Window, look.Left, look.Top, _shortcut, _buttonShown, _editMode);

        if (plan is null)
        {
            Close();
            return;
        }

        var appeared = _window is null;
        var window = _window ??= Build();

        window.Apply(_settings, _editMode);
        window.SetDictate(_dictate);

        PixelPoint? saved = _settings.Placed is { } placed ? new PixelPoint(placed.Left, placed.Top) : null;
        var savedScreen = saved is { } spot ? window.Screens.ScreenFromPoint(spot) : null;
        var at = savedScreen is not null && saved is { } kept ? kept : new PixelPoint(plan.ScreenX, plan.ScreenY);
        var screen = savedScreen ?? window.Screens.ScreenFromPoint(at) ?? window.Screens.Primary;
        var scaling = screen is { Scaling: > 0 } ? screen.Scaling : 1;

        // Only a saved spot is fitted inside its screen; the place in VRChat's row is VRChat's to decide.
        var fitIn = savedScreen?.WorkingArea;

        // A window a hand is holding is not touched: it is placed again once it is let go.
        if (window.IsDragging)
        {
            _drawn = null;
        }
        else if (appeared || _drawn != (plan, at, scaling, fitIn, new Size(window.Width, window.Height)))
        {
            window.Apply(new EscapeBubbleMetrics(plan.Metrics.Scale / scaling));
            window.SetLabel(plan.Label);
            window.SetLit(plan.Lit);

            var size = new Size(window.Width, window.Height);
            window.PlaceAt(fitIn is { } area ? ShownAt(at, size, scaling, area) : at);
            _drawn = (plan, at, scaling, fitIn, size);
        }

        if (appeared)
        {
            window.Show();
            Appeared?.Invoke();
        }
    }

    /// <summary>
    /// Where a window of this size is shown for a saved spot: on it, or moved only as far as it needs
    /// to be wholly inside the screen's work area. Worked out from the saved spot every time and never
    /// saved, so a window that gets smaller again goes back to the spot.
    /// </summary>
    internal static PixelPoint ShownAt(PixelPoint saved, Size size, double scaling, PixelRect workArea)
    {
        var box = new ScreenBox(
            saved.X,
            saved.Y,
            (int)Math.Round(size.Width * scaling),
            (int)Math.Round(size.Height * scaling));
        var (x, y) = KeepOnScreen.Inside(box, WindowSnap.Box(workArea));
        return new PixelPoint(x, y);
    }

    private EscapeBubbleWindow Build()
    {
        var window = new EscapeBubbleWindow();
        window.Clicked += () =>
        {
            _toggle();
            Refresh();
        };
        window.DictateClicked += () => DictateClicked?.Invoke();
        window.SwitchesChanged += settings =>
        {
            _settings = settings;
            window.Apply(settings, _editMode);
            SettingsChanged?.Invoke(settings);

            // A drag that ends because the window is being taken away brings no new one up.
            if (!_closing)
                Refresh();
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
                _drawn = null;
            }
        };

        return window;
    }

    private void Close()
    {
        if (_closing || _window is not { } window)
            return;

        _closing = true;

        try
        {
            window.LetGo();
            _window = null;
            _drawn = null;
            window.Close();
        }
        finally
        {
            _closing = false;
        }
    }
}
