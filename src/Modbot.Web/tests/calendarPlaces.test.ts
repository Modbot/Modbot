import assert from 'node:assert/strict'
import { test } from 'node:test'
import type { CalendarEvent } from '../src/lib/calendar.ts'
import {
  anySending,
  BLUESKY_BEFORE_CHOICES,
  counted,
  countedGraphemes,
  DEFAULT_BLUESKY_BEFORE,
  DESCRIPTION_LIMIT,
  discordIsOn,
  DESTINATION_LABEL,
  DESTINATIONS,
  googleChip,
  googleTicked,
  isSetUp,
  membersOnly,
  noChannelPicked,
  notSetUp,
  placeLines,
  placeReady,
  startingChannel,
  startingPlaces,
  switchLabel,
  TAB_LABEL,
  tabsFor,
  tabSwitch,
  TITLE_LIMIT,
  wantedPlaces,
  withPlaceSwitched,
} from '../src/lib/calendarPlaces.ts'

/**
 * Where an event goes and whether each place is set up (calendar design §14): the form's chips,
 * the "Not set up" marks, and the counters beside the title and the description.
 */

const ticks = { publishToVRChat: true, publishToDiscord: true, postToChannel: true, autoOpen: true }

test('the ticked places come in the chips’ order', () => {
  assert.deepEqual(wantedPlaces(ticks), ['vrchat', 'discordEvent', 'channelPost', 'instance'])
  assert.deepEqual(wantedPlaces({ ...ticks, publishToVRChat: false, postToChannel: false }), ['discordEvent', 'instance'])
})

test('VRChat covers the calendar and opening the instance; Discord covers the event and the post', () => {
  const ready = { vrChat: false, discord: true }

  assert.equal(isSetUp('vrchat', ready), false)
  assert.equal(isSetUp('instance', ready), false)
  assert.equal(isSetUp('discordEvent', ready), true)
  assert.equal(isSetUp('channelPost', ready), true)
})

test('only ticked places that are not set up are marked', () => {
  assert.deepEqual(notSetUp({ ...ticks, autoOpen: false }, { vrChat: true, discord: false }), ['discordEvent', 'channelPost'])
  assert.deepEqual(notSetUp(ticks, { vrChat: true, discord: true }), [])
})

test('a server that does not say marks nothing, rather than everything', () => {
  assert.deepEqual(notSetUp(ticks, undefined), [])
  assert.deepEqual(notSetUp(ticks, null), [])
})

test('a channel post with no channel waits, and says so while Discord is set up', () => {
  const ready = { vrChat: true, discord: true }

  assert.equal(noChannelPicked({ postToChannel: true, channelId: null }, ready), true)
  assert.equal(noChannelPicked({ postToChannel: true, channelId: '222' }, ready), false)
  assert.equal(noChannelPicked({ postToChannel: false, channelId: null }, ready), false)

  // Discord not set up shows as "Not set up" instead; an older server that says nothing counts as set up.
  assert.equal(noChannelPicked({ postToChannel: true, channelId: null }, { vrChat: true, discord: false }), false)
  assert.equal(noChannelPicked({ postToChannel: true, channelId: null }, undefined), true)
})

test('a new event starts with the Events channel, and none when there is none', () => {
  assert.equal(startingChannel({ vrChat: true, discord: true, eventsChannelId: '555' }), '555')
  assert.equal(startingChannel({ vrChat: true, discord: true, eventsChannelId: null }), null)
  assert.equal(startingChannel({ vrChat: true, discord: true }), null)
  assert.equal(startingChannel(undefined), null)
})

test('an event’s own channel wins over the Events channel', () => {
  const ready = { vrChat: true, discord: true, eventsChannelId: '555' }

  assert.equal(startingChannel(ready, '222'), '222')
  assert.equal(startingChannel(ready, null), '555')
})

test('the counters count what the server counts, and say when it is over', () => {
  assert.deepEqual(counted('  Movie night  ', TITLE_LIMIT), { label: '11 / 100', over: false })
  assert.deepEqual(counted('a'.repeat(101), TITLE_LIMIT), { label: '101 / 100', over: true })
  assert.deepEqual(counted('d'.repeat(DESCRIPTION_LIMIT), DESCRIPTION_LIMIT), { label: '1000 / 1000', over: false })
})

// ── What is listed under an event (calendar design §17.3) ──────────────────────────────────────

type Row = CalendarEvent['places'][number]

