import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { test } from 'node:test'
import type { CurrentUser } from '../src/lib/api.ts'
import { aimAt, claim, wantsOpen } from '../src/lib/settingsAim.ts'
import { entryAddress, findSettings, settingsEntries, TOPICS } from '../src/lib/settingsTopics.ts'

const person = (...permissionNames: string[]) => ({ permissionNames }) as unknown as CurrentUser

const administrator = person('Administrator')

/** Every .tsx file under a folder, for reading the source the way a person would. */
function sources(folder: string): string[] {
  const found: string[] = []
  for (const entry of readdirSync(folder, { withFileTypes: true })) {
    const path = join(folder, entry.name)
    if (entry.isDirectory()) found.push(...sources(path))
    else if (entry.name.endsWith('.tsx')) found.push(path)
  }
  return found
}

/** The titles written out in full on a SettingsCard or SweepCard; a title worked out in code is not here. */
function writtenTitles(): Set<string> {
  const titles = new Set<string>()
  const folders = [join(import.meta.dirname, '../src/components/settings'), join(import.meta.dirname, '../src/components/staffRoles')]

  for (const folder of folders) {
    for (const file of sources(folder)) {
      for (const match of readFileSync(file, 'utf8').matchAll(/<(?:SettingsCard|SweepCard)\b[^]*?\btitle=(?:"([^"]+)"|\{)/g)) {
        if (match[1]) titles.add(match[1])
      }
    }
  }

  return titles
}

const listedTitles = (): Set<string> =>
  new Set(TOPICS.flatMap((t) => t.cards.map((c) => (typeof c === 'string' ? c : c.title))))

test('every card written in the settings folders is in the one list or is a topic', () => {
  const listed = listedTitles()
  const topics = new Set<string>(TOPICS.map((t) => t.label))

  const missing = [...writtenTitles()].filter((title) => !listed.has(title) && !topics.has(title))
  assert.deepEqual(missing, [], 'add these card titles to TOPICS in lib/settingsTopics.ts')
})

test('every title in the one list is a card that is written somewhere', () => {
  const written = writtenTitles()
  const topics = new Set<string>(TOPICS.map((t) => t.label))

  // A title worked out in code, or one a topic shares, is not in the source as a plain string.
  const orphans = [...listedTitles()].filter((title) => !written.has(title) && !topics.has(title))
  assert.deepEqual(orphans, [])
})

test('Ctrl K and the search box find the topics and cards by what they are called', () => {
  const first = (typed: string) => findSettings(administrator, typed)[0]

  assert.equal(first('join gate')?.card, 'Join gate')
  assert.equal(first('join gate')?.topic, 'discord')
  assert.equal(first('automod')?.card, null)
  assert.equal(first('automod')?.topic, 'automod')
  assert.equal(first('birthdays')?.card, 'Birthdays')
  assert.equal(first('ban reasons')?.card, 'Ban reasons')
  assert.equal(first('ban reasons')?.topic, 'moderation')
  assert.equal(first('evidence')?.card, null)
  assert.equal(first('evidence')?.topic, 'evidence')
  assert.equal(first('purge')?.topic, 'purge')
  assert.equal(first('ko-fi')?.topic, 'kofi')
  assert.equal(first('ko-fi')?.card, null)
})

test('the topic a card sits in is another name for it', () => {
  const found = findSettings(administrator, 'discord birthdays')
  assert.ok(found.some((e) => e.card === 'Birthdays'))
})

test('nothing typed finds nothing', () => {
  assert.deepEqual(findSettings(administrator, ''), [])
  assert.deepEqual(findSettings(administrator, '   '), [])
})

test('the limit cuts the list short', () => {
  assert.equal(findSettings(administrator, 'settings', 5).length, 5)
})

test('a topic is listed once, even when a card is named like it', () => {
  const topics = settingsEntries(administrator).filter((e) => e.card === null)
  assert.equal(topics.length, TOPICS.length)
  assert.equal(settingsEntries(administrator).filter((e) => e.topic === 'automod' && e.card === 'AutoMod').length, 0)
})

test('somebody is only offered what they may open', () => {
  assert.equal(findSettings(person('ManageUsers'), 'join gate').length, 0)
  assert.equal(findSettings(person(), 'automod').length, 0)
  assert.ok(findSettings(person('ManageSettings'), 'join gate').length > 0)
})

test('a card that asks for more than its topic is left out for somebody without it', () => {
  const staff = findSettings(person('ManageUsers'), 'new staff checklist')
  assert.equal(staff[0]?.card, 'New staff checklist')
  assert.equal(staff[0]?.sub, 'new-staff')

  assert.equal(findSettings(person('ManageRoles'), 'new staff checklist').filter((e) => e.card !== null).length, 0)
})

test('an entry opens Settings at its topic, and at its sub-tab when it has one', () => {
  const chat = findSettings(administrator, 'chat').find((e) => e.topic === 'ai' && e.card === 'Chat')
  assert.ok(chat)
  assert.equal(entryAddress(chat), '/settings#ai/chat')

  const topic = findSettings(administrator, 'evidence')[0]
  assert.equal(entryAddress(topic), '/settings#evidence')
})

test('a search result asks for one card, once', () => {
  const entry = findSettings(administrator, 'join gate')[0]
  const now = 1_000_000

  aimAt(entry, now)
  assert.equal(claim('Join gate', 'moderation', now + 1), false, 'another topic')
  assert.equal(claim('Birthdays', 'discord', now + 1), false, 'another card')
  assert.equal(claim('Join gate', 'discord', now + 1), true)
  assert.equal(claim('Join gate', 'discord', now + 2), false, 'used up')
})

test('a search result that nobody drew within ten seconds is forgotten', () => {
  const entry = findSettings(administrator, 'join gate')[0]
  const now = 2_000_000

  aimAt(entry, now)
  assert.equal(claim('Join gate', 'discord', now + 10_001), false)
})

test('a folded section opens for a card inside it, and for no other', () => {
  const entry = findSettings(administrator, 'machine usage').find((e) => e.card === 'Machine usage')
  assert.ok(entry)
  const now = 3_000_000

  aimAt(entry, now)
  assert.equal(wantsOpen('Storage and machine usage', now + 1), true)
  assert.equal(wantsOpen('Sync timings', now + 1), false)
  assert.equal(wantsOpen('Storage and machine usage', now + 10_001), false)
})

test('asking for a topic alone notes no card', () => {
  aimAt(findSettings(administrator, 'evidence')[0], 4_000_000)
  assert.equal(claim('Evidence', 'evidence', 4_000_001), false)
})

test('the palette and the settings page read the one list', () => {
  const root = join(import.meta.dirname, '../src')
  const palette = readFileSync(join(root, 'components/CommandPalette.tsx'), 'utf8')
  const page = readFileSync(join(root, 'pages/Settings.tsx'), 'utf8')

  assert.ok(palette.includes('findSettings'))
  assert.ok(page.includes('findSettings'))
  assert.ok(page.includes("from '@/lib/settingsTopics'"))
})

test('the search box sits above the topic list', () => {
  const page = readFileSync(join(import.meta.dirname, '../src/pages/Settings.tsx'), 'utf8')

  const box = page.indexOf('type="search"')
  const list = page.indexOf('aria-label="Settings"')
  assert.ok(box !== -1 && list !== -1 && box < list)
})
