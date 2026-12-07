# UI board

A developer tool, not part of Modbot. One local web page that shows every Modbot client screen side
by side, drawn from made-up data, and redraws itself a few seconds after a source file is saved.

## Switches in short

1. A row with a switch strip on its heading line shows states: click a chip to flip a toggle, or to open a list and pick a position.
2. A lit (blue) chip is not on the usual position; its **x** goes back. An amber dot means that position differs from the before pictures.
3. With a row under the pointer or a picture enlarged, **]** and **[** step through the states, **0** goes back, **N** and **Shift+N** jump to the next and previous state that differs from before.
4. **List** shows every position at once; **Pull tabs** hides all the switches.
5. The mouse wheel over a chip steps through its positions (over a chip only, not the picture).

## Start it

From the repo root:

```
dotnet run --project tools/ui-board -c Release -- --watch
```

Then open <http://localhost:5190/>. `--port <number>` picks another port. Compile errors print in the
console where the tool runs; the pictures stay as they were until the next build works.

One draw without watching or serving:

```
dotnet run --project tools/ui-board -c Release
```

It writes a picture per tile, `manifest.json` and `board.html` into `tools/ui-board/out/` (gitignored;
`--out <folder>` writes somewhere else). Agents can open the board with the `ui-board` entry in
`.claude/launch.json`.

One draw whose pictures then become the before pictures:

```
dotnet run --project tools/ui-board -c Release -- --save-before
```

A draw has two passes. The first draws every tile's usual picture and writes the page, so the board is usable at once. The
second draws each tab's state pictures (the switch positions) and writes the page again after every tab, so they appear
tab by tab. Under `--watch` the tab the page has open goes first. A state picture that is not drawn yet shows
**drawing** on its switch.

A full draw takes about 50 to 60 seconds in all, measured on 2026-12-05 with 48 pictures and 457 states: the first pass about 5
seconds, the second about 45 to 55 (a build before it adds up to about 25 more). With other programs busy on the PC it can take
several times as long (one run took about 5 minutes).

## What it shows

One tab per area, across the top:

| Tab | What | Where it is drawn |
|---|---|---|
| Overlay | The main panel: Instance list (its other states are switches, below), Rank choices open, one to four instances, the Standing tab (ticks and crosses, with the fix beside each cross, and the role that was taken), and the desktop window with Edit mode on (the lock and hand bar below the list) | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Button panel | The Hide and Show panel (headset), the desktop's show and hide button, and the Dictate button's states | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Notifications | The pop-ups | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Chat | The chat pop-up | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Companion app | The main window's pages and the sidebar (its own row, cut from the window); Alerts, Overlay, Settings and Debug as whole pages, and Settings again with its Where you stand section showing; then "Pop-ups and tray": the tray notice, the tray menu with its tooltip, and the Windows message boxes | `Surfaces.Companion.cs`, `Surfaces.Windows.cs` |

The desktop tiles are the real windows (`DesktopOverlayWindow` and the others), shown offscreen and
photographed, so their own top strip and frame are there. The companion tiles are the real
`MainWindow`, taken to a page by pressing its sidebar row.

## Using the page

- **Tabs** pick the area. One area shows at a time.
- **Colours**: Modbot colours, VRChat colours (the start) or Both. In Both a surface's row holds both colour sets.
- **Before / Now / Both**: Now (the start) is today's pictures, Before is the saved before pictures in the same
  spots, and Both puts each before picture beside today's, labelled. A tile with no before picture shows **New**.
  The **B** key flips between Now and Before (from Both it goes to Now), also with a picture enlarged.
- **Removed**: a before picture whose tile is gone stays in its before place, with a **Removed** box on the Now side.
  A before set saved without places puts it by its neighbours and names it from its file name. Old Alerts, Overlay and
  Settings card tiles are the exception: they are not brought back (see `Before.cs`).
- **Same size**: a tile's before and now boxes are as wide as the wider picture and as tall as the taller one, so a
  flip moves nothing, also with a picture enlarged.
- **Changed** in a caption marks a tile whose before and now pictures differ, new and removed ones included.
- **Marks** (on at the start) shows the card marks on the Alerts, Overlay, Settings and Debug pictures: an outline and a
  label on each card that is **New** (only in now), **Changed** (in both, its own pixels differ; a card that only
  moved is not) or **Removed** (only in before). Where a side does not have the card, a dashed box marks the gap:
  **Removed** on the Now side, **New** on the Before side. Cards match by their heading. A before set saved without
  layout files shows no card marks, only the caption's. A **Changed** card that is as big on both sides is marked only
  where its pixels differ: the board compares the two pictures inside the card, groups the rows that differ into bands (rows
  up to 6 pixels apart are one band), splits a band where 12 pixels or more of columns are alike, and puts a small box round
  each piece, on both sides. A card of another size is marked whole. The sidebar is never looked at (only card rectangles are).
- **States and before**: a state picture is compared with the before picture of the same state, by its tile, switch
  and position. A different picture is **Changed**; one the before set does not have is **New**; one only the before set
  has is **Removed**, as a position on the switch. A before set saved before states existed has none, so every state
  shows New until the next save.
- **Save as before** replaces the before pictures, states included, with the current ones, after asking. The page shows them once
  the tool has drawn again, a few seconds later. It needs `--watch` running, and works only from the board's own
  page on this PC.
- **Size** scales the whole tab. Each tab starts at the share that fits it on one screen (`DefaultPercent`
  in `Names.cs`) and remembers where it was left.
- A surface's headset picture and desktop picture are side by side in one row, under the surface's name.
- Click a picture to see it at its own size, with its name above it; Escape, or a click anywhere but on the switches,
  closes it (a click on the switches keeps it open). The **Left** and **Right** keys, or the arrow buttons at the
  edges, go to the previous and next picture of the tab, in the order the tiles show, and round from the last to the
  first. They go from picture to picture and never change a state.
- **Switches** are for a row's states: a screen that looks different when something is on, off or in another mode. They
  stand in a strip on the row's heading line, one chip per switch, and a row shows one position at a time (every
  picture of the row at once). The first position of a switch is the usual one: the base picture.
  - A switch with two positions is a **toggle**: click it to flip. One with more opens a **list**: click a position
    in it, or press its number.
  - A chip is **lit** (blue) when it is not on the usual position; its **×** goes back. An **amber dot** on a
    position or a chip means that position's pictures differ from the before pictures.
  - A row narrower than 320 pixels, or one whose switches would take more than two lines, shows one **States** chip
    instead; the number on it is how many states the row has. Click it to open every position of every switch.
  - The mouse wheel over a chip steps through its positions.
  - A position still being drawn says **drawing** and cannot be picked yet; one that failed to draw shows its error.
  - A switch or position that only the before pictures have shows as **Removed**. Its **×** goes back.
