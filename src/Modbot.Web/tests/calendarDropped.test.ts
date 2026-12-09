import assert from 'node:assert/strict'
import { test } from 'node:test'
import { droppedFrom, droppedLine } from '../src/lib/calendarDropped.ts'

/** Saving every date of a series says first which dates would lose their own changes. */

const lost = { plannedStartsAt: '2026-10-04T19:00:00+00:00', cancelled: true, ownChanges: false }

test('a 409 that names dates gives them', () => {
  assert.deepEqual(droppedFrom({ status: 409, detail: { error: 'x', droppedDates: [lost] } }), [lost])
})

test('any other answer names none', () => {
  assert.deepEqual(droppedFrom({ status: 400, detail: { droppedDates: [lost] } }), [])
  assert.deepEqual(droppedFrom({ status: 409, detail: { error: 'A cancelled event cannot be changed.' } }), [])
  assert.deepEqual(droppedFrom({ status: 409, detail: null }), [])
  assert.deepEqual(droppedFrom(new Error('no')), [])
})

test('a line says when the date was and what it had', () => {
  assert.equal(droppedLine(lost, 'Europe/London'), 'Sun 4 Oct, 20:00: cancelled')
  assert.equal(
    droppedLine({ ...lost, cancelled: true, ownChanges: true }, 'UTC'),
    'Sun 4 Oct, 19:00: cancelled, own changes',
  )
  assert.equal(droppedLine({ ...lost, cancelled: false, ownChanges: true }, 'UTC'), 'Sun 4 Oct, 19:00: own changes')
})
