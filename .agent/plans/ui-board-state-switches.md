# UI board: state switches (pull tabs)

Plan for `tools/ui-board`, 2026-12-05. Request: every state of every screen must be on the board, nothing hidden,
not cluttered, no empty space, "like the changed and removed marks, but a button that tweaks that thing in that area,
like pull tabs on a book".

Read for this plan: `Board.cs`, `Before.cs`, `Layouts.cs`, `Drawing.cs`, `Names.cs`, `Sizes.cs`, `Watch.cs`, `Program.cs`,
`Surfaces*.cs`, `README.md`. The state list (`.agent/plans/ui-board-states.md`) did not exist yet when this was written;
sizes below use the owner's estimate (40-80 switches, 100-200 positions, about 12 pages). The builder reads the list first
and re-checks the numbers.

Assumptions checked: (1) the watcher never loads Avalonia and draws by building a copy of the tool into
`%TEMP%\modbot-ui-board-render` and running it as a child process (Watch.cs); (2) a draw is single-threaded on the
process's main thread (`[STAThread]`, `SetupWithoutStarting`, `Dispatcher.UIThread`); (3) there is no HTTP endpoint that
asks for a draw, only `POST /save-before`. Not measured: the real time per picture; step 1 measures it.

## Decisions in one place

| # | Question | Recommendation |
|---|---|---|
| 1 | Interaction | Pull tabs on the top edge of each row's pictures (one strip per row). A tab is a switch; click flips it. |
| 2 | Draw | Pre-draw every position into its own PNG, in a second pass of the same child process. No on-demand drawing. |
| 3 | Before | `Save as before` keeps states too (same folder, same manifest). Changed marks and dots per state. |
| 4 | Swap | Whole picture swap. Tile keeps the size of its largest position, so a flip moves nothing. |
| 5 | Windows | A window the page opens (confirm, feedback draft, Ctrl K, shortcuts) is a position of that page, drawn over the page. A window that is not over the page (tray notice) is its own tile in one small row. |
| 6 | Data | Names and order in a new `States.cs`; the change that makes each position in `Surfaces*.cs`, same key. |

One rule shapes the rest: **a row shows one state at a time**. Picking a position on one switch puts the row's other
switches back to their first position. The pictures to draw are the sum of positions, not the product, and the owner's
list is all single changes anyway.

## 1. Interaction

### Where the switches sit

One strip per **row** (a row is already one surface: its VR and desktop pictures in both colour sets, or one companion
page). It sits on the row's heading line, to the right of the row name, with the tab shapes resting on the pictures' top
edge like index dividers. It adds no line: the heading line exists today. Rows without states look as they do now.

Why the row and not each picture: a flip changes all pictures of the row together (VR, desktop, both colour sets), so
four strips would be four copies of one control. Why not pinned to each card (alternative B below): see section 8.

```
Servers                         [Update: Ready v] [Servers: 3 paired v] [Window: none v]  [List]
                                 ____________________
+-----------------------------+  Now . Companion app . 900x660          Changed
|  Modbot        Servers      |
|  +-------------------+      |
|  | Update ready  [..]|      |    switch chip   = name + current position (lit blue when not the first one)
|  +-------------------+      |    amber dot     = this position differs from before (or is New)
|  | Cat Lounge   Live |      |    [List]        = every position shown inline (the table of contents)
|  ...                        |
+-----------------------------+
```

At the small end (slider 20 to 40 percent):

```
Alerts                     [States 11 v]        one chip; opens the list of switches and positions
+-------+
| tiny  |
+-------+
```

### How a flip works

- **Two positions**: click toggles.
- **Three or more**: click opens a small list under the chip (the positions, current one marked); click a position, or
  press its number; click outside closes. Mouse wheel over a chip steps through the positions.
- A lit chip shows its current position's label. A click on a lit chip's own "x" (or key `0`) goes back to the first position.
- A position the page never drew (still drawing, or failed) shows greyed with "drawing"; a failed one shows its error
  like a failed tile does today.
- A flip is instant: the picture and its marks are swapped from a position already loaded. The page preloads a position
  when the pointer enters its chip and the neighbours of the current one.

### Sizes

