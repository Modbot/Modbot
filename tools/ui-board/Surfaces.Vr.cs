using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modbot.Companion.Overlay;
using Modbot.Overlay;
using Modbot.Overlay.Views;

namespace Modbot.UiBoard;

internal static partial class Surfaces
{
    /// <summary>The chat panel is drawn at twice its layout size, so its words are as sharp as in the headset.</summary>
    private const int ChatDrawScale = 2;

    /// <summary>Adds what draws the VR (SteamVR) tiles of <see cref="Names"/>: each one at the headset panel's own texture size.</summary>
    private static void AddVr(Dictionary<string, Func<RenderTargetBitmap>> draws, Dictionary<string, Func<RenderTargetBitmap>> states)
    {
        // Each surface in both colour sets: the tile id ends "-vr" for Modbot colours, "-vr-vrchat" for VRChat colours.
        void Both(string id, Func<OverlayLook, RenderTargetBitmap> draw)
        {
            draws[id + "-vr"] = () => draw(Looks.Headset);
            draws[id + "-vr-vrchat"] = () => draw(Looks.VRChat);
        }

        // One switch position of a surface, in both colour sets: "<switch id>/<position id>" under the tile's id.
        void StateBoth(string id, string at, Func<OverlayLook, RenderTargetBitmap> draw)
        {
            states[$"{id}-vr/{at}"] = () => draw(Looks.Headset);
            states[$"{id}-vr-vrchat/{at}"] = () => draw(Looks.VRChat);
        }

        // AI Chat is on in the made-up state, so the panel carries its Dictate button, as OverlayHost.SetDictate gives it.
        var ready = ButtonScreen.Shown with { Dictate = DictateState.Idle };

        Func<OverlayLook, RenderTargetBitmap> OverlayDraw(OverlayScreen screen)
            => look => Drawing.Draw(HeadsetPanel(screen with { Dictate = ready }, look), OverlayHost.DefaultResolution, OverlayHost.DefaultResolution);

        void Overlay(string id, OverlayScreen screen) => Both(id, OverlayDraw(screen));

        Overlay("overlay-instance", Samples.Roster());

        foreach (var (position, screen) in Samples.OverlayStates())
            StateBoth("overlay-instance", position, OverlayDraw(screen));

        Overlay("overlay-rules", Samples.Rules());
        Overlay("overlay-rule", Samples.Rule());
        Overlay("overlay-rule-long", Samples.LongRule());
        Overlay("overlay-choices", Samples.RosterWithChoices());
        Overlay("overlay-find-empty", Samples.FindEmpty());
        Overlay("overlay-find-typing", Samples.FindTyping());
        Overlay("overlay-find-matches", Samples.FindMatches());
        Overlay("overlay-find-none", Samples.FindNone());
        Overlay("overlay-two-instances", Samples.RosterTwoInstances());
        Overlay("overlay-four-instances", Samples.RosterFourInstances());
        Overlay("overlay-standing", Samples.StandingTab());

        Func<OverlayLook, RenderTargetBitmap> ButtonDraw(ButtonScreen screen)
            => look => Drawing.Draw(ButtonView.Build(screen, look), OverlayButton.PanelPixels, OverlayButton.PanelPixels);

        void Button(string id, ButtonScreen screen) => Both(id, ButtonDraw(screen));

        Button("button-hide", ButtonScreen.Shown);
        Button("button-show", ButtonScreen.Hidden);

        // The stick held under the label ("Hide in 3", in the steps the hold moves in) and the shortcut line left empty, on each.
        foreach (var (id, screen) in new[] { ("button-hide", ButtonScreen.Shown), ("button-show", ButtonScreen.Hidden) })
        {
            StateBoth(id, "hold/five", ButtonDraw(screen with { Countdown = new ButtonCountdown(5, 0.05f) }));
            StateBoth(id, "hold/three", ButtonDraw(screen with { Countdown = new ButtonCountdown(3, 0.4f) }));
            StateBoth(id, "hold/one", ButtonDraw(screen with { Countdown = new ButtonCountdown(1, 0.9f) }));
            StateBoth(id, "shortcut/empty", ButtonDraw(screen with { Shortcut = string.Empty }));
        }

        // The Dictate button: each state is the button panel with the card in that state. The moving ones are drawn part-way round.
        const int Frame = 2;
        Button("button-dictate-idle", ButtonScreen.Shown with { Dictate = DictateState.Idle });
        StateBoth("button-dictate-idle", "dictate/starting", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.Starting, Frame = Frame }));
        StateBoth("button-dictate-idle", "dictate/listening", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.Listening, Level = 5 }));
        StateBoth("button-dictate-idle", "dictate/writing", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.Writing, Frame = Frame }));
        StateBoth("button-dictate-idle", "dictate/sending", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.Sending, Frame = Frame }));
        StateBoth("button-dictate-idle", "dictate/preparing", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.GettingReady, Percent = 42, Frame = Frame }));
        StateBoth("button-dictate-idle", "dictate/notice", ButtonDraw(ButtonScreen.Shown with { Dictate = DictateState.Idle, Notice = "Nothing heard" }));

        Func<OverlayLook, RenderTargetBitmap> NotificationDraw(NotificationScreen cards)
            => look => Drawing.Draw(HeadsetNotification(cards, look), OverlayHost.DefaultNotificationResolution, OverlayHost.DefaultNotificationResolution);

        Both("notifications", NotificationDraw(Samples.Notification()));

        foreach (var (position, cards) in Samples.NotificationStates())
            StateBoth("notifications", "popups/" + position, NotificationDraw(cards));

        Func<OverlayLook, RenderTargetBitmap> ChatDraw(ChatScreen screen)
            => look => Drawing.Draw(HeadsetChat(screen, look), ChatHost.DesignPixels * ChatDrawScale, ChatHost.DesignPixels * ChatDrawScale);

        Both("chat-empty", ChatDraw(Samples.ChatEmpty()));
        StateBoth("chat-empty", "chat/conversation", ChatDraw(Samples.ChatConversation()));
        StateBoth("chat-empty", "chat/error", ChatDraw(Samples.ChatError()));
    }

    /// <summary>
    /// The headset panel: what OverlayHost hands the renderer at the shape the main panel starts in (tall, like
    /// the desktop window), with the bar drawn but not showing, shrunk into the texture's square.
    /// </summary>
    private static Control HeadsetPanel(OverlayScreen screen, OverlayLook look)
    {
        var shape = OverlayPlacement.MainPanelDefault;
        const double Texture = OverlayHost.DefaultResolution;
        var side = Texture * shape.Longest;

        var panel = PanelFrame.Main(
            OverlayView.BuildForHeadset(screen, null, look, Texture, shape.Wide),
            PanelBar.For(shape, false),
            null,
            Texture * shape.Tall,
            OverlayView.HeadsetPanelWidth(screen, Texture, shape.Wide),
            side);

        return new Viewbox
        {
            Stretch = Stretch.Fill,
            Child = new Border { Width = side, Height = side, Child = panel },
        };
    }

    /// <summary>The headset notification panel: what NotificationHost hands the renderer, with the bar drawn but not showing.</summary>
    private static Control HeadsetNotification(NotificationScreen cards, OverlayLook look)
        => PanelFrame.Notification(
            NotificationView.Build(cards, look),
            PanelBar.For(OverlayPlacement.Default, false),
            null,
            OverlayHost.DefaultNotificationResolution);

    /// <summary>The headset chat panel: what ChatHost hands the renderer at its design size and ordinary shape, drawn bigger.</summary>
    private static Control HeadsetChat(ChatScreen screen, OverlayLook look)
    {
        var shape = ChatHost.DefaultPlacement;
        const int Frame = 2;

        var panel = PanelFrame.Chat(
            ChatView.Build(screen, 0, Frame, look),
            PanelBar.For(shape, false),
            null,
            ChatHost.DesignPixels,
            shape.Wide,
            shape.Tall,
            ChatView.Foot(screen, Frame, look, string.Empty));

        return new Viewbox
        {
            Stretch = Stretch.Fill,
            Child = new Border { Width = ChatHost.DesignPixels, Height = ChatHost.DesignPixels, Child = panel },
        };
    }
}
