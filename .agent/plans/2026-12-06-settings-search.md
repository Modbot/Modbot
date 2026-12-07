# Search finds settings (GitHub issue #52)

Written 2026-12-06 on a branch off staging. Plan first, then the build.

## Goal

Typing "join gate", "automod", "birthdays", "ban reasons", "evidence", "purge" or "ko-fi" in Ctrl K
finds the settings topic or card, and opens Settings at that topic, scrolled to the card. Settings
gets a search box above its topic list that finds the same things.

## What exists today

- `src/Modbot.Web/src/components/CommandPalette.tsx` matches pages (`NAV`), the page's keys, actions
  and, from the server, people and worlds. A settings topic or card is none of those, so it says
  "Nothing matches".
- The topics are the `TABS` list in `pages/Settings.tsx` (id, label, heading, permission). The id is
  the hash in `/settings#evidence`.
- The cards are `<SettingsCard title="...">` in about 60 files under `components/settings/` (and
  `components/staffRoles/`). Nothing lists them; each title is a literal in its own file.
- AI, API and People and roles have a row of sub-tabs, picked by the second part of the hash
  (`#ai/chat`). Some cards sit in a folded `Disclosure` on the Server topic.

## Build

1. **One list.** New `src/lib/settingsTopics.ts` holds the topics (moved out of `Settings.tsx`,
   same ids, labels, headings and permissions) and, under each topic, the titles of its cards, with
   the sub-tab or fold a card sits in. It has no React in it, so the Node test runner loads it.
   It also holds the search over it: `settingsEntries(me)` (only topics the person may open) and
   `findSettings(me, typed)`, ranked by `matchRank` from `lib/nav.ts`, the palette's own ranking.
2. **Opening a card.** New `src/lib/settingsAim.ts`: `openSettingsEntry(entry)` goes to
   `/settings#topic[/sub]` and notes which card was asked for. `SettingsCard` scrolls itself into
   view when it mounts (or already is) and is the asked-for card of the open topic; a folded
   `Disclosure` opens when the card is inside it. Mount-driven, so a card that draws after its data
   loads is still found. The note times out after 10 seconds.
3. **Ctrl K.** `CommandPalette.tsx` adds a "Settings" group of matching topics and cards (two
   characters or more, at most 12 rows) after the matching pages.
4. **Settings search box.** `Settings.tsx`: a search box above the topic list. Typing swaps the
   list for the matching topics and cards (same `findSettings`); empty text shows the list as now.
   On a phone it is part of the list screen.
5. **Docs.** A new page `docs/content/docs/search.mdx` (Ctrl K and the Settings search box), listed
   in `meta.json`, linked from the Introduction and from Appearance, which already mentions the
   palette. Nothing on `not-built-yet.mdx` covers it.

## Tests (written, not run, per CLAUDE.md)

`tests/settingsSearch.test.ts`:
- Every literal `<SettingsCard title>` in the settings folders is in the list, and every listed
  title is in the source, so a new card without a list entry (or a renamed one) fails the test.
- The seven example searches find their topic or card; a person without the permission finds none.
- Sub-tab and fold on the entries; the address built for an entry.
- The aim: right card and topic claims it once, wrong topic or old note does not.
- Source checks: the palette uses `findSettings`; the search box is above the topic list in Settings.

## Not done here, on purpose

- The insight cards on AI → Insights take their titles from the server (`stored.kinds`), so they
  cannot be listed ahead of time; the Insights card is listed.
- A card that only draws under a condition (for example Twitch "Live") opens its topic but cannot
  scroll when the condition is false.
- No browser run in this headless pass; phone width is by layout reasoning only.