- Chips are fixed pixel size, they do not follow the size slider. Marks and pictures do, as today.
- The strip is as wide as the row's pictures (the heading line gets `width: 0; min-width: 100%`, so it wraps inside the row and never widens it, which is what would make empty space).
- It wraps to at most 2 lines; what does not fit, or any strip at a row width under about 320 px, collapses into one chip
  "States n" that opens the same list. The check runs after layout in `show()`.

### Enlarged view

The strip goes in the sticky header of the enlarged view, next to Before / Now / Both, in its **list** form (every
position visible, no menus), because there is room. Flipping there changes the enlarged pictures and the row on the page
underneath. Enlarging a flipped picture shows the flipped state (the enlarged view clones what is on the page).

### Before / Now / Both

The selected state is shared by the before and now sides, so Both always compares the same state. A position the before
set does not have shows the existing **New** box on the before side; a position only the before set has stays as a ghost
chip (struck through, "Removed") and shows the **Removed** box on the now side. Card marks (New / Changed / Removed) come
from the layout files of the state's two pictures, the same way as the base picture.

### What does this page have, and stepping through

- The chips are the answer at a glance: every switch of the row, with its current position.
- **List** (per row, and a header button "List" for the whole tab) shows every position of every switch inline as chips.
- Header button **Pull tabs** hides all strips, to see the plain board again. Kept in the browser like Marks.
- Optional last step: a **Sheet** chip at the end of a strip replaces the row's picture with a grid of all positions,
  small, each captioned. Only when asked, so there is never a wall of tiles.
- Keys (current row = the one under the pointer, or the one in the enlarged view):

| Key | Does |
|---|---|
| `]` / `[` | next / previous state of the row (flat order: first position, then switch 1's others, switch 2's, ...); past the end it goes back to the first position and moves to the next row on the page |
| `0` | row back to its first position |
| `N` / `Shift+N` | jump to the next / previous **changed** state on the tab (sets the row, scrolls to it); this is the review key |
| `Left` / `Right` | same as `[` `]`, in the enlarged view only (arrows scroll the page otherwise) |
| `B`, `Esc` | as today |

Changed by the owner, 2026-12-05 (set G): in the enlarged view Left and Right keep going from picture to picture; states step with `[` and `]` only, so the `Left` / `Right` row above no longer applies.

No hint text on the screen (CLAUDE.md: controls, not explanations); the keys go in the README.

## 2. Pre-draw or on demand

**Pre-draw.** Reasons, from the code:

- A draw is thread-bound to Avalonia's UI thread, which is the child process's main thread. The watcher has none by design
  (it must not hold the DLLs it rebuilds). On demand needs either a new child per request (dotnet start plus Avalonia
  setup, estimated 3-4 s per first look) or a long-lived draw server that must be killed and restarted on every rebuild
  (file locks) and loses its cache each time. Neither feels like flipping a page.
- The Changed marks, the amber dots, `N` and "what changed" all need every state drawn and hashed anyway.
- Disk and watch cost are small: gitignored, about 250 more PNGs of 50-150 KB (roughly 25-40 MB, doubled by the before set).

### Draw time (estimate)

Today: about 90 pictures in 15-25 s (about 0.2 s a picture, most of it per picture, a few seconds startup).
Added: 100-200 positions; companion positions are one picture each (whole pages cost more: card hashing), overlay-side
positions are 4 pictures each (VR and desktop, two colour sets). Guess 150-400 more pictures: **+35 to 100 s, middle about 60 s**.
Full draw about **80-90 s** (build time not included). Too slow to wait for on every save, so:

1. **Two passes in one child.** Pass 1 = today's tiles; it writes `manifest.json` and `board.html` as it does now, so the
   board is live after the usual 15-25 s. Pass 2 draws the states and rewrites the manifest after each tab's batch; the
   page's existing poll picks each batch up. A chip whose picture is not there yet is greyed ("drawing").
2. **Open tab first.** The page sends its open tab on the manifest poll (`manifest.json?t=...&tab=companion-app`); the
   watcher passes `--first <tab>` to the next child. The tab you look at is complete first.
3. **Skip writing what did not change** (already how tiles are written), so unchanged PNGs trigger nothing.
4. If measured full time is over about 45 s: **shards**. The watcher starts 3 children, each `--tabs a,b`, each writing
   `manifest.<n>.json`; the watcher merges them into `manifest.json`. Skia software drawing is CPU-bound and the board is
   per-tab independent, so about 3x on a 4-core machine. Not first, because a merge is new moving parts.

