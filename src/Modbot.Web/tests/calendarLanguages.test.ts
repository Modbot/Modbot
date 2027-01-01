import assert from 'node:assert/strict'
import { test } from 'node:test'
import { CALENDAR_LANGUAGES, calendarLanguageName, matchingCalendarLanguages } from '../src/lib/calendarLanguages.ts'

// The list VRChat's calendar took from an event on 2026-12-31 (it refused "english"). The server keeps
// the same codes in CalendarLanguages.cs, and its test holds the same string.
const VRCHAT_LIST =
  'eng spa jpn zho deu fra rus por kor pol ita tha nld ara swe nor tur dan mlt ukr ind vie ces hrv fin ron hun heb sfr ben bul cmn cym ell est fil gla gle hin hmn hye isl lav lit ltz mar mkd msa sco slk slv tel mri wuu yue tws asf ase bfi nzs jsl gsg fsl kvk dse epo tok zxx'

test('the list is exactly VRChat\'s own, and every code has a name', () => {
  assert.deepEqual(CALENDAR_LANGUAGES.map((l) => l.code), VRCHAT_LIST.split(' '))
  assert.ok(CALENDAR_LANGUAGES.every((l) => l.name.trim() !== ''))
})

test('a code shows its name, and a value that is not a code has none', () => {
  assert.equal(calendarLanguageName('eng'), 'English')
  assert.equal(calendarLanguageName('english'), null)
})

// What the form stores is the `code` of the row picked, never the typed words.
test('searching offers codes, by name or code, and leaves out the ones already picked', () => {
  assert.deepEqual(matchingCalendarLanguages('engl', []).map((l) => l.code), ['eng'])
  assert.deepEqual(matchingCalendarLanguages('sign', []).map((l) => l.name).slice(0, 2), ['Taiwanese Sign Language', 'Australian Sign Language'])
  assert.equal(matchingCalendarLanguages('', []).length, CALENDAR_LANGUAGES.length)
  assert.equal(matchingCalendarLanguages('english', ['eng']).length, 0)
  assert.equal(matchingCalendarLanguages('klingon', []).length, 0)
})
