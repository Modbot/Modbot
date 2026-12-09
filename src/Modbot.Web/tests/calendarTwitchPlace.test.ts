import assert from 'node:assert/strict'
import { test } from 'node:test'
import { anySending, notSetUp, placeLines, tabsFor, twitchChip, twitchTicked } from '../src/lib/calendarPlaces.ts'
import { placeStateLabel } from '../src/lib/calendar.ts'

/** The form's Twitch schedule chip (Twitch schedule plan, owner's answer Q3 A: ticked to start, like Google). */

const ready = { vrChat: true, discord: true, twitch: true }
const off = { vrChat: true, discord: true, twitch: false }

test('a new event starts ticked when the Twitch schedule is set up and the event is not members-only', () => {
  assert.equal(twitchTicked({ visibility: 'public' }, null, ready, true), true)
  assert.deepEqual(twitchChip({ visibility: 'public' }, null, ready, true), { on: true, disabled: false, note: null })
})

test('a members-only event is not ticked and cannot be', () => {
  assert.deepEqual(twitchChip({ visibility: 'group' }, null, ready, true), { on: false, disabled: true, note: 'membersOnly' })
  assert.deepEqual(twitchChip({ visibility: 'public' }, ['role'], ready, true), { on: false, disabled: true, note: 'membersOnly' })
})

test('a Twitch schedule that is not set up says Not set up and does not start ticked', () => {
  assert.deepEqual(twitchChip({ visibility: 'public' }, null, off, true), { on: false, disabled: false, note: 'notSetUp' })
})

test('a saved event keeps its own tick, and a click on the chip wins', () => {
  assert.equal(twitchTicked({ visibility: 'public', publishToTwitch: false }, null, ready, true), false)
  assert.equal(twitchTicked({ visibility: 'public' }, null, ready, false), false)
  assert.equal(twitchTicked({ visibility: 'public', publishToTwitch: true }, null, ready, false), true)
})

test('an older server that says nothing about Twitch marks nothing and starts unticked', () => {
  assert.deepEqual(twitchChip({ visibility: 'public' }, null, { vrChat: true, discord: true }, true), { on: false, disabled: false, note: null })
})

test('the Twitch schedule tab comes last, and only while it is on', () => {
  assert.deepEqual(tabsFor((p) => p === 'twitchSchedule'), ['event', 'twitchSchedule'])
  assert.deepEqual(tabsFor((p) => p === 'bluesky'), ['event', 'bluesky'])
})

test('a ticked event with the Twitch schedule not set up lists it as not set up; members-only does not', () => {
  const base = { publishToVRChat: false, publishToDiscord: false, postToChannel: false, autoOpen: false, publishToBluesky: false }
  assert.deepEqual(notSetUp({ ...base, publishToTwitch: true, visibility: 'public' }, off), ['twitchSchedule'])
  assert.deepEqual(notSetUp({ ...base, publishToTwitch: true, visibility: 'group' }, off), [])
})

test('a waiting Twitch schedule row says it waits for Twitch and does not keep the page looking', () => {
  assert.equal(placeStateLabel('twitchSchedule', 'waiting'), 'Waiting for Twitch')
  assert.equal(placeStateLabel('googleCalendar', 'waiting'), 'Sending…')

  const row = { place: 'twitchSchedule', state: 'waiting', error: null, errorAt: null, updatedAt: '2026-12-08T00:00:00Z' } as const
  const lines = placeLines(
    { state: 'scheduled', places: [row], publishToVRChat: false, publishToDiscord: false, postToChannel: false, channelId: null, autoOpen: false },
    ready,
  )
  assert.equal(lines[0]?.place, 'twitchSchedule')
  assert.equal(anySending(lines), false)
})
