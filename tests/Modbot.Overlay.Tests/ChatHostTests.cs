using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Modbot.Companion.Chat;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.Interaction;
using Modbot.Overlay.Tests.OpenVr.StandIn;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests;

/// <summary>
/// The chat panel's host: the bar with the lock and the hand in edit mode, the X that puts it away,
/// the resize corner, the typing dots, the error line and the long answer that scrolls.
/// </summary>
public class ChatHostTests
{
    private const int Size = ChatHost.DesignPixels;

    private sealed class FakeSurface : IOverlaySurface
    {
        public int Width => Size;

        public int Height => Size;

        public nint TextureHandle => 1;

        public ReadOnlyMemory<byte> Pixels => ReadOnlyMemory<byte>.Empty;

        public void Upload(ReadOnlySpan<byte> bgra)
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Attached, with a keyboard that remembers what it was shown with and hands out what a test types.</summary>
    private sealed class TypingRuntime : StandInOverlayRuntime, IOverlayKeyboard
    {
        public List<(string Text, int Longest)> Shown { get; } = [];

        public string? Typed { get; set; }

        public bool CanType => true;

        public bool ShowKeyboard(string text, int longest = IOverlayKeyboard.LongestName)
        {
            Shown.Add((text, longest));
            return true;
        }

        public string? TakeTyped()
        {
            var typed = Typed;
            Typed = null;
            return typed;
        }

        public void HearKeyboard()
        {
        }
    }

    private static ChatScreen Said(params ChatLine[] lines) => new(lines);

    private static ChatScreen WithMic()
        => new([new ChatLine(true, "Hello", ChatLineState.Done)], new ChatMicScreen(DictateState.Idle));

    private static (ChatHost Host, TypingRuntime Runtime, List<string> Sent) BuildTyping(ChatScreen? screen = null)
    {
        var runtime = new TypingRuntime();
        var host = new ChatHost(runtime, new FakeSurface(), new AvaloniaFrameRenderer(Size, Size));
        var sent = new List<string>();
        host.TextSent += sent.Add;
        runtime.Start();
        host.Start();
        host.Show(screen ?? WithMic());
        return (host, runtime, sent);
    }

    private static void PressBox(ChatHost host, StandInOverlayRuntime runtime, double at)
        => Press(host, runtime, Find(host, t => t is OverlayTarget.ChatBox)!.Value, at);

    private static void PressSend(ChatHost host, StandInOverlayRuntime runtime, double at)
        => Press(host, runtime, Find(host, t => t is OverlayTarget.ChatSend)!.Value, at);

    /// <summary>Taps the box, then has the keyboard say Done with <paramref name="words"/>.</summary>
    private static void Type(ChatHost host, TypingRuntime runtime, string words, double at)
    {
        PressBox(host, runtime, at);
        runtime.Typed = words;
        host.Poll();
    }

    private static (ChatHost Host, StandInOverlayRuntime Runtime) Build(ChatScreen? screen = null)
    {
        var runtime = new StandInOverlayRuntime();
        var host = new ChatHost(runtime, new FakeSurface(), new AvaloniaFrameRenderer(Size, Size));
        runtime.Start();
        host.Start();
        host.Show(screen ?? Said(new ChatLine(true, "Hello", ChatLineState.Done)));
        return (host, runtime);
    }

    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>The middle of what is drawn at a target, as fractions across and down, or null when nothing is.</summary>
    private static (float Across, float Down)? Find(ChatHost host, Func<OverlayTarget?, bool> wanted)
    {
        var hits = new List<(float Across, float Down)>();
        for (var y = 0; y < 128; y++)
        {
            for (var x = 0; x < 128; x++)
            {
                var (across, down) = ((x + 0.5f) / 128f, (y + 0.5f) / 128f);
                if (wanted(host.TargetAt(across, down)))
                    hits.Add((across, down));
            }
        }

        return hits.Count == 0 ? null : (hits.Average(h => h.Across), hits.Average(h => h.Down));
    }

