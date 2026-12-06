import assert from 'node:assert/strict'
import { test } from 'node:test'
import { deleteWords, detailButtons, type DetailDate } from '../src/lib/calendarDetailButtons.ts'

/** A date of a repeating event that cannot be got back, and a delete that never said what it takes. */

const date: DetailDate = { repeat: 'weekly', state: 'scheduled', hasDate: true, dateCancelled: false, future: true }

test('a date that is on offers Cancel event, asks for Edit, Cancel and Delete, and has no Bring back', () => {
  assert.deepEqual(detailButtons(date), {
    edit: true,
    cancelEvent: true,
    bringBack: false,
    editAsks: true,
    cancelAsks: true,
    deleteAsks: true,
  })
})

test('a cancelled date offers Bring back, no Cancel event, and Edit still asks This date or All dates', () => {
  const b = detailButtons({ ...date, dateCancelled: true })

  assert.equal(b.bringBack, true)
  assert.equal(b.cancelEvent, false)
  assert.equal(b.edit, true)
  assert.equal(b.editAsks, true)
  assert.equal(b.cancelAsks, false)
  assert.equal(b.deleteAsks, false)
})

test('a cancelled date that has ended cannot be brought back', () => {
  assert.equal(detailButtons({ ...date, dateCancelled: true, future: false }).bringBack, false)
})

test('an event that happens once has no dates to choose between', () => {
  const b = detailButtons({ ...date, repeat: 'none' })

  assert.equal(b.editAsks, false)
  assert.equal(b.deleteAsks, false)
  assert.equal(b.bringBack, false)
  assert.equal(b.cancelEvent, true)
})

test('a cancelled event has no Edit and no Cancel event', () => {
  const b = detailButtons({ ...date, state: 'cancelled' })

  assert.equal(b.edit, false)
  assert.equal(b.cancelEvent, false)
  assert.equal(b.bringBack, false)
})

test('deleting a series says every date goes; a single event says nothing more', () => {
  assert.match(deleteWords('weekly') ?? '', /Every date/)
  assert.equal(deleteWords('none'), null)
})
