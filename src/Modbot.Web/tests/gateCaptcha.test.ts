import { test } from 'node:test'
import assert from 'node:assert/strict'
import { captchaStanding } from '../src/lib/gateCaptcha.ts'

test('somebody who has not tried yet is only not done', () => {
  assert.equal(captchaStanding(false, 0), 'Not done')
})

test('the tries are counted beside whether it is done', () => {
  assert.equal(captchaStanding(false, 3), 'Not done · 3 tries')
  assert.equal(captchaStanding(true, 1), 'Done · 1 try')
  assert.equal(captchaStanding(true, 2), 'Done · 2 tries')
})