    /// <summary>Points at a spot on the panel, then clicks it.</summary>
    private static void Press(ChatHost host, StandInOverlayRuntime runtime, (float Across, float Down) spot, double at)
    {
        var centre = host.Placement.Offset;
        var side = host.Placement.Side;
        var target = new Vector3(
            centre.X + ((spot.Across - 0.5f) * side),
            centre.Y - ((spot.Down - 0.5f) * side),
            centre.Z);
        var aim = Hands.AimingAt(Vector3.Zero, target);

        runtime.Tracking = Hands.RightOnly(Hands.Hand(aim));
        host.PollInput(At(at));
        runtime.Tracking = Hands.RightOnly(Hands.Hand(aim, click: true));
        host.PollInput(At(at + 0.5));
    }

    [Fact]
    public void ThePanelStartsPutAwayAndComesUpWhenShown()
    {
        AvaloniaTestHost.Run(() =>
        {
            var runtime = new StandInOverlayRuntime();
            using var host = new ChatHost(runtime, new FakeSurface(), new AvaloniaFrameRenderer(Size, Size));

            Assert.True(host.Hidden);

            host.Show(ChatScreen.Empty);

            Assert.False(host.Hidden);
        });
    }

    [Fact]
    public void TheBarHasTheLockThenTheHandUnderTheBoxInEditMode()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _) = Build();
            using var chat = host;
            host.EditMode = true;

            var padlock = Find(host, t => t is OverlayTarget.Lock);
            var hand = Find(host, t => t is OverlayTarget.ClickThrough);
            var close = Find(host, t => t is OverlayTarget.CloseChat);

