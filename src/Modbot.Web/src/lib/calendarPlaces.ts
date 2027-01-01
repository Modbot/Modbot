// Where an event goes, and whether each place is set up (calendar design §14). Nothing here talks to
// the server or the page, so the Node test runner can load this file as it is: the same split
// `calendarGrid.ts` uses.
import type { CalendarEvent, CalendarEventInput, CalendarPlace, CalendarPlaceName, CalendarPlaceState } from './calendar.ts'

/**
 * VRChat: a managed group and a VRChat account. Discord: a server id and a connected bot. Google: a
 * key, a calendar, a good Check and Keep Google updated on (missing from an older server: taken as
 * set up).
 * Bluesky: an account that passed Check and Posting on (the same).
 * Twitch schedule: a channel that passed Check, the owner signed in and Keep Twitch schedule updated on.
 */
export type CalendarReady = {
  vrChat: boolean
  discord: boolean
  google?: boolean
  bluesky?: boolean
  twitch?: boolean
  /** The server-wide Events channel a new event starts with. */
  eventsChannelId?: string | null
}

/** Every place an event can go, as the form's chips name them, in their order. The feed is always on. */
export type CalendarDestination = 'vrchat' | 'discordEvent' | 'channelPost' | 'feed' | 'googleCalendar' | 'bluesky' | 'twitchSchedule' | 'instance'

/**
 * A place switched by a plain tick on the event: every one but the feed, which is always on, and
 * Google Calendar and the Twitch schedule, whose chips have rules of their own (`googleChip`, `twitchChip`).
 */
export type CalendarSwitchable = Exclude<CalendarDestination, 'feed' | 'googleCalendar' | 'twitchSchedule'>

export const DESTINATIONS: readonly CalendarDestination[] = [
  'vrchat',
  'discordEvent',
  'channelPost',
  'feed',
  'googleCalendar',
  'bluesky',
  'twitchSchedule',
  'instance',
]

export const DESTINATION_LABEL: Record<CalendarDestination, string> = {
  vrchat: 'VRChat calendar',
  discordEvent: 'Discord event',
  channelPost: 'Discord channel post',
  feed: 'Calendar feed',
  googleCalendar: 'Google Calendar',
  bluesky: 'Bluesky',
  twitchSchedule: 'Twitch schedule',
  instance: 'Open the instance',
}

/** The places that have a tab of their own in the event form: every one with text to show. The feed has none. */
export type CalendarServiceTab = 'vrchat' | 'discordEvent' | 'channelPost' | 'googleCalendar' | 'bluesky'

/**
 * The event form's tabs: the event's own, then one for each service, then the Twitch schedule's, which
 * has no words of its own to type (Twitch shows the title only) and so is not a service tab.
 */
export type CalendarTab = 'event' | CalendarServiceTab | 'twitchSchedule'

/** The services' tabs in the order they show. */
export const SERVICE_TABS: readonly CalendarServiceTab[] = ['vrchat', 'discordEvent', 'channelPost', 'googleCalendar', 'bluesky']

export const TAB_LABEL: Record<CalendarTab, string> = {
  event: 'Shared info',
  vrchat: 'VRChat',
  discordEvent: 'Discord event',
  channelPost: 'Discord post',
  googleCalendar: 'Google Calendar',
  bluesky: 'Bluesky',
  twitchSchedule: 'Twitch schedule',
}

/** The tabs to show: Event, and a service's tab only while its chip is on; the Twitch schedule's comes last. */
export function tabsFor(on: (place: CalendarServiceTab | 'twitchSchedule') => boolean): CalendarTab[] {
  return ['event', ...SERVICE_TABS.filter(on), ...(on('twitchSchedule') ? (['twitchSchedule'] as const) : [])]
}

/** The switch on the event behind each chip. */
export const DESTINATION_SWITCH: Record<
  CalendarSwitchable,
  keyof Pick<CalendarEventInput, 'publishToVRChat' | 'publishToDiscord' | 'postToChannel' | 'autoOpen' | 'publishToBluesky'>
> = {
  vrchat: 'publishToVRChat',
  discordEvent: 'publishToDiscord',
  channelPost: 'postToChannel',
  instance: 'autoOpen',
  bluesky: 'publishToBluesky',
}

/** A place that can say "Not set up": every chip but the feed. */
export type CalendarSetUpPlace = CalendarSwitchable | 'googleCalendar' | 'twitchSchedule'

