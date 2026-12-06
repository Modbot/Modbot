import { test } from 'node:test'
import assert from 'node:assert/strict'
import {
  ASK_STAFF,
  MOST_AUTOMATIC_RESETS,
  WRONG_LINK,
  failureFor,
  mayResetByItself,
  requestFailure,
  ticketFromHash,
} from '../src/lib/captchaPage.ts'

test('the widget is reset by itself twice in a row, and then waits for the member', () => {
  assert.equal(MOST_AUTOMATIC_RESETS, 2)
  assert.equal(mayResetByItself(0), true)
  assert.equal(mayResetByItself(1), true)
  assert.equal(mayResetByItself(2), false)
  assert.equal(mayResetByItself(3), false)
})

test('the ticket is what follows the # in the address', () => {
  assert.equal(ticketFromHash('#abc-123_XYZ'), 'abc-123_XYZ')
  assert.equal(ticketFromHash('abc'), 'abc')
})

test('an address with nothing after the # has no ticket', () => {
  assert.equal(ticketFromHash(''), null)
  assert.equal(ticketFromHash('#'), null)
})

test('an open or done link is no failure', () => {
  assert.equal(failureFor('open'), null)
  assert.equal(failureFor('done'), null)
})

test('each failed state says what failed, and whether to ask the staff', () => {
  assert.deepEqual(failureFor('used'), { text: 'This link has already been used.', askStaff: false })
  assert.deepEqual(failureFor('expired'), { text: 'This link has expired.', askStaff: true })
  assert.deepEqual(failureFor('try-again'), { text: 'That did not pass. Try again.', askStaff: false })
  assert.deepEqual(failureFor('check-not-working'), { text: 'The captcha check is not working.', askStaff: true })
  assert.equal(ASK_STAFF, "Ask the server's staff to let you in.")
})

test('a wrong link and an unknown state read alike', () => {
  assert.deepEqual(failureFor('wrong-link'), WRONG_LINK)
  assert.deepEqual(failureFor('something-new'), WRONG_LINK)
})

test('too many requests is said in the words the server used', () => {
  assert.deepEqual(requestFailure({ status: 429, message: 'Too many captcha requests. Try again in a minute.' }), {
    text: 'Too many captcha requests. Try again in a minute.',
    askStaff: false,
  })
})

test('any other request failure says Modbot could not be reached', () => {
  const unreachable = { text: 'Could not reach Modbot.', askStaff: false }

  assert.deepEqual(requestFailure({ status: 500, message: 'Server error' }), unreachable)
  assert.deepEqual(requestFailure({ status: 429 }), unreachable)
  assert.deepEqual(requestFailure(new TypeError('Failed to fetch')), unreachable)
  assert.deepEqual(requestFailure(null), unreachable)
})
