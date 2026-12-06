# UI board

A developer tool, not part of Modbot. One local web page that shows every Modbot client screen side
by side, drawn from made-up data, and redraws itself a few seconds after a source file is saved.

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

## What it shows

One tab per area, across the top:

| Tab | What | Where it is drawn |
|---|---|---|
| Overlay | The main panel: Instance list, Audit Log, Rank choices open, and the desktop window with Edit mode on (the lock and hand bar below the list) | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Button panel | The Hide and Show panel (headset), the desktop's show and hide button, and the Dictate button's states | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Notifications | The pop-ups | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Chat | The chat pop-up | `Surfaces.Vr.cs`, `Surfaces.Desktop.cs` |
| Companion app | The main window's pages and the sidebar's section list; Alerts, Overlay, Settings and Debug as whole pages | `Surfaces.Companion.cs` |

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
  layout files shows no card marks, only the caption's.
- **Save as before** replaces the before pictures with the current ones, after asking. The page shows them once
  the tool has drawn again, a few seconds later. It needs `--watch` running, and works only from the board's own
  page on this PC.
- **Size** scales the whole tab. Each tab starts at the share that fits it on one screen (`DefaultPercent`
  in `Names.cs`) and remembers where it was left.
- A surface's headset picture and desktop picture are side by side in one row, under the surface's name.
- Click a picture to see it at its own size, with its name above it; Escape or a click closes it. The **Left** and
  **Right** keys, or the arrow buttons at the edges, go to the previous and next picture of the tab, in the order the
  tiles show, and round from the last to the first.
- **State switches** stand on the heading line of a row that has states. A row narrower than 320 pixels, or one whose
  switches would take more than two lines, shows one **States** switch instead. The mouse wheel over a switch steps
  through its positions.
- **List** shows every position of every switch in sight: on one row, or with the header button on the whole tab.
  **Pull tabs** (on at the start) hides all switches when off.
- State keys, for the row under the pointer (marked by a bar beside its name) or the row of the enlarged picture:
  **]** and **[** go to the next and previous state (past the last, on to the next row), **0** goes back to the first.
  **N** and **Shift+N** jump to the next and previous state on the tab that differs from the before pictures.
- The tab, the colours choice, the before choice, the marks, Pull tabs and List switches, each tab's size and each
  row's switch position are kept in the browser and stay through the live refresh.

## Before pictures

They are in one folder, `before/` inside the output folder (`tools/ui-board/out/before/`, gitignored), with the
`manifest.json` of the draw they came from, so pictures match tiles by name, and the layout file of each whole-page
picture (`<id>.layout.json`: where each card is and a hash of its pixels). A draw never writes into it: only
**Save as before** and `--save-before` do. When there is no `before/` yet and the output folder holds a
`before-2026-12-04/` copy, the first draw copies that in and leaves it as it is.

Saving builds the new set in `before.tmp/` and keeps the old one in `before.old/` until the new one is in
place. A save that stopped between the two is put right by the next draw or save, which renames
`before.old/` back to `before/`.

A save is refused, and the before pictures stay as they are, when:

- nothing has been drawn into the output folder yet;
- the last draw stopped part-way (`drawing.unfinished` is still there): draw again;
- a tile failed to draw or its picture is missing: fix it and draw again;
- `before/`, `before.tmp/` or `before.old/` holds files but no `manifest.json`, so they are not the tool's own;
- a file in `before/` is held open by another program.

`--save-before` prints why and exits with 2; the page's button says it could not save, and the console where
`--watch` runs says why.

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

## Limits

- The data is made up. Nothing here reads a server, a log or VRChat.
- Moving Dictate states: the VR tiles are drawn part-way round (step 2 of 8); the desktop tiles show the window's own picture at its first step, so a moving state can differ between the two only by that step.
- The desktop Dictate tiles are the overlay window's title strip, cut where the strip ends.
- The companion's pop-ups, tray menu and command palette are not on the board.
- The headset's size on the page is a choice (1000 pixels per metre); only the sizes relative to each other are true.
- The Alerts, Overlay, Settings and Debug windows have a fixed height (1830, 1490, 1420 and 660 pixels), so a page that grows past it is cut off, and so are its card marks.
- Card marks cover cards with a heading. A change elsewhere on a page (the sidebar, a section heading) shows only as the caption's **Changed**.
- Text times in the companion tiles use this PC's time zone.