const row = (place: Row['place'], state: Row['state']): Row => ({
  place,
  state,
  error: state === 'failed' ? 'No.' : null,
  errorAt: null,
  updatedAt: '2026-10-02T18:00:00Z',
})

const event = (over: Partial<Pick<CalendarEvent, 'state' | 'places' | 'channelId'>> = {}) => ({
  state: 'scheduled' as CalendarEvent['state'],
  places: [] as Row[],
  publishToVRChat: true,
  publishToDiscord: true,
  postToChannel: true,
  channelId: '222' as string | null,
  autoOpen: false,
  ...over,
})

const ready = { vrChat: true, discord: true }

test('a place just ticked shows as being sent before Modbot has a row for it', () => {
  const lines = placeLines(event(), ready)

  assert.deepEqual(
    lines.map((l) => [l.place, l.state, l.row]),
    [
      ['vrchat', 'waiting', null],
      ['discordEvent', 'waiting', null],
      ['channelPost', 'waiting', null],
    ],
  )
  assert.equal(anySending(lines), true)
})

test('an event with no channel lists every place but the channel post', () => {
  const lines = placeLines(event({ channelId: null }), ready)

  assert.deepEqual(
    lines.map((l) => l.place),
    ['vrchat', 'discordEvent'],
  )
  assert.equal(anySending(lines), true)
})

test('the server’s rows are listed as they stand, in the chips’ order, and nothing is sending once they are done', () => {
  const lines = placeLines(
    event({ places: [row('channelPost', 'published'), row('vrchat', 'failed'), row('discordEvent', 'published')] }),
    ready,
  )

  assert.deepEqual(
    lines.map((l) => [l.place, l.state]),
    [
      ['vrchat', 'failed'],
      ['discordEvent', 'published'],
      ['channelPost', 'published'],
    ],
  )
  assert.equal(anySending(lines), false)
})

test('a place that is not set up is left out, for its "Not set up" line', () => {
  assert.deepEqual(
    placeLines(event(), { vrChat: false, discord: true }).map((l) => l.place),
    ['discordEvent', 'channelPost'],
  )
})

test('a draft or a cancelled event lists only the rows it has', () => {
  assert.deepEqual(placeLines(event({ state: 'draft' }), ready), [])
  assert.deepEqual(
    placeLines(event({ state: 'cancelled', places: [row('cancelPost', 'waiting')] }), ready).map((l) => [l.place, l.state]),
    [['cancelPost', 'waiting']],
  )
})

test('a channel post with no channel is not listed as being sent', () => {
  assert.deepEqual(
    placeLines(event({ channelId: null }), ready).map((l) => l.place),
    ['vrchat', 'discordEvent'],
  )
})

// ── Google Calendar (Google Calendar design, step 2) ───────────────────────────────────────────

const google = (over: { publishToGoogle?: boolean; visibility?: string; places?: Row[] } = {}) => ({
  ...event({ places: over.places ?? [] }),
  publishToVRChat: false,
  publishToDiscord: false,
  postToChannel: false,
  publishToGoogle: over.publishToGoogle ?? true,
  visibility: over.visibility ?? 'public',
})

test('an event ticked for Google Calendar shows it being sent, after the Discord places', () => {
  const lines = placeLines(google(), { vrChat: true, discord: true, google: true })

  assert.deepEqual(lines.map((l) => [l.place, l.state]), [['googleCalendar', 'waiting']])
})

test('a members-only event is never shown as going to Google Calendar, nor as not set up for it', () => {
  assert.deepEqual(placeLines(google({ visibility: 'group' }), { vrChat: true, discord: true, google: true }), [])
  assert.deepEqual(notSetUp(google({ visibility: 'group' }), { vrChat: true, discord: true, google: false }), [])
})

test('an event VRChat shows only to some roles is members-only, as the server says', () => {
  const staff = { ...google(), vrChatRoleIds: ['grol_staff'] }

  assert.equal(membersOnly({ visibility: 'public', vrChatRoleIds: ['grol_staff'] }), true)
  assert.equal(membersOnly({ visibility: 'public', vrChatRoleIds: [] }), false)
  assert.equal(membersOnly({ visibility: 'public', vrChatRoleIds: null }), false)
  assert.deepEqual(placeLines(staff, { vrChat: true, discord: true, google: true }), [])
  assert.deepEqual(notSetUp(staff, { vrChat: true, discord: true, google: false }), [])
})

