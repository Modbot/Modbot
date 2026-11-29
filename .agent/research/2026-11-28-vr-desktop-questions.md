# VR and desktop overlay: the seven open questions (U1 to U7)

From the VR/desktop differences audit (`2026-11-28-vr-desktop-differences.md`, rows 7, 8, 21, 22, 39, 42, 50).
Each is a place where the headset overlay and the desktop overlay behave differently and nothing written down says
they must. The answer decides whether the "Merge VR and desktop settings" chip makes them the same.

| Q | Topic | Audit row | Answer |
|---|---|---|---|
| U1 | Opacity | 8 | Yes (2026-11-28) |
| U2 | Hand (click-through) | 21 | Yes (2026-11-28) |
| U3 | Pop-up spot | 7 | Yes (2026-11-28) |
| U4 | Desktop pop-ups move, lock, hand | 39 | Yes (2026-11-28) |
| U5 | Desktop window remembers its spot | 22 | Yes (2026-11-28) |
| U6 | Typing in headset chats | 50 | Yes (2026-11-28) |
| U7 | Dictate by the desktop bubble | 42 | Yes, and: on both VR and desktop, the Dictate control shows the mic with the label "AI" beside it, and the show/hide control shows the eye with the label "HUD/UI" beside it (user, 2026-11-28) |

## U1. Opacity

- **Headset today:** Opacity fades the whole panel, text included. Main panel 10 to 100 (default 100); pop-ups have
  their own (default 95); chats have none. It uses SteamVR's overlay alpha.
- **Desktop today:** Opacity fades only the background; text stays solid. Main panel and chats, 20 to 100, default 90;
  pop-ups have none. The reason is written (desktop overlay spec §3.3): see VRChat through it and still read the text.
- **Why it differs:** no written reason the headset must fade the text; SteamVR's alpha was simply the easy switch.
- **If yes:** one Opacity setting for both, fading only the background, text always solid. The headset needs to draw
  its background with alpha instead of using SteamVR's overlay alpha.
- **If no:** each keeps its own meaning.

## U2. Hand (click-through) on

- **Headset today:** only the bar (lock and hand) answers; X, Dictate and tabs let the laser pass through.
- **Desktop today:** the title strip and the bar answer: X, Dictate and dragging still work
  (`DesktopOverlayWindow.cs:1096-1111`, `App/DesktopChatWindow.cs:34-35`). Pop-up Update / Later stay clickable too.
  (changed 2026-11-29: with the slashed hand the buttons let clicks through)
- **Why it differs:** the code comment gives a reason only for the switches staying reachable.
- **If yes:** on both, X and Dictate keep working with the hand on (headset gains them).
- **If no:** on both, only the lock and hand bar answers (desktop loses X, Dictate and dragging while the hand is on).
- (changed 2026-11-29: the user chose "no" for every panel, and it is built. With the slashed hand only the bar
  answers, in the headset and on a monitor; a desktop window can still be dragged by its bar while unlocked. With the
  plain hand the panel and its buttons take clicks.)

## U3. Where pop-ups appear

- **Headset today:** one of six spots, default top right: out of the middle of the view (`NotifyOverlaySettings.cs:18`).
- **Desktop today:** the same six spots, its own setting, default bottom right: where a computer shows notifications
  (desktop overlay spec §7.2).
- **Why it differs:** both defaults have a reason; one choice or two is a product call.
- **If yes:** one "Where pop-ups appear" choice for both.
- **If no:** two choices, as today.

## U4. Desktop pop-ups: move, lock, hand

- **Headset today:** pop-ups can be grabbed and moved, locked and made click-through; spot saved; two quick grips send
  them home (the "every VR panel" standing rule in CLAUDE.md).
- **Desktop today:** none of that; clicks pass through them.
- **Why it differs:** desktop overlay spec §7.6 said dragging would make the window take the mouse. It now takes the
  mouse for its resize corner anyway (`b17a9153`), so that reason has gone.
- **If yes:** desktop pop-ups get the same bar (lock, hand), can be dragged, and remember their spot.
- **If no:** they stay fixed and click-through.

## U5. Desktop main window remembers where it was dragged

- **Headset today:** the spot is saved.
- **Desktop today:** not saved; each time it is placed again beside VRChat's window.
- **Why it differs:** spec §3.2: a saved spot on an unplugged monitor could not be found. Since then, desktop chat
  windows save their spot with an on-screen check, and windows snap back inside the screen after a drag (`d90662c9`).
- **If yes:** the main window remembers its spot, with the same on-screen check (falls back to beside VRChat if the
  spot is off every screen).
- **If no:** it keeps going back beside VRChat's window.

## U6. Typing in headset chats

- **Headset today:** chats are Dictate only. The comment says "The headset has no keyboard" (`Ov/Views/ChatView.cs:81`),
  but the main panel already opens SteamVR's keyboard.
- **Desktop today:** chats have a text box and Send.
- **If yes:** headset chats get a text box that opens SteamVR's keyboard, plus Send, next to Dictate.
- **If no:** headset chats stay Dictate only.

## U7. Dictate by the desktop show/hide bubble

- **Headset today:** the Modbot button has a second row with Dictate.
- **Desktop today:** no Dictate by the bubble; only the window's title strip or an optional hotkey.
- **Why it differs:** `391dc34e`: "The button is VR-only, so there is no desktop path to wire." Desktop Dictate came later.
- **If yes:** a small Dictate bubble beside the desktop show/hide bubble (same lock, hand and grab as the other panels).
- **If no:** Dictate stays in the title strip and the hotkey.
