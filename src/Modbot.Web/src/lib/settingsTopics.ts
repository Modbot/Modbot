// Relative, with the extension, for the same reason as lib/nav.ts: the Node test runner resolves
// neither the '@/' alias nor an extensionless path, and what the search finds is worth a test.
import type { CurrentUser } from './api.ts'
import { matchRank } from './nav.ts'
import { can, canAny } from './permissions.ts'

/**
 * A card in a topic: its title, or an object when it needs more said about it.
 *
 * `sub` is the sub-tab it sits in (the second part of `#ai/chat`), `inside` the folded section it
 * is drawn in (the label of its `Disclosure`), and `needs` the permissions it asks for beyond its
 * topic's, all of them.
 */
type CardSpec =
  | string
  | {
      readonly title: string
      readonly sub?: string
      readonly inside?: string
      readonly needs?: readonly string[]
    }

type TopicSpec = {
  readonly value: string
  readonly label: string
  readonly group: string
  readonly needs: readonly string[]
  readonly cards: readonly CardSpec[]
}

/**
 * The Settings topics, in order, under the heading each is listed beneath, and the title of every
 * card in each. The id is what `/settings#evidence` names, so a pasted link opens that topic.
 * Adding a topic means one entry here and one line in `Panel` of pages/Settings.tsx.
 *
 * This is the one list the topic list, Settings' search box and Ctrl K all read, so a card is found
 * by listing its title here. tests/settingsSearch.test.ts reads the settings folders and fails for
 * a `SettingsCard` title that is not listed, and for a listed title that no card has.
 *
 * The order is the owner's, not the build order: what the group runs on first, the install itself
 * near the end, and the developer tools last. Fourteen tabs in one row did not fit a desk and
 * showed three on a phone (settings review 2026-09-27 §1.1).
 *
 * `needs` is the permission a topic asks for. Most are a setting of the deployment and ask for
 * Manage settings; People and roles is Modbot's own accounts and roles, which are managed by their
 * own two permissions (accounts and access design §3, §4); Purge a person asks for Administrator,
 * the permission evidence storage design §14 already gives it. Paired companions opens for
 * somebody who may pair one (their own) or who manages users (everybody's).
 *
 * Not listed: the insight cards on AI → Insights, whose titles come from the server.
 */
export const TOPICS = [
  {
    value: 'moderation',
    label: 'Moderation',
    group: 'Your group',
    needs: ['ManageSettings'],
    cards: ['Ban reasons', 'Ban limits', 'Repeat offenders', 'Flagged', 'Problem avatars'],
  },
  {
    value: 'automod',
    label: 'AutoMod',
    group: 'Your group',
    needs: ['ManageSettings'],
    cards: ['AutoMod', 'AI tools', 'Term lists', 'AI topics', 'Try it'],
  },
  { value: 'auto-invites', label: 'Auto-invites', group: 'Your group', needs: ['ManageAutoInvites'], cards: ['Auto-invites'] },
  {
    value: 'automatic-roles',
    label: 'Automatic roles',
    group: 'Your group',
    needs: ['ManageSettings'],
    cards: ['Rules', 'Clip automatically on'],
  },
  {
    value: 'evidence',
    label: 'Evidence',
    group: 'Your group',
    needs: ['ManageSettings'],
    cards: ['Where evidence is stored', 'What this store is doing', 'File upload limits'],
  },
  {
    value: 'iam',
    label: 'People and roles',
    group: 'People',
    needs: ['ManageUsers', 'ManageRoles'],
    cards: [{ title: 'New staff checklist', sub: 'new-staff', needs: ['ManageUsers'] }],
  },
  {
    value: 'companions',
    label: 'Paired companions',
    group: 'People',
    needs: ['PairCompanion', 'ManageUsers'],
    cards: ['Paired companions'],
  },
  { value: 'profiles', label: 'Member profiles', group: 'People', needs: ['ManageSettings'], cards: ['Profile fields'] },
  { value: 'spotlight', label: 'Spotlight', group: 'People', needs: ['ManageSettings'], cards: ['Weekly spotlight'] },
  { value: 'purge', label: 'Purge a person', group: 'People', needs: ['Administrator'], cards: ['Purge a person'] },
  {
    value: 'vrchat',
    label: "Modbot's VRChat login",
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Signed in as', 'Change the login', 'Outgoing address', 'Pictures'],
  },
  {
    value: 'discord',
    label: 'Discord',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: [
      'Bot',
      'Instance announcements',
      'Channels',
      'Account linking',
      '18+ check',
      'Commands',
      'Join gate',
      'Permission watch',
      'Report replies',
      'Message log',
      'Gallery pictures',
      'Birthdays',
      'Event recaps',
      'Monthly event summary',
      'Events channel',
      'Invite tracking',
      'Server snapshots',
      'Member milestones',
      'Welcome steps',
      'Role menus',
      'Alert sign-up',
      'Tickets',
      'Role and ban sync',
      { title: 'Modbot roles from Discord', needs: ['ManageRoles', 'ManageUsers'] },
      'Roles from lists',
    ],
  },
  {
    value: 'google',
    label: 'Google Calendar',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Set up', 'Key', 'Calendar', 'Sync to Google', 'Links'],
  },
  {
    value: 'bluesky',
    label: 'Bluesky',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Account', 'Posting', 'Profile', 'Weekly line-up', 'Tags', 'GIF search'],
  },
  { value: 'twitch', label: 'Twitch', group: 'Connections', needs: ['ManageSettings'], cards: ['App', 'Live', 'Live post', 'Schedule'] },
  {
    value: 'kofi',
    label: 'Ko-fi',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Connection', 'Roles come off', 'Thank-you message'],
  },
  {
    value: 'patreon',
    label: 'Patreon',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Connection', 'Patreon client', 'Roles come off'],
  },
  { value: 'posts', label: 'Posts', group: 'Connections', needs: ['ManageSettings'], cards: ['Posting', 'Live posts'] },
  {
    value: 'integrations',
    label: 'Email and alerts',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: ['Email sending', 'Health alerts'],
  },
  {
    value: 'ai',
    label: 'AI',
    group: 'Connections',
    needs: ['ManageSettings'],
    cards: [
      { title: 'Connection', sub: 'base' },
      { title: 'Insights', sub: 'insights' },
      { title: 'Alerts', sub: 'alerts' },
      { title: 'What is watched', sub: 'alerts' },
      { title: 'Second instance', sub: 'alerts' },
      { title: 'Chat', sub: 'chat' },
      { title: 'Limits', sub: 'chat' },
      { title: 'Tools', sub: 'chat' },
      { title: 'MCP server', sub: 'mcp' },
      { title: 'Connected apps', sub: 'mcp' },
      { title: 'Chat apps', sub: 'mcp' },
      { title: 'Local apps', sub: 'mcp' },
      { title: 'Spend limits', sub: 'limits' },
      { title: 'Daily spend', sub: 'limits' },
      { title: 'Spend by feature', sub: 'limits' },
      { title: 'Top chat users this month', sub: 'limits' },
      { title: 'Prices per million tokens', sub: 'limits' },
      { title: 'Monthly AI allowance per team member', sub: 'limits' },
      { title: 'Call log', sub: 'calls' },
    ],
  },
  {
    value: 'data',
    label: 'Server',
    group: 'This install',
    needs: ['ManageSettings'],
    cards: [
      'Public address',
      'Keep for (days)',
      'Backups',
      'This install',
      { title: 'Storage', inside: 'Storage and machine usage' },
      { title: 'Machine usage', inside: 'Storage and machine usage' },
      { title: 'Group audit log', inside: 'Sync timings' },
      { title: 'Group info', inside: 'Sync timings' },
      { title: 'Member list', inside: 'Sync timings' },
      { title: 'Ban list', inside: 'Sync timings' },
    ],
  },
  {
    value: 'api',
    label: 'API',
    group: 'For developers',
    needs: ['ManageSettings'],
    cards: [
      { title: 'Keys', sub: 'keys' },
      { title: 'Webhooks', sub: 'webhooks' },
      { title: 'Addresses', sub: 'webhooks' },
      { title: 'Addresses', sub: 'events' },
      { title: 'Test', sub: 'events' },
      { title: 'Received', sub: 'events' },
    ],
  },
  {
    value: 'proxy',
    label: 'VRChat proxy',
    group: 'For developers',
    needs: ['ManageSettings'],
    cards: ['VRChat proxy', 'Playground'],
  },
] as const satisfies readonly TopicSpec[]

