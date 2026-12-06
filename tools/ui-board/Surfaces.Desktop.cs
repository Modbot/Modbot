using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Modbot.Companion.App;
using Modbot.Companion.Presentation;
using Modbot.Overlay;
using Modbot.Overlay.Views;

namespace Modbot.UiBoard;

internal static partial class Surfaces
{
    /// <summary>
    /// Adds what draws the desktop (VRChat's window) tiles of <see cref="Names"/>. These are the real
    /// windows, shown offscreen and photographed, so the shared frame and its title strip are the
    /// ones the moderator gets. Nothing here starts a watcher: the windows are only built and shown.
    /// </summary>
    private static void AddDesktop(Dictionary<string, Func<RenderTargetBitmap>> draws, Dictionary<string, Func<RenderTargetBitmap>> states)
    {
        // Each surface in both colour sets: the tile id ends "-desktop" for Modbot colours, "-desktop-vrchat" for VRChat colours.
        void Both(string id, Func<OverlayLook, RenderTargetBitmap> draw)
        {
            draws[id + "-desktop"] = () => draw(Looks.Headset);
            draws[id + "-desktop-vrchat"] = () => draw(Looks.VRChat);
        }

        // One switch position of a surface, in both colour sets: "<switch id>/<position id>" under the tile's id.
        void StateBoth(string id, string at, Func<OverlayLook, RenderTargetBitmap> draw)
        {
            states[$"{id}-desktop/{at}"] = () => draw(Looks.Headset);
            states[$"{id}-desktop-vrchat/{at}"] = () => draw(Looks.VRChat);
        }

        // AI Chat is on in the made-up state, so the strip carries its Dictate button.
        var ready = ButtonScreen.Shown with { Dictate = DictateState.Idle };

        Func<OverlayLook, RenderTargetBitmap> OverlayDraw(OverlayScreen screen)
            => look => Drawing.OfWindow(OverlayWindow(screen, ready, look));

        void Overlay(string id, OverlayScreen screen) => Both(id, OverlayDraw(screen));

        Overlay("overlay-instance", Samples.Roster());

        // The Wrist page is for a panel worn on a hand: the desktop window is never on it, so it draws the list as it always does.
        foreach (var (position, screen) in Samples.OverlayStates())
            StateBoth("overlay-instance", position, OverlayDraw(position == "page/wrist" ? Samples.Roster() : screen));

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

        // Edit mode on: the lock and the hand are on the bar below the list, and the resize corner shows.
        Both("overlay-instance-edit", look => Drawing.OfWindow(OverlayWindow(Samples.Roster(), ready, look, editMode: true)));

        // The Dictate states are drawn where the desktop has the button: on the title strip, so only the strip is kept.
        Func<OverlayLook, RenderTargetBitmap> DictateDraw(ButtonScreen card)
            => look => Drawing.OfWindowPart(OverlayWindow(Samples.Roster(), card, look), TitleStrip);

        Both("button-dictate-idle", DictateDraw(ready));
        StateBoth("button-dictate-idle", "dictate/starting", DictateDraw(ready with { Dictate = DictateState.Starting }));
        StateBoth("button-dictate-idle", "dictate/listening", DictateDraw(ready with { Dictate = DictateState.Listening, Level = 5 }));
        StateBoth("button-dictate-idle", "dictate/writing", DictateDraw(ready with { Dictate = DictateState.Writing }));
        StateBoth("button-dictate-idle", "dictate/sending", DictateDraw(ready with { Dictate = DictateState.Sending }));
        StateBoth("button-dictate-idle", "dictate/preparing", DictateDraw(ready with { Dictate = DictateState.GettingReady, Percent = 42 }));
        StateBoth("button-dictate-idle", "dictate/notice", DictateDraw(ready with { Dictate = DictateState.Idle, Notice = "Nothing heard" }));

        draws["bubble-off-desktop"] = () => Drawing.OfWindow(BubbleWindow(false, ready));
        draws["bubble-on-desktop"] = () => Drawing.OfWindow(BubbleWindow(true, ready with { Dictate = DictateState.Listening, Level = 5 }));

        // AI Chat off: the button has no microphone beside it.
        states["bubble-off-desktop/dictate/off"] = () => Drawing.OfWindow(BubbleWindow(false, null));
        states["bubble-on-desktop/dictate/off"] = () => Drawing.OfWindow(BubbleWindow(true, null));

        Func<OverlayLook, RenderTargetBitmap> NotificationDraw(NotificationScreen cards)
            => look => Drawing.OfWindow(NotifyWindow(cards, look));

        Both("notifications", NotificationDraw(Samples.Notification()));

        foreach (var (position, cards) in Samples.NotificationStates())
            StateBoth("notifications", "popups/" + position, NotificationDraw(cards));

        Func<OverlayLook, RenderTargetBitmap> ChatDraw(ChatScreen screen)
            => look => Drawing.OfWindow(ChatWindow(screen, look));

        Both("chat-empty", ChatDraw(Samples.ChatEmpty()));
        StateBoth("chat-empty", "chat/conversation", ChatDraw(Samples.ChatConversation()));
        StateBoth("chat-empty", "chat/error", ChatDraw(Samples.ChatError()));
    }