## 3. Before / after

- `Save as before` copies what the manifest names, as now, and the manifest now also names the states. Each state keeps its
  PNG and its `.layout.json`. Disk: roughly the base set times 3. That is the size, not an explosion: about 40 MB in a
  gitignored folder, copied in about 1-2 s.
- A position whose picture hash equals the first position's is stored once (as "same as default") and listed by the draw as
  **no visible change**. That is a free lint: a switch that changes nothing is a bug in the snapshot change.
- File name: `<tile-id>~<switch>~<position>.png`, layout `<same>.layout.json`. The manifest entry has the same fields as a
  tile plus `State = { Switch, SwitchName, Position, PositionName, Order }`, so a before picture keeps its names after the
  code that made it is gone (as `Place` does for tiles).
- Compare: same key in the before manifest. Present and different hash: **Changed**; missing: **New**; only in before:
  **Removed**. Card marks from the two layout files, `Layouts.Compare` unchanged.
- Folding old tiles into switches (Dictate states, chat empty / conversation / error, Servers none paired, SteamVR off)
  would make the old tiles Removed and the new positions New. Prevent it: a position may say `Was: "button-dictate-listening"`,
  and the compare uses that before picture for the position. Without that the first review after the change is all noise.
- The first save after this feature lands makes every position "New" once; that is expected and the owner presses
  `Save as before` after a first look.

## 4. Swap the whole picture, and height changes

- **Whole picture.** The draw needs the whole window anyway (a card's state can change the sidebar, a banner, the
  heading, the page height), so cutting a region saves nothing on disk and risks a hash or edge mismatch. Card rectangles
  stay for marks only.
- **Height changes.** Companion windows are fixed height per tile (660, 1380, 1460, 1800), so most flips keep the size. Overlay pictures
  can differ. The tile keeps the size of its largest position with hidden spacer images (the `.space` mechanism of
  `Board.Space`, used with the tallest and the widest position of the row, usually one picture), so a flip moves nothing, the same
  rule as before and now. A position much bigger than the rest would leave a gap under the small ones: if the list has such
  an outlier, give it `Reserve: false` and let the tile resize for that one position.
- Fixed window heights cut off a page that grows (README Limits). A state that adds a card to Alerts, Overlay or Settings can run
  past 1800 / 1460 / 1380. Step 1 checks each page's height against its tallest state and raises the constants.

## 5. Separate windows