test('Google Calendar not set up, or Keep Google updated off, says Not set up for a ticked event', () => {
  const off = { vrChat: true, discord: true, google: false }

  assert.deepEqual(notSetUp(google(), off), ['googleCalendar'])
  assert.deepEqual(placeLines(google(), off), [])

  // An older server says nothing about Google: nothing is marked.
  assert.deepEqual(notSetUp(google(), { vrChat: true, discord: true }), [])
})

test('the Google Calendar row is listed as it stands', () => {
  const lines = placeLines(google({ places: [row('googleCalendar', 'failed')] }), { vrChat: true, discord: true, google: true })

  assert.deepEqual(lines.map((l) => [l.place, l.state]), [['googleCalendar', 'failed']])
  assert.equal(isSetUp('vrchat', { vrChat: true, discord: true, google: false }), true)
})

// ── The form's Google Calendar chip (Google Calendar design, step 3) ───────────────────────────

const googleReady = { vrChat: true, discord: true, google: true }
const googleOff = { vrChat: true, discord: true, google: false }

test('a new event everyone may see starts ticked for Google Calendar once it is ready', () => {
  assert.deepEqual(googleChip({ visibility: 'public' }, null, googleReady, true), { on: true, disabled: false, note: null })
  assert.equal(googleTicked({ visibility: 'public' }, null, googleReady, true), true)
})

test('a new event starts unticked while Google Calendar is not ready, and says Not set up', () => {
  assert.deepEqual(googleChip({ visibility: 'public' }, null, googleOff, true), { on: false, disabled: false, note: 'notSetUp' })
  assert.equal(googleTicked({ visibility: 'public' }, null, googleOff, true), false)

  // Ticked by hand while not ready: kept, and still Not set up.
  assert.deepEqual(googleChip({ visibility: 'public', publishToGoogle: true }, null, googleOff, true), {
    on: true,
    disabled: false,
    note: 'notSetUp',
  })
})

test('a members-only event cannot be ticked for Google Calendar, and says Members only', () => {
  assert.deepEqual(googleChip({ visibility: 'group' }, null, googleReady, true), { on: false, disabled: true, note: 'membersOnly' })
  assert.equal(googleTicked({ visibility: 'group' }, null, googleReady, true), false)

  // Shown on VRChat only to some roles: members-only too, whatever Visible to says.
  assert.deepEqual(googleChip({ visibility: 'public', publishToGoogle: true }, ['grol_staff'], googleReady, false), {
    on: false,
    disabled: true,
    note: 'membersOnly',
  })
})

test('a tick kept on an event made members-only comes back when everyone may see it again', () => {
  const ticked = { publishToGoogle: true }

  assert.equal(googleChip({ ...ticked, visibility: 'group' }, null, googleReady, false).on, false)
  assert.equal(googleTicked({ ...ticked, visibility: 'group' }, null, googleReady, false), true)
  assert.equal(googleChip({ ...ticked, visibility: 'public' }, null, googleReady, false).on, true)
})

test('a saved event keeps its own tick, and a chip clicked off stays off', () => {
  assert.equal(googleChip({ visibility: 'public', publishToGoogle: false }, null, googleReady, false).on, false)
  assert.equal(googleChip({ visibility: 'public', publishToGoogle: false }, null, googleReady, true).on, false)
  // From an older server, with nothing said: not ticked by the form.
  assert.equal(googleChip({ visibility: 'public', publishToGoogle: null }, null, googleReady, false).on, false)
})

test('an older server that says nothing about Google marks nothing on the chip', () => {
  assert.equal(googleChip({ visibility: 'public' }, null, { vrChat: true, discord: true }, true).note, null)
  assert.equal(googleChip({ visibility: 'public' }, null, null, true).note, null)
})

test('the Google Calendar chip comes after the calendar feed', () => {
  const feed = DESTINATIONS.indexOf('feed')

  assert.deepEqual(DESTINATIONS.slice(feed, feed + 2), ['feed', 'googleCalendar'])
  assert.equal(DESTINATION_LABEL.googleCalendar, 'Google Calendar')
})

test('the Bluesky chip comes after the Google Calendar chip', () => {
  const google = DESTINATIONS.indexOf('googleCalendar')

  assert.deepEqual(DESTINATIONS.slice(google, google + 2), ['googleCalendar', 'bluesky'])
  assert.equal(DESTINATION_LABEL.bluesky, 'Bluesky')
})