export type Topic = (typeof TOPICS)[number]
export type TopicId = Topic['value']

/** One thing Settings search finds: a topic, or a card in one. */
export type SettingsEntry = {
  /** Unique, for a list's key. */
  id: string
  topic: TopicId
  topicLabel: string
  /** The card's title; null for the topic itself. */
  card: string | null
  sub: string | null
  inside: string | null
}

/** What the list shows for an entry: the card's title, or the topic's name. */
export function entryLabel(entry: SettingsEntry): string {
  return entry.card ?? entry.topicLabel
}

/** Where an entry is: Settings at its topic, and its sub-tab if it has one. */
export function entryAddress(entry: SettingsEntry): string {
  return `/settings#${entry.topic}${entry.sub ? `/${entry.sub}` : ''}`
}

/**
 * Every topic this person may open, each followed by its cards, in the order of the topic list.
 * A card with the topic's own name is the topic, so it is not listed twice. A card that asks for
 * more than its topic does is left out for somebody without it.
 */
export function settingsEntries(me: CurrentUser): SettingsEntry[] {
  const entries: SettingsEntry[] = []

  for (const topic of TOPICS) {
    if (!canAny(me, topic.needs)) continue

    const entry = { topic: topic.value, topicLabel: topic.label, card: null, sub: null, inside: null }
    entries.push({ id: topic.value, ...entry })

    const seen = new Set<string>()
    for (const spec of topic.cards) {
      const card = typeof spec === 'string' ? { title: spec } : spec
      const sub = 'sub' in card ? card.sub : null
      const inside = 'inside' in card ? card.inside : null
      const needs = 'needs' in card ? card.needs : []

      if (card.title === topic.label || !needs.every((p) => can(me, p))) continue

      const id = `${topic.value}/${sub ?? ''}/${card.title}`
      if (seen.has(id)) continue
      seen.add(id)

      entries.push({ ...entry, id, card: card.title, sub, inside })
    }
  }

  return entries
}

/**
 * The topics and cards that answer to what was typed, best match first and each match in the order
 * of the topic list: the palette's own ranking (`matchRank`), with the topic's name as another word
 * a card answers to, so "discord birthdays" finds Birthdays. Nothing typed finds nothing.
 */
export function findSettings(me: CurrentUser, typed: string, limit?: number): SettingsEntry[] {
  if (typed.trim() === '') return []

  const found = settingsEntries(me)
    .map((entry) => ({ entry, rank: matchRank(typed, entryLabel(entry), [entry.topicLabel, 'Settings']) }))
    .filter((r) => r.rank !== null)
    .sort((a, b) => (a.rank ?? 0) - (b.rank ?? 0))
    .map((r) => r.entry)

  return limit === undefined ? found : found.slice(0, limit)
}
