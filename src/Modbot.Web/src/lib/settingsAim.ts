// Relative, with the extension, like lib/nav.ts: the Node test runner loads this file.
import { go } from './router.ts'
import { entryAddress, type SettingsEntry } from './settingsTopics.ts'

/**
 * Which card a search result asked for, until that card has scrolled into view.
 *
 * Settings draws one topic at a time and a card draws once its data has loaded, so there is no
 * moment when "scroll to it now" is right. Instead the answer is noted here and each
 * `SettingsCard` asks, as it mounts, whether it is the one (`claim`). A card that is already on
 * screen hears of it through `whenAimed`. The note is dropped after `LIFE_MS`, so a card that never
 * draws (a Twitch card for an account that cannot go live) does not scroll some later card.
 */
const LIFE_MS = 10_000

let aim: { entry: SettingsEntry; until: number } | null = null
const listeners = new Set<() => void>()

/** Note the card an entry names, and wake the cards and folded sections already on screen. */
export function aimAt(entry: SettingsEntry, now = Date.now()) {
  aim = entry.card === null ? null : { entry, until: now + LIFE_MS }
  listeners.forEach((listener) => listener())
}

/**
 * Whether the card with this title, in this topic, is the one asked for. True once: the note is
 * used up, so the card scrolls once and a later card of the same name does not.
 */
export function claim(title: string, topic: string, now = Date.now()): boolean {
  if (!aim || now > aim.until || aim.entry.card !== title || aim.entry.topic !== topic) return false
  aim = null
  return true
}

/** Whether the asked-for card is in the folded section with this label, which should open for it. */
export function wantsOpen(label: string, now = Date.now()): boolean {
  return aim !== null && now <= aim.until && aim.entry.inside === label
}

/** Calls `listener` each time a card is asked for; returns the way to stop. */
export function whenAimed(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

/**
 * Opens Settings at the entry's topic and sub-tab, and scrolls to its card if it has one.
 *
 * `go` raises `popstate`, which Settings listens for. The sub-tab rows (AI, API, People and roles)
 * listen for `hashchange` only, which a pushed entry does not raise by itself, so it is raised here
 * for them.
 */
export function openSettingsEntry(entry: SettingsEntry) {
  aimAt(entry)
  go(entryAddress(entry))
  window.dispatchEvent(new HashChangeEvent('hashchange'))
}