    /// <summary>The desktop overlay, at its own size, with a screen and the Dictate card, in Modbot colours or VRChat colours; with Edit mode on when asked.</summary>
    private static DesktopOverlayWindow OverlayWindow(OverlayScreen screen, ButtonScreen dictate, OverlayLook look, bool editMode = false)
    {
        var window = new DesktopOverlayWindow();

        // VRChat colours come from VRChat's palette in the real client; the made-up palette stands in for it. Null is Modbot colours.
        window.UseColours(ReferenceEquals(look, OverlayLook.Headset) ? null : Looks.VRChatColours);
        window.Apply(new DesktopOverlaySettings(true, DesktopOverlaySettings.DefaultShortcut, DesktopOverlaySettings.MaximumOpacity));
        window.SetDictate(dictate);
        window.Update(screen);
        window.EditMode = editMode;

        // Show, not Open: Open would start the watchers that look for VRChat's window and palette.
        window.Show();
        return window;
    }

    /// <summary>The window's title strip across its full width, as far down as the strip goes: the part that carries the Dictate button.</summary>
    private static Rect? TitleStrip(Window window)
    {
        var strip = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == OverlayView.TitleStripName)
            ?? throw new InvalidOperationException("The overlay window drew no title strip.");
        var bottom = strip.TranslatePoint(new Point(0, strip.Bounds.Height), window) ?? throw new InvalidOperationException("The title strip is not on the window.");

        return new Rect(0, 0, window.Bounds.Width, bottom.Y);
    }

    /// <summary>The desktop's show and hide button, with the default shortcut under it; lit while the overlay is open.</summary>
    private static EscapeBubbleWindow BubbleWindow(bool lit, ButtonScreen? dictate)
    {
        var window = new EscapeBubbleWindow();
        window.SetLabel(EscapeBubbleLayout.Label(DesktopOverlaySettings.DefaultShortcut) ?? "");
        window.SetDictate(dictate);
        window.SetLit(lit);
        window.Show();
        return window;
    }

    /// <summary>The desktop notification window with its cards up.</summary>
    private static DesktopNotifyWindow NotifyWindow(NotificationScreen cards, OverlayLook look)
    {
        var window = new DesktopNotifyWindow();

        window.Look = look;
        window.Apply(DesktopNotifySettings.Default);
        window.Update(cards);
        return window;
    }

    /// <summary>The desktop chat window, up with a conversation, at the size a first one opens at.</summary>
    private static DesktopChatWindow ChatWindow(ChatScreen screen, OverlayLook look)
    {
        var window = new DesktopChatWindow(null);

        window.UseLook(look);
        window.Show(screen);
        return window;
    }
}