test('a ticked Bluesky is marked only when it is not set up, and an older server marks nothing', () => {
  const on = { ...ticks, publishToVRChat: false, publishToDiscord: false, postToChannel: false, autoOpen: false, publishToBluesky: true }

  assert.deepEqual(wantedPlaces(on), ['bluesky'])
  assert.deepEqual(notSetUp(on, { vrChat: true, discord: true, bluesky: false }), ['bluesky'])
  assert.deepEqual(notSetUp(on, { vrChat: true, discord: true, bluesky: true }), [])
  assert.deepEqual(notSetUp(on, { vrChat: true, discord: true }), [])
  assert.deepEqual(notSetUp({ ...on, publishToBluesky: false }, { vrChat: true, discord: true, bluesky: false }), [])
})

test('Reminder offers the server’s five times, and an hour before is the start', () => {
  assert.deepEqual(BLUESKY_BEFORE_CHOICES.map((c) => c.minutes), [0, 60, 1440, 4320, 10080])
  assert.equal(DEFAULT_BLUESKY_BEFORE, 60)
})

test('Bluesky’s own text is counted in graphemes, as Bluesky counts', () => {
  const family = '\u{1F468}\u200D\u{1F469}\u200D\u{1F467}'

  assert.deepEqual(countedGraphemes(`${family}ab`, 300), { label: '3 / 300', over: false })
  assert.equal(countedGraphemes('a'.repeat(301), 300).over, true)
})

test('the form has a Shared info tab and one for each service that is on, in a fixed order', () => {
  assert.deepEqual(tabsFor(() => false), ['event'])
  assert.deepEqual(tabsFor(() => true), ['event', 'vrchat', 'discordEvent', 'channelPost', 'googleCalendar', 'bluesky', 'twitchSchedule'])
  assert.deepEqual(tabsFor((place) => place === 'bluesky' || place === 'vrchat'), ['event', 'vrchat', 'bluesky'])
})

test('the tabs are named Shared info, VRChat, Discord event, Discord post, Google Calendar, Bluesky and Twitch schedule', () => {
  assert.deepEqual(
    tabsFor(() => true).map((tab) => TAB_LABEL[tab]),
    ['Shared info', 'VRChat', 'Discord event', 'Discord post', 'Google Calendar', 'Bluesky', 'Twitch schedule'],
  )
})

const EVERYTHING_READY = { vrChat: true, discord: true, google: true, bluesky: true, twitch: true }

test('a new event starts with every place that is set up on, and opening the instance off', () => {
  assert.deepEqual(startingPlaces(EVERYTHING_READY), {
    publishToVRChat: true,
    publishToDiscord: true,
    postToChannel: true,
    autoOpen: false,
    publishToBluesky: true,
    publishToGoogle: null,
    publishToTwitch: null,
  })
  assert.equal(startingPlaces(null).publishToVRChat, true)
})

test('a new event starts with a place that is not set up off, Discord as one switch', () => {
  const start = startingPlaces({ vrChat: false, discord: false, bluesky: false })

  assert.equal(start.publishToVRChat, false)
  assert.equal(start.publishToDiscord, false)
  assert.equal(start.postToChannel, false)
  assert.equal(start.publishToBluesky, false)
  assert.equal(start.autoOpen, false)
})

test('Google Calendar and the Twitch schedule start by their own rules: on when set up and public', () => {
  const start = startingPlaces(EVERYTHING_READY)

  assert.equal(googleTicked({ ...start, visibility: 'public' }, null, EVERYTHING_READY, true), true)
  assert.equal(googleTicked({ ...start, visibility: 'group' }, null, EVERYTHING_READY, true), false)
  assert.equal(googleTicked({ ...start, visibility: 'public' }, null, { vrChat: true, discord: true, google: false }, true), false)
})

test('a switch turned off and on writes the real setting', () => {
  const input = { ...startingPlaces(EVERYTHING_READY) }

  assert.equal(withPlaceSwitched(input, 'vrchat', false).publishToVRChat, false)
  assert.equal(withPlaceSwitched(input, 'bluesky', false).publishToBluesky, false)
  assert.equal(withPlaceSwitched(input, 'googleCalendar', false).publishToGoogle, false)
  assert.equal(withPlaceSwitched(input, 'googleCalendar', true).publishToGoogle, true)
  assert.equal(withPlaceSwitched(input, 'twitchSchedule', true).publishToTwitch, true)
  assert.equal(withPlaceSwitched(input, 'vrchat', false).publishToBluesky, true)
})

test('the Discord switch sets the event and the channel post together', () => {
  const input = { ...startingPlaces(EVERYTHING_READY) }
  const off = withPlaceSwitched(input, 'discordEvent', false)

  assert.equal(off.publishToDiscord, false)
  assert.equal(off.postToChannel, false)

  const on = withPlaceSwitched(off, 'channelPost', true)

  assert.equal(on.publishToDiscord, true)
  assert.equal(on.postToChannel, true)
})