/** Where to set each place up: Modbot's VRChat login for VRChat, the Discord tab for Discord. */
export const SET_UP_LINK: Record<CalendarSetUpPlace, string> = {
  vrchat: '/settings#vrchat',
  instance: '/settings#vrchat',
  discordEvent: '/settings#discord',
  channelPost: '/settings#discord',
  googleCalendar: '/settings#google',
  bluesky: '/settings#bluesky',
  twitchSchedule: '/settings#twitch',
}

/**
 * Whether an event is for the group's members only, and so never goes to Google Calendar (Google
 * Calendar design decision 1): not visible to everyone, or shown on VRChat only to some of the
 * group's roles. The server's own rule (`CalendarGoogle.MembersOnly`), word for word.
 */
export function membersOnly(e: { visibility: string; vrChatRoleIds?: readonly string[] | null }): boolean {
  return e.visibility !== 'public' || (e.vrChatRoleIds?.length ?? 0) > 0
}

/** Whether an event is ticked for Google Calendar and may go there. */
export function wantsGoogle(e: {
  publishToGoogle?: boolean | null
  visibility: string
  vrChatRoleIds?: readonly string[] | null
}): boolean {
  return !!e.publishToGoogle && !membersOnly(e)
}

/** Whether an event is ticked for the Twitch schedule and may go there (members-only events never do). */
export function wantsTwitch(e: {
  publishToTwitch?: boolean | null
  visibility: string
  vrChatRoleIds?: readonly string[] | null
}): boolean {
  return !!e.publishToTwitch && !membersOnly(e)
}

/** How long before a date starts its Bluesky reminder goes: the server's five choices, and the one a new event starts on. */
export const BLUESKY_BEFORE_CHOICES: readonly { minutes: number; label: string }[] = [
  { minutes: 0, label: 'At the start' },
  { minutes: 60, label: '1 hour before' },
  { minutes: 1440, label: '1 day before' },
  { minutes: 4320, label: '3 days before' },
  { minutes: 10080, label: '1 week before' },
]
export const DEFAULT_BLUESKY_BEFORE = 60

/** How the form's Google Calendar chip stands (Google Calendar design §3.8). */
export type GoogleChip = {
  /** Ticked, and the event may go: drawn on, and shown in Preview. */
  on: boolean
  /** The event is for members only (decision 1 A), so the chip cannot be ticked. */
  disabled: boolean
  /** What the chip says beside it: "Not set up", "Members only", or nothing. */
  note: 'notSetUp' | 'membersOnly' | null
}

/**
 * Whether the form's input is ticked for Google Calendar. A new event that nobody has clicked the
 * chip on starts ticked while Google Calendar is ready and the event is not for members only
 * (decision 6 A), so the tick follows "Visible to" until the chip is clicked; what this says is what
 * the form saves. An event that has been saved keeps its own tick.
 */
export function googleTicked(
  input: { publishToGoogle?: boolean | null; visibility: string },
  vrChatRoleIds: readonly string[] | null | undefined,
  ready: CalendarReady | null | undefined,
  isNew: boolean,
): boolean {
  if (input.publishToGoogle !== undefined && input.publishToGoogle !== null) return input.publishToGoogle
  return isNew && ready?.google === true && !membersOnly({ visibility: input.visibility, vrChatRoleIds })
}

/**
 * The form's Google Calendar chip. "Not set up" while Google Calendar is not set up or Keep Google
 * updated is off, ticked or not, since the chip is the way to it; otherwise "Members only" for an event only
 * members see, which cannot be ticked. A ticked event that becomes members-only keeps its tick and
 * is drawn off: made visible to everyone again, it goes. An older server that says nothing about
 * Google marks nothing.
 */
export function googleChip(
  input: { publishToGoogle?: boolean | null; visibility: string },
  vrChatRoleIds: readonly string[] | null | undefined,
  ready: CalendarReady | null | undefined,
  isNew: boolean,
): GoogleChip {
  const members = membersOnly({ visibility: input.visibility, vrChatRoleIds })
  const setUp = !ready || ready.google !== false

  return {
    on: googleTicked(input, vrChatRoleIds, ready, isNew) && !members,
    disabled: members,
    note: !setUp ? 'notSetUp' : members ? 'membersOnly' : null,
  }
}

/** How the form's Twitch schedule chip stands: the same three answers as Google Calendar's. */
export type TwitchChip = GoogleChip

