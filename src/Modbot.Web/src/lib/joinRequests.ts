// Relative, with the extension, rather than the '@/' alias the rest of the app uses: the Node test
// runner resolves neither the alias nor an extensionless path, and this is the piece of the screen
// worth testing. `permissions.ts` imports nothing at run time, so it loads as it is too.
import type {
  CurrentUser,
  JoinRequestAnswer,
  JoinRequestList,
  JoinRequestRow,
  ModerationActionResult,
} from './api.ts'
import { can } from './permissions.ts'

/** Whether this person may answer a join request at all. */
export function mayAnswer(me: CurrentUser | null): boolean {
  return can(me, 'AnswerJoinRequests')
}

/**
 * The server's sentence when the queue cannot be read because no VRChat group is set up, or null
 * for any other failure. That is a state to name, not a load that went wrong.
 */
export function noGroupSentence(failure: unknown): string | null {
  const body = (failure as { detail?: { code?: unknown; error?: unknown } | null } | null)?.detail
  return body?.code === 'no-group' && typeof body.error === 'string' ? body.error : null
}

/** The sentence that names what is about to happen, for the confirmation. */
export function confirmTitle(answer: JoinRequestAnswer, name: string): string {
  return answer === 'approve' ? `Let ${name} into the group?` : `Turn down ${name}'s request?`
}

/**
 * What the result line says once VRChat has answered.
 *
 * A request that is no longer there is its own outcome, said in plain words. It is the ordinary
 * ending for a queue two moderators are working at once, and calling it a failure would train
 * people to ignore the one line on the screen that reports real failures.
 */
export function resultText(
  answer: JoinRequestAnswer,
  result: Pick<ModerationActionResult, 'done' | 'error' | 'rateLimited' | 'repeat' | 'gone'>,
): string {
  if (result.done) {
    const past = answer === 'approve' ? 'Let in.' : 'Turned down.'
    return result.repeat ? `${past} Already sent.` : past
  }

  if (result.gone) return result.error ?? 'That request is no longer waiting.'

  if (result.rateLimited) return `VRChat rate limited this. Nothing happened. ${result.error ?? ''}`.trim()

  return result.error ?? 'VRChat refused it and did not say why.'
}

/**
 * Whether the row should leave the list once VRChat has answered.
 *
 * Both a done answer and a request that turned out to be gone leave, because in both cases the
 * person is no longer waiting. A refusal keeps the row: nothing happened, and it is still there.
 */
export function rowIsAnswered(
  result: Pick<ModerationActionResult, 'done' | 'gone'>,
): boolean {
  return result.done || result.gone
}

/**
 * What the row says about this person's history with the group, or null when there is nothing to
 * say.
 *
 * One line, not three. A moderator reading a queue is scanning for the rows that need thought, and
 * the only thing that earns a mark beside a name is that the group has dealt with this person
 * before.
 */
export function historyNote(row: JoinRequestRow): string | null {
  if (row.banned) return 'Banned'
  if (row.bannedBefore) return 'Banned before'
  if (row.wasMember) return 'Was a member'
  return null
}

/** One small mark on a row: what it says, how it is drawn, and what it means in full. */
export type RowMark = {
  key: 'history' | 'notes' | 'age'
  label: string
  tone: 'destructive' | 'outline' | 'ok'
  title: string
}

/**
 * Everything a row says about the person, from what Modbot has stored: the group's history with
 * them, the notes on them and whether they are 18+. The 18+ mark is always there, because "not
 * seen as 18+" is an answer a moderator needs on every row; the other two appear when there is
 * something to say.
 */
export function rowMarks(row: JoinRequestRow): RowMark[] {
  const marks: RowMark[] = []
  const history = historyNote(row)

  if (history) {
    marks.push({
      key: 'history',
      label: history,
      tone: row.banned ? 'destructive' : 'outline',
      title: history,
    })
  }

  if (row.staffNotes) {
    marks.push({
      key: 'notes',
      label: row.staffNotes === 1 ? '1 note' : `${row.staffNotes} notes`,
      tone: 'outline',
      title: 'Staff notes on this person',
    })
  }

  marks.push(
    row.eighteenPlus
      ? { key: 'age', label: '18+', tone: 'ok', title: '18+ verified' }
      : { key: 'age', label: '18+ ?', tone: 'outline', title: 'Not seen as 18+ verified' },
  )

  return marks
}

/**
 * How many rows one read of the queue asks VRChat for, on the Requests page and on Now alike, so
 * the two count the same way.
 */
export const JOIN_REQUEST_PAGE_SIZE = 50

/**
 * How many people are waiting, as far as the first page of the queue shows. VRChat sends no total,
 * so a page that came back full is `more`: the count is what was read, and the `+` says there may
 * be others behind it. Never a number Modbot made up.
 */
export type WaitingCount = { count: number; more: boolean }

/** The first page's rows, less the ones answered here since it was read. */
export function waitingFrom(
  list: Pick<JoinRequestList, 'requests' | 'hasMore'>,
  answered: readonly string[],
): WaitingCount {
  return {
    count: list.requests.filter((r) => !answered.includes(r.userId)).length,
    more: list.hasMore,
  }
}

/** A count as it is written beside a label: `50+` when the page it came from was full. */
export function countText(count: number, more: boolean): string {
  return more ? `${count}+` : String(count)
}