- **List** shows every position of every switch in sight instead of the chips: on one row (its own button at the end
  of the strip), or with the header button on the whole tab. **Pull tabs** (on at the start) hides all switches when
  off.
- State keys, for the row under the pointer (marked by a bar beside its name) or the row of the enlarged picture:
  **]** and **[** go to the next and previous state (past the last, on to the next row), **0** goes back to the first.
  **N** and **Shift+N** jump to the next and previous state on the tab that differs from the before pictures.
- In the enlarged view the row's switches show in the bar above the picture with every position in sight. A switch that
  belongs to one card of a whole-page picture is **pinned** instead: it hangs beside that card as a chip, level with the
  card's top and held inside the view while the card is. A click on a switch there changes the picture on show, and
  the view stays open.
- The browser keeps: the tab, the colours choice, the before choice, the marks, Pull tabs, the tab's List switch and
  each row's own, each tab's size, and each row's switch position. All of it stays through the live refresh and a
  reload. A position that no longer exists falls back to the usual one.

## Before pictures

They are in one folder, `before/` inside the output folder (`tools/ui-board/out/before/`, gitignored), with the
`manifest.json` of the draw they came from, so pictures match tiles by name, and the layout file of each whole-page
picture (`<id>.layout.json`: where each card is and a hash of its pixels). The states are in the same folder and the
same manifest: each one's picture and layout file are named `<tile id>~<switch>~<position>.png`, and its manifest entry
keeps the names of the switch and the position, so a before picture still has them once the code that made it is
gone. A position whose picture is the same as the tile's usual one has no file of its own (**same as default**). A
file missing from an older before set means no before picture, which shows as **New**. A draw never writes into it:
only **Save as before** and `--save-before` do. When there is no `before/` yet and the output folder holds a
`before-2026-12-04/` copy, the first draw copies that in and leaves it as it is.

Saving builds the new set in `before.tmp/` and keeps the old one in `before.old/` until the new one is in
place. A save that stopped between the two is put right by the next draw or save, which renames
`before.old/` back to `before/`.

A save is refused, and the before pictures stay as they are, when:

- nothing has been drawn into the output folder yet;
- the last draw stopped part-way (`drawing.unfinished` is still there): draw again;
- a tile or a state failed to draw or its picture is missing (one that is the same as default needs none): fix it and
  draw again;
- `before/`, `before.tmp/` or `before.old/` holds files but no `manifest.json`, so they are not the tool's own;
- a file in `before/` is held open by another program.

`--save-before` prints why and exits with 2; the page's button says it could not save, and the console where
`--watch` runs says why.

When a tile's states are folded into a switch, the new position can say `Was: "<old tile id>"` in `States.cs`. Until
the before set has a picture of its own for that position, it is compared with the old tile's before picture, and the
old tile is not shown as Removed. Only a position that is not its switch's first takes a `Was`.

A `Was` with a `~` in it (`companion-servers~update~armed`) names an old tile's switch position, for a position that moved to
another row: it looks in the before pictures' positions, and the old position is not shown as Removed on its old row. A moved
position is compared whole, as the old picture was a whole window and the new one is a crop of the sidebar, so the first compare
after the move lists them as **Changed**; a Save as before ends that.

A row with headset and desktop pictures names the old row's id without the ending (`overlay-between-worlds`, not
`overlay-between-worlds-vr`): each picture of the new row adds its own ending (`-vr`, `-desktop`, and `-vrchat` after
it in VRChat colours) to find its old picture, which is `Tile.WasId`.