/**
 * Whether the form's input is ticked for the Twitch schedule. A new event that nobody has clicked the chip on
 * starts ticked while the Twitch schedule is ready and the event is not for members only (owner's answer,
 * Twitch schedule plan Q3 A), like Google Calendar's. An event that has been saved keeps its own tick.
 */
export function twitchTicked(
  input: { publishToTwitch?: boolean | null; visibility: string },
  vrChatRoleIds: readonly string[] | null | undefined,
  ready: CalendarReady | null | undefined,
  isNew: boolean,
): boolean {
  if (input.publishToTwitch !== undefined && input.publishToTwitch !== null) return input.publishToTwitch
  return isNew && ready?.twitch === true && !membersOnly({ visibility: input.visibility, vrChatRoleIds })
}

/**
 * The form's Twitch schedule chip. "Not set up" while the channel is not set up or Keep Twitch schedule
 * updated is off, ticked or not; otherwise "Members only" for an event only members see, which cannot be
 * ticked. An older server that says nothing about Twitch marks nothing.
 */
export function twitchChip(
  input: { publishToTwitch?: boolean | null; visibility: string },
  vrChatRoleIds: readonly string[] | null | undefined,
  ready: CalendarReady | null | undefined,
  isNew: boolean,
): TwitchChip {
  const members = membersOnly({ visibility: input.visibility, vrChatRoleIds })
  const setUp = !ready || ready.twitch !== false

  return {
    on: twitchTicked(input, vrChatRoleIds, ready, isNew) && !members,
    disabled: members,
    note: !setUp ? 'notSetUp' : members ? 'membersOnly' : null,
  }
}

/** The places an event, or the form's input, is ticked for, in the chips' order. */
export function wantedPlaces(
  e: Pick<CalendarEventInput, 'publishToVRChat' | 'publishToDiscord' | 'postToChannel' | 'autoOpen' | 'publishToBluesky'>,
): CalendarSwitchable[] {
  return (['vrchat', 'discordEvent', 'channelPost', 'instance', 'bluesky'] as const).filter((p) => e[DESTINATION_SWITCH[p]])
}

/**
 * Whether a place can work as things are set up now: the server's `CalendarReadiness` sends the
 * two answers this reads. An older server sends none, and then nothing is marked.
 */
export function isSetUp(place: CalendarSwitchable, ready: CalendarReady | null | undefined): boolean {
  if (!ready) return true
  if (place === 'bluesky') return ready.bluesky !== false
  return place === 'vrchat' || place === 'instance' ? ready.vrChat : ready.discord
}

/**
 * The ticked places that cannot work as things are set up now. Google Calendar is among them for an
 * event ticked for it that may go there, while Google is not set up or Keep Google updated is off.
 */
export function notSetUp(
  e: Pick<CalendarEventInput, 'publishToVRChat' | 'publishToDiscord' | 'postToChannel' | 'autoOpen' | 'publishToBluesky'> & {
    publishToGoogle?: boolean | null
    publishToTwitch?: boolean | null
    visibility?: string
    vrChatRoleIds?: readonly string[] | null
  },
  ready: CalendarReady | null | undefined,
): CalendarSetUpPlace[] {
  const missing: CalendarSetUpPlace[] = wantedPlaces(e).filter((p) => !isSetUp(p, ready))
  if (
    ready &&
    ready.google === false &&
    wantsGoogle({ publishToGoogle: e.publishToGoogle, visibility: e.visibility ?? 'group', vrChatRoleIds: e.vrChatRoleIds })
  )
    missing.push('googleCalendar')
  if (
    ready &&
    ready.twitch === false &&
    wantsTwitch({ publishToTwitch: e.publishToTwitch, visibility: e.visibility ?? 'group', vrChatRoleIds: e.vrChatRoleIds })
  )
    missing.push('twitchSchedule')
  return missing
}

/** One line under an event: a place, how it stands, and the server's row for it when there is one. */
export type PlaceLine = {
  place: CalendarPlaceName
  state: CalendarPlaceState
  /** Null for a place just ticked that Modbot has not started on yet: it is being sent all the same. */
  row: CalendarPlace | null
}

/** The event's Bluesky lines (this file takes only types from calendar.ts, so the Node tests can load it). */
const BLUESKY_LINES: readonly CalendarPlaceName[] = ['blueskyAnnouncement', 'bluesky', 'blueskyCancelled']

/** The order places are listed in under an event: the chips' order, then the cancel post. */
const LINE_ORDER: readonly CalendarPlaceName[] = ['vrchat', 'discordEvent', 'channelPost', 'googleCalendar', 'blueskyAnnouncement', 'bluesky', 'blueskyCancelled', 'twitchSchedule', 'cancelPost']

