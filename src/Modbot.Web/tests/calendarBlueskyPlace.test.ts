import assert from 'node:assert/strict'
import { test } from 'node:test'
import type { CalendarPlace } from '../src/lib/calendar.ts'
import { placeStateLabel } from '../src/lib/calendar.ts'
import { dateTimeWithWeekday } from '../src/lib/format.ts'
import { anySending, placeLines } from '../src/lib/calendarPlaces.ts'

/** The event's Bluesky line: waiting until the time its post goes, published with an address, or failed with the error. */

const ready = { vrChat: true, discord: true, bluesky: true }
const now = Date.parse('2026-12-30T12:00:00Z')
const goesAt = '2026-12-31T18:00:00Z'

function bluesky(state: CalendarPlace['state'], extra: Partial<CalendarPlace> = {}): CalendarPlace {
  return { place: 'bluesky', state, error: null, errorAt: null, updatedAt: '2026-12-30T00:00:00Z', ...extra }
}

function lines(row: CalendarPlace) {
  return placeLines(
    { state: 'scheduled', places: [row], publishToVRChat: false, publishToDiscord: false, postToChannel: false, channelId: null, autoOpen: false },
    ready,
  )
}

test('a waiting Bluesky post says when it goes, in the viewer’s clock', () => {
  assert.equal(placeStateLabel('bluesky', 'waiting', goesAt, now), `Waiting until ${dateTimeWithWeekday(goesAt)}`)
  assert.match(placeStateLabel('bluesky', 'waiting', goesAt, now), /^Waiting until .*\d/)
})

test('a Bluesky post whose time has come is being sent', () => {
  assert.equal(placeStateLabel('bluesky', 'waiting', goesAt, Date.parse(goesAt) + 1000), 'Sending…')
  assert.equal(placeStateLabel('bluesky', 'waiting', null, now), 'Sending…')
})

test('a waiting Bluesky line is listed after Google Calendar and does not keep the page looking until its time', () => {
  const found = lines(bluesky('waiting', { sendAt: goesAt }))

  assert.deepEqual(found.map((l) => [l.place, l.state]), [['bluesky', 'waiting']])
  assert.equal(anySending(found, now), false)
  assert.equal(anySending(found, Date.parse(goesAt) + 1000), true)
})

test('a published Bluesky line says Published and carries the post’s address', () => {
  const found = lines(bluesky('published', { link: 'https://bsky.app/profile/x/post/abc' }))

  assert.equal(placeStateLabel('bluesky', 'published', null, now), 'Published')
  assert.equal(found[0]?.row?.link, 'https://bsky.app/profile/x/post/abc')
  assert.equal(anySending(found, now), false)
})

test('a failed Bluesky line says Failed and carries the error', () => {
  const found = lines(bluesky('failed', { error: 'Bluesky refused the post', errorAt: '2026-12-30T01:00:00Z' }))

  assert.equal(placeStateLabel('bluesky', 'failed', null, now), 'Failed')
  assert.equal(found[0]?.state, 'failed')
  assert.equal(found[0]?.row?.error, 'Bluesky refused the post')
})

test('Bluesky is not listed when the server has no line for it, and not set up stays Not set up', () => {
  const none = placeLines(
    { state: 'scheduled', places: [], publishToVRChat: false, publishToDiscord: false, postToChannel: false, channelId: null, autoOpen: false, publishToBluesky: true } as never,
    ready,
  )
  assert.deepEqual(none, [])

  const notReady = placeLines(
    { state: 'scheduled', places: [bluesky('waiting', { sendAt: goesAt })], publishToVRChat: false, publishToDiscord: false, postToChannel: false, channelId: null, autoOpen: false, publishToBluesky: true } as never,
    { vrChat: true, discord: true, bluesky: false },
  )
  assert.deepEqual(notReady, [])
})
