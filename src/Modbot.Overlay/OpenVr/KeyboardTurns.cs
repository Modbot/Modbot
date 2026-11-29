namespace Modbot.Overlay.OpenVr;

/// <summary>A panel that can put SteamVR's keyboard up, as <see cref="KeyboardTurns"/> sees it.</summary>
public interface IKeyboardPanel
{
    /// <summary>
    /// Takes the events waiting for this panel. For a Done among them it asks
    /// <see cref="KeyboardTurns.TakeDone"/>, and reads the keyboard's text there and then if told
    /// the Done is its own.
    /// </summary>
    void HearKeyboard();

    /// <summary>Drops text heard on this panel and not yet asked for.</summary>
    void ForgetTyped();
}

/// <summary>
/// Whose SteamVR keyboard it is. Taken to be one keyboard with one store of text for every panel:
/// reading it takes no overlay, so a Done read late reads whatever the keyboard holds by then. So
/// only the keyboard put up last is listened to, and every Done already waiting is read before
/// another keyboard goes up.
/// </summary>
/// <remarks>
/// UI thread only, like every poll and tap of the panels: both of the client's loops are
/// <c>DispatcherTimer</c>s, so nothing here is locked.
/// </remarks>
public sealed class KeyboardTurns
{
    private readonly List<IKeyboardPanel> _panels = [];

    /// <summary>The panel whose keyboard went up last and has not said Done, or null.</summary>
    private IKeyboardPanel? _latest;

    /// <summary>A panel that is attached and can type.</summary>
    public void Join(IKeyboardPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);

        if (!_panels.Contains(panel))
            _panels.Add(panel);
    }

    /// <summary>A panel that is gone. It is not asked again, and a keyboard it put up is nobody's.</summary>
    public void Leave(IKeyboardPanel panel)
    {
        _panels.Remove(panel);

        if (ReferenceEquals(_latest, panel))
            _latest = null;
    }

    /// <summary>
    /// Puts a keyboard up for <paramref name="panel"/> through <paramref name="show"/>. False when
    /// it was refused, which leaves whose keyboard it is as it was.
    /// </summary>
    public bool Open(IKeyboardPanel panel, Func<bool> show)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(show);

        // While the keyboard still holds the text each waiting Done was said about.
        foreach (var each in _panels.ToArray())
            each.HearKeyboard();

        if (!show())
            return false;

        // Nobody's while this panel is heard again: a Done already waiting was pressed before this
        // keyboard was up. What the panel still holds was typed for what it asked about before.
        _latest = null;
        panel.HearKeyboard();
        panel.ForgetTyped();
        _latest = panel;
        return true;
    }

    /// <summary>
    /// Whether a Done heard by <paramref name="panel"/> is from the keyboard put up last. True once
    /// for each keyboard; any other Done is to be dropped.
    /// </summary>
    public bool TakeDone(IKeyboardPanel panel)
    {
        if (_latest is null || !ReferenceEquals(_latest, panel))
            return false;

        _latest = null;
        return true;
    }
}
