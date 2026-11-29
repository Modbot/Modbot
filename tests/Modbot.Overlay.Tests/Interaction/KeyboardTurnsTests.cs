using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.Interaction;

/// <summary>
/// Several panels and one SteamVR keyboard whose text can be read by any of them: what is typed
/// reaches only the panel, and the opening, it was typed for.
/// </summary>
public class KeyboardTurnsTests
{
    /// <summary>SteamVR as the worst case has it: one keyboard, one store of text for everybody.</summary>
    private sealed class Keyboard
    {
        public KeyboardTurns Turns { get; } = new();

        public string Text { get; set; } = string.Empty;
    }

    private sealed class Panel : IKeyboardPanel
    {
        private readonly Keyboard _keyboard;
        private int _waiting;

        public Panel(Keyboard keyboard)
        {
            _keyboard = keyboard;
            keyboard.Turns.Join(this);
        }

        public string? Typed { get; private set; }

        /// <summary>SteamVR queues a Done for this panel.</summary>
        public void QueueDone() => _waiting++;

        public bool Open(string text, bool refused = false) => _keyboard.Turns.Open(this, () =>
        {
            if (refused)
                return false;

            _keyboard.Text = text;
            return true;
        });

        public void HearKeyboard()
        {
            for (; _waiting > 0; _waiting--)
            {
                if (_keyboard.Turns.TakeDone(this))
                    Typed = _keyboard.Text;
            }
        }

        public void ForgetTyped() => Typed = null;
    }

    [Fact]
    public void ADoneWaitingWhenAnotherPanelOpensIsReadBeforeTheTextChanges()
    {
        var keyboard = new Keyboard();
        var headsUp = new Panel(keyboard);
        var chat = new Panel(keyboard);

        headsUp.Open(string.Empty);
        keyboard.Text = "for the heads-up";
        headsUp.QueueDone();
        chat.Open("for the chat");
        headsUp.HearKeyboard();
        chat.HearKeyboard();

        Assert.Equal("for the heads-up", headsUp.Typed);
        Assert.Null(chat.Typed);
    }

    [Fact]
    public void AStaleDoneAfterAnotherPanelOpenedIsDropped()
    {
        var keyboard = new Keyboard();
        var headsUp = new Panel(keyboard);
        var chat = new Panel(keyboard);

        headsUp.Open(string.Empty);
        chat.Open("for the chat");

        // It arrives late, with the chat's words in the keyboard.
        headsUp.QueueDone();
        headsUp.HearKeyboard();

        Assert.Null(headsUp.Typed);

        chat.QueueDone();
        chat.HearKeyboard();

        Assert.Equal("for the chat", chat.Typed);
    }

    [Fact]
    public void TheSamePanelOpeningTwiceStillGetsTheSecondText()
    {
        var keyboard = new Keyboard();
        var panel = new Panel(keyboard);

        panel.Open(string.Empty);
        keyboard.Text = "first";
        panel.QueueDone();

        // Tapped again before the first Done was read: what it held was for the first opening.
        panel.Open(string.Empty);

        Assert.Null(panel.Typed);

        keyboard.Text = "second";
        panel.QueueDone();
        panel.HearKeyboard();

        Assert.Equal("second", panel.Typed);
    }

    [Fact]
    public void ADoneQueuedWhileTheSamePanelsKeyboardGoesUpIsDropped()
    {
        var keyboard = new Keyboard();
        var panel = new Panel(keyboard);
        panel.Open(string.Empty);

        keyboard.Turns.Open(panel, () =>
        {
            panel.QueueDone();
            keyboard.Text = "put in the box";
            return true;
        });

        Assert.Null(panel.Typed);

        keyboard.Text = "second";
        panel.QueueDone();
        panel.HearKeyboard();

        Assert.Equal("second", panel.Typed);
    }

    [Fact]
    public void ARefusedKeyboardLeavesItWithThePanelThatHasIt()
    {
        var keyboard = new Keyboard();
        var headsUp = new Panel(keyboard);
        var chat = new Panel(keyboard);

        headsUp.Open(string.Empty);

        Assert.False(chat.Open("chat", refused: true));

        keyboard.Text = "for the heads-up";
        chat.QueueDone();
        chat.HearKeyboard();
        headsUp.QueueDone();
        headsUp.HearKeyboard();

        Assert.Null(chat.Typed);
        Assert.Equal("for the heads-up", headsUp.Typed);
    }

    [Fact]
    public void APanelThatLeftHearsNothing()
    {
        var keyboard = new Keyboard();
        var panel = new Panel(keyboard);
        panel.Open("words");

        keyboard.Turns.Leave(panel);
        panel.QueueDone();
        panel.HearKeyboard();

        Assert.Null(panel.Typed);
    }
}
