import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  confirmTitle,
  countText,
  historyNote,
  mayAnswer,
  noGroupSentence,
  resultText,
  rowIsAnswered,
  rowMarks,
  waitingFrom,
} from '../src/lib/joinRequests.ts'
import type { CurrentUser, JoinRequestRow } from '../src/lib/api.ts'

function person(...permissionNames: string[]): CurrentUser {
  return { permissionNames } as CurrentUser
}

function row(over: Partial<JoinRequestRow> = {}): JoinRequestRow {
  return {
    userId: 'usr_1',
    displayName: 'Someone',
    plainName: null,
    avatarThumbnailUrl: null,
    trustRank: null,
    eighteenPlus: false,
    askedAt: null,
    banned: false,
    bannedBefore: false,
    wasMember: false,
    leftAt: null,
    known: false,
    staffNotes: null,
    ...over,
  }
}

const refused = { done: false, error: 'VRChat said no.', rateLimited: false, repeat: false, gone: false }

test('seeing the queue is not permission to answer it', () => {
  assert.equal(mayAnswer(person('ViewJoinRequests')), false)
  assert.equal(mayAnswer(person('AnswerJoinRequests')), true)
  assert.equal(mayAnswer(person('Administrator')), true)
  assert.equal(mayAnswer(null), false)
})

test('kicking and banning do not carry answering a join request', () => {
  assert.equal(mayAnswer(person('Kick', 'Ban', 'Unban')), false)
})

test('the confirmation names the person and which answer it is', () => {
  assert.match(confirmTitle('approve', 'Nova'), /Nova/)
  assert.notEqual(confirmTitle('approve', 'Nova'), confirmTitle('reject', 'Nova'))
})

test('no group set up is named in the server’s words, and no other failure is', () => {
  const sentence = 'No VRChat group is set up yet.'

  assert.equal(noGroupSentence({ status: 409, detail: { code: 'no-group', error: sentence } }), sentence)
  assert.equal(noGroupSentence({ status: 409, detail: { code: 'conflict', error: 'Something else.' } }), null)
  assert.equal(noGroupSentence({ status: 502, detail: { error: 'VRChat did not answer.' } }), null)
  assert.equal(noGroupSentence({ status: 0, detail: null }), null)
  assert.equal(noGroupSentence(new Error('offline')), null)
  assert.equal(noGroupSentence(null), null)
})

test('a request that is gone is its own outcome, not a failure', () => {
  const gone = { ...refused, gone: true, error: 'That request is no longer waiting.' }

  assert.equal(resultText('approve', gone), 'That request is no longer waiting.')
  assert.equal(rowIsAnswered(gone), true)
})

test('a refusal keeps the row, because nothing happened to it', () => {
  assert.equal(resultText('reject', refused), 'VRChat said no.')
  assert.equal(rowIsAnswered(refused), false)
})

test('a rate limit says nothing happened and never suggests trying again', () => {
  const limited = { ...refused, rateLimited: true, error: 'Waiting it out.' }

  assert.match(resultText('approve', limited), /Nothing happened/)
  assert.doesNotMatch(resultText('approve', limited), /again/i)
  assert.equal(rowIsAnswered(limited), false)
})

test('a done answer takes the row out of the list, and a repeat says so', () => {
  const done = { done: true, error: null, rateLimited: false, repeat: false, gone: false }

  assert.equal(resultText('approve', done), 'Let in.')
  assert.equal(resultText('reject', done), 'Turned down.')
  assert.match(resultText('approve', { ...done, repeat: true }), /Already sent/)
  assert.equal(rowIsAnswered(done), true)
})

test('a standing ban outranks every other thing the row could say', () => {
  assert.equal(historyNote(row({ banned: true, bannedBefore: true, wasMember: true })), 'Banned')
  assert.equal(historyNote(row({ bannedBefore: true, wasMember: true })), 'Banned before')
  assert.equal(historyNote(row({ wasMember: true })), 'Was a member')
  assert.equal(historyNote(row()), null)
})

test('the count is the rows the first page holds, less the ones answered here', () => {
  const list = { requests: [row({ userId: 'usr_1' }), row({ userId: 'usr_2' })], hasMore: false }

  assert.deepEqual(waitingFrom(list, []), { count: 2, more: false })
  assert.deepEqual(waitingFrom(list, ['usr_2']), { count: 1, more: false })
  assert.deepEqual(waitingFrom({ requests: [], hasMore: false }, []), { count: 0, more: false })
})

test('a full first page is written with a plus, never as a made-up total', () => {
  const full = { requests: [row({ userId: 'usr_1' })], hasMore: true }

  assert.deepEqual(waitingFrom(full, []), { count: 1, more: true })
  assert.equal(countText(50, true), '50+')
  assert.equal(countText(3, false), '3')
})

test('a row always says whether the person is 18+, and shows notes only when there are some', () => {
  assert.deepEqual(rowMarks(row()).map((m) => m.label), ['18+ ?'])
  assert.deepEqual(rowMarks(row({ eighteenPlus: true })).map((m) => m.label), ['18+'])
  assert.deepEqual(rowMarks(row({ staffNotes: 0 })).map((m) => m.label), ['18+ ?'])
  assert.deepEqual(rowMarks(row({ staffNotes: 1 })).map((m) => m.label), ['1 note', '18+ ?'])
  assert.deepEqual(rowMarks(row({ staffNotes: 3 })).map((m) => m.label), ['3 notes', '18+ ?'])
})

test('past bans come first and a ban that stands is drawn as one', () => {
  const marks = rowMarks(row({ bannedBefore: true, staffNotes: 2, eighteenPlus: true }))

  assert.deepEqual(marks.map((m) => m.label), ['Banned before', '2 notes', '18+'])
  assert.equal(marks[0].tone, 'outline')
  assert.equal(rowMarks(row({ banned: true }))[0].tone, 'destructive')
})