            Assert.NotNull(padlock);
            Assert.NotNull(hand);
            Assert.NotNull(close);
            Assert.True(padlock.Value.Across < hand.Value.Across, "Lock, then the hand.");
            Assert.True(padlock.Value.Down > close.Value.Down, "The bar is under the box.");
        });
    }

    [Fact]
    public void ThePadlockLocksThePanelAndSavesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var chat = host;
            host.EditMode = true;
            var saved = new List<OverlayPlacement>();
            host.PlacementChanged += saved.Add;

            Press(host, runtime, Find(host, t => t is OverlayTarget.Lock)!.Value, at: 0);

            Assert.True(host.Placement.Locked);
            Assert.True(saved[^1].Locked);
        });
    }

    [Fact]
    public void TheHandLetsRaysThroughAndSavesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var chat = host;
            host.EditMode = true;
            var saved = new List<OverlayPlacement>();
            host.PlacementChanged += saved.Add;

            Press(host, runtime, Find(host, t => t is OverlayTarget.ClickThrough)!.Value, at: 0);

            Assert.True(host.Placement.ClickThrough);
            Assert.True(saved[^1].ClickThrough);
        });
    }

    [Fact]
    public void TheXRaisesClosedAndPutsThePanelAway()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var chat = host;
            var closed = 0;
            host.Closed += () => closed++;

            // Edit mode is off: the X works all the same.
            Press(host, runtime, Find(host, t => t is OverlayTarget.CloseChat)!.Value, at: 0);

            Assert.Equal(1, closed);
            Assert.True(host.Hidden);
        });
    }

    [Fact]
    public void ThePanelHasTheMicrophoneButtonOnlyWhenItsScreenCarriesOne()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (without, _) = Build();
            using var plain = without;
            var (with, _) = Build(new ChatScreen([new ChatLine(true, "Hello", ChatLineState.Done)], new ChatMicScreen(DictateState.Idle)));
            using var mic = with;

            Assert.Null(Find(without, t => t is OverlayTarget.ChatMic));
            Assert.NotNull(Find(with, t => t is OverlayTarget.ChatMic));
        });
    }

    [Fact]
    public void ATapOnTheMicrophoneButtonRaisesMicTappedAndKeepsThePanelUp()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(new ChatScreen([new ChatLine(true, "Hello", ChatLineState.Done)], new ChatMicScreen(DictateState.Idle)));
            using var chat = host;
            var taps = 0;
            host.MicTapped += () => taps++;

            Press(host, runtime, Find(host, t => t is OverlayTarget.ChatMic)!.Value, at: 0);

            Assert.Equal(1, taps);
            Assert.False(host.Hidden);
        });
    }

    [Fact]
    public void WithTheHandOnTheMicrophoneAndTheXDoNotAnswerUntilItIsOff()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(new ChatScreen([new ChatLine(true, "Hello", ChatLineState.Done)], new ChatMicScreen(DictateState.Idle)));
            using var chat = host;
            host.Place(host.Placement with { ClickThrough = true });
            var taps = 0;
            var closed = 0;
            host.MicTapped += () => taps++;
            host.Closed += () => closed++;

            Press(host, runtime, Find(host, t => t is OverlayTarget.ChatMic)!.Value, at: 0);
            Press(host, runtime, Find(host, t => t is OverlayTarget.CloseChat)!.Value, at: 2);

            Assert.Equal(0, taps);
            Assert.Equal(0, closed);
            Assert.False(host.Hidden);

            host.Place(host.Placement with { ClickThrough = false });
            Press(host, runtime, Find(host, t => t is OverlayTarget.ChatMic)!.Value, at: 4);
            Press(host, runtime, Find(host, t => t is OverlayTarget.CloseChat)!.Value, at: 6);

            Assert.Equal(1, taps);
            Assert.Equal(1, closed);
            Assert.True(host.Hidden);
        });
    }

    [Fact]
    public void ThereIsATextBoxAndSendOnlyWithAKeyboardAndAMicrophone()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (noKeyboard, _) = Build(WithMic());
            using var first = noKeyboard;
            var (noMic, _, _) = BuildTyping(Said(new ChatLine(true, "Hello", ChatLineState.Done)));
            using var second = noMic;
            var (both, _, _) = BuildTyping();
            using var third = both;

            Assert.Null(Find(noKeyboard, t => t is OverlayTarget.ChatBox or OverlayTarget.ChatSend));
            Assert.NotNull(Find(noKeyboard, t => t is OverlayTarget.ChatMic));
            Assert.Null(Find(noMic, t => t is OverlayTarget.ChatBox or OverlayTarget.ChatSend));
            Assert.NotNull(Find(both, t => t is OverlayTarget.ChatBox));
            Assert.NotNull(Find(both, t => t is OverlayTarget.ChatSend));
            Assert.NotNull(Find(both, t => t is OverlayTarget.ChatMic));
        });
    }

    [Fact]
    public void DoneOnlyFillsTheBoxAndSendSendsItOnceAndEmptiesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping();
            using var chat = host;

            Type(host, runtime, "  Who is here?  ", at: 0);

            Assert.Equal((string.Empty, 4000), Assert.Single(runtime.Shown));
            Assert.Empty(sent);

            PressSend(host, runtime, at: 2);
            PressSend(host, runtime, at: 4);

            Assert.Equal("Who is here?", Assert.Single(sent));

            // The keyboard comes up with what the box holds, which is nothing now.
            PressBox(host, runtime, at: 6);

            Assert.Equal(string.Empty, runtime.Shown[^1].Text);
        });
    }

    [Fact]
    public void ABlankTextBoxSendsNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping();
            using var chat = host;

            PressSend(host, runtime, at: 0);
            Type(host, runtime, "   ", at: 2);
            PressSend(host, runtime, at: 4);

            Assert.Empty(sent);
        });
    }

    [Fact]
    public void TwoChatsNeverShareTypedWords()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (one, first, sentByOne) = BuildTyping();
            using var chatOne = one;
            var (two, second, sentByTwo) = BuildTyping();
            using var chatTwo = two;

            Type(one, first, "for the first chat", at: 0);
            two.Poll();
            PressSend(two, second, at: 2);
            PressBox(two, second, at: 4);
            PressSend(one, first, at: 6);

            Assert.Equal(string.Empty, second.Shown[^1].Text);
            Assert.Empty(sentByTwo);
            Assert.Equal("for the first chat", Assert.Single(sentByOne));
        });
    }

    [Fact]
    public void DoneAfterThePanelIsPutAwayIsDroppedAndTheBoxKeepsItsWords()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping();
            using var chat = host;
            Type(host, runtime, "kept", at: 0);

            PressBox(host, runtime, at: 2);
            host.Hide();
            runtime.Typed = "too late";
            host.Poll();
            host.Show(WithMic());
            PressSend(host, runtime, at: 4);

            Assert.Equal("kept", Assert.Single(sent));
        });
    }

    [Fact]
    public void DoneNobodyAskedForIsDropped()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping();
            using var chat = host;

            runtime.Typed = "not asked for";
            host.Poll();
            PressSend(host, runtime, at: 0);

            Assert.Null(runtime.Typed);
            Assert.Empty(sent);
        });
    }

    [Fact]
    public void WithTheHandOnTheTextBoxAndSendDoNotAnswer()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping();
            using var chat = host;
            Type(host, runtime, "waiting", at: 0);
            host.Place(host.Placement with { ClickThrough = true });

            PressBox(host, runtime, at: 2);
            PressSend(host, runtime, at: 4);

            Assert.Single(runtime.Shown);
            Assert.Empty(sent);
        });
    }

    [Fact]
    public void AScreenLooksDifferentWhenItsMicrophoneButtonDoes()
    {
        var lines = new[] { new ChatLine(true, "Hello", ChatLineState.Done) };
        var idle = new ChatScreen(lines, new ChatMicScreen(DictateState.Idle));

        Assert.True(idle.LooksTheSameAs(new ChatScreen(lines, new ChatMicScreen(DictateState.Idle))));
        Assert.False(idle.LooksTheSameAs(new ChatScreen(lines, new ChatMicScreen(DictateState.Listening, Level: 3))));
        Assert.False(idle.LooksTheSameAs(new ChatScreen(lines)));
    }

    [Fact]
    public void AChatMicrophoneButtonSaysStartingAndMovesWhileItStarts()
    {
        var starting = new ChatMicScreen(DictateState.Starting);

        Assert.Equal("Starting", starting.Label);
        Assert.True(starting.Moves);
    }

    [Fact]
    public void TheResizeCornerIsThereInEditModeOnly()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _) = Build();
            using var chat = host;

            Assert.Null(Find(host, t => t is OverlayTarget.ResizeCorner));

            host.EditMode = true;

            Assert.NotNull(Find(host, t => t is OverlayTarget.ResizeCorner));
        });
    }

    private static List<Color> DotColours(int frame)
        => [.. ChatView.Build(Said(new ChatLine(false, string.Empty, ChatLineState.Typing)), 0, frame, OverlayLook.Headset)
            .GetLogicalDescendants()
            .OfType<Ellipse>()
            .Select(dot => ((ISolidColorBrush)dot.Fill!).Color)];

    [Fact]
    public void TheTypingDotsMoveFromFrameToFrame()
    {
        AvaloniaTestHost.Run(() =>
        {
            var first = DotColours(0);
            var later = DotColours(2);

            Assert.Equal(3, first.Count);
            Assert.NotEqual(first, later);

            // A round later the animation is where it began.
            Assert.Equal(first, DotColours(ChatView.Frames));
        });
    }

    [Fact]
    public void AnErrorShowsAsItsOwnLine()
    {
        AvaloniaTestHost.Run(() =>
        {
            const string Problem = "The AI could not be reached.";
            var root = ChatView.Build(Said(new ChatLine(false, Problem, ChatLineState.Error)), 0, 0, OverlayLook.Headset);

            var line = root.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == Problem);

            Assert.Equal(((ISolidColorBrush)OverlayLook.Headset.Tokens.DangerBrush).Color, ((ISolidColorBrush)line.Foreground!).Color);
        });
    }

    [Fact]
    public void ALongAnswerCanBeScrolled()
    {
        AvaloniaTestHost.Run(() =>
        {
            var answer = string.Join(' ', Enumerable.Repeat("word", 400));
            var root = ChatView.Build(Said(new ChatLine(false, answer, ChatLineState.Done)), 0, 0, OverlayLook.Headset);
            root.Measure(new Size(Size, 200));
            root.Arrange(new Rect(0, 0, Size, 200));

            // The list is internal to the overlay, so it is found by name and asked how far it can go.
            var list = root.GetLogicalDescendants().Single(c => c.GetType().Name == "ScrollingList");
            var most = (double)list.GetType().GetProperty("MaxOffset")!.GetValue(list)!;

            Assert.True(most > 0, "An answer taller than the box scrolls.");
        });
    }

    private static ChatScreen WithDraft(ListeningSessionState state, string text = "Someone asked for a quieter bell.")
        => new([], Draft: new ChatDraftScreen(state, "A quieter bell", text));

    [Fact]
    public void ADraftHasSendChangeAndDrop()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, _) = BuildTyping(WithDraft(ListeningSessionState.Draft));
            using var chat = host;
            var sends = 0;
            var drops = 0;
            host.DraftSendTapped += () => sends++;
            host.DraftDropTapped += () => drops++;

            Press(host, runtime, Find(host, t => t is OverlayTarget.DraftSend)!.Value, at: 0);
            Press(host, runtime, Find(host, t => t is OverlayTarget.DraftDrop)!.Value, at: 2);

            Assert.NotNull(Find(host, t => t is OverlayTarget.DraftChange));
            Assert.Equal((1, 1), (sends, drops));
        });
    }

    [Fact]
    public void ChangePutsTheKeyboardUpOnTheDraftAndDoneReplacesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime, sent) = BuildTyping(WithDraft(ListeningSessionState.Draft));
            using var chat = host;
            var typed = new List<string>();
            host.DraftTyped += typed.Add;

            Press(host, runtime, Find(host, t => t is OverlayTarget.DraftChange)!.Value, at: 0);
            runtime.Typed = "Make the bell quieter.";
            host.Poll();

            Assert.Equal([("Someone asked for a quieter bell.", ChatDraftScreen.LongestChange)], runtime.Shown);
            Assert.Equal(["Make the bell quieter."], typed);
            Assert.Empty(sent);
        });
    }

    [Fact]
    public void ChangeIsNotOfferedForADraftTooLongForTheKeyboard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _, _) = BuildTyping(WithDraft(ListeningSessionState.Draft, new string('a', ChatDraftScreen.LongestChange + 1)));
            using var chat = host;

            Assert.Null(Find(host, t => t is OverlayTarget.DraftChange));
            Assert.NotNull(Find(host, t => t is OverlayTarget.DraftSend));
        });
    }

    [Fact]
    public void ChangeStaysForALongDraftWhereThereIsNoKeyboard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _) = Build(WithDraft(ListeningSessionState.Draft, new string('a', ChatDraftScreen.LongestChange + 1)));
            using var chat = host;

            Assert.NotNull(Find(host, t => t is OverlayTarget.DraftChange));
        });
    }

    [Theory]
    [InlineData(ListeningSessionState.Writing, true)]
    [InlineData(ListeningSessionState.Sending, false)]
    public void OnlyWhatCanBeDoneIsOffered(ListeningSessionState state, bool drop)
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _) = Build(WithDraft(state));
            using var chat = host;

            Assert.Null(Find(host, t => t is OverlayTarget.DraftSend));
            Assert.Null(Find(host, t => t is OverlayTarget.DraftChange));
            Assert.Equal(drop, Find(host, t => t is OverlayTarget.DraftDrop) is not null);
        });
    }
}
