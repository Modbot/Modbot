import { test } from 'node:test'
import assert from 'node:assert/strict'
import {
  CLIPS,
  companionStanding,
  companionWord,
  LOG_READING,
  MICROPHONE,
  OVERLAY,
} from '../src/lib/companionHealth.ts'

const heard = { lastHeard: '2026-12-06T10:00:00Z', paused: false, turnedOff: false, closing: false }

test('a word the site does not know is shown as it came, with no colour', () => {
  assert.deepEqual(companionWord(CLIPS, 'somethingNew'), { label: 'somethingNew' })
})

test('no word is no label', () => {
  assert.equal(companionWord(CLIPS, null), null)
})

test('only the problem states carry a colour', () => {
  assert.equal(companionWord(LOG_READING, 'notUnderstood')?.tone, 'warn')
  assert.equal(companionWord(CLIPS, 'folderUnusable')?.tone, 'bad')
  assert.equal(companionWord(MICROPHONE, 'noMicrophone')?.tone, 'warn')
  assert.equal(companionWord(OVERLAY, 'couldNotStart')?.tone, 'bad')
  assert.equal(companionWord(OVERLAY, 'on')?.tone, undefined)
  assert.equal(companionWord(CLIPS, 'recording')?.tone, undefined)
})

test('a companion nothing was heard from has no report', () => {
  assert.equal(companionStanding({ ...heard, lastHeard: null }), 'noReport')
})

test('turned off, paused and closed are told apart, in that order', () => {
  assert.equal(companionStanding({ ...heard, turnedOff: true, paused: true, closing: true }), 'turnedOff')
  assert.equal(companionStanding({ ...heard, paused: true, closing: true }), 'paused')
  assert.equal(companionStanding({ ...heard, closing: true }), 'closed')
})

test('a companion that is reporting has no standing', () => {
  assert.equal(companionStanding(heard), null)
})
