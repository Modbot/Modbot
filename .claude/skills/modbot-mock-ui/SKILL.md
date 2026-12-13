---
name: modbot-mock-ui
description: Build pictures of Modbot's screens (app pages, tables, badges, stats, case files, the SteamVR overlay, Discord cards) from the mock UI kit instead of real screenshots, and copy a new real component into the kit. Use for marketing images, posters, the brochure, docs illustrations, or whenever someone asks for a "screenshot" of Modbot that will be shown to the public.
---

# Modbot mock UI kit

Pictures of Modbot that leave the team are drawn, not screenshotted. A real screenshot carries real
members' names, avatars and bans into a public channel. The kit draws the same screens from the
app's own tokens and component styles, filled with a made-up group.

## Files

| Path | What it is |
|---|---|
| `explore/design/ui-kit/kit.css` | Tokens and every mock component, as plain CSS classes (`mb-*`, `dc-*`) |
| `explore/design/ui-kit/gallery.html` | One of every component, in light and dark. Copy blocks from here |
| `explore/design/render.py` | Photographs every `[data-shot]` element at 2x into `explore/design/marketing/out/` |
| `tools/ui-board/` | A real render of the companion and VR screens from made-up data (`dotnet run --project tools/ui-board -c Release`). Use it when a picture must be the real client, not a copy |
| `src/Modbot.Landing/Web/src/mock/`, `visuals/` | The landing site's React mocks and the sample evening the kit's names come from |

## Using a component

1. Wrap it in `<div class="mb dark">` (or `mb` for light). Add `roomy` for comfortable density,
   which reads better when the picture is shown smaller than a real screen.
2. Copy the block from `gallery.html`. Keep the class names; change only the words and numbers.
3. Link `../ui-kit/kit.css` from the page. Fonts come from Google Fonts while rendering.
4. Put `data-shot="<file-name>"` on the element to export and run `python explore/design/render.py <part-of-page-name>`.

## The cast (never real people)

The group is **Lantern Social**. People: Oto (moderator, Trusted User), Wren (staff, Known User),
Kiri, Sable, Haze, lumen_, mossfox, pebble, Juniper.exe, TeaSpoon (New User, flagged), NovaDrift
(Nuisance, banned). Worlds: Lantern Harbor (#48213, 32 cap), Quiet Orbit Lounge, Pixel Karaoke Hall.
Numbers: 4,987 members, 18,412 known. Avatars are gradient circles `mb-av av-1` … `av-8` with an
initial, never a real picture. Ids and instance numbers are made up; never paste one from the live
site.

## Reading a real component to build its mock

Every mock must match what the app draws. Before you draw a component that is not in the kit yet,
read the real one. The order:

1. **Find it.** Pages are in `src/Modbot.Web/src/pages/`, shared pieces in
   `src/Modbot.Web/src/components/` (primitives in `components/ui/`), the sidebar in
   `src/Modbot.Web/src/lib/nav.ts`. Companion and overlay: `src/Modbot.Overlay/`,
   `src/Modbot.Companion.App/`. Discord cards: `src/Modbot.Discord/**/` (for example
   `Instances/InstanceCard.cs` builds the live instance card).
2. **Read its classes, not its look.** Tailwind classes name tokens: `bg-strip`, `text-muted-foreground`,
   `border-(length:--hairline)`, `rounded-sm`. Map each to the token in `kit.css`. Variants live in
   `*-variants.ts` files (`badge-variants.ts`, `button-variants.ts`).
3. **Read its words.** Labels, column names and empty states come from the component or from the
   API's field names. Use them exactly: "Needs a decision", "People here now", "Who can join".
   Do not invent a label the app does not have.
4. **Read its data shape.** The props or the DTO say what a row can hold (a trust rank, a source,
   a count). A mock row only shows what a real row could.
5. **Look at it, then close it.** Open the running app (the local stack at `http://localhost:8080`,
   or the user's own site if they point you at it) to see spacing and order. Screenshots taken for
   this stay in your scratchpad; they are never committed and never used in marketing.
6. **Add it to the kit.** New CSS goes in `kit.css` under a comment naming the source file. Add one
   example to `gallery.html` in both themes. Keep values as tokens; a hex that is not a token is a
   bug, except VRChat's own trust-rank colours and Discord's own colours inside `dc-*`.

## Keeping the kit honest

- When `src/Modbot.Web/src/index.css` tokens change, change the `.mb` and `.mb.dark` blocks.
- When a component's words change in the app, change them in the gallery and in every marketing
  page that uses it (`grep` the old words under `explore/design/`).
- Trust-rank colours come from `src/Modbot.Web/src/lib/trustRank.ts`; Nuisance is the `warn` badge.
- No mascot beside a ban record, evidence or an error (brand spec §2).
