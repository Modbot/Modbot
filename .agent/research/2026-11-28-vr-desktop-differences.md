# Headset overlay against desktop overlay: every difference, and whether it has a reason

2026-11-28 · `staging` @ 39f177a5 · read from code, specs, docs and commit messages. Nothing was run
on a headset or a monitor.

**Classes**

| Class | Meaning | Action |
|---|---|---|
| **HARDWARE** | Real: one side has something the other lacks (controllers, wrist, SteamVR texture, mouse, keyboard, Windows windows, VRChat's desktop window), or a written reason that still holds | Keep |
| **NO REASON** | Drift, history, or added to one side first | Unify (phase B) |
| **UNSURE** | A reason exists but may be stale, or it is a product choice | Ask the user (questions U1 to U7) |

The **Look / Colours** setting and the Modbot-look layout branches are left out: the chip
"One overlay look, colours only" (checklist `overlay-one-look`) is making them one setting for both.

**Paths.** `P` = `src/Modbot.Companion.App/Program.cs`, `App/` = `src/Modbot.Companion.App/`,
`Ov/` = `src/Modbot.Overlay/`, `Lib/` = `src/Modbot.Companion/`, `S-DO` =
`.agent/specs/2026-09-18-desktop-overlay-design.md`, `D/` = `docs/content/docs/companion/`.

## 1. Settings

| # | Setting | Headset | Desktop | Class | Reason and source | Unified behaviour |
|---|---|---|---|---|---|---|
| 1 | Main overlay on | `overlayOn`, on by default | `desktopOverlay.on`, off by default | HARDWARE | It is the switch for that surface. Desktop is off because its shortcut claims a keyboard combination (`Lib/Presentation/DesktopOverlaySettings.cs:136`, S-DO §6) | Keep both |
| 2 | Pop-ups on | `notifyOverlay.on`, on | `desktopNotifyOverlay.on`, on for a new install, off for an older settings file | HARDWARE | Switch for that surface (S-DO §7.1, "four panels, four switches"). Upgrade rule written in `Lib/Presentation/DesktopNotifySettings.cs:66-82` | Keep both |
| 3 | Edit mode | `overlayEditMode`; switch on the SteamVR page and dashboard tab | Same value moves the desktop windows too; no switch on the desktop card | **NO REASON** | One shared setting shown on the headset page only (`App/MainWindow.cs:1658`) | On the shared **Overlay** card |
| 4 | Show the show and hide button | `overlayButtonOn`, "Show VR button", SteamVR page | `desktopOverlay.showButton`, "Show Modbot button in VRChat", Settings page | **NO REASON** | Two switches for the same idea; none found | One switch, **Show Modbot button** |
| 5 | Pop-up stays | `notifyOverlay.seconds`, 6 s, 2 to 30 | `desktopNotifyOverlay.seconds`, 6 s, 2 to 30 | **NO REASON** | Same default and bounds, kept twice; `P:3516-3529` already has to take the longer of the two | One **Pop-up stays** value |
| 6 | Pop-up card labels | "Notification overlay on", "Pop-up stays N s" | "Notification overlay", "Notification stays N s" | **NO REASON** | none found | One wording |
| 7 | Pop-up spot (same six) | `notifyOverlay.spot`, top right | `desktopNotifyOverlay.spot`, bottom right | UNSURE (U3) | Both defaults have a written reason: out of the middle of the view (`NotifyOverlaySettings.cs:18`); where a computer shows notifications (S-DO §7.2). One choice or two is a product call | Waits |
| 8 | Opacity | Main panel and pop-ups: whole overlay, text included; main 10 to 100, default 100; pop-ups default 95. Chats: none | Main panel and chats: background only, text solid, 20 to 100, default 90. Pop-ups: none | UNSURE (U1) | Desktop meaning is reasoned (S-DO §3.3). Headset uses SteamVR's overlay alpha; no written reason it must fade text | Waits |
| 9 | Open shortcut | Thumbstick held (off, right, left; four ways; 2 to 8 s) | Keyboard combination, `mod+alt+m` | HARDWARE | Controller against keyboard (`Lib/Overlay/ButtonShortcut.cs:37`, `DesktopOverlaySettings.cs:63`) | Keep |
| 10 | Dictate shortcut | none (panel buttons) | `desktopOverlay.dictateShortcut` | HARDWARE | Keyboard only; the headset has buttons to point at (`D/dictate.mdx:45`) | Keep |
| 11 | Button place | `overlayButtonPlace`: corner or wrist, movable, spot saved | One slot in VRChat's row of key hints | HARDWARE | Wrist and grip; the bubble sits in VRChat's own HUD row (`.agent/specs/2026-10-05-desktop-overlay-escape-menu-design.md`) | Keep |
| 12 | Push speed, grip sensitivity | sliders | none | HARDWARE | Controller stick and grip | Keep |
| 13 | Main panel placement | anchor (head, wrists, room), width in metres, curve, offset, "Put it back in front of me" | Window follows VRChat's window | HARDWARE | 3D space against a screen | Keep |
| 14 | Pop-up fine placement | across, down, distance, width in metres; "Put it back" | corner only | HARDWARE | Field of view differs by headset; a monitor has edges | Keep |
| 15 | Saved sizes and spots (main, pop-ups, chats, button) | 3D placements | screen pixels, or times ordinary size | HARDWARE | Different spaces; a headset size means nothing on a monitor | Keep |
| 16 | Status pill, frame counts, "Look for SteamVR now" | on the cards | "Open" button and shortcut error line | HARDWARE | SteamVR attaches and detaches; a Windows shortcut can be refused | Keep |

## 2. Main panel

| # | Behaviour | Headset | Desktop | Class | Reason and source | Unified behaviour |
|---|---|---|---|---|---|---|
| 17 | Long person card | Cannot be scrolled (`Ov/OverlayHost.cs:626`) | Scrolls and keeps its place (`App/DesktopOverlayWindow.cs:615-648`) | **NO REASON** | none found | Headset scrolls it |
| 18 | Your own row | Scrolls away | Your banner and "Other users" stay at the top (`DesktopOverlayWindow.cs:629`) | **NO REASON** | `.agent/specs/2026-10-05-desktop-overlay-users-list-design.md` was written for the window; the two now share one frame | Headset pins it too |
| 19 | Picture arrives late | No redraw; shows at the next unrelated change | Redraws (`P:658-660`) | **NO REASON** | none found | Headset redraws too |
| 20 | Back-to-top arrow | Jumps (`Ov/OverlayHost.cs:576-580`) | Glides (`DesktopOverlayWindow.cs:1441-1450`, whose comment says it matches the headset) | **NO REASON** | Code contradicts its own comment | Headset glides |
| 21 | Click-through (the hand) | Only the bar answers; X, Dictate and tabs let the ray through | Title strip and bar answer: X, Dictate and dragging still work (`DesktopOverlayWindow.cs:1096-1111`, `App/DesktopChatWindow.cs:34-35`); pop-up **Update / Later** also stay clickable on desktop only (changed 2026-11-29: with the slashed hand the buttons let clicks through) | UNSURE (U2) | The code comment gives a reason only for the switches staying reachable | Waits. (changed 2026-11-29: decided by the user and built, one rule on every panel in the headset and on a monitor: with the slashed hand the panel and all its buttons let clicks through and only the bar answers; with the plain hand they take clicks. This replaces the Headset and Desktop columns of this row) |
| 22 | Window position after a drag | Saved | Not saved; placed again from VRChat's window | UNSURE (U5) | S-DO §3.2: a spot on an unplugged monitor cannot be found. Since then chat windows do save theirs with an on-screen check, and windows snap back (`d90662c9`) | Waits |
| 23 | Idle / outside a group instance | Draws nothing but offered buttons | Idle card | HARDWARE | A headset panel sits in the view; the window is up only when summoned (`8d7b2543`, `DesktopOverlayWindow.cs:605`) | Keep |
| 24 | Opens | By itself once SteamVR is up; shown at each start | Only on shortcut, Open or bubble; takes the keyboard | HARDWARE | Windows focus (S-DO §3.1) | Keep |
| 25 | Voice "show / hide overlay" | Works | Not touched | HARDWARE | The window takes the keyboard when it comes up (`P:1687-1689`) | Keep |
| 26 | VRChat closed or minimised | Detaches with SteamVR | Moves to the screen's right side | HARDWARE | VRChat's desktop window | Keep |
| 27 | Wrist card (no tabs, Talk, Dictate) | yes | none | HARDWARE | Wrist is small (two-overlay-modes spec §3.2) | Keep |
| 28 | Carry, push and pull, two hands against mouse drag and snap back | | | HARDWARE | Grip against mouse | Keep |
| 29 | Reset | Two quick grips | Double-click the resize corner | HARDWARE | Same action, each side's gesture | Keep |
| 30 | List input | Trigger drag with fling, right stick; a press stops a moving list; tap fires on release | Wheel, J/K, arrows; tap fires on press | HARDWARE | Hand jitter and flinging (`Ov/Interaction/OverlayInteraction.cs:118`) | Keep |
| 31 | Name filter and heads-up typing | SteamVR keyboard, applied on Done; no box on OpenXR | Live typing, Enter | HARDWARE | Keyboard | Keep |
| 32 | Bar and hints show | With a controller ray on the panel; controller hints | While edit mode is on | HARDWARE | Laser against mouse | Keep |
| 33 | Start shape and resize rules | Starts 1.2 tall, resizes 1 to 2 | 520 by 720 is 1 to 2, height cut to screen | HARDWARE | 1.2 matches the window's shape (`Lib/Overlay/OverlayPlacement.cs:80`); screen edge | Keep |
| 34 | Lock against following | Locked panel still follows the head | Locked window still follows VRChat's window | HARDWARE | Same rule | Keep |
| 35 | Retry after a failed start | Retried each minute, five tries | Logged and dropped | HARDWARE | Retries exist for graphics-device failures, which only the headset panels make (`d8760e9a`) | Keep |
| 36 | SteamVR dashboard tab, pinned samples, frame preview | yes | none | HARDWARE | SteamVR; debug tools | Keep |

## 3. Pop-ups

| # | Behaviour | Headset | Desktop | Class | Reason and source | Unified behaviour |
|---|---|---|---|---|---|---|
| 37 | Cards at once when made taller | 3, up to 6 | Always 3 (`P:3974-3991`) | **NO REASON** | Stale: `dae04151` said the desktop had no resize corner; `b17a9153` added one | Desktop gets up to 6 by its own height |
| 38 | Cards at a bottom spot | Stuck to the top of the box (`Ov/Views/PanelBar.cs:384`) | Stuck to the bottom edge (`App/DesktopNotifyWindow.cs:237-241`) | **NO REASON** | Desktop's reason (no gap from the edge) holds in the headset too | Headset aligns to the bottom for bottom spots |
| 39 | Move, lock, hand | All three, spot saved, two grips home | None; clicks pass through | UNSURE (U4) | S-DO §7.6: dragging would make the window take the mouse. It now takes the mouse for its resize corner (`b17a9153`) | Waits |
| 40 | What a spot is measured from | angle from the head | screen work area, on VRChat's monitor | HARDWARE | 3D against screen | Keep |
| 41 | Text scale, empty outline, grab hints | headset sizes, outline while unlocked | window hidden when empty | HARDWARE | Text a metre away; something to grab (`Ov/NotificationHost.cs:26`) | Keep |

## 4. Show and hide button

| # | Behaviour | Headset | Desktop | Class | Reason and source | Unified behaviour |
|---|---|---|---|---|---|---|
| 42 | Dictate on the button | Second row on the button | No Dictate by the bubble (title strip and optional hotkey only) | UNSURE (U7) | `391dc34e`: "The button is VR-only, so there is no desktop path to wire." Desktop Dictate came later | Waits |
| 43 | Look, size, hover, move, lock, countdown | card with eye and Hide / Show, movable, countdown | round bubble like VRChat's, fixed in its row | HARDWARE | VRChat's HUD row; held stick needs a countdown | Keep |
| 44 | When it shows | with the headset panel running | only over a VRChat window with room | HARDWARE | VRChat's desktop window | Keep |

## 5. Pop-up chats, Dictate, Talk

| # | Behaviour | Headset | Desktop | Class | Reason and source | Unified behaviour |
|---|---|---|---|---|---|---|
| 45 | Switching a surface off | Ends every chat, desktop windows too (`P:3049-3059`) | Closes windows; ends only chats with no headset panel. With no headset, a hidden panel keeps unseen chats alive (`App/CompanionHost.ChatPopups.cs:393-409`) | **NO REASON** | `ec7fb0b6` says each switch takes down the pop-ups "that lived on it"; the headset path closes more | Each switch closes only its own panels; a chat ends when nothing can show it |
| 46 | Lock and hand per chat | Each chat its own, saved | One pair shared by every chat window and the main window | **NO REASON** | `018f8924` says they "keep sharing"; no reason given | Each chat window its own, saved with its number; starts from today's shared pair |
| 47 | Where a chat's lock and hand are | Bar under the panel | In the title strip | **NO REASON** | The 2026-11-22 note moved the main window's to a bar; chat windows were left (S-DO §3.2) | Bar under the chat window |
| 48 | Heading | "Chat" | none | **NO REASON** | none found | "Chat" on both |
| 49 | Back to the default spot | Two quick grips | no way | **NO REASON** | none found; the main window already uses a double-click on the corner | Double-click the chat window's corner |
| 50 | Typing in a chat | Dictate only | text box and Send | UNSURE (U6) | `Ov/Views/ChatView.cs:81` "The headset has no keyboard", but the main panel opens SteamVR's keyboard | Waits |
| 51 | Default spot, cascade step, stacking | ahead of the head | beside the main window, topmost | HARDWARE | 3D against screen | Keep |
| 52 | Resizing and scaling, scrolling, mic button shape, pointer feedback | stick and two hands scale; full-width mic | corner only; wheel; small mic by Send | HARDWARE | Controller against mouse and text box | Keep |
| 53 | Starting Dictate without pointing; Talk on the wrist | buttons only; none on the wrist | optional hotkey | HARDWARE | Keyboard; wrist size | Keep |

## Shared already

One drive loop and screen model (tabs, open person, filters, sorting, heads-up draft), data timing,
person actions, pop-up stack and its **Tell me about** filter, sounds, voice, Dictate stages and
microphone, chat contents, Talk, the group picture.

## Counts

| Class | Rows |
|---|---|
| HARDWARE (keep) | 31: rows 1, 2, 9–16, 23–36, 40, 41, 43, 44, 51–53 |
| NO REASON (unify) | 15: rows 3–6, 17–20, 37, 38, 45–49 |
| UNSURE (ask) | 7: rows 7 (U3), 8 (U1), 21 (U2), 22 (U5), 39 (U4), 42 (U7), 50 (U6) |

## Questions for the user

| | Question |
|---|---|
| U1 | One **Opacity** for both, fading only the background so text stays solid? |
| U2 | With the hand on, should **X** and **Dictate** still work on both? (No = only the lock/hand bar works on both.) |
| U3 | One **pop-up spot** choice for both screens? |
| U4 | Give desktop pop-ups drag, lock and hand in edit mode, like the headset's? |
| U5 | Remember where the desktop main window was dragged, like the headset panel? |
| U6 | Add typing to headset chats with SteamVR's keyboard? |
| U7 | Put a Dictate bubble beside the desktop show and hide bubble? |

## How the NO REASON items are built

- **Settings cards.** One **Overlay** card with what both surfaces use: **Edit mode**,
  **Colours** (from the other chip), **Show Modbot button**, **Pop-up stays**. It is on the
  **Settings** page and at the top of the **SteamVR** page. The headset cards stay on the SteamVR
  page and the desktop cards on Settings, each holding only HARDWARE items and its own on switch.
- **Saved values.** Where the two old values are both saved and disagree, the headset's wins and
  the log says which won. Where only one is saved, it is used.

Two more items on the same pages and cards, approved by the user on 2026-11-28 from a desktop app
UX review ("chip 7", "chip 8"). They are not headset/desktop differences.

- **#7, one slider style** across the desktop app: label, slider and a fixed-width number, all one
  width, made by one helper. The − and + buttons stay only on sliders reachable in the headset.
  Today: the −/+ stepper (main panel Width, Opacity, Curve and the notification sliders), a bare
  slider with the number beside it (Volume, desktop Opacity, clip minutes, pop-up seconds) and a
  bare slider with the value in the label (Push speed, Grip sensitivity).
- **#8, SteamVR page order:** one status block at the top (status line, stat tiles, the
  **Showing** card), the controls below it (the shared **Overlay** card first). The read-only
  **Offset** and **Picture 1024×1024** rows leave Placement, or move into the status block.

## Noticed, not a headset/desktop difference (follow-ups)

- The desktop chat window's microphone toggles on any mouse button, not just the left one.
- S-DO about line 234 still says the desktop wheel uses `ScrollRoster`.
- The escape-menu spec (about line 256) says only the bubble takes clicks; the whole small window does
  (`App/EscapeBubbleWindow.cs:98-99`).
