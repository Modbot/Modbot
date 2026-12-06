import assert from 'node:assert/strict'
import { test } from 'node:test'
import { blankEvent, localInputValue, type CalendarOccurrence } from '../src/lib/calendar.ts'
import { dateInput, dateRequest } from '../src/lib/calendarDate.ts'

/**
 * The form of one date of a repeating event is the series form (calendar design §2.2): what it starts
 * with, from the date as the server answers it, and what saving it sends.
 */

const base = blankEvent(new Date(2026, 11, 5, 10, 0))

const occurrence = (values: CalendarOccurrence['values']): CalendarOccurrence => ({
  startsAt: '2026-12-12T19:00:00.000Z',
  endsAt: '2026-12-12T21:00:00.000Z',
  plannedStartsAt: '2026-12-12T18:00:00.000Z',
  values,
})

test('a date the server gave no values for has no form', () => {
  assert.equal(dateInput(occurrence(null), 'Europe/London'), null)
  assert.equal(dateInput(occurrence(undefined), 'Europe/London'), null)
})

test('the form starts with the date\'s own times in the browser\'s time, and its zone', () => {
  const form = dateInput(occurrence({ ...base, startsAt: 'ignored', endsAt: 'ignored' }), 'Europe/London')!

  assert.equal(form.startsAt, localInputValue(new Date('2026-12-12T19:00:00.000Z')))
  assert.equal(form.endsAt, localInputValue(new Date('2026-12-12T21:00:00.000Z')))
  assert.equal(form.timeZone, 'Europe/London')
})

test('fields the server left blank are blank in the form', () => {
  const sparse = {
    ...base,
    description: null,
    languages: null,
    platforms: null,
    tags: null,
    vrChatTitle: null,
    vrChatDescription: null,
    discordTitle: null,
    discordDescription: null,
    googleTitle: null,
    googleDescription: null,
    blueskyTitle: null,
    blueskyDescription: null,
    googleColour: null,
    googleShowAs: null,
    categoryIds: null,
  } as unknown as NonNullable<CalendarOccurrence['values']>
  const form = dateInput(occurrence(sparse), 'UTC')!

  assert.equal(form.description, '')
  assert.deepEqual([form.languages, form.platforms, form.tags, form.categoryIds], [[], [], [], []])
  assert.equal(form.vrChatTitle, '')
  assert.equal(form.discordDescription, '')
  assert.equal(form.googleTitle, '')
  assert.equal(form.blueskyTitle, '')
  assert.equal(form.googleColour, '')
  assert.equal(form.googleShowAs, 'free')
})

test('a field the date has is kept as it is', () => {
  const form = dateInput(occurrence({ ...base, title: 'Special night', discordTitle: 'Discord name', tags: ['a'] }), 'UTC')!

  assert.equal(form.title, 'Special night')
  assert.equal(form.discordTitle, 'Discord name')
  assert.deepEqual(form.tags, ['a'])
})

test('saving sends the times as instants, the words, and the whole form as values', () => {
  const form = { ...base, title: 'Special night', description: 'Bring snacks', startsAt: '2026-12-12T19:00', endsAt: '2026-12-12T21:00' }
  const request = dateRequest('2026-12-12T18:00:00.000Z', form)!

  assert.equal(request.plannedStartsAt, '2026-12-12T18:00:00.000Z')
  assert.equal(request.startsAt, new Date('2026-12-12T19:00').toISOString())
  assert.equal(request.endsAt, new Date('2026-12-12T21:00').toISOString())
  assert.equal(request.title, 'Special night')
  assert.equal(request.description, 'Bring snacks')
  assert.equal(request.values, form)
})

test('a time that is not a date and time sends nothing', () => {
  assert.equal(dateRequest('2026-12-12T18:00:00.000Z', { ...base, startsAt: '' }), null)
  assert.equal(dateRequest('2026-12-12T18:00:00.000Z', { ...base, endsAt: 'soon' }), null)
})