## Switches by row

| Row | Switch: positions (the first is the usual one) |
|---|---|
| Overlay: Instance list | Banner: none, flagged join, possible crash, device rejected, cannot reach (old list). List: fresh, old, no list loaded, nobody here, nobody matches the filter. Group: in a group instance, another group's, not in one. Page: Instance list, Audit Log (also empty, nothing matches), Person, Wrist. Save a clip: Clips off, ready, saved, not saved, and the six reasons it is stopped. Talk in Discord or VRChat: off, Talking in Discord, Talking in VRChat, Discord Muted, Discord Deafened, VRChat Muted, a problem line. Nothing to list: not idle, idle, idle card, idle with Clip and Talk, between worlds with others in instances. Person card: not open and each line it can carry. Heads-up: none, the standing list, and the draft with each problem line |
| Button panel: Hide, Show (headset) | Stick held: not held, 5, 3 and 1 seconds left ("Hide in 3", "Show in 3"). Shortcut line: shown, off |
| Desktop button | Dictate button: with it, none (AI Chat off) |
| Dictate button | Ready, Starting, Listening, Writing, Sending, Getting ready, short notice |
| Chat pop-up | No messages, conversation, answer failed |
| Notifications | Pop-ups: flagged join, problem and action; update ready; update asks to confirm; update could not restart; possible crash; role taken; heads-up placed |
| Settings: Where you stand | Test clip cross: not passed, failed (with why), every box ticked. The Clips card has its own Test clip switch on the Settings row: not run, failed (the failure shows under the Test clip button) |

The companion app's rows have their own switches, listed in `States.cs`. Their **Window** switch (Search and shortcuts, on the
Audit Log, Alerts, Overlay and Debug) holds what a page opens over itself:

| Row | Window: positions (the first is the usual one) |
|---|---|
| Servers | None, Quit confirm, the Feedback draft (no kind chosen, Bug, Idea, Change, nothing written, could not send, sending), Search (Ctrl K) open, a word typed, nothing matches, "this page" (the page's own actions and keys), Keyboard shortcuts |
| Audit Log | None, Search "this page" (also with filters set, which adds Clear filters), Keyboard shortcuts (adds the Lists and Filters keys) |
| Alerts | None, Search "this page" (Test voice) |
| Overlay | None, Search "this page" (Bring to me; also with the headset not attached, which adds Look for SteamVR now) |
| Debug | None, Search "this page" (Show overlay window), Keyboard shortcuts (adds the Debug go-to key) |

The sidebar is a row of its own, **Sidebar**: its tile is the sidebar's column alone, cut from the main window (216 pixels wide),
and every change of the sidebar is a switch of that row, not of a page. Each is drawn on the Servers page and cropped, because
the sidebar is where its change shows; a change that is a strip above a page stays a position of that page.

| Row | Switch: positions (the first is the usual one) |
|---|---|
| Sidebar | Open page: Servers, Alerts (its sections are listed). Health line: reading VRChat's log, VRChat not running, log not understood. Update: nothing new, ready to install, check for updates, checking, up to date, could not check, downloading, asks to confirm, restarting to update, could not restart to update. Feedback button: Feedback, hidden, sent, nothing heard, starting, listening, writing, tidying, sending, getting ready. Crash details: none, nothing to copy yet, could not reach the clipboard, copied. Restart: Restart, asks to confirm, restarting, could not restart. Debug row: hidden, shown |
| Servers | The page's own changes: Server states, Group pictures, Paired servers, the pairing line, the strips (listening, log problem, server problem, server warning, update; each one at a time, none by default), Window (above) |
| Check my setup | Result: all passed, some failed (with the How to fix lines), some off, some not tested |

The base of every companion page has no update waiting, so no update strip and no update line in its sidebar: the Update switch
of the Sidebar row holds the line, and the Servers row's "Strip: update" switch holds the strip above the page (the app's words,
`CompanionWords.UpdateReady`). The strip reads the same while the Restart to update button is asking, restarting or failed, so it has no
position for those; the sidebar's own positions show them.

The last rows of the Companion app tab, "Pop-ups and tray", are the small windows outside the main one:

| Row | Switch: positions (the first is the usual one) |
|---|---|
| Pop-ups and tray: tray notice | none: the real `TrayNoticeWindow`, with its line ("Modbot is minimised to the tray") |
| Pop-ups and tray: tray menu (stand-in) | Tooltip: usual ("Modbot: reporting presence for your groups"), test copy ("Modbot (Test copy): ...") |
| Pop-ups and tray: Windows message box (stand-in) | Message box: a problem and it is still running (`CrashGuard`'s box), a problem and it has to close, will not start (the box `RefusedStart` shows for a test copy pointed at the real data folder) |

Windows draws the tray menu, its tooltip and the message boxes itself, so the board cannot photograph them. Each is a **stand-in
card** with the strip "Stand-in: Windows draws this, not Modbot" above it: the app's own words (the menu items and tooltips from
`InstallTray`, the box text and caption from `CrashGuard.BoxWords` and `DataFolder.Choose`) in a plain card that only looks
roughly like Windows'. Check the words and their order there, never the look. The tray notice is the app's own window and is drawn
for real, apart from where it sits (the corner of the screen). The made-up error and log folder in the message boxes are samples.

The Search palette and the shortcuts sheet are a layer inside the main window (`MainWindow.Keyboard.cs`), not windows: they are
drawn after the keys that open them (`OpenPalette`, `OpenSheet`), and the palette is drawn only if its search box has the cursor.
The Feedback draft is a window of its own, drawn over the page, put in the middle of it (the offscreen screen is larger than the
picture). Settings, VRChat log and Credits have only Restart under "this page", so they have no Search picture.

## Real size

Pictures are shown at their size relative to each other, not at their texture's pixels. The rule is
in one place, `Sizes.cs`, and the slider multiplies it:

- A headset panel is as wide as in the headset: its width in metres (read from the product's own
  constants: main panel 0.45 times 1.2, as it starts tall, button panel 0.28 (the card's 0.16 with its clear ground), pop-ups 0.41
  (the box's 0.35 with the bar's room), chat 0.55) times 1000 pixels per metre (`PixelsPerMetre`).
- A window is its own pixel size times 1 (`WindowScale`): its size on a 1920x1080 VRChat window.

So the Hide and Show panel comes out small next to the main panel, as it is in the headset.

## Add a surface

1. Add a `Tile` to the list in `Names.cs` (an id, which is its file name, and its plain name), inside a
   `Row` of the tab it belongs to. `Names.cs` is the only place a name is written down; a rename is
   one edit there.
2. Add what draws it in the `Surfaces.*.cs` file for its side: `draws["<id>"] = () => ...` returning a
   `RenderTargetBitmap`. The tool refuses to start drawing if a tile has no draw.
3. Data for the screens is made up in `Samples.cs` (the overlay) and `Surfaces.Companion.cs` (the
   companion's snapshot). Use fake names and ids.

A tile that throws shows its error on the board and the others still draw.

## Add a state

1. Name it in `States.cs`: a `Position` (an id and its plain name) in a switch of the row's list, or a new `Switch`
   handed to the row in `Names.cs`. The first position of a switch is the usual one and has no change.
2. Add the change that draws it in the `Surfaces*.cs` file of the tile, under `"<tile id>/<switch id>/<position id>"`
   (see `State(...)` in `Surfaces.Companion.cs`).

The tool checks both lists when it starts and refuses to draw if a position has no change, a change has no position, or
an id is used twice or has characters other than a to z, 0 to 9 and `-`.

## Limits

- The data is made up. Nothing here reads a server, a log or VRChat.
- Moving Dictate states: the VR tiles are drawn part-way round (step 2 of 8); the desktop tiles show the window's own picture at its first step, so a moving state can differ between the two only by that step.
- The desktop Dictate tiles are the overlay window's title strip, cut where the strip ends.
- The desktop window draws every idle screen as the idle card, so its Idle and Idle card positions look the same there (the headset draws Idle as the Dictate button alone). The Wrist page is never on the desktop window, so for the Wrist position the desktop window draws the usual list. The headset gets the idle card only from the Debug page; the desktop window always draws it.
- A Dictate-off Hide or Show button is the same as the usual one, so it is not a position.
- A switch changes one thing at a time: there are no pictures of two switches together.
- A state picture is drawn after the tile's own pictures, so it comes up a few seconds later than the usual ones.
- A draw removes the pictures and layout files in its folder that no tile or state names any more, but only in a folder
  that already holds its `manifest.json`.
- The folder picker (the Choose folder button on the VRChat log page) is Windows' own and carries no text of ours, so it is not drawn.
- The tray menu's tooltip, the tray menu and the message boxes are stand-in cards, not Windows' own look (see above). The tray notice's static `Show` (which times it out and moves it to the corner of the screen) is not drawn.
- The headset's size on the page is a choice (1000 pixels per metre); only the sizes relative to each other are true.
- The Alerts, Overlay, Settings and Debug windows have a fixed height (1830, 1620, 1480 and 660 pixels), so a page that grows past it is cut off, and so are its card marks.
- Card marks cover cards with a heading. A change elsewhere on a page (a section heading) shows only as the caption's **Changed**.
- The sidebar is its own change area. Every picture of the main window keeps a hash of itself with the sidebar's rectangle painted
  over (`PageHash`), and a page's **Changed** compares that, so a changed version line or update state does not mark every page. The
  Sidebar row's pictures are the sidebar alone and compare as they are, so a sidebar change shows there. A before set saved before
  this has no such hash: its pictures are compared whole, sidebar included, until the next Save as before (the draw says so).
- Text times in the companion tiles use this PC's time zone.
- Not drawn, and what shows instead:
  - "No folder has been chosen." (`ClipsFolder.cs`) can never be reached in the app, so it has no picture. The Clips card's other
    problem lines are drawn.
  - The Windows message for a recording that will not start ("Windows would not start a recording on this machine:" and then the
    system's own text, `ScreenRecording.cs`) is Windows' wording, so it has no picture. The Clips card's other problems are drawn.
  - A VRChat log that is Healthy and one that is Quiet look the same in the app (`MainWindow.cs` treats them alike), so the log
    page and the sidebar have one picture for both: the position named "Reading, quiet" is the usual one.
  - Credits tiles: a person with a link and one without look the same, so there is no position for a link.
  - Debug, Sample screens: pinning any of the four samples looks the same, so "A sample is pinned" stands for all four.
  - Headset card, Hold time (`MainWindow.OverlayPage.cs`): only the usual choice is drawn, not the others.
  - Shortcut capture: Escape, or a press with no Ctrl or Alt, changes nothing in the app, so there is no picture of it.
  - The mouse wheel steps through positions over a chip only; over a picture it does nothing.