test('an event with only one Discord part on shows Discord on, and is unchanged until the switch is flipped', () => {
  const input = { publishToDiscord: true, postToChannel: false, visibility: 'group' }

  assert.equal(discordIsOn(input), true)
  assert.equal(discordIsOn({ publishToDiscord: false, postToChannel: true }), true)
  assert.equal(discordIsOn({ publishToDiscord: false, postToChannel: false }), false)
  assert.equal(tabSwitch('discordEvent', input, EVERYTHING_READY, { dated: false, isNew: false, roleIds: null }).on, true)
  assert.equal(input.postToChannel, false)
  assert.deepEqual(withPlaceSwitched(input, 'discordEvent', false), { publishToDiscord: false, postToChannel: false, visibility: 'group' })
})

test('a tab switch is off for a place that is off, and enabled for a place that is set up', () => {
  const input = { ...startingPlaces(EVERYTHING_READY), publishToVRChat: false, visibility: 'public' }
  const context = { dated: false, isNew: true, roleIds: null }

  assert.deepEqual(tabSwitch('vrchat', input, EVERYTHING_READY, context), { on: false, disabled: false })
  assert.deepEqual(tabSwitch('bluesky', input, EVERYTHING_READY, context), { on: true, disabled: false })
  assert.deepEqual(tabSwitch('googleCalendar', input, EVERYTHING_READY, context), { on: true, disabled: false })
  assert.deepEqual(tabSwitch('twitchSchedule', input, EVERYTHING_READY, context), { on: true, disabled: false })
})

test('a tab switch is disabled for a place that is not set up', () => {
  const ready = { vrChat: false, discord: false, google: false, bluesky: false, twitch: false }
  const input = { ...startingPlaces(null), publishToVRChat: true, publishToDiscord: true, postToChannel: true, publishToBluesky: true, publishToGoogle: true, publishToTwitch: true, visibility: 'public' }
  const context = { dated: false, isNew: false, roleIds: null }

  for (const tab of ['vrchat', 'discordEvent', 'channelPost', 'bluesky', 'googleCalendar', 'twitchSchedule'] as const)
    assert.equal(tabSwitch(tab, input, ready, context).disabled, true, tab)
})

test('Google Calendar and the Twitch schedule switches are disabled, and off, for a members-only event', () => {
  const input = { ...startingPlaces(EVERYTHING_READY), visibility: 'group' }
  const context = { dated: false, isNew: true, roleIds: null }

  assert.deepEqual(tabSwitch('googleCalendar', input, EVERYTHING_READY, context), { on: false, disabled: true })
  assert.deepEqual(tabSwitch('twitchSchedule', input, EVERYTHING_READY, context), { on: false, disabled: true })
  assert.equal(tabSwitch('bluesky', input, EVERYTHING_READY, context).disabled, false)

  const roles = { ...input, visibility: 'public' }

  assert.equal(tabSwitch('googleCalendar', roles, EVERYTHING_READY, { ...context, roleIds: ['role'] }).disabled, true)
})

test('every switch is disabled on a date of a series', () => {
  const input = { ...startingPlaces(EVERYTHING_READY), visibility: 'public' }
  const context = { dated: true, isNew: false, roleIds: null }

  for (const tab of ['vrchat', 'discordEvent', 'channelPost', 'bluesky', 'googleCalendar', 'twitchSchedule'] as const)
    assert.equal(tabSwitch(tab, input, EVERYTHING_READY, context).disabled, true, tab)
})

test('a switch is named by its place, with Discord one name for the event and the post', () => {
  assert.equal(switchLabel('discordEvent'), 'Discord on')
  assert.equal(switchLabel('channelPost'), 'Discord on')
  assert.equal(switchLabel('vrchat'), 'VRChat on')
  assert.equal(switchLabel('googleCalendar'), 'Google Calendar on')
  assert.equal(switchLabel('twitchSchedule'), 'Twitch schedule on')
})

test('a place is ready for its tab when it is set up, and every one is for an older server', () => {
  assert.equal(placeReady('vrchat', { vrChat: false, discord: true }), false)
  assert.equal(placeReady('discordEvent', { vrChat: false, discord: true }), true)
  assert.equal(placeReady('twitchSchedule', { vrChat: true, discord: true, twitch: false }), false)
  assert.equal(placeReady('googleCalendar', undefined), true)
})
