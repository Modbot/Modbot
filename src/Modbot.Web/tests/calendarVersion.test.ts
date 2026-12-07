import assert from 'node:assert/strict'
import { test } from 'node:test'
import { CHANGED_SINCE_OPENED, inputFrom, type CalendarEvent } from '../src/lib/calendar.ts'

// Only what inputFrom reads without a fallback; the rest is left out as an older server leaves it out.
const event = { id: 'e1', version: 7, state: 'scheduled', repeat: 'none', repeatDays: [] } as unknown as CalendarEvent

test('the form opened on an event sends back the version it opened', () => {
  assert.equal(inputFrom(event).version, 7)
})

test('a later save of the same copy sends the same version, an edit from a newer copy sends the newer one', () => {
  assert.equal(inputFrom({ ...event }).version, 7)
  assert.equal(inputFrom({ ...event, version: 8 }).version, 8)
})

test('the words the server refuses a stale save with are the ones the form looks for', () => {
  assert.equal(CHANGED_SINCE_OPENED, 'This event was changed since you opened it.')
})