- **Windows the page opens** (quit confirm, feedback draft, Ctrl K palette, shortcuts sheet): a position of the page they open from
  ("Window: none | Quit confirm | Feedback draft | Ctrl K | Shortcuts"). The picture is the page with the window drawn over it:
  the page's frame, a dim layer when the window is modal, the window's own picture at the place the app puts it
  (`Drawing.Draw` over a `Canvas`, like `Cut` already does; each window's `CaptureRenderedFrame` works as it does for the page).
  This is how a moderator sees it, and it needs no extra tile.
- **Where it sits**: read the child's position from the headless platform if it honours `CenterOwner`; if it does not, one
  constant per window (centred, or top-centred for the palette), found against a real screenshot once. Step 1 checks this
  on the confirm window before anything else depends on it.
- **A window that is not over the page** (tray notice, tray menu): one small row "Pop-ups and tray" at the end of the
  companion tab with its own tiles. That is the only place new tiles are added.
- If the palette is a control inside the main window and not a window, it is drawn as a position the same way (open it,
  capture the window).

## 6. Data shape and file-by-file changes

```csharp
// States.cs (new): names, order, first position is the default and shares the base picture.
internal sealed record Position(string Id, string Name, string? Was = null, bool Reserve = true);
internal sealed record Switch(string Id, string Name, string Group, IReadOnlyList<Position> Positions);

// Names.cs: Row gets Switches. The helpers One / Both / Vr / Desktop take them as an optional last argument.
One("companion-servers", "Servers", States.Servers)
```

```csharp
// States.cs, one list per row: a few lines per switch
public static readonly Switch[] Servers =
[
    new("update", "Update", "Page", [P("none", "Nothing new"), P("ready", "Ready to install"), P("downloading", "Downloading"), P("failed", "Download failed")]),
    new("servers", "Servers", "Servers", [P("three", "Three paired"), P("none", "None paired", Was: "companion-servers-empty")]),
    new("window", "Window", "Windows", [P("none", "None"), P("quit", "Quit confirm"), P("palette", "Ctrl K")]),
];
```

```csharp
// Surfaces.Companion.cs: the change, keyed "<tile>/<switch>/<position>", next to the tile's draw.
State("companion-servers/update/ready", s => s with { Update = UpdateStatus.Ready("1.4.0") });     // snapshot change
State("companion-servers/servers/none", s => s with { Servers = [] });
Setting("companion-settings/clips/off", s => s with { Clips = s.Clips with { Settings = new(On: false, Minutes: 4) } }); // settings change (same shape, own name for the reader)
Window("companion-servers/window/quit", w => OpenQuitConfirm(w));                                    // window opened over the page
```

- `State` / `Setting` run the tile's own draw with the snapshot changed: the draw for a companion tile is already
  `MainWindowOn(row, height, snapshot)`, so the helper only passes `change(MadeUpSnapshot())`. For overlay tiles the same
  helper takes the `OverlayScreen`, `ButtonScreen` or settings and runs through `Both(...)`, so all four pictures come out.
- A startup check, like today's "nothing draws it": every declared position has a change, every change has a position, ids
  are file-name safe and unique, and the first position of a switch has no change. The message names the key.
- Nothing may write real settings or files: changes are made in memory on the made-up snapshot. Draws share statics
  (`Ui.T.Palette`, `Brand`), so after pass 2 the child redraws one base tile and compares its hash with pass 1; a mismatch
  is printed as a warning (a state left something behind).

### Files

| File | Change |
|---|---|
| `States.cs` (new) | `Position`, `Switch`, the lists per row, flat-order helper, key helper |
| `Names.cs` | `Row` gets `Switches`; helpers take them; folded tiles removed (Dictate states, chat states, Servers: none paired, SteamVR: headset overlay off) |
| `Surfaces.cs` | registry of state draws, the startup check, `State` / `Setting` / `Window` helpers |
| `Surfaces.Companion.cs`, `.Desktop.cs`, `.Vr.cs` | the changes, next to each tile's draw; window compositing helper in `Drawing.cs` |
| `Drawing.cs` | `Over(page, window, modal, place)` for windows opened over a page |
| `Board.cs` | pass 2; manifest `states`; per row JSON data (positions, src, size, hash, marks HTML before and now, spacer picks); strip, list, popup, keys, localStorage `flips`; re-apply flips after a refresh; header buttons Pull tabs and List |
| `Layouts.cs` | file names for states; `Compare` unchanged |
| `Before.cs` | `Copy`, `Save`, `WithRemoved` (ghost chips) and `Was` for states; seed untouched |
| `Watch.cs` | `?tab=` on the manifest poll, `--first <tab>` to the child, later shards and merge |
| `Program.cs` | `--first`, later `--tabs` |
| `Sizes.cs` | no change (a position's width goes through `Shown` as a picture's does) |
| `README.md` | states, keys, "Add a state" (2 lines), limits |

The page keeps the DOM small: only the first position's `<img>` is in the page; the other positions live in a
`<script type="application/json">` blob per row and are swapped in on flip. A refresh replaces `#board` as today, then
`show()` re-applies `state.flips`; the figure's `data-hash` includes the row's state hashes so a redrawn state repaints.

## 7. Builder steps (each about 100 tool calls or fewer), in order

1. **Plumbing and the one risky thing.** `States.cs`, registry + startup check, state file names, pass 2 in `Render`,
   manifest `states`, layouts per state. Prove it with 3 switches on `companion-servers` (snapshot change) and the quit confirm
   as a window over the page (`Drawing.Over`). Print time per picture and the total. Check determinism (base hash after pass 2).
   Decide the compositing offset constants. Report the real numbers; this moves the estimates in section 2.
2. **The page: strip and flip.** JSON blob, chips, toggle and list, flip with marks and sizes, `--w` per position, spacers,
   Before / Now / Both with New and Removed boxes, amber dots, enlarged view with the list form, localStorage, refresh
   re-apply. Browser check (below).
3. **Keys, List, Pull tabs, collapse.** `[ ] 0 N`, arrows in the enlarged view, row cursor, header buttons, collapse rule at
   small sizes and widths, wheel stepping. Optional Sheet chip here.
4. **Draw speed and before set.** Two passes live with the poll, `--first`, partial manifests; `Before.Save` / `Copy` / `WithRemoved`
   for states and `Was`; README. Add shards only if section 2's number is over about 45 s.
5. **Fill in the states** from `ui-board-states.md`, in parallel batches by area, each builder owning separate files:
   (a) Companion pages: Servers, Audit Log, SteamVR, VRChat log, Debug, Credits; (b) Alerts, Overlay, Settings (whole pages,
   cards: check page heights); (c) overlay panels, button panel, Dictate, notifications, chat, in `Surfaces.Vr.cs` / `.Desktop.cs`;
   (d) windows over pages and the "Pop-ups and tray" row. Fold the old tiles into switches here, with `Was`.
6. **Review pass**: every position draws, none says "no visible change" by accident, the tab draw time, then the owner's look.

## 8. Alternative B: tabs pinned at the cards

The tabs hang on the picture's right edge, each one level with the card it changes (card rectangles from `PageCards`), so
"Update" sits next to the update banner, "Clips" next to the Clips card.

- Better: the strongest link between switch and place; very close to the book picture.
- Worse: only the whole-page pictures (Alerts, Overlay, Settings) have card rectangles, so the other pages (Servers, SteamVR,
  overlay panels) still need a strip; tabs of cards close together collide and have to be pushed apart; at 20-40 percent the
  tabs are taller than the cards; the rail is 22-110 px of width beside every picture; it is two controls to build and test.
- Use it later, if wanted, only in the enlarged view, where a picture is at its own size and there is room: the same chips,
  placed by card rectangles instead of in the header. The data (switch, position) does not change, so the choice can be
  made after step 3.

## 9. Risks and what to check

| Risk | Check |
|---|---|
| Draw time grows to 80-90 s | step 1 numbers; open tab first; shards if over 45 s |
| A state leaves static data behind and changes later pictures | base hash after pass 2 equals pass 1; run the draw twice and compare hashes |
| Window position over the page is a guess | compare the confirm window composite against a real screenshot of the app once |
| Flip while a refresh runs | flip, then save a source file, wait for the refresh: the same state is still showing, picture and marks right |
| Page gets slow with 250 pictures | DOM holds the first position only; open DevTools, count `img` nodes (about the same as today), a flip takes under 100 ms |
| Strip widens a row (empty space) | rows of small pictures at 20 and 40 percent: no empty column beside a picture; strip wraps or collapses |
| Marks off after a flip | Changed / New / Removed outlines sit on the right cards for a state with a different height |
| Both mode | flip with Both on: before and now show the same state; a New position shows New on the left |
| Enlarged view | flip inside it, B key, Esc; the page underneath changed too |
| Keys steal typing | none fire in an input; `[` `]` do nothing on a row with no states |
| Before set growth | folder size after `Save as before`; copy time |
| Tall state past a fixed window height | each whole page's tallest state fits |
| Blank result when a position fails | a failing position shows its error in its chip's list and the others work |

Browser checks (Playwright, no sign-in, `http://localhost:5190/`): open each tab at its default size and at 20 and 200 percent;
flip one two-position and one four-position switch; flip then Both then B; `]` through one row to the end and into the next;
`N` after `Save as before` plus a source edit; Pull tabs off and on; List on; enlarged flip; reload with a flip chosen
(the choice should be kept); a screenshot of the first view of every tab for the owner.

## Open questions for the owner

1. One state at a time per row (no combining "Update ready" with "Server stopped")? A: yes, one at a time (recommended). B: also build a few named combinations when asked.
2. Windows the page opens (quit confirm, feedback draft, Ctrl K, shortcuts) shown over the page as a position? A: yes (recommended). B: each as its own tile.
3. Fold the existing Dictate, chat and "none paired" / "headset overlay off" tiles into switches? A: yes, the old pictures keep acting as their before pictures (recommended). B: leave them as tiles and add switches only for new states.