/**
 * The places to list under an event (calendar design §17.3). Every place the server has a row for,
 * and, while the event is scheduled or open, every ticked place it has no row for yet, as being
 * sent: the loops make the row on their next pass, and until then the event would look as if
 * nothing were happening. A ticked place that is not set up is left out; it shows "Not set up".
 */
export function placeLines(
  event: Pick<CalendarEvent, 'state' | 'places' | 'publishToVRChat' | 'publishToDiscord' | 'postToChannel' | 'channelId' | 'autoOpen'> &
    Partial<Pick<CalendarEvent, 'publishToGoogle' | 'publishToTwitch' | 'visibility' | 'vrChatRoleIds'>>,
  ready: CalendarReady | null | undefined,
): PlaceLine[] {
  const live = event.state === 'scheduled' || event.state === 'open'
  const pending = live || event.state === 'draft'
  const missing: string[] = pending ? notSetUp(event, ready) : []

  const wanted = new Set<CalendarPlaceName>()
  if (live && event.publishToVRChat) wanted.add('vrchat')
  if (live && event.publishToDiscord) wanted.add('discordEvent')
  if (live && event.postToChannel && event.channelId) wanted.add('channelPost')
  if (
    live &&
    ready?.google &&
    wantsGoogle({ publishToGoogle: event.publishToGoogle, visibility: event.visibility ?? 'group', vrChatRoleIds: event.vrChatRoleIds })
  )
    wanted.add('googleCalendar')
  if (
    live &&
    ready?.twitch &&
    wantsTwitch({ publishToTwitch: event.publishToTwitch, visibility: event.visibility ?? 'group', vrChatRoleIds: event.vrChatRoleIds })
  )
    wanted.add('twitchSchedule')

  const lines: PlaceLine[] = []

  for (const place of LINE_ORDER) {
    if (missing.includes(place)) continue

    const row = event.places.find((p) => p.place === place) ?? null
    if (row) lines.push({ place, state: row.state, row })
    else if (wanted.has(place)) lines.push({ place, state: 'waiting', row: null })
  }

  return lines
}

/** Whether anything under the event is still being sent, so the page should look again soon. */
export function anySending(lines: readonly PlaceLine[], now: number = Date.now()): boolean {
  // A Twitch schedule row that waits, waits for Twitch (a cancelled date that is not the next one), not for Modbot: no hurry to look again.
  // A Bluesky row that waits for a time still to come waits for that time, not for Modbot.
  return lines.some(
    (l) =>
      l.state === 'waiting' &&
      !(l.place === 'twitchSchedule' && l.row) &&
      !(BLUESKY_LINES.includes(l.place) && l.row?.sendAt && new Date(l.row.sendAt).getTime() > now),
  )
}

/** Whether a place's tab is shown for an event not using it: the place is set up. An older server says nothing, and every tab shows. */
export function placeReady(place: CalendarServiceTab | 'twitchSchedule', ready: CalendarReady | null | undefined): boolean {
  if (!ready) return true
  if (place === 'vrchat') return ready.vrChat
  if (place === 'googleCalendar') return ready.google !== false
  if (place === 'bluesky') return ready.bluesky !== false
  if (place === 'twitchSchedule') return ready.twitch !== false
  return ready.discord
}

/** The input's switches for places. Google Calendar and the Twitch schedule are null until someone clicks them (`googleTicked`, `twitchTicked`). */
export type PlaceSwitches = Pick<
  CalendarEventInput,
  'publishToVRChat' | 'publishToDiscord' | 'postToChannel' | 'autoOpen' | 'publishToBluesky' | 'publishToGoogle' | 'publishToTwitch'
>

/**
 * Where a new event made from nothing starts: every place that is set up is on, and opening the instance
 * is off. Google Calendar and the Twitch schedule start null, so their own rules decide (set up, and the
 * event not for members only). Discord is one switch for the event and the channel post.
 */
export function startingPlaces(ready: CalendarReady | null | undefined): PlaceSwitches {
  const discord = isSetUp('discordEvent', ready)

  return {
    publishToVRChat: isSetUp('vrchat', ready),
    publishToDiscord: discord,
    postToChannel: discord,
    autoOpen: false,
    publishToBluesky: isSetUp('bluesky', ready),
    publishToGoogle: null,
    publishToTwitch: null,
  }
}

/** Whether the Discord switch shows on: the event or the channel post is on. One of the two alone still shows on. */
export function discordIsOn(e: { publishToDiscord?: boolean | null; postToChannel?: boolean | null }): boolean {
  return !!e.publishToDiscord || !!e.postToChannel
}

/** A tab that has a switch in the tab row: every service's, and the Twitch schedule's. */
export type CalendarSwitchTab = CalendarServiceTab | 'twitchSchedule'

/** The input with a tab's place switched. The Discord switch sets the event and the channel post together. */
export function withPlaceSwitched<T extends Partial<PlaceSwitches>>(input: T, tab: CalendarSwitchTab, on: boolean): T {
  switch (tab) {
    case 'vrchat':
      return { ...input, publishToVRChat: on }
    case 'discordEvent':
    case 'channelPost':
      return { ...input, publishToDiscord: on, postToChannel: on }
    case 'googleCalendar':
      return { ...input, publishToGoogle: on }
    case 'bluesky':
      return { ...input, publishToBluesky: on }
    case 'twitchSchedule':
      return { ...input, publishToTwitch: on }
  }
}

/**
 * The switch in a tab's row: whether its place is on, and whether it cannot be clicked. It is disabled
 * for a date (a date goes where its series goes), for a place that is not set up, and for Google
 * Calendar and the Twitch schedule on an event only members see.
 */
export function tabSwitch(
  tab: CalendarSwitchTab,
  input: Partial<PlaceSwitches> & { visibility: string },
  ready: CalendarReady | null | undefined,
  context: { dated: boolean; isNew: boolean; roleIds: readonly string[] | null | undefined },
): { on: boolean; disabled: boolean } {
  const { dated, isNew, roleIds } = context

  if (tab === 'googleCalendar' || tab === 'twitchSchedule') {
    const chip = (tab === 'googleCalendar' ? googleChip : twitchChip)(input, roleIds, ready, isNew)
    return { on: chip.on, disabled: dated || chip.disabled || chip.note === 'notSetUp' }
  }

  const on = tab === 'vrchat' ? !!input.publishToVRChat : tab === 'bluesky' ? !!input.publishToBluesky : discordIsOn(input)
  return { on, disabled: dated || !isSetUp(tab === 'channelPost' ? 'discordEvent' : tab, ready) }
}

/** What a tab's switch is called to a screen reader: "Discord on". */
export function switchLabel(tab: CalendarSwitchTab): string {
  return `${tab === 'discordEvent' || tab === 'channelPost' ? 'Discord' : TAB_LABEL[tab]} on`
}

/** The channel a new event starts with: the one it already has, else the server's Events channel, else none. */
export function startingChannel(ready: CalendarReady | null | undefined, own: string | null = null): string | null {
  return own ?? ready?.eventsChannelId ?? null
}

/**
 * A channel post that waits because no channel is picked: the event goes everywhere else, and only the
 * post has nowhere to go. Not said while Discord is not set up: that shows as "Not set up" instead.
 */
export function noChannelPicked(
  e: Pick<CalendarEventInput, 'postToChannel' | 'channelId'>,
  ready: CalendarReady | null | undefined,
): boolean {
  return e.postToChannel && !e.channelId && isSetUp('channelPost', ready)
}

/** Discord's limits for an event's name and description, which are Modbot's too (calendar design §2). */
export const TITLE_LIMIT = 100
export const DESCRIPTION_LIMIT = 1000

/** Bluesky's limit for the whole post, which its own description may not pass either. */
export const BLUESKY_DESCRIPTION_LIMIT = 300

const segmenter = new Intl.Segmenter(undefined, { granularity: 'grapheme' })

/** How many characters Bluesky counts in `text`: one for each thing a person sees as a character. */
export function graphemeCount(text: string): number {
  let n = 0
  for (const _ of segmenter.segment(text)) n++
  return n
}

/** "12 / 300" for a Bluesky text, and whether it is over: the same as `counted`, in graphemes. */
export function countedGraphemes(text: string, limit: number): { label: string; over: boolean } {
  const length = graphemeCount(text.trim())
  return { label: `${length} / ${limit}`, over: length > limit }
}

/** "12 / 100", and whether it is over: what the form shows beside the title and the description. */
export function counted(text: string, limit: number): { label: string; over: boolean } {
  // Counted the way the server counts: after trimming, in UTF-16 units (C#'s string.Length).
  const length = text.trim().length
  return { label: `${length} / ${limit}`, over: length > limit }
}
